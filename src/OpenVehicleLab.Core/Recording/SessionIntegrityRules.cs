using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Pure domain invariants governing session lifecycle states, completeness consistency,
/// completeness reason identifiers, and loss quality accumulation across recording,
/// storage inspection, crash recovery, and replay.
/// </summary>
public static class SessionIntegrityRules
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="kind"/> represents lost observations
    /// that preclude declaring a session <see cref="CompletenessStatus.Complete"/>.
    /// </summary>
    public static bool IsLossQualityKind(QualityKind kind) =>
        kind is QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow;

    /// <summary>
    /// Accumulates loss counts and flags from a validated <see cref="QualityEvent"/> into caller-owned
    /// counters using overflow-safe arithmetic.
    /// </summary>
    public static void AccumulateQualityLoss(
        QualityEvent quality,
        ref long knownLostCount,
        ref bool hasUnknownLoss,
        ref bool hasLossEvent
    )
    {
        ArgumentNullException.ThrowIfNull(quality);

        if (quality.Kind == QualityKind.KnownGap)
        {
            hasLossEvent = true;
            if (quality.KnownCount.HasValue)
            {
                LossAccumulator.AddKnown(ref knownLostCount, ref hasUnknownLoss, quality.KnownCount.Value);
            }
            else
            {
                hasUnknownLoss = true;
            }
        }
        else if (quality.Kind == QualityKind.UnknownGap)
        {
            hasLossEvent = true;
            hasUnknownLoss = true;
        }
        else if (quality.Kind == QualityKind.QueueOverflow)
        {
            hasLossEvent = true;
            if (quality.KnownCount.HasValue)
            {
                LossAccumulator.AddKnown(ref knownLostCount, ref hasUnknownLoss, quality.KnownCount.Value);
            }
            else
            {
                hasUnknownLoss = true;
            }
        }
    }

    /// <summary>
    /// Validates completeness reason list bounds, identifier syntax, and uniqueness.
    /// </summary>
    public static bool TryValidateCompletenessReasons(
        IReadOnlyList<string> reasons,
        out string? violation
    )
    {
        if (reasons is null)
        {
            violation = "CompletenessReasons must not be null.";
            return false;
        }

        if (reasons.Count > EvidenceLimits.MaxCompletenessReasons)
        {
            violation =
                $"CompletenessReasons count ({reasons.Count}) exceeds limit ({EvidenceLimits.MaxCompletenessReasons}).";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string reason in reasons)
        {
            if (!DomainValidation.TryValidateIdentifier(reason, out string? idError))
            {
                violation = $"Invalid completeness reason: {idError}";
                return false;
            }

            if (!seen.Add(reason))
            {
                violation = $"Duplicate completeness reason '{reason}'.";
                return false;
            }
        }

        violation = null;
        return true;
    }

    /// <summary>
    /// Validates that <paramref name="runtimeState"/>, <paramref name="operationalOutcome"/>,
    /// <paramref name="completeness"/>, <paramref name="completenessReasons"/>, and
    /// <paramref name="hasPersistedLossEvent"/> form a consistent session state.
    /// </summary>
    public static bool TryValidateLifecycleAndCompleteness(
        RuntimeSessionState runtimeState,
        OperationalOutcome? operationalOutcome,
        CompletenessStatus completeness,
        IReadOnlyList<string> completenessReasons,
        bool hasPersistedLossEvent,
        out string? violation
    )
    {
        if (!Enum.IsDefined(runtimeState))
        {
            violation = $"Undefined RuntimeSessionState value '{runtimeState}'.";
            return false;
        }

        if (operationalOutcome.HasValue && !Enum.IsDefined(operationalOutcome.Value))
        {
            violation = $"Undefined OperationalOutcome value '{operationalOutcome.Value}'.";
            return false;
        }

        if (!Enum.IsDefined(completeness))
        {
            violation = $"Undefined CompletenessStatus value '{completeness}'.";
            return false;
        }

        if (!TryValidateCompletenessReasons(completenessReasons, out violation))
        {
            return false;
        }

        switch (runtimeState)
        {
            case RuntimeSessionState.Created:
            case RuntimeSessionState.Recording:
            case RuntimeSessionState.Draining:
                if (operationalOutcome.HasValue)
                {
                    violation =
                        $"Non-terminal session in runtime state '{runtimeState}' cannot carry operational outcome '{operationalOutcome.Value}'.";
                    return false;
                }

                if (completeness != CompletenessStatus.Incomplete)
                {
                    violation =
                        $"Non-terminal session in runtime state '{runtimeState}' must have completeness 'Incomplete' (found '{completeness}').";
                    return false;
                }

                break;

            case RuntimeSessionState.Finalized:
                if (!operationalOutcome.HasValue)
                {
                    violation = "Finalized session must carry a non-null OperationalOutcome.";
                    return false;
                }

                break;

            case RuntimeSessionState.Faulted:
                if (completeness != CompletenessStatus.Incomplete)
                {
                    violation =
                        $"Faulted session must have completeness 'Incomplete' (found '{completeness}').";
                    return false;
                }

                break;
        }

        if (completeness == CompletenessStatus.Complete)
        {
            if (runtimeState != RuntimeSessionState.Finalized)
            {
                violation =
                    $"Complete session must have RuntimeState Finalized (found '{runtimeState}').";
                return false;
            }

            if (operationalOutcome != OperationalOutcome.StoppedNormally)
            {
                violation =
                    $"Complete session cannot have operational outcome '{operationalOutcome}'.";
                return false;
            }

            if (completenessReasons.Count > 0)
            {
                violation = "Complete session must not carry completeness reasons.";
                return false;
            }

            if (hasPersistedLossEvent)
            {
                violation =
                    "Complete session cannot contain persisted loss quality events (KnownGap, UnknownGap, or QueueOverflow).";
                return false;
            }
        }

        violation = null;
        return true;
    }
}
