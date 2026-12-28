namespace OpenVehicleLab.Desktop;

/// <summary>Read-only display row summarizing a validated signal inside a loaded VehicleDefinitionPack.</summary>
public sealed record VehicleSignalDefinitionGridRow(
    string SignalId,
    string DisplayName,
    string ServiceAndDid,
    string LayoutSummary,
    string ScalingSummary,
    string Unit,
    string VerificationStatus,
    string SourceReference);
