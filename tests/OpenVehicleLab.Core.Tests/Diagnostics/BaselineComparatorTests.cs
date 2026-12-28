using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-60. Every car, value and date is invented.</summary>
[TestFixture]
public sealed class BaselineComparatorTests
{
    private const string Trim = "obd.long_term_fuel_trim_bank1";
    private const string Voltage = "obd.control_module_voltage";
    private const string Coolant = "obd.coolant_temp";
    private const byte Hot = 130; // 90 degC
    private static readonly DateTimeOffset Today = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);

    // ---- which recordings may be used ----

    [TestCase(0)]
    [TestCase(2)]
    public void FewerThanThreeHealthyRecordingsAreRefused(int count)
    {
        BaselineComparisonResult result = BaselineComparator.Compare(Target(), [.. Healthy(3).Take(count)]);

        Assert.That(result.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
        Assert.That(result.StatusReason, Does.Contain($"{count} usable healthy recordings; 3 needed"));
        Assert.That(result.Comparisons, Is.Empty);
    }

    [Test]
    public void RecordingsNotMarkedHealthyNeverCount()
    {
        ImmutableArray<BaselineSessionSnapshot> all = [.. Healthy(2), Session("x", 5) with { IsUserDesignatedHealthy = false }];
        BaselineComparisonResult result = BaselineComparator.Compare(Target(), all);

        AssertExcluded(result, ExcludedSessionReason.NotMarkedHealthy, "x");

        // It is ignored before anything else, so its car and origin do not matter either.
        ImmutableArray<BaselineSessionSnapshot> other = [.. Healthy(3), Session("x", 5) with { IsUserDesignatedHealthy = false, VehicleKey = "other", EvidenceOrigin = EvidenceOrigin.Physical }];
        Assert.That(BaselineComparator.Compare(Target(), other).Status, Is.EqualTo(BaselineStatus.Ready));
    }

    [Test]
    public void TwoCarsOfOneModelAreKeptApartByTheirGarageSlot()
    {
        ImmutableArray<BaselineSessionSnapshot> other = [.. Healthy(3).Select(static s => s with { GarageSlotId = "slot-2" })];
        BaselineSessionSnapshot mine = Target() with { GarageSlotId = "slot-1" };

        BaselineComparisonResult result = BaselineComparator.Compare(mine, other);

        AssertExcluded(result, ExcludedSessionReason.OtherGarageSlot, "h1", "h2", "h3");
        Assert.That(result.StatusReason, Does.Contain("3 of another car's slot"));
        Assert.That(BaselineComparator.Compare(mine, [.. Healthy(3).Select(static s => s with { GarageSlotId = "SLOT-1" })]).Status,
            Is.EqualTo(BaselineStatus.Ready), "labels are compared without case");
        Assert.That(BaselineComparator.Compare(mine, Healthy(3)).Status, Is.EqualTo(BaselineStatus.Ready), "recordings from before slots");
    }

    [Test]
    public void ARecordingWithoutASlotNeverMixesTwoSlots()
    {
        ImmutableArray<BaselineSessionSnapshot> mixed =
        [
            .. Healthy(3).Select(static s => s with { GarageSlotId = "slot-1" }),
            Session("x", 5) with { GarageSlotId = "slot-2" },
        ];

        AssertExcluded(BaselineComparator.Compare(Target(), mixed), ExcludedSessionReason.OtherGarageSlot, "h1", "h2", "h3", "x");
        Assert.That(BaselineComparator.Compare(Target(), [.. mixed.Take(3)]).Status, Is.EqualTo(BaselineStatus.Ready));
    }

    [TestCase(EvidenceOrigin.Synthetic, EvidenceOrigin.Physical)]
    [TestCase(EvidenceOrigin.Physical, EvidenceOrigin.Synthetic)]
    [TestCase(EvidenceOrigin.Physical, EvidenceOrigin.Unknown)]
    [TestCase(EvidenceOrigin.Unknown, EvidenceOrigin.Unknown)]
    public void OriginsAreNeverMixed(EvidenceOrigin target, EvidenceOrigin one)
    {
        BaselineSessionSnapshot[] healthy = [.. Healthy(4).Select(s => s with { EvidenceOrigin = target })];
        healthy[1] = healthy[1] with { EvidenceOrigin = one };
        BaselineComparisonResult result = BaselineComparator.Compare(Target() with { EvidenceOrigin = target }, [.. healthy]);

        Assert.That(result.Status, Is.EqualTo(BaselineStatus.OriginMismatch));
        Assert.That(result.Comparisons, Is.Empty);
    }

    [TestCase("car", "other")]
    [TestCase("car", " ")]
    [TestCase("", "")]
    public void CarsAreNeverMixed(string target, string one)
    {
        BaselineSessionSnapshot[] healthy = [.. Healthy(4).Select(s => s with { VehicleKey = target })];
        healthy[2] = healthy[2] with { VehicleKey = one };
        BaselineComparisonResult result = BaselineComparator.Compare(Target() with { VehicleKey = target }, [.. healthy]);

        Assert.That(result.Status, Is.EqualTo(BaselineStatus.VehicleMismatch));
        Assert.That(result.StatusReason, Does.Not.Contain("other"));
        Assert.That(result.Comparisons, Is.Empty);
    }

    [Test]
    public void ANewCalibrationStartsAgainUntilThreeRecordingsExist()
    {
        ImmutableArray<ObdCalibrationId> updated = [new("7E8", "NEW-CAL")];
        BaselineSessionSnapshot target = Target() with { CalibrationIds = updated };
        BaselineComparisonResult first = BaselineComparator.Compare(target, Healthy(3));
        AssertExcluded(first, ExcludedSessionReason.CalibrationChanged, "h1", "h2", "h3");
        Assert.That(first.StatusReason, Does.Contain("calibration"));

        ImmutableArray<BaselineSessionSnapshot> later = [.. Healthy(3), .. Enumerable.Range(1, 3).Select(i => Session($"n{i}", 10 + i) with { CalibrationIds = updated })];
        BaselineComparisonResult second = BaselineComparator.Compare(target, later);
        Assert.That(second.Status, Is.EqualTo(BaselineStatus.Ready));
        Assert.That(second.BaselineSessionIds, Is.EqualTo("n1 n2 n3".Split(' ')));
        Assert.That(second.ExcludedSessions, Has.Length.EqualTo(3));
    }

    [Test]
    public void CalibrationIsComparedAsASetAndAMissingOneIsNotTheSame()
    {
        ImmutableArray<ObdCalibrationId> ids = [new("7E8", "A"), new("7E8", "0011AABB", null, 0x06)];
        ImmutableArray<ObdCalibrationId> sameInOtherOrder = [ids[1], ids[0], ids[0], new("7E8", "ECM-Engine", null, 0x0A)];
        ImmutableArray<ObdCalibrationId> otherCvn = [ids[0], new("7E8", "0011AABC", null, 0x06)];
        BaselineSessionSnapshot target = Target() with { CalibrationIds = ids };

        Assert.That(BaselineComparator.Compare(target, [.. Healthy(3).Select(s => s with { CalibrationIds = sameInOtherOrder })]).Status, Is.EqualTo(BaselineStatus.Ready));
        AssertExcluded(BaselineComparator.Compare(target, [.. Healthy(3).Select(s => s with { CalibrationIds = otherCvn })]), ExcludedSessionReason.CalibrationChanged, "h1", "h2", "h3");
        AssertExcluded(BaselineComparator.Compare(target, [.. Healthy(3).Select(s => s with { CalibrationIds = [] })]), ExcludedSessionReason.CalibrationChanged, "h1", "h2", "h3");

        BaselineComparisonResult neverRead = BaselineComparator.Compare(Target() with { CalibrationIds = default }, [.. Healthy(3).Select(s => s with { CalibrationIds = [] })]);
        Assert.That(neverRead.Status, Is.EqualTo(BaselineStatus.Ready));
        Assert.That(neverRead.Limitations, Has.Some.Contains("calibration"));
    }

    [TestCase(VehicleHistoryEntryKind.RepairEvent)]
    [TestCase(VehicleHistoryEntryKind.MaintenanceEvent)]
    public void ARepairStartsANewBaseline(VehicleHistoryEntryKind kind)
    {
        // h1, h2 and h3 are from 1, 2 and 3 June.
        BaselineComparisonResult result = BaselineComparator.Compare(Target(), Healthy(3), [Event("2026-06-02", kind)]);
        AssertExcluded(result, ExcludedSessionReason.RepairOrMaintenance, "h1", "h2");
        Assert.That(result.StatusReason, Does.Contain("repair"));
    }

    [Test]
    public void OnlyARepairOfThisCarBetweenTheRecordingsCounts()
    {
        VehicleHistoryEntry[] harmless =
        [
            Event("2026-05-31"), Event("2026-06-21"), Event("2026-06-10") with { VehicleProfileId = "other" },
            Event("2026-06-10", VehicleHistoryEntryKind.UserNote),
        ];
        Assert.That(BaselineComparator.Compare(Target(), Healthy(3), [.. harmless]).Status, Is.EqualTo(BaselineStatus.Ready));
    }

    [Test]
    public void ARepairWithoutAReadableDateCountsUntilTheDayItWasWritten()
    {
        VehicleHistoryEntry undated = Event("last week") with { CreatedUtc = "2026-06-02 08:00:00 UTC" };
        AssertExcluded(BaselineComparator.Compare(Target(), Healthy(3), [undated]), ExcludedSessionReason.RepairOrMaintenance, "h1", "h2");
        AssertExcluded(BaselineComparator.Compare(Target(), Healthy(3), [undated with { CreatedUtc = "?" }]), ExcludedSessionReason.RepairOrMaintenance, "h1", "h2", "h3");
    }

    [TestCase("usb-obd")]
    [TestCase("")]
    public void AnotherAdapterStartsANewBaseline(string family)
    {
        BaselineComparisonResult result = BaselineComparator.Compare(Target() with { AdapterFamily = family }, Healthy(3));
        AssertExcluded(result, ExcludedSessionReason.AdapterChanged, "h1", "h2", "h3");
        Assert.That(result.StatusReason, Does.Contain("adapter"));
    }

    [Test]
    public void PartialLaterAndRepeatedRecordingsAreLeftOutAndNamed()
    {
        ImmutableArray<BaselineSessionSnapshot> good = Healthy(2);
        BaselineSessionSnapshot partial = Session("p", 4);
        partial = partial with { Report = partial.Report with { IsPartialAnalysis = true, PartialAnalysisReason = "cut" } };
        BaselineSessionSnapshot copy = good[0] with { SessionId = "copy", Report = good[0].Report with { EvidenceDigest = "abc" } };
        good = good.SetItem(0, good[0] with { Report = copy.Report });

        BaselineComparisonResult result = BaselineComparator.Compare(Target(), [.. good, good[1], copy, partial, Session("late", 21), Target()]);
        Assert.That(result.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
        Assert.That(result.ExcludedSessions.Select(e => $"{e.SessionId} {e.Reason}"),
            Is.EqualTo("h2 SameRecording,copy SameRecording,p PartialAnalysis,late NotEarlierThanTarget,today SameRecording".Split(',')));
        Assert.That(result.ExcludedSessions.All(e => e.Detail.Length > 0), Is.True);
    }

    [Test]
    public void APartialTargetIsComparedButSaysSo()
    {
        BaselineSessionSnapshot target = Target();
        BaselineComparisonResult result = BaselineComparator.Compare(target with { Report = target.Report with { IsPartialAnalysis = true } }, Healthy(3));
        Assert.That(result.Limitations, Has.Some.Contains("only in part"));
    }

    // ---- operating regimes ----

    [Test]
    public void OnlyTheSameRegimeIsCompared()
    {
        ImmutableArray<BaselineSessionSnapshot> parked = [.. Enumerable.Range(1, 3).Select(i => Session($"h{i}", i, Parked()))];
        BaselineComparisonResult result = BaselineComparator.Compare(Target(), parked);

        Assert.That(result.Comparisons, Is.Not.Empty);
        Assert.That(result.Comparisons.Select(c => (c.OperatingRegime, c.Assessment, c.Baseline)).Distinct(),
            Is.EqualTo(new List<(OperatingRegime, DriftAssessment, BaselineEnvelope?)> { (OperatingRegime.WarmIdle, DriftAssessment.NotComparable, null) }));
        Assert.That(result.Comparisons[0].Reason, Does.Contain("No matching baseline regime in >= 3 healthy sessions"));
    }

    [TestCase(800, 130, 0, OperatingRegime.WarmIdle)]
    [TestCase(400, 110, 0, OperatingRegime.WarmIdle)]
    [TestCase(1_000, 130, 0, OperatingRegime.WarmIdle)]
    [TestCase(2_200, 110, 0, OperatingRegime.SteadyElevatedRpm)]
    [TestCase(2_800, 130, 0, OperatingRegime.SteadyElevatedRpm)]
    [TestCase(0, 75, 0, OperatingRegime.ColdSoak)]
    [TestCase(399, 130, 0, null)]
    [TestCase(1_001, 130, 0, null)]
    [TestCase(2_199, 130, 0, null)]
    [TestCase(2_801, 130, 0, null)]
    [TestCase(800, 109, 0, null)]
    [TestCase(800, 130, 1, null)]
    [TestCase(2_500, 130, 1, null)]
    [TestCase(0, 76, 0, null)]
    public void EdgesOfTheRegimes(int rpm, byte coolant, byte speed, OperatingRegime? expected)
    {
        SyntheticRecording car = Steady(rpm, coolant, speed: speed).Live(0, 0x46, 50);
        Assert.That(Regimes(car), Is.EqualTo(expected is { } regime ? new List<OperatingRegime> { regime } : []));
    }

    [Test]
    public void WithoutOutsideTemperatureACoolantCloseToTheIntakeCountsAsCold()
    {
        // 41 degC coolant. Intake 36 degC is close enough, 35 degC is not.
        SyntheticRecording Hot(byte intake) => Steady(0, 81).Live(1, 0x0F, intake);
        Assert.That(Regimes(Hot(76)), Is.EqualTo(new List<OperatingRegime> { OperatingRegime.ColdSoak }));
        Assert.That(Regimes(Hot(75)), Is.Empty);
        Assert.That(Regimes(Hot(76).Live(1, 0x46, 76)), Is.Empty);
    }

    [Test]
    public void AnEngineThatRanAlreadyIsNotAColdSoak()
    {
        SyntheticRecording car = new SyntheticRecording().Live(0, 0x0C, 0x0C, 0x80);
        for (int i = 10; i < 14; i++)
        {
            car.Live(i, 0x0C, 0, 0).Live(i, 0x05, 60).Live(i, 0x42, 0x30, 0x00);
        }

        Assert.That(Regimes(car), Is.Empty);
    }

    [Test]
    public void WithoutVehicleSpeedTheEngineSpeedMustStayInTheBandForTenSeconds()
    {
        Assert.That(Regimes(Steady(2_500, Hot, count: 11, speed: null)), Is.EqualTo(new List<OperatingRegime> { OperatingRegime.SteadyElevatedRpm }));
        Assert.That(Regimes(Steady(2_500, Hot, count: 10, speed: null)), Is.Empty);

        BaselineComparisonResult result = Compare(Steady(800, Hot, count: 11, speed: null), Steady(800, Hot, count: 11, speed: null));
        Assert.That(result.Limitations, Has.Some.Contains("vehicle speed"));

        // A speed that this ECU does give, but not near the reading, is missing information, not a standing car.
        Assert.That(Regimes(Steady(800, Hot, count: 11, speed: null).Live(60, 0x0D, 0)), Is.Empty);
    }

    [TestCase(true, ReferenceRecordingCategory.None)]
    [TestCase(false, ReferenceRecordingCategory.BatteryAndCharging)]
    public void ElectricalLoadIsOnlyEverTakenFromTheUsersMark(bool marked, ReferenceRecordingCategory category)
    {
        BaselineSessionSnapshot target = Target() with { HasElectricalLoad = marked, ReferenceCategory = category };
        BaselineComparisonResult unmarked = BaselineComparator.Compare(target, Healthy(3));
        Assert.That(unmarked.Comparisons.Select(c => c.OperatingRegime).Distinct(), Is.EqualTo(new List<OperatingRegime> { OperatingRegime.LoadedElectrical }));
        Assert.That(unmarked.Comparisons.Select(c => c.Assessment).Distinct(), Is.EqualTo(new List<DriftAssessment> { DriftAssessment.NotComparable }));

        BaselineComparisonResult alike = BaselineComparator.Compare(target, [.. Healthy(3).Select(s => s with { HasElectricalLoad = true })]);
        Assert.That(Of(alike, Trim).Assessment, Is.EqualTo(DriftAssessment.WithinBaseline));
    }

    [Test]
    public void FreezeFramesAndUnnamedModulesNeverEnter()
    {
        SyntheticRecording Car() => Steady(800, Hot).Raw(1, "7E8", 0x02, 0x07, "420700FF").Live(1, 0x07, ecu: null, 0xFF).Live(1, 0x07, "7E9", 0xFF);
        BaselineComparisonResult result = Compare(Car(), Steady(800, Hot));

        Assert.That(result.Comparisons.Select(c => c.SourceEcu).Distinct(), Is.EqualTo(new List<string> { "7E8" }));
        Assert.That(Of(result, Trim).Target.Highest, Is.Zero);
        Assert.That(result.Notes, Has.Some.Contains("7E9").And.Some.Contains("no ECU name"));
    }

    // ---- statistics ----

    [Test]
    public void EnvelopeMatchesTheHandCalculation()
    {
        // Five recordings of 3 readings: 11, 12, 13, 14 and 30 V, each with one reading 1 V lower and one 1 V higher.
        // Medians 11 12 13 14 30: median 13, Q1 12, Q3 14, IQR 2. Distances 2 1 0 1 17: MAD 1.
        // Fifteen readings of equal weight: 5 % is the first (10), 95 % is the fifteenth (31).
        ImmutableArray<BaselineSessionSnapshot> healthy = HealthyVolts(1, 11, 12, 13, 14, 30);
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, Volts(16, 16, 16)), healthy), Voltage);

        Assert.That(result.Baseline, Is.EqualTo(new BaselineEnvelope(5, 15, 13m, 12m, 14m, 2m, 1m, 10m, 31m, 10m, 31m)));
        Assert.That((result.SignedDeltaFromMedian, result.NormalizedDeviation, result.DeviationScale), Is.EqualTo((3m, 3m, "MAD")));
        Assert.That(result.Assessment, Is.EqualTo(DriftAssessment.WithinBaseline));
    }

    [Test]
    public void QuartilesAreInterpolated()
    {
        // Medians 10 12 16 20: median 14, Q1 10 + 0.75 * 2 = 11.5, Q3 16 + 0.25 * 4 = 17, distances 4 2 2 6: MAD 3.
        ImmutableArray<BaselineSessionSnapshot> healthy = HealthyVolts(0, 10, 12, 16, 20);
        BaselineEnvelope envelope = Of(BaselineComparator.Compare(Session("today", 20, Volts(14, 14, 14)), healthy), Voltage).Baseline!;

        Assert.That((envelope.Median, envelope.Q1, envelope.Q3, envelope.Iqr, envelope.Mad), Is.EqualTo((14m, 11.5m, 17m, 5.5m, 3m)));
    }

    [Test]
    public void ALongRecordingDoesNotOutweighShortOnes()
    {
        // 97 readings at 14 V against 3 and 3 at 12 V. By count, 12 V would be only 5.8 % of all readings.
        ImmutableArray<BaselineSessionSnapshot> healthy =
        [
            Session("h1", 1, Volts([.. Enumerable.Repeat(14, 97)])), Session("h2", 2, Volts(12, 12, 12)), Session("h3", 3, Volts(12, 12, 12)),
        ];
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, Volts(12, 12, 12)), healthy), Voltage);

        Assert.That((result.Baseline!.Median, result.Baseline.P5, result.Baseline.P95, result.Baseline.TotalBaselineSamples), Is.EqualTo((12m, 12m, 14m, 103)));
    }

    [Test]
    public void OneOddReadingInALongRecordingDoesNotWidenTheBand()
    {
        // 40 readings each. One reading of 20 V is 1 of 120, less than the highest 5 %.
        int[] normal = [.. Enumerable.Repeat(14, 40)];
        ImmutableArray<BaselineSessionSnapshot> healthy =
            [Session("h1", 1, Volts([.. normal[..39], 20])), Session("h2", 2, Volts([.. normal[..20], .. Enumerable.Repeat(13, 20)])), Session("h3", 3, Volts([.. normal]))];
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, Volts(16, 16, 16)), healthy), Voltage);

        Assert.That((result.Baseline!.P95, result.Baseline.ObservedMax), Is.EqualTo((14m, 20m)));
        Assert.That((result.Assessment, result.HasReadingOutsideObservedRange, result.DeviationScale), Is.EqualTo((DriftAssessment.OutsideBaselineBand, false, "IQR")));
    }

    [TestCase(14, DriftAssessment.WithinBaseline)]
    [TestCase(15, DriftAssessment.OutsideBaselineBand)]
    [TestCase(13, DriftAssessment.OutsideBaselineBand)]
    public void AConstantValueIsComparedWithoutDividing(int now, DriftAssessment expected)
    {
        ImmutableArray<BaselineSessionSnapshot> healthy = [.. Enumerable.Range(1, 3).Select(i => Session($"h{i}", i, Volts(14, 14, 14)))];
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, Volts(now, now, now)), healthy), Voltage);

        Assert.That((result.Baseline!.Mad, result.Baseline.Iqr), Is.EqualTo((0m, 0m)));
        Assert.That((result.Assessment, result.NormalizedDeviation, result.DeviationScale), Is.EqualTo((expected, (decimal?)null, (string?)null)));
        Assert.That(result.SignedDeltaFromMedian, Is.EqualTo(now - 14m));
        Assert.That(result.HasReadingOutsideObservedRange, Is.EqualTo(now != 14));
    }

    [Test]
    public void WhenMadIsZeroTheIqrIsTheScale()
    {
        // Medians 14 14 14 16 16: median 14, distances 0 0 0 2 2: MAD 0, IQR 2.
        ImmutableArray<BaselineSessionSnapshot> healthy = HealthyVolts(0, 14, 14, 14, 16, 16);
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, Volts(17, 17, 17)), healthy), Voltage);

        Assert.That((result.NormalizedDeviation, result.DeviationScale, result.Assessment), Is.EqualTo((1.5m, "IQR", DriftAssessment.OutsideBaselineBand)));
    }

    // ---- drift ----

    private static IEnumerable<TestCaseData> Shifts()
    {
        yield return new TestCaseData(Trim, (byte)0x07, new byte[] { 0x99 }, 19.53125m).SetArgDisplayNames("fuel trim");
        yield return new TestCaseData(Voltage, (byte)0x42, new byte[] { 0x2E, 0xE0 }, 12m).SetArgDisplayNames("voltage");
        yield return new TestCaseData("obd.maf_air_flow", (byte)0x10, new byte[] { 0x03, 0xE8 }, 10m).SetArgDisplayNames("air flow");
        yield return new TestCaseData(Coolant, (byte)0x05, new byte[] { 0x96 }, 110m).SetArgDisplayNames("coolant");
    }

    [TestCaseSource(nameof(Shifts))]
    public void AShiftedValueIsOutsideAndKeepsItsEvidence(string signal, byte pid, byte[] data, decimal expected)
    {
        ImmutableArray<BaselineSessionSnapshot> healthy = [.. Enumerable.Range(0, 3).Select(i => Session($"h{i}", i + 1, FullIdle((byte)(i - 1))))];
        Assert.That(BaselineComparator.Compare(Session("today", 20, FullIdle(0)), healthy).Comparisons
            .Where(c => c.Assessment == DriftAssessment.OutsideBaselineBand).Select(c => c.SignalId), Is.Empty);

        BaselineComparisonResult all = BaselineComparator.Compare(Session("today", 20, FullIdle(0, pid, data)), healthy);
        SignalDriftResult result = Of(all, signal);
        Assert.That((result.Assessment, result.Target.Median, result.OperatingRegime), Is.EqualTo((DriftAssessment.OutsideBaselineBand, expected, OperatingRegime.WarmIdle)));
        Assert.That(result.SignedDeltaFromMedian, Is.EqualTo(expected - result.Baseline!.Median));
        Assert.That(result.EvidenceReferences, Is.Not.Empty.And.Unique);
        Assert.That(result.EvidenceReferences.All(r => r.RawHex == Convert.ToHexString([0x41, pid, .. data])), Is.True);
        Assert.That(result.Limitations, Does.Contain("A fault present in every baseline session will appear normal."));
    }

    [Test]
    public void ACalculatedValueIsComparedWithItsInputsAsEvidence()
    {
        ImmutableArray<BaselineSessionSnapshot> healthy = [.. Enumerable.Range(0, 3).Select(i => Session($"h{i}", i + 1, FullIdle(0)))];
        SignalDriftResult result = Of(BaselineComparator.Compare(Session("today", 20, FullIdle(0, 0x07, [0x99])), healthy), DerivedSignalCatalog.TotalFuelTrimBank1);

        Assert.That((result.Assessment, result.Target.Median), Is.EqualTo((DriftAssessment.OutsideBaselineBand, 19.53125m)));
        Assert.That(result.EvidenceReferences.Select(r => r.RawHex[..4]).Distinct(), Is.EquivalentTo("4106 4107".Split(' ')));
    }

    [Test]
    public void AirFlowFromPressureAndFromLoadAreNeverCompared()
    {
        static SyntheticRecording Car(bool load)
        {
            SyntheticRecording car = Steady(800, Hot);
            for (int i = 0; i < 4; i++)
            {
                car.Live(i, 0x10, 0x03, 0xE8).Live(i, 0x0F, 60);
                _ = load ? car.Live(i, 0x33, 100).Live(i, 0x04, 102) : car.Live(i, 0x0B, 40);
            }

            return car;
        }

        SignalDriftResult result = Of(Compare(Car(load: true), Car(load: false)), DerivedSignalCatalog.MafVsSpeedDensityRatio);
        Assert.That((result.Assessment, result.Subject), Is.EqualTo((DriftAssessment.NotComparable, DerivedSignalCatalog.LoadSubject)));
        Assert.That(result.Reason, Does.Contain("0 healthy sessions"));
    }

    [TestCase((byte)0x1F, 5, "counts up")]
    [TestCase((byte)0x2F, 5, "fuel")]
    [TestCase((byte)0x0F, 5, "weather")]
    public void CountersAndWeatherAreShownButNotJudged(byte pid, byte now, string why)
    {
        SyntheticRecording Car(byte value)
        {
            SyntheticRecording car = Steady(800, Hot);
            for (int i = 0; i < 4; i++)
            {
                _ = pid == 0x1F ? car.Live(i, pid, value, 0) : car.Live(i, pid, value);
            }

            return car;
        }

        string id = ObdPidCatalog.All.Single(p => p.ParameterId == pid).SignalId;
        SignalDriftResult result = Of(Compare(Car(now), Car(100)), id);
        Assert.That(result.Assessment, Is.EqualTo(DriftAssessment.NotComparable));
        Assert.That(result.Reason, Does.Contain(why));
        Assert.That(result.Baseline, Is.Not.Null);
    }

    [Test]
    public void TemperaturesBeforeAColdStartFollowTheWeather()
    {
        BaselineComparisonResult result = Compare(Steady(0, 45), Steady(0, 65));
        Assert.That(Of(result, Coolant).Assessment, Is.EqualTo(DriftAssessment.NotComparable));
        Assert.That(Of(result, Trim).Assessment, Is.EqualTo(DriftAssessment.WithinBaseline));
    }

    [Test]
    public void TwoReadingsAreTooFew()
    {
        BaselineComparisonResult result = Compare(Steady(800, Hot, count: 2), Steady(800, Hot));
        Assert.That(Of(result, Trim).Assessment, Is.EqualTo(DriftAssessment.NotComparable));
        Assert.That(Of(result, Trim).Reason, Does.Contain("2 readings; 3 needed"));

        // Two readings in a healthy recording do not count either.
        BaselineComparisonResult thin = Compare(Steady(800, Hot), Steady(800, Hot, count: 2));
        Assert.That(Of(thin, Trim).Assessment, Is.EqualTo(DriftAssessment.NotComparable));
    }

    [Test]
    public void AValueThatDisappearedIsNamed()
    {
        BaselineComparisonResult result = Compare(Steady(800, Hot), Volts(14, 14, 14));
        Assert.That(result.Notes, Has.Some.Contains(Voltage));
    }

    [Test]
    [NonParallelizable]
    public void TheAnswerDoesNotDependOnThePcLanguage()
    {
        ImmutableArray<BaselineSessionSnapshot> healthy = [.. Enumerable.Range(0, 3).Select(i => Session($"h{i}", i + 1, FullIdle((byte)(i - 1))))];
        BaselineSessionSnapshot target = Session("today", 20, FullIdle(0, 0x07, [0x99]));
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            string[] answers = [.. "en-US fr-FR fa-IR en-US".Split(' ').Select(name =>
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
                return JsonSerializer.Serialize(BaselineComparator.Compare(target, healthy, [Event("2026-05-01")]));
            })];
            Assert.That(answers.Distinct().Count(), Is.EqualTo(1));
            Assert.That(answers[0], Does.Contain("19.53125"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    // ---- invented recordings ----

    /// <summary>One reading a second of engine speed, coolant, long-term trim (0 %) and, unless null, vehicle speed.</summary>
    private static SyntheticRecording Steady(int rpm, byte coolant, int count = 4, byte? speed = 0)
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < count; i++)
        {
            car.Live(i, 0x0C, (byte)(rpm * 4 >> 8), (byte)(rpm * 4)).Live(i, 0x05, coolant).Live(i, 0x07, 0x80);
            _ = speed is { } kmh ? car.Live(i, 0x0D, kmh) : car;
        }

        return car;
    }

    private static SyntheticRecording Parked() => Steady(0, 60);

    private static SyntheticRecording Volts(params int[] volts)
    {
        SyntheticRecording car = Steady(800, Hot, volts.Length);
        for (int i = 0; i < volts.Length; i++)
        {
            car.Live(i, 0x42, (byte)(volts[i] * 1_000 >> 8), (byte)(volts[i] * 1_000));
        }

        return car;
    }

    /// <summary>One recording for each median, with one reading below and one above it.</summary>
    private static ImmutableArray<BaselineSessionSnapshot> HealthyVolts(int spread, params int[] medians) =>
        [.. medians.Select((v, i) => Session($"h{i}", i + 1, Volts(v - spread, v, v + spread)))];

    /// <summary>Warm idle with every value of <see cref="Shifts"/>. One of them can be replaced.</summary>
    private static SyntheticRecording FullIdle(byte change, byte replaced = 0, byte[]? data = null)
    {
        (byte Pid, byte[] Data)[] values =
        [
            (0x0C, [0x0C, 0x80]), (0x0D, [0]), (0x05, [(byte)(Hot + change)]), (0x06, [0x80]), (0x07, [(byte)(0x80 + change)]),
            (0x42, [0x36, (byte)(0xB0 + change)]), (0x10, [0x01, (byte)(0x2C + change)]),
        ];
        var car = new SyntheticRecording();
        for (int i = 0; i < 5; i++)
        {
            foreach ((byte pid, byte[] normal) in values)
            {
                car.Live(i, pid, pid == replaced ? data! : normal);
            }
        }

        return car;
    }

    private static BaselineSessionSnapshot Session(string id, int day, SyntheticRecording? car = null) => new(
        id, new DateTimeOffset(2026, 6, day, 12, 0, 0, TimeSpan.Zero), EvidenceOrigin.Synthetic, "car", IsUserDesignatedHealthy: true, "esp32",
        [new("7E8", "CAL-1")], (car ?? Steady(800, Hot)).Report(EvidenceOrigin.Synthetic));

    private static BaselineSessionSnapshot Target() => Session("today", Today.Day) with { IsUserDesignatedHealthy = false };

    private static ImmutableArray<BaselineSessionSnapshot> Healthy(int count) => [.. Enumerable.Range(1, count).Select(i => Session($"h{i}", i))];

    private static BaselineComparisonResult Compare(SyntheticRecording target, SyntheticRecording healthy) =>
        BaselineComparator.Compare(Session("today", Today.Day, target), [.. Enumerable.Range(1, 3).Select(i => Session($"h{i}", i, healthy))]);

    private static List<OperatingRegime> Regimes(SyntheticRecording car) =>
        [.. Compare(car, Steady(800, Hot)).Comparisons.Select(c => c.OperatingRegime).Distinct()];

    private static SignalDriftResult Of(BaselineComparisonResult result, string signalId) => result.Comparisons.Single(c => c.SignalId == signalId);

    private static VehicleHistoryEntry Event(string date, VehicleHistoryEntryKind kind = VehicleHistoryEntryKind.RepairEvent) => new(
        "e", VehicleHistoryEntry.SupportedFormatVersion, "car", "", kind, "test", null, date, "Invented", "", null, null, null,
        ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], "2026-06-20 08:00:00 UTC");

    private static void AssertExcluded(BaselineComparisonResult result, ExcludedSessionReason reason, params string[] ids)
    {
        Assert.That(result.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
        Assert.That(result.ExcludedSessions.Select(e => (e.SessionId, e.Reason)), Is.EqualTo(ids.Select(id => (id, reason))));
        Assert.That(result.Comparisons, Is.Empty);
    }
}
