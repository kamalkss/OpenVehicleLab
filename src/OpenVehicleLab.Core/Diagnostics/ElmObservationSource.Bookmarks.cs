using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Moments marked while recording: by the person, or by the source when a fault code is first seen or the warning light
/// changes. They are saved between the readings. Marking asks the car nothing and waits for nothing.
/// </summary>
public sealed partial class ElmObservationSource
{
    /// <summary>Guarded by itself: a mark can come from another thread than the reading.</summary>
    private readonly Queue<(EventBookmarkKind Kind, string? Note, long Ticks, long BroadcastMilliseconds)> _marks = new();
    private readonly HashSet<string> _seenCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _lamps = new(StringComparer.Ordinal);
    private int _markCount;
    private volatile bool _reading;

    /// <summary>
    /// Marks this moment of the recording. Safe to call from any thread. False when nothing is being recorded or the
    /// recording already has <see cref="EventBookmarkRecord.MaxBookmarksPerSession"/> marks.
    /// </summary>
    public bool MarkEvent(EventBookmarkKind kind, string? note = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of bookmark.");
        }

        return _reading && AddMark(kind, note, Ticks(new OriginElmClock(_session.Clock, _session.TimelineOrigin)));
    }

    private static long Ticks(OriginElmClock clock) => clock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);

    private bool AddMark(EventBookmarkKind kind, string? note, long ticks)
    {
        if (Volatile.Read(ref _markCount) >= EventBookmarkRecord.MaxBookmarksPerSession
            || Interlocked.Increment(ref _markCount) > EventBookmarkRecord.MaxBookmarksPerSession)
        {
            return false;
        }

        lock (_marks)
        {
            _marks.Enqueue((kind, note, ticks, Interlocked.Read(ref _broadcastMilliseconds)));
        }

        return true;
    }

    private void MarkNewCodes(ObdDtcParseResult codes, long ticks)
    {
        foreach (ParsedDiagnosticTroubleCode code in codes.Codes.IsDefault ? [] : codes.Codes)
        {
            string name = $"{code.DisplayCode} {code.StatusCategory}";
            if (_seenCodes.Count < EventBookmarkRecord.MaxBookmarksPerSession && _seenCodes.Add(name))
            {
                AddMark(EventBookmarkKind.AutoDtcAppeared, name, ticks);
            }
        }
    }

    private void MarkLampChange(string? module, ReadOnlySpan<byte> reply, long ticks)
    {
        if (reply.Length < 3 || reply[0] != 0x41 || reply[1] != 0x01)
        {
            return;
        }

        bool on = (reply[2] & 0x80) != 0;
        string key = module ?? string.Empty;
        if (_lamps.TryGetValue(key, out bool before) && before != on)
        {
            AddMark(EventBookmarkKind.AutoMilChanged, on ? "on" : "off", ticks);
        }

        _lamps[key] = on;
    }

    private async IAsyncEnumerable<SourceEvent> WithBookmarksAsync(
        IAsyncEnumerable<SourceEvent> events, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The PC's clock when questions are asked; a listening recording has only the reader's clock.
        int? clock = null;
        ExceptionDispatchInfo? failure = null;
        IAsyncEnumerator<SourceEvent> source = events.GetAsyncEnumerator(cancellationToken);
        _reading = true;
        try
        {
            while (true)
            {
                try
                {
                    if (!await source.MoveNextAsync().ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Marks made just before Stop or a lost link are still saved.
                    failure = ExceptionDispatchInfo.Capture(ex);
                    break;
                }

                SourceEvent next = source.Current;
                if (next is ClockSegmentAnnouncement announced)
                {
                    clock = clock == 1 ? 1 : announced.Segment.SegmentId;
                }
                else
                {
                    foreach (SourceEvent mark in TakeMarks(clock))
                    {
                        yield return mark;
                    }
                }

                yield return next;
            }

            _reading = false;
            foreach (SourceEvent mark in TakeMarks(clock))
            {
                yield return mark;
            }

            failure?.Throw();
        }
        finally
        {
            _reading = false;
            await source.DisposeAsync().ConfigureAwait(false);
        }
    }

    private IEnumerable<SourceEvent> TakeMarks(int? clock)
    {
        while (clock is int segment)
        {
            (EventBookmarkKind Kind, string? Note, long Ticks, long BroadcastMilliseconds) mark;
            lock (_marks)
            {
                if (!_marks.TryDequeue(out mark))
                {
                    yield break;
                }
            }

            yield return new EvidenceEvent(
                new ClockTimestamp(segment, segment == BroadcastSegmentId ? mark.BroadcastMilliseconds : mark.Ticks),
                EventBookmarkRecord.Encode(mark.Kind, mark.Note),
                EventBookmarkRecord.Channel);
        }
    }
}
