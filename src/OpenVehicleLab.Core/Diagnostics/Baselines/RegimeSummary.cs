namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>The readings of one value in one regime of one recording.</summary>
public sealed record RegimeSummary(int SampleCount, decimal Median, decimal Lowest, decimal Highest);
