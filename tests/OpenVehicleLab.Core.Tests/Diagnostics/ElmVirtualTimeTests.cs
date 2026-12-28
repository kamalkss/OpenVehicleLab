using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// T01: timing is taken from an injectable clock, so tests can assert exact stage instants without wall-clock sleeps.
/// </summary>
[TestFixture]
public sealed class ElmVirtualTimeTests
{
    private static readonly string[] DiscoveryCommands = ["0100", "0120", "0140"];

    [Test]
    public async Task ReplyTickIsTheVirtualInstantTheReplyArrived()
    {
        var clock = new ManualElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);

        // The adapter takes 400 ms of virtual time to answer 010C; every other command answers instantly.
        await using var transport = new ScriptedElmTransport((cmd, _) =>
        {
            if (cmd == "010C")
            {
                clock.Advance(TimeSpan.FromMilliseconds(400));
                return "41 0C 1A F8\r\r>";
            }

            return cmd is "0100" or "0120" or "0140" ? "NO DATA\r>" : "OK\r>";
        }, chunkSize: 1000);

        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        var rawTicks = new List<long>();
        await foreach (SourceEvent e in source.ReadAsync())
        {
            if (e is RawObservationEvent raw && raw.Channel == "obd/elm/raw")
            {
                rawTicks.Add(raw.Timestamp.Ticks);
            }
        }

        // Setup commands (ATZ, ATE0, ...) run before any virtual time passes and stamp 0. The 010C reply is the
        // last raw event and must carry the instant it arrived: 400 ms of virtual time = 400_000 microseconds.
        Assert.That(rawTicks, Has.Count.GreaterThan(0));
        Assert.That(rawTicks[^1], Is.EqualTo(400_000L));
    }

    [Test]
    public async Task AbsentDiscoveryRepliesAreRecordedAsEvidenceNotDropped()
    {
        // T06 / N6: NO DATA on each discovery query is recorded per query with its adapter status and outcome.
        var clock = new ManualElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd is "0100" or "0120" or "0140" ? "NO DATA\r>" : "OK\r>", chunkSize: 1000);

        await session.ConnectAsync(transport);

        Assert.That(session.DiscoveryObservations, Has.Length.EqualTo(3));
        Assert.That(session.DiscoveryObservations.All(static o => o.AdapterStatus == ElmResponseStatus.NoData), Is.True);
        Assert.That(session.DiscoveryObservations.All(static o => o.QueryOutcome == DiagnosticQueryOutcome.NoResponse), Is.True);
        Assert.That(session.DiscoveryObservations.Select(static o => o.Operation.WireCommand),
            Is.EqualTo(DiscoveryCommands));
    }

    [Test]
    public async Task ExchangeStagesGiveHalfWidthFromWriteAndReplyInstants()
    {
        // T02 / D-RT1-1 Option A: the adapter needs 400 ms to deliver the 010C reply after the write finished.
        // The clock only moves while the reply is being read, so write-complete = 0 and reply-complete = 400 ms.
        var clock = new ManualElmClock();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: clock);
        var inner = new ScriptedElmTransport((cmd, _) => cmd == "010C" ? "41 0C 1A F8\r\r>" : "OK\r>", chunkSize: 1000);
        await using var transport = new ClockAdvancingTransport(inner, clock, TimeSpan.FromMilliseconds(400), "010C");

        await session.ConnectAsync(transport);
        await session.ExecuteApprovedCommandAsync(
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C"),
            CancellationToken.None);

        Assert.That(session.LastWriteCompleteElapsed, Is.EqualTo(TimeSpan.Zero));
        Assert.That(session.LastReplyCompleteElapsed, Is.EqualTo(TimeSpan.FromMilliseconds(400)));
        Assert.That(session.LastExchangeHalfWidth, Is.EqualTo(TimeSpan.FromMilliseconds(200)));
    }

    /// <summary>Forwards to the scripted transport and advances the clock while reading the reply to one command.</summary>
    private sealed class ClockAdvancingTransport(
        IElmTextTransport inner, ManualElmClock clock, TimeSpan readDelay, string command) : IElmTextTransport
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
}
