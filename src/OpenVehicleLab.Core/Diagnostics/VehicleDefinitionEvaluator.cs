namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Evaluates a structurally valid VehicleDefinitionPack against a VehicleApplicabilityProfile.
/// Incompatible or insufficiently identified vehicles are blocked from producing authoritative enhanced sensor values.
/// </summary>
public static class VehicleDefinitionEvaluator
{
    public static VehicleDefinitionValidationResult Evaluate(
        VehicleDefinitionPack pack,
        VehicleApplicabilityProfile? profile,
        bool independentlyVerified = false)
    {
        ArgumentNullException.ThrowIfNull(pack);
        return VehicleDefinitionLoader.ValidatePack(pack, profile, independentlyVerified);
    }

    public static bool AllowsDecoding(VehicleDefinitionApplicabilityStatus status) =>
        status is VehicleDefinitionApplicabilityStatus.VerifiedApplicable or VehicleDefinitionApplicabilityStatus.CandidateApplicable;

    internal static VehicleDefinitionValidationResult EvaluateValidatedPack(
        VehicleDefinitionPack pack,
        VehicleApplicabilityProfile? profile,
        List<string> existingWarnings,
        bool independentlyVerified = false)
    {
        VehicleApplicabilityProfile effective = profile ?? VehicleApplicabilityProfile.Unknown;
        var warnings = new List<string>(existingWarnings);
        var mismatches = new List<string>();
        var missing = new List<string>();

        CheckField("Manufacturer", pack.Manufacturer, effective.Manufacturer, mismatches, missing);
        CheckField("Model", pack.Model, effective.Model, mismatches, missing);
        CheckField("Engine", pack.Engine, effective.Engine, mismatches, missing);
        CheckField("Market", pack.Market, effective.Market, mismatches, missing);
        CheckField("ECU identity", pack.EcuIdentity, effective.EcuIdentity, mismatches, missing);
        CheckField("Calibration", pack.CalibrationRestriction, effective.Calibration, mismatches, missing);
        CheckField("Diagnostic protocol", pack.DiagnosticProtocol, effective.DiagnosticProtocol, mismatches, missing);

        if (pack.ModelYearMin.HasValue || pack.ModelYearMax.HasValue)
        {
            if (!effective.ModelYear.HasValue)
            {
                missing.Add("ModelYear");
            }
            else if ((pack.ModelYearMin.HasValue && effective.ModelYear.Value < pack.ModelYearMin.Value)
                || (pack.ModelYearMax.HasValue && effective.ModelYear.Value > pack.ModelYearMax.Value))
            {
                mismatches.Add($"ModelYear {effective.ModelYear.Value} outside pack range [{pack.ModelYearMin?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "*"}..{pack.ModelYearMax?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "*"}]");
            }
        }

        if (mismatches.Count > 0)
        {
            string summary = $"Incompatible with active vehicle profile '{effective.ProfileId}': {string.Join("; ", mismatches)}.";
            return new VehicleDefinitionValidationResult(
                IsValid: true,
                VehicleDefinitionApplicabilityStatus.Incompatible,
                summary,
                Errors: [],
                [.. warnings],
                pack);
        }

        bool lacksCoreVehicle = string.IsNullOrWhiteSpace(effective.Manufacturer) || string.IsNullOrWhiteSpace(effective.Model);
        if (lacksCoreVehicle || missing.Contains("Manufacturer", StringComparer.Ordinal) || missing.Contains("Model", StringComparer.Ordinal) || missing.Contains("Engine", StringComparer.Ordinal) || missing.Contains("ModelYear", StringComparer.Ordinal))
        {
            string summary = $"Insufficient vehicle identity for '{pack.DefinitionId}' ({pack.Manufacturer ?? "?"} {pack.Model ?? "?"}); missing {string.Join(", ", missing)}. Decoding withheld.";
            warnings.Add(summary);
            return new VehicleDefinitionValidationResult(
                IsValid: true,
                VehicleDefinitionApplicabilityStatus.InsufficientVehicleInfo,
                summary,
                Errors: [],
                [.. warnings],
                pack);
        }

        if (missing.Count > 0)
        {
            warnings.Add($"Unconfirmed optional applicability attributes on profile '{effective.ProfileId}': {string.Join(", ", missing)}.");
        }

        if (!string.IsNullOrWhiteSpace(pack.LicenseNotice))
        {
            warnings.Add($"License notice: {pack.LicenseNotice}");
        }

        if (pack.VerificationStatus == VehicleDefinitionVerificationStatus.Verified && effective.IsVerified && missing.Count == 0 && independentlyVerified)
        {
            return new VehicleDefinitionValidationResult(
                IsValid: true,
                VehicleDefinitionApplicabilityStatus.VerifiedApplicable,
                $"Independently verified applicable for {effective.Manufacturer} {effective.Model} ({effective.ModelYear}) [{pack.DefinitionId} v{pack.DefinitionVersion}].",
                Errors: [],
                [.. warnings],
                pack);
        }

        string statusLabel = pack.VerificationStatus == VehicleDefinitionVerificationStatus.SyntheticFixture
            ? $"Candidate (SyntheticFixture): '{pack.DefinitionId}' v{pack.DefinitionVersion} matches declared synthetic profile '{effective.ProfileId}'; not verified for real vehicle hardware."
            : pack.VerificationStatus == VehicleDefinitionVerificationStatus.Verified && !independentlyVerified
                ? $"Candidate (Self-Attested Verified Only): '{pack.DefinitionId}' v{pack.DefinitionVersion} declares 'Verified', which is not independent verification for {effective.Manufacturer} {effective.Model} ({effective.ModelYear})."
                : $"Candidate applicable for {effective.Manufacturer} {effective.Model} ({effective.ModelYear}) [{pack.DefinitionId} v{pack.DefinitionVersion}]; OEM/ECU calibration verification remains unconfirmed.";
        warnings.Add(statusLabel);

        return new VehicleDefinitionValidationResult(
            IsValid: true,
            VehicleDefinitionApplicabilityStatus.CandidateApplicable,
            statusLabel,
            Errors: [],
            [.. warnings],
            pack);
    }

    private static void CheckField(
        string label,
        string? expected,
        string? actual,
        List<string> mismatches,
        List<string> missing)
    {
        if (string.IsNullOrWhiteSpace(expected))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(actual))
        {
            missing.Add(label);
            return;
        }

        if (!string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add($"{label} mismatch (pack='{expected.Trim()}', profile='{actual.Trim()}')");
        }
    }
}
