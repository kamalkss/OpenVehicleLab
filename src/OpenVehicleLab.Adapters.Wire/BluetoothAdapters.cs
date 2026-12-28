using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>A classic Bluetooth device as Windows reports it. The address stays on this PC.</summary>
public sealed record BluetoothDeviceSeen(ulong Address, string Name, bool Paired, bool Nearby);

/// <summary>One row of the search result: a device, and its COM port when Windows made one.</summary>
public sealed record BluetoothAdapterChoice(string Name, bool Paired, bool Nearby, string? PortName)
{
    public bool CanConnect => Paired && PortName is not null;

    public string Description
    {
        get
        {
            string state = !Paired ? "nearby, not paired: pair it in Windows first"
                : PortName is null ? "paired, but Windows made no COM port for it"
                : $"paired, {PortName}";
            return $"{Name}  ({state})";
        }
    }
}

/// <summary>What an adapter said about itself when checked. Each part is the adapter's own claim.</summary>
/// <param name="Chip">The chip's own name for itself, not asked of a classic Bluetooth adapter. Null when not asked or not known.</param>
public sealed record AdapterCheck(string Name, string? Identity, double? Volts, bool AdaptiveTiming, string? Chip = null)
{
    /// <summary>For an adapter that is not asked with text commands: what to show instead.</summary>
    public string? CustomSummary { get; init; }

    public string Summary =>
        CustomSummary ??
        $"The adapter calls itself \"{Name}\"." + Environment.NewLine +
        $"Identity (ATI): {Identity ?? "not available"}" + Environment.NewLine +
        (Chip is null ? string.Empty : $"Chip (STI): {Chip}" + Environment.NewLine) +
        $"Battery voltage: {(Volts is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) + " V (compare with a meter)" : "not available")}" + Environment.NewLine +
        $"Automatic timing: {(AdaptiveTiming ? "accepted" : "not available")}" + Environment.NewLine +
        "Clones often claim a version they do not fully support.";
}

/// <summary>Matches Bluetooth devices to their serial ports, and identifies an adapter. Searching opens nothing.</summary>
public static class BluetoothAdapters
{
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(8);
    private const int MaxReplyChars = 512;

    /// <summary>What a reviewed adapter family says after a reset. It is the adapter's own claim, never proof.</summary>
    private static readonly string[] KnownBanners = ["ELM327", "STN1", "STN2", "OBDLink"];

