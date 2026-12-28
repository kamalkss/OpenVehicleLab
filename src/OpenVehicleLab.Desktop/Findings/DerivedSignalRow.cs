using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>The latest value of one calculated signal, or why there is none.</summary>
/// <param name="Subject">What the value is about when a signal can be calculated in more than one way.</param>
/// <param name="EvidenceAppendIndices">The readings behind the value, in the open recording.</param>
public sealed record DerivedSignalRow(
    string SignalId,
    string Name,
    string SourceEcu,
    string Value,
    string Unit,
    string FormulaVersion,
    string Subject,
    string State,
    ImmutableArray<long> EvidenceAppendIndices)
{
    private const string NoValue = "Not assessed";

    /// <summary>At least one row for every signal of the catalogue, in its order.</summary>
    public static IReadOnlyList<DerivedSignalRow> From(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        ImmutableArray<DerivedSignalSample> samples = report.DerivedSignals?.Samples ?? [];
        return [.. DerivedSignalCatalog.All.SelectMany(signal => Rows(signal, [.. samples.Where(s => s.SignalId == signal.SignalId)], report.SessionId))];
    }

    private static IEnumerable<DerivedSignalRow> Rows(DerivedSignalDefinition signal, DerivedSignalSample[] samples, string? sessionId)
    {
        if (samples.Length == 0)
        {
            return [Missing(signal, null, null, "No result exists for this signal in this recording.")];
        }

        IEnumerable<DerivedSignalRow> values = samples
            .Where(static s => s.IsAssessed)
            .GroupBy(static s => (s.SourceEcu, s.Subject, s.ClockSegmentId))
            .Select(g => Latest(signal, [.. g], sessionId));
        IEnumerable<DerivedSignalRow> reasons = samples
            .Where(static s => !s.IsAssessed)
            .Select(static s => (s.SourceEcu, s.Subject, s.NotAssessedReason))
            .Distinct()
            .Select(s => Missing(signal, s.SourceEcu, s.Subject, s.NotAssessedReason ?? "No reason was given."));
        return values.Concat(reasons);
    }

    private static DerivedSignalRow Latest(DerivedSignalDefinition signal, DerivedSignalSample[] samples, string? sessionId)
    {
        DerivedSignalSample latest = samples.MaxBy(static s => s.TimestampTicks ?? long.MinValue)!;
        string state = samples.Length == 1
            ? "Calculated"
            : string.Create(CultureInfo.InvariantCulture, $"Calculated, latest of {samples.Length} values");
        if (latest.ClockSegmentId is { } clock and > 1)
        {
            state += string.Create(CultureInfo.InvariantCulture, $", clock {clock}");
        }

        return new DerivedSignalRow(
            signal.SignalId,
            signal.DisplayName,
            latest.SourceEcu ?? "-",
            latest.Value!.Value.ToString("0.###", CultureInfo.InvariantCulture),
            latest.Unit,
            latest.FormulaVersion,
            About(latest.Subject),
            state,
            EvidenceLinks.InSession(latest.InputEvidenceReferences, sessionId));
    }

    private static DerivedSignalRow Missing(DerivedSignalDefinition signal, string? ecu, string? subject, string reason) =>
        new(signal.SignalId, signal.DisplayName, ecu ?? "-", NoValue, signal.Unit, signal.FormulaVersion, About(subject), reason, []);

    private static string About(string? subject) => subject switch
    {
        null => "-",
        DerivedSignalCatalog.LoadSubject => $"⚠ From {subject}: manifold pressure was not measured",
        _ => subject,
    };
}
