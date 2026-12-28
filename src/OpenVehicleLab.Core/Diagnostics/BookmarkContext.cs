using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One value read close to a marked moment.</summary>
/// <param name="OffsetSeconds">How long after the mark it was read. Negative is before.</param>
public sealed record BookmarkReading(string SignalId, string Name, string SourceEcu, string Value, string Unit, double OffsetSeconds);

/// <summary>What the car's main sensors showed around a marked moment. Only values that were really read, nothing in between.</summary>
public static class BookmarkContext
{
    public const double WindowSeconds = 2;

    // Load, coolant, fuel trims, engine speed, airflow, module voltage.
    private static readonly byte[] Keys = [0x0C, 0x05, 0x06, 0x07, 0x08, 0x09, 0x10, 0x04, 0x42];

    public static ImmutableArray<BookmarkReading> Near(DiagnosticInvestigationReport report, SessionEventBookmark bookmark)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(bookmark);
        long rate = (report.ClockSegments.IsDefault ? null : report.ClockSegments.FirstOrDefault(s => s.SegmentId == bookmark.ClockSegmentId))?.TickFrequencyHz ?? 0;
        if (rate <= 0)
        {
            return [];
        }

        double Offset(long ticks) => (ticks - bookmark.TimestampTicks) / (double)rate;
        bool Near(int? segment, long? ticks) => segment == bookmark.ClockSegmentId && ticks is { } at && Math.Abs(Offset(at)) <= WindowSeconds;

        var readings = ImmutableArray.CreateBuilder<BookmarkReading>();
        foreach (var sensor in report.DecodedMeasurements
            .Where(m => m.ServiceId == 0x01 && Keys.Contains(m.ParameterId) && m.Value is { IsInitialized: true }
                && m.Validity == SampleValidity.Valid && Near(m.EvidenceReference?.ClockSegmentId, m.EvidenceReference?.TimestampTicks))
            .GroupBy(static m => (Order: Array.IndexOf(Keys, m.ParameterId), m.SignalId, m.SourceEcu))
            .OrderBy(static g => g.Key.Order).ThenBy(static g => g.Key.SourceEcu, StringComparer.Ordinal))
        {
            DecodedDiagnosticMeasurement m = sensor.MinBy(m => Math.Abs(Offset(m.EvidenceReference!.TimestampTicks!.Value)))!;
            readings.Add(new BookmarkReading(m.SignalId, DiagnosticSensorCatalogBuilder.FormatSignalName(m.SignalId), m.SourceEcu ?? string.Empty,
                DiagnosticSensorCatalogBuilder.FormatFixedPoint(m.Value!.Value), m.Unit ?? string.Empty, Offset(m.EvidenceReference!.TimestampTicks!.Value)));
        }

        AdapterVoltageReading? volts = (report.AdapterVoltages.IsDefault ? [] : report.AdapterVoltages)
            .Where(v => Near(v.ClockSegmentId, v.TimestampTicks))
            .OrderBy(v => Math.Abs(Offset(v.TimestampTicks)))
            .FirstOrDefault();
        if (volts is not null)
        {
            readings.Add(new BookmarkReading("adapter.voltage", "Voltage at the adapter", string.Empty,
                DiagnosticSensorCatalogBuilder.FormatFixedPoint(volts.Volts), "V", Offset(volts.TimestampTicks)));
        }

        return readings.ToImmutable();
    }
}
