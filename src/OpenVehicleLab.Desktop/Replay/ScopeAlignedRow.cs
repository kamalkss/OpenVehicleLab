namespace OpenVehicleLab.Desktop.Replay;

/// <summary>One row of a capture placed on the recording's clock by the person's offset.</summary>
public sealed record ScopeAlignedRow(string SessionTime, string ScopeSeconds, string Values);
