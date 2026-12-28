using System.Threading.Channels;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// T04 / N2: after a timeout the late reply must be drained before the next command is written, and must never be
/// attributed to the next command. Mirrors session_correlation cases in fixtures/synthetic/an1-reference/framing_expected.json.
/// </summary>
[TestFixture]
public sealed class ElmResyncTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    [Test]
    public async Task LateReplyInsideDrainWindowIsDiscardedAndNotAttributedToNextCommand()
    {
        var transport = new GatedTransport();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(100));
        await session.ConnectAsync(transport, Ct);

        (ElmResponseParseResult first, _) = await session.ExecuteApprovedCommandAsync(Op("010C"), Ct);
        Assert.That(first.Status, Is.EqualTo(ElmResponseStatus.Timeout));

        transport.Release("41 0C 1A F8\r\r>"); // late reply for 010C, arrives before the window closes
        (ElmResponseParseResult second, _) = await session.ExecuteApprovedCommandAsync(Op("010D"), Ct);

        Assert.That(second.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(second.Responders, Has.Length.EqualTo(1));
        Assert.That(second.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0D, 0x3C }));
        Assert.That(session.LateRepliesDiscarded, Is.EqualTo(1));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(transport.Written.Where(static c => c == "010D").Count(), Is.EqualTo(1));
    }

    [Test]
    public async Task ReplyNeverArrivingFaultsSessionAndNextCommandIsNotWritten()
    {
        var transport = new GatedTransport();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(100));
        await session.ConnectAsync(transport, Ct);

        (ElmResponseParseResult first, _) = await session.ExecuteApprovedCommandAsync(Op("010C"), Ct);
        Assert.That(first.Status, Is.EqualTo(ElmResponseStatus.Timeout));

        (ElmResponseParseResult second, _) = await session.ExecuteApprovedCommandAsync(Op("010D"), Ct);

        Assert.That(second.Status, Is.EqualTo(ElmResponseStatus.ProtocolError));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(transport.Written, Does.Not.Contain("010D"));
    }

    [Test]
    public async Task LateReplyAfterDrainWindowFaultsSessionAndIsNotAttributed()
    {
        var clock = new ManualElmClock();
        var transport = new GatedTransport();
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(100), clock: clock);
        await session.ConnectAsync(transport, Ct);

        (ElmResponseParseResult first, _) = await session.ExecuteApprovedCommandAsync(Op("010C"), Ct);
        Assert.That(first.Status, Is.EqualTo(ElmResponseStatus.Timeout));

        // The late reply arrives after the drain window (timeout + 100 ms) has closed. Virtual time, no sleep.
        clock.Advance(TimeSpan.FromMilliseconds(250));
        transport.Release("41 0C 1A F8\r\r>");

        (ElmResponseParseResult second, _) = await session.ExecuteApprovedCommandAsync(Op("010D"), Ct);

        Assert.That(second.Status, Is.EqualTo(ElmResponseStatus.ProtocolError));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(transport.Written, Does.Not.Contain("010D"));
        Assert.That(session.LateRepliesDiscarded, Is.Zero);
    }

    private static ElmApprovedOperation Op(string wire) =>
        ElmOperationPolicy.PolledMeasurementOperations.First(o => o.WireCommand == wire);

    /// <summary>
    /// Auto-answers the connection handshake and 010D; 010C is held until the test releases a reply.
    /// Chunks are delivered in release order, and every written command is recorded.
    /// </summary>
    private sealed class GatedTransport : IElmTextTransport
    {
        private readonly Channel<string> _chunks = Channel.CreateUnbounded<string>();
        private readonly List<string> _written = [];

        public IReadOnlyList<string> Written => _written;

        public void Release(string chunk) => _chunks.Writer.TryWrite(chunk);

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            string cmd = commandWithTerminator.Trim().TrimEnd('\r', '\n');
            _written.Add(cmd);

            switch (cmd)
            {
                case "010C":
                    break; // held: the test decides if and when this reply arrives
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
