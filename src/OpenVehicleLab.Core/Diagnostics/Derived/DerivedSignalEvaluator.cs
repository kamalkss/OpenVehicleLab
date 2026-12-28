using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Quality;
using static OpenVehicleLab.Core.Diagnostics.Derived.DerivedSignalCatalog;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// Calculates the signals of <see cref="DerivedSignalCatalog"/> from the live readings of a finished investigation. The
/// same report always gives the same result: no clock, no random numbers, no floating point and no PC language settings.
/// A missing, invalid or badly timed input gives a stated reason, never a zero.
/// </summary>
public static class DerivedSignalEvaluator
{
    private delegate (decimal? Value, string? Refusal) Formula(decimal[] inputs);

    public static DerivedSignalEvaluationResult Evaluate(
        DiagnosticInvestigationReport report,
        ImmutableArray<AdapterVoltageReading> adapterVoltages = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var inputs = new DerivedSignalInputs(report, adapterVoltages);
        var samples = ImmutableArray.CreateBuilder<DerivedSignalSample>();
        var notes = ImmutableArray.CreateBuilder<string>();
        int assessedSignals = 0;

        foreach (DerivedSignalDefinition definition in All)
        {
            int first = samples.Count;
            foreach (DerivedSignalScope scope in inputs.Scopes.Where(s => IsConcerned(s, definition)))
            {
                samples.AddRange(EvaluateScope(definition, scope, inputs, report, notes));
            }

            if (samples.Count == first)
            {
                samples.Add(NotAssessed(definition, null, inputs.DescribeAbsent(definition.RequiredInputSignalIds)));
            }

            DerivedSignalSample[] own = [.. samples.Skip(first)];
            notes.AddRange(own.Where(static s => !s.IsAssessed).Select(static s => Note(s, s.NotAssessedReason!)));
            assessedSignals += own.Any(static s => s.IsAssessed) ? 1 : 0;
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"{samples.Count(static s => s.IsAssessed)} values calculated. {assessedSignals} of {All.Length} signals assessed.");
        return new DerivedSignalEvaluationResult(samples.ToImmutable(), notes.ToImmutable(), summary);
    }

    private static bool IsConcerned(DerivedSignalScope scope, DerivedSignalDefinition definition) =>
        definition.SignalId is O2UpstreamSwitchingRate or O2DownstreamVariance
            ? scope.Mentions(OxygenSensor)
            : definition.RequiredInputSignalIds.Any(scope.Mentions)
                || (definition.SignalId == PedalThrottleTrackingDelta && scope.Mentions(AbsoluteThrottle));

    private static DerivedSignalSample[] EvaluateScope(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        DerivedSignalInputs inputs,
        DiagnosticInvestigationReport report,
        ImmutableArray<string>.Builder notes)
    {
        switch (definition.SignalId)
        {
            case TotalFuelTrimBank1 or TotalFuelTrimBank2:
                return Align(definition, scope, definition.RequiredInputSignalIds, static v => (v[0] + v[1], null), null, notes);
            case FuelTrimBankDelta:
                return Align(definition, scope, definition.RequiredInputSignalIds, static v => (Math.Abs(v[0] + v[1] - v[2] - v[3]), null), null, notes);
            case SupplyVoltageDrop:
                return Align(definition, scope, definition.RequiredInputSignalIds, static v => (v[0] - v[1], null), null, notes);
            case CoolantWarmupRate:
                return [WarmupRate(definition, scope)];
            case ChargingVoltageDelta:
                return [ChargingSpread(definition, scope)];
            case O2UpstreamSwitchingRate or O2DownstreamVariance:
                return Sensors(definition, scope, inputs);
            case MafVsSpeedDensityRatio:
                return AirFlowIndex(definition, scope, inputs, notes);
            case PedalThrottleTrackingDelta:
                bool relative = scope.Get(RelativeThrottle).Count > 0 || scope.Get(AbsoluteThrottle).Count == 0;
                return Align(definition, scope, [RelativePedal, relative ? RelativeThrottle : AbsoluteThrottle],
                    static v => (Math.Abs(v[0] - v[1]), null), relative ? RelativeThrottleSubject : "absolute throttle", notes);
            case TorqueConverterSlip:
                return UnconfirmedTurbine(report) is { } why
                    ? [NotAssessed(definition, scope, why)]
                    : Align(definition, scope, definition.RequiredInputSignalIds, static v => (v[0] - v[1], null), null, notes);
            default:
                throw new InvalidOperationException($"No calculation exists for '{definition.SignalId}'.");
        }
    }

