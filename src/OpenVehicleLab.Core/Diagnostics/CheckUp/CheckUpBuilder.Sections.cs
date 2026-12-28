using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Diagnostics.CheckUp;

/// <summary>Blocks that are on the page only when there is something for them.</summary>
public static partial class CheckUpBuilder
{
    private static CheckUpSection? Limits(RuleThresholdPack? pack)
    {
        CheckUpItem[] items =
        [
            .. Each(pack?.Thresholds ?? []).Where(static t => t.IsCited).Select(static t => new CheckUpItem(
                $"{ShareSafeText.Scrub(t.RuleId)}: {ShareSafeText.Scrub(t.ThresholdName)}",
                "A limit that was given to the checks.")
            {
                Rows =
                [
                    new("Value", string.Create(CultureInfo.InvariantCulture, $"{t.Value} {ShareSafeText.Scrub(t.Unit)}")),
                    new("Source", ShareSafeText.Scrub(t.Source)),
                    new("Citation", ShareSafeText.Scrub(t.Citation)),
                ],
            }),
        ];
        return items.Length == 0 ? null
            : new CheckUpSection(CheckUpTopic.LimitsApplied, "Limits applied", "The app cannot check that these limits fit this car.", [.. items]);
    }

    private static CheckUpSection? Bookmarks(DiagnosticInvestigationReport report)
    {
        CheckUpItem[] items =
        [
            .. Each(report.Bookmarks).Select(mark => new CheckUpItem(
                string.Create(CultureInfo.InvariantCulture, $"{(mark.Seconds is { } s ? $"{s.ToString("0.0", CultureInfo.InvariantCulture)} s: " : string.Empty)}{mark.Tag}"),
                mark.Note is null ? "No note." : ShareSafeText.Scrub(mark.Note))
            {
                Rows =
                [
                    .. BookmarkContext.Near(report, mark).Select(static r => new CheckUpRow(
                        r.SourceEcu.Length == 0 || PlainWords.Module(r.SourceEcu).EndsWith("usually the engine", StringComparison.Ordinal)
                            ? r.Name : $"{r.Name} ({PlainWords.Module(r.SourceEcu)})",
                        $"{r.Value} {r.Unit}")),
                ],
            }),
        ];
        return items.Length == 0 ? null
            : new CheckUpSection(CheckUpTopic.Bookmarks, "Marked moments",
                "Each shows the readings closest to the mark, at most 2 seconds before or after it.", [.. items]);
    }

    private static CheckUpSection? Baseline(DiagnosticInvestigationReport report, BaselineComparisonResult? baseline)
    {
        if (baseline is null || !string.Equals(baseline.TargetSessionId, report.SessionId, StringComparison.Ordinal))
        {
            return null;
        }

        // The reasons of a comparison can name other recordings, so only fixed words and counts are written.
        const string Title = "Compared with your earlier healthy recordings";
        if (baseline.Status != BaselineStatus.Ready)
        {
            return new CheckUpSection(CheckUpTopic.Baseline, Title,
                $"No comparison could be made with the recordings marked as healthy. {BaselineComparator.ChronicFaultDisclosure}", []);
        }

        SignalDriftResult[] all = [.. Each(baseline.Comparisons)];
        int within = all.Count(static c => c.Assessment == DriftAssessment.WithinBaseline);
        int skipped = all.Count(static c => c.Assessment == DriftAssessment.NotComparable);
        CheckUpItem[] items =
        [
            .. all.Where(static c => c.Assessment == DriftAssessment.OutsideBaselineBand && c.Baseline is not null).Select(static c => new CheckUpItem(
                $"{DiagnosticSensorCatalogBuilder.FormatSignalName(c.SignalId)}{(c.Subject is null ? string.Empty : $" ({ShareSafeText.Scrub(c.Subject)})")}",
                $"Outside the usual band while {RegimeWords(c.OperatingRegime)}.", CheckUpTone.Attention)
            {
                Module = PlainWords.Module(c.SourceEcu),
                Rows =
                [
                    new("Middle value now", string.Create(CultureInfo.InvariantCulture, $"{c.Target.Median:0.##} {c.Unit}")),
                    new("Usual", string.Create(CultureInfo.InvariantCulture, $"{c.Baseline!.P5:0.##} to {c.Baseline.P95:0.##} {c.Unit}")),
                ],
            }),
        ];
        string summary = string.Join(' ',
            $"{Count(items.Length, "value")} outside the usual band.",
            $"{Count(within, "value")} inside the usual band.",
            $"{Count(skipped, "value")} could not be compared.",
            $"{Count(Each(baseline.ExcludedSessions).Length, "recording")} left out.",
            BaselineComparator.ChronicFaultDisclosure);
        return new CheckUpSection(CheckUpTopic.Baseline, Title, summary, [.. items]);
    }

    private static string RegimeWords(OperatingRegime regime) => regime switch
    {
        OperatingRegime.ColdSoak => "cold, before the first start",
        OperatingRegime.WarmIdle => "warm and idling",
        OperatingRegime.SteadyElevatedRpm => "warm, at about 2,500 rpm and standing still",
        OperatingRegime.LoadedElectrical => "running with electrical load",
        _ => "in the same condition",
    };

    private static CheckUpSection? GuidedTest(GuidedTestResult? result)
    {
        if (result is null)
        {
            return null;
        }

        CheckUpRow[] rows =
        [
            .. Each(result.Steps).SelectMany(static step => Each(step.Values).Select(v => new CheckUpRow(
                ShareSafeText.Scrub($"{step.Name}, {v.Name}"),
                string.Create(CultureInfo.InvariantCulture, $"{v.Mean:0.##} {v.Unit} ({v.Lowest:0.##} to {v.Highest:0.##}, {v.Count} values)")))),
        ];
        return new CheckUpSection(CheckUpTopic.GuidedTest, "Guided test",
            result.WhyInconclusive is { } why ? $"Inconclusive: {ShareSafeText.Scrub(why)}" : "What was measured. No value is called high or low.",
            rows.Length == 0 ? [] : [new CheckUpItem("Measured", "Average, and the lowest and highest value of each step.") { Rows = [.. rows] }]);
    }
}
