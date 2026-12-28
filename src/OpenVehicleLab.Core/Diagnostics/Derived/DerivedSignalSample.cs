using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// One calculated value, or one explicit statement that it could not be calculated. A sample without a value always has a
/// <paramref name="NotAssessedReason"/>, and a sample with a value never has one.
/// </summary>
/// <param name="SourceEcu">The one ECU that sent every input. Null only when no usable input was found.</param>
/// <param name="TimestampTicks">Time of the latest input used, on the clock of <paramref name="ClockSegmentId"/>.</param>
/// <param name="InputEvidenceReferences">Every reading used, including those that only confirmed a condition.</param>
/// <param name="Subject">Which sensor or input choice the value belongs to, when the signal alone does not say.</param>
public sealed record DerivedSignalSample(
    string SignalId,
    string FormulaVersion,
    string? SourceEcu,
    int? ClockSegmentId,
    long? TimestampTicks,
    decimal? Value,
    string Unit,
    SampleValidity Validity,
    ImmutableArray<DiagnosticEvidenceReference> InputEvidenceReferences,
    string? NotAssessedReason = null,
    string? Subject = null)
{
    public bool IsAssessed => Value.HasValue;
}
