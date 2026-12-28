using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Lets the app read a car through a J2534 interface with the same text commands as an ELM327 adapter. Setup commands
/// are answered here; only an approved read reaches the car. A lost interface ends it; it never reconnects.
/// </summary>
public sealed class J2534ReadOnlyTransport : IElmTextTransport
{
    private const uint Loopback = 0x01;
    private const uint StartOfMessage = 0x02;
    private const uint TransmitDone = 0x08;
    private const uint CanBaud = 500_000;
    private const uint KLineBaud = 10_400;
    private const int WriteTimeoutMs = 500;
    private const int FirstReplyMs = 1000;
    private const int QuietMs = 200;
    private const int WaitingMs = 1000;
    private const int QuietPeriodsWhileWaiting = 5;
    private const int MaxMessages = 128;
    private const int MaxReplyBytes = 4095;
    private static readonly TimeSpan CollectLimit = TimeSpan.FromSeconds(6);

    /// <summary>
    /// The 29-bit module addresses heard. A J2534 interface passes a reply only through a filter naming its sender and
    /// holds about ten, so a module at another address is not seen.
    /// </summary>
    private static readonly ImmutableArray<byte> Modules29 = [0x0E, 0x10, 0x11, 0x17, 0x18, 0x1D, 0x1E, 0x28, 0x29, 0x40];

    private readonly J2534Connection _connection;
    private readonly J2534Endpoint _endpoint;
    private readonly ApprovedCommandGate _gate;
    private readonly Func<DateTimeOffset> _clock;
    private readonly DateTimeOffset _deadline;
    private readonly Channel<string> _replies = Channel.CreateBounded<string>(
        new BoundedChannelOptions(16) { SingleWriter = true, SingleReader = true });
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly SingleOwnerTransportCloser _closer;
    private uint? _channel;
    private char _number = '0';
    private uint _protocol;
    private bool _wideIds;
    private bool _awake;
    private IOException? _fault;
    private int _disposed;

    private J2534ReadOnlyTransport(J2534Connection connection, J2534Endpoint endpoint, J2534HostConfig config, DateTimeOffset deadline)
    {
        _connection = connection;
        _endpoint = endpoint;
        _clock = config.Clock;
        _deadline = deadline;
        _gate = new ApprovedCommandGate(genericAdapter: true, checkCommands: null, config.Clock, deadline);
        _closer = new SingleOwnerTransportCloser(CloseConnection);
    }

    /// <summary>
    /// Opens an interface to read a parked car. The interface's firmware is not ours: this link limits what the app
    /// asks, not what the interface does by itself.
    /// </summary>
    /// <exception cref="OpenRefusedException">The open was refused. The message and the reason say why.</exception>
    /// <exception cref="IOException">The interface could not be reached.</exception>
    public static Task<J2534ReadOnlyTransport> OpenReadAsync(
        J2534HostConfig config, J2534Endpoint endpoint, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        DateTimeOffset deadline = config.Clock() + duration;
        return Task.Run(
            () =>
            {
                J2534OpenResult result = J2534AcquisitionHost.TryOpen(config, OpenScope.G3J2534Read, endpoint, duration);
                return result.Connection is { } connection
                    ? new J2534ReadOnlyTransport(connection, endpoint, config, deadline)
                    : throw new OpenRefusedException(result.Decision.Reason, $"Not opened ({OpenScope.G3J2534Read}): {result.Decision.Message}");
            },
            cancellationToken);
    }

