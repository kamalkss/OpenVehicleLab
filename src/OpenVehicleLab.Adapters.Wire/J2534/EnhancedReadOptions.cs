namespace OpenVehicleLab.Adapters.Wire;

/// <summary>How the CAN channel for reading other modules is set up. It changes no limit on what may be asked.</summary>
public sealed record EnhancedReadOptions
{
    /// <exception cref="ArgumentOutOfRangeException">The rate is not 500, 250 or 125 kbit/s.</exception>
    public EnhancedReadOptions(uint enhancedCanBaud = 500_000)
    {
        EnhancedCanBaud = enhancedCanBaud is 500_000 or 250_000 or 125_000
            ? enhancedCanBaud
            : throw new ArgumentOutOfRangeException(
                nameof(enhancedCanBaud), enhancedCanBaud, "Only 500000, 250000 and 125000 bit/s are allowed.");
    }

    public uint EnhancedCanBaud { get; }
}
