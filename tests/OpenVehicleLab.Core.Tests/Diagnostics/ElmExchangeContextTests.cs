using System.Threading.Channels;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// SB17: immutable ELM exchange projections carrying ADR 0003 timing (t2, t4, nominal t4, half-width (t4 - t2)/2),
/// named/unknown ResponderId, PartialWithAdapterError quality preservation, null unpersisted CommittedReference,
/// backward-clock rejection, and cancellation/late-reply invalidation.
/// </summary>
[TestFixture]
public sealed class ElmExchangeContextTests
{
    private static ElmApprovedOperation Op(string wire) =>
        ElmOperationPolicy.PolledMeasurementOperations.First(o => o.WireCommand == wire);

    [Test]
    public async Task VirtualClockExchangeProjectsNominalT4AndHalfWidthWithNullCommittedReference()
    {
        var clock = new AdjustableElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        var inner = new ScriptedElmTransport((cmd, _) => cmd == "010C" ? "7E8 04 41 0C 1A F8\r\r>" : "OK\r>", chunkSize: 1000);
        await using var transport = new ClockAdvancingTransport(inner, clock, TimeSpan.FromMilliseconds(400), "010C");

        await session.ConnectAsync(transport);
        ElmExchangeResult result = await session.ExecuteExchangeAsync(Op("010C"), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(result.IsCleanOk, Is.True);
        Assert.That(result.Timing.WriteCompleteElapsed, Is.EqualTo(TimeSpan.Zero));
        Assert.That(result.Timing.ReplyCompleteElapsed, Is.EqualTo(TimeSpan.FromMilliseconds(400)));
        Assert.That(result.Timing.NominalElapsed, Is.EqualTo(TimeSpan.FromMilliseconds(400)));
        Assert.That(result.Timing.HalfWidth, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
        Assert.That(result.CommittedReference, Is.Null, "Unpersisted exchange must never fabricate an append reference.");

        Assert.That(result.Responders, Has.Length.EqualTo(1));
        ElmExchangeContext ctx = result.Responders[0];
        Assert.That(ctx.Responder, Is.EqualTo(new ResponderId("7E8")));
        Assert.That(ctx.Responder.IsUnknown, Is.False);
        Assert.That(ctx.Operation, Is.EqualTo(Op("010C")));
        Assert.That(ctx.Timing, Is.EqualTo(result.Timing));
        Assert.That(ctx.Quality, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(ctx.CommittedReference, Is.Null);
        Assert.That(session.LastExchangeResult, Is.EqualTo(result));
    }

    [Test]
    public void RejectsBackwardClockIntervalInTimingAndCommittedReferenceFabrication()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = new ElmExchangeTiming(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(300)));

        var unpersisted = new DiagnosticEvidenceReference(
            SessionId: "s1",
            AppendIndex: null,
            ClockSegmentId: null,
            TimestampTicks: null,
            SourceSequence: null,
            SourceEcu: "7E8",
            RawHex: "410C1AF8",
            IsManualInput: false);

        var ctx = new ElmExchangeContext(
            new ResponderId("7E8"),
            "7E8",
            Op("010C"),
            new ElmExchangeTiming(TimeSpan.Zero, TimeSpan.FromMilliseconds(100)),
            ElmResponseStatus.Ok,
            "7E8 04 41 0C 1A F8",
            "elm-adapter:AUTO",
            [0x41, 0x0C, 0x1A, 0xF8],
            IsIsoTpReassembled: false);

        Assert.Throws<ArgumentException>(() => ctx.WithCommittedReference(unpersisted));
    }

    [Test]
    public async Task RejectsBackwardClockIntervalDuringSessionExchange()
    {
        var clock = new AdjustableElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        var inner = new ScriptedElmTransport((cmd, _) => cmd == "010C" ? "7E8 04 41 0C 1A F8\r\r>" : "OK\r>", chunkSize: 1000);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        await using var transport = new ClockAdvancingTransport(inner, clock, TimeSpan.FromMilliseconds(-100), "010C");

        await session.ConnectAsync(transport);

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ExecuteExchangeAsync(Op("010C"), CancellationToken.None));
        Assert.That(session.LastExchangeResult, Is.Null);
    }

