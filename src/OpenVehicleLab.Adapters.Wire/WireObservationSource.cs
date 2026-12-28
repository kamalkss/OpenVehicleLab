using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Single-use, bounded production <see cref="IObservationSource"/> that reads an <c>OVL-WIRE-1</c>
/// synthetic binary stream incrementally, validates full-boot session semantics, and yields
/// Core <see cref="SourceEvent"/> records frame-by-frame (at most 1 retained decoded frame at a time)
/// with backpressure propagating directly to <see cref="Stream.ReadAsync"/>.
/// </summary>
public sealed class WireObservationSource : IObservationSource
{
    private readonly Stream _stream;
    private readonly WireSessionOptions _options;
    private readonly SingleUseSourceGuard _guard = new();
    private readonly WireSessionValidator _validator;

    public WireObservationSource(Stream stream, WireSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("Stream must be readable.", nameof(stream));
        }

        ArgumentNullException.ThrowIfNull(options);
        WireSessionOptions effectiveOptions = options;
        effectiveOptions.Validate();

        _stream = stream;
        _options = effectiveOptions;
        _validator = new WireSessionValidator(
            effectiveOptions.SourceId,
            effectiveOptions.ExpectedOrigin,
            effectiveOptions.ExpectedBusId,
            effectiveOptions.StrictPassiveCanProfile);

        Descriptor = new SourceDescriptor(
            new Provenance(
                effectiveOptions.ExpectedOrigin,
                effectiveOptions.AcquisitionMethod,
                effectiveOptions.ProvenanceVerification,
                effectiveOptions.SourceId,
                effectiveOptions.SourceVersion,
                effectiveOptions.GeneratorId,
                effectiveOptions.GeneratorVersion,
                effectiveOptions.ScenarioId,
                effectiveOptions.ScenarioVersion,
                effectiveOptions.ScenarioContentHash,
                effectiveOptions.Seed),
            schemaVersion: "1.0",
            maxPayloadBytes: WireConstants.MaxSyntheticObservationRawBytes,
            expectedObservationCount: effectiveOptions.ExpectedObservationCount);
    }

    public SourceDescriptor Descriptor { get; }

    /// <summary>Current lifecycle state of this single-use wire session.</summary>
    public WireSessionState State => _validator.State;

    /// <summary>Structured passive CAN bench verdict reflecting bus errors, drops, and closing telemetry.</summary>
    public PassiveBenchVerdict BenchVerdict => _validator.BenchVerdict;

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadInternalAsync(cancellationToken, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_guard.MarkDisposed())
        {
            return;
        }

        if (!_options.LeaveStreamOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async IAsyncEnumerable<SourceEvent> ReadInternalAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken)
    {
        _guard.AcquireForEnumeration();

        using CancellationTokenSource? linkedCts =
            readToken.CanBeCanceled && enumeratorToken.CanBeCanceled && readToken != enumeratorToken
                ? CancellationTokenSource.CreateLinkedTokenSource(readToken, enumeratorToken)
                : null;
        CancellationToken effectiveToken = linkedCts?.Token ?? (readToken.CanBeCanceled ? readToken : enumeratorToken);

        try
        {
            ThrowIfFaultedByLifecycle(effectiveToken);

            var parser = new WireStreamParser(_options.MaxProtocolMinor);
            byte[] readBuffer = new byte[_options.ReadBufferBytes];

            while (true)
            {
                ThrowIfFaultedByLifecycle(effectiveToken);

                int bytesRead;
                try
                {
                    bytesRead = await _stream
                        .ReadAsync(readBuffer.AsMemory(0, readBuffer.Length), effectiveToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    _validator.MarkFaulted();
                    throw;
                }
                catch (ObjectDisposedException ex)
                {
                    _validator.MarkFaulted();
                    if (effectiveToken.IsCancellationRequested)
                    {
                        throw new OperationCanceledException(
                            "The wire transport was closed to stop a pending read.",
                            ex,
                            effectiveToken);
                    }

                    throw new SourceAcquisitionException(
                        SourceFailureKind.TransportInterruption,
                        "The wire transport closed before a validated terminal message.",
                        hasUnknownTail: true,
                        hasUnknownLoss: true,
                        innerException: ex);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _validator.MarkFaulted();
                    throw new SourceAcquisitionException(
                        SourceFailureKind.TransportInterruption,
                        $"Underlying wire stream read failed: {ex.Message}",
                        hasUnknownTail: true,
                        hasUnknownLoss: true,
                        innerException: ex);
                }

                // Recheck lifecycle immediately after awaited read BEFORE handling EOF.
                ThrowIfFaultedByLifecycle(effectiveToken);

                if (bytesRead == 0)
                {
                    _validator.CompleteEndOfStream(parser);
                    yield break;
                }

                // Slice readBuffer at 0x00 frame delimiters so at most 1 decoded frame is retained at a time
                // regardless of ReadBufferBytes, preserving O(1) decoded retention and immediate backpressure.
                int offset = 0;
                while (offset < bytesRead)
                {
                    ThrowIfFaultedByLifecycle(effectiveToken);

                    int remaining = bytesRead - offset;
                    int delimiterIdx = readBuffer.AsSpan(offset, remaining).IndexOf(WireConstants.FrameDelimiter);
                    int sliceLength = delimiterIdx < 0 ? remaining : delimiterIdx + 1;

                    WireParseResult? singleFrame = null;
                    parser.Feed(
                        readBuffer.AsSpan(offset, sliceLength),
                        result => singleFrame = result);
                    offset += sliceLength;

                    if (singleFrame is not null)
                    {
                        SourceEvent? ev = _validator.ProcessFrame(
                            singleFrame,
                            out QualityEvent? secondaryQualityEvent,
                            out SourceAcquisitionException? deferredFault);
                        if (ev is not null)
                        {
                            yield return ev;
                        }

                        if (secondaryQualityEvent is not null)
                        {
                            yield return secondaryQualityEvent;
                        }

                        if (deferredFault is not null)
                        {
                            throw deferredFault;
                        }

                        if (_options.CompletionPolicy == WireCaptureCompletionPolicy.TerminalMessage
                            && _validator.State == WireSessionState.TerminalReceived)
                        {
                            if (offset < bytesRead)
                            {
                                throw _validator.RejectBufferedPostTerminalBytes(bytesRead - offset);
                            }

                            _validator.CompleteAtTerminalMessage(parser);
                            yield break;
                        }
                    }
                }
            }
        }
        finally
        {
            _validator.MarkAbandonedIfInProgress();
        }
    }

    private void ThrowIfFaultedByLifecycle(CancellationToken cancellationToken)
    {
        if (_guard.IsDisposed)
        {
            _validator.MarkFaulted();
            _guard.ThrowIfDisposed();
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _validator.MarkFaulted();
            cancellationToken.ThrowIfCancellationRequested();
        }
    }
}
