using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Topology;

/// <summary>
/// The modules a recording heard from. It maps only what was asked: a module missing here was not necessarily absent.
/// </summary>
public static class BusTopologyBuilder
{
    /// <summary>One missed answer is chance. This many in a row is reported.</summary>
    private const int MissesForDropout = 2;

    public static BusTopologyReport Build(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        DiagnosticResponseEnvelope[] replies = [.. report.ObservedRawResponses];
        string? maker = report.VehicleProfile.Manufacturer;
        ImmutableArray<ObdCalibrationId> ids = report.CalibrationIds.IsDefault ? [] : report.CalibrationIds;

        BusModuleNode[] modules =
        [
            .. replies.Select(static r => Name(r)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(module =>
                {
                    DiagnosticResponseEnvelope[] own = [.. replies.Where(r => Name(r) == module)];
                    return new BusModuleNode(
                        module,
                        Role(maker, module),
                        [.. own.Select(static r => Protocol(r.ServiceId)).Distinct().Order(StringComparer.Ordinal)],
                        own.Count(static r => IsAnswer(r) && !IsRefusal(r)),
                        own.Count(static r => IsAnswer(r) && IsRefusal(r)),
                        own.Count(static r => !IsAnswer(r)),
                        DroppedOut(replies, module),
                        report.ReportedDtcs.Where(c => c.ReportingEcu == module).Select(static c => c.DisplayCode).Distinct().Count(),
                        [.. ids.Where(c => c.SourceEcu == module && c.Part == 0x04).Select(static c => c.Value).Distinct()]);
                }),
        ];
        return new BusTopologyReport([.. modules], replies.Count(static r => Name(r) is null && !IsAnswer(r)), report.PassiveBus);
    }

    private static string? Name(DiagnosticResponseEnvelope reply) =>
        string.IsNullOrWhiteSpace(reply.SourceEcu) ? null : reply.SourceEcu.Trim().ToUpperInvariant();

    private static bool IsAnswer(DiagnosticResponseEnvelope reply) =>
        reply.PayloadKind == ObdRawPayloadKind.CompleteApplicationPayload;

    private static bool IsRefusal(DiagnosticResponseEnvelope reply) => reply.RawHex.StartsWith("7F", StringComparison.OrdinalIgnoreCase);

    /// <summary>The same question: the service and what was asked for.</summary>
    private static (byte, int) Question(DiagnosticResponseEnvelope reply) =>
        (reply.ServiceId, reply.ExpectedIdentifier16 ?? reply.ExpectedParameterId
            ?? reply.ExpectedSubFunction ?? (reply.RawHex.Length >= 4 ? Convert.ToInt32(reply.RawHex[2..4], 16) : -1));

    /// <summary>
    /// True when the module answered, and afterwards it was silent at least twice: timeouts of its own, or one other
    /// source answering an OBD question this module had answered before. Only OBD (services 01 to 0A) goes to every
    /// module at once; a 19, 21 or 22 read of another module never reached this one.
    /// </summary>
    private static bool DroppedOut(DiagnosticResponseEnvelope[] replies, string module)
    {
        int last = Array.FindLastIndex(replies, r => Name(r) == module && IsAnswer(r));
        if (last < 0)
        {
            return false;
        }

        DiagnosticResponseEnvelope[] after = replies[(last + 1)..];
        HashSet<(byte, int)> answered = [.. replies.Where(r => Name(r) == module && IsAnswer(r) && r.ServiceId <= 0x0A).Select(Question)];
        return after.Count(r => Name(r) == module) >= MissesForDropout
            || after.Where(r => Name(r) != module && answered.Contains(Question(r)))
                .GroupBy(r => (Name(r), Question(r)))
                .Any(static g => g.Count() >= MissesForDropout);
    }

    private static string Protocol(byte service) => service switch
    {
        0x21 => "KWP 21",
        0x19 or 0x22 => string.Create(CultureInfo.InvariantCulture, $"UDS {service:X2}"),
        _ => "OBD",
    };

    /// <summary>Labels of a maker are given only when that maker's car is chosen.</summary>
    private static string Role(string? maker, string module)
    {
        CarBrandFamily family = CarBrandFamilies.FromManufacturer(maker);
        bool toyota = family == CarBrandFamily.ToyotaLexus;
        bool honda = family == CarBrandFamily.HondaAcura;
        bool vag = family == CarBrandFamily.Vag;
        bool mazdaFord = family == CarBrandFamily.MazdaFordEu;
        string? usual = module switch
        {
            "7E8" or "18DAF110" => "engine",
            "7E9" or "18DAF118" or "18DAF11E" => "gearbox",
            "7B8" when toyota => "brakes and stability control",
            "7C8" when toyota => "instrument cluster",
            "7C4" or "7CC" when toyota => "heating and air conditioning",
            "7EA" or "7E2" when toyota => "hybrid control",
            "7EB" or "7E3" when toyota => "hybrid battery",
            "758:2A" when toyota => "tyre pressures",
            "18DAF128" when honda => "brakes and stability control",
            "18DAF130" when honda => "power steering",
            "18DAF160" when honda => "instrument cluster",
            "77D" when vag => "brakes and stability control",
            "77E" when vag => "instrument cluster",
            "77A" when vag => "CAN gateway",
            "77C" when vag => "power steering",
            "7B0" when vag => "heating and air conditioning",
            "768" when mazdaFord => "brakes and stability control",
            "728" when mazdaFord => "instrument cluster",
            "72E" when mazdaFord => "body control",
            "738" when mazdaFord => "power steering",
            "73B" when mazdaFord => "heating and air conditioning",
            _ => null,
        };
        return usual is null ? "not known" : $"usually the {usual}";
    }
}