    /// <summary>
    /// One value for each reading of the first input that has a partner of every other input close enough in time. All the
    /// readings used together must fit in the limit, not only each one with the first.
    /// </summary>
    private static DerivedSignalSample[] Align(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        ImmutableArray<string> signalIds,
        Formula formula,
        string? subject,
        ImmutableArray<string>.Builder notes)
    {
        if (scope.DescribeMissing(signalIds) is { } missing)
        {
            return [NotAssessed(definition, scope, missing, subject)];
        }

        var samples = new List<DerivedSignalSample>();
        string? firstRefusal = null;
        IReadOnlyList<DerivedInputReading> anchors = scope.Get(signalIds[0]);
        foreach (DerivedInputReading anchor in anchors)
        {
            string? refusal = null;
            var used = new List<DerivedInputReading> { anchor };
            foreach (string id in signalIds.Skip(1))
            {
                if (scope.Nearest(id, anchor.Ticks, definition.MaxInputSkew) is { } partner)
                {
                    used.Add(partner);
                }
                else
                {
                    refusal ??= $"{id} has no reading within {Limit(definition)} of {signalIds[0]}";
                }
            }

            if (refusal is null && !scope.Fits(used.Min(static r => r.Ticks), used.Max(static r => r.Ticks), definition.MaxInputSkew))
            {
                refusal = $"the readings of {string.Join(", ", signalIds)} do not all fit within {Limit(definition)}";
            }

            decimal? value = null;
            if (refusal is null)
            {
                (value, refusal) = formula([.. used.Select(static r => r.Value)]);
            }

            if (value is { } number)
            {
                samples.Add(Assessed(definition, scope, number, used, subject));
            }
            else
            {
                firstRefusal ??= refusal;
            }
        }

        if (samples.Count == 0)
        {
            return [NotAssessed(definition, scope, firstRefusal!, subject)];
        }

        if (samples.Count < anchors.Count)
        {
            notes.Add(Note(samples[0], string.Create(
                CultureInfo.InvariantCulture,
                $"{anchors.Count - samples.Count} of {anchors.Count} readings of {signalIds[0]} gave no value, first because {firstRefusal}")));
        }

        return [.. samples];
    }

    private static DerivedSignalSample WarmupRate(DerivedSignalDefinition definition, DerivedSignalScope scope)
    {
        if (scope.DescribeMissing(definition.RequiredInputSignalIds) is { } missing)
        {
            return NotAssessed(definition, scope, missing);
        }

        IReadOnlyList<DerivedInputReading> speeds = scope.Get(EngineSpeed);
        DerivedInputReading? first = null;
        DerivedInputReading? last = null;
        List<DerivedInputReading> running = [];
        decimal longest = -1m;

        var stretchOf = new Dictionary<DerivedInputReading, List<DerivedInputReading>>(ReferenceEqualityComparer.Instance);
        foreach (List<DerivedInputReading> stretch in RunningStretches(scope, speeds))
        {
            foreach (DerivedInputReading speed in stretch)
            {
                stretchOf[speed] = stretch;
            }
        }

        // Coolant is in time order, so the readings of one stretch follow each other.
        DerivedInputReading? start = null;
        List<DerivedInputReading>? current = null;
        foreach (DerivedInputReading reading in scope.Get(Coolant))
        {
            if (scope.Nearest(EngineSpeed, reading.Ticks, definition.MaxInputSkew) is not { } speed
                || !stretchOf.TryGetValue(speed, out List<DerivedInputReading>? stretch))
            {
                continue;
            }

            (start, current) = ReferenceEquals(stretch, current) ? (start, current) : (reading, stretch);
            if (scope.Seconds(start!.Ticks, reading.Ticks) > longest)
            {
                (first, last, running) = (start, reading, stretch);
                longest = scope.Seconds(start.Ticks, reading.Ticks);
            }
        }

        if (first is null || last is null)
        {
            return NotAssessed(definition, scope, $"{Coolant} has no reading within {Limit(definition)} of {EngineSpeed} at 400 rpm or more");
        }

        if (longest < MinWarmupSeconds)
        {
            return NotAssessed(definition, scope, string.Create(
                CultureInfo.InvariantCulture,
                $"the longest stretch with the engine confirmed running covers {longest:F1} s; {MinWarmupSeconds} s needed"));
        }

        decimal rate = Math.Round((last.Value - first.Value) * 60m / longest, 4, MidpointRounding.AwayFromZero);
        return Assessed(definition, scope, rate, new[] { first, last }.Concat(running).ToArray(), subject: null);
    }

