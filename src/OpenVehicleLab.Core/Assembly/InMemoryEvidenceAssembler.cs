using System.Collections.Immutable;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Assembly;

public static class InMemoryEvidenceAssembler
{
    public static async Task<AssembledEvidenceSession> AssembleAsync(
        IObservationSource source,
        AssemblyLimits? limits = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        AssemblyLimits effectiveLimits = limits ?? AssemblyLimits.Default;
        effectiveLimits.Validate();
        var segments = new Dictionary<int, RegisteredClockSegment>();
        var records = new List<AssembledRecord>();
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        long appendIndex = 0;
        long totalPayloadBytes = 0;
        OperationalOutcome outcome = OperationalOutcome.StoppedNormally;
        IAsyncEnumerator<SourceEvent>? enumerator = null;
        try
        {
            enumerator = source
                .ReadAsync(cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    outcome = OperationalOutcome.Cancelled;
                    reasons.Add("CancelledBeforeEnd");
                    break;
                }
                catch (SourceAcquisitionException sae)
                {
                    outcome = OperationalOutcome.Faulted;
                    sae.ApplyCompletenessReasons(reasons);
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    outcome = OperationalOutcome.Faulted;
                    reasons.Add("SourceFault");
                    break;
                }

                if (!moved)
                {
                    break;
                }

                SourceEvent ev = enumerator.Current;
                switch (ev)
                {
                    case ClockSegmentAnnouncement announcement:
                        RegisterSegment(
                            announcement.Segment,
                            appendIndex,
                            segments,
                            effectiveLimits.MaxClockSegments
                        );
                        break;
                    case SampleObservationEvent sampleEvent:
                        EnsureSegmentExists(sampleEvent.Timestamp.SegmentId, segments);
                        EnsureRecordLimit(records.Count, effectiveLimits.MaxRecords);
                        appendIndex = checked(appendIndex + 1);
                        records.Add(
                            new AssembledRecord(
                                appendIndex,
                                RecordKind.SyntheticSample,
                                sampleEvent.Timestamp,
                                sampleEvent.Channel,
                                sampleEvent.SourceSequence,
                                sampleEvent.Measurement,
                                null,
                                null
                            )
                        );
                        break;
                    case RawObservationEvent rawEvent:
                        EnsureSegmentExists(rawEvent.Timestamp.SegmentId, segments);
                        EnsureRecordLimit(records.Count, effectiveLimits.MaxRecords);
                        if (rawEvent.Payload.Length > source.Descriptor.MaxPayloadBytes)
                        {
                            throw new InvalidOperationException(
                                $"Raw payload length ({rawEvent.Payload.Length} bytes) exceeds source descriptor limit ({source.Descriptor.MaxPayloadBytes} bytes)."
                            );
                        }

                        totalPayloadBytes = checked(totalPayloadBytes + rawEvent.Payload.Length);
                        if (totalPayloadBytes > effectiveLimits.MaxTotalAdmittedBytes)
                        {
                            throw new InvalidOperationException(
                                $"Total admitted payload bytes ({totalPayloadBytes}) exceeds limit ({effectiveLimits.MaxTotalAdmittedBytes} bytes)."
                            );
                        }

                        appendIndex = checked(appendIndex + 1);
                        records.Add(
                            new AssembledRecord(
                                appendIndex,
                                RecordKind.RawBytes,
                                rawEvent.Timestamp,
                                rawEvent.Channel,
                                rawEvent.SourceSequence,
                                null,
                                rawEvent.Payload,
                                null
                            )
                        );
                        break;
                    case EvidenceEvent evidenceEvent:
                        EnsureSegmentExists(evidenceEvent.Timestamp.SegmentId, segments);
                        EnsureRecordLimit(records.Count, effectiveLimits.MaxRecords);
                        appendIndex = checked(appendIndex + 1);
                        records.Add(
                            new AssembledRecord(
                                appendIndex,
                                RecordKind.EvidenceRecord,
                                evidenceEvent.Timestamp,
                                evidenceEvent.Channel,
                                evidenceEvent.SourceSequence,
                                null,
                                evidenceEvent.Payload,
                                null
                            )
                        );
                        break;
                    case QualityEvent qualityEvent:
                        EnsureSegmentExists(qualityEvent.Timestamp.SegmentId, segments);
                        EnsureRecordLimit(records.Count, effectiveLimits.MaxRecords);
                        appendIndex = checked(appendIndex + 1);
                        records.Add(
                            new AssembledRecord(
                                appendIndex,
                                RecordKind.QualityEvent,
                                qualityEvent.Timestamp,
                                qualityEvent.Channel,
                                qualityEvent.SourceSequence,
                                null,
                                null,
                                qualityEvent
                            )
                        );
                        AddLossReasonIfApplicable(qualityEvent.Kind, reasons);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"Unsupported source event type '{ev.GetType().Name}'."
                        );
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = OperationalOutcome.Cancelled;
            reasons.Add("CancelledBeforeEnd");
        }
        catch (SourceAcquisitionException sae)
        {
            outcome = OperationalOutcome.Faulted;
            sae.ApplyCompletenessReasons(reasons);
        }
        finally
        {
            if (enumerator is not null)
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
        }

        CompletenessStatus completeness = CaptureCompleteness.Evaluate(
            source.Descriptor,
            records.Count(r => r.Kind is RecordKind.SyntheticSample or RecordKind.RawBytes),
            outcome,
            reasons
        );
        ImmutableArray<RegisteredClockSegment> orderedSegments =
        [
            .. segments.Values.OrderBy(s => s.Segment.SegmentId),
        ];
        return new AssembledEvidenceSession(
            RuntimeSessionId: Guid.CreateVersion7(),
            CreatedUtc: DateTimeOffset.UtcNow,
            SchemaVersion: source.Descriptor.SchemaVersion,
            Provenance: source.Descriptor.Provenance,
            ClockSegments: orderedSegments,
            Records: [.. records],
            TerminalAppendIndex: appendIndex,
            OperationalOutcome: outcome,
            Completeness: completeness,
            CompletenessReasons: [.. reasons]
        );
    }

