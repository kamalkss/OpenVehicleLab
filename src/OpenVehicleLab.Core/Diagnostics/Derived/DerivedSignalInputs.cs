using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// Sorts the readings of a report into scopes. Freeze-frame readings, readings without an ECU name and readings without a
/// usable time never enter a scope; the reason is kept so that the result can say it.
/// </summary>
internal sealed class DerivedSignalInputs
{
    public const string NoAdapterVoltage = "Adapter voltage not recorded in session";

    private const byte SensorMapFourPerBank = 0x13;
    private const byte SensorMapTwoPerBank = 0x1D;

    private readonly Dictionary<int, ClockSegment> _clocks = [];
    private readonly Dictionary<(string Ecu, int Segment), DerivedSignalScope> _scopes = [];
    private readonly Dictionary<string, string> _rejected = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiagnosticEvidenceReference> _fourPerBank = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiagnosticEvidenceReference> _twoPerBank = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ownScale = new(StringComparer.Ordinal);
    private readonly HashSet<string> _confirmed = new(StringComparer.Ordinal); // Definition signals of level 2 or higher.

    public DerivedSignalInputs(DiagnosticInvestigationReport report, ImmutableArray<AdapterVoltageReading> adapterVoltages)
    {
        foreach (ClockSegment clock in report.ClockSegments.IsDefault ? [] : report.ClockSegments)
        {
            if (!string.Equals(clock.ClockKind, "import-no-time", StringComparison.Ordinal))
            {
                _clocks.TryAdd(clock.SegmentId, clock);
            }
        }

        foreach (IGrouping<string, VehicleSignalDefinition> signal in
            (report.VehicleDefinitionValidation?.Pack is { } pack ? pack.Signals : []).GroupBy(static s => s.SignalId, StringComparer.Ordinal))
        {
            if (signal.All(static s => s.Level >= 2 && s.Unit == (s.SignalId.EndsWith("current", StringComparison.Ordinal) ? "A" : "V")))
            {
                _confirmed.Add(signal.Key);
            }
        }

        LossIndices = report.LossGapAppendIndices.IsDefault ? [] : report.LossGapAppendIndices.Sort();
        foreach (DecodedDiagnosticMeasurement measurement in report.DecodedMeasurements)
        {
            AddMeasurement(measurement);
        }

        foreach (ObdFuelSystemStatus status in report.FuelSystemStatuses.IsDefault ? [] : report.FuelSystemStatuses)
        {
            if (Accept(DerivedSignalCatalog.FuelSystem, status.ServiceId, status.SourceEcu, status.EvidenceReference) is { } scope)
            {
                scope.Add(DerivedSignalCatalog.FuelSystem, new(status.EvidenceReference!.TimestampTicks!.Value, IsNormalClosedLoop(status) ? 1m : 0m, status.EvidenceReference));
            }
        }

        foreach (ObdOxygenSensorReading sensor in report.OxygenSensorReadings.IsDefault ? [] : report.OxygenSensorReadings)
        {
            AddSensor(sensor);
        }

        foreach (AdapterVoltageReading adapter in adapterVoltages.IsDefault ? [] : adapterVoltages)
        {
            // The adapter has no ECU name. It measures the supply shared by every ECU, so it joins each scope on its clock.
            foreach (DerivedSignalScope scope in _scopes.Values.Where(s => s.SegmentId == adapter.ClockSegmentId && s.Mentions(DerivedSignalCatalog.ModuleVoltage)))
            {
                if (DerivedInputReading.TryToDecimal(adapter.Volts, out decimal volts))
                {
                    scope.Add(DerivedSignalCatalog.AdapterVoltage, new(adapter.TimestampTicks, volts, adapter.EvidenceReference));
                }
            }
        }

        foreach (DerivedSignalScope scope in _scopes.Values)
        {
            scope.SortByTime();
            foreach ((byte pid, List<DerivedInputReading> readings) in scope.WideSensors)
            {
                // PIDs 24 to 2B and 34 to 3B name the same eight places as the narrow-range PIDs 14 to 1B.
                if (IsUpstream(scope.Ecu, (byte)(0x14 + (pid & 0x0F) - 4), out _) == true)
                {
                    scope.UpstreamWideSensors[pid] = readings;
                }
            }
        }

        Scopes = [.. _scopes.Values.OrderBy(static s => s.Ecu, StringComparer.Ordinal).ThenBy(static s => s.SegmentId)];
    }

    public ImmutableArray<DerivedSignalScope> Scopes { get; }

    /// <summary>Places in the recording where readings are known to be lost, in order.</summary>
    public ImmutableArray<long> LossIndices { get; }

    /// <summary>False for an unknown clock and for an import without times.</summary>
    public bool TryGetClock(int segmentId, out ClockSegment? clock) => _clocks.TryGetValue(segmentId, out clock);

    /// <summary>PIDs 4F and 50 let a car change the scale of manifold pressure and air flow. The decoder does not apply it.</summary>
    public bool UsesOwnScale(string ecu) => _ownScale.Contains(ecu);

    /// <summary>Why no ECU has any input for this calculation.</summary>
    public string DescribeAbsent(ImmutableArray<string> signalIds) => string.Join("; ", signalIds.Select(id =>
        id == DerivedSignalCatalog.AdapterVoltage ? NoAdapterVoltage
        : _rejected.TryGetValue(id, out string? why) ? $"{id} {why}"
        : $"{id} was not recorded"));

