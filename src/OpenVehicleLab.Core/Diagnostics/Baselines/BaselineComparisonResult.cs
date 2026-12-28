using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>The full answer. Without <see cref="BaselineStatus.Ready"/> there are no comparisons.</summary>
/// <param name="Notes">Values that could not be placed in a regime, and values the healthy recordings have but this one lacks.</param>
public sealed record BaselineComparisonResult(
    BaselineStatus Status,
    string StatusReason,
    string TargetSessionId,
    ImmutableArray<string> BaselineSessionIds,
    ImmutableArray<ExcludedBaselineSession> ExcludedSessions,
    ImmutableArray<SignalDriftResult> Comparisons,
    ImmutableArray<string> Notes,
    ImmutableArray<string> Limitations);
