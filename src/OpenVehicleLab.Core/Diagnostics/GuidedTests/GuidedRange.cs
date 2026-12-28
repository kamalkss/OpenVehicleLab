namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>A value must be in this range.</summary>
public sealed record GuidedRange(string SignalId, decimal Lowest, decimal Highest);
