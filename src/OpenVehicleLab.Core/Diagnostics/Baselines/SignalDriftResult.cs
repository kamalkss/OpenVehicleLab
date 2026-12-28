using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>One value of one ECU in one regime, compared with the healthy recordings.</summary>
/// <param name="Subject">Which sensor or input choice the value belongs to, when the signal alone does not say.</param>
/// <param name="Target">The readings of the recording being judged.</param>
/// <param name="Baseline">Null when too few healthy recordings have this value in this regime.</param>
/// <param name="SignedDeltaFromMedian">Median now minus median of the baseline.</param>
/// <param name="NormalizedDeviation">The delta divided by <paramref name="DeviationScale"/>, rounded to 0.0001. For information only.</param>
/// <param name="DeviationScale">"MAD", or "IQR" when MAD is zero. Null when both are zero, so nothing is divided.</param>
/// <param name="HasReadingOutsideObservedRange">A single reading was lower or higher than any in the baseline. This alone is not drift.</param>
/// <param name="EvidenceReferences">The lowest, middle and highest reading now, with the inputs of a calculated value.</param>
public sealed record SignalDriftResult(
    string SourceEcu,
    string SignalId,
    string? Subject,
    string Unit,
    OperatingRegime OperatingRegime,
    DriftAssessment Assessment,
    RegimeSummary Target,
    BaselineEnvelope? Baseline,
    decimal? SignedDeltaFromMedian,
    decimal? NormalizedDeviation,
    string? DeviationScale,
    bool HasReadingOutsideObservedRange,
    string Reason,
    ImmutableArray<DiagnosticEvidenceReference> EvidenceReferences,
    ImmutableArray<string> Limitations);
