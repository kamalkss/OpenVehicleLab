namespace OpenVehicleLab.Desktop;

/// <summary>Measured/unmeasured signal status linked to a selected fault code.</summary>
public sealed record RelatedSignalRow(
    string SignalId,
    string DisplayName,
    string SourceEcu,
    string LatestValue,
    string Unit,
    string Availability,
    long? AppendIndex);
