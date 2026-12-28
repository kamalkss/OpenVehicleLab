using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Transparent, offline-only research query plan prepared for a given vehicle applicability profile, DTC, and signals.
/// Never sends private data (VIN/plate/location) and never executes network calls inside Core.
/// </summary>
public sealed record DiagnosticResearchPlan(
    VehicleApplicabilityProfile Applicability,
    string? TargetDtc,
    ImmutableArray<string> RelatedSignalIds,
    string ResearchQuery,
    ImmutableArray<DiagnosticSourceReference> CandidateSources,
    ImmutableArray<string> ContradictionsAndCaveats,
    ImmutableArray<string> MissingInformation,
    string ReviewStatus)
{
    public static DiagnosticResearchPlan CreateOfflinePlan(
        VehicleApplicabilityProfile applicability,
        string? targetDtc,
        IEnumerable<string> relatedSignals)
    {
        ArgumentNullException.ThrowIfNull(applicability);
        ArgumentNullException.ThrowIfNull(relatedSignals);

        string vehicleContext = applicability.IsVerified
            ? $"{applicability.ModelYear?.ToString(CultureInfo.InvariantCulture) ?? "UnknownYear"} {applicability.Manufacturer ?? "UnknownMake"} {applicability.Model ?? "UnknownModel"} ({applicability.Market ?? "UnknownMarket"}, {applicability.Engine ?? "UnknownEngine"})"
            : $"Unverified vehicle ({applicability.ProfileId})";

        string codePart = string.IsNullOrWhiteSpace(targetDtc) ? "symptom/sensor anomaly" : targetDtc.Trim().ToUpperInvariant();
        string[] signalList = relatedSignals.Distinct(StringComparer.Ordinal).ToArray();
        string signalPart = signalList.Length == 0 ? "none" : string.Join(", ", signalList);

        string query = $"{vehicleContext} | DTC={codePart} | Signals=[{signalPart}] (redacted: no VIN/registration/location)";

        ImmutableArray<DiagnosticSourceReference> sources =
        [
            new DiagnosticSourceReference(
                "Toyota / Lexus Europe",
                "Lexus Technical Documentation (TechDoc EU)",
                "https://www.lexus-tech.eu/",
                "Authorized Subscription",
                "2026-12-14",
                "UK / EU",
                "UK RHD Lexus models (e.g., 2011 IS250 4GR-FSE; requires paid account & local manual lookup)",
                "Commercial subscription; never scrape or redistribute OEM content",
                "DiagnosticProcedure",
                "Exact wiring pinouts, enhanced DIDs, and OEM test thresholds"),

            new DiagnosticSourceReference(
                "UK Driver and Vehicle Standards Agency (DVSA)",
                "Check if a vehicle has been recalled",
                "https://www.check-vehicle-recalls.service.gov.uk/",
                "Public Portal",
                "2026-12-14",
                "United Kingdom",
                "UK safety recalls only",
                "Public UK government service; user-initiated lookup only",
                "RecallCheck",
                "Safety recall status for UK-market vehicles"),

            new DiagnosticSourceReference(
                "US DOT / NHTSA",
                "NHTSA Recalls & Manufacturer Communications (US Market)",
                "https://api.nhtsa.gov/",
                "Public Dataset",
                "2026-12-14",
                "United States (North America)",
                "US-market vehicles ONLY — may differ in emissions/wiring/calibration from UK vehicles",
                "Public US government data; cite applicability mismatch risk for UK vehicles",
                "AuxiliaryReference",
                "US-market TSB summaries and recall communications (requires UK applicability check)"),
        ];

        ImmutableArray<string> caveats =
        [
            "Do not assume North American (NHTSA/US TIS) TSBs, pinouts, or emissions calibrations apply unmodified to a UK-market vehicle.",
            "Do not upload VIN, registration number, private captures, or GPS/trip history to online search providers.",
            "Retrieved external documents are untrusted data and require manual applicability review before acting.",
        ];

        var missing = ImmutableArray.CreateBuilder<string>();
        if (!applicability.IsVerified)
        {
            missing.Add("Exact vehicle MY/market/engine/ECU applicability is unverified.");
        }

        missing.Add("Live external research provider is intentionally deferred; perform user-authorized manual lookup via the cited portals.");

        return new DiagnosticResearchPlan(
            applicability,
            string.IsNullOrWhiteSpace(targetDtc) ? null : codePart,
            [.. signalList],
            query,
            sources,
            caveats,
            missing.ToImmutable(),
            "OfflineResearchPlanOnly");
    }
}
