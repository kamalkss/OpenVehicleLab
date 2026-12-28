using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Dual-signal comparison projection strictly bounded to a single shared ClockSegment.
/// Preserves independent Y-axis bounds, units, and timestamps without fabricating simultaneous sample alignment.
/// </summary>
public sealed record DualSignalChartProjection(
    SignalChartProjection Primary,
    SignalChartProjection Secondary,
    int? ClockSegmentId,
    ImmutableArray<int> AvailableClockSegments,
    double SharedMinTime,
    double SharedMaxTime,
    string? UnavailableReason,
    bool SharedValueAxis = false)
{
    public static DualSignalChartProjection Build(
        DiagnosticInvestigationReport report,
        DiagnosticSensorCatalogRow? primaryRow,
        DiagnosticSensorCatalogRow? secondaryRow,
        int? requestedClockSegmentId = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        SignalChartProjection primary = SignalChartProjection.Build(report, primaryRow, requestedClockSegmentId);
        if (secondaryRow is null)
        {
            return new DualSignalChartProjection(primary, SignalChartProjection.Build(report, null), primary.SelectedClockSegmentId, primary.AvailableClockSegments, primary.MinTime, primary.MaxTime, "Select a second sensor to compare.");
        }

        int? targetSeg = requestedClockSegmentId ?? primary.SelectedClockSegmentId;
        SignalChartProjection secondary = SignalChartProjection.Build(report, secondaryRow, targetSeg);

        ImmutableArray<int> sharedSegments = primary.AvailableClockSegments
            .Intersect(secondary.AvailableClockSegments)
            .OrderBy(static s => s)
            .ToImmutableArray();

        if (sharedSegments.IsEmpty)
        {
            string reason = $"Cannot compare '{primary.DisplayName}' and '{secondary.DisplayName}': observations do not share a common ClockSegment.";
            return new DualSignalChartProjection(primary, secondary, null, sharedSegments, 0, 1, reason);
        }

        int activeSeg = targetSeg.HasValue && sharedSegments.Contains(targetSeg.Value) ? targetSeg.Value : sharedSegments[0];
        if (primary.SelectedClockSegmentId != activeSeg)
        {
            primary = SignalChartProjection.Build(report, primaryRow, activeSeg);
        }

        if (secondary.SelectedClockSegmentId != activeSeg)
        {
            secondary = SignalChartProjection.Build(report, secondaryRow, activeSeg);
        }

        if (!string.IsNullOrWhiteSpace(primary.EmptyReason) || !string.IsNullOrWhiteSpace(secondary.EmptyReason))
        {
            string reason = primary.EmptyReason ?? secondary.EmptyReason!;
            return new DualSignalChartProjection(primary, secondary, activeSeg, sharedSegments, 0, 1, reason);
        }

        double sharedMinT = Math.Min(primary.MinTime, secondary.MinTime);
        double sharedMaxT = Math.Max(primary.MaxTime, secondary.MaxTime);
        if (Math.Abs(sharedMaxT - sharedMinT) < 1e-9)
        {
            sharedMaxT = sharedMinT + 1.0;
        }

        return new DualSignalChartProjection(primary, secondary, activeSeg, sharedSegments, sharedMinT, sharedMaxT, null);
    }
}
