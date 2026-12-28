using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>The fixed words of one kind of finding.</summary>
/// <param name="FixedLimit">The limit in words, for a check that does not use a supplied one.</param>
internal sealed record RuleFindingText(
    string Title,
    ImmutableArray<string> OtherExplanations,
    ImmutableArray<string> NextChecks,
    string Limitations,
    string? FixedLimit = null);
