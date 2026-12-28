using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>A limit that one check of a rule needs. The check stays off until a cited limit of this name is supplied.</summary>
public sealed record RuleThresholdRequirement(string Name, ImmutableArray<string> AllowedUnits);
