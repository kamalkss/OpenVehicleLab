using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// CAR-47: a plain-text summary of one recording that can be sent to someone else. It is built only from fields this
/// app names itself: no raw replies, adapter address, paths, session ID, calibration ID or other module-supplied text.
/// </summary>
public static class ShareSafeSummary
{
    private const int MaxRows = 300;

    internal const string UnlabelledModule = "unlabelled";

    internal static readonly (byte Service, string Name)[] FaultReads = [(0x03, "Stored"), (0x07, "Pending"), (0x0A, "Permanent")];

    /// <summary>
    /// Says what a recording is from what was saved in it; the folder name can be changed by anyone. The desk bench
    /// is physical hardware with invented values, so only the saved scenario tells it apart from a car.
    /// </summary>
    public static string DescribeSource(Provenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        return provenance switch
        {
            { AcquisitionMethod: AcquisitionMethod.FileImport } => "imported file (unverified)",
            { Origin: EvidenceOrigin.Synthetic, AcquisitionMethod: AcquisitionMethod.Generator } => "simulator (invented values, not a vehicle)",
            { Origin: EvidenceOrigin.Synthetic } => "synthetic (invented values, not a vehicle)",
            { Origin: EvidenceOrigin.Physical, ScenarioId: { } id } when id.StartsWith("bench-pretend-", StringComparison.Ordinal) =>
                "desk bench (invented values, not a vehicle)",
            { Origin: EvidenceOrigin.Physical, ScenarioId: { } id } when id.StartsWith("car-", StringComparison.Ordinal) =>
                "real car (unverified)",
            { Origin: EvidenceOrigin.Physical } => "physical hardware (unverified, not known to be a car)",
            _ => "unknown",
        };
    }

    public static string Write(
        DiagnosticInvestigationReport report,
        IReadOnlyDictionary<byte, bool> faultReads,
        string sourceLabel,
        string completeness)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(faultReads);
        var text = new StringBuilder();
        text.AppendLine("OpenVehicleLab recording summary");
        text.AppendLine(CultureInfo.InvariantCulture, $"Source: {sourceLabel}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Recording: {completeness}{(report.IsPartialAnalysis ? ", only partly analysed" : "")}");
        if (report.DamagedRepliesNote is { } damaged)
        {
            text.AppendLine(damaged);
        }

        ImmutableArray<DiagnosticSensorCatalogRow> rows =
        [
            .. DiagnosticSensorCatalogBuilder.Build(report).Where(static r => r.ServiceId != 0x09),
        ];

        text.AppendLine().AppendLine("WHAT WAS NOT READ");
        foreach ((byte service, string name) in FaultReads)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{name} codes: {DescribeFaultRead(faultReads, service, report.Answers)}");
        }

        int unmeasured = rows.Count(static r => r.AvailabilityState != DiagnosticSensorAvailabilityState.SupportedDecoded);
        text.AppendLine(CultureInfo.InvariantCulture, $"Values without a decoded measurement: {unmeasured}");
        text.AppendLine("Only engine and transmission standard items are asked. ABS, airbag, body and other modules were not asked.");

        text.AppendLine().AppendLine("Fault codes returned (an empty list does not mean the car is healthy)");
        var codes = report.ReportedDtcs
            .Select(static c => (c.DisplayCode, c.StatusCategory, c.Namespace, Module: Module(c.ReportingEcu)))
            .Distinct()
            .Take(MaxRows)
            .ToArray();
        if (codes.Length == 0)
        {
            text.AppendLine("  none returned by the reads marked 'read' above");
        }

        foreach (var code in codes)
        {
            string title = CarKnowledge.For(report.VehicleProfile).Explain(code.DisplayCode, code.Namespace).Title;
            text.AppendLine(CultureInfo.InvariantCulture, $"  {code.DisplayCode} ({code.StatusCategory}), module {code.Module}: {title}");
        }

        text.AppendLine().AppendLine("Values: name | module | latest | lowest | highest | unit | samples | state");
        DiagnosticSensorCatalogRow[] listed = [.. rows.Where(static r => r.AvailabilityState != DiagnosticSensorAvailabilityState.Unsupported)];
        foreach (DiagnosticSensorCatalogRow row in listed.Take(MaxRows))
        {
            text.AppendLine(CultureInfo.InvariantCulture,
                $"  {row.DisplayName} | {Module(row.SourceEcu)} | {row.ValueDisplay} | {row.MinValueDisplay} | {row.MaxValueDisplay} | {row.Unit} | {row.ObservationCount} | {row.AvailabilityDisplay}");
        }

        if (listed.Length > MaxRows)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {listed.Length - MaxRows} more rows not shown");
        }

        foreach ((string module, string names, int count) in NotOfferedByModule(rows))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  Module {module}, {count} the car says it does not have: {names}");
        }

        return text.ToString();
    }

    /// <summary>A reply address is three or eight hex digits. Anything else is not copied into the summary.</summary>
    /// <summary>One entry per module, so that a gearbox computer does not fill pages with engine items.</summary>
    internal static IEnumerable<(string Module, string Names, int Count)> NotOfferedByModule(IEnumerable<DiagnosticSensorCatalogRow> rows) => rows
        .Where(static r => r.AvailabilityState == DiagnosticSensorAvailabilityState.Unsupported)
        .GroupBy(static r => Module(r.SourceEcu))
        .Select(static g => (g.Key, string.Join("; ", g.Select(static r => r.DisplayName)), g.Count()));

    public static string Module(string? ecu) =>
        // Behind a gateway a module is named by the CAN address and its own byte, such as 758:2A.
        ecu is { Length: 3 or 8 } && ecu.All(Uri.IsHexDigit)
            || (ecu is [_, _, _, ':', _, _] && ecu.Where((_, at) => at != 3).All(Uri.IsHexDigit))
            ? ecu
            : UnlabelledModule;

    internal static string DescribeFaultRead(IReadOnlyDictionary<byte, bool> faultReads, byte service, RecordedAnswers? answers) =>
        answers?.IsNotSupportedByEobd(service) == true ? CheckUp.PlainWords.NotSupportedByEobd
        : !faultReads.TryGetValue(service, out bool ok) ? "NOT asked" : ok ? "read" : "NOT fully read";
}
