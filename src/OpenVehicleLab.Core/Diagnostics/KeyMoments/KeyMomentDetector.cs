using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics.KeyMoments;

/// <summary>
/// Picks the recorded times of a finished investigation that are worth a look. Every time is one that was recorded, on its
/// own clock segment; times of two segments are never compared. The same report always gives the same list.
/// </summary>
public static class KeyMomentDetector
{
    public const int MaxMoments = 25;

    private const int MaxSignals = 4;
    private const string Coolant = "obd.coolant_temp";
    private const string Voltage = "obd.control_module_voltage";
    private const string EngineSpeed = "obd.engine_speed";

    public static ImmutableArray<SessionKeyMoment> Detect(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Dictionary<int, long> rates = new();
        foreach (ClockSegment clock in report.ClockSegments.IsDefault ? [] : report.ClockSegments)
        {
            if (clock.TickFrequencyHz > 0 && clock.ClockKind != "import-no-time")
            {
                rates.TryAdd(clock.SegmentId, clock.TickFrequencyHz);
            }
        }

        var moments = new List<SessionKeyMoment>();
        void Add(KeyMomentKind kind, string title, string detail, int? segment, long? ticks, KeyMomentSeverity severity, IEnumerable<string> signals)
        {
            if (segment is { } id && ticks is { } time && rates.TryGetValue(id, out long rate))
            {
                moments.Add(new SessionKeyMoment(kind, title, detail, id, time, (decimal)time / rate,
                    signals.Distinct(StringComparer.Ordinal).Take(MaxSignals).ToImmutableArray(), severity));
            }
        }

        List<(string Signal, decimal Value, int Segment, long Ticks, long? Append)> readings = Readings(report);
        AddLowestVoltage(report, readings, Add);
        AddPeakCoolant(readings, Add);
        AddWidestSplit(report, Add);
        AddFindings(report, readings, Add);
        AddFaultCodes(report, Add);
        foreach (SessionEventBookmark mark in report.Bookmarks)
        {
            Add(KeyMomentKind.UserBookmark, mark.Tag, mark.Note ?? "Marked while recording.", mark.ClockSegmentId, mark.TimestampTicks,
                KeyMomentSeverity.Info, []);
        }

        // When the list is too long, marks made while recording give way first, then fault codes, then findings.
        return moments
            .OrderBy(static m => Rank(m.Kind))
            .ThenBy(static m => m.ClockSegmentId).ThenBy(static m => m.TimestampTicks)
            .Take(MaxMoments)
            .OrderBy(static m => m.ClockSegmentId).ThenBy(static m => m.TimestampTicks).ThenBy(static m => m.Kind)
            .ToImmutableArray();
    }

    private static int Rank(KeyMomentKind kind) => kind switch
    {
        KeyMomentKind.RuleFinding => 1,
        KeyMomentKind.FaultCodeStored => 2,
        KeyMomentKind.UserBookmark => 3,
        _ => 0,
    };

    /// <summary>Every valid live or imported value with a time. Freeze frames are not moments of the recording.</summary>
    private static List<(string Signal, decimal Value, int Segment, long Ticks, long? Append)> Readings(DiagnosticInvestigationReport report)
    {
        var readings = new List<(string, decimal, int, long, long?)>();
        foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
        {
            if (m is { ServiceId: not 0x02, Validity: SampleValidity.Valid, Value: { } value,
                    EvidenceReference: { ClockSegmentId: { } segment, TimestampTicks: { } ticks } reference }
                && DerivedInputReading.TryToDecimal(value, out decimal number))
            {
                readings.Add((m.SignalId, number, segment, ticks, reference.AppendIndex));
            }
        }

        foreach (ImportedMeasurementObservation m in report.ImportedMeasurements.IsDefault ? [] : report.ImportedMeasurements)
        {
            // An imported file may use another unit, and a number in another unit must not win.
            string? expected = m.SignalId == Voltage ? "V" : m.SignalId == Coolant ? "degC" : null;
            if (m is { Validity: SampleValidity.Valid, Value: { } value } && (expected is null || m.Unit == expected)
                && DerivedInputReading.TryToDecimal(value, out decimal number))
            {
                readings.Add((m.SignalId, number, m.ClockSegmentId, m.TimestampTicks, m.AppendIndex));
            }
        }

        return readings;
    }

    private static void AddLowestVoltage(
        DiagnosticInvestigationReport report,
        List<(string Signal, decimal Value, int Segment, long Ticks, long? Append)> readings,
        Action<KeyMomentKind, string, string, int?, long?, KeyMomentSeverity, IEnumerable<string>> add)
    {
        var volts = readings.Where(static r => r.Signal == Voltage)
            .Select(static r => (r.Value, r.Segment, r.Ticks, Source: "module"))
            .ToList();
        foreach (AdapterVoltageReading adapter in report.AdapterVoltages.IsDefault ? [] : report.AdapterVoltages)
        {
            if (DerivedInputReading.TryToDecimal(adapter.Volts, out decimal value))
            {
                volts.Add((value, adapter.ClockSegmentId, adapter.TimestampTicks, "adapter"));
            }
        }

        if (volts.Count > 0)
        {
            var low = volts.OrderBy(static v => v.Value).ThenBy(static v => v.Segment).ThenBy(static v => v.Ticks).First();
            add(KeyMomentKind.LowestBatteryVoltage, "Lowest voltage",
                string.Create(CultureInfo.InvariantCulture, $"{low.Value:0.###} V at the {low.Source}."),
                low.Segment, low.Ticks, KeyMomentSeverity.Info, [Voltage, EngineSpeed]);
        }
    }

