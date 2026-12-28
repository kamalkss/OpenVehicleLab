using System.Globalization;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Deterministic descriptive statistics for one diagnostic signal within a single ClockSegment.
/// Explicitly distinguishes unweighted sample mean from time-weighted mean and surfaces irregular sampling or gaps.
/// </summary>
public sealed record SignalSummaryStatistics(
    string SignalId,
    string DisplayName,
    string Unit,
    int? ClockSegmentId,
    int ValidCount,
    int MissingOrInvalidCount,
    double? Min,
    double? Max,
    double? SampleMean,
    double? Median,
    double? SampleStdDev,
    double? ObservedDurationSeconds,
    double? AverageRateOfChangePerSecond,
    bool IsIrregularlySampled,
    string SamplingNote)
{
    public static SignalSummaryStatistics Compute(
        DiagnosticInvestigationReport report,
        DiagnosticSensorCatalogRow row,
        int? requestedClockSegmentId = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(row);

        Dictionary<int, ClockSegment> clockLookup = DiagnosticSensorCatalogBuilder.BuildClockLookup(report);
        var rawPoints = new List<(int SegId, long Ticks, SampleValidity Validity, double? Value)>();

        if (row.ServiceId == 0xFE)
        {
            foreach (ImportedMeasurementObservation imp in report.ImportedMeasurements)
            {
                if (!string.Equals(imp.SignalId, row.SignalId, StringComparison.Ordinal))
                {
                    continue;
                }

                double? val = imp.Validity == SampleValidity.Valid && imp.Value is { IsInitialized: true } fp
                    ? DiagnosticSensorCatalogBuilder.ToDouble(fp)
                    : null;
                rawPoints.Add((imp.ClockSegmentId, imp.TimestampTicks, imp.Validity, val));
            }
        }
        else
        {
            foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
            {
                if (!string.Equals(m.SignalId, row.SignalId, StringComparison.Ordinal)
                    || m.ServiceId != row.ServiceId
                    || m.FrameNumber != row.FrameNumber)
                {
                    continue;
                }

                if (!row.IsAnonymousEcu && !string.Equals(m.SourceEcu?.Trim() ?? string.Empty, row.SourceEcu, StringComparison.Ordinal))
                {
                    continue;
                }

                if (row.IsAnonymousEcu && !string.IsNullOrWhiteSpace(m.SourceEcu))
                {
                    continue;
                }

                if (m.EvidenceReference?.ClockSegmentId is not int segId || m.EvidenceReference.TimestampTicks is not long ticks)
                {
                    continue;
                }

                double? val = m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true } fp
                    ? DiagnosticSensorCatalogBuilder.ToDouble(fp)
                    : null;
                rawPoints.Add((segId, ticks, m.Validity, val));
            }
        }

        if (rawPoints.Count == 0)
        {
            return Empty(row.SignalId, row.DisplayName, row.Unit, null, "No observations recorded for signal.");
        }

        int targetSeg = requestedClockSegmentId.HasValue && rawPoints.Any(p => p.SegId == requestedClockSegmentId.Value)
            ? requestedClockSegmentId.Value
            : rawPoints
                .GroupBy(static p => p.SegId)
                .OrderByDescending(g => g.Count(static x => x.Validity == SampleValidity.Valid))
                .ThenBy(static g => g.Key)
                .First()
                .Key;

        clockLookup.TryGetValue(targetSeg, out ClockSegment? segInfo);
        bool hasReliableTime = segInfo is not null
            && segInfo.TickFrequencyHz > 0
            && !string.Equals(segInfo.ClockKind, "import-no-time", StringComparison.Ordinal);
        double freq = hasReliableTime ? (double)segInfo!.TickFrequencyHz : 1.0;

        (double RelativeSeconds, double? Value, SampleValidity Validity)[] segSamples = rawPoints
            .Where(p => p.SegId == targetSeg)
            .Select(p => (p.Ticks / freq, p.Value, p.Validity))
            .ToArray();

        return ComputeFromSeries(segSamples, row.SignalId, row.DisplayName, row.Unit, hasReliableTime, targetSeg);
    }

    public static SignalSummaryStatistics ComputeFromSeries(
        ReadOnlySpan<(double RelativeSeconds, double? Value, SampleValidity Validity)> samples,
        string signalId,
        string displayName,
        string unit,
        bool hasReliableTime,
        int clockSegmentId)
    {
        if (samples.IsEmpty)
        {
            return Empty(signalId, displayName, unit, clockSegmentId, "No samples inside selected clock segment.");
        }

        var validValues = new List<double>(samples.Length);
        var validTimes = new List<double>(samples.Length);
        int missingOrInvalid = 0;

        for (int i = 0; i < samples.Length; i++)
        {
            if (samples[i].Validity == SampleValidity.Valid && samples[i].Value is double v && !double.IsNaN(v) && !double.IsInfinity(v))
            {
                validValues.Add(v);
                validTimes.Add(samples[i].RelativeSeconds);
            }
            else
            {
                missingOrInvalid++;
            }
        }

        if (validValues.Count == 0)
        {
            return new SignalSummaryStatistics(
                signalId,
                displayName,
                unit,
                clockSegmentId,
                ValidCount: 0,
                MissingOrInvalidCount: missingOrInvalid,
                Min: null,
                Max: null,
                SampleMean: null,
                Median: null,
                SampleStdDev: null,
                ObservedDurationSeconds: null,
                AverageRateOfChangePerSecond: null,
                IsIrregularlySampled: false,
                $"Zero valid samples ({missingOrInvalid} missing/invalid).");
        }

        double[] sorted = validValues.ToArray();
        Array.Sort(sorted);
        double min = sorted[0];
        double max = sorted[^1];
        double mean = validValues.Sum() / validValues.Count;
        double median = (sorted.Length & 1) == 1
            ? sorted[sorted.Length / 2]
            : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) * 0.5;

        double? stdDev = null;
        if (validValues.Count >= 2)
        {
            double sumSq = 0.0;
            for (int i = 0; i < validValues.Count; i++)
            {
                double diff = validValues[i] - mean;
                sumSq += diff * diff;
            }

            stdDev = Math.Sqrt(sumSq / (validValues.Count - 1));
        }

        bool isIrregular = false;
        double? duration = null;
        double? ratePerSec = null;
        if (hasReliableTime && validTimes.Count >= 2)
        {
            double rawDuration = validTimes[^1] - validTimes[0];
            if (rawDuration > 1e-9)
            {
                duration = rawDuration;
                ratePerSec = (validValues[^1] - validValues[0]) / rawDuration;
            }

            if (validTimes.Count >= 3)
            {
                var dts = new List<double>(validTimes.Count - 1);
                for (int i = 1; i < validTimes.Count; i++)
                {
                    double dt = validTimes[i] - validTimes[i - 1];
                    if (dt >= 0)
                    {
                        dts.Add(dt);
                    }
                }

                if (dts.Count >= 2)
                {
                    dts.Sort();
                    double medDt = dts[dts.Count / 2];
                    double minDt = dts[0];
                    double maxDt = dts[^1];
                    if (medDt > 1e-9 && (maxDt - minDt) > 0.15 * medDt)
                    {
                        isIrregular = true;
                    }
                    else if (medDt <= 1e-9 && maxDt > 1e-6)
                    {
                        isIrregular = true;
                    }
                }
            }
        }

        string note = !hasReliableTime
            ? "Timestamps absent (import-no-time); SampleMean is unweighted across rows and duration/rate are omitted."
            : isIrregular
                ? "Irregular sampling intervals detected; SampleMean is unweighted across observations (not time-weighted)."
                : "SampleMean is unweighted across valid observations in the selected clock segment.";

        return new SignalSummaryStatistics(
            signalId,
            displayName,
            unit,
            clockSegmentId,
            validValues.Count,
            missingOrInvalid,
            min,
            max,
            mean,
            median,
            stdDev,
            duration,
            ratePerSec,
            isIrregular,
            note);
    }

    private static SignalSummaryStatistics Empty(string signalId, string displayName, string unit, int? segId, string note) =>
        new(signalId, displayName, unit, segId, 0, 0, null, null, null, null, null, null, null, false, note);
}
