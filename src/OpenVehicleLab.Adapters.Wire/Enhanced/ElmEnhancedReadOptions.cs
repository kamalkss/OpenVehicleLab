namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>How an ELM adapter is set up for reading other modules. It changes no limit on what may be asked.</summary>
public sealed record ElmEnhancedReadOptions
{
    /// <summary>The most fault codes of one module whose saved records are read.</summary>
    public const int MaxFollowedDtcs = 16;

    private readonly uint _canBaud = 500_000;
    private readonly TimeSpan _commandTimeout = TimeSpan.FromSeconds(5);
    private readonly int _maxDtcs = MaxFollowedDtcs;

    /// <summary>The car's CAN speed. An ELM327 has fixed protocols for these two only.</summary>
    public uint CanBaud
    {
        get => _canBaud;
        init => _canBaud = value is 500_000 or 250_000
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Only 500000 and 250000 bit/s are allowed.");
    }

    /// <summary>How long the adapter may take to finish one reply.</summary>
    public TimeSpan CommandTimeout
    {
        get => _commandTimeout;
        init => _commandTimeout = value > TimeSpan.Zero && value <= TimeSpan.FromSeconds(30)
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The time limit must be above zero and at most 30 s.");
    }

    public int MaxDtcsPerModule
    {
        get => _maxDtcs;
        init => _maxDtcs = value is >= 1 and <= MaxFollowedDtcs
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, $"From 1 to {MaxFollowedDtcs}.");
    }

    public Func<DateTimeOffset> Clock { get; init; } = static () => DateTimeOffset.UtcNow;
}
