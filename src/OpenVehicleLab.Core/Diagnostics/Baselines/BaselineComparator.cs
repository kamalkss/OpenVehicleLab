using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>
/// Compares one recording with at least three recordings that the user marked as healthy (CAR-60). They must be from the same
/// car, origin, adapter kind and software, with no repair in between. Only readings of the same ECU and operating regime meet.
/// </summary>
public static class BaselineComparator
{
    public const int MinBaselineSessions = 3;

    /// <summary>Readings needed in one recording with the engine running. Before a cold start one is enough, because there is little time.</summary>
    public const int MinSamplesPerSession = 3;

    /// <summary>Goes with every comparison, and any screen that shows one must show it too.</summary>
    public const string ChronicFaultDisclosure = "A fault present in every baseline session will appear normal.";

    private static readonly ImmutableArray<string> BaseLimitations =
    [
        ChronicFaultDisclosure,
        "Outside the usual band is a difference, not proof of a fault. With only a few recordings the band is narrow.",
        "Weather, fuel and small electrical loads are not matched.",
    ];

    private static readonly HashSet<string> Counters = new(StringComparer.Ordinal)
    {
        "obd.engine_run_time", "obd.distance_with_mil_on", "obd.warmups_since_codes_cleared", "obd.distance_since_codes_cleared",
        "obd.time_run_with_mil_on", "obd.time_since_codes_cleared", "obd.odometer",
    };

    /// <param name="target">The recording to judge.</param>
    /// <param name="candidates">Recordings that may form the baseline. Unsuitable ones are left out and named.</param>
    /// <param name="history">Local vehicle history. Only repairs and maintenance of this car are used.</param>
    public static BaselineComparisonResult Compare(
        BaselineSessionSnapshot target,
        ImmutableArray<BaselineSessionSnapshot> candidates,
        ImmutableArray<VehicleHistoryEntry> history = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        var selection = new BaselineSelection(target, candidates.IsDefault ? [] : candidates, history);
        if (selection.Status != BaselineStatus.Ready)
        {
            return new(selection.Status, selection.Reason, target.SessionId, [.. selection.Sessions.Select(static s => s.SessionId)], selection.Excluded, [], [], BaseLimitations);
        }

        var now = new RegimeReadings(target);
        RegimeReadings[] healthy = [.. selection.Sessions.Select(static s => new RegimeReadings(s))];
        SignalDriftResult[] comparisons = [.. now.Samples
            .OrderBy(static p => p.Key.Ecu, StringComparer.Ordinal).ThenBy(static p => p.Key.SignalId, StringComparer.Ordinal)
            .ThenBy(static p => p.Key.Subject, StringComparer.Ordinal).ThenBy(static p => p.Key.Regime)
            .Select(p => CompareOne(p.Key, p.Value, healthy))];

        var limitations = BaseLimitations.ToList();
        if (target.Report.IsPartialAnalysis)
        {
            limitations.Add("The recording being judged was analysed only in part.");
        }

        if (!selection.IsCalibrationKnown)
        {
            limitations.Add("No recording has the car's software calibration, so a software change would not be noticed.");
        }

        if (now.IsStandstillAssumed || healthy.Any(static h => h.IsStandstillAssumed))
        {
            limitations.Add("The vehicle speed was not read in every recording. Standing still was assumed from 10 s of steady engine speed.");
        }

        return new(BaselineStatus.Ready, selection.Reason, target.SessionId, [.. selection.Sessions.Select(static s => s.SessionId)], selection.Excluded,
            [.. comparisons], [.. Notes(now, healthy)], [.. limitations]);
    }

