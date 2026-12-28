using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;
using PretendAdapter = OpenVehicleLab.Adapters.Wire.Tests.BluetoothAdapterTests.PretendAdapter;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>USB-OBD-01: commercial USB adapters. Pretend adapters and device lists only; no port is touched.</summary>
[TestFixture]
public sealed class UsbObdAdapterTests
{
    private const string Build = "test-build";
    private const string Ftdi = @"USB\VID_0403&PID_6001\SYNTHFT1";
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] CheckCommands = ["ATZ", "ATE0", "ATI", "STI", "ATRV", "ATAT1"];
    private static readonly int[] FirstTwoSpeeds = [115200, 38400];
    private static readonly int[] FirstSpeedOnly = [115200];
    private static readonly string[] PretendCode = ["P0301"];

    private static PnpPortInventoryEntry Direct(string id = Ftdi, long? arrival = 1) => new("COM5", id, arrival);

    /// <summary>How Windows really lists an FTDI cable: the port has its own id, and the serial number is on its parent.</summary>
    private static PnpPortInventoryEntry AsWindowsListsFtdi(string serial = "SYNTHFT1", long? arrival = 1, long? parentArrival = 1) =>
        new("COM5", $@"FTDIBUS\VID_0403+PID_6001+{serial}A\0000", arrival, $@"USB\VID_0403&PID_6001\{serial}", parentArrival);

    [Test]
    public void ASerialCableStaysLockedOutOfEveryOtherScope(
        [Values(OpenScope.SyntheticUsb, OpenScope.G1CanListenOnly, OpenScope.BenchPretendCar, OpenScope.G3CarRead, OpenScope.G2CarListen)] OpenScope scope,
        [Values] bool asWindowsListsIt)
    {
        using var world = new World(scope, DeviceRole.UsbCaptureBridge) { Present = [asWindowsListsIt ? AsWindowsListsFtdi() : Direct()] };
        Assert.That(ClosedPolicyEndpointSelector.Select(world, "COM5", 1).FailureReason, Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));

        // Even a descriptor taken from the USB adapter route, or made by hand, does not get it through.
        ClosedPolicyEndpointDescriptor usb = ClosedPolicyEndpointSelector.SelectUsbObd(world, "COM5", 1).Descriptor!;
        foreach (ClosedPolicyEndpointDescriptor endpoint in new[] { usb, usb with { Role = DeviceRole.UsbCaptureBridge } })
        {
            Assert.That(world.TryOpen(scope, endpoint, ModeFor(scope)).Reason, Is.EqualTo(OpenDenialReason.LogOnlyEndpoint));
        }

        Assert.That(world.Speeds, Is.Empty);
    }

    [Test]
    public void TheSameCableOpensUnderItsOwnScopes(
        [Values(OpenScope.G3UsbObdAdapter, OpenScope.G3UsbObdRead)] OpenScope scope,
        [Values] bool asWindowsListsIt)
    {
        using var world = new World(scope, DeviceRole.UsbObdAdapter) { Present = [asWindowsListsIt ? AsWindowsListsFtdi() : Direct()] };
        Assert.That(world.TryOpen(scope, world.Select()).IsAllowed, Is.True);
        Assert.That(world.Speeds, Is.EqualTo(FirstSpeedOnly));
    }

    [TestCase(@"USB\VID_0403&PID_6001\6&1A2B3C&0&2", null)]
    [TestCase(@"USB\VID_1A86&PID_7523\5&1A2B3C&0&1", null)]
    [TestCase(@"FTDIBUS\VID_0403+PID_6001+6&1A2B3C&0&2\0000", @"USB\VID_0403&PID_6001\6&1A2B3C&0&2")]
    public void ACableWithoutASerialNumberIsRefused(string id, string? parent)
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter)
        {
            Present = [new PnpPortInventoryEntry("COM5", id, 1, parent, 1)],
        };
        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.SelectUsbObd(world, "COM5", 1);
        Assert.That(selected.FailureReason, Is.EqualTo(OpenDenialReason.IdentityUnavailable));
        Assert.That(world.TryOpen(OpenScope.G3UsbObdAdapter, selected.Descriptor!).Reason, Is.EqualTo(OpenDenialReason.IdentityUnavailable));
    }

    [Test]
    public void ACableWithoutAnArrivalTimeIsRefused()
    {
        foreach (PnpPortInventoryEntry port in new[] { Direct(arrival: null), AsWindowsListsFtdi(arrival: null), AsWindowsListsFtdi(parentArrival: null) })
        {
            using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter) { Present = [port] };
            ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.SelectUsbObd(world, "COM5", 1);
            Assert.That(selected.FailureReason, Is.EqualTo(OpenDenialReason.ArrivalUnavailable));
            Assert.That(world.TryOpen(OpenScope.G3UsbObdAdapter, selected.Descriptor!).Reason, Is.EqualTo(OpenDenialReason.ArrivalUnavailable));
        }
    }

    [Test]
    public void AReplugAfterSelectionIsRefused()
    {
        using var world = new World(OpenScope.G3UsbObdRead, DeviceRole.UsbObdAdapter) { Present = [AsWindowsListsFtdi()] };
        ClosedPolicyEndpointDescriptor selected = world.Select();
        world.Present = [AsWindowsListsFtdi(parentArrival: 2)];
        Assert.That(world.TryOpen(OpenScope.G3UsbObdRead, selected).Reason, Is.EqualTo(OpenDenialReason.ArrivalChanged));
    }

    [Test]
    public void OurOwnBoardIsNeverAnAdapter()
    {
        const string board = @"USB\VID_303A&PID_1001\SYNTH_BOARD";
        using var world = new World(OpenScope.G3UsbObdRead, DeviceRole.UsbObdAdapter, board) { Present = [Direct(board)] };
        ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.SelectUsbObd(world, "COM5", 1);
        Assert.Multiple(() =>
        {
            Assert.That(selected.FailureReason, Is.EqualTo(OpenDenialReason.RoleMismatch));
            Assert.That(world.TryOpen(OpenScope.G3UsbObdRead, selected.Descriptor! with { Role = DeviceRole.UsbObdAdapter }).Reason, Is.EqualTo(OpenDenialReason.RoleMismatch));
            Assert.That(UsbObdAdapters.List(world), Is.Empty);
        });
    }

    [TestCase(OpenScope.G3UsbObdRead, DeviceRole.UsbCaptureBridge, OpenScope.G3UsbObdRead)]
    [TestCase(OpenScope.G3UsbObdRead, DeviceRole.UartLogBridge, OpenScope.G3UsbObdRead)]
    [TestCase(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter, OpenScope.G3UsbObdRead)]
    [TestCase(OpenScope.G3UsbObdRead, DeviceRole.UsbObdAdapter, OpenScope.G3UsbObdAdapter)]
    [TestCase(OpenScope.G3CarRead, DeviceRole.UsbObdAdapter, OpenScope.G3CarRead)]
    [TestCase(OpenScope.G3BluetoothRead, DeviceRole.UsbObdAdapter, OpenScope.G3UsbObdRead)]
    public void AnotherScopeOrRoleOpensNothing(OpenScope granted, DeviceRole role, OpenScope asked)
    {
        using var world = new World(granted, role);
        Assert.That(world.TryOpen(asked, world.Select()).IsAllowed, Is.False);
        Assert.That(world.Speeds, Is.Empty);
    }

    [Test]
    public void OnlyTheCarBuildMayOpenIt(
        [Values(OpenScope.G3UsbObdAdapter, OpenScope.G3UsbObdRead)] OpenScope scope,
        [Values(ClosedPolicyCompositionMode.LockedClosed, ClosedPolicyCompositionMode.ApprovedBench)] ClosedPolicyCompositionMode mode)
    {
        using var world = new World(scope, DeviceRole.UsbObdAdapter);
        Assert.That(world.TryOpen(scope, world.Select(), mode).Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));
        Assert.That(world.Speeds, Is.Empty);
    }

    [Test]
    public void OnlyReviewedSpeedsAndOnlyForThisRoute()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter);
        ClosedPolicyEndpointDescriptor endpoint = world.Select();
        ClosedPolicyHostConfig config = world.Config();
        Assert.Throws<ArgumentOutOfRangeException>(() => CarReaderTransport.OpenUsbObdAdapter(config, endpoint, TimeSpan.FromMinutes(1), 9600));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            config, OpenScope.G3CarRead, endpoint, TimeSpan.FromMinutes(1), baudRate: 38400));
        Assert.That(world.Speeds, Is.Empty);
    }

    [Test]
    public async Task TheCheckLinkTakesOnlyItsSixCommands()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter);
        await using CarReaderTransport link = world.OpenCheck(115200);
        foreach (string command in CheckCommands)
        {
            await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        }

        foreach (string command in new[] { "010C", "010C1", "0100", "03", "04", "0902", "ATSP0", "ATSP6", "OVLS", "OVLB 1", "OVLB 0", "ATDPN", "STDI", "" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None), command);
        }

        Assert.That(world.Adapter.Commands, Is.EqualTo(CheckCommands));
    }

    [Test]
    public async Task TheReadLinkTakesOnlyApprovedReads()
    {
        using var world = new World(OpenScope.G3UsbObdRead, DeviceRole.UsbObdAdapter);
        await using CarReaderTransport link = world.OpenRead();
        string[] allowed = [.. CarReadTable.Entries.Select(static e => e.RequestHex), "010C1", "ATZ", "ATSP6"];
        foreach (string command in allowed)
        {
            await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        }

        foreach (string command in new[] { "04", "08", "0902", "ATSP0", "OVLS", "OVLB 1", "OVLB 0", "ATI", "STI", "ATAT1", "02\r04\r00" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None), command);
        }

        Assert.That(world.Adapter.Commands, Is.EqualTo(allowed));
    }

    [TestCase("STN2255 v5.6.5\r\r>", "STN2255 v5.6.5")]
    [TestCase("STI\rSTN1170 v4.2.0\r\r>", "STN1170 v4.2.0")]
    [TestCase("?\r\r>", null)]
    [TestCase("\r\r>", null)]
    public async Task TheCheckReportsTheChipWhenThereIsOne(string reply, string? expected)
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter);
        world.Adapter.Sequences["STI"] = new([reply]);

        UsbObdAdapterCheck check = await UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(check.Adapter.Chip, Is.EqualTo(expected));
            Assert.That(check.Adapter.Summary.Contains("STI", StringComparison.Ordinal), Is.EqualTo(expected is not null));
            Assert.That(check.BaudRate, Is.EqualTo(115200));
            Assert.That(world.Adapter.Commands, Is.EqualTo(CheckCommands));
        });
    }

    [Test]
    public async Task TheCheckFindsASlowerAdapterAndClosesEachTry()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter) { AnswersAt = 38400 };
        UsbObdAdapterCheck check = await UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None, TimeSpan.FromMilliseconds(200));
        Assert.That(check.BaudRate, Is.EqualTo(38400));
        Assert.That(world.Speeds, Is.EqualTo(FirstTwoSpeeds));
        Assert.That(world.Leases.IsLeased("COM5"), Is.False);
    }

    [Test]
    public async Task TextLeftOverFromAWrongSpeedDoesNotHideTheAdapter()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter) { AnswersAt = 38400 };
        world.Adapter.Sequences["ATZ"] = new(["x~ATZ\r?\r\r>"]);
        UsbObdAdapterCheck check = await UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None, TimeSpan.FromMilliseconds(200));
        Assert.That(check.BaudRate, Is.EqualTo(38400));
    }

    [Test]
    public void ADeviceThatNeverAnswersGivesAPlainReasonAfterEverySpeed()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter) { AnswersAt = 0 };
        IOException? error = Assert.ThrowsAsync<IOException>(
            () => UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None, TimeSpan.FromMilliseconds(50)));
        Assert.That(error!.Message, Does.Contain("No ELM327/STN adapter answered"));
        Assert.That(world.Speeds, Is.EqualTo(UsbObdAdapters.BaudRates));
    }

    [Test]
    public void AnAdapterThatStopsPartWayIsNotTriedAtOtherSpeeds()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter);
        world.Adapter.Sequences["STI"] = new([""]);
        IOException? error = Assert.ThrowsAsync<IOException>(
            () => UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None, TimeSpan.FromMilliseconds(200)));
        Assert.That(error!.Message, Does.Contain("did not answer in time"));
        Assert.That(world.Speeds, Is.EqualTo(FirstSpeedOnly));
        Assert.That(world.Leases.IsLeased("COM5"), Is.False);
    }

    [Test]
    public void AnAdapterUnpluggedDuringTheCheckIsNotOpenedAgain()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter) { AnswersAt = 0, UnplugAfterOpens = 1 };
        Assert.ThrowsAsync<OpenRefusedException>(
            () => UsbObdAdapters.CheckAsync(world.OpenCheck, CancellationToken.None, TimeSpan.FromMilliseconds(50)));
        Assert.That(world.Speeds, Is.EqualTo(FirstSpeedOnly));
    }

    [Test]
    public void TheListSaysWhyADeviceCannotBeUsed()
    {
        using var world = new World(OpenScope.G3UsbObdAdapter, DeviceRole.UsbObdAdapter)
        {
            Present =
            [
                AsWindowsListsFtdi(),
                new("COM6", @"USB\VID_1A86&PID_7523\5&1A2B3C&0&1", 1),
                new("COM7", @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&002C\8&1A2B3C&0&0A1B2C3D4E5F_C00000000", 1),
                new("COM1", @"ACPI\PNP0501\0", 1),
            ],
        };
        IReadOnlyList<UsbObdAdapterChoice> found = UsbObdAdapters.List(world);
        Assert.Multiple(() =>
        {
            Assert.That(found.Select(static f => (f.PortName, f.CanConnect)), Is.EqualTo(new[] { ("COM5", true), ("COM6", false) }));
            Assert.That(found[1].Description, Does.Contain("no USB serial number"));
            Assert.That(found[0].Description, Does.Not.Contain("SYNTHFT1"));
            Assert.That(world.Speeds, Is.Empty);
        });
    }

    [Test]
    public async Task ARecordingThroughAUsbAdapterIsSavedAsPhysicalEvidence()
    {
        using var world = new World(OpenScope.G3UsbObdRead, DeviceRole.UsbObdAdapter) { Present = [AsWindowsListsFtdi()], AnswersAt = 500000 };
        world.Adapter.CarReplies = new()
        {
            ["ATDPN"] = "6",
            ["0100"] = "7E8 06 41 00 00 18 00 00",
            ["010C"] = "7E8 04 41 0C 0C 80",
            ["03"] = "7E8 04 43 01 03 01",
        };
        CarProfile car = CarProfile.All.Single(static c => c.Id == "lexus-is250-2011");
        string folder = Path.Combine(Path.GetTempPath(), "ovl-usb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new SqliteSessionStore(folder);
            await using (var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateUsbObdAdapter(car)))
            {
                await session.ConnectAsync(world.OpenRead(500000));
                Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("010C", out ElmApprovedOperation? rpm), Is.True);
                await RecordingCoordinator.RecordAsync(
                    session.CreateRecordingSource([rpm!], TimeSpan.Zero, 2, onObservation: null), store, sessionId: "usb-test");
            }

            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("usb-test");
            DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
            Assert.Multiple(() =>
            {
                Assert.That(reader.Header.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
                Assert.That(reader.Header.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
                Assert.That(reader.Header.Provenance.ScenarioId, Is.EqualTo("car-lexus-is250-2011-usb"));
                Assert.That(reader.Header.Completeness, Is.EqualTo(OpenVehicleLab.Core.Quality.CompletenessStatus.Complete));
                Assert.That(ShareSafeSummary.DescribeSource(reader.Header.Provenance), Is.EqualTo("real car (unverified)"));
                Assert.That(report.ReportedDtcs.Select(static d => d.DisplayCode), Is.EqualTo(PretendCode));
                Assert.That(world.Adapter.Commands, Has.No.Member("ATSP0").And.No.Member("OVLS").And.No.Member("STI"));
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static ClosedPolicyCompositionMode ModeFor(OpenScope scope) =>
        scope is OpenScope.SyntheticUsb or OpenScope.G1CanListenOnly
            ? ClosedPolicyCompositionMode.ApprovedBench
            : ClosedPolicyCompositionMode.ApprovedCarReader;

    [TestCase(OpenScope.G3UsbObdRead, ClosedPolicyCompositionMode.ApprovedCarReader)]
    [TestCase(OpenScope.G3UsbObdAdapter, ClosedPolicyCompositionMode.ApprovedCarReader)]
    [TestCase(OpenScope.G4UsbObdEnhancedRead, ClosedPolicyCompositionMode.LockedClosed)]
    [TestCase(OpenScope.G4UsbObdEnhancedRead, ClosedPolicyCompositionMode.ApprovedBench)]
    public void ReadingOtherModulesNeedsItsOwnPermissionAndTheCarBuild(OpenScope granted, ClosedPolicyCompositionMode mode)
    {
        using var world = new World(granted, DeviceRole.UsbObdAdapter);

        Assert.That(world.TryOpen(OpenScope.G4UsbObdEnhancedRead, world.Select(), mode).Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));
        Assert.That(world.Speeds, Is.Empty);
    }

    [Test]
    public async Task TheLinkForOtherModulesAddressesOneAndRefusesOrdinaryReads()
    {
        using var world = new World(OpenScope.G4UsbObdEnhancedRead, DeviceRole.UsbObdAdapter);
        Assert.That(world.TryOpen(OpenScope.G3UsbObdRead, world.Select()).IsAllowed, Is.False);
        await using CarReaderTransport link = world.OpenEnhancedRead();

        await link.WriteCommandAsync("ATSP6\r", CancellationToken.None);
        await link.WriteCommandAsync("ATSH 7E0\r", CancellationToken.None);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("ATSH 780\r", CancellationToken.None));
    }

    private sealed class World : IDisposable, IPnpPortInventoryProvider, IClosedPolicyTransportFactory
    {
        private readonly string _policy = Path.Combine(Path.GetTempPath(), $"ovl-usb-{Guid.NewGuid():N}.json");

        public World(OpenScope scope, DeviceRole role, string identity = Ftdi) => File.WriteAllText(_policy, $$"""
            {"schema":"ovl.open-authorization.v1","grants":[{"scope":"{{scope}}","role":"{{role}}",
            "deviceIdentity":"{{identity.Replace(@"\", @"\\", StringComparison.Ordinal)}}","buildId":"{{Build}}",
            "reviewedBy":"test","issuedUtc":"2030-01-01T11:00:00Z","expiresUtc":"2030-01-01T13:00:00Z"}]}
            """);

        public PnpPortInventoryEntry[] Present { get; set; } = [Direct()];
        public PretendAdapter Adapter { get; } = new();
        public InProcessEndpointLeaseRegistry Leases { get; } = new();
        public List<int> Speeds { get; } = [];
        public int AnswersAt { get; set; } = 115200;
        public int UnplugAfterOpens { get; set; } = int.MaxValue;

        public ClosedPolicyHostConfig Config(ClosedPolicyCompositionMode mode = ClosedPolicyCompositionMode.ApprovedCarReader) =>
            new(mode, _policy, this, this, Leases, static () => Now, Build, "test");

        public ClosedPolicyEndpointDescriptor Select() => ClosedPolicyEndpointSelector.SelectUsbObd(this, "COM5", 1).Descriptor!;

        public OpenDecision TryOpen(OpenScope scope, ClosedPolicyEndpointDescriptor endpoint, ClosedPolicyCompositionMode mode = ClosedPolicyCompositionMode.ApprovedCarReader) =>
            ClosedPolicyAcquisitionHost.TryOpenRevalidated(Config(mode), scope, endpoint, TimeSpan.FromMinutes(1)).Decision;

        // The port is chosen again for every try, as the app does.
        public CarReaderTransport OpenCheck(int baudRate)
        {
            ClosedPolicyEndpointDescriptor adapter = ClosedPolicyEndpointSelector.SelectUsbObd(this, "COM5", 1).Require();
            return CarReaderTransport.OpenUsbObdAdapter(Config(), adapter, TimeSpan.FromMinutes(1), baudRate);
        }

        public CarReaderTransport OpenEnhancedRead() =>
            CarReaderTransport.OpenUsbObdEnhancedRead(Config(), Select(), TimeSpan.FromMinutes(1));

        public CarReaderTransport OpenRead(int baudRate = 115200) =>
            CarReaderTransport.OpenUsbObdRead(Config(), Select(), TimeSpan.FromMinutes(1), baudRate);

        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => _unplugged ? [] : Present;

        private bool _unplugged;

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) =>
            throw new InvalidOperationException("The speed was not passed on.");

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize, int baudRate)
        {
            Speeds.Add(baudRate);
            return baudRate == AnswersAt ? Adapter : new PretendAdapter { Banner = string.Empty, Closed = () => _unplugged = Speeds.Count >= UnplugAfterOpens };
        }

        public void Dispose() => File.Delete(_policy);
    }
}