    private static IEnumerable<List<DerivedInputReading>> RunningStretches(DerivedSignalScope scope, IReadOnlyList<DerivedInputReading> speeds)
    {
        var stretch = new List<DerivedInputReading>();
        foreach (DerivedInputReading speed in speeds)
        {
            bool runs = speed.Value >= RunningRpm;
            if (stretch.Count > 0 && (!runs || !scope.Fits(stretch[^1].Ticks, speed.Ticks, TimeSpan.FromSeconds(MaxEngineSpeedSilenceSeconds))))
            {
                yield return stretch;
                stretch = [];
            }

            if (runs)
            {
                stretch.Add(speed);
            }
        }

        if (stretch.Count > 0)
        {
            yield return stretch;
        }
    }

    private static DerivedSignalSample ChargingSpread(DerivedSignalDefinition definition, DerivedSignalScope scope)
    {
        if (scope.DescribeMissing(definition.RequiredInputSignalIds) is { } missing)
        {
            return NotAssessed(definition, scope, missing);
        }

        var volts = new List<DerivedInputReading>();
        var conditions = new List<DerivedInputReading>();
        foreach (DerivedInputReading reading in scope.Get(ModuleVoltage))
        {
            if (scope.Nearest(EngineSpeed, reading.Ticks, definition.MaxInputSkew) is { Value: >= RunningRpm } speed)
            {
                volts.Add(reading);
                conditions.Add(speed);
            }
        }

        return volts.Count < 2
            ? NotAssessed(definition, scope, string.Create(
                CultureInfo.InvariantCulture,
                $"{volts.Count} readings of {ModuleVoltage} within {Limit(definition)} of {EngineSpeed} at 400 rpm or more; 2 needed"))
            : Spread(definition, scope, volts, conditions, subject: null);
    }

    private static DerivedSignalSample[] Sensors(DerivedSignalDefinition definition, DerivedSignalScope scope, DerivedSignalInputs inputs)
    {
        bool wantUpstream = definition.SignalId == O2UpstreamSwitchingRate;
        var samples = new List<DerivedSignalSample>();
        foreach ((byte pid, List<DerivedInputReading> readings) in scope.NarrowSensors)
        {
            string subject = $"PID {pid:X2}";
            bool? upstream = inputs.IsUpstream(scope.Ecu, pid, out DiagnosticEvidenceReference? sensorMap);
            if (upstream is null)
            {
                samples.Add(NotAssessed(definition, scope, $"the position of the sensor on {subject} is not known without PID 13 or 1D", subject));
            }
            else if (upstream == wantUpstream)
            {
                DerivedSignalSample sample = wantUpstream
                    ? SwitchingRate(definition, scope, readings, inputs.LossIndices, subject)
                    : DownstreamSpread(definition, scope, readings, subject);
                samples.Add(sample.IsAssessed && sensorMap is not null
                    ? sample with { InputEvidenceReferences = sample.InputEvidenceReferences.Add(sensorMap) }
                    : sample);
            }
        }

        if (samples.Count == 0)
        {
            string side = wantUpstream ? "upstream" : "downstream";
            samples.Add(NotAssessed(definition, scope, scope.HasWidebandSensor
                ? $"no narrow-range {side} oxygen sensor was recorded; wideband sensors do not use this voltage scale"
                : $"no narrow-range {side} oxygen sensor was recorded"));
        }

        return [.. samples];
    }

