using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Versioned local JSON definition pack declaring read-only vehicle-specific UDS signal decoders.</summary>
public sealed record VehicleDefinitionPack(
    string FormatVersion,
    string DefinitionId,
    string DefinitionVersion,
    string? Manufacturer,
    string? Model,
    string? Generation,
    int? ModelYearMin,
    int? ModelYearMax,
    string? Market,
    string? Engine,
    string? EcuIdentity,
    string? CalibrationRestriction,
    string? DiagnosticProtocol,
    VehicleDefinitionVerificationStatus VerificationStatus,
    string? LicenseNotice,
    ImmutableArray<VehicleSignalDefinition> Signals)
{
    public const string SupportedFormatVersion = "ovl.vehicle-def.v1";

    /// <summary>Version 1 with optional evidence fields on each signal. Both load.</summary>
    public const string FormatVersion2 = "ovl.vehicle-def.v2";
}
