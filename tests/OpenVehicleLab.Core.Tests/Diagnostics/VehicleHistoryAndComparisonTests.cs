using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class VehicleHistoryAndComparisonTests
{
    private static readonly string[] ExpectedDetected = ["P0171"];
    private static readonly string[] ExpectedSupportedOnly = ["P0300"];
    private static readonly string[] ExpectedRelatedSessions = ["sess-fault-01", "sess-ref-01"];

    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ovl-history-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void UdsReportSupportedDtcExcludesZeroStatusCodesFromDetectedFaults()
    {
        // 0x59 0x0A mask=0xFF: P0171 (status=0x09 confirmed+testFailed -> detected), P0300 (status=0x00 -> supported only)
        byte[] payload = [0x59, 0x0A, 0xFF, 0x01, 0x71, 0x00, 0x09, 0x03, 0x00, 0x00, 0x00];
        ObdDtcParseResult parsed = UdsEnhancedDecoder.ParseReadDtcInformation(payload, "7E8", expectedSubFunction: 0x0A);

        Assert.That(parsed.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(parsed.Codes.Select(static c => c.DisplayCode), Is.EqualTo(ExpectedDetected));
        Assert.That(parsed.SupportedNotDetectedCodes.Select(static c => c.DisplayCode), Is.EqualTo(ExpectedSupportedOnly));
    }

    [Test]
    public void SignalSummaryStatisticsComputesUnweightedMeanMedianStdDevRateAndIrregularFlag()
    {
        // Irregular timestamps (dt = 1s, 1s, 4s -> median=1, max=4, irregular!) plus 1 missing observation
        ReadOnlySpan<(double RelativeSeconds, double? Value, SampleValidity Validity)> samples =
        [
            (0.0, 10.0, SampleValidity.Valid),
            (1.0, 20.0, SampleValidity.Valid),
            (2.0, null, SampleValidity.Missing),
            (3.0, 30.0, SampleValidity.Valid),
            (7.0, 50.0, SampleValidity.Valid),
        ];

        SignalSummaryStatistics stats = SignalSummaryStatistics.ComputeFromSeries(
            samples,
            "obd.coolant_temp",
            "Coolant Temp",
            "degC",
            hasReliableTime: true,
            clockSegmentId: 1);

        Assert.That(stats.ValidCount, Is.EqualTo(4));
        Assert.That(stats.MissingOrInvalidCount, Is.EqualTo(1));
        Assert.That(stats.Min, Is.EqualTo(10.0).Within(1e-6));
        Assert.That(stats.Max, Is.EqualTo(50.0).Within(1e-6));
        Assert.That(stats.SampleMean, Is.EqualTo(27.5).Within(1e-6)); // (10+20+30+50)/4
        Assert.That(stats.Median, Is.EqualTo(25.0).Within(1e-6)); // (20+30)/2
        Assert.That(stats.SampleStdDev, Is.EqualTo(17.07825127659933).Within(1e-4));
        Assert.That(stats.ObservedDurationSeconds, Is.EqualTo(7.0).Within(1e-6));
        Assert.That(stats.AverageRateOfChangePerSecond, Is.EqualTo(40.0 / 7.0).Within(1e-6));
        Assert.That(stats.IsIrregularlySampled, Is.True);
        Assert.That(stats.SamplingNote, Does.Contain("not time-weighted"));

        // Missing timestamps must omit duration/rate without fabricating timing
        SignalSummaryStatistics noTimeStats = SignalSummaryStatistics.ComputeFromSeries(
            samples,
            "obd.coolant_temp",
            "Coolant Temp",
            "degC",
            hasReliableTime: false,
            clockSegmentId: 1);
        Assert.That(noTimeStats.ObservedDurationSeconds, Is.Null);
        Assert.That(noTimeStats.AverageRateOfChangePerSecond, Is.Null);
    }

    [Test]
    public void SessionSignalComparerComparesCompatibleSignalsAndRejectsMismatchedSignalOrUnits()
    {
        var seg = new ClockSegment(1, "boot", "synthetic-monotonic", 1_000_000);
        DiagnosticInvestigationReport repA = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            null,
            null,
            "sess-a",
            null,
            [seg],
            [],
            [
                new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(800, 0), 1, 1, 10_000_000, 1, "import/csv"),
                new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(1200, 0), 2, 1, 12_000_000, 2, "import/csv"),
                new("obd.fuel_pressure", "kPa", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(300, 0), 3, 1, 12_000_000, 3, "import/csv"),
                new("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(85, 0), 4, 1, 12_000_000, 4, "import/csv"),
            ],
            4);

        DiagnosticInvestigationReport repB = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            null,
            null,
            "sess-b",
            null,
            [seg],
            [],
            [
                new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(900, 0), 1, 1, 50_000_000, 1, "import/csv"),
                new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(1500, 0), 2, 1, 52_000_000, 2, "import/csv"),
                new("obd.fuel_rail_gauge_pressure", "kPa", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(5000, 0), 3, 1, 52_000_000, 3, "import/csv"),
                new("obd.coolant_temp", "degF", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(185, 0), 4, 1, 52_000_000, 4, "import/csv"),
            ],
            4);

        var rowsA = DiagnosticSensorCatalogBuilder.Build(repA);
        var rowsB = DiagnosticSensorCatalogBuilder.Build(repB);

        DiagnosticSensorCatalogRow rpmA = rowsA.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE);
        DiagnosticSensorCatalogRow rpmB = rowsB.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE);

        SessionComparisonResult ok = SessionSignalComparer.Compare(repA, rpmA, "Cold Start", repB, rpmB, "After Repair");
        Assert.That(ok.IsComparable, Is.True);
        Assert.That(ok.SampleMeanDeltaBMinusA, Is.EqualTo(200.0).Within(1e-6)); // 1200 - 1000
        Assert.That(ok.ChartProjection, Is.Not.Null);
        Assert.That(ok.ChartProjection!.SharedValueAxis, Is.True);
        Assert.That(ok.ChartProjection.Primary.MinTime, Is.EqualTo(0.0).Within(1e-6));
        Assert.That(ok.ChartProjection.Secondary.MinTime, Is.EqualTo(0.0).Within(1e-6));
        Assert.That(ok.AlignmentDisclosure, Does.Contain("NOT synchronized"));

        // Different SignalIds rejected
        DiagnosticSensorCatalogRow fpA = rowsA.Single(r => r.SignalId == "obd.fuel_pressure" && r.ServiceId == 0xFE);
        DiagnosticSensorCatalogRow railB = rowsB.Single(r => r.SignalId == "obd.fuel_rail_gauge_pressure" && r.ServiceId == 0xFE);
        SessionComparisonResult diffSig = SessionSignalComparer.Compare(repA, fpA, "A", repB, railB, "B");
        Assert.That(diffSig.IsComparable, Is.False);
        Assert.That(diffSig.IncompatibilityReason, Does.Contain("distinct physical signals"));

        // Unit mismatch rejected
        DiagnosticSensorCatalogRow ectA = rowsA.Single(r => r.SignalId == "obd.coolant_temp" && r.ServiceId == 0xFE);
        DiagnosticSensorCatalogRow ectB = rowsB.Single(r => r.SignalId == "obd.coolant_temp" && r.ServiceId == 0xFE);
        SessionComparisonResult unitMismatch = SessionSignalComparer.Compare(repA, ectA, "A", repB, ectB, "B");
        Assert.That(unitMismatch.IsComparable, Is.False);
        Assert.That(unitMismatch.IncompatibilityReason, Does.Contain("Incompatible units"));
    }

    [Test]
    public void FaultRecurrenceSeparatesEcusAndTreatsIncompleteSubsequentScanAsInconclusive()
    {
        DiagnosticInvestigationReport s1 = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            null,
            [
                new("7E8", 0x03, "43010171"),
                new("7E0", 0x03, "43010171"),
            ],
            sessionId: "sess-1");

        // Later incomplete session with NO clean DTC scan
        DiagnosticInvestigationReport s2Incomplete = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            null,
            responses: [],
            sessionId: "sess-2-incomplete");

        var repairEntry = new VehicleHistoryEntry(
            "rep-1",
            VehicleHistoryEntry.SupportedFormatVersion,
            "unknown",
            "Unknown vehicle",
            VehicleHistoryEntryKind.RepairEvent,
            "User Entry",
            null,
            "2026-12-10",
            "Replaced intake hose",
            "",
            "sess-1",
            null,
            null,
            ReferenceRecordingCategory.None,
            ReferenceValidationTier.UserDesignated,
            null,
            ["P0171"],
            "2026-12-10");

        ImmutableArray<FaultRecurrenceSummary> summaries = FaultRecurrenceAnalyzer.Analyze(
            [(s1, "2026-12-01 UTC", true), (s2Incomplete, "2026-12-14 UTC", false)],
            [repairEntry]);

        // Must NOT merge 7E0 and 7E8 into one occurrence row
        Assert.That(summaries, Has.Length.EqualTo(2));
        Assert.That(summaries.All(s => s.ProgressionAssessment.Contains("INCONCLUSIVE", StringComparison.Ordinal)), Is.True);
        Assert.That(summaries[0].LinkedMaintenanceOrRepair, Does.Contain("Replaced intake hose"));
    }

    // A damaged live value says nothing about the codes; a damaged code read does.
    [TestCase((byte)0x01, false)]
    [TestCase((byte)0x07, true)]
    public void ADamagedFaultCodeReadNeverCountsAsACleanScan(byte damagedService, bool inconclusive)
    {
        static DiagnosticInvestigationReport Scan(string id, string hex) => OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, [new DiagnosticResponseEnvelope("7E8", 0x03, hex)], sessionId: id);
        var answers = new RecordedAnswers();
        answers.Add(
            new ObdRawEnvelopeV1(ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.Unverified, null, damagedService,
                null, null, "elm-adapter:Malformed", [0x45]),
            RecordKind.EvidenceRecord);

        ImmutableArray<FaultRecurrenceSummary> summaries = FaultRecurrenceAnalyzer.Analyze(
            [(Scan("s1", "43010171"), "2026-12-01 UTC", true), (Scan("s2", "4300") with { Answers = answers }, "2026-12-14 UTC", true)], []);

        Assert.That(summaries.Single().ProgressionAssessment, inconclusive ? Does.Contain("INCONCLUSIVE") : Does.StartWith("Not reported"));
    }

    [Test]
    public void LocalVehicleHistoryStoreAndGuidedRelatedSessionsPersistAndPreserveReferenceTiers()
    {
        string histPath = Path.Combine(_tempDir, "history.json");
        var store = new LocalVehicleHistoryStore(histPath);

        VehicleHistoryEntry refEntry = store.Upsert(new VehicleHistoryEntry(
            EntryId: string.Empty,
            VehicleHistoryEntry.SupportedFormatVersion,
            "uk-2011-lexus-is250",
            "2011 Lexus IS250 4GR-FSE UK",
            VehicleHistoryEntryKind.ReferenceRecording,
            "SQLite Session",
            "2026-12-14 10:00:00 UTC",
            UserEventDate: null,
            "Cold start baseline",
            "10h overnight soak",
            "sess-ref-01",
            @"C:\local\ws",
            "ovl-evid-1:sha256:abc",
            ReferenceRecordingCategory.ColdStart,
            ReferenceValidationTier.UserDesignated,
            "Ambient 9 degC",
            ["P0171"],
            string.Empty));

        VehicleHistoryEntry maint = store.Upsert(new VehicleHistoryEntry(
            EntryId: string.Empty,
            VehicleHistoryEntry.SupportedFormatVersion,
            "uk-2011-lexus-is250",
            "2011 Lexus IS250 4GR-FSE UK",
            VehicleHistoryEntryKind.MaintenanceEvent,
            "User Entry",
            RecordedTimestampUtc: null,
            UserEventDate: "2026-12-12",
            "Cleaned MAF sensor",
            string.Empty,
            SessionId: null,
            WorkspaceRoot: null,
            EvidenceDigest: null,
            ReferenceRecordingCategory.None,
            ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            AssociatedDtcs: [],
            string.Empty));

        var reloadedStore = new LocalVehicleHistoryStore(histPath);
        IReadOnlyList<VehicleHistoryEntry> items = reloadedStore.LoadForVehicle("uk-2011-lexus-is250");
        Assert.That(items, Has.Count.EqualTo(2));
        Assert.That(items.Single(i => i.EntryId == refEntry.EntryId).ReferenceTier, Is.EqualTo(ReferenceValidationTier.UserDesignated));
        Assert.That(items.Single(i => i.EntryId == maint.EntryId).UserEventDate, Is.EqualTo("2026-12-12"));

        // Guided investigation RelatedSessionIds persistence
        var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempDir, "guided.json"));
        guidedStore.Save(new GuidedInvestigationRecord(
            GuidedInvestigationRecord.SupportedFormatVersion,
            "P0171",
            "7E8",
            "sess-fault-01",
            "uk-2011-lexus-is250",
            "2011 Lexus IS250",
            "v1",
            "none",
            [1],
            [],
            "Compared against cold start baseline",
            1,
            string.Empty,
            ["sess-fault-01", "sess-ref-01"]));

        GuidedInvestigationRecord? match = guidedStore.FindMatch("P0171", "7E8", "sess-fault-01", "uk-2011-lexus-is250");
        Assert.That(match?.RelatedSessionIds, Is.EqualTo(ExpectedRelatedSessions));
    }
}
