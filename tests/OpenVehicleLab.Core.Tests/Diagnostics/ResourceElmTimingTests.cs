using System.Diagnostics;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// F-R1: the monotonic tick stamped on an ELM observation must be sampled when the reply (or timeout) is received,
/// i.e. at the same moment as ObservedUtc, not before the query was written.
/// </summary>
[TestFixture]
public sealed class ResourceElmTimingTests
{
    private const int ReplyDelayMs = 400;

    /// <summary>Delays (or never completes) the reply to the armed command; everything else passes straight through.</summary>
    private sealed class SlowReplyTransport(IElmTextTransport inner, string slowCommand, bool neverReply) : IElmTextTransport
    {
        private bool _armed;
        private bool _slowPending;

        public void Arm() => _armed = true;

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            _slowPending = _armed && commandWithTerminator.Trim() == slowCommand;
            return inner.WriteCommandAsync(commandWithTerminator, cancellationToken);
        }

        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            if (_slowPending)
            {
                _slowPending = false;
                await Task.Delay(neverReply ? Timeout.Infinite : ReplyDelayMs, cancellationToken).ConfigureAwait(false);
            }

            return await inner.ReadChunkAsync(cancellationToken).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static async Task<(long TicksUs, long CallbackElapsedUs)> RecordSlowPollAsync(bool neverReply, TimeSpan commandTimeout)
    {
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: commandTimeout);
        var transport = new SlowReplyTransport(SyntheticElmTranscriptScenario.CreateDefaultTransport(), "010C", neverReply);
        await session.ConnectAsync(transport);
        transport.Arm();

        ElmApprovedOperation rpm = ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C");
        var testClock = new Stopwatch();
        (long Ticks, long ElapsedUs)? slow = null;
        ElmObservationSource source = session.CreateRecordingSource(
            [rpm],
            TimeSpan.Zero,
            maxCycles: 1,
            obs =>
            {
                if (obs.Operation.WireCommand == "010C")
                {
                    slow = (obs.RelativeTimestampTicks, testClock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency);
                }
            });

        testClock.Start();
        await foreach (SourceEvent _ in source.ReadAsync())
        {
        }

        await source.DisposeAsync();
        Assert.That(slow, Is.Not.Null, "The slow 010C poll must have produced an observation callback.");
        return (slow!.Value.Ticks, slow.Value.ElapsedUs);
    }

    [Test]
    public async Task ReplyObservationTickIsSampledAfterTheSlowReplyArrives()
    {
        (long ticksUs, long callbackUs) = await RecordSlowPollAsync(neverReply: false, TimeSpan.FromSeconds(5));

        // Pre-fix the tick lagged the callback by at least the 400 ms reply delay; post-fix both are the same instant
        // (allow generous scheduling slack because other agents build concurrently on this machine).
        Assert.That(callbackUs - ticksUs, Is.LessThan(200_000), $"tick={ticksUs}us callback={callbackUs}us");
        Assert.That(ticksUs, Is.GreaterThanOrEqualTo(ReplyDelayMs * 1_000L), "The tick must include the reply latency.");
    }

    [Test]
    public async Task TimeoutObservationTickIsTheTimeoutInstantNotTheRequestDispatchTime()
    {
        (long ticksUs, long callbackUs) = await RecordSlowPollAsync(neverReply: true, TimeSpan.FromMilliseconds(300));

        Assert.That(callbackUs - ticksUs, Is.LessThan(150_000), $"tick={ticksUs}us callback={callbackUs}us");
        Assert.That(ticksUs, Is.GreaterThanOrEqualTo(250_000L), "A 300 ms timeout must be reflected in the tick.");
    }
}
