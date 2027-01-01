using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Read-only single-pass diagnostic replay over a committed SQLite snapshot.
/// Computes canonical OVL-CANON-1 EvidenceDigest without mutating original evidence and binds both raw
/// OBD envelopes (ovl.obd.raw.v1) and imported ReportedSample observations to AppendIndex and ClockSegmentId.
/// </summary>
public static class DiagnosticSessionReplay
{
    public const int MaxReplayDecodeErrors = 64;
    private const int MaxCanIds = 4096;
    public const int MaxImportedMeasurements = 10_000;

    public static Task<DiagnosticInvestigationReport> InvestigateSessionAsync(
        ICommittedEvidenceReader reader,
        VehicleApplicabilityProfile? vehicleProfile = null,
        IEnumerable<string>? manualDtcs = null,
        CancellationToken cancellationToken = default) =>
        InvestigateSessionAsync(reader, vehicleProfile, manualDtcs, vehicleDefinition: null, cancellationToken);

    public static Task<DiagnosticInvestigationReport> InvestigateSessionAsync(
        ICommittedEvidenceReader reader,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        VehicleDefinitionPack? vehicleDefinition,
        CancellationToken cancellationToken = default) =>
        InvestigateSessionAsync(reader, vehicleProfile, manualDtcs, vehicleDefinition, sampleWindow: null, cancellationToken: cancellationToken);

