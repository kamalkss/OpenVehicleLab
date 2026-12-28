using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>A decoded standard reading that bytes of unknown meaning are compared with.</summary>
public sealed record ReferenceSample(string Signal, string? Module, int ClockSegmentId, long Ticks, decimal Value)
{
    /// <summary>The valid Mode 01 readings of the named signals, with their clock and time.</summary>
    public static ImmutableArray<ReferenceSample> From(DiagnosticInvestigationReport report, IReadOnlyCollection<string> signalIds)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(signalIds);
        var samples = ImmutableArray.CreateBuilder<ReferenceSample>();
        foreach (DecodedDiagnosticMeasurement measurement in report.DecodedMeasurements)
        {
            if (measurement is { ServiceId: 0x01, Validity: SampleValidity.Valid, Value: { } value,
                    EvidenceReference: { ClockSegmentId: { } segment, TimestampTicks: { } ticks } }
                && signalIds.Contains(measurement.SignalId)
                && Derived.DerivedInputReading.TryToDecimal(value, out decimal number))
            {
                samples.Add(new(measurement.SignalId, measurement.SourceEcu, segment, ticks, number));
            }
        }

        return samples.ToImmutable();
    }
}

/// <summary>Where a value sits in the bytes.</summary>
internal readonly record struct ByteField(int Offset, int Bytes, bool LittleEndian, bool Signed)
{
    public int Read(ImmutableArray<byte> data)
    {
        if (Bytes == 1)
        {
            return Signed ? (sbyte)data[Offset] : data[Offset];
        }

        int raw = LittleEndian ? data[Offset] | (data[Offset + 1] << 8) : (data[Offset] << 8) | data[Offset + 1];
        return Signed ? (short)raw : raw;
    }
}

internal readonly record struct LinearFit(ByteField Field, decimal RSquared, decimal Scale, decimal Offset, int Pairs);

/// <summary>Straight-line fits of byte fields against reference readings, in exact decimal arithmetic.</summary>
internal static class LinearScan
{
    private const int MaxReferences = 2000;

    /// <summary>Each reference reading with the closest bytes of the same clock segment, when within the tolerance.</summary>
    public static List<(ImmutableArray<byte> Data, decimal Value)> Pair(
        IReadOnlyDictionary<int, (long[] Ticks, ImmutableArray<byte>[] Data)> bySegment,
        IEnumerable<ReferenceSample> references,
        IReadOnlyDictionary<int, long> tickRates,
        int toleranceMilliseconds)
    {
        var pairs = new List<(ImmutableArray<byte>, decimal)>();
        foreach (ReferenceSample reference in references.Take(MaxReferences))
        {
            if (!bySegment.TryGetValue(reference.ClockSegmentId, out var segment)
                || !tickRates.TryGetValue(reference.ClockSegmentId, out long rate) || rate <= 0)
            {
                continue;
            }

            int at = Array.BinarySearch(segment.Ticks, reference.Ticks);
            if (at < 0)
            {
                at = ~at;
                if (at == segment.Ticks.Length || (at > 0 && reference.Ticks - segment.Ticks[at - 1] <= segment.Ticks[at] - reference.Ticks))
                {
                    at--;
                }
            }

            if (Math.Abs((decimal)segment.Ticks[at] - reference.Ticks) * 1000 <= (decimal)rate * toleranceMilliseconds)
            {
                pairs.Add((segment.Data[at], reference.Value));
            }
        }

        return pairs;
    }

    public static Dictionary<int, (long[] Ticks, ImmutableArray<byte>[] Data)> BySegment(IEnumerable<(int Segment, long Ticks, ImmutableArray<byte> Data)> items) =>
        items.GroupBy(static i => i.Segment).ToDictionary(static g => g.Key, static g =>
        {
            var sorted = g.OrderBy(static i => i.Ticks).ToArray();
            return (sorted.Select(static i => i.Ticks).ToArray(), sorted.Select(static i => i.Data).ToArray());
        });

    /// <summary>Every 8-bit and 16-bit field, signed and unsigned, that both fits and moves.</summary>
    public static IEnumerable<LinearFit> Fields(List<(ImmutableArray<byte> Data, decimal Value)> pairs, int minPairs, int maxBytes)
    {
        if (pairs.Count < minPairs)
        {
            yield break;
        }

        int length = Math.Min(maxBytes, pairs.Min(static p => p.Data.Length));
        for (int offset = 0; offset < length; offset++)
        {
            foreach ((int bytes, bool little) in new[] { (1, false), (2, false), (2, true) })
            {
                if (offset + bytes > length)
                {
                    continue;
                }

                // Without a set top bit the signed reading is the same numbers again.
                bool negative = pairs.Any(p => (p.Data[little ? offset + bytes - 1 : offset] & 0x80) != 0);
                for (int signed = 0; signed < (negative ? 2 : 1); signed++)
                {
                    var field = new ByteField(offset, bytes, little, signed == 1);
                    if (Fit(field, pairs) is { } fit)
                    {
                        yield return fit;
                    }
                }
            }
        }
    }

    private static LinearFit? Fit(ByteField field, List<(ImmutableArray<byte> Data, decimal Value)> pairs)
    {
        try
        {
            decimal n = pairs.Count, x = 0, y = 0, xx = 0, yy = 0, xy = 0;
            foreach ((ImmutableArray<byte> data, decimal value) in pairs)
            {
                decimal raw = field.Read(data);
                x += raw;
                y += value;
                xx += raw * raw;
                yy += value * value;
                xy += raw * value;
            }

            decimal sxx = (n * xx) - (x * x), syy = (n * yy) - (y * y), sxy = (n * xy) - (x * y);
            if (sxx <= 0 || syy <= 0)
            {
                return null;
            }

            // R² = Sxy² / (Sxx·Syy), taken as two quotients so that the product cannot overflow.
            decimal scale = sxy / sxx;
            decimal squared = scale * (sxy / syy);
            return new(field, Math.Round(squared, 6), Math.Round(scale, 9), Math.Round((y - (scale * x)) / n, 6), pairs.Count);
        }
        catch (OverflowException)
        {
            return null; // A reference far outside what a car reports.
        }
    }
}
