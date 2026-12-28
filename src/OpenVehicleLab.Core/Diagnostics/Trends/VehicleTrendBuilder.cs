using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>
/// Puts the recordings of one car side by side over time. It never mixes cars, car labels or synthetic with real data, and
/// a value that a recording did not read is left out. It gives numbers and repair days, and no verdict on the car.
/// </summary>
public static class VehicleTrendBuilder
{
    private const string VehicleSpeed = "obd.vehicle_speed";
    private const byte CountUnit = 0x24;
    private const byte ThisOrLastDrive = 0x0C;
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CoolantSkew = TimeSpan.FromSeconds(30);

    private static readonly (TrendMetricKind Kind, string Title, string Unit, string Note)[] Metrics =
    [
        (TrendMetricKind.CylinderMisfireTotal, "Misfires, all cylinders that were read", "count",
            "Sum of the counts of this or the last drive (Mode 06, test 0C). Recordings may not have read the same cylinders."),
        (TrendMetricKind.CylinderMisfirePeak, "Misfires per cylinder", "count",
            "Highest count of this or the last drive that each recording read (Mode 06, test 0C)."),
        (TrendMetricKind.CatalystMarginPercent, "Catalyst self-test margin", "%",
            "Tightest distance of a catalyst test to the car's own limit, as a share of that limit. Negative is outside."),
        (TrendMetricKind.FuelTrimBank1Median, "Long-term fuel trim, bank 1", "%", "Median at warm idle: 400 to 1000 rpm, coolant 70 degC or more."),
        (TrendMetricKind.FuelTrimBank2Median, "Long-term fuel trim, bank 2", "%", "Median at warm idle: 400 to 1000 rpm, coolant 70 degC or more."),
        (TrendMetricKind.BatteryVoltageMin, "Lowest voltage", "V",
            "Lowest reading of each recording. Adapter and module voltage are measured in different places and stay apart."),
        (TrendMetricKind.CoolantWarmupRate, "Coolant warm-up rate", "degC/min",
            "Comparable only between recordings that started with a cold engine."),
    ];

