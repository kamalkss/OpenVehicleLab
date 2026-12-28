using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>A rule, or one check of it, that could not judge. This is not a pass.</summary>
/// <param name="SourceEcu">The ECU concerned. Null when no usable input was found at all.</param>
public sealed record RuleNotAssessedEntry(
    string RuleId,
    string RuleVersion,
    string Reason,
    ImmutableArray<string> MissingInputs,
    string? SourceEcu = null,
    int? ClockSegmentId = null);