    [Test]
    public async Task PartialWithAdapterErrorPreservesDataAndIsNeverPromotedToOk()
    {
        var clock = new AdjustableElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "7E8 04 41 0C 1A F8\rCAN ERROR\r>" : "OK\r>",
            chunkSize: 1000);

        await session.ConnectAsync(transport);
        ElmExchangeResult result = await session.ExecuteExchangeAsync(Op("010C"), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(ElmResponseStatus.PartialWithAdapterError));
        Assert.That(result.IsPartialWithAdapterError, Is.True);
        Assert.That(result.IsCleanOk, Is.False);
        Assert.That(result.CommittedReference, Is.Null);
        Assert.That(result.Responders, Has.Length.EqualTo(1));

        ElmExchangeContext ctx = result.Responders[0];
        Assert.That(ctx.Responder, Is.EqualTo(new ResponderId("7E8")));
        Assert.That(ctx.Quality, Is.EqualTo(ElmResponseStatus.PartialWithAdapterError));
        Assert.That(ctx.IsCleanOk, Is.False);
        Assert.That(ctx.TransportContext, Does.StartWith("elm-adapter-partial:"));
        Assert.That(ctx.ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
        Assert.That(ctx.CommittedReference, Is.Null);
    }

    [Test]
    public async Task AnonymousDuplicateHeaderlessLinesStayDistinctWithOrdinalKeysAndNullReference()
    {
        var clock = new AdjustableElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "41 0C 1A F8\r41 0C 1A F8\r>" : "OK\r>",
            chunkSize: 1000);

        await session.ConnectAsync(transport);
        ElmExchangeResult result = await session.ExecuteExchangeAsync(Op("010C"), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(result.Responders, Has.Length.EqualTo(2));
        Assert.That(result.Responders[0].Responder, Is.EqualTo(ResponderId.Unknown));
        Assert.That(result.Responders[1].Responder, Is.EqualTo(ResponderId.Unknown));
        Assert.That(result.Responders[0].ResponderKey, Is.EqualTo("__anon_0000"));
        Assert.That(result.Responders[1].ResponderKey, Is.EqualTo("__anon_0001"));
        Assert.That(result.Responders[0].CommittedReference, Is.Null);
        Assert.That(result.Responders[1].CommittedReference, Is.Null);
    }

    [Test]
    public async Task CancellationInvalidatesPendingReplyAndDrainsLateResponseBeforeNextCommand()
    {
        var clock = new AdjustableElmClock();
        await using var transport = new GatedTransport();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(200), clock: clock);
        await session.ConnectAsync(transport, CancellationToken.None);

