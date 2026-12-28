namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>What one sensor showed during one step.</summary>
public sealed record GuidedValue(string SignalId, string Name, string Unit, decimal Mean, decimal Lowest, decimal Highest, int Count);
