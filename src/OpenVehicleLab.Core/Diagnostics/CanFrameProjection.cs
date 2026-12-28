using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Read-only projection of committed <c>ovl.can.raw.v1</c> records. It never mutates evidence and never decodes
/// frame bytes into signals. Each frame keeps its original append index, so skipped neighbours (evidence records,
/// quality events, unreadable envelopes) leave visible gaps instead of being renumbered.
/// </summary>
public sealed class CanFrameProjection
{
    public const int MaxPageSize = 500;
    private const string CanRawFamilyPrefix = "ovl.can.raw.";

    private readonly CanFrameRow[] _rows;
    private readonly CanSequenceObservation[] _sequenceObservations;

    private CanFrameProjection(
        CanFrameProjectionSummary summary,
        long firstRow,
        CanFrameRow[] rows,
        CanSequenceObservation[] sequenceObservations)
    {
        Summary = summary;
        FirstRow = firstRow;
        _rows = rows;
        _sequenceObservations = sequenceObservations;
    }

    public CanFrameProjectionSummary Summary { get; }

    /// <summary>Position, among all frame rows of the session, of the first retained row.</summary>
    public long FirstRow { get; }

    /// <summary>Retained rows in ascending append order. At most <see cref="CanFrameProjectionOptions.MaxRetainedRows"/>.</summary>
    public IReadOnlyList<CanFrameRow> Rows => _rows;

    /// <summary>Retained sequence observations in ascending append order. At most <see cref="CanFrameProjectionOptions.MaxSequenceObservations"/>.</summary>
    public IReadOnlyList<CanSequenceObservation> SequenceObservations => _sequenceObservations;

