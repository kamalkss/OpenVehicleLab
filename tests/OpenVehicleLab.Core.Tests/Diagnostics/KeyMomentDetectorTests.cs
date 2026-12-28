#pragma warning disable CA1861 // Expected values read best beside their assertion.
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.KeyMoments;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Wave 12. Every value is invented. Times are in seconds, at a million ticks a second.</summary>
[TestFixture]
public sealed class KeyMomentDetectorTests
{
    private const string Voltage = "obd.control_module_voltage";

    [Test]
    public void TheLowestVoltageAndThePeakCoolantKeepTheirOwnClockAndTick()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording()
            .Live(1, 0x42, 0x36, 0x4C).Live(2, 0x05, 130)
            .Segment(2).Live(3, 0x42, 0x2E, 0xE0).Live(4, 0x05, 140)
            .Report();

        var moments = KeyMomentDetector.Detect(report);

        SessionKeyMoment low = moments.Single(static m => m.Kind == KeyMomentKind.LowestBatteryVoltage);
        Assert.That((low.ClockSegmentId, low.TimestampTicks, low.Seconds), Is.EqualTo((2, 3_000_000L, (decimal?)3m)));
        Assert.That(low.PrimarySignalIds[0], Is.EqualTo(Voltage));
        Assert.That(low.Detail, Does.Contain("12"));
        SessionKeyMoment hot = moments.Single(static m => m.Kind == KeyMomentKind.PeakCoolantTemp);
        Assert.That((hot.ClockSegmentId, hot.TimestampTicks), Is.EqualTo((2, 4_000_000L)));
        Assert.That(moments.Select(static m => (m.ClockSegmentId, m.TimestampTicks)), Is.Ordered);
    }

    [Test]
    public void TheWidestSplitBetweenTheBanksIsFound()
    {
        var recording = new SyntheticRecording();
        foreach ((int second, byte bank2) in new[] { (1, (byte)0x84), (5, (byte)0x99), (9, (byte)0x80) })
        {
            recording.Live(second, 0x06, 0x80).Live(second, 0x07, 0x80).Live(second, 0x08, 0x80).Live(second, 0x09, bank2);
        }

        SessionKeyMoment split = KeyMomentDetector.Detect(recording.Report()).Single(static m => m.Kind == KeyMomentKind.WidestFuelTrimSplit);

        Assert.That(split.TimestampTicks, Is.EqualTo(5_000_000L));
        Assert.That(split.PrimarySignalIds, Has.Length.EqualTo(4));
        Assert.That(split.PrimarySignalIds[0], Is.EqualTo("obd.long_term_fuel_trim_bank2"));
    }

    [Test]
    public void AFindingIsListedOncePerRuleAndModuleAtItsFirstEvidence()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording().Live(1, 0x05, 130).Live(7, 0x05, 131).Report();
        DiagnosticEvidenceReference At(long append, long second) => new("s", append, 1, second * 1_000_000, append, "7E8", "", false);
        ProductionDiagnosticFinding finding = new("R5", "1", "Invented finding", "Invented summary", DiagnosticFindingConfidence.Low, "7E8", 1,
            null, null, [At(2, 7), At(1, 1) with { SessionId = "earlier" }], [], [], "none");
        report = report with { ProductionRules = new ProductionRuleEvaluationResult([finding, finding], [], [], "") };

        SessionKeyMoment moment = KeyMomentDetector.Detect(report).Single(static m => m.Kind == KeyMomentKind.RuleFinding);

        Assert.That((moment.Title, moment.TimestampTicks), Is.EqualTo(("Invented finding", 7_000_000L)));
        Assert.That(moment.PrimarySignalIds, Is.EqualTo(new[] { "obd.coolant_temp" }));
    }

    [Test]
    public void FaultCodesAndBookmarksAreListedAndTheListIsBounded()
    {
        var recording = new SyntheticRecording().Raw(2, "7E8", 0x03, null, "43010301").Live(1, 0x42, 0x36, 0x4C);
        DiagnosticInvestigationReport report = recording.Report();
        report = report with
        {
            Bookmarks =
            [
                .. Enumerable.Range(1, 40).Select(static i => new SessionEventBookmark(100 + i, 1, i * 10_000_000L, i * 10,
                    EventBookmarkKind.ManualMark, "Marked by hand", null)),
            ],
        };

        var moments = KeyMomentDetector.Detect(report);

        Assert.That(moments, Has.Length.EqualTo(KeyMomentDetector.MaxMoments));
        Assert.That(moments.Select(static m => m.Kind), Has.Member(KeyMomentKind.FaultCodeStored).And.Member(KeyMomentKind.LowestBatteryVoltage)
            .And.Member(KeyMomentKind.UserBookmark));
        Assert.That(moments.Single(static m => m.Kind == KeyMomentKind.FaultCodeStored).TimestampTicks, Is.EqualTo(2_000_000L));
    }

    [Test]
    public void AnEmptyRecordingAndOneWithoutTimesGiveNothing()
    {
        Assert.That(KeyMomentDetector.Detect(new SyntheticRecording().Report()), Is.Empty);
        DiagnosticInvestigationReport noClock = new SyntheticRecording(clockKind: null).Live(1, 0x42, 0x36, 0x4C).Report();
        Assert.That(KeyMomentDetector.Detect(noClock), Is.Empty);
    }
}
