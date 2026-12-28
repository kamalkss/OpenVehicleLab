namespace OpenVehicleLab.Desktop.Findings;

/// <summary>A rule, or one check of it, that gave no answer. This is not a pass.</summary>
/// <param name="IsOff">The rule did not run at all because it has no cited limit.</param>
public sealed record RuleNotAssessedRow(string RuleId, string RuleName, bool IsOff, string Reason, string MissingInputs, string SourceEcu)
{
    public string State => IsOff ? "Off: no cited limit" : "Could not judge";
}