    public async ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commandWithTerminator);
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        string command = commandWithTerminator.EndsWith('\r')
            ? commandWithTerminator[..^1]
            : throw new InvalidOperationException("Only approved read commands may be sent to the car.");
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_fault is { } earlier)
            {
                throw new IOException(earlier.Message, earlier);
            }

            if (_clock() >= _deadline)
            {
                throw new IOException("The permitted connection time has ended.");
            }

            string reply = await Task.Run(() => Answer(command), CancellationToken.None).ConfigureAwait(false);
            if (!_replies.Writer.TryWrite(reply + "\r\r>"))
            {
                throw new InvalidOperationException("Too many replies have not been read.");
            }
        }
        catch (J2534Exception ex)
        {
            _fault = new IOException($"The J2534 interface stopped answering (error {ex.Code}), so the connection was closed.", ex);
            _replies.Writer.TryComplete(_fault);
            _closer.CloseSuppressingExceptions();
            throw new IOException(_fault.Message, ex);
        }
        finally
        {
            _turn.Release();
        }
    }

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        try
        {
            return await _replies.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException(ex.InnerException?.Message ?? "The J2534 link was closed.", ex.InnerException);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // A driver call that is running finishes first: unloading a driver under it would crash the app.
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            _replies.Writer.TryComplete();
            _closer.CloseSuppressingExceptions();
        }
        finally
        {
            _turn.Release();
        }
    }

    private void CloseConnection()
    {
        try
        {
            if (_channel is { } channel)
            {
                _channel = null;
                _connection.Library.Disconnect(channel);
            }
        }
        catch (IOException)
        {
            // Closing the interface below also ends the channel.
        }
        finally
        {
            _connection.Dispose();
        }
    }

    private IJ2534Library Library => _connection.Library;

    private string Answer(string command)
    {
        switch (command)
        {
            case "ATZ" or "ATI":
                string firmware = J2534Adapters.Clean(Library.ReadVersion(_connection.DeviceId).Firmware);
                return $"J2534 {_endpoint.Vendor} {_endpoint.Name} FW {firmware}";
            case "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATAT1":
                return "OK";
            case "ATDPN":
                return _number.ToString();
            case "ATRV":
                return Library.ReadBatteryVoltageMillivolts(_connection.DeviceId) is int millivolts and > 0 and < 100_000
                    ? (millivolts / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "V"
                    : "?";
            case "ATSP3" or "ATSP4" or "ATSP5" or "ATSP6" or "ATSP7":
                Select(command[^1]);
                return "OK";
            default:
                return Ask(command);
        }
    }

    /// <summary>Sets up one protocol. Nothing is sent to the car.</summary>
    private void Select(char number)
    {
        if (_channel is { } old)
        {
            _channel = null;
            _number = '0';
            Library.Disconnect(old);
        }

        (_protocol, _wideIds) = number switch
        {
            '3' => (J2534Protocol.Iso9141, false),
            '4' or '5' => (J2534Protocol.Iso14230, false),
            '7' => (J2534Protocol.Iso15765, true),
            _ => (J2534Protocol.Iso15765, false),
        };
        bool can = _protocol == J2534Protocol.Iso15765;
        uint channel = Library.Connect(_connection.DeviceId, _protocol, _wideIds ? J2534Protocol.Can29BitId : 0, can ? CanBaud : KLineBaud);
        _channel = channel;
        _awake = can;
        if (!can)
        {
            var any = new J2534Message(_protocol, 0, [0]);
            Library.StartPassFilter(channel, any, any);
        }
        else if (_wideIds)
        {
            foreach (byte module in Modules29)
            {
                Filter(channel, 0x18DAF100u | module, 0x18DA00F1u | ((uint)module << 8));
            }
        }
        else
        {
            for (uint module = 0; module < 8; module++)
            {
                Filter(channel, 0x7E8 + module, 0x7E0 + module);
            }
        }

        _number = number;
    }

    private void Filter(uint channel, uint replies, uint flowControl) => Library.StartFlowControlFilter(
        channel, CanMessage(uint.MaxValue, []), CanMessage(replies, []), CanMessage(flowControl, []));

    private J2534Message CanMessage(uint id, ReadOnlySpan<byte> payload)
    {
        var data = new byte[4 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(data, id);
        payload.CopyTo(data.AsSpan(4));
        return new J2534Message(
            J2534Protocol.Iso15765,
            J2534Protocol.FramePad | (_wideIds ? J2534Protocol.Can29BitId : 0),
            ImmutableArray.Create(data));
    }

    private string Ask(string command)
    {
        // The same exact-text rules as for every adapter. It refuses anything that is not an approved read.
        _gate.Encode(command + "\r");
        if (command.StartsWith("AT", StringComparison.Ordinal) || _channel is not { } channel)
        {
            throw new InvalidOperationException("Only approved read commands may be sent to the car, after the connection type is set.");
        }

        // The reply count is a hint to an ELM327. It is not part of the request on the car's network.
        byte[] request = Convert.FromHexString(ElmOperationPolicy.IsReplyCountForm(command) ? command[..4] : command);
        J2534Message message = _protocol switch
        {
            J2534Protocol.Iso15765 => CanMessage(_wideIds ? J2534ReadOnlyGate.FunctionalCan29 : J2534ReadOnlyGate.FunctionalCan11, request),
            J2534Protocol.Iso9141 => new J2534Message(_protocol, 0, [0x68, 0x6A, 0xF1, .. request]),
            _ => new J2534Message(_protocol, 0, [(byte)(0xC0 | request.Length), 0x33, 0xF1, .. request]),
        };
        J2534ReadOnlyGate.RequireApproved(message);

        if (!_awake && !TryWake(channel))
        {
            return "BUS INIT: ERROR";
        }

        try
        {
            // An earlier question's late replies must not answer this one.
            Library.ClearBuffers(channel);
            Library.WriteMessage(channel, message, WriteTimeoutMs);
            return Collect(channel);
        }
        catch (J2534Exception ex) when (ex.Code == J2534Exception.Timeout)
        {
            return _protocol == J2534Protocol.Iso15765 ? "CAN ERROR" : "BUS ERROR";
        }
        catch (J2534Exception ex) when (ex.Code is J2534Exception.BufferFull or J2534Exception.BufferOverflow)
        {
            return "BUFFER FULL";
        }
    }

    /// <summary>The K-line wake-up, done once, when the first question is asked.</summary>
    private bool TryWake(uint channel)
    {
        try
        {
            if (_number == '5')
            {
                var start = new J2534Message(J2534Protocol.Iso14230, 0, [0xC1, 0x33, 0xF1, 0x81]);
                J2534ReadOnlyGate.RequireApprovedFastInit(start);
                Library.FastInit(channel, start);
            }
            else
            {
                Library.FiveBaudInit(channel, targetAddress: 0x33);
            }

            _awake = true;
            return true;
        }
        catch (J2534Exception ex) when (ex.Code != J2534Exception.DeviceNotConnected)
        {
            return false;
        }
    }

    /// <summary>Gathers every module's reply and writes it as an ELM327 with headers on would.</summary>
    private string Collect(uint channel)
    {
        var lines = new StringBuilder();
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        DateTimeOffset started = _clock();
        int wait = FirstReplyMs;
        int quiet = 0;
        for (int received = 0; received < MaxMessages && _clock() - started <= CollectLimit;)
        {
            IReadOnlyList<J2534Message> messages = Library.ReadMessages(channel, 1, wait);
            if (messages.Count == 0)
            {
                if (waiting.Count == 0 || ++quiet >= QuietPeriodsWhileWaiting)
                {
                    break;
                }
            }
            else
            {
                quiet = 0;
                foreach (J2534Message message in messages)
                {
                    received++;
                    Take(message, lines, waiting);
                }
            }

            wait = waiting.Count > 0 || lines.Length == 0 ? WaitingMs : QuietMs;
        }

        return lines.Length == 0 ? "NO DATA" : lines.ToString().TrimEnd('\r');
    }

    private void Take(J2534Message message, StringBuilder lines, HashSet<string> waiting)
    {
        if ((message.RxStatus & (Loopback | TransmitDone)) != 0)
        {
            return;
        }

        ReadOnlySpan<byte> data = message.Data.AsSpan();
        if (_protocol != J2534Protocol.Iso15765)
        {
            int header = _protocol == J2534Protocol.Iso14230 && data.Length > 0 && (data[0] & 0x3F) == 0 ? 4 : 3;
            byte to = _protocol == J2534Protocol.Iso9141 ? (byte)0x6B : (byte)0xF1;
            if (data.Length > header && data.Length - header <= MaxReplyBytes && data[1] == to)
            {
                // The parser wants a CAN-like address: two zero bytes, then the K-line target and sender.
                Line(lines, $"0000{data[1]:X2}{data[2]:X2}", [], data[header..]);
            }

            return;
        }

        if (data.Length < 4)
        {
            return;
        }

        uint id = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (_wideIds ? (id & 0xFFFFFF00) != 0x18DAF100 : id is < 0x7E8 or > 0x7EF)
        {
            return;
        }

        string module = _wideIds ? $"18 DA F1 {id & 0xFF:X2}" : id.ToString("X3", CultureInfo.InvariantCulture);
        if ((message.RxStatus & StartOfMessage) != 0)
        {
            waiting.Add(module);
            return;
        }

        ReadOnlySpan<byte> reply = data[4..];
        if (reply.Length is 0 or > MaxReplyBytes)
        {
            return;
        }

        // "7F <service> 78" means: wait, the answer is coming.
        if (reply is [0x7F, _, 0x78])
        {
            waiting.Add(module);
        }
        else
        {
            waiting.Remove(module);
        }

        if (reply.Length <= 7)
        {
            Line(lines, module, [(byte)reply.Length], reply);
            return;
        }

        Line(lines, module, [(byte)(0x10 | (reply.Length >> 8)), (byte)reply.Length], reply[..6]);
        for (int at = 6, sequence = 1; at < reply.Length; at += 7, sequence++)
        {
            Line(lines, module, [(byte)(0x20 | (sequence & 0x0F))], reply.Slice(at, Math.Min(7, reply.Length - at)));
        }
    }

    private static void Line(StringBuilder lines, string module, ReadOnlySpan<byte> frame, ReadOnlySpan<byte> bytes)
    {
        lines.Append(module);
        foreach (byte value in frame)
        {
            lines.Append(' ').Append(value.ToString("X2", CultureInfo.InvariantCulture));
        }

        foreach (byte value in bytes)
        {
            lines.Append(' ').Append(value.ToString("X2", CultureInfo.InvariantCulture));
        }

        lines.Append('\r');
    }
}
