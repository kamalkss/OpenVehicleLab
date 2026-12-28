using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Determines whether the recorder result itself is strong enough to continue acquisition verification.</summary>
internal static class AcquisitionRecordingAcceptance
{
    public static bool IsSuccessful(RecordingResult result, int expectedObservationCount)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(expectedObservationCount);

        bool progressIsConfirmed = result.ProgressConfidence is
            RecordingProgressConfidence.Acknowledged or RecordingProgressConfidence.ReconciledFromStore;
        bool ambiguousProgressWasReconciled = !result.HasAmbiguousCommit
            || result.ProgressConfidence == RecordingProgressConfidence.ReconciledFromStore;

        return result.FailureDetail is null
            && result.OperationalOutcome == OperationalOutcome.StoppedNormally
            && result.FinalRuntimeState == RuntimeSessionState.Finalized
            && result.Completeness == CompletenessStatus.Complete
            && result.CompletenessReasons.IsEmpty
            && result.FinalizationConfirmed
            && result.ConfirmedPersistedState == RuntimeSessionState.Finalized
            && progressIsConfirmed
            && ambiguousProgressWasReconciled
            && !result.HasUnknownLoss
            && result.CommittedObservationCount == expectedObservationCount;
    }
}
