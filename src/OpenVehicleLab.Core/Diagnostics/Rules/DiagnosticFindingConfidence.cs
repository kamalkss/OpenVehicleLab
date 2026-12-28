namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// How far a finding can be trusted, by fixed rules. One session can only reach <see cref="High"/> when the car itself
/// supplied the judgement.
/// </summary>
public enum DiagnosticFindingConfidence : byte
{
    Low = 1,
    Medium = 2,
    High = 3,
}
