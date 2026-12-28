namespace OpenVehicleLab.Core.Diagnostics.Wiki;

/// <summary>One check of a guide: what to do, why, and what to watch out for.</summary>
public sealed record WikiCheckStep(int StepNumber, string Action, string Why, string? SafetyNote);