    public static async Task<DiagnosticInvestigationReport> InvestigateSessionAsync(
        ICommittedEvidenceReader reader,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        VehicleDefinitionPack? vehicleDefinition,
        DiagnosticReplayWindow? sampleWindow,
        bool includePartialAdapterErrors = false,
        RuleThresholdPack? ruleThresholds = null,
        ImmutableArray<ObdMonitorTestResult> priorMonitorResults = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        DiagnosticReplayWindow effectiveWindow = sampleWindow ?? DiagnosticReplayWindow.Default;
        EvidenceSnapshotHeader header = reader.Header;
        vehicleProfile ??= CarKnowledge.FromScenario(header.Provenance.ScenarioId)?.ToProfile()
            ?? CarBrandFamilies.ProfileFromScenario(header.Provenance.ScenarioId);
        using var evidenceHasher = new CanonicalEvidenceStreamHasher(header);

        var envelopes = new List<DiagnosticResponseEnvelope>();
        var importedSamples = ImmutableArray.CreateBuilder<ImportedMeasurementObservation>();
        var decodeErrors = new List<string>();
        var lossGapAppendIndices = ImmutableArray.CreateBuilder<long>();
        var canIds = new HashSet<(bool Extended, uint Id)>();
        long canFrames = 0;
        var answers = new RecordedAnswers();
        int skippedEnvelopeCount = 0;
        int suppressedErrorCount = 0;
        int damagedReplies = 0;
        var damagedNotes = new List<string>();
        var adapterVoltages = ImmutableArray.CreateBuilder<AdapterVoltageReading>();
        int invalidVoltages = 0;
        var bookmarks = ImmutableArray.CreateBuilder<SessionEventBookmark>();
        Dictionary<int, ClockSegment> clocks = header.ClockSegments.ToDictionary(static s => s.Segment.SegmentId, static s => s.Segment);
        int totalSampleCount = 0;

        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            evidenceHasher.WriteRecord(record);
            if (record.RawPayload is { FormatId: CanRawEnvelopeV1.FormatId } can)
            {
                try
                {
                    CanRawEnvelopeV1 frame = CanRawEnvelopeV1.Decode(can);
                    canFrames++;
                    if (canIds.Count < MaxCanIds)
                    {
                        canIds.Add((frame.IsExtended, frame.CanId));
                    }
                }
                catch (InvalidDataException)
                {
                    // A damaged frame is not counted. The frame view reports it.
                }
            }

            if (record.RawPayload is { FormatId: ObdRawEnvelopeV1.FormatId }
                && ObdRawEnvelopeV1.TryDecode(record.RawPayload, out ObdRawEnvelopeV1? answer, out _)
                && answer is not null)
            {
                answers.Add(answer, record.Kind);
            }

            if (record.Kind == RecordKind.QualityEvent
                && record.Quality is { Kind: QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow })
            {
                lossGapAppendIndices.Add(record.AppendIndex);
                continue;
            }

            if (record.Kind == RecordKind.SyntheticSample && record.Sample is not null)
            {
                totalSampleCount++;
                if (totalSampleCount > effectiveWindow.SampleOffset && importedSamples.Count < effectiveWindow.MaxSamples)
                {
                    SampleMeasurement s = record.Sample;
                    importedSamples.Add(new ImportedMeasurementObservation(
                        s.SignalId,
                        s.Unit,
                        s.Availability,
                        s.Validity,
                        s.Value,
                        record.AppendIndex,
                        record.Timestamp.SegmentId,
                        record.Timestamp.Ticks,
                        record.SourceSequence,
                        record.Channel,
                        header.Provenance.Origin,
                        header.Provenance.AcquisitionMethod,
                        header.Provenance.Verification));
                }

                continue;
            }

            if (record.Kind == RecordKind.EvidenceRecord && record.RawPayload is { FormatId: AdapterVoltageRecord.FormatId } voltage)
            {
                if (adapterVoltages.Count < MaxImportedMeasurements
                    && AdapterVoltageRecord.TryDecode(voltage.AsSpan(), out FixedPointValue volts))
                {
                    adapterVoltages.Add(new AdapterVoltageReading(volts, record.Timestamp.SegmentId, record.Timestamp.Ticks,
                        new DiagnosticEvidenceReference(header.SessionId, record.AppendIndex, record.Timestamp.SegmentId,
                            record.Timestamp.Ticks, record.SourceSequence, null, Convert.ToHexString(voltage.AsSpan()), IsManualInput: false)));
                }
                else
                {
                    invalidVoltages++;
                }

                continue;
            }

            if (record.Kind == RecordKind.EvidenceRecord && record.RawPayload is { FormatId: EventBookmarkRecord.FormatId } mark)
            {
                // A damaged bookmark is only a lost mark: the readings are untouched.
                if (bookmarks.Count < EventBookmarkRecord.MaxBookmarksPerSession
                    && EventBookmarkRecord.TryDecode(mark.AsSpan(), out EventBookmark? bookmark))
                {
                    double? seconds = clocks.TryGetValue(record.Timestamp.SegmentId, out ClockSegment? clock) && clock.TickFrequencyHz > 0
                        ? record.Timestamp.Ticks / (double)clock.TickFrequencyHz
                        : null;
                    bookmarks.Add(new SessionEventBookmark(record.AppendIndex, record.Timestamp.SegmentId, record.Timestamp.Ticks, seconds,
                        bookmark!.Kind, EventBookmarkRecord.Tag(bookmark.Kind), bookmark.Note));
                }

                continue;
            }

            // ADR 0003: a malformed reply is adapter evidence, not an observation. It is still reported as a
            // malformed response so the investigation does not hide it. Reporting does not count it as data.
            if (record.Kind == RecordKind.EvidenceRecord
                && record.RawPayload is not null
                && ObdRawEnvelopeV1.TryDecode(record.RawPayload, out ObdRawEnvelopeV1? evidenceEnv, out _)
                && evidenceEnv is not null
                && evidenceEnv.TransportContext == "elm-adapter:Malformed")
            {
                // Counted apart from decode errors: the evidence is all there, so the analysis is not partial.
                if (++damagedReplies <= MaxReplayDecodeErrors)
                {
                    damagedNotes.Add($"Adapter evidence at append_index={record.AppendIndex}: malformed reply recorded (not an observation).");
                }

                continue;
            }

            bool isDiscoveryEvidence = record.Kind == RecordKind.EvidenceRecord
                && string.Equals(record.Channel, "obd/elm/discovery", StringComparison.Ordinal)
                && record.RawPayload is not null
                && ObdRawEnvelopeV1.TryDecode(record.RawPayload, out ObdRawEnvelopeV1? discEnv, out _)
                && discEnv is not null
                && discEnv.TransportContext is not null
                && discEnv.TransportContext.StartsWith("elm-discovery:", StringComparison.Ordinal);

            if ((record.Kind != RecordKind.RawBytes && !isDiscoveryEvidence) || record.RawPayload is null)
            {
                continue;
            }

            if (string.Equals(record.RawPayload.FormatId, EnhancedDiagnosticRawEnvelopeV1.FormatId, StringComparison.Ordinal))
            {
                if (envelopes.Count >= OfflineDiagnosticInvestigator.MaxResponseEnvelopes)
                {
                    skippedEnvelopeCount++;
                    continue;
                }

                if (!EnhancedDiagnosticRawEnvelopeV1.TryDecode(record.RawPayload, out EnhancedDiagnosticRawEnvelopeV1? udsEnv, out string? udsError) || udsEnv is null)
                {
                    if (decodeErrors.Count < MaxReplayDecodeErrors)
                    {
                        decodeErrors.Add($"Persisted ovl.uds.raw.v1 at append_index={record.AppendIndex} failed envelope validation: {udsError}");
                    }
                    else
                    {
                        suppressedErrorCount++;
                    }

                    continue;
                }

                string udsPayloadHex = Convert.ToHexString(udsEnv.ApplicationPayload.AsSpan());
                var udsRef = new DiagnosticEvidenceReference(
                    header.SessionId,
                    record.AppendIndex,
                    record.Timestamp.SegmentId,
                    record.Timestamp.Ticks,
                    record.SourceSequence,
                    udsEnv.SourceEcu,
                    udsPayloadHex,
                    IsManualInput: false);

                envelopes.Add(new DiagnosticResponseEnvelope(
                    udsEnv.SourceEcu,
                    udsEnv.RequestedService ?? 0,
                    udsPayloadHex,
                    ExpectedParameterId: null,
                    Note: udsEnv.TransportContext,
                    ExpectedFrame: null,
                    PayloadKind: udsEnv.PayloadKind,
                    EvidenceReference: udsRef,
                    EcuVerification: udsEnv.EcuVerification,
                    ExpectedIdentifier16: udsEnv.RequestedIdentifier16,
                    ExpectedSubFunction: udsEnv.RequestedSubFunction));
                continue;
            }

            if (!string.Equals(record.RawPayload.FormatId, ObdRawEnvelopeV1.FormatId, StringComparison.Ordinal))
            {
                continue;
            }

            if (envelopes.Count >= OfflineDiagnosticInvestigator.MaxResponseEnvelopes)
            {
                skippedEnvelopeCount++;
                continue;
            }

            if (!ObdRawEnvelopeV1.TryDecode(record.RawPayload, out ObdRawEnvelopeV1? env, out string? envError) || env is null)
            {
                if (decodeErrors.Count < MaxReplayDecodeErrors)
                {
                    decodeErrors.Add($"Persisted ovl.obd.raw.v1 at append_index={record.AppendIndex} failed envelope validation: {envError}");
                }
                else
                {
                    suppressedErrorCount++;
                }

                continue;
            }

            // ADR 0003 amendment 2: data from a reply that also carried an adapter error is excluded from analysis by
            // default. It is kept as raw evidence and only enters analysis when the caller opts in explicitly.
            if (!includePartialAdapterErrors
                && env.TransportContext is not null
                && env.TransportContext.StartsWith("elm-adapter-partial:", StringComparison.Ordinal))
            {
                continue;
            }

            string payloadHex = Convert.ToHexString(env.ApplicationPayload.AsSpan());
            var evidenceRef = new DiagnosticEvidenceReference(
                header.SessionId,
                record.AppendIndex,
                record.Timestamp.SegmentId,
                record.Timestamp.Ticks,
                record.SourceSequence,
                env.SourceEcu,
                payloadHex,
                IsManualInput: false);

            envelopes.Add(new DiagnosticResponseEnvelope(
                env.SourceEcu,
                env.RequestedService ?? 0,
                payloadHex,
                env.RequestedParameter,
                Note: env.TransportContext,
                ExpectedFrame: env.RequestedFrame,
                PayloadKind: env.PayloadKind,
                EvidenceReference: evidenceRef,
                EcuVerification: env.EcuVerification));
        }

