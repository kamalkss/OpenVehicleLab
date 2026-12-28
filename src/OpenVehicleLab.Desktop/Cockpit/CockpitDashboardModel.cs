using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>
/// The cockpit values of a recording at a playhead time, or of the live readings. A value is shown only when it was read
/// on the same clock, not after the playhead and not more than ten seconds before it.
/// </summary>
internal sealed class CockpitDashboardModel
{
    private const string Rpm = "obd.engine_speed";
    private const string Coolant = "obd.coolant_temp";
    private const string Trim1 = "obd.long_term_fuel_trim_bank1";
    private const string Trim2 = "obd.long_term_fuel_trim_bank2";
    private const string Lambda = "lambda";
    private const string Rail = "obd.fuel_rail_gauge_pressure";
    private const string Volts = "obd.control_module_voltage";
    private const string AdapterVolts = "adapter.voltage";
    private const int MaxAgeSeconds = 10;

    private readonly Dictionary<string, List<(int Segment, long Ticks, decimal? Value)>> _series = new(StringComparer.Ordinal);
    private readonly Dictionary<int, long> _rates = [];
    private readonly ImmutableArray<CylinderMisfireCount> _misfires;

    public CockpitDashboardModel(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        foreach (ClockSegment clock in report.ClockSegments.IsDefault ? [] : report.ClockSegments)
        {
            _rates.TryAdd(clock.SegmentId, clock.TickFrequencyHz);
        }

        // One module for each signal, so that two are never mixed: the engine computer when it gave the value.
        foreach (var signal in report.DecodedMeasurements
            .Where(static m => m.ServiceId != 0x02 && m.EvidenceReference is { ClockSegmentId: not null, TimestampTicks: not null })
            .GroupBy(static m => m.SignalId, StringComparer.Ordinal))
        {
            var module = signal.GroupBy(static m => m.SourceEcu)
                .OrderBy(static g => g.Key == "7E8" ? 0 : 1).ThenBy(static g => g.Key, StringComparer.Ordinal).First();
            Add(signal.Key, module.Select(static m => (m.EvidenceReference!.ClockSegmentId!.Value, m.EvidenceReference.TimestampTicks!.Value,
                m.Validity == SampleValidity.Valid ? Number(m.Value) : null)));
        }

        foreach (var signal in (report.ImportedMeasurements.IsDefault ? [] : report.ImportedMeasurements)
            .Where(m => !_series.ContainsKey(m.SignalId) && IsExpectedUnit(m.SignalId, m.Unit))
            .GroupBy(static m => m.SignalId, StringComparer.Ordinal).ToArray())
        {
            Add(signal.Key, signal.Select(static m => (m.ClockSegmentId, m.TimestampTicks,
                m.Validity == SampleValidity.Valid ? Number(m.Value) : null)));
        }

        var wide = (report.OxygenSensorReadings.IsDefault ? [] : report.OxygenSensorReadings)
            .Where(static s => s.ServiceId != 0x02 && s.EquivalenceRatioLambda is not null
                && s.EvidenceReference is { ClockSegmentId: not null, TimestampTicks: not null })
            .GroupBy(static s => (s.SourceEcu, s.ParameterId))
            .OrderBy(static g => g.Key.ParameterId).ThenBy(static g => g.Key.SourceEcu, StringComparer.Ordinal)
            .FirstOrDefault();
        if (wide is not null)
        {
            Add(Lambda, wide.Select(static s => (s.EvidenceReference!.ClockSegmentId!.Value, s.EvidenceReference.TimestampTicks!.Value,
                Number(s.EquivalenceRatioLambda))));
        }

        if (!report.AdapterVoltages.IsDefaultOrEmpty)
        {
            Add(AdapterVolts, report.AdapterVoltages.Select(static v => (v.ClockSegmentId, v.TimestampTicks, Number(v.Volts))));
        }

        _misfires = Misfires(report);
    }

    public CockpitGaugeSnapshot At(int clockSegmentId, long ticks)
    {
        bool adapter = !_series.ContainsKey(Volts) && _series.ContainsKey(AdapterVolts);
        CockpitReading Read(string id)
        {
            if (!_series.TryGetValue(id, out var samples))
            {
                return new(GaugeVisualState.NotRead);
            }

            for (int i = samples.Count - 1; i >= 0; i--)
            {
                (int segment, long at, decimal? value) = samples[i];
                if (segment != clockSegmentId || at > ticks)
                {
                    continue;
                }

                return value is { } number && _rates.TryGetValue(segment, out long rate) && rate > 0 && (decimal)ticks - at <= MaxAgeSeconds * (decimal)rate
                    ? new(GaugeVisualState.Valid, number)
                    : new(GaugeVisualState.Missing);
            }

            return new(GaugeVisualState.Missing);
        }

        return new CockpitGaugeSnapshot(Read(Rpm), Read(Coolant), Read(Trim1), Read(Trim2), Read(Lambda), Read(Rail),
            Read(adapter ? AdapterVolts : Volts), _misfires, adapter);
    }

    public static CockpitGaugeSnapshot FromLive(IReadOnlyList<CockpitLiveSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        CockpitReading Read(string id) => samples.FirstOrDefault(s => s.SignalId == id) switch
        {
            null => new(GaugeVisualState.NotRead),
            { IsStale: true } => new(GaugeVisualState.Missing),
            { } sample => new(GaugeVisualState.Valid, sample.Value),
        };

        return new CockpitGaugeSnapshot(Read(Rpm), Read(Coolant), Read(Trim1), Read(Trim2), Read(Lambda), Read(Rail), Read(Volts), []);
    }

    private void Add(string id, IEnumerable<(int Segment, long Ticks, decimal? Value)> samples) =>
        _series[id] = [.. samples.OrderBy(static s => s.Segment).ThenBy(static s => s.Ticks)];

    private static bool IsExpectedUnit(string signalId, string? unit) => unit == signalId switch
    {
        Rpm => "rpm",
        Coolant => "degC",
        Trim1 or Trim2 => "%",
        Rail => "kPa",
        Volts => "V",
        _ => null,
    };

    private static decimal? Number(FixedPointValue? value) =>
        value is { IsInitialized: true } fixedPoint
        && decimal.TryParse(DiagnosticSensorCatalogBuilder.FormatFixedPoint(fixedPoint), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number)
            ? number
            : null;

    /// <summary>
    /// Count of this or the last drive for each cylinder. Any misfire is a caution; above the car's own limit is a fault.
    /// Results that are all zeros may be a test that has not run, and are left out.
    /// </summary>
    private static ImmutableArray<CylinderMisfireCount> Misfires(DiagnosticInvestigationReport report) =>
    [
        .. (report.MonitorTestResults.IsDefault ? [] : report.MonitorTestResults)
            .Where(static r => r is { MonitorId: >= 0xA2 and <= 0xAD, TestId: 0x0C, UnitAndScalingId: 0x24 }
                && (r.RawTestValue | r.RawMinLimit | r.RawMaxLimit) != 0)
            .GroupBy(static r => r.MonitorId - 0xA1)
            .OrderBy(static g => g.Key)
            .Select(static g =>
            {
                ObdMonitorTestResult worst = g.MaxBy(static r => r.RawTestValue)!;
                GaugeVisualState state = worst.RawTestValue > worst.RawMaxLimit ? GaugeVisualState.Fault
                    : worst.RawTestValue > 0 ? GaugeVisualState.Caution
                    : GaugeVisualState.Valid;
                return new CylinderMisfireCount(g.Key, worst.RawTestValue, state);
            }),
    ];
}
