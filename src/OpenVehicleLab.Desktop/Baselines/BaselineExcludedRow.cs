namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>A recording of this car that was not used, with the reason.</summary>
public sealed record BaselineExcludedRow(string SessionId, string Reason);