    private static SignalDriftResult CompareOne(RegimeKey key, List<RegimeSample> samples, RegimeReadings[] healthy)
    {
        RegimeSample[] sorted = [.. samples.OrderBy(static s => s.Value)];
        var target = new RegimeSummary(sorted.Length, BaselineStatistics.Median(sorted.Select(static s => s.Value)), sorted[0].Value, sorted[^1].Value);
        var result = new SignalDriftResult(
            key.Ecu, key.SignalId, key.Subject.Length == 0 ? null : key.Subject, key.Unit, key.Regime, DriftAssessment.NotComparable, target,
            Baseline: null, SignedDeltaFromMedian: null, NormalizedDeviation: null, DeviationScale: null, HasReadingOutsideObservedRange: false, Reason: "",
            [.. new[] { sorted[0], sorted[sorted.Length / 2], sorted[^1] }.SelectMany(static s => s.Evidence).Distinct()],
            key.Regime == OperatingRegime.LoadedElectrical
                ? BaseLimitations.Add("Engine speed, coolant temperature and vehicle speed are not matched for recordings with electrical load.")
                : BaseLimitations);

        int needed = key.Regime == OperatingRegime.ColdSoak ? 1 : MinSamplesPerSession;
        if (sorted.Length < needed)
        {
            return result with { Reason = $"{Number(sorted.Length)} readings; {Number(needed)} needed." };
        }

        int withRegime = healthy.Count(h => h.Has(key.Regime));
        if (withRegime < MinBaselineSessions)
        {
            return result with { Reason = $"No matching baseline regime in >= {Number(MinBaselineSessions)} healthy sessions ({Number(withRegime)} have it)." };
        }

        decimal[][] sessions = [.. healthy.Select(h => h.Samples.TryGetValue(key, out List<RegimeSample>? found) ? found : [])
            .Where(found => found.Count >= needed).Select(static found => found.Select(static s => s.Value).ToArray())];
        if (sessions.Length < MinBaselineSessions)
        {
            return result with { Reason = $"Only {Number(sessions.Length)} healthy sessions have enough readings of this value in this regime; {Number(MinBaselineSessions)} needed." };
        }

        BaselineEnvelope envelope = BaselineStatistics.Envelope(sessions);
        decimal delta = target.Median - envelope.Median;
        (decimal scale, string? scaleName) = envelope.Mad > 0m ? (envelope.Mad, "MAD") : envelope.Iqr > 0m ? (envelope.Iqr, "IQR") : (0m, null);
        result = result with
        {
            Baseline = envelope,
            SignedDeltaFromMedian = delta,
            NormalizedDeviation = scaleName is null ? null : Math.Round(delta / scale, 4, MidpointRounding.ToEven),
            DeviationScale = scaleName,
            HasReadingOutsideObservedRange = target.Lowest < envelope.ObservedMin || target.Highest > envelope.ObservedMax,
        };
        if (WhyNotJudged(key) is { } why)
        {
            return result with { Reason = why };
        }

        // When all recordings agree exactly there is no spread to measure with, so only a value never seen before counts.
        (decimal low, decimal high) = scaleName is null ? (envelope.ObservedMin, envelope.ObservedMax) : (envelope.P5, envelope.P95);
        bool outside = target.Median < low || target.Median > high;
        return result with
        {
            Assessment = outside ? DriftAssessment.OutsideBaselineBand : DriftAssessment.WithinBaseline,
            Reason = $"The median is {Number(target.Median)} {key.Unit}. The usual band is {Number(low)} to {Number(high)} {key.Unit} in {Number(sessions.Length)} healthy recordings.",
        };
    }

    /// <summary>Values that change between healthy recordings for reasons that have nothing to do with the car's condition.</summary>
    private static string? WhyNotJudged(RegimeKey key) =>
        Counters.Contains(key.SignalId) ? "Not judged: this value counts up while the car is used."
        : key.SignalId == "obd.fuel_tank_level" ? "Not judged: this value follows the fuel in the tank."
        : key.SignalId is DerivedSignalCatalog.IntakeAir or DerivedSignalCatalog.Barometer or "obd.ambient_air_temp"
            || (key.Regime == OperatingRegime.ColdSoak && (key.Unit == "degC" || key.SignalId == DerivedSignalCatalog.ManifoldPressure))
            ? "Not judged: this value follows the weather."
        : null;

    private static IEnumerable<string> Notes(RegimeReadings now, RegimeReadings[] healthy)
    {
        if (now.UnnamedReadings > 0)
        {
            yield return $"{Number(now.UnnamedReadings)} readings have no ECU name and were not used.";
        }

        foreach ((string ecu, string[] ids) in now.Unplaced())
        {
            yield return $"{ecu}: no reading of {string.Join(", ", ids)} fits a known regime. Engine speed, coolant temperature and vehicle speed must come from the same ECU within 2 s.";
        }

        IEnumerable<RegimeKey> lost = healthy.SelectMany(static h => h.Samples.Keys).GroupBy(static k => k)
            .Where(g => g.Count() >= MinBaselineSessions && now.Has(g.Key.Regime) && !now.Samples.ContainsKey(g.Key)).Select(static g => g.Key)
            .OrderBy(static k => k.Ecu, StringComparer.Ordinal).ThenBy(static k => k.SignalId, StringComparer.Ordinal)
            .ThenBy(static k => k.Subject, StringComparer.Ordinal).ThenBy(static k => k.Regime);
        foreach (RegimeKey key in lost)
        {
            yield return $"{key.Ecu}: {key.SignalId}{(key.Subject.Length == 0 ? "" : $" ({key.Subject})")} is in the healthy recordings in {key.Regime}, but not in this one.";
        }
    }

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
