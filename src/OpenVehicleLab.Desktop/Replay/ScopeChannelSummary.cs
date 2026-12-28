namespace OpenVehicleLab.Desktop.Replay;

/// <summary>One channel of a capture. Cells without a usable number are counted and never enter minimum or maximum.</summary>
public sealed record ScopeChannelSummary(string Name, string Minimum, string Maximum, int Valid, int Invalid, int Missing);
