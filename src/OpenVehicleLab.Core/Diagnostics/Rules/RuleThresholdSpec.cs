namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>One limit for one rule, with where it comes from. A limit without a source and a citation is never used.</summary>
/// <param name="ThresholdName">A name listed in <see cref="DiagnosticRuleMetadata.Thresholds"/>.</param>
/// <param name="Source">Who published the limit.</param>
/// <param name="Citation">Where exactly it can be found, such as a document and page.</param>
public sealed record RuleThresholdSpec(
    string RuleId,
    string ThresholdName,
    decimal Value,
    string Unit,
    string Source,
    string Citation)
{
    public bool IsCited => !string.IsNullOrWhiteSpace(Source) && !string.IsNullOrWhiteSpace(Citation);
}