    private static DerivedSignalSample SwitchingRate(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        List<DerivedInputReading> readings,
        ImmutableArray<long> losses,
        string subject)
    {
        List<DerivedInputReading> best = [];
        List<DerivedInputReading> run = [];
        foreach (DerivedInputReading reading in readings)
        {
            if (run.Count > 0 && run[^1].Ticks == reading.Ticks)
            {
                continue; // Two readings at one moment would make the measured rate look better than it is.
            }

            if (run.Count > 0 && (!scope.Fits(run[^1].Ticks, reading.Ticks, definition.MaxInputSkew) || LossBetween(losses, run[^1], reading)))
            {
                run = [];
            }

            run.Add(reading);
            best = run.Count > best.Count ? run : best;
        }

        if (best.Count < MinOxygenSensorSamples)
        {
            return NotAssessed(definition, scope, string.Create(
                CultureInfo.InvariantCulture,
                $"{best.Count} readings without a break of more than {Limit(definition)}; {MinOxygenSensorSamples} needed"), subject);
        }

        decimal seconds = scope.Seconds(best[0].Ticks, best[^1].Ticks);
        if (best.Count - 1 < MinSwitchingSampleRateHz * seconds)
        {
            return NotAssessed(definition, scope, string.Create(
                CultureInfo.InvariantCulture,
                $"measured {(best.Count - 1) / seconds:F2} readings per second; {MinSwitchingSampleRateHz:F1} needed"), subject);
        }

        int crossings = 0;
        bool? above = null;
        foreach (DerivedInputReading reading in best.Where(static r => r.Value != SwitchingMidpointVolts))
        {
            bool now = reading.Value > SwitchingMidpointVolts;
            crossings += above is { } before && before != now ? 1 : 0;
            above = now;
        }

        return Assessed(definition, scope, Math.Round(crossings / seconds, 4, MidpointRounding.AwayFromZero), best, subject);
    }

    private static bool LossBetween(ImmutableArray<long> losses, DerivedInputReading before, DerivedInputReading after) =>
        before.Reference.AppendIndex is { } from && after.Reference.AppendIndex is { } to
            && losses.BinarySearch(from + 1) is var found && (found < 0 ? ~found : found) is var next
            && next < losses.Length && losses[next] < to;

    private static DerivedSignalSample DownstreamSpread(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        List<DerivedInputReading> readings,
        string subject)
    {
        if (scope.DescribeMissing([Coolant, FuelSystem]) is { } missing)
        {
            return NotAssessed(definition, scope, missing, subject);
        }

        var volts = new List<DerivedInputReading>();
        var conditions = new List<DerivedInputReading>();
        foreach (DerivedInputReading reading in readings)
        {
            if (scope.Nearest(Coolant, reading.Ticks, definition.MaxInputSkew) is { Value: >= WarmCoolantDegC } coolant
                && scope.Nearest(FuelSystem, reading.Ticks, definition.MaxInputSkew) is { Value: 1m } closedLoop)
            {
                volts.Add(reading);
                conditions.Add(coolant);
                conditions.Add(closedLoop);
            }
        }

        return volts.Count < MinOxygenSensorSamples
            ? NotAssessed(definition, scope, string.Create(
                CultureInfo.InvariantCulture,
                $"{volts.Count} readings with coolant at 70 degC or more and normal closed loop confirmed within {Limit(definition)}; {MinOxygenSensorSamples} needed"), subject)
            : Spread(definition, scope, volts, conditions, subject);
    }