    private static void RegisterSegment(
        ClockSegment segment,
        long currentAppendIndex,
        Dictionary<int, RegisteredClockSegment> segments,
        int maxSegments
    )
    {
        if (segments.TryGetValue(segment.SegmentId, out RegisteredClockSegment? existing))
        {
            if (existing.Segment != segment)
            {
                throw new InvalidOperationException(
                    $"Conflicting metadata for already-registered clock segment {segment.SegmentId}."
                );
            }

            return;
        }

        if (segments.Count >= maxSegments)
        {
            throw new InvalidOperationException(
                $"Clock segment count exceeds configured limit of {maxSegments} segments."
            );
        }

        segments[segment.SegmentId] = new RegisteredClockSegment(segment, currentAppendIndex);
    }

    private static void EnsureSegmentExists(
        int segmentId,
        Dictionary<int, RegisteredClockSegment> segments
    )
    {
        if (!segments.ContainsKey(segmentId))
        {
            throw new InvalidOperationException(
                $"Record references unregistered clock segment {segmentId}."
            );
        }
    }

    private static void EnsureRecordLimit(int currentCount, int maxRecords)
    {
        if (currentCount >= maxRecords)
        {
            throw new InvalidOperationException(
                $"Record count exceeds configured limit of {maxRecords} records."
            );
        }
    }

    private static void AddLossReasonIfApplicable(QualityKind kind, SortedSet<string> reasons)
    {
        switch (kind)
        {
            case QualityKind.KnownGap:
                reasons.Add("KnownSourceLoss");
                break;
            case QualityKind.UnknownGap:
                reasons.Add("UnknownSourceLoss");
                break;
            case QualityKind.QueueOverflow:
                reasons.Add("QueueOverflow");
                break;
        }
    }
}
