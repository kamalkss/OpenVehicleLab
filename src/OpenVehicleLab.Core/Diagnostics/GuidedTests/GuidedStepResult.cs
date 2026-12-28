using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

public sealed record GuidedStepResult(string Name, ImmutableArray<GuidedValue> Values);