    public static bool IsBluetoothPort(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        return instanceId.StartsWith(@"BTHENUM\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The remote device's address from a Bluetooth port's instance id (<c>...&amp;0&amp;AABBCCDDEEFF_C00000000</c>);
    /// null for anything else, including the incoming ports Windows creates with an all-zero address.
    /// </summary>
    public static ulong? TryGetRemoteAddress(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        if (!IsBluetoothPort(instanceId))
        {
            return null;
        }

        string tail = instanceId[(instanceId.LastIndexOf('&') + 1)..];
        int underscore = tail.IndexOf('_', StringComparison.Ordinal);
        return underscore == 12 &&
            ulong.TryParse(tail.AsSpan(0, 12), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address) &&
            address != 0
                ? address
                : null;
    }

    /// <summary>Paired devices first, then by name.</summary>
    public static IReadOnlyList<BluetoothAdapterChoice> Match(
        IEnumerable<BluetoothDeviceSeen> devices,
        IEnumerable<PnpPortInventoryEntry> ports)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(ports);
        ILookup<ulong, string> byAddress = ports
            .Select(p => (Address: TryGetRemoteAddress(p.InstanceId), p.PortName))
            .Where(p => p.Address is not null)
            .ToLookup(p => p.Address!.Value, p => p.PortName);

        return
        [
            .. devices
                .Select(d => new BluetoothAdapterChoice(
                    string.IsNullOrWhiteSpace(d.Name) ? "Unnamed device" : d.Name,
                    d.Paired,
                    d.Nearby,
                    d.Paired ? byAddress[d.Address].Order(StringComparer.Ordinal).FirstOrDefault() : null))
                .OrderByDescending(c => c.Paired)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// Resets the adapter and returns what it calls itself. That text is the adapter's own claim: clones often
    /// report a version they do not implement.
    /// </summary>
    /// <exception cref="IOException">It did not answer like an ELM327-type adapter.</exception>
    public static async Task<string> IdentifyAsync(IElmTextTransport link, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(link);
        string banner = await AskAsync(link, "ATZ", timeout ?? ReplyTimeout, cancellationToken).ConfigureAwait(false);
        string? name = banner
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(line => !string.Equals(line, "ATZ", StringComparison.OrdinalIgnoreCase));
        if (name is null || !KnownBanners.Any(known => name.Contains(known, StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnknownAnswerException("The device answered, but not like an ELM327/STN adapter.");
        }

        string echo = await AskAsync(link, "ATE0", timeout ?? ReplyTimeout, cancellationToken).ConfigureAwait(false);
        return echo.Contains("OK", StringComparison.OrdinalIgnoreCase)
            ? new string([.. name.Where(c => !char.IsControl(c)).Take(64)])
            : throw new IOException("The adapter did not accept a basic setup command.");
    }

    /// <summary>
    /// Identifies the adapter, then asks its identity, the voltage on its socket pin and whether it accepts automatic
    /// timing. A command it does not know is "not available". None of these is sent to the car.
    /// </summary>
    /// <exception cref="IOException">It did not answer like an ELM327-type adapter, or stopped answering.</exception>
    public static async Task<AdapterCheck> CheckAsync(IElmTextTransport link, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        string name = await IdentifyAsync(link, cancellationToken, timeout).ConfigureAwait(false);
        return await DescribeAsync(link, name, askChip: false, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The rest of the check, once the adapter has said its name.</summary>
    internal static async Task<AdapterCheck> DescribeAsync(
        IElmTextTransport link, string name, bool askChip, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        TimeSpan limit = timeout ?? ReplyTimeout;
        string identity = LastLine(await AskAsync(link, "ATI", limit, cancellationToken).ConfigureAwait(false), "ATI");
        string chip = askChip ? LastLine(await AskAsync(link, "STI", limit, cancellationToken).ConfigureAwait(false), "STI") : string.Empty;
        string voltage = LastLine(await AskAsync(link, "ATRV", limit, cancellationToken).ConfigureAwait(false), "ATRV");
        string timing = LastLine(await AskAsync(link, "ATAT1", limit, cancellationToken).ConfigureAwait(false), "ATAT1");

        double? volts = voltage.EndsWith("V", StringComparison.OrdinalIgnoreCase)
            && double.TryParse(
                voltage.AsSpan(0, voltage.Length - 1),
                NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                CultureInfo.InvariantCulture,
                out double parsed)
            && parsed is > 0 and < 100
                ? parsed
                : null;
        return new AdapterCheck(
            name,
            identity is "" or "?" ? null : identity,
            volts,
            string.Equals(timing, "OK", StringComparison.OrdinalIgnoreCase),
            chip is "" or "?" ? null : chip);
    }

    /// <summary>The device did answer, but not with a known adapter name.</summary>
    internal sealed class UnknownAnswerException(string message) : IOException(message);

    private static string LastLine(string reply, string command)
    {
        string? line = reply
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => !string.Equals(l, command, StringComparison.OrdinalIgnoreCase));
        return line is null ? string.Empty : new string([.. line.Where(c => !char.IsControl(c)).Take(64)]);
    }

    private static async Task<string> AskAsync(IElmTextTransport link, string command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(timeout);
        var reply = new StringBuilder();
        try
        {
            await link.WriteCommandAsync(command + "\r", limited.Token).ConfigureAwait(false);
            while (reply.Length <= MaxReplyChars)
            {
                string chunk = await link.ReadChunkAsync(limited.Token).ConfigureAwait(false)
                    ?? throw new IOException("The adapter link closed.");
                reply.Append(chunk);
                int prompt = chunk.IndexOf('>', StringComparison.Ordinal);
                if (prompt >= 0)
                {
                    return reply.ToString(0, reply.Length - chunk.Length + prompt);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The adapter did not answer in time.");
        }

        throw new IOException("The adapter sent far more than expected.");
    }
}