        if (skippedEnvelopeCount > 0)
        {
            decodeErrors.Add($"Persisted diagnostic envelope count exceeded bounded limit ({OfflineDiagnosticInvestigator.MaxResponseEnvelopes}); {skippedEnvelopeCount} additional envelope(s) excluded from in-memory investigation.");
        }

        if (suppressedErrorCount > 0)
        {
            decodeErrors.Add($"{suppressedErrorCount} additional replay envelope decode error(s) omitted beyond bounded error limit ({MaxReplayDecodeErrors}).");
        }

        ImmutableArray<ClockSegment> clockSegments = header.ClockSegments.Select(static s => s.Segment).ToImmutableArray();
        string acquisitionSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"Origin: {header.Provenance.Origin} | Method: {header.Provenance.AcquisitionMethod} | Verification: {header.Provenance.Verification} | Source: {header.Provenance.SourceId}");
        if (!string.IsNullOrWhiteSpace(header.Provenance.ScenarioContentHash))
        {
            acquisitionSummary = string.Concat(acquisitionSummary, " | SourceDigest: ", header.Provenance.ScenarioContentHash);
        }

        string evidenceDigest = evidenceHasher.Complete(cancellationToken);
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            vehicleProfile,
            manualDtcs,
            envelopes,
            header.SessionId,
            evidenceDigest,
            clockSegments,
            lossGapAppendIndices.ToImmutable(),
            importedSamples.ToImmutable(),
            totalSampleCount,
            acquisitionSummary,
            vehicleDefinition,
            effectiveWindow.SampleOffset,
            effectiveWindow.MaxSamples,
            header.Provenance.Origin,
            ruleThresholds,
            priorMonitorResults,
            adapterVoltages: adapterVoltages.ToImmutable()) with
        {
            Answers = answers,
            PassiveBus = canFrames == 0 ? null : new Topology.PassiveBusSummary(canIds.Count, canFrames, lossGapAppendIndices.Count),
            InvalidAdapterVoltageCount = invalidVoltages,
            Bookmarks = bookmarks.ToImmutable(),
        };

        bool sampleWindowTruncated = effectiveWindow.SampleOffset > 0 || totalSampleCount > (effectiveWindow.SampleOffset + importedSamples.Count);
        bool isPartial = report.IsPartialAnalysis || skippedEnvelopeCount > 0 || suppressedErrorCount > 0 || decodeErrors.Count > 0 || sampleWindowTruncated;
        var partialReasonParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(report.PartialAnalysisReason))
        {
            partialReasonParts.Add(report.PartialAnalysisReason);
        }

        if (skippedEnvelopeCount > 0)
        {
            partialReasonParts.Add($"{skippedEnvelopeCount} envelope(s) beyond {OfflineDiagnosticInvestigator.MaxResponseEnvelopes}-envelope replay bound excluded (original SQLite evidence and EvidenceDigest remain complete)");
        }

        if (sampleWindowTruncated)
        {
            int endIdx = effectiveWindow.SampleOffset + importedSamples.Count;
            partialReasonParts.Add(
                $"Sample analysis window [{effectiveWindow.SampleOffset}..{endIdx}) covers {importedSamples.Count} of {totalSampleCount} persisted samples (complete SQLite import & EvidenceDigest intact)");
        }

        if (suppressedErrorCount > 0)
        {
            partialReasonParts.Add($"{suppressedErrorCount} replay decode error(s) truncated at {MaxReplayDecodeErrors}-entry error cap");
        }

        if (decodeErrors.Count > 0 && skippedEnvelopeCount == 0 && suppressedErrorCount == 0)
        {
            partialReasonParts.Add($"{decodeErrors.Count} persisted diagnostic envelope(s) failed validation and were excluded from decoded interpretation");
        }

        if (damagedReplies == 0 && decodeErrors.Count == 0 && !isPartial && header.Completeness == CompletenessStatus.Complete)
        {
            return report;
        }

        var updatedMalformed = report.MalformedResponses.AddRange(damagedNotes).AddRange(decodeErrors);
        var updatedMissing = report.MissingInformation;
        if (header.Completeness != CompletenessStatus.Complete)
        {
            updatedMissing = updatedMissing.Add(
                $"Persisted session completeness is '{header.Completeness}' ({string.Join(", ", header.CompletenessReasons)}).");
        }

        if (skippedEnvelopeCount > 0)
        {
            updatedMissing = updatedMissing.Add(
                $"In-memory diagnostic analysis covered the first {OfflineDiagnosticInvestigator.MaxResponseEnvelopes} envelopes only; {skippedEnvelopeCount} additional persisted envelopes remain unchanged in SQLite.");
        }

        if (sampleWindowTruncated)
        {
            int endIdx = effectiveWindow.SampleOffset + importedSamples.Count;
            updatedMissing = updatedMissing.Add(
                $"In-memory sample window [{effectiveWindow.SampleOffset}..{endIdx}) analyzed {importedSamples.Count} of {totalSampleCount} persisted samples; full original recording stays persisted in SQLite.");
        }

        return report with
        {
            MalformedResponses = updatedMalformed,
            MissingInformation = updatedMissing,
            IsPartialAnalysis = isPartial,
            PartialAnalysisReason = partialReasonParts.Count > 0 ? string.Join("; ", partialReasonParts) : null,
            ExcludedMalformedAdapterReplyCount = damagedReplies,
        };
    }
}
