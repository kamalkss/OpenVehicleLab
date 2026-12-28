using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Desktop.Findings;

namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>One signal against the healthy recordings. The state is always words, and it never says that the car is healthy.</summary>
public sealed record BaselineDriftRow(
    string SignalId,
    string SourceEcu,
    string Regime,
    DriftAssessment Assessment,
    string State,
    string Median,
    string Band,
    string Delta,
    string Reason,
    ImmutableArray<string> Limitations,
    ImmutableArray<long> EvidenceAppendIndices)
{
    /// <summary>The same name with places where a narrow column may break the line.</summary>
    public string SignalText => SignalId.Replace("_", "_\u200B", StringComparison.Ordinal).Replace(".", ".\u200B", StringComparison.Ordinal);

    public static BaselineDriftRow From(SignalDriftResult result, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(result);
        string state = result.Assessment switch
        {
            DriftAssessment.WithinBaseline => "Within the usual band",
            DriftAssessment.OutsideBaselineBand when result.SignedDeltaFromMedian < 0 => "▼ Outside the usual band, lower",
            DriftAssessment.OutsideBaselineBand => "▲ Outside the usual band, higher",
            _ => "Not comparable",
        };
        if (result.HasReadingOutsideObservedRange && result.Assessment == DriftAssessment.WithinBaseline)
        {
            state += "; some readings are outside all earlier ones";
        }

        return new BaselineDriftRow(
            result.SignalId,
            result.SourceEcu,
            Words(result.OperatingRegime),
            result.Assessment,
            state,
            $"{Number(result.Target.Median)} {result.Unit}".TrimEnd(),
            result.Baseline is { } usual ? $"{Number(usual.P5)} .. {Number(usual.P95)} {result.Unit}".TrimEnd() : "-",
            result.SignedDeltaFromMedian is { } delta
                ? $"{delta.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture)} {result.Unit}".TrimEnd()
                : "-",
            result.Subject is { } subject ? $"{result.Reason} (from {subject})" : result.Reason,
            result.Limitations,
            EvidenceLinks.InSession(result.EvidenceReferences, sessionId));
    }

    private static string Number(decimal value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Words(OperatingRegime regime) => regime switch
    {
        OperatingRegime.ColdSoak => "Before a cold start",
        OperatingRegime.WarmIdle => "Warm idle",
        OperatingRegime.SteadyElevatedRpm => "Steady, raised engine speed",
        OperatingRegime.LoadedElectrical => "Electrical load on",
        _ => regime.ToString(),
    };
}