    /// <summary>
    /// True for a sensor before the catalytic converter, false for one after it, null when the PID can mean either and the
    /// car did not say which sensor map it uses. Only PIDs 16 and 1A have two meanings.
    /// </summary>
    public bool? IsUpstream(string ecu, byte pid, out DiagnosticEvidenceReference? sensorMap)
    {
        sensorMap = null;
        if (pid is not (0x16 or 0x1A))
        {
            return pid is 0x14 or 0x18;
        }

        bool four = _fourPerBank.TryGetValue(ecu, out DiagnosticEvidenceReference? fourReference);
        bool two = _twoPerBank.TryGetValue(ecu, out DiagnosticEvidenceReference? twoReference);
        if (four == two)
        {
            return null;
        }

        sensorMap = two ? twoReference : fourReference;
        return two;
    }

    private static bool IsNormalClosedLoop(ObdFuelSystemStatus status)
    {
        ObdFuelSystemState[] reported = [.. new[] { status.System1State, status.System2State }.Where(static s => s != ObdFuelSystemState.NotReported)];
        return reported.Length > 0 && reported.All(static s => s == ObdFuelSystemState.ClosedLoopUsingO2Feedback);
    }

    private void AddMeasurement(DecodedDiagnosticMeasurement measurement)
    {
        string id = measurement.SignalId;
        bool isStandard = measurement.ServiceId is 0x01 or 0x02 && ObdPidDecoder.IsReadingOf(measurement.ParameterId, id);
        // Only a loaded vehicle definition gives the turbine id a meaning. The evaluator checks its level.
        bool isTurbine = measurement.ServiceId is 0x21 or 0x22 && id == DerivedSignalCatalog.TurbineSpeedSignalId;
        bool isHighVoltage = measurement.ServiceId is 0x21 or 0x22 && id.StartsWith("hv.", StringComparison.Ordinal) && _confirmed.Contains(id);
        if (!isStandard && !isTurbine && !isHighVoltage)
        {
            NoteSensorMapAndScale(measurement);
            return;
        }

        if (Accept(id, measurement.ServiceId, measurement.SourceEcu, measurement.EvidenceReference) is not { } scope)
        {
            return;
        }

        if (measurement.Validity == SampleValidity.Valid && measurement.Value is { } value && DerivedInputReading.TryToDecimal(value, out decimal number))
        {
            scope.Add(id, new(measurement.EvidenceReference!.TimestampTicks!.Value, number, measurement.EvidenceReference));
        }
        else
        {
            scope.AddFailure(id, measurement.Availability == CapabilityAvailability.Unsupported ? "Unsupported"
                : measurement.Validity == SampleValidity.Valid ? "Invalid"
                : measurement.Validity.ToString());
        }
    }

    private void NoteSensorMapAndScale(DecodedDiagnosticMeasurement measurement)
    {
        if (measurement is not { ServiceId: 0x01, SourceEcu: { } ecu, QueryOutcome: DiagnosticQueryOutcome.PositiveResponse, EvidenceReference: { } reference }
            || !measurement.ServiceReplyHex.StartsWith($"41{measurement.ParameterId:X2}", StringComparison.Ordinal))
        {
            return;
        }

        string data = measurement.ServiceReplyHex[4..];
        switch (measurement.ParameterId)
        {
            case SensorMapFourPerBank when data.Length == 2:
                _fourPerBank.TryAdd(ecu, reference);
                break;
            case SensorMapTwoPerBank when data.Length == 2:
                _twoPerBank.TryAdd(ecu, reference);
                break;
            case 0x4F when data.Length == 8 && data[6..] != "00":
            case 0x50 when data.Length == 8 && data[..2] != "00":
                _ownScale.Add(ecu);
                break;
        }
    }

    private void AddSensor(ObdOxygenSensorReading sensor)
    {
        if (Accept(DerivedSignalCatalog.OxygenSensor, sensor.ServiceId, sensor.SourceEcu, sensor.EvidenceReference) is not { } scope)
        {
            return;
        }

        if (sensor.Kind != ObdOxygenSensorKind.NarrowbandVoltageAndTrim)
        {
            scope.HasWidebandSensor = true;
            if (sensor.EquivalenceRatioLambda is { } lambda && DerivedInputReading.TryToDecimal(lambda, out decimal ratio))
            {
                if (!scope.WideSensors.TryGetValue(sensor.ParameterId, out List<DerivedInputReading>? wide))
                {
                    scope.WideSensors[sensor.ParameterId] = wide = [];
                }

                wide.Add(new(sensor.EvidenceReference!.TimestampTicks!.Value, ratio, sensor.EvidenceReference));
            }
        }
        else if (sensor.VoltageVolts is { } value && DerivedInputReading.TryToDecimal(value, out decimal volts))
        {
            if (!scope.NarrowSensors.TryGetValue(sensor.ParameterId, out List<DerivedInputReading>? list))
            {
                scope.NarrowSensors[sensor.ParameterId] = list = [];
            }

            list.Add(new(sensor.EvidenceReference!.TimestampTicks!.Value, volts, sensor.EvidenceReference));
        }
    }

    /// <summary>The scope this reading belongs to, or null with the reason noted.</summary>
    private DerivedSignalScope? Accept(string signalId, byte serviceId, string? ecu, DiagnosticEvidenceReference? reference)
    {
        if (serviceId == 0x02)
        {
            _rejected.TryAdd(signalId, "was only seen in a freeze frame");
            return null;
        }

        if (string.IsNullOrWhiteSpace(ecu))
        {
            _rejected[signalId] = "has no ECU name";
            return null;
        }

        if (reference is not { ClockSegmentId: { } segment, TimestampTicks: not null } || !_clocks.TryGetValue(segment, out ClockSegment? clock))
        {
            _rejected[signalId] = "has no usable time";
            return null;
        }

        (string, int) key = (ecu.Trim(), segment);
        if (!_scopes.TryGetValue(key, out DerivedSignalScope? scope))
        {
            _scopes[key] = scope = new DerivedSignalScope(key.Item1, clock);
        }

        return scope;
    }
}
