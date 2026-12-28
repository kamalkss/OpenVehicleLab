using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Everything here runs against a pretend adapter. No port and no radio is touched.</summary>
[TestFixture]
public sealed class BluetoothAdapterTests
{
    private const string Port = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&002C\8&1A2B3C&0&0A1B2C3D4E5F_C00000000";
    private const string Incoming = @"BTHENUM\{00001101-0000-1000-8000-00805F9B34FB}_LOCALMFG&0000\8&1A2B3C&0&000000000000_00000001";
    private const string Build = "test-build";
    private static readonly string[] PretendCode = ["P0301"];
    private static readonly bool[] TrueFalseFalse = [true, false, false];
    private static readonly string[] SetupCommands = ["ATZ", "ATE0"];
    private static readonly string[] CheckCommands = ["ATZ", "ATE0", "ATI", "ATRV", "ATAT1"];
    private static readonly DateTimeOffset Now = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void ReadsTheAddressOnlyFromAnOutgoingBluetoothPort()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BluetoothAdapters.TryGetRemoteAddress(Port), Is.EqualTo(0x0A1B2C3D4E5FUL));
            Assert.That(BluetoothAdapters.TryGetRemoteAddress(Incoming), Is.Null);
            Assert.That(BluetoothAdapters.TryGetRemoteAddress(@"USB\VID_303A&PID_1001\ABC_1"), Is.Null);
        });
    }

    [Test]
    public void SearchShowsWhichDevicesCanBeConnected()
    {
        IReadOnlyList<BluetoothAdapterChoice> found = BluetoothAdapters.Match(
            [new(2, "Speaker", true, false), new(3, "OBDII", false, true), new(0x0A1B2C3D4E5F, "OBDII", true, true)],
            [new PnpPortInventoryEntry("COM7", Port, 1), new PnpPortInventoryEntry("COM8", Incoming, 1)]);

        Assert.Multiple(() =>
        {
            Assert.That(found.Select(f => f.CanConnect), Is.EqualTo(TrueFalseFalse));
            Assert.That(found[0].PortName, Is.EqualTo("COM7"));
            Assert.That(found[1].Description, Does.Contain("no COM port"));
            Assert.That(found[2].Description, Does.Contain("not paired"));
        });
    }

    [Test]
    public async Task IdentifiesAPretendAdapterAndSendsOnlySetupCommands()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        await using CarReaderTransport link = world.Open();

        Assert.That(await BluetoothAdapters.IdentifyAsync(link, CancellationToken.None), Is.EqualTo("ELM327 v1.5"));
        Assert.That(world.Adapter.Commands, Is.EqualTo(SetupCommands));

        // Approved for the car reader, but not for identifying an adapter: it would reach the car.
        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("010C\r", CancellationToken.None));
    }

    [Test]
    public async Task TheCheckReportsIdentityVoltageAndTimingWithOnlyAdapterCommands()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Sequences["ATI"] = new(["ELM327 v1.5\r\r>"]);
        world.Adapter.Sequences["ATRV"] = new(["12.4V\r\r>"]);
        await using CarReaderTransport link = world.Open();

        AdapterCheck check = await BluetoothAdapters.CheckAsync(link, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(check.Identity, Is.EqualTo("ELM327 v1.5"));
            Assert.That(check.Volts, Is.EqualTo(12.4));
            Assert.That(check.AdaptiveTiming, Is.True);
            Assert.That(world.Adapter.Commands, Is.EqualTo(CheckCommands));
        });
    }

    [TestCase("?\r\r>")]
    [TestCase("0.0V\r\r>")]
    [TestCase("junk\r\r>")]
    public async Task AVoltageTheAdapterCannotGiveIsNotAvailableNeverZero(string reply)
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Sequences["ATI"] = new(["?\r\r>"]);
        world.Adapter.Sequences["ATRV"] = new([reply]);
        world.Adapter.Sequences["ATAT1"] = new(["?\r\r>"]);
        await using CarReaderTransport link = world.Open();

        AdapterCheck check = await BluetoothAdapters.CheckAsync(link, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(check.Volts, Is.Null);
            Assert.That(check.Identity, Is.Null);
            Assert.That(check.AdaptiveTiming, Is.False);
            Assert.That(check.Summary, Does.Contain("Battery voltage: not available"));
        });
    }

    [Test]
    public async Task AnAdapterThatStopsDuringTheCheckGivesAPlainReason()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Sequences["ATRV"] = new([""]);
        await using CarReaderTransport link = world.Open();

        IOException? error = Assert.ThrowsAsync<IOException>(
            () => BluetoothAdapters.CheckAsync(link, CancellationToken.None, TimeSpan.FromMilliseconds(200)));
        Assert.That(error!.Message, Does.Contain("did not answer in time"));
    }

    [Test]
    public async Task TheExtraAdapterCommandsAreNotAllowedOnACarReadingLink()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        await using CarReaderTransport link = world.Open(forReading: true);

        foreach (string command in new[] { "ATI", "ATAT1", "ATSP0", "OVLS", "OVLB 1", "OVLB 0" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None));
        }
    }

    // An adapter runs each line on its own, so a line break hidden inside a command would send a different one: "04" clears codes.
    [TestCase("02\r04\r00\r")]
    [TestCase("06\r04\r")]
    [TestCase("01 0C\r")]
    [TestCase("010C\r\r")]
    [TestCase("010C")]
    public async Task OnlyTheExactApprovedTextReachesThePort(string text)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        await using CarReaderTransport link = world.Open(forReading: true);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(text, CancellationToken.None));
        Assert.That(world.Adapter.Commands, Is.Empty);
    }

    [Test]
    public void NoArrivalTimeFromWindowsSaysSoAndOpensNothing()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial) { ArrivalTime = null };

        OpenRefusedException? error = Assert.Throws<OpenRefusedException>(() => world.Open());

        Assert.Multiple(() =>
        {
            Assert.That(error!.Message, Does.Contain("Windows did not report when this Bluetooth port arrived"));
            Assert.That(world.Adapter.Opened, Is.False);
        });
    }

    [TestCase(OpenScope.G3CarRead, DeviceRole.BluetoothSerial)]
    [TestCase(OpenScope.G3BluetoothAdapter, DeviceRole.UsbCaptureBridge)]
    public void AnotherScopeOrRoleDoesNotOpenIt(OpenScope scope, DeviceRole role)
    {
        using var world = new World(scope, role);
        Assert.Throws<OpenRefusedException>(() => world.Open());
        Assert.That(world.Adapter.Opened, Is.False);
    }

    [TestCase("", "did not answer in time")]
    [TestCase("hello\r>", "not like an ELM327")]
    public async Task AWrongOrSilentDeviceGivesAPlainReason(string reply, string expected)
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Banner = reply;
        await using CarReaderTransport link = world.Open();

        IOException? error = Assert.CatchAsync<IOException>(
            () => BluetoothAdapters.IdentifyAsync(link, CancellationToken.None, TimeSpan.FromMilliseconds(200)));
        Assert.That(error!.Message, Does.Contain(expected));
    }

    [TestCase("12.4v")]
    [TestCase("12.4 V")]
    [TestCase("+12.4V")]
    public async Task TheVoltageIsReadHoweverTheAdapterSpellsIt(string reply)
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Sequences["ATRV"] = new([reply + "\r\r>"]);
        await using CarReaderTransport link = world.Open();

        Assert.That((await BluetoothAdapters.CheckAsync(link, CancellationToken.None)).Volts, Is.EqualTo(12.4));
    }

    [TestCase("STN1110 v4.0.4")]
    [TestCase("STN2120 v5.6.19")]
    [TestCase("OBDLink SX")]
    public async Task AReviewedAdapterFamilyBannerIsAccepted(string banner)
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        world.Adapter.Banner = $"ATZ\r\r{banner}\r\r>";
        await using CarReaderTransport link = world.Open();

        Assert.That(await BluetoothAdapters.IdentifyAsync(link, CancellationToken.None), Is.EqualTo(banner));
    }

    [TestCase("lexus-is250-2011", "7E8", "6")]
    [TestCase("honda-crv-2015", "18 DA F1 10", "A7")]
    public async Task ReadsACarThroughAPretendAdapterAndAsksAMissingListedValueThreeTimes(string carId, string header, string protocol)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = new()
        {
            ["ATDPN"] = protocol,
            ["0100"] = $"{header} 06 41 00 00 18 00 00",
            ["010C"] = $"{header} 04 41 0C 0C 80",
            ["03"] = $"{header} 04 43 01 03 01",
        };
        CarProfile car = CarProfile.All.Single(c => c.Id == carId);
        var seen = new List<ElmAcquisitionObservation>();
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBluetoothAdapter(car));
        await session.ConnectAsync(world.Open(forReading: true));

        ElmApprovedOperation[] wanted = [Op("010C"), Op("010D")];
        await using ElmObservationSource source = session.CreateRecordingSource(wanted, TimeSpan.Zero, 4, seen.Add);
        await foreach (var _ in source.ReadAsync(CancellationToken.None))
        {
        }

        Assert.Multiple(() =>
        {
            Assert.That(seen.Count(o => o.Operation.WireCommand == "010C" && o.Measurement is not null), Is.EqualTo(4));
            Assert.That(seen.Single(o => o.Operation.WireCommand == "03").Dtcs.Select(d => d.DisplayCode), Is.EqualTo(PretendCode));
            Assert.That(world.Adapter.Commands.Count(c => c == "07"), Is.EqualTo(1));
            Assert.That(world.Adapter.Commands.Count(c => c == "010D"), Is.EqualTo(3));
            Assert.That(world.Adapter.Commands, Has.No.Member("ATSP0").And.No.Member("OVLS"));
        });
    }

    [Test]
    public async Task AnAdapterThatRestartsEndsTheSessionBecauseItsSetupIsGone()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = new() { ["ATDPN"] = "6", ["0100"] = "7E8 06 41 00 00 18 00 00", ["010C"] = "LV RESET" };
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBluetoothAdapter(car));
        await session.ConnectAsync(world.Open(forReading: true));

        ElmExchangeResult result = await session.ExecuteExchangeAsync(Op("010C"));

        Assert.Multiple(() =>
        {
            Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
            Assert.That(session.LastError, Does.Contain("restarted"));
            Assert.That(result.Status, Is.EqualTo(ElmResponseStatus.AdapterReset));
        });
    }

    // CAR-45: each letter is one reply to 010C. v = a value, n = NO DATA, g = garbled, e = nothing before the prompt, t = no prompt at all.
    [TestCase("vnv", 3, TestName = "OneMissIsAskedAgain")]
    [TestCase("vnnnv", 4, TestName = "ThreeMissesInARowStopTheValue")]
    [TestCase("vnnvnnv", 7, TestName = "MissesMustBeInARow")]
    [TestCase("nvv", 3, TestName = "AListedValueThatMissedItsFirstAnswerIsAskedAgain")]
    [TestCase("nnv", 3, TestName = "AListedValueSurvivesTwoMissesBeforeItsFirstAnswer")]
    [TestCase("nnnv", 3, TestName = "AListedValueThatNeverAnsweredStopsAfterThreeMisses")]
    [TestCase("vgv", 3, TestName = "ADamagedReplyIsAskedAgain")]
    [TestCase("ggv", 3, TestName = "TwoDamagedRepliesBeforeTheFirstAnswerAreSurvived")]
    [TestCase("vggvggv", 7, TestName = "DamagedRepliesMustBeInARow")]
    [TestCase("vgggv", 4, TestName = "ThreeDamagedRepliesInARowStopTheValue")]
    [TestCase("ngngnv", 5, TestName = "MixedMissesStillEnd")]
    [TestCase("vev", 2, TestName = "AnEmptyReplyIsNotAClearNoData")]
    [TestCase("tv", 1, TestName = "ATimeoutIsNeverRepeated")]
    public async Task ALiveValueIsRepeatedOnlyAfterAClearNoData(string script, int expectedAsks)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = new() { ["ATDPN"] = "6", ["0100"] = "7E8 06 41 00 00 18 00 00" };
        world.Adapter.Sequences["010C"] = new(script.Select(c => c switch
        {
            'v' => "7E8 04 41 0C 0C 80\r\r>",
            'n' => "NO DATA\r\r>",
            'g' => "7E8 ZZ\r\r>",
            't' => "",
            _ => "\r>",
        }));
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBluetoothAdapter(car));
        await session.ConnectAsync(world.Open(forReading: true));

        ElmExchangeResult last = null!;
        var details = new List<string?>();
        foreach (char _ in script)
        {
            last = await session.ExecuteExchangeAsync(Op("010C"));
            details.Add(last.ErrorDetail);
        }

        Assert.That(world.Adapter.Commands.Count(c => c == "010C"), Is.EqualTo(expectedAsks));
        if (script == "vnnnv")
        {
            Assert.That(details[3], Does.Contain("not asked again"));
        }

        if (script == "nnnv")
        {
            Assert.That(details[2], Does.Contain("3 times").And.Contain("not asked again"));
        }

        if (script == "vgggv")
        {
            Assert.That(details[3], Does.Contain("Damaged").And.Contain("not asked again"));
        }
    }

    [TestCase("NO DATA\r\r>")]
    [TestCase("7E8 ZZ\r\r>")]
    public async Task AValueTheCarDoesNotListIsNotAskedAgain(string reply)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = new() { ["ATDPN"] = "6", ["0100"] = "7E8 06 41 00 00 18 00 00" };
        world.Adapter.Sequences["010F"] = new([reply, reply]);
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateBluetoothAdapter(car));
        await session.ConnectAsync(world.Open(forReading: true));

        await session.ExecuteExchangeAsync(Op("010F"));
        await session.ExecuteExchangeAsync(Op("010F"));

        Assert.That(world.Adapter.Commands.Count(c => c == "010F"), Is.EqualTo(1));
    }

    // CAR-51: with a few values selected, all are read every round, and the adapter is told how many replies to expect.
    [Test]
    public async Task AFewValuesAreAllReadEveryRoundAndTheReplyCountIsAddedOnceSteady()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.UseReplyCounts = true;
        world.Adapter.CarReplies = FocusReplies();
        world.Adapter.CarReplies["010C1"] = "7E8 04 41 0C 0C 80";
        world.Adapter.CarReplies["01051"] = "7E8 03 41 05 7B";

        await RecordAsync(world, cycles: 6, "010C", "0105");

        Assert.Multiple(() =>
        {
            Assert.That(world.Adapter.Commands.Where(c => c.StartsWith("0105", StringComparison.Ordinal)).Count(), Is.EqualTo(6));
            Assert.That(world.Adapter.Commands.Count(c => c == "010C"), Is.EqualTo(3));
            Assert.That(world.Adapter.Commands.Count(c => c == "010C1"), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task AnAdapterThatRefusesTheReplyCountIsAskedTheNormalWayFromThenOn()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.UseReplyCounts = true;
        world.Adapter.CarReplies = FocusReplies();
        world.Adapter.CarReplies["010C1"] = "?";

        int values = await RecordAsync(world, cycles: 8, "010C");

        Assert.Multiple(() =>
        {
            Assert.That(values, Is.EqualTo(8));
            Assert.That(world.Adapter.Commands.Count(c => c == "010C1"), Is.EqualTo(1));
            Assert.That(world.Adapter.Commands.Count(c => c == "010C"), Is.EqualTo(8));
        });
    }

    // Supports 05, 07, 0C, 0D, 0F and 14: more values than focus mode.
    private static readonly string[] SixValues = ["010C", "010D", "0105", "0107", "010F", "0114"];

    private static readonly int[] TierCounts = [12, 12, 4, 4, 2, 4];

    private static Dictionary<string, string> TierReplies() => new()
    {
        ["ATDPN"] = "6",
        ["0100"] = "7E8 06 41 00 0A 1A 10 00",
        ["010C"] = "7E8 04 41 0C 0C 80",
        ["010D"] = "7E8 03 41 0D 00",
        ["0105"] = "7E8 03 41 05 7B",
        ["0107"] = "7E8 03 41 07 80",
        ["010F"] = "7E8 03 41 0F 40",
        ["0114"] = "7E8 04 41 14 5A 80",
    };

    [Test]
    public async Task ValuesNeededForPairingAreReadMoreOftenThanSteadyOnes()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = TierReplies();

        await RecordAsync(world, cycles: 12, SixValues);

        int Asked(string command) => world.Adapter.Commands.Count(c => c == command);
        Assert.That(SixValues.Select(Asked), Is.EqualTo(TierCounts));
    }

    [Test]
    public async Task WithManyValuesTheReplyCountIsStillLearnedForEachOne()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.UseReplyCounts = true;
        world.Adapter.CarReplies = TierReplies();
        world.Adapter.CarReplies["010C1"] = world.Adapter.CarReplies["010C"];
        world.Adapter.CarReplies["010D1"] = world.Adapter.CarReplies["010D"];

        await RecordAsync(world, cycles: 6, SixValues);

        Assert.Multiple(() =>
        {
            Assert.That(world.Adapter.Commands.Count(c => c == "010C1"), Is.EqualTo(3));
            Assert.That(world.Adapter.Commands.Count(c => c == "010D1"), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task ASecondModuleAppearingOnACountedValueEndsTheCountForIt()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.UseReplyCounts = true;
        world.Adapter.CarReplies = TierReplies();
        world.Adapter.CarReplies["010C1"] = "7E8 04 41 0C 0C 80\r7E9 04 41 0C 0C 80";

        await RecordAsync(world, cycles: 8, SixValues);

        Assert.That(world.Adapter.Commands.Count(c => c == "010C1"), Is.EqualTo(1));
    }

    [TestCase("010C3")]
    [TestCase("010C12")] // "010C11" is two values at once, 0C and 11
    [TestCase("01001")]
    [TestCase("031")]
    [TestCase("09041")]
    public async Task OnlyACurrentValueMayCarryAReplyCount(string command)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        await using CarReaderTransport link = world.Open(forReading: true);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None));
        Assert.That(world.Adapter.Commands, Is.Empty);
    }

    // CAR-69: supports 01, 03, 05, 0C and 1C. Only engine speed is ticked.
    private static Dictionary<string, string> ListedReplies() => new()
    {
        ["ATDPN"] = "6",
        ["0100"] = "7E8 06 41 00 A8 10 00 10",
        ["0101"] = "7E8 06 41 01 00 07 65 04",
        ["0103"] = "7E8 04 41 03 02 00",
        ["0105"] = "7E8 03 41 05 7B",
        ["010C"] = "7E8 04 41 0C 0C 80",
        ["011C"] = "7E8 03 41 1C 06",
        ["0904"] = "7E8 03 7F 09 12",
    };

    private static readonly string[] ListedOnce = ["0101", "0103", "0105", "011C"];

    [Test]
    public async Task EveryListedItemIsReadOnceAndNothingElse()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = ListedReplies();

        await RecordAsync(world, cycles: 3, "010C");

        Assert.Multiple(() =>
        {
            foreach (string once in ListedOnce)
            {
                Assert.That(world.Adapter.Commands.Count(c => c == once), Is.EqualTo(1), once);
            }

            Assert.That(world.Adapter.Commands.Any(static c => c is "0104" or "0106" or "010D"), Is.False);
            // Long replies wait until live values have started.
            Assert.That(world.Adapter.Commands.IndexOf("0904"), Is.GreaterThan(world.Adapter.Commands.IndexOf("010C")));
        });
    }

    [Test]
    [Category("Slow")]
    public async Task AnAdapterThatFreezesOnALongReplyStillLeavesLiveValues()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = ListedReplies();
        world.Adapter.Sequences["0904"] = new([""]);

        int values = 0;
        try
        {
            values = await RecordAsync(world, TimeSpan.FromSeconds(1), cycles: 3, "010C");
        }
        catch (IOException)
        {
        }

        Assert.That(world.Adapter.Commands.IndexOf("010C"), Is.LessThan(world.Adapter.Commands.IndexOf("0904")));
        Assert.That(world.Adapter.Commands, Has.Member("0101"));
        TestContext.Out.WriteLine(values);
    }

    // CAR-71
    [Test]
    [Category("Slow")]
    public async Task StopWaitsForTheRunningRequestSoTheNextRecordingStillWorks()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = ListedReplies();
        world.Adapter.Sequences["010C"] = new([""]);
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        var shortLimit = ElmConnectionProfile.CreateBluetoothAdapter(car) with { CommandTimeout = TimeSpan.FromSeconds(2) };
        await using var session = new ElmAcquisitionSession(shortLimit);
        await session.ConnectAsync(world.Open(forReading: true));

        using (var stop = new CancellationTokenSource())
        await using (ElmObservationSource first = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 3, null))
        {
            Task late = Task.Run(async () =>
            {
                while (!world.Adapter.Commands.Contains("010C"))
                {
                    await Task.Delay(10);
                }

                await stop.CancelAsync();
                await Task.Delay(300);
                world.Adapter.Late("7E8 04 41 0C 0C 80\r\r>");
            });
            Assert.ThrowsAsync(Is.InstanceOf<OperationCanceledException>(), async () =>
            {
                await foreach (var _ in first.ReadAsync(stop.Token))
                {
                }
            });
            await late;
        }

        await Task.Delay(2500);
        var seen = new List<ElmAcquisitionObservation>();
        await using ElmObservationSource second = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 1, seen.Add);
        await foreach (var _ in second.ReadAsync(CancellationToken.None))
        {
        }

        Assert.That(seen.Any(static o => o.Operation.WireCommand == "010C" && o.Measurement?.Value is not null), Is.True);
    }

    // CAR-70
    [Test]
    public async Task TheReplyCountIsOffUnlessSwitchedOn()
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.Adapter.CarReplies = FocusReplies();

        await RecordAsync(world, cycles: 10, "010C");

        Assert.That(world.Adapter.Commands, Has.None.EqualTo("010C1"));
    }

    [TestCase("NO DATA")]
    [TestCase("7E8 ZZ")]
    [TestCase("7E8 03 7F 01 78")]
    [TestCase("7E8 06 41 0C 0C 80 01 00")]
    [TestCase("7E8 03 7F 01 12")]
    public async Task ABadReplyToTheCountedFormGoesBackToTheNormalFormAndKeepsTheValue(string bad)
    {
        using var world = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        world.UseReplyCounts = true;
        world.Adapter.CarReplies = FocusReplies();
        world.Adapter.CarReplies["010C1"] = bad;

        int values = await RecordAsync(world, cycles: 10, "010C");

        Assert.Multiple(() =>
        {
            Assert.That(world.Adapter.Commands.Count(static c => c == "010C1"), Is.EqualTo(1));
            Assert.That(values, Is.EqualTo(9));
        });
    }

    [Test]
    public async Task ANewConnectionStartsWithoutReplyCounts()
    {
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        using var first = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        using var second = new World(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);
        first.Adapter.CarReplies = FocusReplies();
        first.Adapter.CarReplies["010C1"] = "7E8 04 41 0C 0C 80";
        second.Adapter.CarReplies = FocusReplies();
        await using var session = new ElmAcquisitionSession(
            ElmConnectionProfile.CreateBluetoothAdapter(car) with { UseReplyCounts = true });

        foreach (World world in new[] { first, second })
        {
            await session.ConnectAsync(world.Open(forReading: true));
            await using (ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 3 + (world == first ? 2 : 0), null))
            {
                await foreach (var _ in source.ReadAsync(CancellationToken.None))
                {
                }
            }

            await session.DisconnectAsync();
        }

        Assert.That(first.Adapter.Commands, Has.Member("010C1"));
        Assert.That(second.Adapter.Commands, Has.None.EqualTo("010C1"));
    }

    private static Dictionary<string, string> FocusReplies() => new()
    {
        ["ATDPN"] = "6",
        ["0100"] = "7E8 06 41 00 08 18 00 00",
        ["010C"] = "7E8 04 41 0C 0C 80",
        ["0105"] = "7E8 03 41 05 7B",
    };

    private static Task<int> RecordAsync(World world, int cycles, params string[] commands) => RecordAsync(world, null, cycles, commands);

    /// <param name="commandTimeout">Shorter than a car needs, for a test that waits it out.</param>
    private static async Task<int> RecordAsync(World world, TimeSpan? commandTimeout, int cycles, params string[] commands)
    {
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        var seen = new List<ElmAcquisitionObservation>();
        ElmConnectionProfile profile = ElmConnectionProfile.CreateBluetoothAdapter(car) with { UseReplyCounts = world.UseReplyCounts };
        await using var session = new ElmAcquisitionSession(commandTimeout is { } limit ? profile with { CommandTimeout = limit } : profile);
        await session.ConnectAsync(world.Open(forReading: true));
        await using ElmObservationSource source = session.CreateRecordingSource([.. commands.Select(Op)], TimeSpan.Zero, cycles, seen.Add);
        await foreach (var _ in source.ReadAsync(CancellationToken.None))
        {
        }

        return seen.Count(o => o.Operation.WireCommand == "010C" && o.Measurement?.Value is not null);
    }

    [Test]
    public void PermissionToCheckTheAdapterDoesNotAllowReadingTheCar()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        Assert.Throws<OpenRefusedException>(() => world.Open(forReading: true));
        Assert.That(world.Adapter.Opened, Is.False);
    }

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    internal sealed class World : IDisposable, IPnpPortInventoryProvider, IClosedPolicyTransportFactory
    {
        private readonly string _policy = Path.Combine(Path.GetTempPath(), $"ovl-bt-{Guid.NewGuid():N}.json");

        public bool UseReplyCounts { get; set; }

        public World(OpenScope scope, DeviceRole role)
        {
            File.WriteAllText(_policy, $$"""
                {"schema":"ovl.open-authorization.v1","grants":[{"scope":"{{scope}}","role":"{{role}}",
                "deviceIdentity":"{{Port.Replace(@"\", @"\\", StringComparison.Ordinal)}}","buildId":"{{Build}}",
                "reviewedBy":"test","issuedUtc":"2026-01-10T11:00:00Z","expiresUtc":"2026-01-10T13:00:00Z"}]}
                """);
        }

        public PretendAdapter Adapter { get; } = new();

        public long? ArrivalTime { get; set; } = 1;

        public CarReaderTransport Open(bool forReading = false)
        {
            ClosedPolicyHostConfig config = ClosedPolicyHostConfig.CreateCarReaderComposition(
                _policy, this, this, Build, new InProcessEndpointLeaseRegistry(), () => Now);
            ClosedPolicySelectionResult selected = ClosedPolicyEndpointSelector.Select(this, "COM7", 1);
            return forReading
                ? CarReaderTransport.OpenBluetoothRead(config, selected.Descriptor!, TimeSpan.FromMinutes(1))
                : CarReaderTransport.OpenBluetoothAdapter(config, selected.Descriptor!, TimeSpan.FromMinutes(1));
        }

        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => [new PnpPortInventoryEntry("COM7", Port, ArrivalTime)];

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize) => Adapter;

        public void Dispose() => File.Delete(_policy);
    }

    internal sealed class PretendAdapter : Stream, IClosedPolicyTransport
    {
        private readonly System.Threading.Channels.Channel<byte[]> _replies = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();

        public List<string> Commands { get; } = [];
        public Dictionary<string, string>? CarReplies { get; set; }

        /// <summary>Whole replies for one command, used in turn before anything else.</summary>
        public Dictionary<string, Queue<string>> Sequences { get; } = [];
        public string Banner { get; set; } = "ATZ\r\r\rELM327 v1.5\r\r>";
        public bool Opened { get; private set; }
        public Action? Closed { get; init; }
        public Stream BaseStream => this;
        public int BytesToRead => 0;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Late(string reply) => _replies.Writer.TryWrite(System.Text.Encoding.ASCII.GetBytes(reply));

        public void Open() => Opened = true;

        public override void Write(byte[] buffer, int offset, int count)
        {
            string command = System.Text.Encoding.ASCII.GetString(buffer, offset, count).TrimEnd('\r');
            Commands.Add(command);
            string reply = Sequences.TryGetValue(command, out Queue<string>? turns) && turns.Count > 0 ? turns.Dequeue()
                : CarReplies is null
                ? command == "ATZ" ? Banner : "ATE0\rOK\r\r>"
                : CarReplies.TryGetValue(command, out string? known) ? known + "\r\r>"
                : command == "ATZ" ? Banner : command.StartsWith("AT", StringComparison.Ordinal) ? "OK\r\r>" : "NO DATA\r\r>";
            if (reply.Length > 0)
            {
                _replies.Writer.TryWrite(System.Text.Encoding.ASCII.GetBytes(reply));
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

        protected override void Dispose(bool disposing)
        {
            Closed?.Invoke();
            base.Dispose(disposing);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
