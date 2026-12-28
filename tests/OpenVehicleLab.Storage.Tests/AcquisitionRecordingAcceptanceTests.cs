using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using NUnit.Framework;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class AcquisitionRecordingAcceptanceTests
{
    [Test]
    public void CompleteFinalizedAndConfirmedTwoObservationRecordingIsEligible()
    {
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(CompleteResult(), expectedObservationCount: 2), Is.True);
    }

    [Test]
    public void IncompleteOrUnconfirmedEvidenceCannotBeReportedAsSuccessfulAcquisition()
    {
        RecordingResult complete = CompleteResult();
        RecordingResult[] rejected =
        [
            complete with { Completeness = CompletenessStatus.Incomplete, CompletenessReasons = ["UnknownTail"] },
            complete with { FinalizationConfirmed = false },
            complete with { ConfirmedPersistedState = null },
            complete with { ProgressConfidence = RecordingProgressConfidence.Unreconciled },
            complete with { OperationalOutcome = OperationalOutcome.Interrupted },
            complete with { FailureDetail = "synthetic transport failure" },
            complete with { CommittedObservationCount = 1 },
            complete with { HasUnknownLoss = true },
            complete with { HasAmbiguousCommit = true },
        ];

        foreach (RecordingResult result in rejected)
        {
            Assert.That(
                AcquisitionRecordingAcceptance.IsSuccessful(result, expectedObservationCount: 2),
                Is.False,
                $"Unexpected success for {result.OperationalOutcome}/{result.Completeness}, " +
                $"finalization={result.FinalizationConfirmed}, progress={result.ProgressConfidence}.");
        }
    }

    [Test]
    public void AmbiguousCommitIsEligibleOnlyAfterReconciliationFromPersistedState()
    {
        RecordingResult reconciled = CompleteResult() with
        {
            HasAmbiguousCommit = true,
            ProgressConfidence = RecordingProgressConfidence.ReconciledFromStore,
        };

        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(reconciled, expectedObservationCount: 2), Is.True);
    }

    private static RecordingResult CompleteResult() => new(
        "synthetic-usb-test",
        RuntimeSessionState.Finalized,
        OperationalOutcome.StoppedNormally,
        CompletenessStatus.Complete,
        [],
        CommittedCursor: 4,
        CommittedObservationCount: 2,
        CommittedQualityEventCount: 0,
        ClockSegmentCount: 1,
        KnownLostCount: 0,
        HasUnknownLoss: false,
        FailureDetail: null,
        FinalizationConfirmed: true,
        ConfirmedPersistedState: RuntimeSessionState.Finalized,
        HasAmbiguousCommit: false,
        ProgressConfidence: RecordingProgressConfidence.Acknowledged);
}
