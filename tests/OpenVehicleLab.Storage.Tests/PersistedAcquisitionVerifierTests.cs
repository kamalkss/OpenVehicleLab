using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class PersistedAcquisitionVerifierTests
{
    [Test]
    public void ValidCapturePassesAcrossDistinctBootIdsAndTicksWithoutFixedDigest()
    {
        (RecordingResult rec1, SessionInspectionSnapshot snap1, AssembledEvidenceSession ses1, ReplaySummary rep1) =
            BuildValidArtifacts("boot-01", 1_000, 1_450, "digest-boot-01");
        (RecordingResult rec2, SessionInspectionSnapshot snap2, AssembledEvidenceSession ses2, ReplaySummary rep2) =
            BuildValidArtifacts("boot-02", 50_000, 50_900, "digest-boot-02");

        PersistedAcquisitionVerificationResult result1 = PersistedAcquisitionVerifier.Verify(rec1, snap1, ses1, rep1);
        PersistedAcquisitionVerificationResult result2 = PersistedAcquisitionVerifier.Verify(rec2, snap2, ses2, rep2);

        Assert.That(result1.IsValid, Is.True);
        Assert.That(result1.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.None));
        Assert.That(result2.IsValid, Is.True);
        Assert.That(result2.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.None));
    }

    [Test]
    public void PersistenceMismatchIsReportedWithExplicitCategory()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 100, 200, "digest-1");

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(
            rec with { FinalizationConfirmed = false },
            snap,
            ses,
            rep);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.PersistenceMismatch));
        Assert.That(result.Detail, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void ProvenanceMismatchRejectsNonSyntheticDeclaredVerification()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 100, 200, "digest-1");
        Provenance wrongVerification = new(
            snap.Provenance.Origin,
            snap.Provenance.AcquisitionMethod,
            ProvenanceVerification.Unverified,
            snap.Provenance.SourceId,
            snap.Provenance.SourceVersion,
            snap.Provenance.GeneratorId,
            snap.Provenance.GeneratorVersion,
            snap.Provenance.ScenarioId,
            snap.Provenance.ScenarioVersion,
            snap.Provenance.ScenarioContentHash,
            snap.Provenance.Seed);

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(
            rec,
            snap with { Provenance = wrongVerification },
            ses with { Provenance = wrongVerification },
            rep);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.ProvenanceMismatch));
        Assert.That(result.Detail, Does.Contain("Unverified"));
    }

    [Test]
    public void ClockMismatchRejectsDecreasingObservationTicks()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 500, 400, "digest-1");

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(rec, snap, ses, rep);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.ClockMismatch));
        Assert.That(result.Detail, Does.Contain("clock context"));
    }

    [Test]
    public void PayloadMismatchRejectsModifiedRawBytes()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 100, 200, "digest-1");
        AssembledRecord[] mutated = [.. ses.Records];
        mutated[0] = mutated[0] with
        {
            RawPayload = OwnedBytes.CopyFrom("ovl.synthetic.raw.v1", [0x01, 0x00, 0x32, 0x0B, 0x00, 0x00, 0x00, 0x00]),
        };

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(
            rec,
            snap,
            ses with { Records = [.. mutated] },
            rep);

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.PayloadMismatch));
        Assert.That(result.Detail, Does.Contain("seed-1"));
    }

    [Test]
    public void InterpretationMismatchRejectsReplayInterpretationFailures()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 100, 200, "digest-1");

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(
            rec,
            snap,
            ses,
            rep with { FailedInterpretationCount = 1 });

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.InterpretationMismatch));
        Assert.That(result.Detail, Does.Contain("replayFailures=1"));
    }

    [Test]
    public void ReplayMismatchRejectsUnknownTailInReplaySummary()
    {
        (RecordingResult rec, SessionInspectionSnapshot snap, AssembledEvidenceSession ses, ReplaySummary rep) =
            BuildValidArtifacts("boot-01", 100, 200, "digest-1");

        PersistedAcquisitionVerificationResult result = PersistedAcquisitionVerifier.Verify(
            rec,
            snap,
            ses,
            rep with { HasUnknownTail = true });

        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Category, Is.EqualTo(PersistedAcquisitionFailureCategory.ReplayMismatch));
        Assert.That(result.Detail, Does.Contain("unknownTail=True"));
    }

    private static (RecordingResult, SessionInspectionSnapshot, AssembledEvidenceSession, ReplaySummary) BuildValidArtifacts(
        string bootId,
        long tick1,
        long tick2,
        string evidenceDigest)
    {
        const string sessionId = "usb-synthetic-verify";
        var provenance = new Provenance(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.LiveAdapter,
            ProvenanceVerification.SyntheticDeclared,
            "ovl.adapter.wire.usb-serial",
            "1.0.0",
            "ovl.firmware.synthetic-producer",
            "1.0",
            "usb-synthetic-two-observation-capture",
            "1.0",
            null,
            1UL);

        var recording = new RecordingResult(
            sessionId,
            RuntimeSessionState.Finalized,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            [],
            CommittedCursor: 2,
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

        var snapshot = new SessionInspectionSnapshot(
            sessionId,
            "1.0",
            provenance,
            DateTimeOffset.UtcNow,
            RuntimeSessionState.Finalized,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            [],
            CommitCursor: 2,
            ObservationCount: 2,
            QualityEventCount: 0,
            ClockSegmentCount: 1,
            KnownLostCount: 0,
            HasUnknownLoss: false,
            "WAL");

        var segment = new ClockSegment(1, "ovl.adapter.wire.usb-serial", "device-monotonic", 1_000_000, bootId, 1);
        var reopened = new AssembledEvidenceSession(
            Guid.CreateVersion7(),
            DateTimeOffset.UtcNow,
            "1.0",
            provenance,
            [new RegisteredClockSegment(segment, 0)],
            [
                new AssembledRecord(
                    1,
                    RecordKind.RawBytes,
                    new ClockTimestamp(1, tick1),
                    "wire/ch/1",
                    1,
                    null,
                    OwnedBytes.CopyFrom("ovl.synthetic.raw.v1", [0x01, 0x00, 0x31, 0x0B, 0x00, 0x00, 0x00, 0x00]),
                    null),
                new AssembledRecord(
                    2,
                    RecordKind.RawBytes,
                    new ClockTimestamp(1, tick2),
                    "wire/ch/2",
                    2,
                    null,
                    OwnedBytes.CopyFrom("ovl.synthetic.raw.v1", [0x02, 0x00, 0xC3, 0x04, 0x00, 0x00, 0x00, 0x00]),
                    null),
            ],
            2,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            []);

        var replay = new ReplaySummary(
            sessionId,
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.LiveAdapter,
            "1.0",
            "1.0",
            RuntimeSessionState.Finalized,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            [],
            CommitCursor: 2,
            ClockSegmentCount: 1,
            ObservationCount: 2,
            QualityEventCount: 0,
            KnownLostCount: 0,
            HasUnknownLoss: false,
            HasUnknownTail: false,
            evidenceDigest,
            "ovl.synthetic.decoder",
            "1.0",
            "synthetic.v1",
            "1.0",
            "interp-digest",
            InterpretedRecordCount: 2,
            FailedInterpretationCount: 0);

        return (recording, snapshot, reopened, replay);
    }
}
