using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>A result in words: what was measured, beside earlier measurements of the same car. No value is called high or low.</summary>
public static class GuidedTestText
{
    private const int EarlierShown = 3;

    /// <param name="earlier">Earlier results of the same test and car, the newest first.</param>
    public static string Describe(GuidedTestResult result, IReadOnlyList<GuidedTestResult> earlier)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(earlier);
        var text = new StringBuilder();
        if (result.WhyInconclusive is { } why)
        {
            text.Append("INCONCLUSIVE: ").AppendLine(why).AppendLine();
        }

        Append(text, result);
        GuidedTestResult[] done = [.. earlier.Where(static r => r.WhyInconclusive is null).Take(EarlierShown)];
        if (done.Length > 0)
        {
            text.AppendLine().AppendLine("EARLIER");
            foreach (GuidedTestResult old in done)
            {
                text.AppendLine(old.RecordedUtc.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture));
                Append(text, old);
            }
        }

        return text.ToString().TrimEnd();
    }

    private static void Append(StringBuilder text, GuidedTestResult result)
    {
        foreach (GuidedStepResult step in result.Steps.Where(static s => s.Values.Length > 0))
        {
            text.AppendLine(step.Name);
            foreach (GuidedValue v in step.Values)
            {
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"  {v.Name}: {v.Mean:0.##} {v.Unit} (from {v.Lowest:0.##} to {v.Highest:0.##}, {v.Count} values)"));
            }
        }

        if (result.Marks.Length > 0)
        {
            text.AppendLine("Coolant after: " + string.Join(", ", result.Marks.Select(static m =>
                string.Create(CultureInfo.InvariantCulture, $"{m.Seconds / 60} min {m.Value:0} °C"))));
        }
    }
}
