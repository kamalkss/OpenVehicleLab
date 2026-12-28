using System.Diagnostics;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Coordinates bounded streaming acquisition, validation, batching, atomic SQLite commits,
/// fault propagation, graceful draining under an independent cleanup deadline, and truthful finalization.
/// </summary>
public static class RecordingCoordinator
{
    private const long MetadataOverheadBytes = RecordingOptions.MetadataOverheadBytes;

    public static async Task<RecordingResult> RecordAsync(
        IObservationSource source,
        ISessionStore store,
        RecordingOptions? options = null,
        string? sessionId = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(store);
        RecordingOptions effectiveOptions = options ?? RecordingOptions.Default;
        effectiveOptions.Validate();
        string effectiveSessionId = string.IsNullOrWhiteSpace(sessionId)
            ? Guid.CreateVersion7().ToString("N")
            : sessionId;
        var init = new SessionInitRequest(
            effectiveSessionId,
            source.Descriptor.SchemaVersion,
            source.Descriptor.Provenance,
            DateTimeOffset.UtcNow,
            effectiveOptions
        );
        // Persist initial Incomplete / Created session BEFORE reading the source.
        ISessionWriter writer = await store
            .CreateSessionAsync(init, cancellationToken)
            .ConfigureAwait(false);
        using var ingress = new BoundedEvidenceIngress(
            effectiveOptions.QueueCapacity,
            effectiveOptions.MaxQueuedAndInFlightBytes
        );
        using var intakeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        var writerStateLock = new object();
        var writerReasons = new SortedSet<string>(StringComparer.Ordinal);
        long committedCursor = 0;
        int committedObservations = 0;
        int committedQualityEvents = 0;
        int committedSegments = 0;
        long knownLostCount = 0;
        bool hasUnknownLoss = false;
        bool sourceHasUnknownLoss = false;
        int hasAmbiguousCommit = 0;
        int writerFaulted = 0;
        string? failureDetail = null;
        OperationalOutcome outcome = OperationalOutcome.StoppedNormally;
        RuntimeSessionState finalState = RuntimeSessionState.Finalized;
        try
        {
            await writer.MarkRecordingAsync(cancellationToken).ConfigureAwait(false);
            Task writerTask = Task.Run(
                async () =>
                {
                    var pendingSegments = new List<RegisteredClockSegment>();
                    var pendingRecords = new List<AssembledRecord>();
                    long batchPayloadBytes = 0;
                    long batchReservedBytes = 0;
                    var batchTimer = Stopwatch.StartNew();
                    async Task FlushAsync(CancellationToken flushToken)
                    {
                        if (pendingSegments.Count == 0 && pendingRecords.Count == 0)
                        {
                            return;
                        }

                        var batch = new EvidenceBatch(
                            Volatile.Read(ref committedCursor),
                            [.. pendingSegments],
                            [.. pendingRecords],
                            batchPayloadBytes
                        );
                        try
                        {
                            CommitReceipt receipt = await writer
                                .AppendBatchAsync(batch, flushToken)
                                .ConfigureAwait(false);
                            bool receiptValid;
                            if (batch.Records.Count == 0)
                            {
                                // Clock-segment-only batch must NOT advance the record cursor.
                                receiptValid =
                                    receipt.ExpectedPreviousCursor == batch.ExpectedPreviousCursor
                                    && receipt.CommittedRecordCount == 0
                                    && receipt.FirstAppendIndex == batch.ExpectedPreviousCursor
                                    && receipt.LastCommittedAppendIndex == batch.ExpectedPreviousCursor;
                            }
                            else
                            {
                                long expectedLast = checked(batch.ExpectedPreviousCursor + batch.Records.Count);
                                receiptValid =
                                    receipt.ExpectedPreviousCursor == batch.ExpectedPreviousCursor
                                    && receipt.CommittedRecordCount == batch.Records.Count
                                    && receipt.FirstAppendIndex == batch.Records[0].AppendIndex
                                    && receipt.LastCommittedAppendIndex == batch.Records[^1].AppendIndex
                                    && receipt.LastCommittedAppendIndex == expectedLast;
                            }

                            if (!receiptValid)
                            {
                                Volatile.Write(ref hasAmbiguousCommit, 1);
                                lock (writerStateLock)
                                {
                                    writerReasons.Add("UnknownTail");
                                }

                                throw new InvalidOperationException(
                                    $"Contradictory CommitReceipt from writer (prev={receipt.ExpectedPreviousCursor}, first={receipt.FirstAppendIndex}, last={receipt.LastCommittedAppendIndex}, count={receipt.CommittedRecordCount}, expectedPrev={batch.ExpectedPreviousCursor}, expectedCount={batch.Records.Count})."
                                );
                            }

                            lock (writerStateLock)
                            {
                                committedCursor = receipt.LastCommittedAppendIndex;
                                committedSegments += pendingSegments.Count;
                                foreach (AssembledRecord rec in pendingRecords)
                                {
                                    if (
                                        rec.Kind
                                        is RecordKind.SyntheticSample
                                            or RecordKind.RawBytes
                                    )
                                    {
                                        committedObservations++;
                                    }
                                    else if (
                                        rec.Kind == RecordKind.QualityEvent
                                        && rec.Quality is not null
                                    )
                                    {
                                        committedQualityEvents++;
                                        TrackQualityLoss(
                                            rec.Quality,
                                            writerReasons,
                                            ref knownLostCount,
                                            ref hasUnknownLoss
                                        );
                                    }
                                }
                            }
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            // An exception during AppendBatchAsync may occur after SQLite committed
                            // (ambiguous acknowledgement). Do not assume rollback.
                            Volatile.Write(ref hasAmbiguousCommit, 1);
                            lock (writerStateLock)
                            {
                                writerReasons.Add("UnknownTail");
                            }

                            throw;
                        }
                        finally
                        {
                            long toRelease = batchReservedBytes;
                            pendingSegments.Clear();
                            pendingRecords.Clear();
                            batchPayloadBytes = 0;
                            batchReservedBytes = 0;
                            batchTimer.Restart();
                            ingress.ReleaseBytes(toRelease);
                        }
                    }

                    try
                    {
                        while (await ingress.Reader.WaitToReadAsync().ConfigureAwait(false))
                        {
                            while (ingress.Reader.TryRead(out AdmittedItem? item))
                            {
                                long nextRecordBytes = item.Record is not null
                                    ? EstimatePayloadBytes(item.Record)
                                    : 0;
                                bool wouldExceedRecordLimit =
                                    item.Record is not null
                                    && pendingRecords.Count >= effectiveOptions.BatchRecordLimit;
                                bool wouldExceedByteLimit =
                                    pendingRecords.Count > 0
                                    && checked(batchPayloadBytes + nextRecordBytes)
                                        > effectiveOptions.BatchByteLimit;
                                if (wouldExceedRecordLimit || wouldExceedByteLimit)
                                {
                                    using var preFlushCts = new CancellationTokenSource(
                                        effectiveOptions.CleanupDeadline
                                    );
                                    await FlushAsync(preFlushCts.Token).ConfigureAwait(false);
                                }

                                if (item.ClockSegment is not null)
                                {
                                    pendingSegments.Add(item.ClockSegment);
                                }

                                if (item.Record is not null)
                                {
                                    pendingRecords.Add(item.Record);
                                    batchPayloadBytes = checked(
                                        batchPayloadBytes + nextRecordBytes
                                    );
                                }

                                batchReservedBytes = checked(
                                    batchReservedBytes + item.ReservedBytes
                                );
                                bool hitRecordLimit =
                                    pendingRecords.Count >= effectiveOptions.BatchRecordLimit;
                                bool hitByteLimit =
                                    batchPayloadBytes >= effectiveOptions.BatchByteLimit;
                                bool hitAgeLimit =
                                    batchTimer.Elapsed >= effectiveOptions.MaxBatchAge;
                                if (hitRecordLimit || hitByteLimit || hitAgeLimit)
                                {
                                    using var batchCts = new CancellationTokenSource(
                                        effectiveOptions.CleanupDeadline
                                    );
                                    await FlushAsync(batchCts.Token).ConfigureAwait(false);
                                }
                            }

                            if (pendingSegments.Count > 0 || pendingRecords.Count > 0)
                            {
                                using var batchCts = new CancellationTokenSource(
                                    effectiveOptions.CleanupDeadline
                                );
                                await FlushAsync(batchCts.Token).ConfigureAwait(false);
                            }
                        }

                        using var finalFlushCts = new CancellationTokenSource(
                            effectiveOptions.CleanupDeadline
                        );
                        await FlushAsync(finalFlushCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Volatile.Write(ref writerFaulted, 1);
                        ingress.FaultConsumer(ex);
                        try
                        {
                            intakeCts.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Coordinator already exited after drain timeout and disposed intakeCts.
                        }

                        throw;
                    }
                },
                CancellationToken.None
            );
            // Producer loop: read incrementally from source, validate, assign append index, enqueue with backpressure.
            var registeredSegments = new Dictionary<int, ClockSegment>();
            long nextAppendIndex = 0;
            IAsyncEnumerator<SourceEvent>? enumerator = null;
            try
            {
                enumerator = source.ReadAsync(intakeCts.Token).GetAsyncEnumerator(intakeCts.Token);
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            outcome = OperationalOutcome.Cancelled;
                            reasons.Add("CancelledBeforeEnd");
                            reasons.Add("UnknownTail");
                        }
                        else if (Volatile.Read(ref writerFaulted) != 0 || writerTask.IsFaulted)
                        {
                            outcome = OperationalOutcome.Faulted;
                            reasons.Add("StorageFailure");
                        }
                        else
                        {
                            outcome = OperationalOutcome.Faulted;
                            reasons.Add("SourceFault");
                        }

                        break;
                    }
                    catch (SourceAcquisitionException sae)
                    {
                        outcome = OperationalOutcome.Faulted;
                        sae.ApplyCompletenessReasons(reasons);
                        sourceHasUnknownLoss |= sae.HasUnknownLoss;
                        failureDetail = sae.Message;
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        outcome = OperationalOutcome.Faulted;
                        reasons.Add("SourceFault");
                        failureDetail = ex.Message;
                        break;
                    }

                    if (!moved)
                    {
                        break;
                    }

                    SourceEvent ev = enumerator.Current;
                    AdmittedItem? admitted;
                    try
                    {
                        admitted = ValidateAndAdmit(
                            ev,
                            source.Descriptor.MaxPayloadBytes,
                            effectiveOptions.MaxIndividualPayloadBytes,
                            registeredSegments,
                            ref nextAppendIndex
                        );
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        outcome = OperationalOutcome.Faulted;
                        reasons.Add("SourceFault");
                        failureDetail = ex.Message;
                        break;
                    }

                    if (admitted is null)
                    {
                        continue;
                    }

                    try
                    {
                        await ingress.EnqueueAsync(admitted, intakeCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            outcome = OperationalOutcome.Cancelled;
                            reasons.Add("CancelledBeforeEnd");
                            reasons.Add("UnknownTail");
                        }
                        else
                        {
                            outcome = OperationalOutcome.Faulted;
                            reasons.Add("StorageFailure");
                        }

                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        outcome = OperationalOutcome.Faulted;
                        reasons.Add("StorageFailure");
                        failureDetail = ex.Message;
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                outcome = OperationalOutcome.Cancelled;
                reasons.Add("CancelledBeforeEnd");
                reasons.Add("UnknownTail");
            }
            catch (SourceAcquisitionException sae)
            {
                outcome = OperationalOutcome.Faulted;
                sae.ApplyCompletenessReasons(reasons);
                sourceHasUnknownLoss |= sae.HasUnknownLoss;
                failureDetail ??= sae.Message;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                outcome = OperationalOutcome.Faulted;
                reasons.Add(Volatile.Read(ref writerFaulted) != 0 ? "StorageFailure" : "SourceFault");
                failureDetail ??= ex.Message;
            }
            finally
            {
                try
                {
                    if (enumerator is not null)
                    {
                        await enumerator.DisposeAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    reasons.Add("SourceCleanupFailure");
                    if (outcome == OperationalOutcome.StoppedNormally)
                    {
                        outcome = OperationalOutcome.Faulted;
                    }

                    failureDetail ??= $"Enumerator disposal failed: {ex.Message}";
                }
            }

            // Close ingress and drain under independent bounded cleanup deadline.
            ingress.CompleteWriter();
            bool drainTimedOut = false;
            using var drainCts = new CancellationTokenSource(effectiveOptions.CleanupDeadline);
            Task completedWriter = await Task.WhenAny(
                    writerTask,
                    Task.Delay(Timeout.Infinite, drainCts.Token)
                )
                .ConfigureAwait(false);
            if (completedWriter != writerTask)
            {
                drainTimedOut = true;
                outcome = OperationalOutcome.Faulted;
                finalState = RuntimeSessionState.Faulted;
                reasons.Add("IncompleteFinalization");
                reasons.Add("UnknownTail");
                string timeoutMsg =
                    $"Writer drain exceeded cleanup deadline ({effectiveOptions.CleanupDeadline.TotalSeconds:F1}s).";
                failureDetail ??= timeoutMsg;
                intakeCts.Cancel();
                _ = writerTask.ContinueWith(
                    static t => _ = t.Exception,
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default
                );
            }
            else if (writerTask.IsFaulted)
            {
                Exception root =
                    writerTask.Exception?.GetBaseException()
                    ?? new InvalidOperationException("Writer task faulted.");
                outcome = OperationalOutcome.Faulted;
                finalState = RuntimeSessionState.Faulted;
                reasons.Add("StorageFailure");
                failureDetail = root.Message;
            }
            else
            {
                await writerTask.ConfigureAwait(false);
            }

            long snapCursor;
            int snapObservations;
            int snapQualityEvents;
            int snapSegments;
            long snapKnownLost;
            bool snapUnknownLoss;
            lock (writerStateLock)
            {
                reasons.UnionWith(writerReasons);
                snapCursor = committedCursor;
                snapObservations = committedObservations;
                snapQualityEvents = committedQualityEvents;
                snapSegments = committedSegments;
                snapKnownLost = knownLostCount;
                snapUnknownLoss = hasUnknownLoss;
            }

            CompletenessStatus completeness = CaptureCompleteness.Evaluate(
                source.Descriptor, snapObservations, outcome, reasons
            );
            if (outcome == OperationalOutcome.Faulted)
            {
                finalState = RuntimeSessionState.Faulted;
            }

            // Do not attempt terminal finalization while an active writer task has not terminated;
            // leave conservative unfinalized/incomplete state for explicit crash recovery.
            bool finalizationConfirmed = false;
            RuntimeSessionState? confirmedPersistedState = null;
            bool ambiguousCommit = Volatile.Read(ref hasAmbiguousCommit) != 0;
            if (!drainTimedOut)
            {
                var finalization = new SessionFinalization(
                    finalState,
                    outcome,
                    completeness,
                    [.. reasons]
                );
                try
                {
                    using var finalizeCts = new CancellationTokenSource(
                        effectiveOptions.CleanupDeadline
                    );
                    await writer.FinalizeAsync(finalization, finalizeCts.Token).ConfigureAwait(false);
                    finalizationConfirmed = true;
                    confirmedPersistedState = finalization.TerminalState;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    finalState = RuntimeSessionState.Faulted;
                    outcome = OperationalOutcome.Faulted;
                    completeness = CompletenessStatus.Incomplete;
                    reasons.Add("IncompleteFinalization");
                    failureDetail ??= $"Finalization failed: {ex.Message}";
                }
            }

            // Reconcile progress confidence explicitly:
            // - Drain timeout => Unreconciled (writer operation may still be active; do not claim reconciled).
            // - Ambiguous commit + clean writer exit + ISessionInspector succeeds => ReconciledFromStore.
            // - Ambiguous commit without inspector or failed inspection => Unreconciled.
            // - Otherwise => Acknowledged.
            RecordingProgressConfidence progressConfidence;
            if (drainTimedOut)
            {
                progressConfidence = RecordingProgressConfidence.Unreconciled;
            }
            else if (ambiguousCommit)
            {
                if (store is ISessionInspector inspector)
                {
                    try
                    {
                        using var inspectCts = new CancellationTokenSource(effectiveOptions.CleanupDeadline);
                        SessionInspectionSnapshot inspected = await inspector
                            .InspectAsync(writer.SessionId, inspectCts.Token)
                            .ConfigureAwait(false);
                        snapCursor = inspected.CommitCursor;
                        snapObservations = inspected.ObservationCount;
                        snapQualityEvents = inspected.QualityEventCount;
                        snapSegments = inspected.ClockSegmentCount;
                        snapKnownLost = inspected.KnownLostCount;
                        snapUnknownLoss |= inspected.HasUnknownLoss;
                        confirmedPersistedState = inspected.RuntimeState;
                        progressConfidence = RecordingProgressConfidence.ReconciledFromStore;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        reasons.Add("UnknownTail");
                        failureDetail ??= $"Ambiguous commit reconciliation failed: {ex.Message}";
                        progressConfidence = RecordingProgressConfidence.Unreconciled;
                    }
                }
                else
                {
                    reasons.Add("UnknownTail");
                    progressConfidence = RecordingProgressConfidence.Unreconciled;
                }
            }
            else
            {
                progressConfidence = RecordingProgressConfidence.Acknowledged;
            }

            return new RecordingResult(
                writer.SessionId,
                finalState,
                outcome,
                completeness,
                [.. reasons],
                snapCursor,
                snapObservations,
                snapQualityEvents,
                snapSegments,
                snapKnownLost,
                snapUnknownLoss
                    || sourceHasUnknownLoss
                    || reasons.Contains("UnknownTail")
                    || reasons.Contains("UnknownSourceLoss"),
                failureDetail,
                finalizationConfirmed,
                confirmedPersistedState,
                ambiguousCommit,
                progressConfidence
            );
        }
        finally
        {
            await writer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static AdmittedItem? ValidateAndAdmit(
        SourceEvent ev,
        int sourceMaxPayloadBytes,
        int optionsMaxPayloadBytes,
        Dictionary<int, ClockSegment> registeredSegments,
        ref long nextAppendIndex
    )
    {
        switch (ev)
        {
            case ClockSegmentAnnouncement announcement:
                if (
                    registeredSegments.TryGetValue(
                        announcement.Segment.SegmentId,
                        out ClockSegment? existing
                    )
                )
                {
                    if (existing != announcement.Segment)
                    {
                        throw new InvalidOperationException(
                            $"Conflicting metadata for already-registered clock segment {announcement.Segment.SegmentId}."
                        );
                    }

                    return null;
                }

                if (registeredSegments.Count >= EvidenceLimits.DefaultMaxClockSegments)
                {
                    throw new InvalidOperationException("Clock segment count exceeds the supported session limit.");
                }

                registeredSegments[announcement.Segment.SegmentId] = announcement.Segment;
                return new AdmittedItem(
                    new RegisteredClockSegment(announcement.Segment, nextAppendIndex),
                    null,
                    MetadataOverheadBytes
                );
            case SampleObservationEvent sample:
                EnsureRegistered(sample.Timestamp.SegmentId, registeredSegments);
                nextAppendIndex = checked(nextAppendIndex + 1);
                var sampleRec = new AssembledRecord(
                    nextAppendIndex,
                    RecordKind.SyntheticSample,
                    sample.Timestamp,
                    sample.Channel,
                    sample.SourceSequence,
                    sample.Measurement,
                    null,
                    null
                );
                return new AdmittedItem(
                    null,
                    sampleRec,
                    checked(MetadataOverheadBytes + EstimatePayloadBytes(sampleRec))
                );
            case RawObservationEvent raw:
                EnsureRegistered(raw.Timestamp.SegmentId, registeredSegments);
                int maxAllowed = Math.Min(sourceMaxPayloadBytes, optionsMaxPayloadBytes);
                if (raw.Payload.Length > maxAllowed)
                {
                    throw new InvalidOperationException(
                        $"Raw payload length ({raw.Payload.Length} bytes) exceeds limit ({maxAllowed} bytes)."
                    );
                }

                nextAppendIndex = checked(nextAppendIndex + 1);
                var rawRec = new AssembledRecord(
                    nextAppendIndex,
                    RecordKind.RawBytes,
                    raw.Timestamp,
                    raw.Channel,
                    raw.SourceSequence,
                    null,
                    raw.Payload,
                    null
                );
                return new AdmittedItem(
                    null,
                    rawRec,
                    checked(MetadataOverheadBytes + raw.Payload.Length)
                );
            case EvidenceEvent evidence:
                EnsureRegistered(evidence.Timestamp.SegmentId, registeredSegments);
                int maxEvidenceAllowed = Math.Min(sourceMaxPayloadBytes, optionsMaxPayloadBytes);
                if (evidence.Payload.Length > maxEvidenceAllowed)
                {
                    throw new InvalidOperationException(
                        $"Evidence payload length ({evidence.Payload.Length} bytes) exceeds limit ({maxEvidenceAllowed} bytes)."
                    );
                }

                nextAppendIndex = checked(nextAppendIndex + 1);
                var evidenceRec = new AssembledRecord(
                    nextAppendIndex,
                    RecordKind.EvidenceRecord,
                    evidence.Timestamp,
                    evidence.Channel,
                    evidence.SourceSequence,
                    null,
                    evidence.Payload,
                    null
                );
                return new AdmittedItem(
                    null,
                    evidenceRec,
                    checked(MetadataOverheadBytes + evidence.Payload.Length)
                );
            case QualityEvent quality:
                EnsureRegistered(quality.Timestamp.SegmentId, registeredSegments);
                nextAppendIndex = checked(nextAppendIndex + 1);
                var qualityRec = new AssembledRecord(
                    nextAppendIndex,
                    RecordKind.QualityEvent,
                    quality.Timestamp,
                    quality.Channel,
                    quality.SourceSequence,
                    null,
                    null,
                    quality
                );
                return new AdmittedItem(
                    null,
                    qualityRec,
                    checked(MetadataOverheadBytes + EstimatePayloadBytes(qualityRec))
                );
            default:
                throw new InvalidOperationException(
                    $"Unsupported source event type '{ev.GetType().Name}'."
                );
        }
    }

    private static void EnsureRegistered(
        int segmentId,
        Dictionary<int, ClockSegment> registeredSegments
    )
    {
        if (!registeredSegments.ContainsKey(segmentId))
        {
            throw new InvalidOperationException(
                $"Record references unregistered clock segment {segmentId}."
            );
        }
    }

    private static long EstimatePayloadBytes(AssembledRecord rec) =>
        rec.Kind switch
        {
            RecordKind.RawBytes or RecordKind.EvidenceRecord => rec.RawPayload?.Length ?? 0,
            RecordKind.SyntheticSample => (rec.Sample?.SignalId.Length ?? 0)
                + (rec.Sample?.Unit?.Length ?? 0)
                + 16,
            RecordKind.QualityEvent => (rec.Quality?.Stage.Length ?? 0) + 32,
            _ => 0,
        };

    private static void TrackQualityLoss(
        QualityEvent quality,
        SortedSet<string> reasons,
        ref long knownLostCount,
        ref bool hasUnknownLoss
    )
    {
        switch (quality.Kind)
        {
            case QualityKind.KnownGap:
                reasons.Add("KnownSourceLoss");
                if (quality.KnownCount.HasValue)
                {
                    LossAccumulator.AddKnown(ref knownLostCount, ref hasUnknownLoss, quality.KnownCount.Value, reasons);
                }

                break;
            case QualityKind.UnknownGap:
                reasons.Add("UnknownSourceLoss");
                hasUnknownLoss = true;
                break;
            case QualityKind.QueueOverflow:
                reasons.Add("QueueOverflow");
                if (quality.KnownCount.HasValue)
                {
                    LossAccumulator.AddKnown(ref knownLostCount, ref hasUnknownLoss, quality.KnownCount.Value, reasons);
                }
                else
                {
                    hasUnknownLoss = true;
                }

                break;
        }
    }
}
