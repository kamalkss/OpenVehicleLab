namespace OpenVehicleLab.Desktop;

/// <summary>Display projection for an ECU capability summary in the Original Evidence tab.</summary>
public sealed record CapabilityRow(
    string SourceEcu,
    string ServiceHex,
    string DiscoveryStatus,
    string SupportedSummary,
    string UndecodedSummary);
