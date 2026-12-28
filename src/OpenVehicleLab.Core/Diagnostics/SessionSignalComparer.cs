using System.Collections.Immutable;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Compares one exact diagnostic SignalId across two separate DiagnosticInvestigationReports.
/// Enforces exact SignalId and compatible units, keeps clock domains distinct, aligns each session's
/// relative elapsed time from t=0 without claiming simultaneous capture, and explains invalid comparisons clearly.
/// </summary>
public static class SessionSignalComparer
{
    public static SessionComparisonResult Compare(
        DiagnosticInvestigationReport reportA,
        DiagnosticSensorCatalogRow rowA,
        string sessionALabel,
        DiagnosticInvestigationReport reportB,
        DiagnosticSensorCatalogRow rowB,
        string sessionBLabel,
        int? requestedSegA = null,
        int? requestedSegB = null)
    {
        ArgumentNullException.ThrowIfNull(reportA);
        ArgumentNullException.ThrowIfNull(rowA);
        ArgumentNullException.ThrowIfNull(reportB);
        ArgumentNullException.ThrowIfNull(rowB);

        string labelA = string.IsNullOrWhiteSpace(sessionALabel) ? (reportA.SessionId ?? "Session A") : sessionALabel.Trim();
        string labelB = string.IsNullOrWhiteSpace(sessionBLabel) ? (reportB.SessionId ?? "Session B") : sessionBLabel.Trim();

        if (!string.Equals(rowA.SignalId, rowB.SignalId, StringComparison.Ordinal))
        {
            return Incompatible(
                rowA.SignalId,
                rowA.DisplayName,
                rowA.Unit,
                labelA,
                labelB,
                $"Cannot compare distinct physical signals '{rowA.SignalId}' and '{rowB.SignalId}'. Even similar display names may differ physically (e.g. gauge vs absolute pressure or battery vs ECM voltage).");
        }

        if (!AreUnitsCompatible(rowA.Unit, rowB.Unit))
        {
            return Incompatible(
                rowA.SignalId,
                rowA.DisplayName,
                rowA.Unit,
                labelA,
                labelB,
                $"Incompatible units between recordings: '{labelA}' uses '{rowA.Unit}' while '{labelB}' uses '{rowB.Unit}'. No silent unit conversion was applied.");
        }

        SignalSummaryStatistics statsA = SignalSummaryStatistics.Compute(reportA, rowA, requestedSegA);
        SignalSummaryStatistics statsB = SignalSummaryStatistics.Compute(reportB, rowB, requestedSegB);

        if (statsA.ValidCount == 0 || statsB.ValidCount == 0)
        {
            return Incompatible(
                rowA.SignalId,
                rowA.DisplayName,
                rowA.Unit,
                labelA,
                labelB,
                $"Insufficient valid observations for comparison ({labelA}: {statsA.ValidCount} valid, {labelB}: {statsB.ValidCount} valid).",
                statsA,
                statsB);
        }

        double? meanDelta = statsA.SampleMean.HasValue && statsB.SampleMean.HasValue
            ? statsB.SampleMean.Value - statsA.SampleMean.Value
            : null;
        double? minDelta = statsA.Min.HasValue && statsB.Min.HasValue
            ? statsB.Min.Value - statsA.Min.Value
            : null;
        double? maxDelta = statsA.Max.HasValue && statsB.Max.HasValue
            ? statsB.Max.Value - statsA.Max.Value
            : null;

        SignalChartProjection rawProjA = SignalChartProjection.Build(reportA, rowA, statsA.ClockSegmentId);
        SignalChartProjection rawProjB = SignalChartProjection.Build(reportB, rowB, statsB.ClockSegmentId);

        SignalChartProjection alignedA = ShiftRelativeToStart(rawProjA, $"{labelA}: {rowA.DisplayName}", rowA.SourceEcu);
        SignalChartProjection alignedB = ShiftRelativeToStart(rawProjB, $"{labelB}: {rowB.DisplayName}", rowB.SourceEcu);

        DualSignalChartProjection? chart = null;
        string alignmentDisclosure;
        if (!string.IsNullOrWhiteSpace(alignedA.EmptyReason) || !string.IsNullOrWhiteSpace(alignedB.EmptyReason))
        {
            string chartReason = alignedA.EmptyReason ?? alignedB.EmptyReason!;
            alignmentDisclosure = $"Summary statistics are comparable, but time-series chart alignment is unavailable ({chartReason}). Sessions were NOT recorded simultaneously.";
            chart = new DualSignalChartProjection(alignedA, alignedB, alignedA.SelectedClockSegmentId, alignedA.AvailableClockSegments, 0, 1, chartReason, SharedValueAxis: true);
        }
        else
        {
            double minT = Math.Min(alignedA.MinTime, alignedB.MinTime);
            double maxT = Math.Max(alignedA.MaxTime, alignedB.MaxTime);
            if (Math.Abs(maxT - minT) < 1e-9)
            {
                maxT = minT + 1.0;
            }

            chart = new DualSignalChartProjection(
                alignedA,
                alignedB,
                alignedA.SelectedClockSegmentId,
                alignedA.AvailableClockSegments,
                minT,
                maxT,
                UnavailableReason: null,
                SharedValueAxis: true);
            alignmentDisclosure =
                $"Relative-time aligned from t=0.0 s within each recording's selected clock segment ({labelA} Seg #{statsA.ClockSegmentId} vs {labelB} Seg #{statsB.ClockSegmentId}); captures are independent and NOT synchronized.";
        }

        return new SessionComparisonResult(
            IsComparable: true,
            rowA.SignalId,
            rowA.DisplayName,
            rowA.Unit,
            labelA,
            labelB,
            statsA,
            statsB,
            meanDelta,
            minDelta,
            maxDelta,
            chart,
            alignmentDisclosure,
            IncompatibilityReason: null);
    }