    private static void AddPeakCoolant(
        List<(string Signal, decimal Value, int Segment, long Ticks, long? Append)> readings,
        Action<KeyMomentKind, string, string, int?, long?, KeyMomentSeverity, IEnumerable<string>> add)
    {
        var coolant = readings.Where(static r => r.Signal == Coolant)
            .OrderByDescending(static r => r.Value).ThenBy(static r => r.Segment).ThenBy(static r => r.Ticks).ToList();
        if (coolant.Count > 0)
        {
            add(KeyMomentKind.PeakCoolantTemp, "Highest coolant temperature",
                string.Create(CultureInfo.InvariantCulture, $"{coolant[0].Value:0.#} degC."),
                coolant[0].Segment, coolant[0].Ticks, KeyMomentSeverity.Info, [Coolant, EngineSpeed]);
        }
    }

    private static void AddWidestSplit(
        DiagnosticInvestigationReport report,
        Action<KeyMomentKind, string, string, int?, long?, KeyMomentSeverity, IEnumerable<string>> add)
    {
        DerivedSignalSample? widest = (report.DerivedSignals is { } derived ? derived.Samples : [])
            .Where(static s => s.SignalId == DerivedSignalCatalog.FuelTrimBankDelta && s.Value > 0)
            .OrderByDescending(static s => s.Value).ThenBy(static s => s.ClockSegmentId).ThenBy(static s => s.TimestampTicks)
            .FirstOrDefault();
        if (widest is null)
        {
            return;
        }

        // The bank that is further from zero is drawn first.
        var used = widest.InputEvidenceReferences.Select(static r => r.AppendIndex).ToHashSet();
        decimal Total(string bank) => report.DecodedMeasurements
            .Where(m => used.Contains(m.EvidenceReference?.AppendIndex) && m.SignalId.EndsWith(bank, StringComparison.Ordinal) && m.Value is not null)
            .Sum(static m => DerivedInputReading.TryToDecimal(m.Value!.Value, out decimal n) ? n : 0m);
        bool secondFirst = Math.Abs(Total("fuel_trim_bank2")) > Math.Abs(Total("fuel_trim_bank1"));
        string first = secondFirst ? "bank2" : "bank1", other = secondFirst ? "bank1" : "bank2";
        add(KeyMomentKind.WidestFuelTrimSplit, "Widest fuel trim difference between banks",
            string.Create(CultureInfo.InvariantCulture, $"{widest.Value:0.##} % between the total trims."),
            widest.ClockSegmentId, widest.TimestampTicks, KeyMomentSeverity.Info,
            [$"obd.long_term_fuel_trim_{first}", $"obd.long_term_fuel_trim_{other}",
             $"obd.short_term_fuel_trim_{first}", $"obd.short_term_fuel_trim_{other}"]);
    }

    /// <summary>One moment for each rule and module: the first of its readings in this recording.</summary>
    private static void AddFindings(
        DiagnosticInvestigationReport report,
        List<(string Signal, decimal Value, int Segment, long Ticks, long? Append)> readings,
        Action<KeyMomentKind, string, string, int?, long?, KeyMomentSeverity, IEnumerable<string>> add)
    {
        var findings = report.ProductionRules is { } rules ? rules.Findings : ImmutableArray<ProductionDiagnosticFinding>.Empty;
        foreach (var rule in findings.GroupBy(static f => (f.RuleId, f.SourceEcu)))
        {
            var evidence = rule
                .SelectMany(static f => f.EvidenceReferences.Select(r => (Finding: f, Reference: r)))
                .Where(e => e.Reference.SessionId == report.SessionId && e.Reference.ClockSegmentId == e.Finding.ClockSegmentId
                    && e.Reference.TimestampTicks.HasValue)
                .OrderBy(static e => e.Finding.ClockSegmentId).ThenBy(static e => e.Reference.TimestampTicks)
                .ToList();
            if (evidence.Count == 0)
            {
                continue;
            }

            (ProductionDiagnosticFinding finding, DiagnosticEvidenceReference first) = evidence[0];
            var appends = finding.EvidenceReferences.Where(r => r.SessionId == report.SessionId).Select(static r => r.AppendIndex).ToHashSet();
            add(KeyMomentKind.RuleFinding, finding.Title, finding.Summary, first.ClockSegmentId, first.TimestampTicks, KeyMomentSeverity.Caution,
                readings.Where(r => appends.Contains(r.Append))
                    .OrderBy(r => r.Append == first.AppendIndex ? 0 : 1)
                    .Select(static r => r.Signal));
        }
    }

    private static void AddFaultCodes(
        DiagnosticInvestigationReport report,
        Action<KeyMomentKind, string, string, int?, long?, KeyMomentSeverity, IEnumerable<string>> add)
    {
        foreach (var code in report.ReportedDtcs.GroupBy(static d => (d.DisplayCode, d.ReportingEcu)))
        {
            DiagnosticEvidenceReference? first = code.Select(static d => d.EvidenceReference)
                .Where(static r => r is { ClockSegmentId: not null, TimestampTicks: not null })
                .OrderBy(static r => r!.ClockSegmentId).ThenBy(static r => r!.TimestampTicks)
                .FirstOrDefault();
            if (first is not null)
            {
                add(KeyMomentKind.FaultCodeStored, $"Fault code {code.Key.DisplayCode}",
                    $"First reply with this code, from {code.Key.ReportingEcu ?? "an unnamed module"}. The fault may be older.",
                    first.ClockSegmentId, first.TimestampTicks, KeyMomentSeverity.Fault, []);
            }
        }
    }
}
