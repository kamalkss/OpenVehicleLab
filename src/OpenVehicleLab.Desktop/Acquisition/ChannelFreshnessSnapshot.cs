using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Immutable per-channel freshness, clock-segment, and quality snapshot for one <see cref="MeasurementChannelKey"/>.
/// Per-channel <see cref="Age"/> is computed strictly from monotonic host timestamps and is never refreshed by
/// observations arriving on other channels; an optional separate <see cref="GlobalStreamHeartbeatAge"/> is carried independently.
/// </summary>
public sealed record ChannelFreshnessSnapshot(
    MeasurementChannelKey Key,
    string DisplayName,
    string WireCommand,
    string ResponderEcu,
    bool IsSampled,
    bool IsStale,
    TimeSpan? Age,
    long? LastHostMonotonicTicks,
    long? LastSourceTicks,
    DateTimeOffset? LastHostReceiptUtc,
    int ClockSegmentId,
    bool HasClockDiscontinuity,
    int DiscontinuityCount,
    SampleValidity? LatestValidity,
    DiagnosticQueryOutcome? LatestQueryOutcome,
    ElmResponseStatus? LatestAdapterStatus,
    CapabilityAvailability? LatestAvailability,
    FixedPointValue? LatestValue,
    string? Unit,
    string? ErrorDetail,
    int ObservationCount,
    int RetainedSampleCount,
    TimeSpan? GlobalStreamHeartbeatAge,
    string ValueDisplayText,
    string AgeDisplayText,
    string QualityDisplayText)
{
    /// <summary>The lowest good value since the acquisition began, or null.</summary>
    public FixedPointValue? LowestValue { get; init; }

    /// <summary>The highest good value since the acquisition began, or null.</summary>
    public FixedPointValue? HighestValue { get; init; }

    /// <summary>Creates an explicit unsampled snapshot for a channel that has not yet received any observations.</summary>
    public static ChannelFreshnessSnapshot CreateUnsampled(
        MeasurementChannelKey key,
        string displayName,
        string wireCommand,
        bool isAcquisitionActive,
        TimeSpan? globalStreamHeartbeatAge = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(wireCommand);

        return new ChannelFreshnessSnapshot(
            Key: key,
            DisplayName: displayName,
            WireCommand: wireCommand,
            ResponderEcu: key.ResponderEcu,
            IsSampled: false,
            IsStale: false,
            Age: null,
            LastHostMonotonicTicks: null,
            LastSourceTicks: null,
            LastHostReceiptUtc: null,
            ClockSegmentId: 0,
            HasClockDiscontinuity: false,
            DiscontinuityCount: 0,
            LatestValidity: null,
            LatestQueryOutcome: null,
            LatestAdapterStatus: null,
            LatestAvailability: null,
            LatestValue: null,
            Unit: null,
            ErrorDetail: null,
            ObservationCount: 0,
            RetainedSampleCount: 0,
            GlobalStreamHeartbeatAge: globalStreamHeartbeatAge,
            ValueDisplayText: isAcquisitionActive ? "Waiting for reply..." : "Not sampled",
            AgeDisplayText: "Age: -",
            QualityDisplayText: $"Selected channel ({key.ResponderEcu}): not yet sampled in this acquisition.");
    }

    /// <summary>Formats a channel value string without ever coercing invalid, missing, or unsupported samples to numeric zero.</summary>
    public static string FormatValueSummary(
        SampleValidity validity,
        DiagnosticQueryOutcome outcome,
        ElmResponseStatus adapterStatus,
        CapabilityAvailability? availability,
        FixedPointValue? value,
        string? unit,
        bool isStale)
    {
        string prefix = isStale ? "STALE: " : string.Empty;

        if ((validity == SampleValidity.Valid || adapterStatus == ElmResponseStatus.PartialWithAdapterError)
            && value is { IsInitialized: true } fp)
        {
            string formatted = DiagnosticSensorCatalogBuilder.FormatFixedPoint(fp);
            string baseValue = string.IsNullOrWhiteSpace(unit)
                ? $"{prefix}{formatted}"
                : $"{prefix}{formatted} {unit}";
            return adapterStatus == ElmResponseStatus.PartialWithAdapterError
                ? $"{baseValue} (PartialWithAdapterError)"
                : baseValue;
        }

        if (availability == CapabilityAvailability.Unsupported || outcome == DiagnosticQueryOutcome.UnsupportedOperation)
        {
            return $"{prefix}(unsupported)";
        }

        if (validity == SampleValidity.Timeout || outcome == DiagnosticQueryOutcome.Timeout)
        {
            return $"{prefix}(timeout)";
        }

        if (validity == SampleValidity.Missing || outcome == DiagnosticQueryOutcome.NoResponse)
        {
            return $"{prefix}(no response)";
        }

        if (validity is SampleValidity.Invalid or SampleValidity.Error)
        {
            return $"{prefix}(invalid: {outcome} / {adapterStatus})";
        }

        return $"{prefix}{outcome} ({adapterStatus})";
    }

    /// <summary>
    /// Formats a normalized quality/status label covering <c>Ok</c>, <c>PartialWithAdapterError</c>,
    /// <c>Unsupported</c>, <c>Timeout</c>, and <c>Conflict</c>.
    /// </summary>
    public static string FormatQualityStatus(
        ElmResponseStatus adapterStatus,
        DiagnosticQueryOutcome outcome,
        CapabilityAvailability? availability,
        CapabilityEvidenceState? capabilityState = null)
    {
        if (capabilityState == CapabilityEvidenceState.Conflict)
        {
            return "Conflict";
        }

        if (adapterStatus == ElmResponseStatus.PartialWithAdapterError)
        {
            return "PartialWithAdapterError";
        }

        if (availability == CapabilityAvailability.Unsupported || outcome == DiagnosticQueryOutcome.UnsupportedOperation)
        {
            return "Unsupported";
        }

        if (adapterStatus == ElmResponseStatus.Timeout || outcome == DiagnosticQueryOutcome.Timeout)
        {
            return "Timeout";
        }

        if (adapterStatus == ElmResponseStatus.Ok && outcome == DiagnosticQueryOutcome.PositiveResponse)
        {
            return "Ok";
        }

        return adapterStatus.ToString();
    }

    /// <summary>Formats a per-channel monotonic age string with explicit <c>STALE</c> labeling when stale.</summary>
    public static string FormatAgeSummary(bool isSampled, TimeSpan? age, bool isStale)
    {
        if (!isSampled || age is not TimeSpan elapsed)
        {
            return "Age: -";
        }

        return isStale
            ? string.Create(CultureInfo.InvariantCulture, $"STALE ({elapsed.TotalSeconds:0.0} s)")
            : string.Create(CultureInfo.InvariantCulture, $"Age: {elapsed.TotalSeconds:0.0} s");
    }
}
