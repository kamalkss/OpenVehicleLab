namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>What can be said about a fault code. <see cref="Source"/> is null when there is nothing to cite.</summary>
public sealed record FaultExplanation(string Title, string? Source);
