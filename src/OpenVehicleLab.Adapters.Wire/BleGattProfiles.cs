namespace OpenVehicleLab.Adapters.Wire;

/// <summary>One reviewed Bluetooth LE serial service: where commands are written and where replies arrive.</summary>
public sealed record BleGattProfile(string Name, Guid Service, Guid Notify, Guid Write);

/// <summary>
/// The only Bluetooth LE services the app will ever write to. The short numbers are used by many products, so a match
/// means "may be an ELM adapter", and the adapter check decides.
/// </summary>
public static class BleGattProfiles
{
    public static IReadOnlyList<BleGattProfile> All { get; } = Array.AsReadOnly<BleGattProfile>(
    [
        new("FFF0", Short(0xFFF0), Short(0xFFF1), Short(0xFFF2)),
        new("FFE0", Short(0xFFE0), Short(0xFFE1), Short(0xFFE1)),
        new("18F0", Short(0x18F0), Short(0x2AF0), Short(0x2AF1)),
        new(
            "Nordic UART",
            new Guid("6e400001-b5a3-f393-e0a9-e50e24dcca9e"),
            new Guid("6e400003-b5a3-f393-e0a9-e50e24dcca9e"),
            new Guid("6e400002-b5a3-f393-e0a9-e50e24dcca9e")),
    ]);

    /// <summary>The first reviewed profile the device offers, in table order; null when it offers none.</summary>
    public static BleGattProfile? Find(IReadOnlyCollection<Guid> services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return All.FirstOrDefault(p => services.Contains(p.Service));
    }

    private static Guid Short(ushort number) => new($"0000{number:x4}-0000-1000-8000-00805f9b34fb");
}
