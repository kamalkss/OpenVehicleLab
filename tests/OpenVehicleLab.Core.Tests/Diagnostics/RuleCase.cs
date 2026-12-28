using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

internal enum RuleCaseKind
{
    Fault,
    Normal,
    Borderline,
    Missing,
}

/// <summary>One invented situation and what one rule must make of it.</summary>
/// <param name="Confidence">Expected confidence when the rule must report something. Null when it must stay silent.</param>
/// <param name="Says">Part of the summary, or of the reason when the rule could not judge.</param>
internal sealed record RuleCase(
    string RuleId,
    RuleCaseKind Kind,
    string Name,
    SyntheticRecording Car,
    string Says = "",
    DiagnosticFindingConfidence? Confidence = null,
    (string Name, decimal Value, string Unit)[]? Limits = null,
    WheelSpeedSample[]? Wheels = null,
    ObdMonitorTestResult[]? Earlier = null)
{
    public RuleThresholdPack Pack(string source = "Invented for this test", string citation = "Page 1") =>
        new([.. (Limits ?? []).Select(l => new RuleThresholdSpec(RuleId, l.Name, l.Value, l.Unit, source, citation))]);

    public ProductionRuleEvaluationResult Run(RuleThresholdPack? pack = null) =>
        Car.Report(limits: pack ?? Pack(), earlier: Earlier, wheels: Wheels).ProductionRules!;

    public override string ToString() => $"{RuleId} {Kind}: {Name}";
}
