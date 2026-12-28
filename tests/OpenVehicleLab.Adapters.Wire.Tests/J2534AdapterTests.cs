using System.Buffers.Binary;
using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>J2534-OBD-01: SAE J2534 Pass-Thru, read only. Pretend drivers and made-up DLL files only; nothing is ever loaded.</summary>
[TestFixture]
public sealed partial class J2534AdapterTests
{
    private const string Build = "test-build";
    private const ushort X64 = 0x8664;
    private const ushort X86 = 0x014C;
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    // ---- the DLL file ----

    /// <summary>The smallest thing a header reader accepts: MZ, the header offset, PE and the machine number.</summary>
    private static byte[] Dll(ushort machine, byte filler = 0)
    {
        var bytes = new byte[512];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C), 0x80);
        "PE\0\0"u8.CopyTo(bytes.AsSpan(0x80));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x84), machine);
        bytes[^1] = filler;
        return bytes;
    }

    [TestCase(X64, J2534Bitness.X64)]
    [TestCase(X86, J2534Bitness.X86)]
    [TestCase((ushort)0xAA64, J2534Bitness.Unknown)]
    public void TheHeaderSaysWhichProcessorADllIsFor(ushort machine, J2534Bitness expected) =>
        Assert.That(PeBitnessInspector.Inspect(new MemoryStream(Dll(machine))), Is.EqualTo(expected));

    [Test]
    public void AFileThatIsNotAWholeDllIsUnknown()
    {
        byte[] farOffset = Dll(X64);
        BinaryPrimitives.WriteInt32LittleEndian(farOffset.AsSpan(0x3C), int.MaxValue);
        byte[] negative = Dll(X64);
        BinaryPrimitives.WriteInt32LittleEndian(negative.AsSpan(0x3C), -4);
        byte[] notPe = Dll(X64);
        notPe[0x80] = (byte)'N';
        foreach (byte[] file in new[] { [], "MZ"u8.ToArray(), Dll(X64)[..0x40], Dll(X64)[..0x85], farOffset, negative, notPe, "hello world, this is text"u8.ToArray() })
        {
            Assert.That(PeBitnessInspector.Inspect(new MemoryStream(file)), Is.EqualTo(J2534Bitness.Unknown));
        }
    }

    [Test]
    public void TheListSaysBitnessAndHashAndNeverAPath()
    {
        using var world = new World();
        string missing = Path.Combine(world.Folder, "gone.dll");
        world.Installed =
        [
            world.Registration("Good", world.WriteDll("good.dll", X64)),
            world.Registration("Old", world.WriteDll("old.dll", X86)),
            world.Registration("Gone", missing),
            world.Registration("Network", @"\\server\share\driver.dll"),
            world.Registration("Relative", "driver.dll"),
            world.Registration(@"C:\Users\someone\secret", world.WriteDll("odd.dll", X64), vendor: "Line\r\nbreak"),
        ];

        IReadOnlyList<J2534DriverEntry> found = J2534Adapters.List(world);

        Assert.Multiple(() =>
        {
            Assert.That(found.Select(static e => e.Bitness), Is.EqualTo(new[]
            {
                J2534Bitness.X64, J2534Bitness.X86, J2534Bitness.Missing, J2534Bitness.Missing, J2534Bitness.Missing, J2534Bitness.X64,
            }));
            Assert.That(found[0].DllSha256Hex, Has.Length.EqualTo(64));
            Assert.That(found[2].DllSha256Hex, Is.Null);
            Assert.That(found[0].Endpoint.DeviceIdentity, Is.EqualTo($"j2534:04.04:{found[0].DllSha256Hex}"));
            Assert.That(found[2].Endpoint.DeviceIdentity, Is.Null);
            Assert.That(found[5].Name, Is.EqualTo("(unnamed)"));
            Assert.That(found[5].Vendor, Is.EqualTo("Linebreak"));
            string shown = string.Join('\n', found.Select(static e => $"{e.Description}|{e}|{e.Endpoint}"));
            Assert.That(shown, Does.Not.Contain(world.Folder).And.Not.Contain(".dll").And.Not.Contain("someone"));
            Assert.That(found[1].Problem, Does.Contain("32-bit").And.Contain("64-bit"));
            Assert.That(found[0].CanConnect, Is.True);
            Assert.That(found.Skip(1).Take(4).Any(static e => e.CanConnect), Is.False);
            Assert.That(world.Loads, Is.Zero, "searching loads nothing");
        });
    }

    [Test]
    public void TheCloneNoticeIsGivenForKnownCopiesOnly()
    {
        Assert.Multiple(() =>
        {
            Assert.That(J2534CloneGuard.Caution("XHorse", "XHorse - MVCI"), Is.Not.Null);
            Assert.That(J2534CloneGuard.Caution("Toyota", "MINI-VCI"), Is.Not.Null);
            Assert.That(J2534CloneGuard.Caution("x", "Cable v1.4.1"), Is.Not.Null);
            Assert.That(J2534CloneGuard.Caution("Drew Technologies", "Mongoose-Plus"), Is.Null);
            Assert.That(J2534CloneGuard.Caution("RLink", "RLink J2534"), Is.Null);
        });
    }

    // ---- the open gate ----

    [TestCase(OpenScope.G3J2534Adapter)]
    [TestCase(OpenScope.G3J2534Read)]
    public void ItOpensUnderItsOwnScopeAndCloses(OpenScope scope)
    {
        using var world = new World(scope);
        using (J2534OpenResult result = world.TryOpen(scope))
        {
            Assert.That(result.IsAllowed, Is.True, result.Decision.Message);
            Assert.That(string.Join(' ', world.Library.Calls), Is.EqualTo("load open"));
        }

        world.AssertClosed();
    }

    [TestCase(OpenScope.G3J2534Read, DeviceRole.UsbCaptureBridge, OpenScope.G3J2534Read)]
    [TestCase(OpenScope.G3J2534Read, DeviceRole.UsbObdAdapter, OpenScope.G3J2534Read)]
    [TestCase(OpenScope.G3J2534Adapter, DeviceRole.J2534PassThru, OpenScope.G3J2534Read)]
    [TestCase(OpenScope.G3J2534Read, DeviceRole.J2534PassThru, OpenScope.G3J2534Adapter)]
    [TestCase(OpenScope.G3UsbObdRead, DeviceRole.J2534PassThru, OpenScope.G3UsbObdRead)]
    [TestCase(OpenScope.G3CarRead, DeviceRole.J2534PassThru, OpenScope.G3CarRead)]
    [TestCase(OpenScope.G3BleRead, DeviceRole.J2534PassThru, OpenScope.G3BleRead)]
    public void AnotherScopeOrRoleLoadsNothing(OpenScope granted, DeviceRole role, OpenScope asked)
    {
        using var world = new World(granted, role);
        world.AssertRefused(asked);
    }

    [Test]
    public void OnlyTheCarBuildMayOpenIt(
        [Values(OpenScope.G3J2534Adapter, OpenScope.G3J2534Read)] OpenScope scope,
        [Values(ClosedPolicyCompositionMode.LockedClosed, ClosedPolicyCompositionMode.ApprovedBench)] ClosedPolicyCompositionMode mode)
    {
        using var world = new World(scope) { Mode = mode };
        world.AssertRefused(scope, OpenDenialReason.ScopeNotGranted);
    }

    [Test]
    public void AMissingOrEndedPermissionLoadsNothing()
    {
        using var world = new World();
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.PolicyMissing);
        world.Allow(OpenScope.G3J2534Read);
        world.Time = Now.AddHours(2);
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.Expired);
    }

    [TestCase(X86, "32-bit", OpenDenialReason.ProfileNotReviewed)]
    [TestCase((ushort)0xAA64, "64-bit", OpenDenialReason.ProfileNotReviewed)]
    public void ADllForAnotherProcessorIsRefusedInPlainWords(ushort machine, string says, OpenDenialReason reason)
    {
        using var world = new World(OpenScope.G3J2534Read, machine: machine);
        world.AssertRefused(OpenScope.G3J2534Read, reason);
        Assert.That(world.TryOpen(OpenScope.G3J2534Read).Decision.Message, Does.Contain(says));
    }

    [Test]
    public void AVersion5DriverIsNotSpokenToWithTheVersion4Interface()
    {
        using var world = new World(OpenScope.G3J2534Read, version: "05.00");
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.ProfileNotReviewed);
    }

    [Test]
    public void ADllChangedAfterItWasAllowedIsRefused()
    {
        using var world = new World(OpenScope.G3J2534Read);
        J2534Endpoint chosen = world.Endpoint;
        world.WriteDll("driver.dll", X64, filler: 7);
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.IdentityMismatch, chosen);

        // Choosing it again does not help: the permission names the old file.
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.IdentityMismatch, world.Endpoint);
    }

    [Test]
    public void ADeletedDllIsRefused()
    {
        using var world = new World(OpenScope.G3J2534Read);
        J2534Endpoint chosen = world.Endpoint;
        File.Delete(chosen.FunctionLibraryPath);
        world.AssertRefused(OpenScope.G3J2534Read, OpenDenialReason.EndpointNotFound, chosen);
    }

    [Test]
    public void TheDllCannotBeSwappedWhileItIsInUse()
    {
        using var world = new World(OpenScope.G3J2534Read);
        using J2534OpenResult result = world.TryOpen(OpenScope.G3J2534Read);
        Assert.That(() => File.WriteAllBytes(world.Endpoint.FunctionLibraryPath, Dll(X64, 9)), Throws.InstanceOf<IOException>());
    }

    [Test]
    public void OnlyOneConnectionUsesADriverAtATime()
    {
        using var world = new World(OpenScope.G3J2534Read);
        using J2534OpenResult first = world.TryOpen(OpenScope.G3J2534Read);
        using J2534OpenResult second = world.TryOpen(OpenScope.G3J2534Read);
        Assert.That(second.IsAllowed, Is.False);
        Assert.That(second.Decision.Reason, Is.EqualTo(OpenDenialReason.EndpointAmbiguous));
        Assert.That(world.Loads, Is.EqualTo(1));
    }

    [Test]
    public void PermissionTakenAwayWhileOpeningClosesWhatWasOpened([Values("load", "open")] string after)
    {
        using var world = new World(OpenScope.G3J2534Read);
        world.AfterCall = (name) =>
        {
            if (name == after)
            {
                world.Time = Now.AddHours(2);
            }
        };
        using J2534OpenResult result = world.TryOpen(OpenScope.G3J2534Read);
        Assert.That(result.Decision.Reason, Is.EqualTo(OpenDenialReason.Expired));
        Assert.That(world.Library.Calls, after == "load" ? Has.No.Member("open") : Has.Member("close"));
        world.AssertClosed();
    }

    [Test]
    public void ADriverThatFailsSaysSoWithoutItsPath()
    {
        using var world = new World(OpenScope.G3J2534Read);
        world.LoadFails = true;
        IOException failure = Assert.Throws<IOException>(() => world.TryOpen(OpenScope.G3J2534Read))!;
        Assert.That(failure.ToString(), Does.Not.Contain(world.Folder));
        world.LoadFails = false;
        world.Library.Fails["open"] = 0x08;
        failure = Assert.Throws<IOException>(() => world.TryOpen(OpenScope.G3J2534Read))!;
        Assert.That(failure.Message, Does.Contain("adapter"));
        Assert.That(world.Leases.IsLeased(world.Endpoint.DeviceIdentity!), Is.False);
    }

    [Test]
    public void TheOtherHostsNeverOpenAJ2534Scope(
        [Values(OpenScope.G3J2534Adapter, OpenScope.G3J2534Read)] OpenScope scope,
        [Values] ClosedPolicyCompositionMode mode)
    {
        var ports = new NoPorts();
        var config = new ClosedPolicyHostConfig(
            mode, "unused", ports, ports, new InProcessEndpointLeaseRegistry(), static () => Now, Build, "test");
        var endpoint = new ClosedPolicyEndpointDescriptor(DeviceRole.J2534PassThru, "j2534:04.04:ab", null, "COM5", 1, "1");
        ClosedPolicyOpenResult port = ClosedPolicyAcquisitionHost.TryOpenRevalidated(config, scope, endpoint, TimeSpan.FromMinutes(1));
        Assert.That(port.Decision.Reason, Is.EqualTo(OpenDenialReason.RoleMismatch));
        Assert.That(ports.Created, Is.Zero);

        var ble = new BleHostConfig(mode, "unused", null!, null!, null!, static () => Now, Build, "test");
        var device = new BleEndpoint(@"BLE\0A1B2C3D4E5F", "windows-id", "1");
        BleOpenResult radio = BleAcquisitionHost.TryOpenAsync(ble, scope, device, TimeSpan.FromMinutes(1), CancellationToken.None).GetAwaiter().GetResult();
        Assert.That(radio.Decision.Reason, Is.EqualTo(OpenDenialReason.RoleMismatch));
    }

    // ---- checking the adapter ----

    [Test]
    public async Task CheckingAsksOnlyTheInterfaceAndNeverConnectsToTheCar()
    {
        using var world = new World(OpenScope.G3J2534Adapter);
        AdapterCheck check = await J2534Adapters.CheckAsync(world.Config, world.Endpoint, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(check.Volts, Is.EqualTo(12.4));
            Assert.That(check.Summary, Does.Contain("12.4"));
            Assert.That(check.Identity, Does.Contain("1.02"));
            Assert.That(string.Join(' ', world.Library.Calls), Is.EqualTo("load open version vbatt close free"));
            Assert.That(world.Library.Written, Is.Empty);
        });
        world.AssertClosed();
    }

    // ---- the gate in front of every write ----

    private static readonly string[] Forbidden =
    [
        "04", "0400", "08", "0802", "1002", "1003", "11", "1101", "14FFFFFF", "2701", "28", "2E1234AA", "2F1234", "31010001",
        "34", "35", "36", "37", "3B", "3D", "85", "3E00", "22F190", "0902", "090200", "01", "010C010C", "0104050607080910",
    ];

    [TestCaseSource(nameof(Forbidden))]
    public void TheByteGateRefusesEveryForbiddenRequest(string hex)
    {
        foreach (uint protocol in new[] { J2534Protocol.Iso15765, J2534Protocol.Iso9141, J2534Protocol.Iso14230 })
        {
            byte[] payload = Convert.FromHexString(hex);
            Assert.Throws<InvalidOperationException>(() => J2534ReadOnlyGate.RequireApproved(Message(protocol, payload)), $"{protocol}: {hex}");
        }
    }

    [TestCase(J2534Protocol.Iso15765, 0x40u, "000007DF010C")]
    [TestCase(J2534Protocol.Iso15765, 0x40u, "000007DF010C0D05")]
    [TestCase(J2534Protocol.Iso15765, 0x140u, "18DB33F1020C00")]
    [TestCase(J2534Protocol.Iso15765, 0x40u, "000007DF0904")]
    [TestCase(J2534Protocol.Iso9141, 0u, "686AF1010C")]
    [TestCase(J2534Protocol.Iso14230, 0u, "C233F1010C")]
    public void TheByteGateAllowsApprovedReads(uint protocol, uint flags, string data) =>
        Assert.DoesNotThrow(() => J2534ReadOnlyGate.RequireApproved(new J2534Message(protocol, flags, [.. Convert.FromHexString(data)])));

    [TestCase(J2534Protocol.Iso15765, 0x40u, "000007E0010C")] // one module only
    [TestCase(J2534Protocol.Iso15765, 0x40u, "00000750010C")]
    [TestCase(J2534Protocol.Iso15765, 0x140u, "18DA10F1010C")]
    [TestCase(J2534Protocol.Iso15765, 0x140u, "000007DF010C")] // flag and address disagree
    [TestCase(J2534Protocol.Iso15765, 0x40u, "18DB33F1010C")]
    [TestCase(J2534Protocol.Iso15765, 0u, "000007DF010C")]
    [TestCase(J2534Protocol.Iso15765, 0x40u, "000007DF")]
    [TestCase(J2534Protocol.Iso9141, 0x200u, "686AF1010C")]
    [TestCase(J2534Protocol.Iso9141, 0u, "686BF1010C")]
    [TestCase(J2534Protocol.Iso9141, 0u, "686AF103")] // fault codes are not read on K-line
    [TestCase(J2534Protocol.Iso14230, 0u, "C133F1010C")] // length byte disagrees
    [TestCase(J2534Protocol.Iso14230, 0u, "8210F1010C")]
    [TestCase(5u, 0u, "000007DF010C")] // raw CAN
    [TestCase(1u, 0u, "686AF1010C")]
    public void TheByteGateRefusesAnyOtherAddressOrProtocol(uint protocol, uint flags, string data) =>
        Assert.Throws<InvalidOperationException>(
            () => J2534ReadOnlyGate.RequireApproved(new J2534Message(protocol, flags, [.. Convert.FromHexString(data)])));

    private static J2534Message Message(uint protocol, byte[] payload)
    {
        byte[] header = protocol == J2534Protocol.Iso15765 ? [0, 0, 7, 0xDF]
            : protocol == J2534Protocol.Iso9141 ? [0x68, 0x6A, 0xF1]
            : [(byte)(0xC0 | payload.Length), 0x33, 0xF1];
        return new J2534Message(protocol, protocol == J2534Protocol.Iso15765 ? J2534Protocol.FramePad : 0, [.. header, .. payload]);
    }

    // ---- the transport ----

    [TestCase("04")]
    [TestCase("0400")]
    [TestCase("08")]
    [TestCase("1002")]
    [TestCase("14FFFFFF")]
    [TestCase("2701")]
    [TestCase("2E1234AA")]
    [TestCase("31010001")]
    [TestCase("0902")]
    [TestCase("010C\r04")]
    [TestCase("ATZ\r04")]
    [TestCase("ATSH 7E0")]
    [TestCase("ATSP0")]
    [TestCase("ATPPS")]
    [TestCase("STI")]
    [TestCase("OVLS")]
    [TestCase("010C0C")]
    [TestCase("")]
    public async Task TheTransportRefusesAnythingElseWithoutWriting(string command)
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        Assert.That(
            async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None),
            Throws.InstanceOf<InvalidOperationException>());
        Assert.That(world.Library.Written, Is.Empty);
    }

    [Test]
    public async Task ACommandNeedsItsSingleCarriageReturnAndPermittedTime()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        Assert.That(async () => await link.WriteCommandAsync("ATZ", CancellationToken.None), Throws.InvalidOperationException);
        await Ask(link, "ATSP6");
        world.Time = Now.AddMinutes(2);
        Assert.That(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None), Throws.InstanceOf<IOException>());
        Assert.That(world.Library.Written, Is.Empty);
    }

    [Test]
    public async Task SetupIsAnsweredByTheAppAndNothingReachesTheCar()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        Assert.That(await Ask(link, "ATZ"), Is.EqualTo("J2534 Pretend Pass-Thru FW 1.02\r\r>"));
        Assert.That(await Ask(link, "ATI"), Is.EqualTo("J2534 Pretend Pass-Thru FW 1.02\r\r>"));
        foreach (string command in new[] { "ATE0", "ATL0", "ATS1", "ATH1", "ATAT1" })
        {
            Assert.That(await Ask(link, command), Is.EqualTo("OK\r\r>"), command);
        }

        Assert.That(await Ask(link, "ATDPN"), Is.EqualTo("0\r\r>"));
        Assert.That(await Ask(link, "ATRV"), Is.EqualTo("12.4V\r\r>"));
        world.Library.Millivolts = null;
        Assert.That(await Ask(link, "ATRV"), Is.EqualTo("?\r\r>"));
        foreach ((string command, string number) in new[] { ("ATSP6", "6"), ("ATSP7", "7"), ("ATSP3", "3"), ("ATSP4", "4"), ("ATSP5", "5") })
        {
            Assert.That(await Ask(link, command), Is.EqualTo("OK\r\r>"), command);
            Assert.That(await Ask(link, "ATDPN"), Is.EqualTo(number + "\r\r>"), command);
        }

        Assert.That(world.Library.Written, Is.Empty);
        Assert.That(world.Library.Calls, Has.No.Member("fiveBaud").And.No.Member("fastInit"));
    }

    [Test]
    public async Task ElevenBitCanReadsTwoModulesAndALongReply()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        world.Library.Replies.Enqueue(
        [
            Can(0x7DF, "010C", rxStatus: 0x01), // our own request, echoed
            Can(0x7E8, "410C1AF8"),
            Can(0x7E9, "410C1AF0"),
            Can(0x7F0, "410CFFFF"), // not an OBD reply address
        ]);
        Assert.That(await Ask(link, "010C"), Is.EqualTo("7E8 04 41 0C 1A F8\r7E9 04 41 0C 1A F0\r\r>"));

        world.Library.Replies.Enqueue([Can(0x7E8, string.Empty, rxStatus: 0x02), Can(0x7E8, "410105000000000C1AF80D00057B")]);
        string batch = await Ask(link, "01010C0D05");
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.TryCreateBatch([0x01, 0x0C, 0x0D, 0x05])!, batch);
        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok), batch);
        Assert.That(Convert.ToHexString([.. parsed.Responders.Single().ApplicationPayload]), Is.EqualTo("410105000000000C1AF80D00057B"));

        Assert.That(string.Join(' ', world.Library.Written.Select(static m => Convert.ToHexString([.. m.Data]))), Is.EqualTo("000007DF010C 000007DF01010C0D05"));
        Assert.That(world.Library.Written.Select(static m => m.TxFlags), Is.All.EqualTo(J2534Protocol.FramePad));
        Assert.That(world.Library.Connected, Is.EqualTo((J2534Protocol.Iso15765, 0u, 500_000u)));
        Assert.That(
            world.Library.Filters,
            Is.EqualTo(Enumerable.Range(0, 8).Select(static i => $"FFFFFFFF 000007E{8 + i:X} 000007E{i:X}")));
        Assert.That(world.Library.Calls.Count(static c => c == "clear"), Is.EqualTo(2), "old replies are thrown away before each question");
    }

    [Test]
    public async Task AReplyCountDigitIsNotSentToTheCar()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        world.Library.Replies.Enqueue([Can(0x7E8, "410D00")]);
        await Ask(link, "010D1");
        Assert.That(Convert.ToHexString([.. world.Library.Written.Single().Data]), Is.EqualTo("000007DF010D"));
    }

    [Test]
    public async Task ASlowModuleIsWaitedForAndSilenceIsNoData()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        Assert.That(await Ask(link, "03"), Is.EqualTo("NO DATA\r\r>"));

        world.Library.Replies.Enqueue([Can(0x7E8, "7F0378"), null, null, Can(0x7E8, "4301013300")]);
        string reply = await Ask(link, "03");
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, reply);
        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok), reply);
        Assert.That(Convert.ToHexString([.. parsed.Responders.Single().ApplicationPayload]), Is.EqualTo("4301013300"));
    }

    [Test]
    public async Task TwentyNineBitCanReadsAHondaModule()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP7");
        world.Library.Replies.Enqueue([Can(0x18DAF110, "410C1AF8")]);
        string reply = await Ask(link, "010C");
        Assert.That(reply, Is.EqualTo("18 DA F1 10 04 41 0C 1A F8\r\r>"));
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.PolledMeasurementOperations.Single(static o => o.WireCommand == "010C"), reply);
        Assert.That(parsed.Responders.Single().SourceEcu, Is.EqualTo("18DAF110"));
        J2534Message sent = world.Library.Written.Single();
        Assert.That(Convert.ToHexString([.. sent.Data]), Is.EqualTo("18DB33F1010C"));
        Assert.That(sent.TxFlags, Is.EqualTo(J2534Protocol.FramePad | J2534Protocol.Can29BitId));
        Assert.That(world.Library.Connected.Flags, Is.EqualTo(J2534Protocol.Can29BitId));
        Assert.That(world.Library.Filters, Does.Contain("FFFFFFFF 18DAF110 18DA10F1").And.Count.LessThanOrEqualTo(10));
    }

    [TestCase("ATSP3", J2534Protocol.Iso9141, "fiveBaud", "48 6B 10", "686AF1010C", "00006B10 41 0C 1A F8")]
    [TestCase("ATSP4", J2534Protocol.Iso14230, "fiveBaud", "84 F1 10", "C233F1010C", "0000F110 41 0C 1A F8")]
    [TestCase("ATSP5", J2534Protocol.Iso14230, "fastInit", "84 F1 10", "C233F1010C", "0000F110 41 0C 1A F8")]
    public async Task KLineWakesTheCarOnceAtTheFirstQuestion(
        string choose, uint protocol, string wake, string header, string sent, string shown)
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, choose);
        byte[] reply = [.. Convert.FromHexString(header.Replace(" ", string.Empty)), 0x41, 0x0C, 0x1A, 0xF8];
        world.Library.Replies.Enqueue([new J2534Message(protocol, 0, [.. reply])]);
        world.Library.Replies.Enqueue([new J2534Message(protocol, 0, [.. reply])]);

        Assert.That(await Ask(link, "010C"), Is.EqualTo(shown + "\r\r>"));
        await Ask(link, "010C");

        Assert.That(world.Library.Calls.Count(c => c == wake), Is.EqualTo(1));
        Assert.That(world.Library.Written.Select(static m => Convert.ToHexString([.. m.Data])), Is.All.EqualTo(sent));
        Assert.That(world.Library.Connected, Is.EqualTo((protocol, 0u, 10_400u)));
    }

    [Test]
    public async Task AKLineCarThatDoesNotWakeSaysSo()
    {
        using var world = new World(OpenScope.G3J2534Read);
        world.Library.Fails["fiveBaud"] = 0x09;
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP3");
        Assert.That(await Ask(link, "0100"), Is.EqualTo("BUS INIT: ERROR\r\r>"));
        Assert.That(world.Library.Written, Is.Empty);
    }

    [Test]
    public async Task ALostAdapterEndsTheLinkAndItNeverConnectsAgain()
    {
        using var world = new World(OpenScope.G3J2534Read);
        J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        world.Library.Fails["read"] = 0x08;

        Assert.That(async () => await Ask(link, "010C"), Throws.InstanceOf<IOException>());
        world.AssertClosed();
        world.Library.Fails.Clear();
        Assert.That(async () => await Ask(link, "010C"), Throws.InstanceOf<IOException>());
        Assert.That(async () => await Ask(link, "ATSP6"), Throws.InstanceOf<IOException>());
        Assert.That(world.Loads, Is.EqualTo(1));
        Assert.That(world.Library.Written, Has.Count.EqualTo(1));
        await link.DisposeAsync();
        Assert.That(world.Library.Calls.Count(static c => c == "free"), Is.EqualTo(1));
    }

    [Test]
    public async Task ACarThatDoesNotAcknowledgeIsACanError()
    {
        using var world = new World(OpenScope.G3J2534Read);
        await using J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        world.Library.Fails["write"] = 0x09;
        Assert.That(await Ask(link, "010C"), Is.EqualTo("CAN ERROR\r\r>"));
    }

    [Test]
    public async Task ClosingLeavesNothingOpen()
    {
        using var world = new World(OpenScope.G3J2534Read);
        J2534ReadOnlyTransport link = await world.OpenRead();
        await Ask(link, "ATSP6");
        await link.DisposeAsync();
        await link.DisposeAsync();
        Assert.That(string.Join(' ', world.Library.Calls.TakeLast(3)), Is.EqualTo("disconnect close free"));
        world.AssertClosed();
    }

    /// <summary>The whole app path: the session sets up, discovers, records, and reads the voltage from the interface.</summary>
    [Test]
    public async Task TheAcquisitionSessionReadsAPretendCarThroughIt()
    {
        using var world = new World(OpenScope.G3J2534Read);
        world.Library.Car = static message => Convert.ToHexString([.. message.Data.Skip(4)]) switch
        {
            "0100" => [Can(0x7E8, "410000180000")],
            "010C" => [Can(0x7E8, "410C1AF8")],
            "010D" => [Can(0x7E8, "410D00")],
            "03" => [Can(0x7E8, "4300")],
            _ => [],
        };
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateJ2534Adapter(CarProfile.LexusIs250));
        await session.ConnectAsync(await world.OpenRead(), CancellationToken.None);

        Assert.That(session.AdapterIdentity, Is.EqualTo("J2534 Pretend Pass-Thru FW 1.02"));
        Assert.That(session.ProtocolDescription, Is.EqualTo("6"));
        Assert.That(session.DiscoveredSupportedPids, Is.SupersetOf(new byte[] { 0x0C, 0x0D }));

        ElmConnectionProfile profile = session.Profile;
        Assert.That(
            (profile.SourceId, profile.ScenarioId, profile.IsGenericAdapter, profile.UseMultiPidRequests, profile.AdapterVoltageInterval),
            Is.EqualTo(("ovl.acquisition.j2534", "car-lexus-is250-2011-j2534", true, true, (TimeSpan?)TimeSpan.FromSeconds(15))));
    }

    private static async Task<string> Ask(J2534ReadOnlyTransport link, string command)
    {
        await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        return (await link.ReadChunkAsync(CancellationToken.None))!;
    }

    private static J2534Message Can(uint id, string payload, uint rxStatus = 0)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, id);
        return new J2534Message(J2534Protocol.Iso15765, 0, [.. header, .. Convert.FromHexString(payload)]) { RxStatus = rxStatus };
    }

    private sealed class NoPorts : IPnpPortInventoryProvider, IClosedPolicyTransportFactory
    {
        public int Created { get; private set; }

        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [];

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
        {
            Created++;
            throw new InvalidOperationException("no port may be made");
        }
    }

    private sealed class World : IDisposable, IJ2534DriverCatalog, IJ2534LibraryLoader
    {
        private readonly string _version;
        private readonly string _path;

        public World(OpenScope? scope = null, DeviceRole role = DeviceRole.J2534PassThru, ushort machine = X64, string version = "04.04")
        {
            _version = version;
            Folder = Directory.CreateTempSubdirectory("ovl-j2534-").FullName;
            _path = WriteDll("driver.dll", machine);
            Installed = [Registration("Pass-Thru", _path)];
            Library = new PretendLibrary(this);
            if (scope is { } allowed)
            {
                Allow(allowed, role);
            }
        }

        public string Folder { get; }
        public InProcessEndpointLeaseRegistry Leases { get; } = new();
        public PretendLibrary Library { get; }
        public J2534DriverRegistration[] Installed { get; set; }
        public ClosedPolicyCompositionMode Mode { get; init; } = ClosedPolicyCompositionMode.ApprovedCarReader;
        public DateTimeOffset Time { get; set; } = Now;
        public Action<string>? AfterCall { get; set; }
        public bool LoadFails { get; set; }
        public int Loads { get; private set; }

        /// <summary>The first installed driver as it is on disk now.</summary>
        public J2534Endpoint Endpoint => J2534Adapters.List(this)[0].Endpoint;

        public J2534HostConfig Config => new(Mode, PolicyPath, this, Leases, () => Time, Build, "test");

        private string PolicyPath => Path.Combine(Folder, "permission.json");

        public string WriteDll(string name, ushort machine, byte filler = 0)
        {
            string path = Path.Combine(Folder, name);
            File.WriteAllBytes(path, Dll(machine, filler));
            return path;
        }

        public J2534DriverRegistration Registration(string name, string path, string vendor = "Pretend") =>
            new(_version, vendor, name, path, J2534Protocols.Iso15765 | J2534Protocols.Iso9141 | J2534Protocols.Iso14230);

        public void Allow(OpenScope scope, DeviceRole role = DeviceRole.J2534PassThru) => File.WriteAllText(PolicyPath, $$"""
            {"schema":"ovl.open-authorization.v1","grants":[{"scope":"{{scope}}","role":"{{role}}",
            "deviceIdentity":"{{Endpoint.DeviceIdentity}}","buildId":"{{Build}}",
            "reviewedBy":"test","issuedUtc":"2030-01-01T11:00:00Z","expiresUtc":"2030-01-01T13:00:00Z"}]}
            """);

        public J2534OpenResult TryOpen(OpenScope scope, J2534Endpoint? endpoint = null) =>
            J2534AcquisitionHost.TryOpen(Config, scope, endpoint ?? Endpoint, TimeSpan.FromMinutes(1));

        public Task<J2534ReadOnlyTransport> OpenRead() =>
            J2534ReadOnlyTransport.OpenReadAsync(Config, Endpoint, TimeSpan.FromMinutes(1), CancellationToken.None);

        public void AssertRefused(OpenScope scope, OpenDenialReason? reason = null, J2534Endpoint? endpoint = null)
        {
            using J2534OpenResult result = TryOpen(scope, endpoint);
            Assert.Multiple(() =>
            {
                Assert.That(result.IsAllowed, Is.False);
                Assert.That(result.Decision.Reason, reason is null ? Is.Not.EqualTo(OpenDenialReason.None) : Is.EqualTo(reason));
                Assert.That(result.Decision.Message, Does.Not.Contain(Folder).And.Not.Contain(".dll"));
                Assert.That(Loads, Is.Zero);
            });
        }

        public void AssertClosed()
        {
            Assert.That(Library.Calls.Count(static c => c == "free"), Is.EqualTo(Loads));
            Assert.That(Leases.IsLeased(Endpoint.DeviceIdentity!), Is.False);
        }

        public IReadOnlyList<J2534DriverRegistration> ReadInstalled() => Installed;

        public IJ2534Library Load(string functionLibraryPath)
        {
            if (LoadFails)
            {
                throw new DllNotFoundException($"Unable to load '{functionLibraryPath}'.");
            }

            Loads++;
            Library.Record("load");
            return Library;
        }

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }

    /// <summary>An invented driver. <see cref="Replies"/> holds what each question gets; a null entry is a quiet moment.</summary>
    private sealed class PretendLibrary(World world) : IJ2534Library
    {
        private Queue<J2534Message?> _waiting = new();

        public List<string> Calls { get; } = [];
        public List<J2534Message> Written { get; } = [];
        public List<string> Filters { get; } = [];
        public Queue<J2534Message?[]> Replies { get; } = new();
        public Func<J2534Message, J2534Message[]>? Car { get; set; }
        public Dictionary<string, int> Fails { get; } = [];
        public int? Millivolts { get; set; } = 12_400;
        public (uint Protocol, uint Flags, uint Baud) Connected { get; private set; }

        public void Record(string name)
        {
            Calls.Add(name);
            world.AfterCall?.Invoke(name);
            if (Fails.TryGetValue(name, out int code))
            {
                throw new J2534Exception(code, $"pretend {name} failure");
            }
        }

        public uint Open()
        {
            Record("open");
            return 7;
        }

        public void Close(uint deviceId) => Record("close");

        public J2534Version ReadVersion(uint deviceId)
        {
            Record("version");
            return new J2534Version("1.02", "2.0", "04.04");
        }

        public int? ReadBatteryVoltageMillivolts(uint deviceId)
        {
            Record("vbatt");
            return Millivolts;
        }

        public uint Connect(uint deviceId, uint protocolId, uint flags, uint baudRate)
        {
            Record("connect");
            Connected = (protocolId, flags, baudRate);
            Filters.Clear();
            return 3;
        }

        public void Disconnect(uint channelId) => Record("disconnect");

        public void StartFlowControlFilter(uint channelId, J2534Message mask, J2534Message pattern, J2534Message flowControl) =>
            Filters.Add($"{Convert.ToHexString([.. mask.Data])} {Convert.ToHexString([.. pattern.Data])} {Convert.ToHexString([.. flowControl.Data])}");

        public void StartPassFilter(uint channelId, J2534Message mask, J2534Message pattern) =>
            Filters.Add($"pass {Convert.ToHexString([.. mask.Data])} {Convert.ToHexString([.. pattern.Data])}");

        public void ClearBuffers(uint channelId)
        {
            Record("clear");
            _waiting.Clear();
        }

        public void WriteMessage(uint channelId, J2534Message message, int timeoutMs)
        {
            Written.Add(message);
            Record("write");
            _waiting = new Queue<J2534Message?>(Car is { } car ? car(message) : Replies.TryDequeue(out J2534Message?[]? next) ? next : []);
        }

        public IReadOnlyList<J2534Message> ReadMessages(uint channelId, int maxMessages, int timeoutMs)
        {
            Record("read");
            return _waiting.TryDequeue(out J2534Message? next) && next is not null ? [next] : [];
        }

        public void FiveBaudInit(uint channelId, byte targetAddress)
        {
            Assert.That(targetAddress, Is.EqualTo(0x33));
            Record("fiveBaud");
        }

        public void FastInit(uint channelId, J2534Message request)
        {
            Assert.That(Convert.ToHexString([.. request.Data]), Is.EqualTo("C133F181"));
            Record("fastInit");
        }

        public void Dispose()
        {
            Calls.Add("free");
        }
    }
}
