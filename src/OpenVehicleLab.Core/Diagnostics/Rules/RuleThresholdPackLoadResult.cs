using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>A threshold file is used completely or not at all: with any error, <paramref name="Pack"/> is empty.</summary>
public sealed record RuleThresholdPackLoadResult(RuleThresholdPack Pack, ImmutableArray<string> Errors)
{
    public bool IsValid => Errors.IsEmpty;
}
