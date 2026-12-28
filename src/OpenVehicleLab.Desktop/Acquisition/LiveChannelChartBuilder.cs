using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Builds a <see cref="SignalChartProjection"/> strictly for a single <see cref="MeasurementChannelKey"/> from
/// <see cref="ChannelFreshnessTracker"/>. Splits polyline runs cleanly across invalid, missing, unsupported,
/// and clock-discontinuity boundaries without ever interpolating across gaps or merging distinct ECUs.
/// </summary>
public static class LiveChannelChartBuilder
{
    private const double DiscontinuityGapSeconds = 0.1;

    /// <summary>Builds a live rolling <see cref="SignalChartProjection"/> for one <paramref name="channelKey"/>.</summary>
    public static SignalChartProjection Build(
        ChannelFreshnessTracker tracker,
        MeasurementChannelKey? channelKey,
        string? displayName = null,
        long sourceTickFrequencyHz = 1_000_000L)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceTickFrequencyHz);

        if (channelKey is null)
        {
            return Empty(
                "unknown",
                "No Channel Selected",
                "-",
                0x01,
                null,
                [],
                "s (elapsed)",
                "-",
                "No channel selected; select a sensor channel or adjust the search filter.");
        }

        string effectiveDisplayName = string.IsNullOrWhiteSpace(displayName)
            ? channelKey.SignalId
            : displayName.Trim();
        byte serviceId = channelKey.Service ?? 0x01;

        if (serviceId == 0x02)
        {
            return Empty(
                channelKey.SignalId,
                effectiveDisplayName,
                channelKey.ResponderEcu,
                serviceId,
                null,
                [],
                "s (elapsed)",
                "-",
                "Freeze-frame snapshot observations are point-in-time records and are not plotted as a continuous live series.");
        }

        ChannelFreshnessSnapshot? snapshot = tracker.GetChannelSnapshot(channelKey);
        ImmutableArray<(ElmAcquisitionObservation Observation, int ClockSegmentId, bool IsClockDiscontinuity)> samples =
            tracker.GetBufferedSamples(channelKey);

        if (snapshot is null || !snapshot.IsSampled || samples.IsEmpty)
        {
            return Empty(
                channelKey.SignalId,
                effectiveDisplayName,
                channelKey.ResponderEcu,
                serviceId,
                null,
                [],
                "s (elapsed)",
                "-",
                $"No observations recorded yet for '{effectiveDisplayName}' ({channelKey.ResponderEcu}).");
        }

        effectiveDisplayName = string.IsNullOrWhiteSpace(displayName)
            ? snapshot.DisplayName
            : displayName.Trim();

        string unit = samples
            .Select(static s => s.Observation.Measurement?.Unit)
            .FirstOrDefault(static u => !string.IsNullOrWhiteSpace(u)) ?? "-";

        ImmutableArray<int> availableSegments = samples
            .Select(static s => s.ClockSegmentId)
            .Distinct()
            .OrderBy(static id => id)
            .ToImmutableArray();

        int latestSegmentId = availableSegments[^1];
        string timeAxisUnit = snapshot.HasClockDiscontinuity
            ? "s (elapsed; clock discontinuity split)"
            : "s (elapsed)";

        var runs = ImmutableArray.CreateBuilder<SignalChartSegmentRun>();
        var currentRun = new List<SignalChartPoint>();
        var invalidMarkers = ImmutableArray.CreateBuilder<SignalChartPoint>();
        var gapMarkers = ImmutableArray.CreateBuilder<double>();

        int validCount = 0;
        int? activeSegmentId = null;
        double segmentBaseOffset = 0.0;
        long segmentOriginTicks = 0L;
        double lastPlottedTime = 0.0;
        bool hasPreviousSample = false;

        foreach ((ElmAcquisitionObservation obs, int segId, bool isDiscontinuity) in samples)
        {
            if (!hasPreviousSample)
            {
                activeSegmentId = segId;
                segmentOriginTicks = obs.RelativeTimestampTicks < 0 ? obs.RelativeTimestampTicks : 0L;
                segmentBaseOffset = 0.0;
            }
            else if (isDiscontinuity || segId != activeSegmentId)
            {
                if (currentRun.Count > 0)
                {
                    runs.Add(new SignalChartSegmentRun([.. currentRun]));
                    currentRun.Clear();
                }

                gapMarkers.Add(lastPlottedTime + (DiscontinuityGapSeconds * 0.5));
                activeSegmentId = segId;
                segmentBaseOffset = lastPlottedTime + DiscontinuityGapSeconds;
                segmentOriginTicks = obs.RelativeTimestampTicks;
            }

            double relativeSeconds = Math.Max(0.0, (obs.RelativeTimestampTicks - segmentOriginTicks) / (double)sourceTickFrequencyHz);
            double timeCoord = segmentBaseOffset + relativeSeconds;
            if (hasPreviousSample && timeCoord < lastPlottedTime)
            {
                timeCoord = lastPlottedTime;
            }

            if (IsValidNumericSample(obs, out FixedPointValue fp))
            {
                double val = DiagnosticSensorCatalogBuilder.ToDouble(fp);
                string formattedVal = DiagnosticSensorCatalogBuilder.FormatFixedPoint(fp);
                string label = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Seg #{segId} | {channelKey.ResponderEcu} | {timeCoord:0.###} s | {formattedVal} {unit}");
                currentRun.Add(new SignalChartPoint(timeCoord, val, AppendIndex: null, obs.RelativeTimestampTicks, label));
                validCount++;
            }
            else
            {
                if (currentRun.Count > 0)
                {
                    runs.Add(new SignalChartSegmentRun([.. currentRun]));
                    currentRun.Clear();
                }

                string reason = obs.ErrorDetail
                    ?? obs.Measurement?.FailureReason
                    ?? $"{obs.QueryOutcome} ({obs.AdapterStatus})";
                string label = string.Create(
                    CultureInfo.InvariantCulture,
                    $"INVALID/MISSING at Seg #{segId} | {channelKey.ResponderEcu} | {timeCoord:0.###} s: {reason}");
                invalidMarkers.Add(new SignalChartPoint(timeCoord, 0.0, AppendIndex: null, obs.RelativeTimestampTicks, label));
            }

            lastPlottedTime = timeCoord;
            hasPreviousSample = true;
        }

        if (currentRun.Count > 0)
        {
            runs.Add(new SignalChartSegmentRun([.. currentRun]));
        }

        bool wasTruncated = snapshot.ObservationCount > snapshot.RetainedSampleCount;

        if (validCount < 2)
        {
            string reason = validCount == 1
                ? $"Only 1 valid timestamped sample exists for '{effectiveDisplayName}' ({channelKey.ResponderEcu}); at least 2 valid samples are needed to plot a series without extrapolation."
                : $"Zero valid plottable samples exist for '{effectiveDisplayName}' ({channelKey.ResponderEcu}; {invalidMarkers.Count} missing/invalid/unsupported observation(s)).";

            return new SignalChartProjection(
                channelKey.SignalId,
                effectiveDisplayName,
                channelKey.ResponderEcu,
                serviceId,
                latestSegmentId,
                availableSegments,
                timeAxisUnit,
                unit,
                runs.ToImmutable(),
                invalidMarkers.ToImmutable(),
                gapMarkers.ToImmutable(),
                0.0,
                1.0,
                0.0,
                1.0,
                validCount,
                wasTruncated,
                reason);
        }

        double minT = double.MaxValue;
        double maxT = double.MinValue;
        double minV = double.MaxValue;
        double maxV = double.MinValue;

        foreach (SignalChartSegmentRun run in runs)
        {
            foreach (SignalChartPoint pt in run.Points)
            {
                minT = Math.Min(minT, pt.TimeCoordinate);
                maxT = Math.Max(maxT, pt.TimeCoordinate);
                minV = Math.Min(minV, pt.Value);
                maxV = Math.Max(maxV, pt.Value);
            }
        }

        foreach (SignalChartPoint marker in invalidMarkers)
        {
            minT = Math.Min(minT, marker.TimeCoordinate);
            maxT = Math.Max(maxT, marker.TimeCoordinate);
        }

        foreach (double gap in gapMarkers)
        {
            minT = Math.Min(minT, gap);
            maxT = Math.Max(maxT, gap);
        }

        if (Math.Abs(maxT - minT) < 1e-9)
        {
            maxT = minT + 1.0;
        }

        if (Math.Abs(maxV - minV) < 1e-9)
        {
            minV -= 1.0;
            maxV += 1.0;
        }

        return new SignalChartProjection(
            channelKey.SignalId,
            effectiveDisplayName,
            channelKey.ResponderEcu,
            serviceId,
            latestSegmentId,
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
            wasTruncated,
            EmptyReason: null);
    }

    private static bool IsValidNumericSample(ElmAcquisitionObservation obs, out FixedPointValue fp)
    {
        if (obs.AdapterStatus == ElmResponseStatus.Ok
            && obs.QueryOutcome == DiagnosticQueryOutcome.PositiveResponse
            && obs.Measurement is { Validity: SampleValidity.Valid, Value: { IsInitialized: true } val })
        {
            fp = val;
            return true;
        }

        fp = default;
        return false;
    }

    private static SignalChartProjection Empty(
        string signalId,
        string displayName,
        string sourceEcu,
        byte serviceId,
        int? clockSegmentId,
        ImmutableArray<int> availableSegments,
        string timeAxisUnit,
        string valueUnit,
        string emptyReason) =>
        new(
            signalId,
            displayName,
            sourceEcu,
            serviceId,
            clockSegmentId,
            availableSegments,
            timeAxisUnit,
            valueUnit,
            [],
            [],
            [],
            0.0,
            1.0,
            0.0,
            1.0,
            0,
            false,
            emptyReason);
}
