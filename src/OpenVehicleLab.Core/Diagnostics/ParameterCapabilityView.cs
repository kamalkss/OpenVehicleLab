using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One responder's capability state for one (service, parameter) pair (T09 / spec 6.2).
/// Evidence references are not included: the replay that builds this record does not yet carry append indices.
/// </summary>
public sealed record ChannelCapability(
    ResponderId Responder,
    byte Service,
    byte Parameter,
    CapabilityEvidenceState State,
    int Positives,
    int ConsecutiveFailures);

/// <summary>
/// Aggregation for UI and AN1: a list of per-responder states, never one merged state (spec 6.1.2).
/// </summary>
public sealed record ParameterCapabilityView(
    byte Service,
    byte Parameter,
    ImmutableArray<ChannelCapability> PerResponder,
    int UnknownResponderPositiveCount)
{
    /// <summary>True when two or more named responders are Observed for this parameter.</summary>
    public bool IsMultiResponder =>
        PerResponder.Count(static c => !c.Responder.IsUnknown && c.State == CapabilityEvidenceState.Observed) >= 2;

    /// <summary>True when any named responder is in <see cref="CapabilityEvidenceState.Conflict"/>.</summary>
    public bool HasConflict =>
        PerResponder.Any(static c => c.State == CapabilityEvidenceState.Conflict);

    /// <summary>Returns the capability entry for <paramref name="responder"/>, or <c>null</c> if absent.</summary>
    public ChannelCapability? ForResponder(ResponderId responder) =>
        PerResponder.FirstOrDefault(c => c.Responder == responder);

    /// <summary>
    /// Builds the view from per-responder declarations and positives/failures. Unknown-responder positives are counted
    /// in their own bucket and never attached to a named responder.
    /// </summary>
    public static ParameterCapabilityView Build(
        byte service,
        byte parameter,
        IEnumerable<(ResponderId Responder, bool? Declared, int Positives, int ConsecutiveFailures)> responders,
        int unknownResponderPositiveCount,
        int failThreshold)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(unknownResponderPositiveCount, 0);

        ImmutableArray<ChannelCapability> rows = responders
            .Where(static r => !r.Responder.IsUnknown)
            .OrderBy(static r => r.Responder.Value, StringComparer.Ordinal)
            .Select(r => new ChannelCapability(
                r.Responder,
                service,
                parameter,
                CapabilityEvidenceClassifier.Classify(r.Declared, r.Positives, r.ConsecutiveFailures, failThreshold),
                r.Positives,
                r.ConsecutiveFailures))
            .ToImmutableArray();

        return new ParameterCapabilityView(service, parameter, rows, unknownResponderPositiveCount);
    }
}
