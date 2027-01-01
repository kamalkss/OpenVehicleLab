using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// What a recording says about the car's computers, without the vehicle number. It never asks for one (09 02,
/// 22 F190) and drops any text that has the form of one.
/// </summary>
public sealed record VehicleFingerprint(
    string CanIdWidth,
    ImmutableArray<string> RespondingEcus,
    ImmutableArray<string> CalibrationIds,
    ImmutableArray<string> VerificationNumbers,
    ImmutableArray<string> EcuNames,
    string? ObdStandard,
    string SupportedPidSummary,
    string EcuSupplierFamily,
    ImmutableArray<string> Warnings);

public static class VehicleFingerprinter
{
    private const string Unknown = "Unknown";

    public static VehicleFingerprint Build(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        string[] ecus =
        [
            .. report.ObservedRawResponses.Select(static r => r.SourceEcu?.Trim()).OfType<string>()
                .Where(static e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal),
        ];
        // An 11-bit address is three hex digits and a 29-bit one eight, each perhaps with ":xx" behind it.
        int[] widths = [.. ecus.Select(static e => e.Split(':')[0].Length).Distinct()];
        string width = widths switch { [3] => "11-bit", [8] => "29-bit", _ => Unknown };
        if (ecus.Length > 0 && ecus.All(KLineResponseParser.IsKLineSource))
        {
            width = "K-line";
        }

        ImmutableArray<ObdCalibrationId> ids = report.CalibrationIds.IsDefault ? [] : report.CalibrationIds;
        ImmutableArray<string> Part(byte part) =>
        [
            .. ids.Where(c => c.Part == part).Select(static c => c.Value.Trim())
                .Where(static v => !ObdCalibrationId.HoldsAVehicleNumber(v)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
        ];
        ImmutableArray<string> calibrations = Part(0x04);
        ImmutableArray<string> names = Part(0x0A);

        string? standard = report.DecodedMeasurements
            .Where(static m => m is { ServiceId: 0x01, ParameterId: 0x1C } && m.ServiceReplyHex.Length == 6)
            .Select(static m => m.ServiceReplyHex[4..]).FirstOrDefault();
        string supported = string.Join("; ", (report.CapabilitySummaries.IsDefault ? [] : report.CapabilitySummaries)
            .Where(static c => c.ServiceId == 0x01 && c.SupportedParameters.Length > 0)
            .Select(static c => $"{c.SourceEcu}: {string.Join(' ', c.SupportedParameters.Select(static p => p.ToString("X2", CultureInfo.InvariantCulture)))}")
            .Order(StringComparer.Ordinal));

        string family = Family([.. calibrations, .. names]);
        return new VehicleFingerprint(
            width, [.. ecus], calibrations, Part(0x06), names, standard, supported, family,
            Warnings(report.VehicleProfile.Manufacturer, ecus, family));
    }

    /// <summary>Strictly from the start of what the module says. Anything else is Unknown.</summary>
    private static string Family(string[] texts)
    {
        string[] found =
        [
            .. texts.Select(static t =>
                    t.StartsWith("89663", StringComparison.Ordinal) ? "Denso"
                    : t.StartsWith("37805-", StringComparison.Ordinal) ? "Keihin"
                    : t.StartsWith("10SW", StringComparison.Ordinal) || t.StartsWith("1037", StringComparison.Ordinal) ? "Bosch"
                    : t.StartsWith("5WK9", StringComparison.Ordinal) || t.StartsWith("SIMOS", StringComparison.Ordinal) ? "Continental/Siemens"
                    : t.StartsWith("IAW", StringComparison.Ordinal) ? "Magneti Marelli"
                    : null)
                .OfType<string>().Distinct(),
        ];
        return found is [var only] ? only : Unknown;
    }

    private static ImmutableArray<string> Warnings(string? manufacturer, string[] ecus, string family)
    {
        CarBrandFamily chosen = CarBrandFamilies.FromManufacturer(manufacturer);
        bool toyota = chosen == CarBrandFamily.ToyotaLexus;
        bool honda = chosen == CarBrandFamily.HondaAcura;
        var warnings = ImmutableArray.CreateBuilder<string>();
        if (toyota && ecus.Any(static e => e.StartsWith("18DA", StringComparison.OrdinalIgnoreCase)))
        {
            warnings.Add($"The chosen car is a {manufacturer}, but modules answered with 29-bit addresses. Check that the right car is chosen.");
        }

        if ((toyota && family is "Keihin" or "Bosch") || (honda && family == "Denso"))
        {
            warnings.Add($"The chosen car is a {manufacturer}, but the software number looks like {family}. Check that the right car is chosen.");
        }

        return warnings.ToImmutable();
    }
}
