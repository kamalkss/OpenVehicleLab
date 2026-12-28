using System.Globalization;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>A Bluetooth LE device Windows knows about. The address and Windows id stay on this PC.</summary>
/// <param name="ArrivalStamp">Changes when the device is paired again. Null when Windows does not say.</param>
public sealed record BleInventoryEntry(string WindowsId, ulong Address, string Name, bool IsPaired, string? ArrivalStamp);

/// <summary>Lists paired devices. Implementations must never scan, connect or open anything.</summary>
public interface IBleAdapterInventoryProvider
{
    Task<IReadOnlyList<BleInventoryEntry>> ReadPairedAsync(CancellationToken cancellationToken);
}

/// <summary>The device the user chose, as it was when chosen.</summary>
/// <param name="IsFoundBySearch">The app found it in the air, so Windows need not know or have paired it.</param>
public sealed record BleEndpoint(
    string? DeviceIdentity, string WindowsId, string? ArrivalStamp, bool IsFoundBySearch = false, bool IsRandomAddress = false)
{
    private const string Prefix = @"BLE\";

    /// <summary>The address as a number. Zero when there is no identity.</summary>
    public ulong Address => DeviceIdentity is { } identity && identity.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
        ulong.TryParse(identity.AsSpan(Prefix.Length), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address)
            ? address
            : 0;

    public static BleEndpoint From(BleInventoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new BleEndpoint(Identity(entry.Address), entry.WindowsId, entry.ArrivalStamp);
    }

    /// <summary>A device whose address changes has no identity: a permission could not name it.</summary>
    public static BleEndpoint From(BleSighting sighting)
    {
        ArgumentNullException.ThrowIfNull(sighting);
        return new BleEndpoint(
            sighting.HasFixedAddress ? Identity(sighting.Address) : null,
            WindowsId: string.Empty,
            ArrivalStamp: null,
            IsFoundBySearch: true,
            sighting.IsRandomAddress);
    }

    private static string? Identity(ulong address) => address is > 0 and <= 0xFFFF_FFFF_FFFF
        ? Prefix + address.ToString("X12", CultureInfo.InvariantCulture)
        : null;
}

/// <summary>What the other end turned out to be, once connected.</summary>
public sealed record BlePeer(ulong Address, bool IsPaired, IReadOnlyCollection<Guid> Services);

/// <summary>
/// One Bluetooth LE connection. Only <see cref="BleGattElmTransport"/> may use it, because that is where commands are
/// checked. It connects once and never reconnects by itself.
/// </summary>
public interface IBleGattLink : IAsyncDisposable
{
    /// <summary>The most bytes one write may carry on this connection.</summary>
    int MaxWriteBytes { get; }

    bool IsConnected { get; }

    /// <summary>Raised when the connection is lost. It may come from any thread.</summary>
    event Action? Disconnected;

    /// <exception cref="IOException">The device could not be reached.</exception>
    Task<BlePeer> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Starts replies for this reviewed profile, and fixes it as the only place later writes can go.</summary>
    /// <exception cref="IOException">The device does not offer the profile's characteristics.</exception>
    Task SubscribeNotificationsAsync(BleGattProfile profile, Action<byte[]> onChunk, CancellationToken cancellationToken);

    Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken);
}

/// <summary>Makes an unconnected link. Called only after the open was allowed.</summary>
public interface IBleGattLinkFactory
{
    IBleGattLink Create(BleEndpoint endpoint);
}

/// <summary>One device in the list, and why it can or cannot be used.</summary>
/// <param name="LooksLikeAdapter">A guess from its name or services. Only the adapter check can tell.</param>
public sealed record BleAdapterChoice(string Name, BleEndpoint Endpoint, OpenDenialReason Problem, bool LooksLikeAdapter = false)
{
    public bool CanConnect => Problem == OpenDenialReason.None;

    public string Description => $"{Name}  (" + Problem switch
    {
        OpenDenialReason.None when Endpoint.IsFoundBySearch => LooksLikeAdapter ? "nearby, may be an OBD adapter" : "nearby, does not look like an OBD adapter",
        OpenDenialReason.None => "paired",
        OpenDenialReason.NotPaired => "not paired",
        OpenDenialReason.IdentityUnavailable => "it has no fixed address: cannot be used",
        OpenDenialReason.ArrivalUnavailable => "Windows did not report when it was paired: cannot be used",
        _ => "Windows lists it more than once: cannot be used",
    } + ")";
}
