using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>BLE-OBD-01: Bluetooth LE adapters. Pretend links and device lists only; no radio is used.</summary>
[TestFixture]
public sealed class BleGattTests
{
    private const string Build = "test-build";
    private const ulong Address = 0x0A1B2C3D4E5F;
    private const string Identity = @"BLE\0A1B2C3D4E5F";
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] CheckCommands = ["ATZ", "ATE0", "ATI", "STI", "ATRV", "ATAT1"];
    private static readonly string[] OpenOrder = ["list", "create", "list", "connect", "list"];
    private static readonly string[] PretendCodes = ["P0301", "P0171", "P0420"];
    private static readonly Guid Fff0 = new("0000fff0-0000-1000-8000-00805f9b34fb");

    [TestCase(OpenScope.G3BleAdapter)]
    [TestCase(OpenScope.G3BleRead)]
    public async Task APairedAdapterOpensUnderItsOwnScopeAndIsCheckedThreeTimes(OpenScope scope)
    {
        using var world = new World(scope);
        BleOpenResult result = await world.TryOpen(scope);
        Assert.Multiple(() =>
        {
            Assert.That(result.IsAllowed, Is.True, result.Decision.Message);
            Assert.That(result.Profile!.Service, Is.EqualTo(Fff0));
            Assert.That(world.Events, Is.EqualTo(OpenOrder));
            Assert.That(world.Link.Commands, Is.Empty);
        });
    }

    [TestCase(OpenScope.G3BleRead, DeviceRole.BluetoothSerial, OpenScope.G3BleRead)]
    [TestCase(OpenScope.G3BleRead, DeviceRole.UsbObdAdapter, OpenScope.G3BleRead)]
    [TestCase(OpenScope.G3BleRead, DeviceRole.UsbCaptureBridge, OpenScope.G3BleRead)]
    [TestCase(OpenScope.G3BleRead, DeviceRole.UartLogBridge, OpenScope.G3BleRead)]
    [TestCase(OpenScope.G3BleAdapter, DeviceRole.BluetoothLeGatt, OpenScope.G3BleRead)]
    [TestCase(OpenScope.G3BleRead, DeviceRole.BluetoothLeGatt, OpenScope.G3BleAdapter)]
    [TestCase(OpenScope.G3BluetoothRead, DeviceRole.BluetoothLeGatt, OpenScope.G3BluetoothRead)]
    [TestCase(OpenScope.G3UsbObdRead, DeviceRole.BluetoothLeGatt, OpenScope.G3UsbObdRead)]
    [TestCase(OpenScope.G3CarRead, DeviceRole.BluetoothLeGatt, OpenScope.G3CarRead)]
    public async Task AnotherScopeOrRoleIsRefusedBeforeALinkIsMade(OpenScope granted, DeviceRole role, OpenScope asked)
    {
        using var world = new World(granted, role);
        await world.AssertRefused(asked);
    }

    [Test]
    public async Task OnlyTheCarBuildMayOpenIt(
        [Values(OpenScope.G3BleAdapter, OpenScope.G3BleRead)] OpenScope scope,
        [Values(ClosedPolicyCompositionMode.LockedClosed, ClosedPolicyCompositionMode.ApprovedBench)] ClosedPolicyCompositionMode mode)
    {
        using var world = new World(scope) { Mode = mode };
        await world.AssertRefused(scope, OpenDenialReason.ScopeNotGranted);
    }

    /// <summary>The port gate must refuse too: a BLE scope never leads to a COM port, whatever the grant says.</summary>
    [Test]
    public void ABleScopeNeverOpensAPort(
        [Values(OpenScope.G3BleAdapter, OpenScope.G3BleRead)] OpenScope scope,
        [Values] ClosedPolicyCompositionMode mode)
    {
        var ports = new NoPorts();
        var config = new ClosedPolicyHostConfig(
            mode, "unused", ports, ports, new InProcessEndpointLeaseRegistry(), static () => Now, Build, "test");
        var endpoint = new ClosedPolicyEndpointDescriptor(DeviceRole.BluetoothLeGatt, Identity, null, "COM5", 1, "1");
        ClosedPolicyOpenResult result = ClosedPolicyAcquisitionHost.TryOpenRevalidated(config, scope, endpoint, TimeSpan.FromMinutes(1));
        Assert.That(result.Decision.Reason, Is.EqualTo(OpenDenialReason.RoleMismatch));
        Assert.That(ports.Created, Is.Zero);
    }

    public static IEnumerable<TestCaseData> UnusableDevices()
    {
        yield return new TestCaseData(new[] { Entry() with { IsPaired = false } }, OpenDenialReason.NotPaired);
        yield return new TestCaseData(new[] { Entry() with { Address = 0 } }, OpenDenialReason.IdentityUnavailable);
        yield return new TestCaseData(new[] { Entry() with { ArrivalStamp = null } }, OpenDenialReason.ArrivalUnavailable);
        yield return new TestCaseData(new[] { Entry(), Entry() with { WindowsId = "second" } }, OpenDenialReason.EndpointAmbiguous);
    }

    [TestCaseSource(nameof(UnusableDevices))]
    public async Task AnUnusableDeviceIsRefusedAndTheListSaysWhy(BleInventoryEntry[] present, OpenDenialReason reason)
    {
        using var world = new World(OpenScope.G3BleRead) { Present = present };
        await world.AssertRefused(OpenScope.G3BleRead, reason);

        BleAdapterChoice choice = (await BleAdapters.ListAsync(world, CancellationToken.None))[0];
        Assert.Multiple(() =>
        {
            Assert.That(choice.Problem, Is.EqualTo(reason));
            Assert.That(choice.CanConnect, Is.False);
            Assert.That(choice.Description, Does.Not.Contain("0A1B2C").And.Not.Contain("windows-id"));
        });
    }

    [Test]
    public async Task ADeviceThatChangedSinceItWasChosenIsRefused()
    {
        using var world = new World(OpenScope.G3BleRead);
        BleEndpoint chosen = BleEndpoint.From(Entry());
        foreach ((BleInventoryEntry[] now, OpenDenialReason reason) in new[]
        {
            (Array.Empty<BleInventoryEntry>(), OpenDenialReason.EndpointNotFound),
            ([Entry() with { ArrivalStamp = "paired-again" }], OpenDenialReason.ArrivalChanged),
            ([Entry() with { WindowsId = "other" }], OpenDenialReason.ArrivalChanged),
            ([Entry() with { Address = 0x0A1B2C3D4E60 }], OpenDenialReason.EndpointNotFound),
        })
        {
            world.Present = now;
            await world.AssertRefused(OpenScope.G3BleRead, reason, chosen);
        }
    }

    [Test]
    public async Task AListThatCannotBeReadIsRefused()
    {
        using var world = new World(OpenScope.G3BleRead) { ListFails = true };
        await world.AssertRefused(OpenScope.G3BleRead, OpenDenialReason.EndpointListUnavailable, BleEndpoint.From(Entry()));
    }

    /// <summary>Unpairing between two checks: 1 is after the first, 2 is while connecting.</summary>
    [TestCase(1, false)]
    [TestCase(2, true)]
    public async Task AnAdapterUnpairedWhileOpeningIsRefusedAndClosed(int listingsBeforeUnpair, bool connects)
    {
        using var world = new World(OpenScope.G3BleRead) { UnpairAfterListings = listingsBeforeUnpair };
        BleOpenResult result = await world.TryOpen(OpenScope.G3BleRead);
        Assert.Multiple(() =>
        {
            Assert.That(result.Decision.Reason, Is.EqualTo(OpenDenialReason.NotPaired));
            Assert.That(world.Events.Contains("connect"), Is.EqualTo(connects));
            world.AssertClosed();
        });
    }

    [Test]
    public async Task TheDeviceThatAnswersMustBeTheChosenPairedOne()
    {
        foreach ((BlePeer peer, OpenDenialReason reason) in new[]
        {
            (new BlePeer(0x0A1B2C3D4E60, true, [Fff0]), OpenDenialReason.IdentityMismatch),
            (new BlePeer(Address, false, [Fff0]), OpenDenialReason.NotPaired),
        })
        {
            using var world = new World(OpenScope.G3BleRead);
            world.Link.Peer = peer;
            BleOpenResult result = await world.TryOpen(OpenScope.G3BleRead);
            Assert.That(result.Decision.Reason, Is.EqualTo(reason));
            world.AssertClosed();
        }
    }

    // ---- found by the app's own search ----

    [TestCase(OpenScope.G3BleAdapter)]
    [TestCase(OpenScope.G3BleRead)]
    public async Task AnAdapterFoundBySearchOpensWithoutWindowsPairing(OpenScope scope)
    {
        using var world = new World(scope) { Present = [] };
        world.Link.Peer = new BlePeer(Address, false, [Fff0]);
        BleOpenResult result = await world.TryOpen(scope, BleEndpoint.From(Seen()));
        Assert.That(result.IsAllowed, Is.True, result.Decision.Message);
        Assert.That(world.Link.Commands, Is.Empty);
    }

    [Test]
    public async Task AFoundAdapterStillNeedsItsOwnPermission()
    {
        using var world = new World(OpenScope.G3BleAdapter) { Present = [] };
        await world.AssertRefused(OpenScope.G3BleRead, OpenDenialReason.ScopeNotGranted, BleEndpoint.From(Seen()));
        await world.AssertRefused(OpenScope.G3BleAdapter, OpenDenialReason.IdentityMismatch, BleEndpoint.From(Seen() with { Address = 0xC01B2C3D4E60 }));
        await world.AssertRefused(OpenScope.G3BleAdapter, OpenDenialReason.IdentityUnavailable, BleEndpoint.From(Seen() with { HasFixedAddress = false }));
        world.Time = Now.AddHours(2);
        await world.AssertRefused(OpenScope.G3BleAdapter, OpenDenialReason.Expired, BleEndpoint.From(Seen()));
    }

    [Test]
    public async Task AFoundDeviceThatIsAnotherOneOrOffersNoKnownServiceGetsNothingWritten()
    {
        foreach ((BlePeer peer, OpenDenialReason reason) in new[]
        {
            (new BlePeer(0x0A1B2C3D4E60, false, [Fff0]), OpenDenialReason.IdentityMismatch),
            (new BlePeer(Address, false, [Guid.NewGuid()]), OpenDenialReason.ProfileNotReviewed),
        })
        {
            using var world = new World(OpenScope.G3BleRead) { Present = [] };
            world.Link.Peer = peer;
            BleOpenResult result = await world.TryOpen(OpenScope.G3BleRead, BleEndpoint.From(Seen()));
            Assert.That(result.Decision.Reason, Is.EqualTo(reason));
            Assert.That(world.Link.Commands, Is.Empty);
            world.AssertClosed();
        }
    }

    [Test]
    public async Task SearchPutsLikelyAdaptersFirstAndHidesUnnamedStrangers()
    {
        var air = new PretendAir(
            Seen() with { Address = 0x0A1B2C3D4E70, Name = "Neighbour TV", Services = [], SignalDbm = -30 },
            Seen() with { Address = 0x0A1B2C3D4E71, Name = "", Services = [] },
            Seen() with { Address = 0x0A1B2C3D4E72, Name = "IOS-Vlink", Services = [], SignalDbm = -80 },
            Seen() with { Address = 0x0A1B2C3D4E73, Name = "", Services = [Fff0], SignalDbm = -50 },
            Seen() with { Address = 0x4A1B2C3D4E74, Name = "OBDII", HasFixedAddress = false });
        using var world = new World(OpenScope.G3BleRead) { Present = [] };
        BleSearchResult result = await BleAdapters.SearchAsync(world, air, TimeSpan.FromSeconds(8), CancellationToken.None);

        Assert.That(result.Choices.Select(static c => (c.Name, c.CanConnect, c.LooksLikeAdapter)), Is.EqualTo(new[]
        {
            ("Unnamed device", true, true), ("IOS-Vlink", true, true), ("Neighbour TV", true, false), ("OBDII", false, true),
        }));
        Assert.That(result.HiddenCount, Is.EqualTo(1));
        Assert.That(string.Concat(result.Choices.Select(static c => c.Description)), Does.Not.Contain("1B2C3D"));
        Assert.That(world.Events, Is.EqualTo("list".Split(' ')), "searching connects to nothing");
    }

    [Test]
    public async Task ADeviceThatIsBothPairedAndNearbyIsListedOnceAsPaired()
    {
        using var world = new World(OpenScope.G3BleRead);
        BleSearchResult result = await BleAdapters.SearchAsync(world, new PretendAir(Seen()), TimeSpan.FromSeconds(8), CancellationToken.None);
        BleAdapterChoice only = result.Choices.Single();
        Assert.That((only.Endpoint.IsFoundBySearch, only.LooksLikeAdapter, only.CanConnect), Is.EqualTo((false, true, true)));
    }

    [Test]
    public async Task ANameFromTheAirIsCleanedBeforeItIsShown()
    {
        using var world = new World(OpenScope.G3BleRead) { Present = [] };
        var air = new PretendAir(Seen() with { Name = "OBD\r\n\u202E" + new string('x', 200) });
        string name = (await BleAdapters.SearchAsync(world, air, TimeSpan.FromSeconds(8), CancellationToken.None)).Choices.Single().Name;
        Assert.That(name, Does.StartWith("OBDx").And.Length.EqualTo(40));
    }

    [TestCase(0x0A1B2C3D4E5FUL, false, true)]
    [TestCase(0xCA1B2C3D4E5FUL, true, true)]
    [TestCase(0x4A1B2C3D4E5FUL, true, false)]
    [TestCase(0x0A1B2C3D4E5FUL, true, false)]
    public void OnlyAddressesThatStayTheSameCount(ulong address, bool isRandom, bool isFixed) =>
        Assert.That(BleSighting.IsFixedAddress(address, isRandom), Is.EqualTo(isFixed));

    private static BleSighting Seen() => new(Address, IsRandomAddress: false, HasFixedAddress: true, "Pretend OBD", [Fff0], -60);

    [Test]
    public void ADeviceWithoutAReviewedServiceIsRefusedAndNothingIsWritten()
    {
        using var world = new World(OpenScope.G3BleAdapter);
        world.Link.Peer = new BlePeer(Address, true, [new Guid("0000180d-0000-1000-8000-00805f9b34fb"), Guid.NewGuid()]);
        OpenRefusedException? error = Assert.ThrowsAsync<OpenRefusedException>(world.OpenCheck);
        Assert.That(error!.Reason, Is.EqualTo(OpenDenialReason.ProfileNotReviewed));
        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("does not offer a Bluetooth LE service the app knows"));
            Assert.That(world.Link.Commands, Is.Empty);
            Assert.That(world.Link.Subscribed, Is.Null);
            world.AssertClosed();
        });
    }

    [Test]
    public async Task ASecondOpenOfTheSameAdapterIsRefusedWithoutShowingItsAddress()
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport first = await world.OpenRead();
        BleOpenResult second = await world.TryOpen(OpenScope.G3BleRead);
        Assert.That(second.IsAllowed, Is.False);
        Assert.That(second.Decision.Message, Does.Contain("already in use").And.Not.Contain("0A1B2C"));
    }

    [Test]
    public void AnAdapterThatDoesNotConnectOrSubscribeInTimeIsClosed([Values] bool hangsOnSubscribe)
    {
        using var world = new World(OpenScope.G3BleRead) { ConnectTimeout = TimeSpan.FromMilliseconds(100) };
        world.Link.HangOnConnect = !hangsOnSubscribe;
        world.Link.HangOnSubscribe = hangsOnSubscribe;
        IOException? error = Assert.ThrowsAsync<IOException>(world.OpenRead);
        Assert.That(error!.Message, Does.Contain("did not connect in time"));
        world.AssertClosed();
    }

    [Test]
    public void ALinkLostBeforeItIsReadyIsClosed()
    {
        using var world = new World(OpenScope.G3BleRead);
        world.Link.LostDuringSubscribe = true;
        Assert.That(Assert.ThrowsAsync<IOException>(world.OpenRead)!.Message, Does.Contain("disconnected"));
        world.AssertClosed();
    }

    [Test]
    public void TheReviewedProfilesAreExactlyTheseFour()
    {
        const string tail = "-0000-1000-8000-00805f9b34fb";
        const string nordic = "-b5a3-f393-e0a9-e50e24dcca9e";
        Assert.That(
            BleGattProfiles.All.Select(static p => $"{p.Service} {p.Notify} {p.Write}"),
            Is.EqualTo(new[]
            {
                $"0000fff0{tail} 0000fff1{tail} 0000fff2{tail}",
                $"0000ffe0{tail} 0000ffe1{tail} 0000ffe1{tail}",
                $"000018f0{tail} 00002af0{tail} 00002af1{tail}",
                $"6e400001{nordic} 6e400003{nordic} 6e400002{nordic}",
            }));
        foreach (BleGattProfile profile in BleGattProfiles.All)
        {
            Assert.That(BleGattProfiles.Find([Guid.NewGuid(), profile.Service]), Is.EqualTo(profile));
        }
    }

    [Test]
    public async Task TheCheckLinkTakesOnlyItsSixCommands()
    {
        using var world = new World(OpenScope.G3BleAdapter);
        await using BleGattElmTransport link = await world.OpenCheck();
        foreach (string command in CheckCommands)
        {
            await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        }

        AssertRefusedText(link, ["010C\r", "010C1\r", "0100\r", "03\r", "04\r", "0902\r", "ATSP0\r", "ATSP6\r", "OVLS\r", "OVLB 1\r", "OVLB 0\r", "02\r04\r00\r", "ATZ\r\r", "ATZ", "ATI\r04\r", "atz\r", "\r", ""]);
        Assert.That(world.Link.Commands, Is.EqualTo(CheckCommands));
    }

    [Test]
    public async Task TheReadLinkTakesOnlyApprovedReads()
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport link = await world.OpenRead();
        world.Link.OnCommand = static _ => true; // Nobody reads the replies here.
        string[] allowed = [.. CarReadTable.Entries.Select(static e => e.RequestHex), "010C1", "ATZ", "ATSP6"];
        foreach (string command in allowed)
        {
            await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        }

        AssertRefusedText(link, ["04\r", "08\r", "0902\r", "ATSP0\r", "OVLS\r", "OVLB 1\r", "OVLB 0\r", "ATI\r", "STI\r", "ATAT1\r", "02\r04\r00\r", "010C\r\r", "01 0C\r"]);
        Assert.That(world.Link.Commands, Is.EqualTo(allowed));
    }

    [Test]
    public async Task NothingIsWrittenAfterThePermittedTime()
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport link = await world.OpenRead();
        world.Time = Now.AddMinutes(1);
        Assert.ThrowsAsync<IOException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
        Assert.That(world.Link.Commands, Is.Empty);
    }

    [TestCase(20, new[] { 20, 20, 5 })]
    [TestCase(3, new[] { 20, 20, 5 })]
    [TestCase(0, new[] { 20, 20, 5 })]
    [TestCase(30, new[] { 30, 15 })]
    [TestCase(244, new[] { 45 })]
    public void LongTextIsCutIntoPiecesInOrder(int maxWrite, int[] expected)
    {
        byte[] text = [.. Enumerable.Range(0, 45).Select(static i => (byte)i)];
        ReadOnlyMemory<byte>[] pieces = [.. BleGattElmTransport.Split(text, maxWrite)];
        Assert.That(pieces.Select(static p => p.Length), Is.EqualTo(expected));
        Assert.That(pieces.SelectMany(static p => p.ToArray()), Is.EqualTo(text));
    }

    [Test]
    public async Task AWriteThatIsCutOffEndsTheLink()
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport link = await world.OpenRead();
        using var cancel = new CancellationTokenSource();
        world.Link.BeforeWrite = token =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
        };
        Assert.CatchAsync<OperationCanceledException>(async () => await link.WriteCommandAsync("010C\r", cancel.Token));
        world.Link.BeforeWrite = null;

        IOException? error = Assert.ThrowsAsync<IOException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
        Assert.That(error!.Message, Does.Contain("cut off"));
        Assert.That(world.Link.Commands, Is.Empty);
    }

    [TestCase(BleGattElmTransport.MaxBufferedChunks, 20, false)]
    [TestCase(BleGattElmTransport.MaxBufferedChunks + 1, 20, true)]
    [TestCase(32, 512, false)]
    [TestCase(33, 512, true)]
    public async Task TooMuchUnreadDataStopsTheLinkInsteadOfLosingBytes(int chunks, int size, bool stops)
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport link = await world.OpenRead();
        for (int i = 0; i < chunks; i++)
        {
            world.Link.Notify(new string('A', size));
        }

        if (stops)
        {
            Assert.That(Assert.ThrowsAsync<IOException>(async () => await link.ReadChunkAsync(CancellationToken.None))!.Message, Does.Contain("some was lost"));
            Assert.ThrowsAsync<IOException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
            return;
        }

        // Reading frees the space again, so a long session never runs out.
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < chunks; i++)
            {
                Assert.That((await link.ReadChunkAsync(CancellationToken.None))!, Has.Length.EqualTo(size));
            }

            for (int i = 0; i < chunks; i++)
            {
                world.Link.Notify(new string('A', size));
            }
        }
    }

    [Test]
    public async Task ADisconnectEndsAWaitingReadAndIsFinal()
    {
        using var world = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport link = await world.OpenRead();
        world.Link.Notify("7E8 04 41");
        Assert.That(await link.ReadChunkAsync(CancellationToken.None), Is.EqualTo("7E8 04 41"));
        Task<string?> waiting = link.ReadChunkAsync(CancellationToken.None).AsTask();

        world.Link.Lose();

        Assert.That(Assert.ThrowsAsync<IOException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)))!.Message, Does.Contain("disconnected"));
        world.Link.Notify("0C 80\r\r>");
        Assert.ThrowsAsync<IOException>(async () => await link.ReadChunkAsync(CancellationToken.None));
        Assert.ThrowsAsync<IOException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
        Assert.That(world.Events.Count(static e => e == "connect"), Is.EqualTo(1));
        Assert.That(world.Link.Commands, Is.Empty);
    }

    [Test]
    public async Task ClosingReleasesTheLinkOnceAndEndsAWaitingRead()
    {
        using var world = new World(OpenScope.G3BleRead);
        BleGattElmTransport link = await world.OpenRead();
        Task<string?> waiting = link.ReadChunkAsync(CancellationToken.None).AsTask();
        await link.DisposeAsync();
        await link.DisposeAsync();
        Assert.CatchAsync<IOException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await link.WriteCommandAsync("ATZ\r", CancellationToken.None));
        world.AssertClosed();
    }

    [TestCase("STN2255 v5.6.5", "STN2255 v5.6.5")]
    [TestCase("?", null)]
    public async Task TheCheckDescribesTheAdapter(string chip, string? expected)
    {
        using var world = new World(OpenScope.G3BleAdapter);
        world.Link.Replies["STI"] = chip;
        world.Link.Replies["ATRV"] = "12.4V";
        await using BleGattElmTransport link = await world.OpenCheck();
        AdapterCheck check = await BleAdapters.CheckAsync(link, CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(check.Name, Is.EqualTo("ELM327 v1.5"));
            Assert.That(check.Chip, Is.EqualTo(expected));
            Assert.That(check.Volts, Is.EqualTo(12.4));
            Assert.That(world.Link.Commands, Is.EqualTo(CheckCommands));
        });
    }

    [Test]
    public async Task AnAdapterLostDuringTheCheckGivesAPlainReason()
    {
        using var world = new World(OpenScope.G3BleAdapter);
        world.Link.LoseOn = "STI";
        await using BleGattElmTransport link = await world.OpenCheck();
        Assert.That(
            Assert.CatchAsync<IOException>(() => BleAdapters.CheckAsync(link, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)))!.Message,
            Does.Contain("disconnected"));
    }

    [TestCase(@"BTHLE\DEV_0A1B2C3D4E5F\7&1A2B3C&1&0A1B2C3D4E5F", Address)]
    [TestCase(@"bthle\dev_0a1b2c3d4e5f\x", Address)]
    [TestCase(@"BTHLE\DEV_000000000000\x", null)]
    [TestCase(@"BTHLE\DEV_0A1B2C3D4E\x", null)]
    [TestCase(@"BTHLE\DEV_0A1B2C3D4E5F", null)]
    [TestCase(@"BTHENUM\DEV_0A1B2C3D4E5F\x", null)]
    [TestCase(@"BTHLEDEVICE\{0000FFF0-0000-1000-8000-00805F9B34FB}\x", null)]
    public void TheAddressIsReadOnlyFromAPairedLeDevice(string id, ulong? expected) =>
        Assert.That(BleAdapters.TryGetAddress(id), Is.EqualTo(expected));

    /// <summary>A long reply after "please wait", in 20-byte pieces, saved as evidence of a real car.</summary>
    [Test]
    public async Task ARecordingInTwentyBytePiecesIsSavedAsPhysicalEvidence()
    {
        await RecordAsync(cycles: 2, _ => { }, (reader, report, world) => Assert.Multiple(() =>
        {
            Assert.That(reader.Header.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
            Assert.That(reader.Header.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
            Assert.That(reader.Header.Provenance.ScenarioId, Is.EqualTo("car-lexus-is250-2011-ble"));
            Assert.That(reader.Header.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(ShareSafeSummary.DescribeSource(reader.Header.Provenance), Is.EqualTo("real car (unverified)"));
            Assert.That(report.ReportedDtcs.Select(static d => d.DisplayCode), Is.EquivalentTo(PretendCodes));
            Assert.That(world.Link.Commands, Has.No.Member("ATSP0").And.No.Member("OVLS").And.No.Member("STI"));
        }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ALossOrDisconnectWhileRecordingIsSavedAsIncomplete(bool overflow)
    {
        await RecordAsync(cycles: 50, link =>
        {
            int asked = 0;
            link.OnCommand = command =>
            {
                if (command != "010C" || ++asked < 3)
                {
                    return false;
                }

                if (overflow)
                {
                    for (int i = 0; i <= BleGattElmTransport.MaxBufferedChunks; i++)
                    {
                        link.Notify("7E8 04 41 0C 0C 80\r");
                    }
                }
                else
                {
                    link.Notify("7E8 04 41");
                    link.Lose();
                }

                return true;
            };
        }, (reader, _, world) =>
        {
            Assert.That(reader.Header.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
            Assert.That(world.Events.Count(static e => e == "connect"), Is.EqualTo(1));
        });
    }

    private static async Task RecordAsync(
        int cycles,
        Action<PretendLink> prepare,
        Action<ICommittedEvidenceReader, DiagnosticInvestigationReport, World> check)
    {
        using var world = new World(OpenScope.G3BleRead);
        world.Link.Replies = new()
        {
            ["ATDPN"] = "6",
            ["0100"] = "7E8 06 41 00 00 18 00 00",
            ["010C"] = "7E8 04 41 0C 0C 80",
            ["03"] = "7E8 03 7F 03 78\r7E8 10 08 43 03 03 01 01 71\r7E8 21 04 20 00 00 00 00 00",
        };
        prepare(world.Link);
        CarProfile car = CarProfile.All.Single(static c => c.Id == "lexus-is250-2011");
        string folder = Directory.CreateTempSubdirectory("ovl-ble-").FullName;
        try
        {
            var store = new SqliteSessionStore(folder);
            await using (var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(car)))
            {
                await session.ConnectAsync(await world.OpenRead());
                Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("010C", out ElmApprovedOperation? rpm), Is.True);
                try
                {
                    await RecordingCoordinator.RecordAsync(
                        session.CreateRecordingSource([rpm!], TimeSpan.Zero, cycles, onObservation: null), store, sessionId: "ble-test")
                        .WaitAsync(TimeSpan.FromSeconds(20));
                }
                catch (IOException)
                {
                    // The loss is reported to the caller as well as saved.
                }
            }

            world.AssertClosed();
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("ble-test");
            check(reader, await DiagnosticSessionReplay.InvestigateSessionAsync(reader), world);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [TestCase("ATSP6", "6", new[] { "ATSP6", "0100", "ATDPN" })]
    [TestCase("ATSP7", "7", new[] { "ATSP6", "0100", "ATSP7", "0100", "ATDPN" })]
    public async Task AnUnknownCarIsReadOnTheCanSettingThatAnswers(string answering, string number, string[] expected)
    {
        using var world = new World(OpenScope.G3BleRead);
        Answer(world.Link, answering, number);
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(CarProfile.HondaCivic));

        await session.ConnectAsync(await world.OpenRead());

        Assert.That(world.Link.Commands.Skip(5).Take(expected.Length), Is.EqualTo(expected));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(session.ProtocolDescription, Is.EqualTo(number));
    }

    [TestCase("NO DATA")]
    [TestCase("CAN ERROR")]
    [TestCase("UNABLE TO CONNECT")]
    [TestCase("7E8 06 41 00")]
    public async Task AnUnknownCarThatAnswersNoSettingIsLeftAlone(string reply)
    {
        using var world = new World(OpenScope.G3BleRead);
        world.Link.Replies = new() { ["0100"] = reply };
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(CarProfile.HondaCivic));

        InvalidOperationException? stopped = Assert.ThrowsAsync<InvalidOperationException>(
            async () => await session.ConnectAsync(await world.OpenRead()));

        Assert.That(stopped!.Message, Does.Contain("K-line").And.Contain("ignition"));
        Assert.That(world.Link.Commands.Skip(5),
            Is.EqualTo((string[])["ATSP6", "0100", "ATSP7", "0100", "ATSP5", "0100", "ATSP3", "0100"]));
        world.AssertClosed();
    }

    [Test]
    public async Task DetectionStopsWhenTheAdapterRestarts()
    {
        using var world = new World(OpenScope.G3BleRead);
        world.Link.Replies = new() { ["0100"] = "LV RESET" };
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBleAdapter(CarProfile.HondaCivic));

        Assert.ThrowsAsync<InvalidOperationException>(async () => await session.ConnectAsync(await world.OpenRead()));

        Assert.That(world.Link.Commands.Skip(5), Is.EqualTo((string[])["ATSP6", "0100"]));
    }

    [Test]
    public void ASerialBluetoothAdapterNeverLooksForTheProtocol()
    {
        Assert.That(ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250).DetectsProtocol, Is.False);
        Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateBluetoothAdapter(CarProfile.HondaCivic));
        Assert.That(ElmConnectionProfile.CreateUsbObdAdapter(CarProfile.HondaCivic).DetectsProtocol, Is.True);
        Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateJ2534Adapter(CarProfile.HondaCivic));
    }

    private static void Answer(PretendLink link, string answering, string number)
    {
        link.Replies = new() { ["ATDPN"] = number };
        string selected = string.Empty;
        link.OnCommand = command =>
        {
            selected = command.StartsWith("ATSP", StringComparison.Ordinal) ? command : selected;
            if (command != "0100" || selected != answering)
            {
                return false;
            }

            link.Notify("7E8 06 41 00 00 18 00 00\r\r>");
            return true;
        };
    }

    private static void AssertRefusedText(BleGattElmTransport link, string[] texts)
    {
        foreach (string text in texts)
        {
            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await link.WriteCommandAsync(text, CancellationToken.None), text.Replace("\r", "\\r", StringComparison.Ordinal));
        }
    }

    private static BleInventoryEntry Entry() => new("windows-id", Address, "Pretend OBD", IsPaired: true, "stamp");

    [TestCase(OpenScope.G3BleRead, ClosedPolicyCompositionMode.ApprovedCarReader, OpenDenialReason.ScopeNotGranted)]
    [TestCase(OpenScope.G3BleAdapter, ClosedPolicyCompositionMode.ApprovedCarReader, OpenDenialReason.ScopeNotGranted)]
    [TestCase(OpenScope.G4BleEnhancedRead, ClosedPolicyCompositionMode.LockedClosed, OpenDenialReason.ScopeNotGranted)]
    [TestCase(OpenScope.G4BleEnhancedRead, ClosedPolicyCompositionMode.ApprovedBench, OpenDenialReason.ScopeNotGranted)]
    public async Task ReadingOtherModulesNeedsItsOwnPermissionAndTheCarBuild(
        OpenScope granted, ClosedPolicyCompositionMode mode, OpenDenialReason reason)
    {
        using var world = new World(granted) { Mode = mode };

        await world.AssertRefused(OpenScope.G4BleEnhancedRead, reason);
    }

    [Test]
    public async Task TheLinkForOtherModulesAddressesOneAndTheOrdinaryLinkCannot()
    {
        using var world = new World(OpenScope.G4BleEnhancedRead);
        await world.AssertRefused(OpenScope.G3BleRead, OpenDenialReason.ScopeNotGranted);
        await using BleGattElmTransport enhanced = await world.OpenEnhancedRead();

        await enhanced.WriteCommandAsync("ATSP6\r", CancellationToken.None);
        await enhanced.WriteCommandAsync("ATSH 7E0\r", CancellationToken.None);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await enhanced.WriteCommandAsync("010C\r", CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await enhanced.WriteCommandAsync("ATSP0\r", CancellationToken.None));

        using var ordinary = new World(OpenScope.G3BleRead);
        await using BleGattElmTransport reading = await ordinary.OpenRead();
        Assert.ThrowsAsync<InvalidOperationException>(async () => await reading.WriteCommandAsync("ATSH 7E0\r", CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await reading.WriteCommandAsync("1902FF\r", CancellationToken.None));
        Assert.That(ordinary.Link.Commands, Is.Empty);
    }

    [Test]
    public async Task TheEngineAndTheLinkAgreeOnEveryCommandItSends()
    {
        using var world = new World(OpenScope.G4BleEnhancedRead);
        VehicleDefinitionValidationResult pack = VehicleDefinitionLoader.LoadFromJson(
            """
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"pretend","definitionVersion":"1","manufacturer":"Synthetic",
             "model":"Demo","licenseNotice":"test","signals":[{"signalId":"test.tpms","displayName":"t","vehicleSystem":"Test",
             "serviceId":"21","dataIdentifier":"30","expectedMinPayloadBytes":1,"byteOffset":0,"byteLength":1,"isSigned":false,
             "byteOrder":"BigEndian","scale":1,"offset":0,"unit":"count","sourceReference":"test","level":3,
             "txCanId":"750","rxCanId":"758","extendedAddress":"2A"}]}
            """,
            new VehicleApplicabilityProfile("car", "1.0", manufacturer: "Synthetic", model: "Demo"));
        await using ElmEnhancedReadExecutor executor = await ElmEnhancedReadExecutor.StartAsync(
            await world.OpenEnhancedRead(), pack, TimeSpan.FromMinutes(1), new ElmEnhancedReadOptions { Clock = () => world.Time });

        await executor.ReadSignalAsync(new EnhancedTarget("750", "758", 0x2A), [0x21, 0x30], CancellationToken.None);
        await executor.ReadModuleDtcsAsync(new EnhancedTarget("18DA10F1", "18DAF110"), false, CancellationToken.None);
        await executor.ReadModuleDtcsAsync(new EnhancedTarget("7E0", "7E8"), false, CancellationToken.None);

        Assert.That(world.Link.Commands.Skip(7), Is.EqualTo((string[])
        [
            "ATSP6", "ATSH 750", "ATCRA 758", "ATCEA 2A", "2130",
            "ATCEA", "ATSP7", "ATCP 18", "ATSH DA10F1", "ATCRA 18DAF110", "1902FF",
            "ATSP6", "ATSH 7E0", "ATCRA 7E8", "1902FF",
        ]));
    }

    private sealed class World : IDisposable, IBleAdapterInventoryProvider, IBleGattLinkFactory
    {
        private readonly string _policy = Path.Combine(Path.GetTempPath(), $"ovl-ble-{Guid.NewGuid():N}.json");
        private readonly InProcessEndpointLeaseRegistry _leases = new();

        public World(OpenScope scope, DeviceRole role = DeviceRole.BluetoothLeGatt)
        {
            File.WriteAllText(_policy, $$"""
                {"schema":"ovl.open-authorization.v1","grants":[{"scope":"{{scope}}","role":"{{role}}",
                "deviceIdentity":"BLE\\0A1B2C3D4E5F","buildId":"{{Build}}",
                "reviewedBy":"test","issuedUtc":"2030-01-01T11:00:00Z","expiresUtc":"2030-01-01T13:00:00Z"}]}
                """);
            Link = new PretendLink(Events);
        }

        public BleInventoryEntry[] Present { get; set; } = [Entry()];
        public List<string> Events { get; } = [];
        public PretendLink Link { get; }
        public ClosedPolicyCompositionMode Mode { get; init; } = ClosedPolicyCompositionMode.ApprovedCarReader;
        public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);
        public bool ListFails { get; init; }
        public int UnpairAfterListings { get; init; } = int.MaxValue;
        public DateTimeOffset Time { get; set; } = Now;

        private BleHostConfig Config => new(Mode, _policy, this, this, _leases, () => Time, Build, "test") { ConnectTimeout = ConnectTimeout };

        public Task<BleOpenResult> TryOpen(OpenScope scope, BleEndpoint? endpoint = null) =>
            BleAcquisitionHost.TryOpenAsync(Config, scope, endpoint ?? BleEndpoint.From(Present[0]), TimeSpan.FromMinutes(1), CancellationToken.None);

        public Task<BleGattElmTransport> OpenCheck() =>
            BleGattElmTransport.OpenAdapterAsync(Config, BleEndpoint.From(Present[0]), TimeSpan.FromMinutes(1), CancellationToken.None);

        public Task<BleGattElmTransport> OpenEnhancedRead() =>
            BleGattElmTransport.OpenEnhancedReadAsync(Config, BleEndpoint.From(Present[0]), TimeSpan.FromMinutes(1), CancellationToken.None);

        public Task<BleGattElmTransport> OpenRead() =>
            BleGattElmTransport.OpenReadAsync(Config, BleEndpoint.From(Present[0]), TimeSpan.FromMinutes(1), CancellationToken.None);

        public async Task AssertRefused(OpenScope scope, OpenDenialReason? reason = null, BleEndpoint? endpoint = null)
        {
            BleOpenResult result = await TryOpen(scope, endpoint);
            Assert.Multiple(() =>
            {
                Assert.That(result.IsAllowed, Is.False);
                Assert.That(result.Decision.Reason, reason is null ? Is.Not.EqualTo(OpenDenialReason.None) : Is.EqualTo(reason));
                Assert.That(result.Decision.Message, Does.Not.Contain("0A1B2C"));
                Assert.That(Events, Has.No.Member("create"));
                Assert.That(_leases.IsLeased(Identity), Is.False);
            });
        }

        public void AssertClosed()
        {
            Assert.That(Link.Disposals, Is.EqualTo(1));
            Assert.That(_leases.IsLeased(Identity), Is.False);
        }

        public Task<IReadOnlyList<BleInventoryEntry>> ReadPairedAsync(CancellationToken cancellationToken)
        {
            Events.Add("list");
            bool unpaired = Events.Count(static e => e == "list") > UnpairAfterListings;
            return ListFails
                ? throw new InvalidOperationException("pretend failure")
                : Task.FromResult<IReadOnlyList<BleInventoryEntry>>([.. Present.Select(e => e with { IsPaired = e.IsPaired && !unpaired })]);
        }

        public IBleGattLink Create(BleEndpoint endpoint)
        {
            Events.Add("create");
            return Link;
        }

        public void Dispose() => File.Delete(_policy);
    }

    private sealed class PretendAir(params BleSighting[] seen) : IBleScanner
    {
        public Task<IReadOnlyList<BleSighting>> SearchAsync(TimeSpan duration, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BleSighting>>(seen);
    }

    /// <summary>An invented adapter. It answers in pieces of 20 bytes, as a real connection does.</summary>
    private sealed class PretendLink(List<string> events) : IBleGattLink
    {
        private readonly StringBuilder _typed = new();
        private Action<byte[]>? _onChunk;
        private bool _lost;

        public event Action? Disconnected;

        public int MaxWriteBytes => 20;
        public bool IsConnected => !_lost && Disposals == 0;
        public BlePeer Peer { get; set; } = new(Address, true, [Fff0]);
        public List<string> Commands { get; } = [];
        public Dictionary<string, string> Replies { get; set; } = [];
        public BleGattProfile? Subscribed { get; private set; }
        public int Disposals { get; private set; }
        public bool HangOnConnect { get; set; }
        public bool HangOnSubscribe { get; set; }
        public bool LostDuringSubscribe { get; set; }
        public string? LoseOn { get; set; }
        public Action<CancellationToken>? BeforeWrite { get; set; }

        /// <summary>Returns true when it has dealt with the command itself.</summary>
        public Func<string, bool>? OnCommand { get; set; }

        public async Task<BlePeer> ConnectAsync(CancellationToken cancellationToken)
        {
            events.Add("connect");
            if (HangOnConnect)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return Peer;
        }

        public async Task SubscribeNotificationsAsync(BleGattProfile profile, Action<byte[]> onChunk, CancellationToken cancellationToken)
        {
            if (HangOnSubscribe)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            Subscribed = profile;
            _onChunk = onChunk;
            _lost = LostDuringSubscribe;
        }

        public Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
        {
            BeforeWrite?.Invoke(cancellationToken);
            Assert.That(Subscribed, Is.Not.Null);
            Assert.That(chunk.Length, Is.LessThanOrEqualTo(MaxWriteBytes));
            _typed.Append(Encoding.ASCII.GetString(chunk.Span));
            if (_typed[^1] != '\r')
            {
                return Task.CompletedTask;
            }

            string command = _typed.ToString().TrimEnd('\r');
            _typed.Clear();
            Commands.Add(command);
            if (command == LoseOn)
            {
                Lose();
            }
            else if (OnCommand?.Invoke(command) != true)
            {
                string reply = Replies.TryGetValue(command, out string? known) ? known
                    : command == "ATZ" ? "ATZ\r\r\rELM327 v1.5"
                    : command.StartsWith("AT", StringComparison.Ordinal) ? "OK"
                    : "NO DATA";
                foreach (char[] piece in (reply + "\r\r>").Chunk(20))
                {
                    Notify(new string(piece));
                }
            }

            return Task.CompletedTask;
        }

        public void Notify(string text) => _onChunk?.Invoke(Encoding.ASCII.GetBytes(text));

        public void Lose()
        {
            _lost = true;
            Disconnected?.Invoke();
        }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class NoPorts : IPnpPortInventoryProvider, IClosedPolicyTransportFactory
    {
        public int Created { get; private set; }

        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [new("COM5", Identity, 1)];

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
        {
            Created++;
            throw new InvalidOperationException("A port must never be made.");
        }
    }
}