        using var cts = new CancellationTokenSource();
        Task<ElmExchangeResult> pending = session.ExecuteExchangeAsync(Op("010C"), cts.Token);
        await transport.WaitForCommandAsync("010C");
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);
        Assert.That(session.LastExchangeResult, Is.Null);

        // Late reply for cancelled 010C arrives before the drain window closes; next command must drain it first.
        clock.Advance(TimeSpan.FromMilliseconds(50));
        transport.Release("41 0C 1A F8\r\r>");

        ElmExchangeResult second = await session.ExecuteExchangeAsync(Op("010D"), CancellationToken.None);
        Assert.That(second.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(second.Responders, Has.Length.EqualTo(1));
        Assert.That(second.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0D, 0x3C }));
        Assert.That(session.LateRepliesDiscarded, Is.EqualTo(1));
        Assert.That(second.CommittedReference, Is.Null);
    }

    [Test]
    public async Task CancellationWithExpiredLateResponseWindowFaultsSessionAndDoesNotWriteNextCommand()
    {
        var clock = new AdjustableElmClock();
        await using var transport = new GatedTransport();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(100), clock: clock);
        await session.ConnectAsync(transport, CancellationToken.None);

        using var cts = new CancellationTokenSource();
        Task<ElmExchangeResult> pending = session.ExecuteExchangeAsync(Op("010C"), cts.Token);
        await transport.WaitForCommandAsync("010C");
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);

        // Advance virtual clock past the owed-reply window before releasing the late reply.
        clock.Advance(TimeSpan.FromMilliseconds(150));
        transport.Release("41 0C 1A F8\r\r>");

        ElmExchangeResult second = await session.ExecuteExchangeAsync(Op("010D"), CancellationToken.None);
        Assert.That(second.Status, Is.EqualTo(ElmResponseStatus.ProtocolError));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(transport.Written, Does.Not.Contain("010D"));
        Assert.That(session.LateRepliesDiscarded, Is.Zero);
    }

    [Test]
    public async Task CancelledSubsequentExchangeClearsStaleLastExchangeResultAndDisposedSessionThrows()
    {
        var clock = new AdjustableElmClock();
        await using var transport = new GatedTransport();
        var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(200), clock: clock);
        await session.ConnectAsync(transport, CancellationToken.None);

        // First exchange succeeds and populates LastExchangeResult.
        ElmExchangeResult first = await session.ExecuteExchangeAsync(Op("010D"), CancellationToken.None);
        Assert.That(first.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(session.LastExchangeResult, Is.EqualTo(first));

        // Subsequent exchange is cancelled: stale LastExchangeResult must be cleared to null.
        using var cts = new CancellationTokenSource();
        Task<ElmExchangeResult> pending = session.ExecuteExchangeAsync(Op("010C"), cts.Token);
        await transport.WaitForCommandAsync("010C");
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () => await pending);
        Assert.That(session.LastExchangeResult, Is.Null);

        await session.DisposeAsync();
        Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await session.ExecuteExchangeAsync(Op("010D"), CancellationToken.None));
    }

    private sealed class AdjustableElmClock : IElmClock
    {
        public TimeSpan Elapsed { get; private set; }

        public void Advance(TimeSpan delta) => Elapsed += delta;
    }

    private sealed class ClockAdvancingTransport(
        IElmTextTransport inner, AdjustableElmClock clock, TimeSpan readDelay, string command) : IElmTextTransport
    {
        private bool _pending;
        private bool _advanced;

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            _pending = commandWithTerminator.StartsWith(command, StringComparison.Ordinal);
            return inner.WriteCommandAsync(commandWithTerminator, cancellationToken);
        }

        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            if (_pending && !_advanced)
            {
                clock.Advance(readDelay);
                _advanced = true;
            }

            return await inner.ReadChunkAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class GatedTransport : IElmTextTransport
    {
        private readonly Channel<string> _chunks = Channel.CreateUnbounded<string>();
        private readonly List<string> _written = [];
        private readonly TaskCompletionSource _rpmWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Written => _written;

        public void Release(string chunk) => _chunks.Writer.TryWrite(chunk);

        public Task WaitForCommandAsync(string cmd) => cmd == "010C" ? _rpmWritten.Task : Task.CompletedTask;

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            string cmd = commandWithTerminator.Trim().TrimEnd('\r', '\n');
            _written.Add(cmd);

            switch (cmd)
            {
                case "010C":
                    _rpmWritten.TrySetResult();
                    break;
                case "010D":
                    Release("41 0D 3C\r\r>");
                    break;
                case "0100" or "0120" or "0140":
                    Release("NO DATA\r>");
                    break;
                case "ATZ":
                    Release("ELM327 v1.5\r>");
                    break;
                default:
                    Release("OK\r>");
                    break;
            }

            return ValueTask.CompletedTask;
        }

        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            return await _chunks.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            _chunks.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
