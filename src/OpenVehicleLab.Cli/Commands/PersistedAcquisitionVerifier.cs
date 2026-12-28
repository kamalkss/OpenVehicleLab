using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>
/// Verifies persisted, inspected, reopened, decoded, and replayed evidence for the fixed two-observation USB synthetic capture.
/// </summary>
internal static class PersistedAcquisitionVerifier
{
    private const int ExpectedObservations = 2;
    private static readonly byte[] ExpectedObservation1Bytes = [0x01, 0x00, 0x31, 0x0B, 0x00, 0x00, 0x00, 0x00];
    private static readonly byte[] ExpectedObservation2Bytes = [0x02, 0x00, 0xC3, 0x04, 0x00, 0x00, 0x00, 0x00];

    public static PersistedAcquisitionVerificationResult Verify(
        RecordingResult recording,
        SessionInspectionSnapshot snapshot,
        AssembledEvidenceSession reopened,
        ReplaySummary replay)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(reopened);
        ArgumentNullException.ThrowIfNull(replay);

        AssembledRecord[] rawObservations = reopened.Records
            .Where(record => record.Kind == RecordKind.RawBytes)
            .ToArray();

        if (!AcquisitionRecordingAcceptance.IsSuccessful(recording, ExpectedObservations)
            || snapshot.ObservationCount != ExpectedObservations
            || snapshot.RuntimeState != RuntimeSessionState.Finalized
            || snapshot.OperationalOutcome != OperationalOutcome.StoppedNormally
            || snapshot.Completeness != recording.Completeness
            || !snapshot.CompletenessReasons.SequenceEqual(recording.CompletenessReasons, StringComparer.Ordinal)
            || snapshot.HasUnknownLoss
            || reopened.Completeness != snapshot.Completeness
            || !reopened.CompletenessReasons.SequenceEqual(snapshot.CompletenessReasons, StringComparer.Ordinal)
            || rawObservations.Length != ExpectedObservations)
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.PersistenceMismatch,
                $"Expected finalized, complete persisted evidence with {ExpectedObservations} raw observations; " +
                $"observed state={snapshot.RuntimeState}, outcome={snapshot.OperationalOutcome}, completeness={snapshot.Completeness}, " +
                $"inspected={snapshot.ObservationCount}, reopenedRaw={rawObservations.Length}.");
        }

        if (snapshot.Provenance.Origin != EvidenceOrigin.Synthetic
            || snapshot.Provenance.AcquisitionMethod != AcquisitionMethod.LiveAdapter
            || snapshot.Provenance.Verification != ProvenanceVerification.SyntheticDeclared
            || snapshot.Provenance.SourceId != "ovl.adapter.wire.usb-serial"
            || snapshot.Provenance.SourceVersion != "1.0.0"
            || snapshot.Provenance.GeneratorId != "ovl.firmware.synthetic-producer"
            || snapshot.Provenance.GeneratorVersion != "1.0"
            || snapshot.Provenance.Seed != 1UL
            || snapshot.Provenance.ScenarioId != "usb-synthetic-two-observation-capture"
            || snapshot.Provenance.ScenarioVersion != "1.0"
            || reopened.Provenance != snapshot.Provenance)
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.ProvenanceMismatch,
                $"Unexpected provenance: origin={snapshot.Provenance.Origin}, method={snapshot.Provenance.AcquisitionMethod}, " +
                $"verification={snapshot.Provenance.Verification}, source={snapshot.Provenance.SourceId}@{snapshot.Provenance.SourceVersion}, " +
                $"generator={snapshot.Provenance.GeneratorId}@{snapshot.Provenance.GeneratorVersion}, seed={snapshot.Provenance.Seed}.");
        }

        if (snapshot.ClockSegmentCount != 1
            || reopened.ClockSegments.Length != 1
            || reopened.ClockSegments[0].Segment.TickFrequencyHz != 1_000_000
            || reopened.ClockSegments[0].Segment.ResolutionTicks != 1
            || reopened.ClockSegments[0].Segment.ClockKind != "device-monotonic"
            || string.IsNullOrWhiteSpace(reopened.ClockSegments[0].Segment.BootId)
            || rawObservations[1].Timestamp.Ticks < rawObservations[0].Timestamp.Ticks)
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.ClockMismatch,
                $"Unexpected device clock context: inspectedSegments={snapshot.ClockSegmentCount}, " +
                $"reopenedSegments={reopened.ClockSegments.Length}, obsTicks=[{rawObservations[0].Timestamp.Ticks}, {rawObservations[1].Timestamp.Ticks}].");
        }

        if (rawObservations.Where((record, index) => record.SourceSequence != (long)(index + 1)).Any()
            || rawObservations[0].Channel != "wire/ch/1"
            || rawObservations[1].Channel != "wire/ch/2"
            || rawObservations[0].RawPayload?.FormatId != "ovl.synthetic.raw.v1"
            || rawObservations[1].RawPayload?.FormatId != "ovl.synthetic.raw.v1"
            || !rawObservations[0].RawPayload!.Bytes.AsSpan().SequenceEqual(ExpectedObservation1Bytes)
            || !rawObservations[1].RawPayload!.Bytes.AsSpan().SequenceEqual(ExpectedObservation2Bytes))
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.PayloadMismatch,
                $"Raw observation sequence, channel, format, or bytes did not match the seed-1 synthetic contract: " +
                $"seq=[{rawObservations[0].SourceSequence},{rawObservations[1].SourceSequence}], " +
                $"channels=[{rawObservations[0].Channel},{rawObservations[1].Channel}].");
        }

        InterpretedRecord[] decodedObservations = rawObservations
            .Select(SyntheticDecoderRegistry.V1.Interpret)
            .ToArray();

        if (decodedObservations.Length != ExpectedObservations
            || decodedObservations[0].SignalId != "synthetic.engine_speed"
            || decodedObservations[0].Unit != "rpm"
            || decodedObservations[0].Value != new FixedPointValue(14325, -1)
            || decodedObservations[0].Validity != SampleValidity.Valid
            || decodedObservations[1].SignalId != "synthetic.coolant_temp"
            || decodedObservations[1].Unit != "degC"
            || decodedObservations[1].Value != new FixedPointValue(819, -1)
            || decodedObservations[1].Validity != SampleValidity.Valid
            || replay.InterpretedRecordCount != ExpectedObservations
            || replay.FailedInterpretationCount != 0)
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.InterpretationMismatch,
                $"Decoded synthetic measurements did not match expected V1 values; replayInterpreted={replay.InterpretedRecordCount}, " +
                $"replayFailures={replay.FailedInterpretationCount}.");
        }

        if (replay.ObservationCount != ExpectedObservations
            || replay.RuntimeState != snapshot.RuntimeState
            || replay.ClockSegmentCount != snapshot.ClockSegmentCount
            || replay.OperationalOutcome != snapshot.OperationalOutcome
            || replay.Completeness != snapshot.Completeness
            || !replay.CompletenessReasons.SequenceEqual(snapshot.CompletenessReasons, StringComparer.Ordinal)
            || replay.Origin != EvidenceOrigin.Synthetic
            || replay.AcquisitionMethod != AcquisitionMethod.LiveAdapter
            || replay.HasUnknownLoss
            || replay.HasUnknownTail)
        {
            return PersistedAcquisitionVerificationResult.Failure(
                PersistedAcquisitionFailureCategory.ReplayMismatch,
                $"Replay summary diverged from inspected session state: replayObservations={replay.ObservationCount}, " +
                $"completeness={replay.Completeness}, unknownLoss={replay.HasUnknownLoss}, unknownTail={replay.HasUnknownTail}.");
        }

        return PersistedAcquisitionVerificationResult.Success;
    }
}
