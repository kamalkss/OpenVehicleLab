using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>A recorded answer to a service 21 or 22 read: the data after the identifier.</summary>
public sealed record ObservedResponse(string Module, byte Service, ushort Identifier, int ClockSegmentId, long Ticks, ImmutableArray<byte> Data);

/// <summary>A place in an answer that moves like a known reading. It still needs a person or a second anchor.</summary>
public sealed record IsoTpCandidate(
    string Module,
    byte Service,
    ushort Identifier,
    int ByteOffset,
    int BitLength,
    bool IsLittleEndian,
    bool IsSigned,
    string ReferenceSignal,
    decimal RSquared,
    decimal Scale,
    decimal Offset,
    int PairedSamples)
{
    public bool IsStrongLinear => RSquared >= 0.9999m;

    public string Status { get; } = "candidate_unverified";
}

/// <summary>CAR-28: fits bytes of recorded service 21 and 22 answers against Mode 01 readings of the same clock segment.</summary>
public static class IsoTpCaptureCorrelator
{
    private const int MaxIdentifiers = 256;
    private const int MaxResponsesEach = 5000;
    private const int MaxBytes = 128;

    public static ImmutableArray<IsoTpCandidate> Correlate(
        IEnumerable<ObservedResponse> responses,
        ImmutableArray<ReferenceSample> references,
        IReadOnlyDictionary<int, long> tickRates,
        CanSignalSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(responses);
        ArgumentNullException.ThrowIfNull(tickRates);
        CanSignalSearchOptions limits = options ?? new();
        var series = references.GroupBy(static r => (r.Signal, r.Module))
            .OrderBy(static g => g.Key.Signal, StringComparer.Ordinal).ThenBy(static g => g.Key.Module, StringComparer.Ordinal)
            .Select(static g => (g.Key.Signal, Samples: g.ToArray()))
            .ToArray();

        var found = new List<IsoTpCandidate>();
        foreach (var identifier in responses.Where(static r => r.Service is 0x21 or 0x22)
            .GroupBy(static r => (r.Module, r.Service, r.Identifier))
            .OrderBy(static g => g.Key.Module, StringComparer.Ordinal).ThenBy(static g => g.Key.Service).ThenBy(static g => g.Key.Identifier)
            .Take(MaxIdentifiers))
        {
            var bySegment = LinearScan.BySegment(identifier.Take(MaxResponsesEach).Select(static r => (r.ClockSegmentId, r.Ticks, r.Data)));
            foreach ((string signal, ReferenceSample[] samples) in series)
            {
                var pairs = LinearScan.Pair(bySegment, samples, tickRates, limits.ToleranceMilliseconds);
                found.AddRange(LinearScan.Fields(pairs, limits.MinPairedSamples, MaxBytes)
                    .Where(f => f.RSquared >= limits.MinRSquared)
                    .OrderByDescending(static f => f.RSquared).ThenBy(static f => f.Field.Bytes).ThenBy(static f => f.Field.Offset)
                    .Take(3)
                    .Select(f => new IsoTpCandidate(identifier.Key.Module, identifier.Key.Service, identifier.Key.Identifier, f.Field.Offset,
                        f.Field.Bytes * 8, f.Field.LittleEndian, f.Field.Signed, signal, f.RSquared, f.Scale, f.Offset, f.Pairs)));
            }
        }

        return
        [
            .. found.OrderByDescending(static c => c.RSquared).ThenByDescending(static c => c.PairedSamples)
                .ThenBy(static c => c.Module, StringComparer.Ordinal).ThenBy(static c => c.Identifier).ThenBy(static c => c.BitLength)
                .ThenBy(static c => c.ByteOffset).ThenBy(static c => c.ReferenceSignal, StringComparer.Ordinal)
                .Take(limits.MaxCandidatesReturned),
        ];
    }
}
