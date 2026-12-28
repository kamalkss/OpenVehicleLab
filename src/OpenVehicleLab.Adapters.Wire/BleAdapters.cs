using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using Selector = OpenVehicleLab.Adapters.Wire.BleAcquisitionHost.BleEndpointSelector;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>Finds Bluetooth LE devices and checks an adapter. Finding connects to nothing.</summary>
public static class BleAdapters
{
    private const string DeviceNodePrefix = @"BTHLE\DEV_";
    private const int MaxNameLength = 40;

    /// <summary>Words in the names of common OBD adapters. They only change the order of the list.</summary>
    private static readonly string[] AdapterWords = ["obd", "elm327", "vlink", "v-link", "vgate", "icar", "veepeak", "viecar", "carista", "lelink"];

    /// <summary>
    /// The address in the id Windows gives a paired LE device (<c>BTHLE\DEV_AABBCCDDEEFF\...</c>); null for anything else.
    /// </summary>
    public static ulong? TryGetAddress(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        return instanceId.StartsWith(DeviceNodePrefix, StringComparison.OrdinalIgnoreCase) &&
            instanceId.Length > DeviceNodePrefix.Length + 12 &&
            instanceId[DeviceNodePrefix.Length + 12] == '\\' &&
            ulong.TryParse(
                instanceId.AsSpan(DeviceNodePrefix.Length, 12),
                System.Globalization.NumberStyles.AllowHexSpecifier,
                System.Globalization.CultureInfo.InvariantCulture,
                out ulong address) &&
            address != 0
                ? address
                : null;
    }

    /// <summary>Usable devices first, then by name. Any paired LE device is listed; Windows cannot say which are adapters.</summary>
    public static async Task<IReadOnlyList<BleAdapterChoice>> ListAsync(IBleAdapterInventoryProvider inventory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        IReadOnlyList<BleInventoryEntry> entries = await inventory.ReadPairedAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. entries
                .Select(e => new BleAdapterChoice(
                    string.IsNullOrWhiteSpace(e.Name) ? "Unnamed device" : e.Name, BleEndpoint.From(e), Selector.ProblemWith(e, entries)))
                .OrderByDescending(static c => c.CanConnect)
                .ThenBy(static c => c.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// Searches the air and adds the paired devices, because a paired adapter may be silent. Usable ones that look like an
    /// adapter come first, the nearest of them on top. A device that is both is listed once, as paired.
    /// </summary>
    public static async Task<BleSearchResult> SearchAsync(
        IBleAdapterInventoryProvider inventory, IBleScanner scanner, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        IReadOnlyList<BleAdapterChoice> paired = await ListAsync(inventory, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<BleSighting> seen = await scanner.SearchAsync(duration, cancellationToken).ConfigureAwait(false);
        ILookup<ulong, BleSighting> byAddress = seen.ToLookup(static s => s.Address);

        var found = new List<(BleAdapterChoice Choice, int Signal)>();
        foreach (BleAdapterChoice known in paired)
        {
            BleSighting[] heard = [.. byAddress[known.Endpoint.Address]];
            found.Add((
                known with { LooksLikeAdapter = LooksLikeAdapter(known.Name, heard.SelectMany(static s => s.Services)) },
                heard.Select(static s => s.SignalDbm).DefaultIfEmpty(int.MinValue).Max()));
        }

        var listed = paired.Select(static p => p.Endpoint.Address).ToHashSet();
        int hidden = 0;
        foreach (BleSighting sighting in seen.Where(s => !listed.Contains(s.Address)))
        {
            string name = Clean(sighting.Name);
            bool likely = LooksLikeAdapter(name, sighting.Services);
            if (name.Length == 0 && !likely)
            {
                hidden++;
                continue;
            }

            var endpoint = BleEndpoint.From(sighting);
            found.Add((
                new BleAdapterChoice(
                    name.Length == 0 ? "Unnamed device" : name,
                    endpoint,
                    endpoint.DeviceIdentity is null ? OpenDenialReason.IdentityUnavailable : OpenDenialReason.None,
                    likely),
                sighting.SignalDbm));
        }

        return new BleSearchResult(
            [
                .. found
                    .OrderByDescending(static f => f.Choice.CanConnect)
                    .ThenByDescending(static f => f.Choice.LooksLikeAdapter)
                    .ThenByDescending(static f => f.Signal)
                    .ThenBy(static f => f.Choice.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(static f => f.Choice),
            ],
            hidden);
    }

    /// <summary>Whether a device's name is like that of a common OBD adapter. Anybody can choose a name, so it proves nothing.</summary>
    public static bool HasAdapterName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return AdapterWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static bool LooksLikeAdapter(string name, IEnumerable<Guid> services) =>
        HasAdapterName(name) ||
        BleGattProfiles.Find([.. services]) is not null;

    /// <summary>Anybody nearby can choose a name, so only plain, short text is shown.</summary>
    private static string Clean(string name)
    {
        string plain = string.Concat(name.Where(static c =>
            char.IsLetterOrDigit(c) || char.IsPunctuation(c) || char.IsSymbol(c) || c == ' ')).Trim();
        return plain.Length > MaxNameLength ? plain[..MaxNameLength] : plain;
    }

    /// <summary>Asks the adapter for its name, chip, voltage and timing. None of it is sent to the car.</summary>
    /// <exception cref="IOException">It did not answer like an ELM327-type adapter, or stopped answering.</exception>
    public static async Task<AdapterCheck> CheckAsync(IElmTextTransport link, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        string name = await BluetoothAdapters.IdentifyAsync(link, cancellationToken, timeout).ConfigureAwait(false);
        return await BluetoothAdapters.DescribeAsync(link, name, askChip: true, timeout, cancellationToken).ConfigureAwait(false);
    }
}
