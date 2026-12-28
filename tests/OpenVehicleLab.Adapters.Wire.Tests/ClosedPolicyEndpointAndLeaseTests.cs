using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// SB15: Offline/synthetic verification of the shared closed-policy endpoint descriptor,
/// PnP inventory selector, mutual-exclusion lease registry, and default lockout.
/// Zero physical ports are opened or enumerated.
/// </summary>
[TestFixture]
public sealed class ClosedPolicyEndpointAndLeaseTests
{
    private const string Build = "synthetic-sb15-build";
    private const string DeviceA = @"USB\VID_303A&PID_1001\SYNTH_UNIT_A";
    private const string DeviceB = @"USB\VID_303A&PID_1001\SYNTH_UNIT_B";
    private const string Ch343Device = @"USB\VID_1A86&PID_55D3\CH343_LOG_01";
    private static readonly DateTimeOffset Now = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private string _dir = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-sb15-wire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string PolicyPath => Path.Combine(_dir, OpenPolicyLocation.FileName);

    private void WriteGrant(
        string scope = "G1CanListenOnly",
        string role = "UsbCaptureBridge",
        string device = DeviceA,
        int startHours = -1,
        int endHours = 2) =>
        File.WriteAllText(
            PolicyPath,
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{" +
            $"\"scope\":\"{scope}\",\"role\":\"{role}\",\"deviceIdentity\":{System.Text.Json.JsonSerializer.Serialize(device)},\"buildId\":\"{Build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(startHours):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.AddHours(endHours):yyyy-MM-ddTHH:mm:ss}Z\"}}]}}");

    [Test]
    public void PortSwappedBetweenSelectionAndOpenConstructsZeroTransportsAndRejects()
    {
        WriteGrant(device: DeviceA);
        var inventory = new MutableFakeInventory(
        [
            new PnpPortInventoryEntry("COM9", DeviceA, 1000, HardwareDescription: "USB JTAG/serial debug unit"),
        ]);
        var factory = new CountingFakeTransportFactory();
        var leases = new InProcessEndpointLeaseRegistry();
        ClosedPolicyHostConfig config = ClosedPolicyHostConfig.CreateBenchComposition(
            allowBenchComposition: true,
            PolicyPath,
            inventory,
            factory,
            leases,
            () => Now,
            Build,
            ownerId: "desktop");

        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(inventory, "COM9", generation: 1);
        Assert.That(selected.IsFound, Is.True);
        Assert.That(selected.Descriptor!.DeviceInstanceId, Is.EqualTo(DeviceA));

        // Swap COM9 to a different physical device between selection and Start.
        inventory.SetEntries(
        [
            new PnpPortInventoryEntry("COM9", DeviceB, 2000, HardwareDescription: "USB JTAG/serial debug unit"),
        ]);

        ClosedPolicyOpenResult openResult = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config,
            OpenScope.G1CanListenOnly,
            selected.Descriptor,
            TimeSpan.FromMinutes(1));

        Assert.That(openResult.IsAllowed, Is.False);
        Assert.That(openResult.Decision.Reason, Is.EqualTo(OpenDenialReason.ArrivalChanged));
        Assert.That(factory.CreateCount, Is.Zero, "Port swap must construct 0 transports.");
        Assert.That(factory.OpenCount, Is.Zero, "Port swap must open 0 transports.");
        Assert.That(leases.IsLeased("COM9"), Is.False);
    }

    [Test]
    public void Ch343UartBridgeDuplicateInstanceMissingSerialExpiredGrantAndMissingProfileAllFailClosedWithZeroOpens()
    {
        var factory = new CountingFakeTransportFactory();
        var leases = new InProcessEndpointLeaseRegistry();

        // 1. Missing profile/policy
        var inventory = new MutableFakeInventory(
        [
            new PnpPortInventoryEntry("COM9", DeviceA, 1000),
        ]);
        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1);
        Assert.That(selected.IsFound, Is.True);

