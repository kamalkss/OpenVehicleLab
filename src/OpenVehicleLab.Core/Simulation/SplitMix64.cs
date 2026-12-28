namespace OpenVehicleLab.Core.Simulation;

/// <summary>
/// Versioned deterministic SplitMix64 PRNG using explicit unsigned 64-bit wraparound arithmetic.
/// </summary>
public sealed class SplitMix64
{
    public const string AlgorithmId = "splitmix64-v1";
    private ulong _state;

    public SplitMix64(ulong seed)
    {
        _state = seed;
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// Unbiased rejection-sampled integer in [minInclusive, maxExclusive).
    /// </summary>
    public long NextInt64Range(long minInclusive, long maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExclusive),
                "maxExclusive must be strictly greater than minInclusive."
            );
        }

        ulong range = unchecked((ulong)(maxExclusive - minInclusive));
        ulong threshold = unchecked((0UL - range) % range);
        while (true)
        {
            ulong candidate = NextUInt64();
            if (candidate >= threshold)
            {
                return unchecked(minInclusive + (long)(candidate % range));
            }
        }
    }
}