    private static DerivedSignalSample[] AirFlowIndex(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        DerivedSignalInputs inputs,
        ImmutableArray<string>.Builder notes)
    {
        if (inputs.UsesOwnScale(scope.Ecu))
        {
            return [NotAssessed(definition, scope, "the car uses its own scale for air flow or manifold pressure (PID 4F or 50), which is not applied")];
        }

        bool estimated = scope.Get(ManifoldPressure).Count == 0 && scope.Get(Barometer).Count > 0 && scope.Get(CalculatedLoad).Count > 0;
        return estimated
            ? Align(definition, scope, [MassAirFlow, EngineSpeed, IntakeAir, Barometer, CalculatedLoad],
                static v => Index(v[0], v[1], v[2], v[3] * v[4] / 100m), LoadSubject, notes)
            : Align(definition, scope, [MassAirFlow, EngineSpeed, IntakeAir, ManifoldPressure],
                static v => Index(v[0], v[1], v[2], v[3]), ManifoldSubject, notes);
    }

    /// <summary>Ideal gas law with 0.28705 J/(g K) for dry air and one intake stroke in two turns, solved for litres.</summary>
    private static (decimal? Value, string? Refusal) Index(decimal airFlow, decimal rpm, decimal intakeDegC, decimal kiloPascal) =>
        rpm < RunningRpm ? (null, "the engine was below 400 rpm")
        : kiloPascal <= 0m ? (null, "the pressure was zero")
        : (Math.Round(120m * 0.28705m * airFlow * (intakeDegC + 273.15m) / (rpm * kiloPascal), 4, MidpointRounding.AwayFromZero), null);

    private static string? UnconfirmedTurbine(DiagnosticInvestigationReport report)
    {
        VehicleSignalDefinition[] turbine = report.VehicleDefinitionValidation?.Pack is { } pack
            ? [.. pack.Signals.Where(static s => s.SignalId == TurbineSpeedSignalId)]
            : [];
        if (turbine.Length == 0)
        {
            return $"{TurbineSpeedSignalId} has no vehicle definition; level 3 (cross-checked) needed";
        }

        VehicleSignalDefinition? unconfirmed = turbine.FirstOrDefault(static s => s.Level != 3);
        return unconfirmed is not null
            ? string.Create(CultureInfo.InvariantCulture, $"{TurbineSpeedSignalId} is level {unconfirmed.Level?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}; level 3 (cross-checked) needed")
            : turbine.Any(static s => s.Unit != "rpm") ? $"{TurbineSpeedSignalId} is not defined in rpm" : null;
    }

    private static DerivedSignalSample Spread(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        List<DerivedInputReading> values,
        List<DerivedInputReading> conditions,
        string? subject)
    {
        DerivedInputReading highest = values.MaxBy(static r => r.Value)!;
        DerivedInputReading lowest = values.MinBy(static r => r.Value)!;
        return Assessed(definition, scope, highest.Value - lowest.Value, new[] { highest, lowest }.Concat(values).Concat(conditions).ToArray(), subject);
    }

    private static DerivedSignalSample Assessed(
        DerivedSignalDefinition definition,
        DerivedSignalScope scope,
        decimal value,
        IReadOnlyCollection<DerivedInputReading> used,
        string? subject) =>
        new(definition.SignalId, definition.FormulaVersion, scope.Ecu, scope.SegmentId, used.Max(static r => r.Ticks), value, definition.Unit,
            SampleValidity.Valid, [.. used.Select(static r => r.Reference).Distinct()], NotAssessedReason: null, subject);

    private static DerivedSignalSample NotAssessed(
        DerivedSignalDefinition definition,
        DerivedSignalScope? scope,
        string reason,
        string? subject = null) =>
        new(definition.SignalId, definition.FormulaVersion, scope?.Ecu, scope?.SegmentId, TimestampTicks: null, Value: null, definition.Unit,
            SampleValidity.Missing, [], reason, subject);

    private static string Limit(DerivedSignalDefinition definition) =>
        string.Create(CultureInfo.InvariantCulture, $"{definition.MaxInputSkew.TotalSeconds:0.###} s");

    private static string Note(DerivedSignalSample sample, string text)
    {
        string place = sample.SourceEcu is null
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $" ({sample.SourceEcu}, clock segment {sample.ClockSegmentId}{(sample.Subject is null ? "" : $", {sample.Subject}")})");
        return $"{sample.SignalId}{place}: {text}.";
    }
}
