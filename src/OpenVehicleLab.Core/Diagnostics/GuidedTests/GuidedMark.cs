namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>A value at a time after the start, for a test that shows a change.</summary>
public sealed record GuidedMark(int Seconds, decimal Value);
