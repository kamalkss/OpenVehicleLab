using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>Cited limits, the comparison with healthy recordings, marked moments and a guided test in the report.</summary>
public sealed partial class SessionReportTests
{
    private const string Script = "<script>alert(1)</script>";
    private const string RealShapedVin = "1HGCM82633A004352"; // Invented: the planted one has letters no VIN has.
    private const string OtherRecording = "earlier-recording-7f3a";

    [Test]
    public void WithoutTheNewInputsThePageSaysWhatItSaidBefore()
    {
        string html = Html(Session(Report([Speed(0, 800), Speed(1, 810)])));

        Assert.That(html, Does.Contain("Codes typed by hand and limits loaded in the app are not included."));
        Assert.That(html, Does.Not.Contain("Limits applied").And.Not.Contain("Marked moments").And.Not.Contain("healthy recordings").And.Not.Contain("Guided test"));
    }

    [Test]
    public void EveryLimitThatWasGivenIsListedWithItsCitationAsPlainText()
    {
        var pack = new RuleThresholdPack(
        [
            new("R8", "min_running_voltage", 13.2m, "V", "Invented Handbook " + Script, @"page 1, C:\Users\planted-person\notes " + RealShapedVin),
            new("R8", "uncited_limit", 99m, "V", "", ""),
        ]);

        string html = Html(Session(Report([Speed(0, 800), Speed(1, 810)])) with { AppliedThresholds = pack });

        Assert.That(html, Does.Contain("Limits applied").And.Contain("R8").And.Contain("min_running_voltage").And.Contain("13.2 V")
            .And.Contain("Invented Handbook &lt;script&gt;").And.Contain("page 1").And.Contain("Includes cited limits loaded in the app"));
        Assert.That(html, Does.Not.Contain("<script").And.Not.Contain("planted-person").And.Not.Contain(RealShapedVin).And.Not.Contain("uncited_limit"));
        Assert.That(html, Does.Contain("default-src 'none'; style-src 'unsafe-inline'"));
    }

    [Test]
    public void TheComparisonNamesWhatDiffersAndNeverAnotherRecording()
    {
        BaselineComparisonResult baseline = Comparison("s") with { StatusReason = "reason " + OtherRecording };

        string html = Html(Session(Report([Speed(0, 800), Speed(1, 810)]) with { SessionId = "s" }) with { Baseline = baseline });

        Assert.That(html, Does.Contain("Compared with your earlier healthy recordings").And.Contain("Coolant temperature")
            .And.Contain(BaselineComparator.ChronicFaultDisclosure).And.Contain("1 value inside the usual band").And.Contain("1 recording left out"));
        Assert.That(html, Does.Not.Contain(OtherRecording).And.Not.Contain("private diary words"));
    }

    [Test]
    public void AComparisonOfAnotherRecordingIsNotShown()
    {
        string html = Html(Session(Report([Speed(0, 800), Speed(1, 810)]) with { SessionId = "s" }) with { Baseline = Comparison("not-this-one") });

        Assert.That(html, Does.Not.Contain("healthy recordings"));
    }

    [Test]
    public void AMarkedMomentShowsTheValuesAroundItAndALineOnTheGraph()
    {
        DiagnosticInvestigationReport report = Report([Speed(1, 800), Speed(2, 910), Speed(9, 3000)]) with
        {
            Bookmarks = [new SessionEventBookmark(100, 1, 2_100_000, 2.1, EventBookmarkKind.ManualMark, "Marked by hand", Script + " " + RealShapedVin)],
        };

        SessionReport session = Session(report);
        CheckUpSection marks = CheckUpBuilder.Build(session).Sections.Single(static s => s.Topic == CheckUpTopic.Bookmarks);
        string html = Html(session);

        Assert.That(marks.Items.Single().Rows.Single(), Is.EqualTo(new CheckUpRow("Engine speed", "910 rpm")));
        Assert.That(marks.Items.Single().Title, Is.EqualTo("2.1 s: Marked by hand"));
        Assert.That(html, Does.Contain("stroke-dasharray").And.Contain("&lt;script&gt;"));
        Assert.That(html, Does.Not.Contain("<script").And.Not.Contain(RealShapedVin));
    }

    [Test]
    public void AGuidedTestThatIsHandedInIsATableOfWhatWasMeasured()
    {
        var result = new GuidedTestResult("idle", "car", Recorded, null,
            [new GuidedStepResult("Idle", [new GuidedValue("obd.engine_speed", "Engine speed", "rpm", 701.25m, 690, 720, 40)])], []);

        string html = Html(Session(Report([])) with { GuidedTest = result });

        Assert.That(html, Does.Contain("Guided test").And.Contain("Idle, Engine speed").And.Contain("701.25 rpm (690 to 720, 40 values)"));
    }

    private static BaselineComparisonResult Comparison(string target)
    {
        SignalDriftResult Drift(string signal, DriftAssessment assessment) => new(
            "7E8", signal, null, "°C", OperatingRegime.WarmIdle, assessment, new RegimeSummary(20, 99, 98, 101),
            new BaselineEnvelope(3, 60, 90, 89, 91, 2, 1, 88, 92, 87, 93), 9, null, null, true, "private diary words", [], []);
        return new(BaselineStatus.Ready, "ready", target, [OtherRecording],
            [new ExcludedBaselineSession(OtherRecording + "-x", ExcludedSessionReason.AdapterChanged, "private diary words")],
            [Drift("obd.coolant_temp", DriftAssessment.OutsideBaselineBand), Drift("obd.intake_air_temp", DriftAssessment.WithinBaseline)],
            [], []);
    }
}