        ClosedPolicyHostConfig config = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, factory, leases, () => Now, Build, "desktop");
        ClosedPolicyOpenResult missingPolicy = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config, OpenScope.G1CanListenOnly, selected.Descriptor!, TimeSpan.FromMinutes(1));
        Assert.That(missingPolicy.IsAllowed, Is.False);
        Assert.That(missingPolicy.Decision.Reason, Is.EqualTo(OpenDenialReason.PolicyMissing));

        // 2. CH343 UART bridge
        WriteGrant(device: Ch343Device);
        inventory.SetEntries([new PnpPortInventoryEntry("COM9", Ch343Device, 1000, HardwareDescription: "USB-SERIAL CH343")]);
        ClosedPolicySelectionResult ch343Select = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 2);
        Assert.That(ch343Select.IsFound, Is.False);
        Assert.That(ch343Select.FailureReason, Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));

        var syntheticCh343Descriptor = new ClosedPolicyEndpointDescriptor(DeviceRole.UartLogBridge, Ch343Device, "USB", "COM9", 2, "1000");
        ClosedPolicyOpenResult ch343Open = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config, OpenScope.G1CanListenOnly, syntheticCh343Descriptor, TimeSpan.FromMinutes(1));
        Assert.That(ch343Open.IsAllowed, Is.False);
        Assert.That(ch343Open.Decision.Reason, Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));

        // 3. Missing serial number (location-derived Windows id with '&')
        inventory.SetEntries([new PnpPortInventoryEntry("COM9", @"USB\VID_303A&PID_1001\5&2A3B4C5D&0&2", 1000)]);
        ClosedPolicySelectionResult noSerialSelect = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 3);
        Assert.That(noSerialSelect.IsFound, Is.False);
        Assert.That(noSerialSelect.FailureReason, Is.EqualTo(OpenDenialReason.IdentityUnavailable));

        // 4. Duplicate instance across two ports
        WriteGrant(device: DeviceA);
        inventory.SetEntries(
        [
            new PnpPortInventoryEntry("COM9", DeviceA, 1000),
            new PnpPortInventoryEntry("COM10", DeviceA, 1000),
        ]);
        ClosedPolicySelectionResult dupSelect = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 4);
        Assert.That(dupSelect.IsFound, Is.False);
        Assert.That(dupSelect.FailureReason, Is.EqualTo(OpenDenialReason.EndpointAmbiguous));

        // 5. Expired grant
        WriteGrant(device: DeviceA, startHours: -5, endHours: -1);
        inventory.SetEntries([new PnpPortInventoryEntry("COM9", DeviceA, 1000)]);
        ClosedPolicySelectionResult validSelect = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 5);
        ClosedPolicyOpenResult expiredOpen = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config, OpenScope.G1CanListenOnly, validSelect.Descriptor!, TimeSpan.FromMinutes(1));
        Assert.That(expiredOpen.IsAllowed, Is.False);
        Assert.That(expiredOpen.Decision.Reason, Is.EqualTo(OpenDenialReason.Expired));

        // 6. G2Reserved denied without distinct G2 approval
        WriteGrant(scope: "G2Reserved", device: DeviceA);
        ClosedPolicyOpenResult g2Open = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config, OpenScope.G2Reserved, validSelect.Descriptor!, TimeSpan.FromMinutes(1));
        Assert.That(g2Open.IsAllowed, Is.False);
        Assert.That(g2Open.Decision.Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));

        // 7. Locked closed-by-default ordinary build denies with 0 opens
        ClosedPolicyHostConfig lockedDefault = ClosedPolicyHostConfig.CreateLockedDefault(PolicyPath, inventory, leases, () => Now, Build);
        ClosedPolicyOpenResult lockedOpen = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            lockedDefault, OpenScope.G1CanListenOnly, validSelect.Descriptor!, TimeSpan.FromMinutes(1));
        Assert.That(lockedOpen.IsAllowed, Is.False);
        Assert.That(lockedOpen.Decision.Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));

        Assert.That(factory.CreateCount, Is.Zero, "All denied profiles must construct 0 physical objects.");
        Assert.That(factory.OpenCount, Is.Zero);
    }

    [Test]
    public void ConcurrentCliAndDesktopLeaseAttemptsAllowExactlyOneWinner()
    {
        WriteGrant(device: DeviceA);
        var inventory = new MutableFakeInventory([new PnpPortInventoryEntry("COM9", DeviceA, 1000)]);
        var factory = new CountingFakeTransportFactory();
        var sharedRegistry = new InProcessEndpointLeaseRegistry();

        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1);
        Assert.That(selected.IsFound, Is.True);

        ClosedPolicyHostConfig desktopConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, factory, sharedRegistry, () => Now, Build, ownerId: "desktop");
        ClosedPolicyHostConfig cliConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, factory, sharedRegistry, () => Now, Build, ownerId: "cli");

        using var barrier = new Barrier(2);
        ClosedPolicyOpenResult? desktopResult = null;
        ClosedPolicyOpenResult? cliResult = null;

        Task t1 = Task.Run(() =>
        {
            barrier.SignalAndWait();
            desktopResult = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
                desktopConfig, OpenScope.G1CanListenOnly, selected.Descriptor!, TimeSpan.FromMinutes(1));
        });
        Task t2 = Task.Run(() =>
        {
            barrier.SignalAndWait();
            cliResult = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
                cliConfig, OpenScope.G1CanListenOnly, selected.Descriptor!, TimeSpan.FromMinutes(1));
        });

        Task.WaitAll(t1, t2);

        ClosedPolicyOpenResult[] results = [desktopResult!, cliResult!];
        Assert.That(results.Count(r => r.IsAllowed), Is.EqualTo(1), "Exactly one caller may win the endpoint lease.");
        Assert.That(results.Count(r => !r.IsAllowed && r.LeaseConflictReason is not null), Is.EqualTo(1));
        Assert.That(factory.CreateCount, Is.EqualTo(1));
        Assert.That(factory.OpenCount, Is.EqualTo(1));

        ClosedPolicyOpenResult winner = results.Single(r => r.IsAllowed);
        winner.Transport!.Dispose();
        winner.Lease!.Dispose();

        // Also verify CLI PhysicalOpenGate honors the shared lease registry while Desktop holds a lease.
        Assert.That(sharedRegistry.TryAcquire(selected.Descriptor!, "desktop", out IEndpointLease? held, out _), Is.True);
        try
        {
            var cliServices = new PhysicalOpenServices(
                PolicyPath,
                new FakeCatalog([new EndpointSnapshot("COM9", DeviceA, "1000")]),
                new FakeCliTransportFactory(),
                () => Now,
                Build,
                sharedRegistry);
            OpenDecision cliGateDecision = PhysicalOpenGate.OpenRevalidated(
                cliServices,
                OpenScope.G1CanListenOnly,
                new EndpointSnapshot("COM9", DeviceA, "1000"),
                TimeSpan.FromMinutes(1),
                new FakeCliTransport(),
                out bool cliOpened);
            Assert.That(cliGateDecision.IsAllowed, Is.False);
            Assert.That(cliOpened, Is.False);
        }
        finally
        {
            held!.Dispose();
        }
    }

    [Test]
    public async Task CliCommandHoldingLeaseBlocksDesktopAndReleasesOnCompletion()
    {
        WriteGrant(device: DeviceA);
        var inventory = new MutableFakeInventory([new PnpPortInventoryEntry("COM9", DeviceA, 1000)]);
        var sharedRegistry = new InProcessEndpointLeaseRegistry();
        var blockingCliTransport = new BlockingCliTransport();
        var cliFactory = new SingleInstanceCliTransportFactory(blockingCliTransport);
        var cliServices = new PhysicalOpenServices(
            PolicyPath,
            new FakeCatalog([new EndpointSnapshot("COM9", DeviceA, "1000")]),
            cliFactory,
            () => Now,
            Build,
            sharedRegistry);

        var desktopFactory = new CountingFakeTransportFactory();
        ClosedPolicyHostConfig desktopConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, desktopFactory, sharedRegistry, () => Now, Build, ownerId: "desktop");
        ClosedPolicyEndpointDescriptor selected = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1).Descriptor!;

        string cliWorkspace = Path.Combine(_dir, "cli-ws");
        using var cliOut = new StringWriter();
        using var cliErr = new StringWriter();
        Task<int> cliTask = AcquireCanCommand.RunAsync(
            ["--port", "COM9", "--workspace", cliWorkspace, "--session", "sb15-cli-hold", "--duration", "1"],
            cliOut,
            cliErr,
            cliServices);

        await blockingCliTransport.Opened.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(sharedRegistry.IsLeased("COM9"), Is.True, "CLI command must hold an active IEndpointLease while open.");

        // Desktop attempt while CLI holds the lease must be denied with 0 constructions/opens.
        ClosedPolicyOpenResult desktopBlocked = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            desktopConfig, OpenScope.G1CanListenOnly, selected, TimeSpan.FromMinutes(1));
        Assert.That(desktopBlocked.IsAllowed, Is.False);
        Assert.That(desktopBlocked.LeaseConflictReason, Is.Not.Null.And.Contains("cli"));
        Assert.That(desktopFactory.CreateCount, Is.Zero);
        Assert.That(desktopFactory.OpenCount, Is.Zero);

        // Allow CLI command to finish and dispose its lease.
        blockingCliTransport.Release();
        await cliTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(sharedRegistry.IsLeased("COM9"), Is.False, "CLI command must dispose its IEndpointLease on exit.");

        // Desktop can now acquire cleanly.
        ClosedPolicyOpenResult desktopAllowed = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            desktopConfig, OpenScope.G1CanListenOnly, selected, TimeSpan.FromMinutes(1));
        Assert.That(desktopAllowed.IsAllowed, Is.True);
        desktopAllowed.Transport!.Dispose();
        desktopAllowed.Lease!.Dispose();
    }

    [Test]
    public void CoreAdaptersWireAndReplayRemainFreeOfSerialPortTypes()
    {
        Assembly[] assemblies =
        [
            typeof(RecordingCoordinator).Assembly,
            typeof(DiagnosticSessionReplay).Assembly,
            typeof(ClosedPolicyAcquisitionHost).Assembly,
        ];

        foreach (Assembly asm in assemblies.Distinct())
        {
            Assert.That(asm.GetReferencedAssemblies().Select(r => r.Name), Does.Not.Contain("System.IO.Ports"));
            Assert.That(asm.GetTypes().Select(t => t.FullName), Has.None.Contains("SerialPort"));
        }
    }

    private sealed class MutableFakeInventory(IReadOnlyList<PnpPortInventoryEntry> initial) : IPnpPortInventoryProvider
    {
        private IReadOnlyList<PnpPortInventoryEntry> _entries = initial;
        public void SetEntries(IReadOnlyList<PnpPortInventoryEntry> entries) => _entries = entries;
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => _entries;
    }

    private sealed class CountingFakeTransportFactory : IClosedPolicyTransportFactory
    {
        public int CreateCount { get; private set; }
        public int OpenCount { get; private set; }

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
        {
            CreateCount++;
            return new FakeTransport(() => OpenCount++);
        }
    }

    private sealed class FakeTransport(Action onOpen) : IClosedPolicyTransport
    {
        private readonly MemoryStream _stream = new();
        public Stream BaseStream => _stream;
        public int BytesToRead => 0;
        public void Open() => onOpen();
        public void Dispose() => _stream.Dispose();
    }

    private sealed class FakeCatalog(IReadOnlyList<EndpointSnapshot> snapshots) : IEndpointCatalog
    {
        public IReadOnlyList<EndpointSnapshot> Snapshot() => snapshots;
    }

    private sealed class FakeCliTransportFactory : ITransportFactory
    {
        public IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize) => new FakeCliTransport();
    }

    private sealed class FakeCliTransport : IOpenableTransport
    {
        private readonly MemoryStream _stream = new();
        public Stream BaseStream => _stream;
        public int BytesToRead => 0;
        public void Open() { }
        public void Dispose() => _stream.Dispose();
    }

    private sealed class SingleInstanceCliTransportFactory(IOpenableTransport instance) : ITransportFactory
    {
        public IOpenableTransport Create(string portName, int readBufferSize, int writeBufferSize) => instance;
    }

    private sealed class BlockingCliTransport : IOpenableTransport
    {
        private readonly BlockingReadStream _stream = new();
        private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Opened => _opened.Task;
        public Stream BaseStream => _stream;
        public int BytesToRead => 0;
        public void Open() => _opened.TrySetResult();
        public void Release() => _stream.Release();
        public void Dispose()
        {
            _stream.Release();
            _stream.Dispose();
        }

        private sealed class BlockingReadStream : Stream
        {
            private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Release() => _release.TrySetResult();
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => 0;
            public override long Position { get => 0; set { } }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => 0;
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                return 0;
            }
            public override long Seek(long offset, SeekOrigin origin) => 0;
            public override void SetLength(long value) { }
            public override void Write(byte[] buffer, int offset, int count) { }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        }
    }
}
