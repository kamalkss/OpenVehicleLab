using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>The listen-only route to a car, against software boards only.</summary>
[TestFixture]
public sealed class CarListenCaptureTests
{
    private const string Build = "synthetic-car-listen-build";
    private const string DeviceId = @"USB\VID_303A&PID_1001\SYNTH_LISTENER_01";
    private static readonly DateTimeOffset Now = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(600);

    private string _dir = null!;
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-car-listen-" + Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_dir, "ws");
        Directory.CreateDirectory(_workspace);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    private string PolicyPath => Path.Combine(_dir, OpenPolicyLocation.FileName);

    private void Grant(string scope, string build = Build, int endsInMinutes = 120) =>
        File.WriteAllText(
            PolicyPath,
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{" +
            $"\"scope\":\"{scope}\",\"role\":\"UsbCaptureBridge\",\"deviceIdentity\":{System.Text.Json.JsonSerializer.Serialize(DeviceId)},\"buildId\":\"{build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(-1):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.AddMinutes(endsInMinutes):yyyy-MM-ddTHH:mm:ss}Z\"}}]}}");

    private static readonly StaticInventory Inventory = new();

    private static ClosedPolicyEndpointDescriptor Endpoint => ClosedPolicyEndpointSelector.Select(Inventory, "COM9", 1).Descriptor!;

    private ClosedPolicyHostConfig CarHost(FakeFactory factory) =>
        ClosedPolicyHostConfig.CreateCarReaderComposition(PolicyPath, Inventory, factory, Build, new InProcessEndpointLeaseRegistry(), () => Now);

    private async Task<CarListenResult> ListenAsync(ClosedPolicyHostConfig host, CarProfile car)
    {
        await using var controller = new PassiveCanMonitorController();
        return await CarListenCapture.RunAsync(controller, host, car, Endpoint, _workspace, Now, Short, Short / 2)
            .WaitAsync(TimeSpan.FromSeconds(20));
    }

    [Test]
    public async Task RecordsTheCarsFramesStopsByItselfAndNamesTheCar()
    {
        Grant("G2CarListen");
        var board = new FakeListener(frames: 3);

        CarListenResult result = await ListenAsync(CarHost(new FakeFactory(board)), CarProfile.LexusIs250);
        SessionInspectionSnapshot saved = await new SqliteSessionStore(_workspace).InspectAsync(result.SessionId!);

        Assert.Multiple(() =>
        {
            Assert.That(result.Message, Is.EqualTo($"Saved 3 frames as '{result.SessionId}'."));
            Assert.That(result.SessionId, Is.EqualTo("car-listen-lexus-is250-2011-20300601-120000"));
            Assert.That(saved.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
            Assert.That(saved.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
            Assert.That(saved.Provenance.ScenarioId, Is.EqualTo("car-listen-lexus-is250-2011-500000bps"));
            Assert.That(board.Writes, Is.EqualTo(2), "One start and one stop to the board, nothing else.");
        });
    }

    [Test]
    public async Task ASilentBusIsReportedAsSilentNotAsHealthy()
    {
        Grant("G2CarListen");
        CarListenResult result = await ListenAsync(CarHost(new FakeFactory(new FakeListener(frames: 0))), CarProfile.HondaCrV);
        Assert.That(result.Message, Is.EqualTo(CarListenCapture.QuietBusMessage));
    }

    [Test]
    public async Task ABoardThatNeverAnswersIsNamedAsTheLikelyProblem()
    {
        Grant("G2CarListen");
        CarListenResult result = await ListenAsync(CarHost(new FakeFactory(new FakeListener(frames: 0, silent: true))), CarProfile.LexusIs250);
        Assert.That(result.Message, Does.Contain("not the car reader"));
    }

    [Test]
    public async Task UnpluggingKeepsWhatArrivedAndSaysItIsIncomplete()
    {
        Grant("G2CarListen");
        var board = new FakeListener(frames: 2, unplugAfterFrames: true);
        CarListenResult result = await ListenAsync(CarHost(new FakeFactory(board)), CarProfile.LexusIs250);

        Assert.That(result.FrameCount, Is.EqualTo(2));
        Assert.That(result.Message, Does.StartWith("The recording is incomplete: 2 frames were kept"));
    }

    [TestCase("G1CanListenOnly", Build, 120)]
    [TestCase("G3CarRead", Build, 120)]
    [TestCase("BenchPretendCar", Build, 120)]
    [TestCase("G2CarListen", "another-build", 120)]
    [TestCase("G2CarListen", Build, 0)]
    public async Task NoOtherPermissionOpensThePort(string scope, string build, int endsInMinutes)
    {
        Grant(scope, build, endsInMinutes);
        var factory = new FakeFactory(new FakeListener(frames: 1));

        CarListenResult result = await ListenAsync(CarHost(factory), CarProfile.LexusIs250);

        Assert.That(result.Started, Is.False, result.Message);
        Assert.That(factory.Created, Is.Zero);
    }

    [Test]
    public async Task TheBenchAndOrdinaryBuildsAndTheBlockedCarCannotListen()
    {
        Grant("G2CarListen");
        var factory = new FakeFactory(new FakeListener(frames: 1));
        ClosedPolicyHostConfig bench = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, Inventory, factory, new InProcessEndpointLeaseRegistry(), () => Now, Build, "desktop");

        CarListenResult fromBench = await ListenAsync(bench, CarProfile.LexusIs250);
        CarListenResult fromOrdinary = await ListenAsync(ClosedPolicyHostConfig.CreateLockedDefault(PolicyPath), CarProfile.LexusIs250);
        CarListenResult civic = await ListenAsync(CarHost(factory), CarProfile.HondaCivic);

        Assert.Multiple(() =>
        {
            Assert.That(fromBench.Started, Is.False);
            Assert.That(fromOrdinary.Started, Is.False);
            Assert.That(civic.Started, Is.False);
            Assert.That(factory.Created, Is.Zero);
        });
    }

    [TestCase(OpenScope.G1CanListenOnly)]
    [TestCase(OpenScope.G3CarRead)]
    [TestCase(OpenScope.BenchPretendCar)]
    public void AListenPermissionOpensNothingElse(OpenScope asked)
    {
        Grant("G2CarListen");
        var factory = new FakeFactory(new FakeListener(frames: 0));
        ClosedPolicyOpenResult result = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            CarHost(factory), asked, Endpoint, TimeSpan.FromMinutes(1));

        Assert.That(result.IsAllowed, Is.False);
        Assert.That(factory.Created, Is.Zero);
    }

    private sealed class StaticInventory : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [new PnpPortInventoryEntry("COM9", DeviceId, 1000)];
    }

