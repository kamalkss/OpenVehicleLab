using System.Globalization;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Protocol.Tests.Interoperability;

/// <summary>
/// Test-only adapter proving that validated <c>OVL-WIRE-1</c> frames can be mapped strictly
/// into <see cref="IObservationSource"/> without violating Core evidence integrity invariants.
/// Enforces single-use consumption, Hello handshake, single boot identity, strictly monotonic
/// transport sequence, non-decreasing checked device ticks, zero drops, no device errors,
/// and mandatory <see cref="WireDeviceState.TerminalComplete"/> termination.
/// </summary>
internal sealed class WireMappedCoreSource : IObservationSource
{
    private readonly IReadOnlyList<WireParseResult> _frames;
    private readonly SingleUseSourceGuard _guard = new();

    public WireMappedCoreSource(IReadOnlyList<WireParseResult> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        _frames = frames;
    }

    public SourceDescriptor Descriptor { get; } = new(
        new Provenance(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl.wire.cpp.producer",
            "1.0.0",
            "ovl-wire-1",
            "1.0",
            "wire-interop-synthetic",
            "1.0",
            null,
            1UL));

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadInternalAsync(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<SourceEvent> ReadInternalAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _guard.AcquireForEnumeration();
        cancellationToken.ThrowIfCancellationRequested();
        HelloMessage? activeHello = null;
        ulong? activeBootId = null;
        ulong lastTransportSeq = 0;
        ulong lastDeviceTicks = 0;
        ulong observedCount = 0;
        bool sawTerminalComplete = false;

        foreach (WireParseResult frame in _frames)
        {
            _guard.ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            if (frame.Status != WireParseStatus.Ok || frame.Message is null)
            {
                throw new InvalidOperationException(
                    $"Wire stream contains parser error '{frame.Status}'; cannot map incomplete or corrupted stream as complete evidence.");
            }

            if (sawTerminalComplete)
            {
                throw new InvalidOperationException(
                    $"Unexpected wire message '{frame.Header.MessageType}' received after DeviceStatus(TerminalComplete).");
            }

            if (frame.Header.TransportSequence <= lastTransportSeq)
            {
                throw new InvalidOperationException(
                    $"Non-monotonic transport_seq {frame.Header.TransportSequence} after {lastTransportSeq}.");
            }

            if (lastTransportSeq == ulong.MaxValue || frame.Header.TransportSequence != lastTransportSeq + 1)
            {
                throw new InvalidOperationException(
                    $"Transport sequence gap detected ({lastTransportSeq} -> {frame.Header.TransportSequence}); stream cannot be treated as complete.");
            }

            lastTransportSeq = frame.Header.TransportSequence;

            if (activeBootId.HasValue && frame.Header.BootId != activeBootId.Value)
            {
                throw new InvalidOperationException(
                    $"Boot identity changed mid-session from 0x{activeBootId.Value:x16} to 0x{frame.Header.BootId:x16}.");
            }

            if (activeHello is not null && frame.Header.DeviceTicks < lastDeviceTicks)
            {
                throw new InvalidOperationException(
                    $"DeviceTicks moved backward from {lastDeviceTicks} to {frame.Header.DeviceTicks} within the same boot segment.");
            }

            long checkedTicks = checked((long)frame.Header.DeviceTicks);
            lastDeviceTicks = frame.Header.DeviceTicks;

            switch (frame.Message)
            {
                case HelloMessage hello:
                    if (activeHello is not null)
                    {
                        if (hello != activeHello)
                        {
                            throw new InvalidOperationException(
                                "Conflicting second Hello message received within an active session.");
                        }

                        break;
                    }

                    activeHello = hello;
                    activeBootId = frame.Header.BootId;

                    long freq = checked((long)hello.TickFrequencyHz);
                    long? res = hello.ResolutionTicks == 0 ? null : checked((long)hello.ResolutionTicks);
                    yield return new ClockSegmentAnnouncement(new ClockSegment(
                        segmentId: 1,
                        sourceId: "ovl.wire.cpp.producer",
                        clockKind: "device-monotonic",
                        tickFrequencyHz: freq,
                        bootId: frame.Header.BootId.ToString("x16", CultureInfo.InvariantCulture),
                        resolutionTicks: res));
                    break;

                case SyntheticObservationMessage obs:
                    if (activeHello is null)
                    {
                        throw new InvalidOperationException("Observation received before Hello handshake.");
                    }

                    long obsSeq = checked((long)obs.ObservationSequence);
                    // Full, loss-free boot fixture: observation sequence is global across channels.
                    if (obs.ObservationSequence != observedCount + 1)
                    {
                        throw new InvalidOperationException("Non-contiguous observation sequence in full-boot fixture.");
                    }

                    observedCount++;
                    yield return new RawObservationEvent(
                        new ClockTimestamp(1, checkedTicks),
                        OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, obs.RawPayload.AsSpan()),
                        $"wire/ch/{obs.ChannelId}",
                        obsSeq);
                    break;

                case DeviceStatusMessage status:
                    if (activeHello is null)
                    {
                        throw new InvalidOperationException("DeviceStatus received before Hello handshake.");
                    }

                    if (status.DroppedObservations > 0)
                    {
                        throw new InvalidOperationException(
                            $"DeviceStatus reported {status.DroppedObservations} dropped observations; stream cannot be treated as complete.");
                    }

                    if (status.DeviceState == WireDeviceState.Faulted)
                    {
                        throw new InvalidOperationException("DeviceStatus reported Faulted state.");
                    }

                    if (status.DeviceState == WireDeviceState.TerminalComplete)
                    {
                        if (status.EmittedObservations != observedCount)
                        {
                            throw new InvalidOperationException(
                                $"DeviceStatus(TerminalComplete) reported {status.EmittedObservations} emitted observations, but {observedCount} were received.");
                        }

                        sawTerminalComplete = true;
                    }

                    break;

                case ErrorMessage err:
                    throw new InvalidOperationException(
                        $"Wire stream reported device Error(code={err.ErrorCode}, detail={err.DetailCode}).");

                default:
                    throw new InvalidOperationException(
                        $"Unsupported wire message type '{frame.Message.GetType().Name}'.");
            }
        }

        if (!sawTerminalComplete)
        {
            throw new InvalidOperationException(
                "Wire stream ended without DeviceStatus(TerminalComplete); cannot claim complete evidence.");
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
