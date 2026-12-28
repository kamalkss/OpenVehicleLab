using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Structural, numeric, and applicability validation report for a local VehicleDefinitionPack.</summary>
public sealed record VehicleDefinitionValidationResult(
    bool IsValid,
    VehicleDefinitionApplicabilityStatus ApplicabilityStatus,
    string ApplicabilitySummary,
    ImmutableArray<string> Errors,
    ImmutableArray<string> Warnings,
    VehicleDefinitionPack? Pack);
