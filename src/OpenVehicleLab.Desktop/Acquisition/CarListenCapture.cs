using System.Globalization;
using System.IO;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <param name="Started">True when the port was opened and a capture ran, however it ended.</param>
/// <param name="Message">What to tell the person, in plain words.</param>
/// <param name="Refusal">Why the port was not opened, when that is why nothing started.</param>
public sealed record CarListenResult(
    bool Started, string? SessionId, int FrameCount, string Message, OpenDenialReason Refusal = OpenDenialReason.None);

/// <summary>
/// One short listen-only recording from a parked car (Gate G2), using the passive listener board. That firmware has no
/// function that transmits. Every limit here is fixed: the speed is never searched and the capture stops by itself.
/// </summary>
public static class CarListenCapture
{
    public const int BitrateBps = 500_000;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>The grant must also cover stopping and saving.</summary>
    public static readonly TimeSpan StopMargin = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultNoAnswerAfter = TimeSpan.FromSeconds(5);

    public const string QuietBusMessage =
        "No traffic seen. This does not show whether the car is healthy or which network it uses.";
    private const string WrongBoardHint =
        "Check that the plugged-in board is the listen-only board, not the car reader.";

    public static string SessionName(CarProfile car, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(car);
        return string.Create(CultureInfo.InvariantCulture, $"car-listen-{car.Id}-{nowUtc.UtcDateTime:yyyyMMdd-HHmmss}");
    }

    public static async Task<CarListenResult> RunAsync(
        PassiveCanMonitorController controller,
        ClosedPolicyHostConfig host,
        CarProfile car,
        ClosedPolicyEndpointDescriptor endpoint,
        string workspaceRoot,
        DateTimeOffset nowUtc,
        TimeSpan? limit = null,
        TimeSpan? noAnswerAfter = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(car);
        if (car.IsBlocked)
        {
            return new CarListenResult(false, null, 0, $"{car.Name} cannot be connected yet: its network is not known.");
        }

        TimeSpan duration = limit ?? Limit;
        ArgumentOutOfRangeException.ThrowIfGreaterThan(duration, Limit, nameof(limit));

        var received = new ByteCounter();
        if (host.TransportFactory is { } factory)
        {
            host = host with { TransportFactory = new CountingFactory(factory, received) };
        }

        string sessionId = SessionName(car, nowUtc);
        Task<ClosedPolicyStartResult> capture = controller.StartClosedPolicyCaptureAsync(
            host,
            OpenScope.G2CarListen,
            endpoint,
            workspaceRoot,
            sessionId,
            duration + StopMargin,
            BitrateBps,
            scenarioId: $"car-listen-{car.Id}-{BitrateBps}bps");

        using var done = new CancellationTokenSource();
        Task limits = EnforceLimitsAsync(controller, capture, received, duration, noAnswerAfter ?? DefaultNoAnswerAfter, done.Token);
        ClosedPolicyStartResult result;
        try
        {
            result = await capture.ConfigureAwait(false);
        }
        finally
        {
            await done.CancelAsync().ConfigureAwait(false);
            await limits.ConfigureAwait(false);
        }

        if (!result.Started)
        {
            return new CarListenResult(false, null, 0, $"Not started: {result.Decision.Message}", result.Decision.Reason);
        }

        PassiveCanMonitorSnapshot last = controller.GetSnapshot();
        int frames = last.ConfirmedObservationCount;
        bool complete = last.Completeness == CompletenessStatus.Complete;
        string message = (complete, frames) switch
        {
            (true, 0) => QuietBusMessage,
            (true, _) => $"Saved {frames} frames as '{sessionId}'.",
            (false, 0) => $"Nothing was recorded. {WrongBoardHint} {last.FailureDetail} {last.RecorderNote}".TrimEnd(),
            _ => $"The recording is incomplete: {frames} frames were kept in '{sessionId}'. {last.FailureDetail} {last.RecorderNote}".TrimEnd(),
        };
        return new CarListenResult(true, sessionId, frames, message);
    }

    private static async Task EnforceLimitsAsync(
        PassiveCanMonitorController controller,
        Task capture,
        ByteCounter received,
        TimeSpan duration,
        TimeSpan noAnswerAfter,
        CancellationToken done)
    {
        try
        {
            TimeSpan first = noAnswerAfter < duration ? noAnswerAfter : duration;
            await Task.Delay(first, done).ConfigureAwait(false);

            // A listener answers the start command at once, even on a silent bus.
            if (received.Total == 0 && !capture.IsCompleted)
            {
                await controller.AbortAsync().ConfigureAwait(false);
                return;
            }

            await Task.Delay(duration - first, done).ConfigureAwait(false);
            controller.RequestStop();
        }
        catch (OperationCanceledException) when (done.IsCancellationRequested)
        {
            // The capture ended first.
        }
    }

    private sealed class ByteCounter
    {
        private long _total;
        public long Total => Interlocked.Read(ref _total);
        public void Add(int count) => Interlocked.Add(ref _total, count);
    }

    private sealed class CountingFactory(IClosedPolicyTransportFactory inner, ByteCounter counter) : IClosedPolicyTransportFactory
    {
        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) =>
            new CountingTransport(inner.Create(endpoint, readBufferSize, writeBufferSize), counter);
    }

    private sealed class CountingTransport(IClosedPolicyTransport inner, ByteCounter counter) : IClosedPolicyTransport
    {
        private CountingStream? _stream;
        public Stream BaseStream => _stream ??= new CountingStream(inner.BaseStream, counter);
        public int BytesToRead => inner.BytesToRead;
        public void Open() => inner.Open();
        public void Dispose() => inner.Dispose();
    }

    private sealed class CountingStream(Stream inner, ByteCounter counter) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            counter.Add(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            counter.Add(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer, offset, count, cancellationToken);

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
