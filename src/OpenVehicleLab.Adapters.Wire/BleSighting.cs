namespace OpenVehicleLab.Adapters.Wire;

/// <summary>A Bluetooth LE device heard in the air. The address stays on this PC.</summary>
/// <param name="HasFixedAddress">False for devices that change their address, such as phones.</param>
/// <param name="Services">Only what it announced. Many adapters announce nothing.</param>
public sealed record BleSighting(
    ulong Address, bool IsRandomAddress, bool HasFixedAddress, string Name, IReadOnlyCollection<Guid> Services, int SignalDbm)
{
    /// <summary>A public address is fixed. A random one is fixed only when its two highest bits are set.</summary>
    public static bool IsFixedAddress(ulong address, bool isRandom) => !isRandom || address >> 46 == 0b11;
}
