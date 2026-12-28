#if OVL_CAR
using System.IO;
using System.Text;
using System.Threading.Channels;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Car;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>One invented adapter in an invented car, reachable over BLE, Bluetooth and USB. The real opening code runs over it.</summary>
internal sealed class PretendAdapters : IBleAdapterInventoryProvider, IBleScanner, IBleGattLinkFactory, IPnpPortInventoryProvider, IClosedPolicyTransportFactory
{
    public const string BlePort = @"BLE\0A1B2C3D4E5F";
    private const ulong Address = 0x0A1B2C3D4E5F;
    private const string BluetoothPort = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&002C\8&1A2B3C&0&0A1B2C3D4E5F_C00000000";
    private const string UsbPort = @"USB\VID_0403&PID_6001\SYNTHFT1";
    private readonly InProcessEndpointLeaseRegistry _leases = new();
    private readonly Lock _gate = new();
    private Action? _lose;

    public PretendAdapters(string policyPath)
    {
        ClosedPolicyHostConfig Serial() => ClosedPolicyHostConfig.CreateCarReaderComposition(policyPath, this, this, "test-build", _leases);
        Ble = new BleRoute(() => new BleHostConfig(
            ClosedPolicyCompositionMode.ApprovedCarReader, policyPath, this, this, _leases, static () => DateTimeOffset.UtcNow, "test-build", "test")
        {
            Scanner = this,
        });
        Bluetooth = new BluetoothRoute(this, Serial, () => BluetoothIsOff
            ? throw new System.ComponentModel.Win32Exception(2150, "Bluetooth is off.")
            : [new BluetoothDeviceSeen(Address, "OBDII", Paired: true, Nearby: true), new BluetoothDeviceSeen(1, "Somebody's phone", Paired: false, Nearby: true)]);
        Usb = new UsbObdRoute(this, Serial, new Dictionary<string, int>());
    }

    public BleRoute Ble { get; }
    public BluetoothRoute Bluetooth { get; }
    public UsbObdRoute Usb { get; }

    /// <summary>Everything that was typed to the adapter, over all connections.</summary>
    public List<string> Commands { get; } = [];
    public IEnumerable<string> CarCommands => Snapshot().Where(static c => !c.StartsWith("AT", StringComparison.Ordinal) && c != "STI");
    /// <summary>Answers that replace or add to the usual ones.</summary>
    public Dictionary<string, string> Extra { get; } = [];

    public int Opened { get; private set; }
    public int Closed { get; private set; }
    public string Volts { get; set; } = "12.6V";
    public bool HangOnSearch { get; set; }
    public bool HangOnConnect { get; set; }
    public bool BluetoothIsOff { get; set; }

    /// <summary>The link breaks when this is asked for the first time.</summary>
    public string? LoseOn { get; set; }

    public string[] Snapshot()
    {
        lock (_gate)
        {
            return [.. Commands];
        }
    }

    private static readonly Dictionary<string, string> Replies = new()
    {
        ["ATZ"] = "ATZ\r\r\rELM327 v1.5",
        ["ATI"] = "ELM327 v1.5",
        ["STI"] = "?",
        ["ATDPN"] = "6",
        ["0100"] = "7E8 06 41 00 00 18 00 00",
        ["010C"] = "7E8 04 41 0C 0C 80",
        ["010D"] = "7E8 03 41 0D 00",
        ["03"] = "7E8 04 43 01 03 01",
        ["07"] = "7E8 02 47 00",
        ["0A"] = "7E8 02 4A 00",
    };

    /// <summary>Null when the link breaks instead.</summary>
    private string? Answer(string command)
    {
        lock (_gate)
        {
            Commands.Add(command);
        }

        if (command == LoseOn)
        {
            LoseOn = null;
            _lose?.Invoke();
            return null;
        }

        string reply = command == "ATRV" ? Volts
            : Extra.TryGetValue(command, out string? more) ? more
            : Replies.TryGetValue(command, out string? known) ? known
            : command.StartsWith("AT", StringComparison.Ordinal) ? "OK" : "NO DATA";
        return reply + "\r\r>";
    }

    public Task<IReadOnlyList<BleInventoryEntry>> ReadPairedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BleInventoryEntry>>([]);

    public async Task<IReadOnlyList<BleSighting>> SearchAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (HangOnSearch)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return BluetoothIsOff ? throw new IOException("Bluetooth is off.") :
        [
            new BleSighting(0x0A1B2C3D4E70, false, true, "Neighbour TV", [], -40),
            new BleSighting(Address, false, true, "OBDII", [], -60),
        ];
    }

    public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [new("COM7", BluetoothPort, 1), new("COM5", UsbPort, 1)];

    public IBleGattLink Create(BleEndpoint endpoint) => new BleLink(this);

    public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) => new SerialLink(this);

    public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize, int baudRate) => new SerialLink(this);

    private sealed class BleLink(PretendAdapters owner) : IBleGattLink
    {
        private readonly StringBuilder _typed = new();
        private Action<byte[]>? _onChunk;
        private bool _lost;

        public event Action? Disconnected;

        public int MaxWriteBytes => 20;
        public bool IsConnected => !_lost;

        public async Task<BlePeer> ConnectAsync(CancellationToken cancellationToken)
        {
            owner.Opened++;
            owner._lose = () =>
            {
                _lost = true;
                Disconnected?.Invoke();
            };
            if (owner.HangOnConnect)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new BlePeer(Address, false, [BleGattProfiles.All[0].Service]);
        }

        public Task SubscribeNotificationsAsync(BleGattProfile profile, Action<byte[]> onChunk, CancellationToken cancellationToken)
        {
            _onChunk = onChunk;
            return Task.CompletedTask;
        }

        public async Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            _typed.Append(Encoding.ASCII.GetString(chunk.Span));
            if (_typed[^1] != '\r')
            {
                return;
            }

            string command = _typed.ToString().TrimEnd('\r');
            _typed.Clear();
            await Task.Delay(1, cancellationToken);
            if (owner.Answer(command) is { } reply)
            {
                _onChunk?.Invoke(Encoding.ASCII.GetBytes(reply));
            }
        }

        public ValueTask DisposeAsync()
        {
            owner.Closed++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class SerialLink(PretendAdapters owner) : Stream, IClosedPolicyTransport
    {
        private readonly Channel<byte[]> _replies = Channel.CreateUnbounded<byte[]>();
        private bool _isClosed;

        public Stream BaseStream => this;
        public int BytesToRead => 0;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Open()
        {
            owner.Opened++;
            owner._lose = () => _replies.Writer.TryComplete(new IOException("The device is gone."));
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Thread.Sleep(1);
            if (owner.Answer(Encoding.ASCII.GetString(buffer, offset, count).TrimEnd('\r')) is { } reply)
            {
                _replies.Writer.TryWrite(Encoding.ASCII.GetBytes(reply));
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.ToArray(), 0, buffer.Length);
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] next = await _replies.Reader.ReadAsync(cancellationToken);
            next.CopyTo(buffer);
            return next.Length;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_isClosed)
            {
                _isClosed = true;
                owner.Closed++;
            }

            base.Dispose(disposing);
        }
    }
}
#endif
