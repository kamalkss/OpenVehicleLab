namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>The readings around a repair. Both are given, or neither and the reason.</summary>
public sealed record RepairReadings(DiaryReading? Before, DiaryReading? After, string? WhyNot);
