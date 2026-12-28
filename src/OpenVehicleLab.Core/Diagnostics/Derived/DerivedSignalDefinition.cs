using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// One versioned calculation. Any change to the formula, its limits or its rounding needs a new
/// <paramref name="FormulaVersion"/>. <paramref name="MaxInputSkew"/> is the longest time allowed between readings that
/// are used together.
/// </summary>
public sealed record DerivedSignalDefinition(
    string SignalId,
    string DisplayName,
    string FormulaVersion,
    string Unit,
    ImmutableArray<string> RequiredInputSignalIds,
    TimeSpan MaxInputSkew,
    string FormulaDescription);
