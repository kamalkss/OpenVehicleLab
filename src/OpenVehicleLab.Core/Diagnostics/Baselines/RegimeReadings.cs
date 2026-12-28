using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Sorts the live readings of one recording by operating regime. The rules are on <see cref="OperatingRegime"/>.</summary>
internal sealed class RegimeReadings
{
    private const string VehicleSpeed = "obd.vehicle_speed";
    private const string Ambient = "obd.ambient_air_temp";
    private const decimal ColdCoolantDegC = 35m;
    private const decimal ColdDifferenceDegC = 5m;
    private const int SteadySeconds = 10;
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestSteadyPause = TimeSpan.FromSeconds(5);
    private static readonly Dictionary<string, string> UnitBySignal = ObdPidCatalog.All
        .ToDictionary(static p => p.SignalId, static p => p.Unit, StringComparer.Ordinal)
        .Concat(ObdPidDecoder.FurtherSignalIds.Select(static id => KeyValuePair.Create(id, "degC")))
        .Append(KeyValuePair.Create("obd.coolant_temp_sensor2", "degC"))
        .Append(KeyValuePair.Create("obd.maf_sensor_b", "g/s"))
        .ToDictionary(StringComparer.Ordinal);

    /// <summary>Calculated values that belong to one moment. The others describe a whole stretch, which can cross regimes.</summary>
    private static readonly HashSet<string> MomentaryValues = new(StringComparer.Ordinal)
    {
        DerivedSignalCatalog.TotalFuelTrimBank1, DerivedSignalCatalog.TotalFuelTrimBank2, DerivedSignalCatalog.FuelTrimBankDelta,
        DerivedSignalCatalog.SupplyVoltageDrop, DerivedSignalCatalog.MafVsSpeedDensityRatio,
        DerivedSignalCatalog.PedalThrottleTrackingDelta, DerivedSignalCatalog.TorqueConverterSlip,
    };

    private readonly bool _isLoadTagged;
    private readonly SortedDictionary<string, SortedSet<string>> _unplaced = new(StringComparer.Ordinal);

    public RegimeReadings(BaselineSessionSnapshot session)
    {
        _isLoadTagged = session.IsLoadTagged;
        DiagnosticInvestigationReport report = session.Report;
        var inputs = new DerivedSignalInputs(report, default);
        ILookup<(string?, int?), DerivedSignalSample> derived = (report.DerivedSignals is { } all ? all.Samples : [])
            .Where(static s => s.IsAssessed && MomentaryValues.Contains(s.SignalId))
            .ToLookup(static s => (s.SourceEcu, s.ClockSegmentId));

        foreach (DerivedSignalScope scope in inputs.Scopes)
        {
            HashSet<long> steady = SteadyTimes(scope);
            foreach (string id in scope.SignalIds.Where(UnitBySignal.ContainsKey))
            {
                foreach (DerivedInputReading reading in scope.Get(id))
                {
                    Place(scope, steady, reading.Ticks, id, "", UnitBySignal[id], reading.Value, [reading.Reference]);
                }
            }

            foreach ((byte pid, List<DerivedInputReading> readings) in scope.NarrowSensors)
            {
                foreach (DerivedInputReading reading in readings)
                {
                    Place(scope, steady, reading.Ticks, DerivedSignalCatalog.OxygenSensor, $"PID {pid:X2}", "V", reading.Value, [reading.Reference]);
                }
            }

            foreach ((byte pid, List<DerivedInputReading> readings) in scope.WideSensors)
            {
                foreach (DerivedInputReading reading in readings)
                {
                    Place(scope, steady, reading.Ticks, DerivedSignalCatalog.OxygenSensor, $"PID {pid:X2}", "lambda", reading.Value, [reading.Reference]);
                }
            }

            PlaceDefined(report, scope, steady);

            foreach (DerivedSignalSample sample in derived[(scope.Ecu, scope.SegmentId)])
            {
                Place(scope, steady, sample.TimestampTicks!.Value, sample.SignalId, sample.Subject ?? "", sample.Unit, sample.Value!.Value, sample.InputEvidenceReferences);
            }
        }

        UnnamedReadings = report.DecodedMeasurements.Count(static m => m is { ServiceId: 0x01, Value: not null } && string.IsNullOrWhiteSpace(m.SourceEcu));
    }

    public Dictionary<RegimeKey, List<RegimeSample>> Samples { get; } = [];

    public int UnnamedReadings { get; }

    /// <summary>True when standing still was assumed from a steady engine speed, because the ECU never gave the vehicle speed.</summary>
    public bool IsStandstillAssumed { get; private set; }

    public bool Has(OperatingRegime regime) => Samples.Keys.Any(k => k.Regime == regime);

    /// <summary>Values without a single reading in a known regime, by ECU.</summary>
    public IEnumerable<(string Ecu, string[] SignalIds)> Unplaced()
    {
        ILookup<string, string> placed = Samples.Keys.ToLookup(static k => k.Ecu, static k => k.SignalId, StringComparer.Ordinal);
        foreach ((string ecu, SortedSet<string> ids) in _unplaced)
        {
            string[] never = [.. ids.Except(placed[ecu], StringComparer.Ordinal)];
            if (never.Length > 0)
            {
                yield return (ecu, never);
            }
        }
    }