    private sealed class FakeFactory(Stream board) : IClosedPolicyTransportFactory
    {
        public int Created { get; private set; }

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
        {
            Created++;
            return new Transport(board);
        }

        private sealed class Transport(Stream stream) : IClosedPolicyTransport
        {
            public Stream BaseStream => stream;
            public int BytesToRead => 0;
            public void Open() { }
            public void Dispose() => stream.Dispose();
        }
    }

    /// <summary>Answers the start command with a hello and frames, and the stop command with the closing messages.</summary>
    private sealed class FakeListener(int frames, bool silent = false, bool unplugAfterFrames = false) : Stream
    {
        private readonly Queue<byte> _pending = new();
        private readonly SemaphoreSlim _available = new(0);
        private ulong _sequence;
        private int _writes;
        private volatile bool _unplugged;

        public int Writes => Volatile.Read(ref _writes);

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int write = Interlocked.Increment(ref _writes);
            if (silent)
            {
                return ValueTask.CompletedTask;
            }

            if (write == 1)
            {
                Send(new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical));
                for (int i = 1; i <= frames; i++)
                {
                    Send(new CanFrameObservationMessage((ulong)i, 1, 0x100, CanFrameOptions.None, 2, [0x01, (byte)i]));
                }

                _unplugged = unplugAfterFrames;
            }
            else
            {
                Send(new ClockHeartbeatMessage((uint)frames, 0, 0, 0, 0, (uint)frames));
                Send(new DeviceStatusMessage((uint)frames, 0, (uint)frames, WireDeviceState.TerminalComplete));
            }

            return ValueTask.CompletedTask;
        }

        private void Send(WireMessage message)
        {
            byte[] buffer = new byte[WireConstants.MaxWireFrameBytes];
            WireParseStatus status = WireFrameCodec.EncodeMessage(
                message, 0xAABBCCDDEEFF0011UL, ++_sequence, _sequence * 100, buffer, out int written, WireConstants.ProtocolMinorV11);
            Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
            lock (_pending)
            {
                foreach (byte value in buffer.AsSpan(0, written))
                {
                    _pending.Enqueue(value);
                }
            }

            _available.Release();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (true)
            {
                lock (_pending)
                {
                    int count = 0;
                    while (count < buffer.Length && _pending.Count > 0)
                    {
                        buffer.Span[count++] = _pending.Dequeue();
                    }

                    if (count > 0)
                    {
                        return count;
                    }
                }

                if (_unplugged)
                {
                    // Give the recorder time to commit what it already has.
                    await Task.Delay(150, cancellationToken).ConfigureAwait(false);
                    throw new IOException("The device was removed.");
                }

                await _available.WaitAsync(TimeSpan.FromMilliseconds(20), cancellationToken).ConfigureAwait(false);
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
