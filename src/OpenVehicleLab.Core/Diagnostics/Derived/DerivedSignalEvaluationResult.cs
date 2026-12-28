using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>All calculated values of one investigation, what could not be calculated, and a one-line count of both.</summary>
public sealed record DerivedSignalEvaluationResult(
    ImmutableArray<DerivedSignalSample> Samples,
    ImmutableArray<string> NotAssessedNotes,
    string Summary);
