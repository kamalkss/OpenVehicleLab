using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>One CAN data frame of a recording.</summary>
public sealed record CanSignalFrame(uint CanId, bool IsExtended, int ClockSegmentId, long Ticks, ImmutableArray<byte> Data);

public sealed record CanSignalSearchOptions
{
    public int ToleranceMilliseconds { get; init; } = 250;

    public int MinPairedSamples { get; init; } = 8;

    public decimal MinRSquared { get; init; } = 0.9m;

    public int MaxFramesPerCanId { get; init; } = 20_000;

    public int MaxCanIds { get; init; } = 512;

    public int MaxCandidatesReturned { get; init; } = 100;
}

/// <summary>A place in a broadcast that moves like a known reading. It is a guess until someone verifies it.</summary>
public sealed record CanSignalCandidate(
    uint CanId,
    bool IsExtended,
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
    public string Status { get; } = "candidate_unverified";
}

public sealed record CanSignalSearchResult(ImmutableArray<CanSignalCandidate> Candidates, int CanIdsSearched, int CanIdsSkipped);

/// <summary>
/// CAR-28: looks in recorded broadcasts for bytes that move in a straight line with a standard reading. It reads nothing
/// from a car and never turns a candidate into a definition.
/// </summary>
public static class CanBroadcastSignalFinder
{
    private const int BestPerReferenceAndId = 3;

    public static CanSignalSearchResult Find(
        IEnumerable<CanSignalFrame> frames,
        ImmutableArray<ReferenceSample> references,
        IReadOnlyDictionary<int, long> tickRates,
        CanSignalSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(tickRates);
        CanSignalSearchOptions limits = options ?? new();

        var ids = new Dictionary<(uint Id, bool Extended), List<CanSignalFrame>>();
        var skipped = new HashSet<(uint, bool)>();
        foreach (CanSignalFrame frame in frames)
        {
            (uint, bool) key = (frame.CanId, frame.IsExtended);
            if (!ids.TryGetValue(key, out List<CanSignalFrame>? own))
            {
                if (ids.Count >= limits.MaxCanIds)
                {
                    skipped.Add(key);
                    continue;
                }

                ids[key] = own = [];
            }

            if (own.Count < limits.MaxFramesPerCanId)
            {
                own.Add(frame);
            }
        }

        var series = references.GroupBy(static r => (r.Signal, r.Module))
            .OrderBy(static g => g.Key.Signal, StringComparer.Ordinal).ThenBy(static g => g.Key.Module, StringComparer.Ordinal)
            .Select(static g => (g.Key.Signal, Samples: g.ToArray()))
            .ToArray();

        var found = new List<CanSignalCandidate>();
        foreach (((uint id, bool extended), List<CanSignalFrame> own) in ids.OrderBy(static p => p.Key.Id).ThenBy(static p => p.Key.Extended))
        {
            var bySegment = LinearScan.BySegment(own.Select(static f => (f.ClockSegmentId, f.Ticks, f.Data)));
            (bool[] counter, bool[] noisy) = Classify(bySegment.Values.Select(static s => s.Data));
            foreach ((string signal, ReferenceSample[] samples) in series)
            {
                var pairs = LinearScan.Pair(bySegment, samples, tickRates, limits.ToleranceMilliseconds);
                LinearFit[] fits = [.. LinearScan.Fields(pairs, limits.MinPairedSamples, CanRawEnvelopeV1.MaxClassicDataLength)];
                found.AddRange(fits
                    .Where(f => f.RSquared >= limits.MinRSquared && IsAllowed(f, fits, counter, noisy))
                    .OrderByDescending(static f => f.RSquared).ThenBy(static f => f.Field.Bytes).ThenBy(static f => f.Field.Offset)
                    .Take(BestPerReferenceAndId)
                    .Select(f => new CanSignalCandidate(id, extended, f.Field.Offset, f.Field.Bytes * 8, f.Field.LittleEndian, f.Field.Signed,
                        signal, f.RSquared, f.Scale, f.Offset, f.Pairs)));
            }
        }

        // Two modules can answer the same reading; only the better of two equal places is kept.
        return new(
            [
                .. found.GroupBy(static c => (c.CanId, c.IsExtended, c.ByteOffset, c.BitLength, c.IsLittleEndian, c.IsSigned, c.ReferenceSignal))
                    .Select(static g => g.OrderByDescending(static c => c.RSquared).ThenByDescending(static c => c.PairedSamples).First())
                    .OrderByDescending(static c => c.RSquared).ThenByDescending(static c => c.PairedSamples)
                    .ThenBy(static c => c.ReferenceSignal, StringComparer.Ordinal).ThenBy(static c => c.CanId).ThenBy(static c => c.BitLength)
                    .ThenBy(static c => c.ByteOffset).ThenBy(static c => c.IsLittleEndian).ThenBy(static c => c.IsSigned)
                    .Take(limits.MaxCandidatesReturned),
            ],
            ids.Count,
            skipped.Count);
    }

    /// <summary>
    /// A counter is never part of a value. A byte that jumps about like a checksum may only be the low byte of a 16-bit
    /// value, and only when it halves what the high byte alone leaves unexplained.
    /// </summary>
    private static bool IsAllowed(LinearFit fit, LinearFit[] all, bool[] counter, bool[] noisy)
    {
        ByteField field = fit.Field;
        if (counter[field.Offset] || (field.Bytes == 2 && counter[field.Offset + 1]))
        {
            return false;
        }

        if (field.Bytes == 1)
        {
            return !noisy[field.Offset];
        }

        int high = field.LittleEndian ? field.Offset + 1 : field.Offset;
        int low = field.LittleEndian ? field.Offset : field.Offset + 1;
        if (noisy[high])
        {
            return false;
        }

        decimal alone = all.Where(f => f.Field.Bytes == 1 && f.Field.Offset == high).Select(static f => f.RSquared).DefaultIfEmpty(0m).Max();
        return !noisy[low] || (1m - fit.RSquared) * 2m < 1m - alone;
    }

    private static (bool[] Counter, bool[] Noisy) Classify(IEnumerable<ImmutableArray<byte>[]> segments)
    {
        const int length = CanRawEnvelopeV1.MaxClassicDataLength;
        int[] steps = new int[length], whole = new int[length], low = new int[length], high = new int[length];
        int[] changes = new int[length], jumps = new int[length];
        foreach (ImmutableArray<byte>[] frames in segments)
        {
            for (int i = 1; i < frames.Length; i++)
            {
                for (int b = 0; b < Math.Min(frames[i].Length, frames[i - 1].Length); b++)
                {
                    int before = frames[i - 1][b], now = frames[i][b];
                    steps[b]++;
                    whole[b] += ((now - before) & 0xFF) == 1 ? 1 : 0;
                    low[b] += (((now & 0x0F) - (before & 0x0F)) & 0x0F) == 1 ? 1 : 0;
                    high[b] += (((now >> 4) - (before >> 4)) & 0x0F) == 1 ? 1 : 0;
                    if (now != before)
                    {
                        changes[b]++;
                        jumps[b] += Math.Min((now - before) & 0xFF, (before - now) & 0xFF) > 32 ? 1 : 0;
                    }
                }
            }
        }

        bool[] counter = new bool[length], noisy = new bool[length];
        for (int b = 0; b < length; b++)
        {
            counter[b] = steps[b] >= 8 && Math.Max(whole[b], Math.Max(low[b], high[b])) * 100L > steps[b] * 85L;
            noisy[b] = changes[b] >= 8 && jumps[b] * 2 > changes[b];
        }

        return (counter, noisy);
    }
}