    /// <summary>
    /// Values that a vehicle definition decoded, from this module on this clock. Level 0 is never shown, so it is not
    /// compared either.
    /// </summary>
    private void PlaceDefined(DiagnosticInvestigationReport report, DerivedSignalScope scope, HashSet<long> steady)
    {
        var hidden = (report.VehicleDefinitionValidation?.Pack is { } pack ? pack.Signals : [])
            .Where(static s => s.Level == 0).Select(static s => s.SignalId).ToHashSet(StringComparer.Ordinal);
        foreach (DecodedDiagnosticMeasurement measurement in report.DecodedMeasurements)
        {
            if (measurement is { ServiceId: 0x21 or 0x22, Validity: SampleValidity.Valid, Value: { } value, SourceEcu: { } ecu,
                    EvidenceReference: { ClockSegmentId: { } segment, TimestampTicks: { } ticks } reference }
                && segment == scope.SegmentId && ecu.Trim() == scope.Ecu && !hidden.Contains(measurement.SignalId)
                && DerivedInputReading.TryToDecimal(value, out decimal number))
            {
                Place(scope, steady, ticks, measurement.SignalId, "", measurement.Unit ?? "", number, [reference]);
            }
        }
    }

    private static bool IsIdle(decimal rpm) => rpm is >= DerivedSignalCatalog.RunningRpm and <= DerivedSignalCatalog.IdleTopRpm;

    private static bool IsElevated(decimal rpm) => rpm is >= DerivedSignalCatalog.FastLowestRpm and <= DerivedSignalCatalog.FastHighestRpm;

    /// <summary>Times of engine-speed readings inside a stretch of 10 s or more in one band.</summary>
    private static HashSet<long> SteadyTimes(DerivedSignalScope scope)
    {
        IReadOnlyList<DerivedInputReading> speeds = scope.Get(DerivedSignalCatalog.EngineSpeed);
        var steady = new HashSet<long>();
        int start = 0;
        for (int i = 0; i < speeds.Count; i++)
        {
            bool goesOn = i + 1 < speeds.Count
                && ((IsIdle(speeds[i].Value) && IsIdle(speeds[i + 1].Value)) || (IsElevated(speeds[i].Value) && IsElevated(speeds[i + 1].Value)))
                && scope.Fits(speeds[i].Ticks, speeds[i + 1].Ticks, LongestSteadyPause);
            if (goesOn)
            {
                continue;
            }

            if (scope.Seconds(speeds[start].Ticks, speeds[i].Ticks) >= SteadySeconds)
            {
                steady.UnionWith(speeds.Skip(start).Take(i - start + 1).Select(static r => r.Ticks));
            }

            start = i + 1;
        }

        return steady;
    }

    private void Place(DerivedSignalScope scope, HashSet<long> steady, long ticks, string signalId, string subject, string unit, decimal value,
        ImmutableArray<DiagnosticEvidenceReference> evidence)
    {
        if (RegimeAt(scope, steady, ticks) is not { } regime)
        {
            if (!_unplaced.TryGetValue(scope.Ecu, out SortedSet<string>? ids))
            {
                _unplaced[scope.Ecu] = ids = new(StringComparer.Ordinal);
            }

            ids.Add(signalId);
            return;
        }

        var key = new RegimeKey(scope.Ecu, signalId, subject, unit, regime);
        if (!Samples.TryGetValue(key, out List<RegimeSample>? samples))
        {
            Samples[key] = samples = [];
        }

        samples.Add(new(value, evidence));
    }

    private OperatingRegime? RegimeAt(DerivedSignalScope scope, HashSet<long> steady, long ticks)
    {
        if (scope.Nearest(DerivedSignalCatalog.EngineSpeed, ticks, Skew) is not { } speed)
        {
            return null;
        }

        if (_isLoadTagged)
        {
            return speed.Value >= DerivedSignalCatalog.RunningRpm ? OperatingRegime.LoadedElectrical : null;
        }

        if (scope.Nearest(DerivedSignalCatalog.Coolant, ticks, Skew) is not { } coolant)
        {
            return null;
        }

        if (speed.Value == 0m)
        {
            return IsBeforeFirstStart(scope, ticks) && IsCold(scope, coolant.Value, ticks) ? OperatingRegime.ColdSoak : null;
        }

        OperatingRegime? band = IsIdle(speed.Value) ? OperatingRegime.WarmIdle : IsElevated(speed.Value) ? OperatingRegime.SteadyElevatedRpm : null;
        if (band is null || coolant.Value < DerivedSignalCatalog.WarmCoolantDegC)
        {
            return null;
        }

        if (scope.Get(VehicleSpeed).Count > 0)
        {
            return scope.Nearest(VehicleSpeed, ticks, Skew) is { Value: 0m } ? band : null;
        }

        if (!steady.Contains(speed.Ticks))
        {
            return null;
        }

        IsStandstillAssumed = true;
        return band;
    }

    private static bool IsBeforeFirstStart(DerivedSignalScope scope, long ticks) =>
        scope.Get(DerivedSignalCatalog.EngineSpeed).FirstOrDefault(static r => r.Value > 0m) is not { } start || ticks < start.Ticks;

    private static bool IsCold(DerivedSignalScope scope, decimal coolant, long ticks) =>
        coolant <= ColdCoolantDegC
        || (scope.Get(Ambient).Count == 0
            && scope.Nearest(DerivedSignalCatalog.IntakeAir, ticks, Skew) is { } intake
            && Math.Abs(coolant - intake.Value) <= ColdDifferenceDegC);
}
