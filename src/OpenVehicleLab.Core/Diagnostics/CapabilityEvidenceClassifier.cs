namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Per-responder capability state for one (service, parameter) pair (T09 / spec 6.2).</summary>
public enum CapabilityEvidenceState
{
    Unknown,
    DeclaredSupported,
    DeclaredUnsupported,
    Observed,
    Conflict,
    Failed,
}

/// <summary>
/// Pure transition table from spec 6.2 (oracle <c>classify</c>). Evidence is never merged across responders.
/// </summary>
public static class CapabilityEvidenceClassifier
{
    /// <param name="declared">True if a bitmap declared the PID supported, false if declared clear, null if no bitmap covers it.</param>
    /// <param name="positives">Positive responses observed from this responder.</param>
    /// <param name="consecutiveFailures">Failures since the last positive response.</param>
    /// <param name="failThreshold">N, the consecutive-failure threshold. It is a parameter, never a hidden constant.</param>
    public static CapabilityEvidenceState Classify(bool? declared, int positives, int consecutiveFailures, int failThreshold)
    {
        if (failThreshold < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failThreshold), "Fail threshold must be at least 1.");
        }

        if (positives >= 1 && declared == false)
        {
            return CapabilityEvidenceState.Conflict;
        }

        if (consecutiveFailures >= failThreshold && (declared == true || positives >= 1))
        {
            return CapabilityEvidenceState.Failed;
        }

        if (positives >= 1)
        {
            return CapabilityEvidenceState.Observed;
        }

        if (declared == true)
        {
            return CapabilityEvidenceState.DeclaredSupported;
        }

        return declared == false ? CapabilityEvidenceState.DeclaredUnsupported : CapabilityEvidenceState.Unknown;
    }
}