    /// <summary>Reads the whole committed snapshot once. The caller keeps ownership of <paramref name="reader"/>.</summary>
    public static async Task<CanFrameProjection> BuildAsync(
        ICommittedEvidenceReader reader,
        CanFrameProjectionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        CanFrameProjectionOptions limits = options ?? new CanFrameProjectionOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxRetainedRows, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxKeys, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxEvidenceIndices, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxSequenceObservations, 0);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.FirstRetainedRow, 0);

        EvidenceSnapshotHeader header = reader.Header;
        CanSequenceFixtureContext? sequenceContext = !limits.EnableBenchSequenceDecoder
            ? null
            : header.Provenance.Origin != Evidence.EvidenceOrigin.Synthetic
                ? new CanSequenceFixtureContext(header.Provenance.Origin, limits.SequenceContext?.FixtureId ?? string.Empty)
                : limits.SequenceContext ?? CanSequenceFixtureContext.BenchGenerator;
        var sequenceAccumulator = new CanSequenceDecoder.SequenceAccumulator(sequenceContext, limits.MaxSequenceObservations);
        var frequencies = new Dictionary<int, long>();
        foreach (RegisteredClockSegment registered in header.ClockSegments)
        {
            frequencies[registered.Segment.SegmentId] = registered.Segment.TickFrequencyHz;
        }

        using var hasher = new CanonicalEvidenceStreamHasher(header);
        var keys = new Dictionary<CanFrameKey, KeyAccumulator>();
        var keyOrder = new List<KeyAccumulator>();
        var rows = new List<CanFrameRow>();
        var evidenceIndices = ImmutableArray.CreateBuilder<long>();
        long recordCount = 0, valid = 0, invalid = 0, unsupported = 0, errors = 0, evidence = 0, gaps = 0, other = 0;
        long keyOverflow = 0, disruptions = 0, frameRows = 0;
        long firstRow = limits.SeekAppendIndex is null ? limits.FirstRetainedRow : 0;

        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.WriteRecord(record);
            recordCount++;

            if (record.Kind == RecordKind.QualityEvent)
            {
                if (record.Quality is { Kind: QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow })
                {
                    gaps++;
                    disruptions++;
                }
                else
                {
                    other++;
                }

                continue;
            }

            if (record.Kind == RecordKind.EvidenceRecord)
            {
                evidence++;
                if (evidenceIndices.Count < limits.MaxEvidenceIndices)
                {
                    evidenceIndices.Add(record.AppendIndex);
                }

                continue;
            }

            if (record.Kind != RecordKind.RawBytes
                || record.RawPayload is null
                || !record.RawPayload.FormatId.StartsWith(CanRawFamilyPrefix, StringComparison.Ordinal))
            {
                other++;
                continue;
            }

            CanFrameRow row = CreateRow(header.SessionId, record, out CanRawEnvelopeV1? envelope);
            sequenceAccumulator.Observe(row);
            switch (row.Validity)
            {
                case CanFrameValidity.InvalidEnvelope:
                    invalid++;
                    disruptions++;
                    break;
                case CanFrameValidity.UnsupportedFormat:
                    unsupported++;
                    disruptions++;
                    break;
                default:
                    valid++;
                    break;
            }

            if (envelope is { IsErrorFrame: true })
            {
                errors++;
            }
            else if (envelope is not null && row.Key is { } key)
            {
                if (keys.TryGetValue(key, out KeyAccumulator? existing))
                {
                    existing.Add(record, envelope, disruptions);
                }
                else if (keys.Count < limits.MaxKeys)
                {
                    frequencies.TryGetValue(key.SegmentId, out long frequency);
                    var created = new KeyAccumulator(key, frequency);
                    created.Add(record, envelope, disruptions);
                    keys.Add(key, created);
                    keyOrder.Add(created);
                }
                else
                {
                    keyOverflow++;
                }
            }

            // While seeking, a full block that ends before the wanted record is let go and the next one starts.
            if (limits.SeekAppendIndex is { } wanted && record.AppendIndex <= wanted && rows.Count == limits.MaxRetainedRows)
            {
                firstRow += rows.Count;
                rows.Clear();
            }

            if (frameRows >= firstRow && rows.Count < limits.MaxRetainedRows)
            {
                rows.Add(row);
            }

            frameRows++;
        }

        CanSequenceProjectionResult sequenceResult = sequenceAccumulator.Build();
        var summary = new CanFrameProjectionSummary(
            header.SessionId,
            header.Provenance.Origin,
            header.Provenance.Verification,
            header.CommitCursor,
            recordCount,
            valid,
            invalid,
            unsupported,
            errors,
            evidence,
            evidenceIndices.ToImmutable(),
            gaps,
            other,
            frameRows - rows.Count,
            keyOverflow,
            [.. keyOrder.Select(static k => k.ToSummary())],
            hasher.Complete(cancellationToken),
            sequenceResult.Summary);
        return new CanFrameProjection(summary, firstRow, [.. rows], [.. sequenceResult.Observations]);
    }

    /// <summary>Returns up to <paramref name="count"/> retained rows starting at row position <paramref name="offset"/>.</summary>
    public CanFramePage Page(int offset, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxPageSize);
        if (offset >= _rows.Length)
        {
            return new CanFramePage(offset, _rows.Length, []);
        }

        return new CanFramePage(offset, _rows.Length, new ArraySegment<CanFrameRow>(_rows, offset, Math.Min(count, _rows.Length - offset)));
    }

    /// <summary>Finds a retained row by its original append index.</summary>
    public bool TryGetRowByAppendIndex(long appendIndex, out CanFrameRow? row)
    {
        int low = 0, high = _rows.Length - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            long candidate = _rows[mid].AppendIndex;
            if (candidate == appendIndex)
            {
                row = _rows[mid];
                return true;
            }

            if (candidate < appendIndex)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        row = null;
        return false;
    }

    /// <summary>Finds a retained sequence observation by its exact source row append index.</summary>
    public bool TryGetSequenceObservationByAppendIndex(long appendIndex, out CanSequenceObservation? observation)
    {
        int low = 0, high = _sequenceObservations.Length - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            long candidate = _sequenceObservations[mid].AppendIndex;
            if (candidate == appendIndex)
            {
                observation = _sequenceObservations[mid];
                return true;
            }

            if (candidate < appendIndex)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        observation = null;
        return false;
    }

    /// <summary>Row position of the retained row at <paramref name="appendIndex"/>, or -1. Used to open the page that contains it.</summary>
    public int IndexOfAppendIndex(long appendIndex)
    {
        int low = 0, high = _rows.Length - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) / 2);
            long candidate = _rows[mid].AppendIndex;
            if (candidate == appendIndex)
            {
                return mid;
            }

            if (candidate < appendIndex)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return -1;
    }

    private static CanFrameRow CreateRow(string sessionId, AssembledRecord record, out CanRawEnvelopeV1? envelope)
    {
        envelope = null;
        string format = record.RawPayload!.FormatId;
        CanFrameValidity validity;
        string? reason = null;
        CanFrameKey? key = null;

        if (!string.Equals(format, CanRawEnvelopeV1.FormatId, StringComparison.Ordinal))
        {
            validity = CanFrameValidity.UnsupportedFormat;
            reason = $"unsupported raw CAN format '{format}'";
        }
        else
        {
            try
            {
                envelope = CanRawEnvelopeV1.Decode(record.RawPayload);
                validity = CanFrameValidity.Valid;
                key = new CanFrameKey(
                    sessionId,
                    record.Timestamp.SegmentId,
                    envelope.BusId,
                    envelope.IsExtended,
                    envelope.CanId,
                    envelope.IsErrorFrame ? CanFrameType.Error : envelope.IsRemoteRequest ? CanFrameType.RemoteRequest : CanFrameType.Data);
            }
            catch (InvalidDataException ex)
            {
                validity = CanFrameValidity.InvalidEnvelope;
                reason = ex.Message;
            }
        }

        return new CanFrameRow(
            sessionId,
            record.AppendIndex,
            record.Timestamp.SegmentId,
            record.Timestamp.Ticks,
            record.SourceSequence,
            record.Channel,
            validity,
            reason,
            format,
            record.RawPayload.Length,
            envelope,
            key,
            record.RawPayload.Bytes.Length <= CanFrameRow.MaxRetainedPayloadBytes
                ? record.RawPayload.Bytes
                : record.RawPayload.Bytes.AsSpan(0, CanFrameRow.MaxRetainedPayloadBytes).ToImmutableArray());
    }

    private sealed class KeyAccumulator(CanFrameKey key, long tickFrequencyHz)
    {
        private long _count;
        private long _firstAppend;
        private long _lastAppend;
        private long _firstTicks;
        private long _lastTicks;
        private long _disruptionsAtLast;
        private bool _incomplete;
        private byte _lastDlc;
        private ReadOnlyMemory<byte> _lastData = ReadOnlyMemory<byte>.Empty;

        public void Add(AssembledRecord record, CanRawEnvelopeV1 envelope, long disruptions)
        {
            if (_count == 0)
            {
                _firstAppend = record.AppendIndex;
                _firstTicks = record.Timestamp.Ticks;
            }
            else if (disruptions != _disruptionsAtLast)
            {
                _incomplete = true;
            }

            _count++;
            _lastAppend = record.AppendIndex;
            _lastTicks = record.Timestamp.Ticks;
            _disruptionsAtLast = disruptions;
            _lastDlc = envelope.Dlc;
            _lastData = envelope.Data.ToArray();
        }

        public CanFrameKeySummary ToSummary() => new(
            key,
            _count,
            _firstAppend,
            _lastAppend,
            _firstTicks,
            _lastTicks,
            tickFrequencyHz,
            CanObservedRate.Compute(_count, _firstTicks, _lastTicks, tickFrequencyHz, _incomplete, "recorded gap or unreadable record inside the observed span"),
            _lastDlc,
            _lastData);
    }
}
