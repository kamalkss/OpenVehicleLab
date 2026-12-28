using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// CAR-27: the broadcasts our reader passes on, recorded beside the questions and answers. They have their own clock
/// segment, because the reader's clock and the PC's clock are never aligned (ADR 0004 point 9). To compare a broadcast
/// with an answer, use the frame the answer arrived in: the reader passes that on too, stamped by the same clock.
/// </summary>
public sealed partial class ElmObservationSource
{
    internal const int BroadcastSegmentId = 2;
    internal const string BroadcastChannel = "can/car-reader/bus1";
    private const int BroadcastsPerTurn = 512;
    private static readonly TimeSpan ListenCheckInterval = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _listenFor;
    private long _broadcastFrames;
    private long _broadcastSequence;
    private long _broadcastMilliseconds;

    private bool BroadcastLimitReached => Interlocked.Read(ref _broadcastFrames) >= _session.Profile.MaxBroadcastFrames;

    private async IAsyncEnumerable<SourceEvent> ReadWithBroadcastsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        CarBroadcastLink link = _session.Broadcasts ?? throw new IOException("The car reader is not connected.");
        IAsyncEnumerator<SourceEvent> questions = (_session.Profile.ListenOnly
            ? ListenAsync(cancellationToken)
            : ReadCoreAsync(cancellationToken, CancellationToken.None)).GetAsyncEnumerator(CancellationToken.None);
        Task<bool>? next = null;
        Exception? failure = null;
        bool questionAnswered = false;
        bool started = false;
        bool finished = false;
        try
        {
            while (failure is null)
            {
                // While questions are asked, this starts after the first answer: the reader restarts its CAN controller
                // for the first question, and a recording should not begin with that gap.
                if (!started && (_session.Profile.ListenOnly || questionAnswered))
                {
                    var segment = new ClockSegment(
                        BroadcastSegmentId, $"{_session.SourceId}.broadcast", "esp32-monotonic", tickFrequencyHz: 1_000, resolutionTicks: 1);
                    yield return new ClockSegmentAnnouncement(segment);
                    failure = await TryAsync(_session.SetBroadcastsAsync(on: true)).ConfigureAwait(false);
                    started = failure is null;
                    continue;
                }

                next ??= questions.MoveNextAsync().AsTask();
                if (started)
                {
                    for (int i = 0; i < BroadcastsPerTurn && link.TryRead(out CarBroadcastItem item); i++)
                    {
                        yield return ToEvent(item);
                    }

                    if (!next.IsCompleted)
                    {
                        await Task.WhenAny(next, link.WaitAsync()).ConfigureAwait(false);
                        continue;
                    }
                }

                failure = await TryAsync(next).ConfigureAwait(false);
                bool more = failure is null && await next.ConfigureAwait(false);
                next = null;
                if (!more)
                {
                    break;
                }

                SourceEvent answer = questions.Current;
                yield return answer;
                questionAnswered |= answer is RawObservationEvent or QualityEvent && _session.State == ElmAcquisitionState.Recording;
            }

            if (started)
            {
                finished = true;
                if (_session.State == ElmAcquisitionState.Recording)
                {
                    Exception? stopFailure = await TryAsync(_session.SetBroadcastsAsync(on: false)).ConfigureAwait(false);
                    failure ??= stopFailure;
                }

                while (link.TryRead(out CarBroadcastItem item))
                {
                    yield return ToEvent(item);
                }

                if (failure is not (null or OperationCanceledException) || !link.HasEnded)
                {
                    // The reader stopped by itself or the link broke: frames after that point were never seen.
                    yield return BroadcastLoss(QualityKind.UnknownGap, "car.broadcast.stopped-early", null);
                }
            }

            if (failure is not null)
            {
                ExceptionDispatchInfo.Throw(failure);
            }
        }
        finally
        {
            if (next is not null)
            {
                await TryAsync(next).ConfigureAwait(false);
            }

            await questions.DisposeAsync().ConfigureAwait(false);
            if (started && !finished && _session.State == ElmAcquisitionState.Recording)
            {
                // The recorder stopped reading. Leave the reader quiet for the next recording.
                await TryAsync(_session.SetBroadcastsAsync(on: false)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Asks the car nothing. Once a second it asks the reader itself whether it still listens.</summary>
    private async IAsyncEnumerable<SourceEvent> ListenAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopToken);
        TimeSpan end = _session.Clock.Elapsed + _listenFor;
        while (!BroadcastLimitReached && end - _session.Clock.Elapsed is var left && left > TimeSpan.Zero)
        {
            await Task.Delay(left < ListenCheckInterval ? left : ListenCheckInterval, linked.Token).ConfigureAwait(false);
            await _session.CheckReaderStillListensAsync().ConfigureAwait(false);
        }

        yield break;
    }

    private SourceEvent ToEvent(CarBroadcastItem item)
    {
        Interlocked.Exchange(ref _broadcastMilliseconds, item.Milliseconds);
        switch (item.Kind)
        {
            case CarBroadcastItemKind.Frame:
                Interlocked.Increment(ref _broadcastFrames);
                return new RawObservationEvent(
                    new ClockTimestamp(BroadcastSegmentId, item.Milliseconds),
                    new CanRawEnvelopeV1(1, item.CanId, item.IsExtended, isRemoteRequest: false, isErrorFrame: false, item.Length, item.DataBytes()).Encode(),
                    BroadcastChannel,
                    ++_broadcastSequence);
            case CarBroadcastItemKind.ReaderLost:
                return BroadcastLoss(QualityKind.QueueOverflow, "car.broadcast.reader-lost", item.Count);
            case CarBroadcastItemKind.AppQueueFull:
                return BroadcastLoss(QualityKind.QueueOverflow, "car.broadcast.app-queue-full", item.Count);
            case CarBroadcastItemKind.ControllerRestart:
                return BroadcastLoss(QualityKind.UnknownGap, "car.broadcast.controller-restart", null);
            case CarBroadcastItemKind.CountMismatch:
                return BroadcastLoss(QualityKind.UnknownGap, "car.broadcast.count-mismatch", null);
            default:
                return BroadcastLoss(QualityKind.UnknownGap, "car.broadcast.damaged-line", null);
        }
    }

    private QualityEvent BroadcastLoss(QualityKind kind, string stage, long? count) =>
        new(new ClockTimestamp(BroadcastSegmentId, _broadcastMilliseconds), kind, stage, count, BroadcastChannel, ++_broadcastSequence);

    private static async Task<Exception?> TryAsync(Task work)
    {
        try
        {
            await work.ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ex;
        }
    }
}
