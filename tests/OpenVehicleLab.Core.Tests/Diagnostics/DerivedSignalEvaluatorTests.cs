using System.Collections.Immutable;
using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-30. Every reading is invented, and every expected number was worked out by hand.</summary>
[TestFixture]
public sealed class DerivedSignalEvaluatorTests
{
    private const long Hz = 1_000_000;

    // ---- exact values ----

    [TestCase(0x8D, 0x99, 29.6875)]   // +10.15625 and +19.53125
    [TestCase(0x70, 0x78, -18.75)]    // -12.5 and -6.25
    [TestCase(0x80, 0x80, 0)]         // a real zero is a value
    public void TotalTrimIsTheExactSum(byte shortTerm, byte longTerm, decimal expected)
    {
        var car = new SyntheticRecording().Live(1, 0x06, shortTerm).Live(1.5, 0x07, longTerm).Live(2, 0x08, shortTerm).Live(2.5, 0x09, longTerm);

        foreach (string id in new[] { DerivedSignalCatalog.TotalFuelTrimBank1, DerivedSignalCatalog.TotalFuelTrimBank2 })
        {
            DerivedSignalSample s = car.Single(id);
            Assert.That((s.Value, s.Unit, s.Validity, s.NotAssessedReason), Is.EqualTo(((decimal?)expected, "%", SampleValidity.Valid, (string?)null)));
        }
    }

    [Test]
    public void EveryValueLinksToExactlyTheReadingsItUsed()
    {
        DerivedSignalSample s = new SyntheticRecording().Live(1, 0x0C, 0x0C, 0x80).Live(2, 0x06, 0x8D).Live(3, 0x07, 0x99)
            .Single(DerivedSignalCatalog.TotalFuelTrimBank1);

        Assert.That(s.InputEvidenceReferences.Select(r => (r.AppendIndex, r.RawHex)), Is.EqualTo(new (long?, string)[] { (2, "41068D"), (3, "410799") }));
        Assert.That((s.SourceEcu, s.ClockSegmentId, s.TimestampTicks), Is.EqualTo(("7E8", (int?)1, (long?)(3 * Hz))));
    }

    [Test]
    public void EachReadingGetsItsNearestPartner()
    {
        var car = new SyntheticRecording().Live(0, 0x07, 0x80).Live(1, 0x06, 0x90).Live(10, 0x06, 0xA0).Live(11, 0x07, 0x90);

        Assert.That(car.Of(DerivedSignalCatalog.TotalFuelTrimBank1).Select(s => s.Value), Is.EqualTo(new decimal?[] { 12.5m, 37.5m }));
    }

    [Test]
    public void BankDifferenceIsASizeAndNeedsAllFourReadingsTogether()
    {
        // Bank 1: -12.5 - 6.25 = -18.75. Bank 2: 0 + 0.78125. The size of the difference is 19.53125.
        SyntheticRecording Trims(double last) => new SyntheticRecording().Live(1, 0x06, 0x70).Live(1.2, 0x07, 0x78).Live(1.4, 0x08, 0x80).Live(last, 0x09, 0x81);

        Assert.That(Trims(3).Single(DerivedSignalCatalog.FuelTrimBankDelta).Value, Is.EqualTo(19.53125m));
        Assert.That(Trims(3).Single(DerivedSignalCatalog.FuelTrimBankDelta).InputEvidenceReferences, Has.Length.EqualTo(4));
        Assert.That(Trims(3.1).Single(DerivedSignalCatalog.FuelTrimBankDelta).Value, Is.Null);
    }

    [Test]
    public void ReadingsOnEitherSideOfTheAnchorMayNotAddUpToMoreThanTheLimit()
    {
        // Each is within 2 s of the first input, but they are 3 s apart from each other.
        var car = new SyntheticRecording().Live(1, 0x07, 0x80).Live(2.5, 0x06, 0x80).Live(2.5, 0x08, 0x80).Live(4, 0x09, 0x80);

        Assert.That(car.Single(DerivedSignalCatalog.FuelTrimBankDelta).Value, Is.Null);
    }