    /// <param name="garageSlotId">The label of the car. Null takes only recordings without a label.</param>
    /// <param name="origin">Synthetic or Physical. Recordings of any other origin are not put on a trend.</param>
    public static VehicleTrendReport Build(
        ImmutableArray<BaselineSessionSnapshot> sessions,
        ImmutableArray<VehicleHistoryEntry> history,
        string vehicleProfileId,
        string? garageSlotId,
        EvidenceOrigin origin)
    {
        string? slot = Label(garageSlotId);
        var notes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Left(string why) => notes[why] = notes.GetValueOrDefault(why) + 1;

        var used = new List<BaselineSessionSnapshot>();
        foreach (BaselineSessionSnapshot session in (sessions.IsDefault ? [] : sessions)
            .OrderBy(static s => s.RecordedUtc).ThenBy(static s => s.SessionId, StringComparer.Ordinal))
        {
            string? why = string.IsNullOrWhiteSpace(vehicleProfileId) || !Same(session.VehicleKey, vehicleProfileId) ? "of another car"
                : origin is not (EvidenceOrigin.Synthetic or EvidenceOrigin.Physical) || session.EvidenceOrigin != origin ? "of another kind of data"
                : !string.Equals(Label(session.GarageSlotId), slot, StringComparison.OrdinalIgnoreCase)
                    ? Label(session.GarageSlotId) is null ? "without a car label" : "with another car label"
                : session.RecordedUtc == default ? "without a recording time"
                : used.Any(u => Same(u.SessionId, session.SessionId) || Same(u.Report.EvidenceDigest, session.Report.EvidenceDigest)) ? "that are a second copy"
                : null;
            if (why is null)
            {
                used.Add(session);
            }
            else
            {
                Left(why);
            }
        }

        var points = new List<TrendPoint>();
        foreach (BaselineSessionSnapshot session in used)
        {
            void Add(TrendMetricKind metric, decimal value, string subLabel = "") => points.Add(new TrendPoint(
                session.SessionId, session.RecordedUtc, metric, value, Metrics.First(m => m.Kind == metric).Unit, subLabel,
                session.Report.IsPartialAnalysis));
            AddMisfires(session.Report, Add);
            AddCatalystMargin(session.Report, Add);
            AddFuelTrim(session.Report, Add);
            AddVoltage(session.Report, Add);
            AddWarmupRate(session.Report, Add);
        }

        ImmutableArray<TrendSeries> series = Metrics.Select(metric =>
        {
            ImmutableArray<TrendPoint> own = points.Where(p => p.Metric == metric.Kind).ToImmutableArray();
            int missing = used.Count - own.Select(static p => p.SessionId).Distinct(StringComparer.Ordinal).Count();
            string note = missing == 0 ? metric.Note : string.Create(CultureInfo.InvariantCulture,
                $"{metric.Note} Not read in {missing} of {used.Count} recordings; they are left out.");
            return new TrendSeries(metric.Kind, metric.Title, metric.Unit, own, missing, note);
        }).ToImmutableArray();

        var markers = new List<TrendRepairMarker>();
        int undated = 0;
        foreach (VehicleHistoryEntry entry in history.IsDefault ? [] : history)
        {
            if (entry.EntryKind is not (VehicleHistoryEntryKind.RepairEvent or VehicleHistoryEntryKind.MaintenanceEvent)
                || !Same(entry.VehicleProfileId, vehicleProfileId)
                || (Label(entry.GarageSlotId) is { } own && !Same(own, slot)))
            {
                continue;
            }

            if (DateOnly.TryParseExact(entry.UserEventDate?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
            {
                markers.Add(new TrendRepairMarker(new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), entry.Title, entry.EntryKind));
            }
            else
            {
                undated++;
            }
        }

        var said = notes.Select(static n => string.Create(CultureInfo.InvariantCulture, $"{n.Value} recordings {n.Key} left out")).ToList();
        if (undated > 0)
        {
            said.Add(string.Create(CultureInfo.InvariantCulture, $"{undated} repair or maintenance without a readable date not marked"));
        }

        return new VehicleTrendReport(vehicleProfileId, slot, origin, used.Count, series,
            markers.OrderBy(static m => m.DateUtc).ToImmutableArray(), string.Join("; ", said));
    }

    private static string? Label(string? slot) => string.IsNullOrWhiteSpace(slot) ? null : slot.Trim();

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The module name is said only when more than one module gave the value.</summary>
    private static string Named(string what, string? ecu, bool several) => !several ? what
        : what.Length == 0 ? ecu ?? "unknown module" : $"{what}, {ecu ?? "unknown module"}";

    private static void AddMisfires(DiagnosticInvestigationReport report, Action<TrendMetricKind, decimal, string> add)
    {
        var peaks = (report.MonitorTestResults.IsDefault ? [] : report.MonitorTestResults)
            .Where(static r => r is { MonitorId: >= 0xA2 and <= 0xAD, TestId: ThisOrLastDrive, UnitAndScalingId: CountUnit }
                && !ObdSelfTestText.HasNotRun(r))
            .GroupBy(static r => (r.SourceEcu, Cylinder: r.MonitorId - 0xA1))
            .Select(static g => (g.Key.SourceEcu, g.Key.Cylinder, Count: g.Max(static r => (int)r.RawTestValue)))
            .OrderBy(static p => p.SourceEcu, StringComparer.Ordinal).ThenBy(static p => p.Cylinder)
            .ToList();
        bool several = peaks.Select(static p => p.SourceEcu).Distinct(StringComparer.Ordinal).Count() > 1;
        foreach (var peak in peaks)
        {
            add(TrendMetricKind.CylinderMisfirePeak, peak.Count,
                Named(string.Create(CultureInfo.InvariantCulture, $"Cyl {peak.Cylinder}"), peak.SourceEcu, several));
        }

        foreach (var module in peaks.GroupBy(static p => p.SourceEcu))
        {
            add(TrendMetricKind.CylinderMisfireTotal, module.Sum(static p => p.Count), Named("", module.Key, several));
        }
    }

    private static void AddCatalystMargin(DiagnosticInvestigationReport report, Action<TrendMetricKind, decimal, string> add)
    {
        var margins = (report.MonitorTestResults.IsDefault ? [] : report.MonitorTestResults)
            .Where(static r => r.MonitorId is 0x21 or 0x22)
            .Select(static r => (r.SourceEcu, Bank: r.MonitorId - 0x20, Share: ObdSelfTestText.MarginShare(r)))
            .Where(static m => m.Share.HasValue)
            .GroupBy(static m => (m.SourceEcu, m.Bank))
            .OrderBy(static g => g.Key.Bank).ThenBy(static g => g.Key.SourceEcu, StringComparer.Ordinal)
            .ToList();
        bool several = margins.Select(static g => g.Key.SourceEcu).Distinct(StringComparer.Ordinal).Count() > 1;
        foreach (var bank in margins)
        {
            add(TrendMetricKind.CatalystMarginPercent, Math.Round(bank.Min(static m => m.Share!.Value) * 100m, 2),
                Named(string.Create(CultureInfo.InvariantCulture, $"Bank {bank.Key.Bank}"), bank.Key.SourceEcu, several));
        }
    }

    private static void AddFuelTrim(DiagnosticInvestigationReport report, Action<TrendMetricKind, decimal, string> add)
    {
        var scopes = new DerivedSignalInputs(report, default).Scopes;
        foreach ((TrendMetricKind metric, string signal) in new[]
        {
            (TrendMetricKind.FuelTrimBank1Median, "obd.long_term_fuel_trim_bank1"),
            (TrendMetricKind.FuelTrimBank2Median, "obd.long_term_fuel_trim_bank2"),
        })
        {
            var modules = scopes
                .SelectMany(s => s.Get(signal).Where(r => IsWarmIdle(s, r.Ticks)).Select(r => (s.Ecu, r.Value)))
                .GroupBy(static r => r.Ecu, StringComparer.Ordinal)
                .ToList();
            foreach (var module in modules)
            {
                add(metric, Median(module.Select(static r => r.Value)), Named("", module.Key, modules.Count > 1));
            }
        }
    }

    private static bool IsWarmIdle(DerivedSignalScope scope, long ticks) =>
        scope.Nearest(DerivedSignalCatalog.EngineSpeed, ticks, Skew) is { } rpm
        && rpm.Value >= DerivedSignalCatalog.RunningRpm && rpm.Value <= DerivedSignalCatalog.IdleTopRpm
        && scope.Nearest(DerivedSignalCatalog.Coolant, ticks, CoolantSkew) is { } coolant
        && coolant.Value >= DerivedSignalCatalog.WarmCoolantDegC
        && scope.Nearest(VehicleSpeed, ticks, Skew) is not { Value: > 0 };

    private static void AddVoltage(DiagnosticInvestigationReport report, Action<TrendMetricKind, decimal, string> add)
    {
        var modules = report.DecodedMeasurements
            .Where(static m => m is { ServiceId: 0x01, Validity: SampleValidity.Valid, Value: not null }
                && m.SignalId == DerivedSignalCatalog.ModuleVoltage)
            .Select(static m => (m.SourceEcu, Read: DerivedInputReading.TryToDecimal(m.Value!.Value, out decimal volts), Volts: volts))
            .Where(static m => m.Read)
            .GroupBy(static m => m.SourceEcu, StringComparer.Ordinal)
            .ToList();
        foreach (var module in modules)
        {
            add(TrendMetricKind.BatteryVoltageMin, module.Min(static m => m.Volts), Named("Module", module.Key, modules.Count > 1));
        }

        decimal? adapter = null;
        foreach (AdapterVoltageReading reading in report.AdapterVoltages.IsDefault ? [] : report.AdapterVoltages)
        {
            if (DerivedInputReading.TryToDecimal(reading.Volts, out decimal volts) && (adapter is null || volts < adapter))
            {
                adapter = volts;
            }
        }

        if (adapter is { } lowest)
        {
            add(TrendMetricKind.BatteryVoltageMin, lowest, "Adapter");
        }
    }

    private static void AddWarmupRate(DiagnosticInvestigationReport report, Action<TrendMetricKind, decimal, string> add)
    {
        var modules = (report.DerivedSignals is { } derived ? derived.Samples : [])
            .Where(static s => s.SignalId == DerivedSignalCatalog.CoolantWarmupRate && s.Value.HasValue)
            .GroupBy(static s => s.SourceEcu, StringComparer.Ordinal)
            .ToList();
        foreach (var module in modules)
        {
            add(TrendMetricKind.CoolantWarmupRate, Median(module.Select(static s => s.Value!.Value)), Named("", module.Key, modules.Count > 1));
        }
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        List<decimal> sorted = values.OrderBy(static v => v).ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
