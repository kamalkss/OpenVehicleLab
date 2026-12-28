using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Pure time-series chart projection for one signal (OBD raw decoded or CSV ReportedSample) inside one ClockSegment.
/// Converts ticks to relative seconds when tick frequency is known, refuses charting when timestamps are absent,
/// breaks polylines across invalid/missing samples and acquisition loss gaps, and caps points cleanly.
/// </summary>
public sealed record SignalChartProjection(
    string SignalId,
    string DisplayName,
    string SourceEcu,
    byte ServiceId,
    int? SelectedClockSegmentId,
    ImmutableArray<int> AvailableClockSegments,
    string TimeAxisUnit,
    string ValueUnit,
    ImmutableArray<SignalChartSegmentRun> SegmentRuns,
    ImmutableArray<SignalChartPoint> InvalidMarkers,
    ImmutableArray<double> GapMarkers,
    double MinTime,
    double MaxTime,
    double MinValue,
    double MaxValue,
    int TotalValidPoints,
    bool WasTruncated,
    string? EmptyReason)
{
    public const int MaxDisplayPoints = 500;

    /// <summary>
    /// Where a window of <paramref name="max"/> samples starts: with the newest samples, or around a time when one is given.
    /// </summary>
    /// <param name="ticks">The times of the samples, oldest first.</param>
    public static int WindowStart(IReadOnlyList<long> ticks, int max, long? around)
    {
        ArgumentNullException.ThrowIfNull(ticks);
        int last = Math.Max(0, ticks.Count - max);
        if (around is not long wanted)
        {
            return last;
        }

        int at = 0;
        while (at < ticks.Count && ticks[at] < wanted)
        {
            at++;
        }

        return Math.Clamp(at - (max / 2), 0, last);
    }

    private sealed record ChartCandidateSample(
        int ClockSegmentId,
        long TimestampTicks,
        long? AppendIndex,
        SampleValidity Validity,
        FixedPointValue? Value,
        string? Unit,
        string? FailureReason);

    public static SignalChartProjection Build(
        DiagnosticInvestigationReport report,
        DiagnosticSensorCatalogRow? selectedRow,
        int? requestedClockSegmentId = null,
        int maxDisplayPoints = MaxDisplayPoints,
        long? aroundTicks = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDisplayPoints);

        if (selectedRow is null)
        {
            return Empty("unknown", "No Signal Selected", "-", 0x01, null, [], "s", "-",
                "Select a sensor row above to inspect time-series evidence.");
        }

        if (selectedRow.ServiceId == 0x02)
        {
            return Empty(selectedRow.SignalId, selectedRow.DisplayName, selectedRow.SourceEcu, selectedRow.ServiceId, null, [], "s", selectedRow.Unit,
                $"Freeze-frame #{selectedRow.FrameNumber} snapshot observations are point-in-time records and are not plotted as a continuous live time series.");
        }

        Dictionary<int, ClockSegment> clockLookup = DiagnosticSensorCatalogBuilder.BuildClockLookup(report);
        List<ChartCandidateSample> matchingAll = selectedRow.ServiceId == 0xFE
            ? GatherImportedSamples(report, selectedRow)
            : GatherObdSamples(report, selectedRow);

        ImmutableArray<int> availableSegments = matchingAll
            .Select(static m => m.ClockSegmentId)
            .Distinct()
            .OrderBy(static id => id)
            .ToImmutableArray();

        if (availableSegments.IsEmpty)
        {
            return Empty(
                selectedRow.SignalId,
                selectedRow.DisplayName,
                selectedRow.SourceEcu,
                selectedRow.ServiceId,
                null,
                [],
                "s",
                selectedRow.Unit,
                $"No clock-stamped observations exist for '{selectedRow.DisplayName}' (status: {selectedRow.AvailabilityDisplay}).");
        }

        int activeSegment = requestedClockSegmentId.HasValue && availableSegments.Contains(requestedClockSegmentId.Value)
            ? requestedClockSegmentId.Value
            : availableSegments
                .OrderByDescending(seg => matchingAll.Count(m => m.ClockSegmentId == seg && m.Validity == SampleValidity.Valid))
                .ThenBy(seg => seg)
                .First();

        clockLookup.TryGetValue(activeSegment, out ClockSegment? segInfo);
        if (segInfo is not null && string.Equals(segInfo.ClockKind, "import-no-time", StringComparison.Ordinal))
        {
            return Empty(
                selectedRow.SignalId,
                selectedRow.DisplayName,
                selectedRow.SourceEcu,
                selectedRow.ServiceId,
                activeSegment,
                availableSegments,
                "no-time",
                selectedRow.Unit,
                $"Imported CSV observations for '{selectedRow.DisplayName}' lack reliable timestamps (MissingTime); numeric history remains inspectable above without inventing a time axis.");
        }

        long tickFreqHz = segInfo is not null && segInfo.TickFrequencyHz > 0 ? segInfo.TickFrequencyHz : 0L;
        string timeAxisUnit = tickFreqHz > 0 ? "s (relative in segment)" : "ticks";

        List<ChartCandidateSample> inSegment = matchingAll
            .Where(m => m.ClockSegmentId == activeSegment)
            .OrderBy(static m => m.AppendIndex ?? long.MaxValue)
            .ThenBy(static m => m.TimestampTicks)
            .ToList();

        bool truncated = false;
        if (inSegment.Count > maxDisplayPoints)
        {
            inSegment = inSegment.GetRange(
                WindowStart([.. inSegment.Select(static m => m.TimestampTicks)], maxDisplayPoints, aroundTicks), maxDisplayPoints);
            truncated = true;
        }

        // The first row of the file, not of this signal, so that two signals can be compared.
        double rawMinTicks = tickFreqHz > 0 && inSegment.Count > 0 && string.Equals(segInfo?.ClockKind, "import-wall-clock-unspecified-tz", StringComparison.Ordinal)
            ? report.ImportedMeasurements.Where(m => m.ClockSegmentId == activeSegment).Min(static m => m.TimestampTicks)
            : 0.0;

        double ToTimeCoordinate(long ticks) =>
            tickFreqHz > 0 ? (ticks - rawMinTicks) / tickFreqHz : ticks;

        long[] sortedLossIndices = report.LossGapAppendIndices.IsDefaultOrEmpty
            ? []
            : report.LossGapAppendIndices.OrderBy(static idx => idx).ToArray();

        var runs = ImmutableArray.CreateBuilder<SignalChartSegmentRun>();
        var currentRun = new List<SignalChartPoint>();
        var invalidMarkers = ImmutableArray.CreateBuilder<SignalChartPoint>();
        var gapMarkers = ImmutableArray.CreateBuilder<double>();
        int validCount = 0;
        long? prevAppendIndex = null;
        double? prevTimeCoord = null;
        string unit = inSegment.FirstOrDefault(static m => !string.IsNullOrWhiteSpace(m.Unit))?.Unit ?? selectedRow.Unit;

        foreach (ChartCandidateSample m in inSegment)
        {
            double timeCoord = ToTimeCoordinate(m.TimestampTicks);
            long? curAppend = m.AppendIndex;

            if (prevAppendIndex.HasValue && curAppend.HasValue && prevTimeCoord.HasValue)
            {
                bool hasGapBetween = sortedLossIndices.Any(g => g > prevAppendIndex.Value && g < curAppend.Value);
                if (hasGapBetween)
                {
                    if (currentRun.Count > 0)
                    {
                        runs.Add(new SignalChartSegmentRun([.. currentRun]));
                        currentRun.Clear();
                    }

                    gapMarkers.Add((prevTimeCoord.Value + timeCoord) / 2.0);
                }
            }

            if (m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true } fp)
            {
                double val = DiagnosticSensorCatalogBuilder.ToDouble(fp);
                string label = string.Create(CultureInfo.InvariantCulture,
                    $"Seg #{activeSegment} | {(tickFreqHz > 0 ? $"{timeCoord:0.###} s" : $"t={m.TimestampTicks}")} | {DiagnosticSensorCatalogBuilder.FormatFixedPoint(fp)} {unit} (append={curAppend?.ToString(CultureInfo.InvariantCulture) ?? "-"})");
                currentRun.Add(new SignalChartPoint(timeCoord, val, curAppend, m.TimestampTicks, label));
                validCount++;
            }
            else
            {
                if (currentRun.Count > 0)
                {
                    runs.Add(new SignalChartSegmentRun([.. currentRun]));
                    currentRun.Clear();
                }

                string label = string.Create(CultureInfo.InvariantCulture,
                    $"INVALID/MISSING at Seg #{activeSegment} | {(tickFreqHz > 0 ? $"{timeCoord:0.###} s" : $"t={m.TimestampTicks}")}: {m.FailureReason ?? m.Validity.ToString()}");
                invalidMarkers.Add(new SignalChartPoint(timeCoord, 0.0, curAppend, m.TimestampTicks, label));
            }

            prevAppendIndex = curAppend;
            prevTimeCoord = timeCoord;
        }

        if (currentRun.Count > 0)
        {
            runs.Add(new SignalChartSegmentRun([.. currentRun]));
        }

        if (validCount < 2)
        {
            string segNote = availableSegments.Length > 1
                ? $" (Clock segment #{activeSegment} of {availableSegments.Length} independent segments)"
                : string.Empty;
            string reason = validCount == 1
                ? $"Only 1 valid timestamped sample exists for '{selectedRow.DisplayName}' in segment #{activeSegment}{segNote} (value = {selectedRow.ValueDisplay} {unit}). At least 2 valid samples in one clock segment are needed to plot a series; never extrapolated."
                : $"Zero valid plottable samples exist for '{selectedRow.DisplayName}' in segment #{activeSegment}{segNote} ({invalidMarkers.Count} invalid/missing sample(s) recorded).";
            return new SignalChartProjection(
                selectedRow.SignalId,
                selectedRow.DisplayName,
                selectedRow.SourceEcu,
                selectedRow.ServiceId,
                activeSegment,
                availableSegments,
                timeAxisUnit,
                unit,
                runs.ToImmutable(),
                invalidMarkers.ToImmutable(),
                gapMarkers.ToImmutable(),
                0, 1, 0, 1,
                validCount,
                truncated,
                reason);
        }

        List<double> allTimes = runs.SelectMany(static r => r.Points).Select(static p => p.TimeCoordinate)
            .Concat(invalidMarkers.Select(static m => m.TimeCoordinate))
            .Concat(gapMarkers)
            .ToList();
        List<double> allValues = runs.SelectMany(static r => r.Points).Select(static p => p.Value).ToList();

        double minT = allTimes.Min();
        double maxT = allTimes.Max();
        if (Math.Abs(maxT - minT) < 1e-9)
        {
            maxT = minT + 1.0;
        }

        double minV = allValues.Min();
        double maxV = allValues.Max();
        if (Math.Abs(maxV - minV) < 1e-9)
        {
            minV -= 1.0;
            maxV += 1.0;
        }

        return new SignalChartProjection(
            selectedRow.SignalId,
            selectedRow.DisplayName,
            selectedRow.SourceEcu,
            selectedRow.ServiceId,
            activeSegment,
            availableSegments,
            timeAxisUnit,
            unit,
            runs.ToImmutable(),
            invalidMarkers.ToImmutable(),
            gapMarkers.ToImmutable(),
            minT,
            maxT,
            minV,
            maxV,
            validCount,
            truncated,
            EmptyReason: null);
    }

    private static List<ChartCandidateSample> GatherObdSamples(DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow selectedRow) =>
        report.DecodedMeasurements
            .Where(m =>
                string.Equals(m.SignalId, selectedRow.SignalId, StringComparison.Ordinal)
                && m.ServiceId == selectedRow.ServiceId
                && !string.IsNullOrWhiteSpace(m.SourceEcu)
                && string.Equals(m.SourceEcu.Trim(), selectedRow.SourceEcu, StringComparison.Ordinal)
                && m.EvidenceReference?.ClockSegmentId is not null
                && m.EvidenceReference?.TimestampTicks is not null)
            .Select(static m => new ChartCandidateSample(
                m.EvidenceReference!.ClockSegmentId!.Value,
                m.EvidenceReference.TimestampTicks!.Value,
                m.EvidenceReference.AppendIndex,
                m.Validity,
                m.Value,
                m.Unit,
                m.FailureReason))
            .ToList();

    private static List<ChartCandidateSample> GatherImportedSamples(DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow selectedRow)
    {
        if (report.ImportedMeasurements.IsDefaultOrEmpty)
        {
            return [];
        }

        return report.ImportedMeasurements
            .Where(m => DiagnosticSensorCatalogBuilder.MatchesImportedRow(m, selectedRow))
            .Select(static m => new ChartCandidateSample(
                m.ClockSegmentId,
                m.TimestampTicks,
                m.AppendIndex,
                m.Validity,
                m.Value,
                m.Unit,
                m.Validity == SampleValidity.Valid ? null : $"CSV sample reported as {m.Validity}"))
            .ToList();
    }

    private static SignalChartProjection Empty(
        string signalId,
        string displayName,
        string sourceEcu,
        byte serviceId,
        int? clockSeg,
        ImmutableArray<int> segments,
        string timeUnit,
        string valueUnit,
        string reason) =>
        new(
            signalId,
            displayName,
            sourceEcu,
            serviceId,
            clockSeg,
            segments,
            timeUnit,
            valueUnit,
            [],
            [],
            [],
            0, 1, 0, 1,
            0,
            false,
            reason);
}