    [TestCase(60, 30, 30)]
    [TestCase(90, 20, 13.3333)]
    [TestCase(60, -20, -20)]   // cooling is a real negative value
    public void WarmupRateIsPerMinute(int seconds, int change, decimal expected)
    {
        var car = new SyntheticRecording();
        for (int t = 0; t <= seconds; t += 10)
        {
            car.Live(t, 0x0C, 0x0C, 0x80).Live(t, 0x05, (byte)(60 + (change * t / seconds)));
        }

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.CoolantWarmupRate);
        Assert.That((s.Value, s.Unit), Is.EqualTo(((decimal?)expected, "degC/min")));
    }

    [Test]
    public void ChargingSpreadLinksBothExtremesFirstAndIgnoresAStoppedEngine()
    {
        var car = new SyntheticRecording()
            .Live(0, 0x0C, 0, 0).Live(0.1, 0x42, 0x2E, 0xE0)            // 12.000 V, engine off
            .Live(10, 0x0C, 0x0C, 0x80).Live(10.1, 0x42, 0x37, 0x2D)    // 14.125 V
            .Live(20, 0x0C, 0x0C, 0x80).Live(20.1, 0x42, 0x35, 0xE8)    // 13.800 V
            .Live(30, 0x0C, 0x0C, 0x80).Live(30.1, 0x42, 0x36, 0xB0);   // 14.000 V

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.ChargingVoltageDelta);
        Assert.That(s.Value, Is.EqualTo(0.325m));
        Assert.That(string.Join(' ', s.InputEvidenceReferences.Take(2).Select(r => r.RawHex)), Is.EqualTo("4142372D 414235E8"));
        Assert.That(s.InputEvidenceReferences.Select(r => r.RawHex), Does.Not.Contain("41422EE0"));
    }

    [Test]
    public void OneVoltageReadingIsNotASpreadOfZero()
    {
        var car = new SyntheticRecording().Live(10, 0x0C, 0x0C, 0x80).Live(10.1, 0x42, 0x37, 0x2D);
        Assert.That(car.Single(DerivedSignalCatalog.ChargingVoltageDelta).NotAssessedReason, Does.Contain("2 needed"));
    }

    [Test]
    public void SupplyDropSaysTheAdapterVoltageWasNotRecordedAndWorksOnceItIs()
    {
        SyntheticRecording car = new SyntheticRecording().Live(1, 0x42, 0x36, 0xB0);   // 14.000 V
        Assert.That(car.Single(DerivedSignalCatalog.SupplyVoltageDrop).NotAssessedReason, Does.Contain("Adapter voltage not recorded in session"));

        AdapterVoltageReading At(int segment, long ticks) => new(new FixedPointValue(143, -1), segment, ticks, new("s", 99, segment, ticks, 99, null, "14.3V", false));
        DerivedSignalSample s = car.Evaluate(At(1, 2 * Hz)).Samples.Single(x => x.SignalId == DerivedSignalCatalog.SupplyVoltageDrop);
        Assert.That(s.Value, Is.EqualTo(0.3m));
        Assert.That(s.InputEvidenceReferences.Select(r => r.AppendIndex), Is.EquivalentTo(new long?[] { 1, 99 }));

        foreach (AdapterVoltageReading wrong in new[] { At(2, 2 * Hz), At(1, 9 * Hz) })
        {
            Assert.That(car.Evaluate(wrong).Samples.Where(x => x.SignalId == DerivedSignalCatalog.SupplyVoltageDrop).Select(x => x.Value), Is.All.Null);
        }
    }

    [Test]
    public void SwitchingRateCountsCrossingsPerSecond()
    {
        // 11 readings, 0.2 s apart: 2 s. The voltage changes side every second reading, so 5 crossings: 2.5 per second.
        DerivedSignalSample s = Oxygen(0x14, 11, 0.2, i => i / 2 % 2 == 0 ? 0.1 : 0.8).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate);

        Assert.That((s.Value, s.Unit, s.Subject), Is.EqualTo(((decimal?)2.5m, "Hz", "PID 14")));
        Assert.That(s.InputEvidenceReferences, Has.Length.EqualTo(11));
    }

    [Test]
    public void ASteadySensorHasARealRateOfZeroAndTheMidpointItselfIsNoCrossing()
    {
        Assert.That(Oxygen(0x14, 11, 0.2, _ => 0.1).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).Value, Is.Zero);
        Assert.That(Oxygen(0x14, 11, 0.2, i => i % 2 == 0 ? 0.45 : 0.8).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).Value, Is.Zero);
    }

    [Test]
    public void DownstreamSpreadIsMeasuredOnlyWhenWarmAndInClosedLoop()
    {
        SyntheticRecording car = Oxygen(0x15, 12, 0.2, i => 0.6 + (i % 3 * 0.05), warm: true);

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.O2DownstreamVariance);
        Assert.That((s.Value, s.Unit, s.Subject), Is.EqualTo(((decimal?)0.1m, "V", "PID 15")));
    }

    [Test]
    public void AirFlowIndexIsEfficiencyTimesDisplacementInLitres()
    {
        // 120 * 0.28705 * 10 g/s * 293.15 K / (2000 rpm * 50 kPa) = 1.00978...
        var car = new SyntheticRecording().Live(1, 0x10, 0x03, 0xE8).Live(1.1, 0x0C, 0x1F, 0x40).Live(1.2, 0x0B, 50).Live(1.3, 0x0F, 60);

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.MafVsSpeedDensityRatio);
        Assert.That((s.Value, s.Unit, s.Subject), Is.EqualTo(((decimal?)1.0098m, "L", "manifold pressure")));
    }

    [Test]
    public void AirFlowIndexSaysWhenLoadStandsInForManifoldPressure()
    {
        // Load 0x80 = 50.20 %, 100 kPa: 50.2 kPa in place of the measured pressure. 100978.449 / 100400 = 1.00576...
        var car = new SyntheticRecording().Live(1, 0x10, 0x03, 0xE8).Live(1.1, 0x0C, 0x1F, 0x40).Live(1.2, 0x33, 100).Live(1.3, 0x04, 0x80).Live(1.4, 0x0F, 60);

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.MafVsSpeedDensityRatio);
        Assert.That((s.Value, s.Subject), Is.EqualTo(((decimal?)1.0058m, "barometric pressure and load")));
        Assert.That(s.InputEvidenceReferences, Has.Length.EqualTo(5));
    }

    [Test]
    public void AirFlowIndexIsRefusedWhenTheCarUsesItsOwnScale()
    {
        var car = new SyntheticRecording().Live(0, 0x50, 0x20, 0, 0, 0)
            .Live(1, 0x10, 0x03, 0xE8).Live(1.1, 0x0C, 0x1F, 0x40).Live(1.2, 0x0B, 50).Live(1.3, 0x0F, 60);
        Assert.That(car.Single(DerivedSignalCatalog.MafVsSpeedDensityRatio).NotAssessedReason, Does.Contain("own scale"));
    }

    [Test]
    public void AStoppedEngineGivesNoAirFlowIndex()
    {
        var car = new SyntheticRecording().Live(1, 0x10, 0, 10).Live(1.1, 0x0C, 0, 0).Live(1.2, 0x0B, 100).Live(1.3, 0x0F, 60);
        Assert.That(car.Single(DerivedSignalCatalog.MafVsSpeedDensityRatio).NotAssessedReason, Does.Contain("400 rpm"));
    }

    [Test]
    public void PedalAndThrottleDifferenceIsASize()
    {
        // 0x33 = 20.00 %, 0x80 = 50.20 %.
        Assert.That(new SyntheticRecording().Live(1, 0x5A, 0x33).Live(2, 0x45, 0x80).Single(DerivedSignalCatalog.PedalThrottleTrackingDelta).Value, Is.EqualTo(30.2m));

        DerivedSignalSample absolute = new SyntheticRecording().Live(1, 0x5A, 0x80).Live(2, 0x11, 0x33).Single(DerivedSignalCatalog.PedalThrottleTrackingDelta);
        Assert.That((absolute.Value, absolute.Subject), Is.EqualTo(((decimal?)30.2m, "absolute throttle")));
    }

    [Test]
    public void ARawPedalSensorIsNotTreatedAsANormalisedPedal()
    {
        var car = new SyntheticRecording().Live(1, 0x49, 0x33).Live(2, 0x45, 0x80);
        Assert.That(car.Single(DerivedSignalCatalog.PedalThrottleTrackingDelta).NotAssessedReason, Does.Contain("obd.relative_accelerator_pedal_position"));
    }

    // ---- missing, invalid and unsupported inputs ----

    [TestCase("410780FF", "Invalid")]        // one byte too many
    [TestCase("7F0112", "Unsupported")]
    [TestCase("7F0122", "Missing")]
    [TestCase(null, "not recorded")]
    public void AnInputWithoutAValueIsNamedAndNeverReadAsZero(string? reply, string expected)
    {
        var car = new SyntheticRecording().Live(1, 0x06, 0x8D);
        if (reply is not null)
        {
            car.Raw(1.1, "7E8", 0x01, 0x07, reply);
        }

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.TotalFuelTrimBank1);
        Assert.That(s.Value, Is.Null);
        Assert.That(s.Validity, Is.Not.EqualTo(SampleValidity.Valid));
        Assert.That(s.NotAssessedReason, Does.Contain("obd.long_term_fuel_trim_bank1").And.Contain(expected));
    }

    [Test]
    public void EverySignalIsReportedEvenWhenNothingWasRecorded()
    {
        DerivedSignalEvaluationResult result = new SyntheticRecording().Evaluate();

        Assert.That(result.Samples.Select(s => s.SignalId), Is.EqualTo(DerivedSignalCatalog.All.Select(d => d.SignalId)));
        Assert.That(result.Samples.Select(s => s.Value), Is.All.Null);
        Assert.That(result.Samples.Select(s => s.NotAssessedReason), Is.All.Not.Empty);
        Assert.That(result.NotAssessedNotes, Has.Length.EqualTo(11));
        Assert.That(result.Summary, Is.EqualTo("0 values calculated. 0 of 11 signals assessed."));
    }

    // ---- time ----

    [TestCase(3.0, true)]
    [TestCase(3.000001, false)]
    public void TheTimeLimitIsExact(double second, bool assessed)
    {
        DerivedSignalSample s = new SyntheticRecording().Live(1, 0x06, 0x80).Live(second, 0x07, 0x80).Single(DerivedSignalCatalog.TotalFuelTrimBank1);

        Assert.That(s.IsAssessed, Is.EqualTo(assessed));
        if (!assessed)
        {
            Assert.That(s.NotAssessedReason, Does.Contain("obd.long_term_fuel_trim_bank1").And.Contain("2 s"));
        }
    }

    [Test]
    public void TheTimeLimitUsesTheRateOfTheClock()
    {
        // 1500 ticks: 1.5 s at 1 kHz, but 15 s at 100 Hz.
        foreach ((long rate, bool assessed) in new[] { (1000L, true), (100L, false) })
        {
            var car = new SyntheticRecording(rate).Live(0, 0x06, 0x80).Live(1500.0 / rate, 0x07, 0x80);
            Assert.That(car.Single(DerivedSignalCatalog.TotalFuelTrimBank1).IsAssessed, Is.EqualTo(assessed), $"{rate} Hz");
        }
    }

    [TestCase("import-no-time")]
    [TestCase(null)]
    public void WithoutAUsableClockNothingIsCalculated(string? clockKind)
    {
        var car = new SyntheticRecording(clockKind: clockKind).Live(1, 0x06, 0x80).Live(1.1, 0x07, 0x80);
        Assert.That(car.Single(DerivedSignalCatalog.TotalFuelTrimBank1).NotAssessedReason, Does.Contain("no usable time"));
    }

    [Test]
    public void UnpairedReadingsAreCountedInTheNotes()
    {
        DerivedSignalEvaluationResult result = new SyntheticRecording().Live(1, 0x06, 0x80).Live(1.1, 0x07, 0x80).Live(9, 0x06, 0x80).Evaluate();
        Assert.That(result.NotAssessedNotes, Has.Some.Contains(DerivedSignalCatalog.TotalFuelTrimBank1).And.Some.Contains("1 of 2 readings"));
    }

    // ---- isolation ----

    [Test]
    public void ReadingsFromTwoEcusAreNeverCombined()
    {
        DerivedSignalSample[] samples = new SyntheticRecording().Live(1, 0x06, 0x80).Live(1.1, 0x07, "7E9", 0x80).Of(DerivedSignalCatalog.TotalFuelTrimBank1);

        Assert.That(samples.Select(s => (s.SourceEcu, s.Value)), Is.EqualTo(new (string?, decimal?)[] { ("7E8", null), ("7E9", null) }));
    }

    [TestCase(null)]
    [TestCase("  ")]
    public void ReadingsWithoutAnEcuNameAreNeverUsed(string? ecu)
    {
        var car = new SyntheticRecording().Live(1, 0x06, ecu, 0x80).Live(1.1, 0x07, ecu, 0x80);
        Assert.That(car.Single(DerivedSignalCatalog.TotalFuelTrimBank1).NotAssessedReason, Does.Contain("no ECU name"));
    }

    [Test]
    public void ReadingsFromTwoClockSegmentsAreNeverCombined()
    {
        DerivedSignalSample[] samples = new SyntheticRecording().Live(1, 0x06, 0x80).Segment(2).Live(1, 0x07, 0x80).Of(DerivedSignalCatalog.TotalFuelTrimBank1);
        Assert.That(samples.Select(s => (s.ClockSegmentId, s.Value)), Is.EqualTo(new (int?, decimal?)[] { (1, null), (2, null) }));
    }

    [Test]
    public void FreezeFrameReadingsAreNeverPairedWithLiveOnes()
    {
        var car = new SyntheticRecording().Live(1, 0x06, 0x80).Raw(1.1, "7E8", 0x02, 0x07, "42070080");
        Assert.That(car.Single(DerivedSignalCatalog.TotalFuelTrimBank1).Value, Is.Null);

        var onlySaved = new SyntheticRecording().Raw(1, "7E8", 0x02, 0x06, "42060080").Raw(1.1, "7E8", 0x02, 0x07, "42070080");
        Assert.That(onlySaved.Single(DerivedSignalCatalog.TotalFuelTrimBank1).NotAssessedReason, Does.Contain("freeze frame"));
    }

    // ---- warm-up and oxygen sensor conditions ----

    [Test]
    public void AShortCaptureHasNoWarmupRate()
    {
        var car = new SyntheticRecording().Live(0, 0x0C, 0x0C, 0x80).Live(0, 0x05, 60).Live(20, 0x0C, 0x0C, 0x80).Live(20, 0x05, 90);
        Assert.That(car.Single(DerivedSignalCatalog.CoolantWarmupRate).NotAssessedReason, Does.Contain("20.0 s").And.Contain("60 s"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void AStoppedOrUnseenEngineBreaksTheWarmup(bool stopped)
    {
        var car = new SyntheticRecording();
        foreach (int t in new[] { 0, 20, 40, 60, 80 })
        {
            if (t != 40 || stopped)
            {
                car.Live(t, 0x0C, (byte)(t == 40 ? 0 : 0x0C), 0x80);
            }

            car.Live(t, 0x05, (byte)(60 + t));
        }

        Assert.That(car.Single(DerivedSignalCatalog.CoolantWarmupRate).Value, Is.Null);
    }

    [Test]
    public void AWarmupWithoutEngineSpeedIsRefused()
    {
        var car = new SyntheticRecording().Live(0, 0x05, 60).Live(90, 0x05, 90);
        Assert.That(car.Single(DerivedSignalCatalog.CoolantWarmupRate).NotAssessedReason, Does.Contain("obd.engine_speed"));
    }

    [Test]
    public void ASlowOxygenSensorReadingIsRefused()
    {
        DerivedSignalSample s = Oxygen(0x14, 20, 1 / 1.5, i => i % 2 == 0 ? 0.1 : 0.8).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate);
        Assert.That(s.Value, Is.Null);
        Assert.That(s.NotAssessedReason, Does.Contain("1.50").And.Contain("3.0"));
    }

    [TestCase(9, false)]
    [TestCase(10, true)]
    public void TenOxygenSensorReadingsAreNeeded(int count, bool assessed) =>
        Assert.That(Oxygen(0x14, count, 0.2, _ => 0.1).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).IsAssessed, Is.EqualTo(assessed));

    [Test]
    public void ALossInTheRecordingSplitsTheReadings()
    {
        SyntheticRecording car = Oxygen(0x14, 16, 0.2, i => i % 2 == 0 ? 0.1 : 0.8);
        Assert.That(car.Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).Value, Is.Not.Null);
        Assert.That(car.Loss(afterReading: 8).Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).Value, Is.Null);
    }

    [Test]
    public void AWidebandSensorHasNoSwitchingRate()
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < 12; i++)
        {
            car.Live(i * 0.2, 0x24, 0x80, 0, 0x60, 0);
        }

        Assert.That(car.Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).NotAssessedReason, Does.Contain("wideband"));
    }

    [TestCase(null, null)]
    [TestCase(0x13, "downstream")]
    [TestCase(0x1D, "upstream")]
    public void APidWithTwoMeaningsNeedsTheCarsOwnSensorMap(int? map, string? side)
    {
        SyntheticRecording car = Oxygen(0x16, 12, 0.2, i => i % 2 == 0 ? 0.1 : 0.8, warm: true);
        if (map is { } pid)
        {
            car.Live(3, (byte)pid, 0x0F);
        }

        bool Assessed(string id) => car.Of(id).Any(s => s.IsAssessed);
        Assert.That(Assessed(DerivedSignalCatalog.O2UpstreamSwitchingRate), Is.EqualTo(side == "upstream"));
        Assert.That(Assessed(DerivedSignalCatalog.O2DownstreamVariance), Is.EqualTo(side == "downstream"));
        if (side is null)
        {
            Assert.That(car.Single(DerivedSignalCatalog.O2UpstreamSwitchingRate).NotAssessedReason, Does.Contain("PID 16").And.Contain("position"));
        }
    }

    [TestCase(69, 0x02, 0x00, false)]
    [TestCase(70, 0x02, 0x00, true)]
    [TestCase(70, 0x02, 0x01, false)]   // the second system is still in open loop
    [TestCase(70, 0x10, 0x00, false)]   // closed loop with a sensor fault
    public void DownstreamSpreadNeedsWarmClosedLoop(int coolant, byte system1, byte system2, bool assessed)
    {
        SyntheticRecording car = Oxygen(0x15, 12, 0.2, _ => 0.6);
        for (int t = 0; t < 3; t++)
        {
            car.Live(t, 0x05, (byte)(coolant + 40)).Live(t, 0x03, system1, system2);
        }

        DerivedSignalSample s = car.Single(DerivedSignalCatalog.O2DownstreamVariance);
        Assert.That(s.IsAssessed, Is.EqualTo(assessed), s.NotAssessedReason);
    }

    // ---- torque converter slip ----

    [TestCase(1, false)]
    [TestCase(2, false)]
    [TestCase(3, true)]
    public void SlipNeedsACrossCheckedTurbineSpeed(int level, bool assessed)
    {
        // Engine 2000 rpm, turbine 1900 rpm.
        DerivedSignalSample s = new SyntheticRecording(turbineLevel: level).Live(1, 0x0C, 0x1F, 0x40).Raw(1.5, "7E8", 0x21, null, "6101076C")
            .Single(DerivedSignalCatalog.TorqueConverterSlip);

        Assert.That((s.Value, s.Unit), Is.EqualTo((assessed ? 100m : (decimal?)null, "rpm")));
        if (!assessed)
        {
            Assert.That(s.NotAssessedReason, Does.Contain($"level {level}").And.Contain("level 3"));
        }
    }

    [Test]
    public void SlipWithoutATurbineDefinitionIsRefused() =>
        Assert.That(new SyntheticRecording().Live(1, 0x0C, 0x1F, 0x40).Single(DerivedSignalCatalog.TorqueConverterSlip).NotAssessedReason,
            Does.Contain(DerivedSignalCatalog.TurbineSpeedSignalId));

    // ---- connection and repeatability ----

    [Test]
    public void TheInvestigatorCarriesTheResult()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording().Live(1, 0x06, 0x8D).Live(1.5, 0x07, 0x99).Report();
        Assert.That(report.DerivedSignals!.Samples.Single(s => s.SignalId == DerivedSignalCatalog.TotalFuelTrimBank1).Value, Is.EqualTo(29.6875m));
    }

    [TestCase("de-DE")]
    [TestCase("fa-IR")]
    public void TheResultDoesNotDependOnTheLanguageOfThePc(string culture)
    {
        SyntheticRecording car = Oxygen(0x14, 20, 1 / 1.5, i => i % 2 == 0 ? 0.1 : 0.8, warm: true).Live(5, 0x06, 0x8D).Live(5.5, 0x07, 0x99);
        string expected = Text(car.Evaluate());
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            Assert.That(Text(car.Evaluate()), Is.EqualTo(expected));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Test]
    public void EveryDefinitionIsCompleteAndUnique()
    {
        Assert.That(DerivedSignalCatalog.All, Has.Length.EqualTo(11));
        Assert.That(DerivedSignalCatalog.All.Select(d => d.SignalId), Is.Unique);
        foreach (DerivedSignalDefinition d in DerivedSignalCatalog.All)
        {
            Assert.That(d.MaxInputSkew, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(TimeSpan.FromSeconds(2)));
            foreach (string input in d.RequiredInputSignalIds.Where(i => i.StartsWith("obd.", StringComparison.Ordinal)))
            {
                Assert.That(ObdPidCatalog.All.Select(p => p.SignalId), Does.Contain(input));
            }
        }
    }

    private static string Text(DerivedSignalEvaluationResult r) => System.Text.Json.JsonSerializer.Serialize(r);

    private static SyntheticRecording Oxygen(byte pid, int count, double step, Func<int, double> volts, bool warm = false)
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < count; i++)
        {
            car.Live(i * step, pid, (byte)Math.Round(volts(i) / 0.005), 0xFF);
        }

        for (int t = 0; warm && t < 3; t++)
        {
            car.Live(t, 0x05, 130).Live(t, 0x03, 0x02, 0x00);
        }

        return car;
    }
}
