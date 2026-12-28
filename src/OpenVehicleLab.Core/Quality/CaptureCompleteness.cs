using OpenVehicleLab.Core.Acquisition;

namespace OpenVehicleLab.Core.Quality;

/// <summary>Shared completeness policy for in-memory and durable recording.</summary>
internal static class CaptureCompleteness
{
    public static CompletenessStatus Evaluate(
        SourceDescriptor descriptor,
        long observationCount,
        OperationalOutcome outcome,
        SortedSet<string> reasons
    )
    {
        if (descriptor.ExpectedObservationCount is long expected && observationCount != expected)
        {
            reasons.Add("IncompleteCaptureScope");
        }

        return outcome == OperationalOutcome.StoppedNormally && reasons.Count == 0
            ? CompletenessStatus.Complete
            : CompletenessStatus.Incomplete;
    }
}
