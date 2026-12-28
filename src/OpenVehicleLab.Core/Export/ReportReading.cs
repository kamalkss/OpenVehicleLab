using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Export;

/// <summary>One analysed reading. The CSV rows and the graphs are both made from this list, so they cannot differ.</summary>
/// <param name="Seconds">Time on the recording's own clock. Null when it has no usable clock.</param>
/// <param name="Text">The value as shown. Empty when the reply held no usable value.</param>
/// <param name="Number">The value for a graph. Null for words and unusable replies.</param>
internal sealed record ReportReading(
    double? Seconds,
    int? ClockSegment,
    bool IsFreezeFrame,
    string Sensor,
    string Module,
    string Text,
    double? Number,
    string Unit,
    string State,
    long? AppendIndex)
{
    /// <summary>The unit of a value in words.</summary>
    public const string StateUnit = "state";

    private const byte FreezeFrameService = 0x02;
    private const byte VehicleInformationService = 0x09;

    public static ImmutableArray<ReportReading> From(DiagnosticInvestigationReport report)
    {
        var clocks = new Clocks(report);
        var readings = new List<ReportReading>();

        // The oxygen sensor list below holds the numbers of these replies.
        var oxygen = Each(report.OxygenSensorReadings).Select(static o => (o.SourceEcu, o.ServiceId, o.ParameterId, o.FrameNumber)).ToHashSet();
        foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
        {
            if (m.ServiceId == VehicleInformationService
                || (m.Value is null && oxygen.Contains((m.SourceEcu, m.ServiceId, m.ParameterId, m.FrameNumber))))
            {
                continue;
            }

            FixedPointValue? value = m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true } v ? v : null;
            string? words = value is null ? DiagnosticSensorCatalogBuilder.DescribeState(m) : null;
            readings.Add(Create(
                clocks, m.EvidenceReference, m.ServiceId, DiagnosticSensorCatalogBuilder.NameSensor(m, words), m.SourceEcu, value,
                words is null ? m.Unit : StateUnit, words is null ? m.Validity : SampleValidity.Valid, words));
        }

        foreach (ObdMonitorStatus m in Each(report.MonitorStatuses))
        {
            bool readable = ObdStatusText.TryDescribe(0x01, m.RawStatusBytes.AsSpan(), out string? words);
            readings.Add(Create(
                clocks, m.EvidenceReference, 0x01, DiagnosticSensorCatalogBuilder.MonitorStatusName, m.SourceEcu, null,
                StateUnit, readable ? SampleValidity.Valid : SampleValidity.Invalid, words));
        }

        foreach (ObdFuelSystemStatus f in Each(report.FuelSystemStatuses))
        {
            readings.Add(Create(
                clocks, f.EvidenceReference, f.ServiceId, DiagnosticSensorCatalogBuilder.FuelSystemStatusName, f.SourceEcu, null,
                StateUnit, SampleValidity.Valid, DiagnosticSensorCatalogBuilder.DescribeFuelSystem(f)));
        }

        foreach (ObdOxygenSensorReading o in Each(report.OxygenSensorReadings))
        {
            string name = o.Kind == ObdOxygenSensorKind.NarrowbandVoltageAndTrim
                ? $"Oxygen sensor bank {o.ConventionalBank} sensor {o.ConventionalSensor}"
                : $"Wideband A/F bank {o.ConventionalBank} sensor {o.ConventionalSensor} ({(o.Kind == ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage ? "λ / V" : "λ / mA")})";
            foreach ((string quantity, FixedPointValue? value, string unit) in new[]
            {
                ("voltage", o.VoltageVolts, "V"),
                ("fuel trim", o.ShortTermFuelTrimPercent, "%"),
                ("lambda", o.EquivalenceRatioLambda, "ratio"),
                ("current", o.CurrentMilliAmps, "mA"),
            })
            {
                if (value is not null)
                {
                    readings.Add(Create(clocks, o.EvidenceReference, o.ServiceId, $"{name}, {quantity}", o.SourceEcu, value, unit, SampleValidity.Valid, null));
                }
            }
        }

        foreach (ImportedMeasurementObservation i in Each(report.ImportedMeasurements))
        {
            var reference = new DiagnosticEvidenceReference(null, i.AppendIndex, i.ClockSegmentId, i.TimestampTicks, null, null, string.Empty, false);
            FixedPointValue? value = i.Validity == SampleValidity.Valid && i.Value is { IsInitialized: true } v ? v : null;
            readings.Add(Create(clocks, reference, 0, DiagnosticSensorCatalogBuilder.FormatSignalName(i.SignalId), null, value, i.Unit, i.Validity, null));
        }

        // In the order they were saved. Sorting is stable, so the values of one reply stay together.
        return [.. readings.OrderBy(static r => r.AppendIndex ?? long.MaxValue)];
    }

    private static ReportReading Create(
        Clocks clocks, DiagnosticEvidenceReference? reference, byte service, string sensor, string? module,
        FixedPointValue? value, string? unit, SampleValidity validity, string? words) => new(
            clocks.Seconds(reference),
            reference?.ClockSegmentId,
            service == FreezeFrameService,
            sensor,
            ShareSafeSummary.Module(module),
            value is { } shown ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(shown) : words ?? string.Empty,
            value is { } number ? DiagnosticSensorCatalogBuilder.ToDouble(number) : null,
            unit ?? string.Empty,
            validity switch
            {
                SampleValidity.Valid => "valid",
                SampleValidity.Missing => "missing",
                SampleValidity.Timeout => "no answer",
                SampleValidity.Error => "error",
                _ => "invalid",
            },
            reference?.AppendIndex);

    private static ImmutableArray<T> Each<T>(ImmutableArray<T> items) => items.IsDefault ? [] : items;

    /// <summary>Turns ticks into seconds. A wall clock starts at zero, so no date or time of day is given away.</summary>
    private sealed class Clocks
    {
        private readonly Dictionary<int, (long Start, long Frequency)> _segments = [];

        public Clocks(DiagnosticInvestigationReport report)
        {
            foreach (ClockSegment segment in Each(report.ClockSegments).Where(static s => s.ClockKind != "import-no-time" && s.TickFrequencyHz > 0))
            {
                long start = segment.ClockKind == "import-wall-clock-unspecified-tz"
                    ? Each(report.ImportedMeasurements).Where(m => m.ClockSegmentId == segment.SegmentId).Select(static m => m.TimestampTicks).DefaultIfEmpty().Min()
                    : 0;
                _segments[segment.SegmentId] = (start, segment.TickFrequencyHz);
            }
        }

        public double? Seconds(DiagnosticEvidenceReference? reference) =>
            reference is { ClockSegmentId: int id, TimestampTicks: long ticks } && _segments.TryGetValue(id, out (long Start, long Frequency) clock)
                ? (ticks - clock.Start) / (double)clock.Frequency
                : null;
    }
}
