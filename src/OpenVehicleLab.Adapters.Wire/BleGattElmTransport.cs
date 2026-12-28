using System.Text;
using System.Threading.Channels;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Text link to a Bluetooth LE adapter. Only the two open methods create one, so nothing is ever connected without a
/// current local grant for the exact adapter, build and purpose. A lost connection ends it; it never reconnects.
/// </summary>
public sealed class BleGattElmTransport : IElmTextTransport
{
    /// <summary>What every Bluetooth LE connection can carry in one write.</summary>
    public const int MinimumWriteBytes = 20;

    public const int MaxBufferedChunks = 64;
    public const int MaxBufferedBytes = 16 * 1024;

    private readonly Channel<byte[]> _incoming = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(MaxBufferedChunks)
    {
        FullMode = BoundedChannelFullMode.Wait, // With TryWrite this means "say no when full", never "drop one".
        SingleReader = true,
    });

    private readonly IBleGattLink _link;
    private readonly IEndpointLease _lease;
    // Which check runs is fixed by how the link was opened.
    private readonly Func<string, byte[]> _encode;
    private int _bufferedBytes;
    private IOException? _fault;
    private volatile bool _bytesLost;
    private int _disposed;

    private BleGattElmTransport(IBleGattLink link, IEndpointLease lease, Func<string, byte[]> encode)
    {
        _link = link;
        _lease = lease;
        _encode = encode;
        _link.Disconnected += OnDisconnected;
    }

    /// <summary>Connects to check the adapter. Only six fixed adapter commands are accepted; none reaches the car.</summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    /// <exception cref="IOException">The adapter could not be reached.</exception>
    public static Task<BleGattElmTransport> OpenAdapterAsync(
        BleHostConfig config, BleEndpoint endpoint, TimeSpan duration, CancellationToken cancellationToken) =>
        OpenAsync(config, OpenScope.G3BleAdapter, endpoint, duration, Ordinary(ApprovedCommandGate.AdapterCheckCommands), cancellationToken);

    /// <summary>
    /// Connects to read a parked car. The adapter's firmware is not ours: this link limits what the app asks, not what
    /// the adapter does by itself.
    /// </summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    /// <exception cref="IOException">The adapter could not be reached.</exception>
    public static Task<BleGattElmTransport> OpenReadAsync(
        BleHostConfig config, BleEndpoint endpoint, TimeSpan duration, CancellationToken cancellationToken) =>
        OpenAsync(config, OpenScope.G3BleRead, endpoint, duration, Ordinary(checkCommands: null), cancellationToken);

    /// <summary>
    /// Connects to read modules that standard OBD does not reach (gate G4). The link accepts only the commands of
    /// <see cref="ElmEnhancedCommandGate"/>. Nothing in the app calls this yet.
    /// </summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    /// <exception cref="IOException">The adapter could not be reached.</exception>
    public static Task<BleGattElmTransport> OpenEnhancedReadAsync(
        BleHostConfig config, BleEndpoint endpoint, TimeSpan duration, CancellationToken cancellationToken) =>
        OpenAsync(
            config, OpenScope.G4BleEnhancedRead, endpoint, duration,
            static (clock, deadline) => new ElmEnhancedCommandGate(clock, deadline).Encode, cancellationToken);

    private static Func<Func<DateTimeOffset>, DateTimeOffset, Func<string, byte[]>> Ordinary(IReadOnlyList<string>? checkCommands) =>
        (clock, deadline) => new ApprovedCommandGate(genericAdapter: true, checkCommands, clock, deadline).Encode;

    private static async Task<BleGattElmTransport> OpenAsync(
        BleHostConfig config,
        OpenScope scope,
        BleEndpoint endpoint,
        TimeSpan duration,
        Func<Func<DateTimeOffset>, DateTimeOffset, Func<string, byte[]>> gate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        DateTimeOffset deadline = config.Clock() + duration;
        BleOpenResult result = await BleAcquisitionHost.TryOpenAsync(config, scope, endpoint, duration, cancellationToken).ConfigureAwait(false);
        if (!result.IsAllowed || result.Link is null || result.Lease is null || result.Profile is null)
        {
            throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({scope}): {result.Decision.Message}");
        }

        var transport = new BleGattElmTransport(result.Link, result.Lease, gate(config.Clock, deadline))
        {
            ServiceName = result.Profile.Name,
        };
        try
        {
            await BleAcquisitionHost.WithinAsync(
                async token =>
                {
                    await result.Link.SubscribeNotificationsAsync(result.Profile, transport.OnChunk, token).ConfigureAwait(false);
                    return true;
                },
                config.ConnectTimeout,
                cancellationToken).ConfigureAwait(false);

            // The connection may have been lost before this transport was listening for that.
            return result.Link.IsConnected ? transport : throw new IOException(LostMessage);
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The reviewed Bluetooth LE service in use, for example "FFF0".</summary>
    public string ServiceName { get; private init; } = string.Empty;

    public async ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        byte[] bytes = _encode(commandWithTerminator);
        ThrowIfFaulted();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            foreach (ReadOnlyMemory<byte> chunk in Split(bytes, _link.MaxWriteBytes))
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfFaulted();
                await _link.WriteChunkAsync(chunk, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Part of the command may be in the adapter, where the next one would be joined to it.
            Fault(new IOException("A command to the adapter was cut off, so the connection was stopped.", ex));
            throw;
        }
    }

    /// <summary>Cuts a command into pieces the connection can carry, in order.</summary>
    public static IEnumerable<ReadOnlyMemory<byte>> Split(ReadOnlyMemory<byte> bytes, int maxWriteBytes)
    {
        int size = Math.Max(MinimumWriteBytes, maxWriteBytes);
        for (int start = 0; start < bytes.Length; start += size)
        {
            yield return bytes.Slice(start, Math.Min(size, bytes.Length - start));
        }
    }

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        try
        {
            // After lost bytes, what is still in the buffer cannot be trusted either.
            byte[] chunk = _bytesLost
                ? throw new IOException(OverflowMessage)
                : await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref _bufferedBytes, -chunk.Length);
            return Encoding.Latin1.GetString(chunk);
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException(ex.InnerException?.Message ?? LostMessage, ex.InnerException);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _link.Disconnected -= OnDisconnected;
        Fault(new IOException("The adapter link was closed."));
        try
        {
            await _link.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _lease.Dispose();
        }
    }

    private const string LostMessage = "The Bluetooth LE adapter disconnected.";
    private const string OverflowMessage = "The adapter sent data faster than it could be read, so some was lost. The connection was stopped.";

    private void OnChunk(byte[] chunk)
    {
        if (chunk.Length == 0 || _fault is not null)
        {
            return;
        }

        if (Interlocked.Add(ref _bufferedBytes, chunk.Length) > MaxBufferedBytes || !_incoming.Writer.TryWrite(chunk))
        {
            // TryWrite also says no when the link has just ended; Fault keeps that earlier reason.
            _bytesLost = Fault(new IOException(OverflowMessage));
        }
    }

    private void OnDisconnected() => Fault(new IOException(LostMessage));

    /// <summary>Ends the link for good. Replies that arrived whole before a disconnect can still be read.</summary>
    private bool Fault(IOException reason)
    {
        bool first = Interlocked.CompareExchange(ref _fault, reason, null) is null;
        _incoming.Writer.TryComplete(_fault);
        return first;
    }

    private void ThrowIfFaulted()
    {
        if (_fault is { } fault)
        {
            throw new IOException(fault.Message, fault);
        }
    }
}
