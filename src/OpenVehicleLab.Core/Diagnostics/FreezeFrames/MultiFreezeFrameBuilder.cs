using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.FreezeFrames;

/// <summary>
/// Puts two or more saved records of a code side by side: snapshot records (UDS 0x19 0x04) or service 02 frames. The two
/// kinds number their records separately, so they are never mixed. A record read twice counts as last read.
/// </summary>
public static class MultiFreezeFrameBuilder
{
    public static ImmutableArray<MultiFreezeFrameTimeline> Build(DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var snapshots = report.DtcRecords.IsDefault ? [] : report.DtcRecords
            .Where(static r => r.SubFunction == 0x04)
            .Select(static r => (Service: 0x19, r.SourceEcu, r.DisplayCode, Number: r.RecordNumber,
                Readings: r.Values.SelectMany(static v => v.Decoded)));
        var frames = report.FreezeFrameAssociations.IsDefault ? [] : report.FreezeFrameAssociations
            .Where(static f => f.TriggeringDtc is not null && f.SourceEcu is not null)
            .Select(static f => (Service: 0x02, f.SourceEcu, f.TriggeringDtc!.DisplayCode, Number: f.FrameNumber,
                Readings: f.Measurements.AsEnumerable()));

        var timelines = ImmutableArray.CreateBuilder<MultiFreezeFrameTimeline>();
        foreach (var group in snapshots.Concat(frames).GroupBy(static r => (r.Service, r.SourceEcu, r.DisplayCode)))
        {
            var rows = new SortedDictionary<byte, FreezeFrameSnapshotRow>();
            var units = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var record in group)
            {
                var values = ImmutableSortedDictionary.CreateBuilder<string, decimal>(StringComparer.Ordinal);
                foreach (DecodedDiagnosticMeasurement reading in record.Readings)
                {
                    if (reading is { Validity: SampleValidity.Valid, Value: { IsInitialized: true, ScaleExponent: >= -18 and <= 9 } value }
                        && !values.ContainsKey(reading.SignalId))
                    {
                        values.Add(reading.SignalId, ToDecimal(value));
                        units.TryAdd(reading.SignalId, reading.Unit);
                    }
                }

                rows[record.Number] = new FreezeFrameSnapshotRow(record.Number, values.ToImmutable());
            }

            if (rows.Count < 2 || units.Count == 0)
            {
                continue;
            }

            FreezeFrameSignalDelta[] signals =
            [
                .. units.OrderBy(static u => u.Key, StringComparer.Ordinal).Select(unit => new FreezeFrameSignalDelta(
                    unit.Key,
                    unit.Value,
                    rows.Values.Where(r => r.Values.ContainsKey(unit.Key))
                        .ToImmutableSortedDictionary(static r => r.RecordNumber, r => r.Values[unit.Key]))),
            ];
            timelines.Add(new MultiFreezeFrameTimeline(group.Key.SourceEcu, group.Key.DisplayCode, [.. rows.Values], [.. signals]));
        }

        return timelines.ToImmutable();
    }

    private static decimal ToDecimal(FixedPointValue value)
    {
        decimal result = value.Mantissa;
        for (int i = 0; i < value.ScaleExponent; i++)
        {
            result *= 10m;
        }

        for (int i = 0; i > value.ScaleExponent; i--)
        {
            result /= 10m;
        }

        return result;
    }
}