    public static bool AreUnitsCompatible(string? unitA, string? unitB)
    {
        string a = NormalizeUnitToken(unitA);
        string b = NormalizeUnitToken(unitB);
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a == "-" || b == "-")
        {
            return false;
        }

        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeUnitToken(string? raw)
    {
        string t = (raw ?? string.Empty).Trim();
        return string.Equals(t, "%", StringComparison.Ordinal) ? "pct" : t;
    }

    private static SignalChartProjection ShiftRelativeToStart(SignalChartProjection proj, string label, string ecu)
    {
        if (!string.IsNullOrWhiteSpace(proj.EmptyReason))
        {
            return proj with { DisplayName = label, SourceEcu = ecu };
        }

        double offset = proj.MinTime;
        ImmutableArray<SignalChartSegmentRun> shiftedRuns = proj.SegmentRuns
            .Select(r => new SignalChartSegmentRun(
                r.Points.Select(p => p with { TimeCoordinate = p.TimeCoordinate - offset }).ToImmutableArray()))
            .ToImmutableArray();
        ImmutableArray<SignalChartPoint> shiftedInvalid = proj.InvalidMarkers
            .Select(p => p with { TimeCoordinate = p.TimeCoordinate - offset })
            .ToImmutableArray();
        ImmutableArray<double> shiftedGaps = proj.GapMarkers
            .Select(g => g - offset)
            .ToImmutableArray();

        return proj with
        {
            DisplayName = label,
            SourceEcu = ecu,
            TimeAxisUnit = "s (elapsed from seg start)",
            SegmentRuns = shiftedRuns,
            InvalidMarkers = shiftedInvalid,
            GapMarkers = shiftedGaps,
            MinTime = 0.0,
            MaxTime = Math.Max(0.0, proj.MaxTime - offset),
        };
    }

    private static SessionComparisonResult Incompatible(
        string signalId,
        string displayName,
        string unit,
        string labelA,
        string labelB,
        string reason,
        SignalSummaryStatistics? statsA = null,
        SignalSummaryStatistics? statsB = null) =>
        new(
            IsComparable: false,
            signalId,
            displayName,
            unit,
            labelA,
            labelB,
            statsA,
            statsB,
            SampleMeanDeltaBMinusA: null,
            MinDeltaBMinusA: null,
            MaxDeltaBMinusA: null,
            ChartProjection: null,
            AlignmentDisclosure: "Comparison withheld because recordings/signals are incompatible.",
            IncompatibilityReason: reason);
}
