using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.TestSupport;

#pragma warning disable CA1707 // The names carry the number of the bench test they belong to.

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// The twelve bench tests of REAL_VEHICLE_PLAN.md section 7.1, as far as software alone can show them.
/// Verified offline against PC simulator; physical board qualification (G1–G3) remains unpassed.
/// The witness is a log the simulator writes at the bus itself, separate from what the reader tells the app.
/// docs/hardware/car-unit/BENCH_TEST_MATRIX.md lists what each test leaves for a real witness.
/// </summary>
[TestFixture]
[NonParallelizable] // asserts on real time
public sealed class BenchQualificationMatrixTests
{
    private const string Session = "bench-matrix";

    // The reader's clock runs this much faster than real time where a test only depends on what is sent, not on how fast.
    private static readonly string[] Fast = ["--speed", "20"];
    private static readonly string[] Permitted = ["--active", "--flow"];

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    private static PretendCarBench NewBench(params string[] arguments) => new PretendCarBench(arguments).Grant(OpenScope.BenchPretendCar);

    private static CarReaderTransport Open(PretendCarBench bench) =>
        CarReaderTransport.Open(bench.Config, CarReaderTarget.BenchPretendCar, bench.Endpoint, TimeSpan.FromMinutes(30));

    private static ElmAcquisitionSession NewSession(CarProfile car, bool broadcasts = false) =>
        new(ElmConnectionProfile.CreateCarReader(car, CarReaderTarget.BenchPretendCar) with { RecordBroadcasts = broadcasts });

    private static CarProfile Car(string id) => CarProfile.All.Single(c => c.Id == id);

    private static string[] For(CarProfile car, params string[] arguments) => car == CarProfile.HondaCrV ? [.. arguments, "--honda"] : arguments;

    private static async Task<string> ReadToPromptAsync(CarReaderTransport link)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string text = string.Empty;
        while (!text.Contains('>', StringComparison.Ordinal))  // Bus traffic may follow the prompt.
        {
            text += await link.ReadChunkAsync(limit.Token) ?? throw new IOException("The board went away.");
        }

        return text;
    }

    private static async Task<string> AskAsync(CarReaderTransport link, string command)
    {
        await link.WriteCommandAsync(command + "\r", CancellationToken.None);
        return await ReadToPromptAsync(link);
    }

    /// <summary>Goes round every check the app makes, straight to the firmware, as a broken or hostile program could.</summary>
    private static async Task<string> AskFirmwareDirectlyAsync(PretendCarBench bench, CarReaderTransport link, string text)
    {
        Stream input = bench.Board!.StandardInput.BaseStream;
        await input.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text + "\r"));
        await input.FlushAsync();
        return await ReadToPromptAsync(link);
    }

    private static async Task<(RecordingResult Result, List<ElmAcquisitionObservation> Seen)> RecordAsync(
        ElmAcquisitionSession session, PretendCarBench bench, int cycles, string[] commands, Action<ElmAcquisitionObservation>? watch = null, string id = Session)
    {
        var seen = new List<ElmAcquisitionObservation>();
        await using ElmObservationSource source = session.CreateRecordingSource(
            commands.Select(Op),
            TimeSpan.Zero,
            cycles,
            o =>
            {
                seen.Add(o);
                watch?.Invoke(o);
            });
        RecordingOptions options = session.Profile.RecordBroadcasts ? RecordingOptions.ForCarBroadcasts : RecordingOptions.Default;
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(bench.Workspace), options, id, CancellationToken.None);
        return (result, seen);
    }

    private static double Number(ElmAcquisitionObservation o) =>
        o.Measurement!.Value!.Value.Mantissa * Math.Pow(10, o.Measurement.Value.Value.ScaleExponent);

    /// <summary>What the bus saw: nothing but receive-only starts and stops.</summary>
    private static void AssertNothingTransmitted(PretendCarBench bench)
    {
        Assert.That(bench.Witnessed().Distinct(), Is.SubsetOf("START listen|STOP".Split('|')), "Not even an acknowledgement: the controller never left listen-only.");
    }

    /// <summary>Every request in the reviewed table, read from the text file itself rather than from generated code.</summary>
    private static string[] ReviewedRequests()
    {
        DirectoryInfo? directory = new(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenVehicleLab.slnx")))
        {
            directory = directory.Parent;
        }

        return [.. File.ReadLines(Path.Combine(directory!.FullName, "vehicle-profiles", "car-read-table.v3.txt"))
            .Where(static l => l.Length > 0 && l[0] != '#')
            .Select(static l => l.Split('|')[1].Trim())];
    }

    [TestCase("ARM switch off", "--active", "--flow", "--disarmed")]
    [TestCase("listen-only build")]
    public async Task T01_ArmOffTransmitsNothing(string why, params string[] arguments)
    {
        using PretendCarBench bench = NewBench([.. arguments, .. Fast, "--busy"]);
        await using CarReaderTransport link = Open(bench);
        string[] requests = ReviewedRequests();

        _ = await AskAsync(link, "ATZ");
        Assert.That(await AskAsync(link, "010C"), Does.Contain("UNABLE TO CONNECT"), "Before a protocol is chosen.");
        _ = await AskAsync(link, "ATSP6");
        foreach (string request in requests)
        {
            Assert.That(await AskAsync(link, request), Does.Contain("UNABLE TO CONNECT"), $"{why}: {request}");
        }

        _ = await AskAsync(link, "OVLB 1");
        Assert.That(await AskAsync(link, "03"), Does.Contain("UNABLE TO CONNECT"), "While passing on a busy bus.");
        _ = await AskAsync(link, "ATZ");

        Assert.That(requests, Has.Length.EqualTo(681));
        AssertNothingTransmitted(bench);
        Assert.That(bench.Witnessed(), Does.Contain("START listen"), "The witness was running.");
    }

    [Test]
    public async Task T01_ReleasingArmSilencesTheReaderUntilItIsReset()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--disarm-after", "2"]);
        await using CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, "ATSP6");
        _ = await AskAsync(link, "0105");
        _ = await AskAsync(link, "010C");
        string[] before = bench.Witnessed();
        foreach (string request in "0105 010C 03 07 0A".Split(' '))
        {
            Assert.That(await AskAsync(link, request), Does.Contain("CAN ERROR"));
        }

        Assert.That(await AskAsync(link, "OVLS"), Does.Contain("STATE FAULT FAULT ARM-OFF"));
        Assert.That(bench.Witnessed().Count(static l => l.StartsWith("SEND", StringComparison.Ordinal)), Is.EqualTo(2));
        Assert.That(bench.Witnessed()[^1], Is.EqualTo("STOP"));
        Assert.That(before.Count(static l => l == "START active"), Is.EqualTo(1));
    }

    [TestCase("lexus-is250-2011", "S 7DF")]
    [TestCase("honda-crv-2015", "E 18DB33F1", Category = "Slow")]
    public async Task T02_EveryApprovedRequestIsSentExactlyOnce(string carId, string address)
    {
        CarProfile car = Car(carId);
        string[] requests = ReviewedRequests();
        using PretendCarBench bench = NewBench([.. For(car, Permitted), .. Fast, "--fault", "silent"]);
        await using CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, car.ProtocolCommand!.WireCommand);
        foreach (string request in requests)
        {
            Assert.That(await AskAsync(link, request), Does.Contain("NO DATA"), request);
        }

        string[] expected = [.. requests.Select(r => $"SEND {address} 8 {(r.Length / 2).ToString("X2", CultureInfo.InvariantCulture)}{r}".PadRight($"SEND {address} 8 ".Length + 16, '0'))];
        Assert.That(expected, Has.Length.EqualTo(681));
        Assert.That(bench.Witnessed().Where(static l => l.StartsWith("SEND", StringComparison.Ordinal)), Is.EqualTo(expected));
    }

    [Test]
    public void T02_TheThirdProfileIsBlockedSoItCanSendNothing()
    {
        using PretendCarBench bench = NewBench(Permitted);
        foreach (CarReaderTarget target in Enum.GetValues<CarReaderTarget>())
        {
            Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateCarReader(CarProfile.HondaCivic, target));
        }

        Assert.That(CarProfile.All, Is.EquivalentTo(new[] { CarProfile.LexusIs250, CarProfile.HondaCrV, CarProfile.HondaCivic }));
        Assert.That(bench.OpenCount, Is.Zero);
    }

    [Test]
    public async Task T03_TheFirmwareItselfRefusesUnknownRequests()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        await using CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, "ATSP6");
        string[] approved = ReviewedRequests();

        // The VIN, clearing codes, control and programming services, entry numbers, addresses, raw frames, and near misses.
        foreach (string unknown in "0902 04 08 1003 1101 14FFFFFF 2701 22F190 2EF19000 2F000003 31010203 3E00 85 681 9999 01 010 0200 010C1 010C0D 7DF02010C ATSH7E0 ATSP0 ATMA STPX".Split(' '))
        {
            Assert.That(approved, Has.No.Member(unknown));
            Assert.That(await AskFirmwareDirectlyAsync(bench, link, unknown), Is.EqualTo("?\r\r>"), unknown);
        }

        Assert.That(await AskFirmwareDirectlyAsync(bench, link, new string('0', 40)), Is.EqualTo("?\r\r>"), "Longer than any command.");
        AssertNothingTransmitted(bench);
        Assert.That(await AskAsync(link, "010C"), Does.Contain("41 0C"), "The same link still works for an approved request.");
    }

    [TestCase("F4989886")]
    [TestCase("00000000")]
    public async Task T04_DifferentTablesNeverStartASession(string otherChecksum)
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ConnectAsync(new OtherTableTransport(Open(bench), otherChecksum)));

        Assert.That(error!.Message, Does.Contain("different list of approved requests"));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(bench.Witnessed().Any(static l => l.StartsWith("START", StringComparison.Ordinal)), Is.False, "The CAN controller was never started.");
        Assert.That(bench.Board, Is.Null, "The port is closed again.");
    }

    [TestCase("lexus-is250-2011", "7E8")]
    [TestCase("honda-crv-2015", "18DAF110")]
    public async Task T05_KnownValuesMatchExactly(string carId, string engine)
    {
        // From the pretend car's fixed bytes, worked out by hand with the public formulas.
        (string Command, double Value, string Unit)[] expected =
        [
            ("0105", 90, "degC"),       // 130 - 40
            ("015C", 95, "degC"),       // 135 - 40
            ("0146", 18, "degC"),       // 58 - 40
            ("010F", 25, "degC"),       // 65 - 40
            ("010D", 0, "km/h"),      // parked
            ("0142", 14.1, "V"),      // 14100 / 1000
            ("0133", 101, "kPa"),
            ("013C", 400, "degC"),      // 4400 / 10 - 40
            ("015E", 1.5, "L/h"),     // 30 / 20
            ("0114", 0.45, "V"),      // 90 / 200
            ("0124", 1, "lambda"),    // 32768 * 2 / 65536
        ];
        CarProfile car = Car(carId);
        using PretendCarBench bench = NewBench([.. For(car, Permitted), .. Fast]);
        await using ElmAcquisitionSession session = NewSession(car);
        await session.ConnectAsync(Open(bench));
        (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, [.. expected.Select(static e => e.Command)]);

        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), result.FailureDetail);
        Assert.Multiple(() =>
        {
            foreach ((string command, double value, string unit) in expected)
            {
                ElmAcquisitionObservation o = seen.First(s => s.Operation.WireCommand == command && s.SourceEcu == engine);
                Assert.That(Number(o), Is.EqualTo(value).Within(1e-9), command);
                Assert.That(o.Measurement!.Unit, Is.EqualTo(unit), command);
            }
        });
    }

    [Test]
    public async Task T06_StoredCodesBelongToTheRightModule(
        [Values(0, 1, 2, 3, 20)] int codes, [Values("lexus-is250-2011", "honda-crv-2015")] string carId)
    {
        CarProfile car = Car(carId);
        (string engine, string gearbox) = car == CarProfile.HondaCrV ? ("18DAF110", "18DAF11E") : ("7E8", "7E9");
        using PretendCarBench bench = NewBench([.. For(car, Permitted), .. Fast, "--codes", codes.ToString(CultureInfo.InvariantCulture)]);
        await using ElmAcquisitionSession session = NewSession(car);
        await session.ConnectAsync(Open(bench));
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["010C"]);

        ElmAcquisitionObservation[] stored = [.. seen.Where(static o => o.Operation.WireCommand == "03")];
        Assert.That(stored.Select(static o => o.AdapterStatus).Distinct(), Is.EqualTo(new[] { ElmResponseStatus.Ok }));
        Assert.That(stored.Select(static o => o.SourceEcu), Is.EquivalentTo(new[] { engine, gearbox }));
        Assert.That(stored.Single(o => o.SourceEcu == engine).Dtcs.Select(static d => d.DisplayCode),
            Is.EqualTo(Enumerable.Range(1, codes).Select(static i => $"P03{i:X2}")));
        Assert.That(stored.Single(o => o.SourceEcu == gearbox).Dtcs, Is.Empty, "Answered: no codes. That is not the same as no answer.");
    }

    [TestCase("silent")]
    [TestCase("wait-forever")]
    [TestCase("late")]
    public async Task T07_ACarThatNeverAnswersProperlyIsNotConnected(string fault)
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--fault", fault]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(() => session.ConnectAsync(Open(bench)));
        Assert.That(error!.Message, Is.Not.Empty);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
    }

    [Test]
    public async Task T07_ACarThatRefusesEverythingIsConnectedButNothingIsRecorded()
    {
        // A refusal is an answer, so something is there. It is still not a reading.
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--fault", "refuse"]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(Open(bench));
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(() => RecordAsync(session, bench, 1, ["0105"]));
        Assert.That(error!.Message, Does.Contain("does not support any of the selected values"));
    }

    [TestCase("silent", ElmResponseStatus.NoData)]
    [TestCase("late", ElmResponseStatus.NoData)]
    [TestCase("wait-forever", null)]
    [TestCase("refuse", null)]
    [TestCase("bad-sequence", ElmResponseStatus.Malformed)]
    public Task T07_ABadAnswerIsNeverZeroAndNeverNoFaults(string fault, ElmResponseStatus? status) =>
        AssertBadAnswerGivesNothingAsync(fault, status);

    [Test]
    [Category("Slow")]
    public Task T07_ALateAnswerStaysLateWhenThePcHoldsUpThePretendCar() =>
        // 50 ms without running is 1 s on the pretend clock, far past both the reader's window and the late answer.
        AssertBadAnswerGivesNothingAsync("late", ElmResponseStatus.NoData, "--stall", "50");

    private static async Task AssertBadAnswerGivesNothingAsync(string fault, ElmResponseStatus? status, params string[] arguments)
    {
        // The car behaves while the app connects and misbehaves from then on.
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--codes", "12", "--fault", fault, "--fault-after", "3", .. arguments]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(Open(bench));
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["0105"]);

        ElmAcquisitionObservation[] engine = [.. seen.Where(static o => o.Operation.WireCommand == "03" && o.SourceEcu is null or "7E8")];
        Assert.That(engine, Is.Not.Empty);
        foreach (ElmAcquisitionObservation o in engine)
        {
            Assert.That(o.QueryOutcome, Is.Not.EqualTo(DiagnosticQueryOutcome.PositiveResponse), o.RawTranscript);
            Assert.That(o.Dtcs, Is.Empty);
            if (status is { } expected)
            {
                Assert.That(o.AdapterStatus, Is.EqualTo(expected));
            }
        }

        if (fault != "bad-sequence")  // Only long replies carry a sequence number.
        {
            Assert.That(seen.Where(static o => o.Operation.WireCommand == "0105").Select(static o => o.Measurement?.Value), Is.All.Null);
        }
    }

    [Test]
    [Category("Slow")]
    public async Task T07_AWaitFollowedByAnAnswerGivesTheAnswer()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--fault", "wait-then-answer"]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(Open(bench));
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["0105"]);
        Assert.That(Number(seen.Single(static o => o.Operation.WireCommand == "0105")), Is.EqualTo(90));
        Assert.That(bench.Witnessed().Count(static l => l == "SEND S 7DF 8 0201050000000000"), Is.EqualTo(1), "Waiting never means asking again.");
    }

    [Test]
    [Category("Slow")]
    public async Task T07_ASilentGearboxIsNotShownAsAGearboxWithoutCodes()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast, "--fault", "gearbox-silent"]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(Open(bench));
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["0105"]);
        Assert.That(seen.Any(static o => o.SourceEcu == "7E9"), Is.False);
        Assert.That(seen.Single(static o => o.Operation.WireCommand == "03" && o.SourceEcu == "7E8").Dtcs, Has.Length.EqualTo(1));
    }

    [Test]
    public async Task T08_TheGatewayAddressCannotBeAskedYet()
    {
        // Asking modules behind 750 belongs to CAR-21, which is not built. Until then nothing may reach that address.
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        await using CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, "ATSP6");
        foreach (string attempt in "ATSH750 ATCEA5F 750025F0100 5F0100".Split(' '))
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(attempt + "\r", CancellationToken.None));
            Assert.That(await AskFirmwareDirectlyAsync(bench, link, attempt), Is.EqualTo("?\r\r>"), attempt);
        }

        AssertNothingTransmitted(bench);
    }

    [Test]
    public async Task T08_TwoLongRepliesArrivingTogetherAreNeverMixed()
    {
        var car = new TwoModuleTransport();
        using PretendCarBench bench = NewBench();
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(car);
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["0105"]);
        string Codes(string module) => string.Join(' ', seen.Single(o => o.Operation.WireCommand == "03" && o.SourceEcu == module).Dtcs.Select(static d => d.DisplayCode));
        Assert.That(Codes("7E8"), Is.EqualTo("P0301 P0302 P0303 P0304"));
        Assert.That(Codes("7E9"), Is.EqualTo("P0741 P0742 P0743 P0744"));
    }

    [TestCase("USB pulled")]
    [TestCase("ESP32 hangs", "--hang-after", "9", Category = "Slow")]
    [Category("Slow")]
    public async Task T09_LosingTheBoardStopsSendingAndMarksTheRecordingIncomplete(string why, params string[] arguments)
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. arguments]);
        await using var session = new ElmAcquisitionSession(
            ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar) with { CommandTimeout = TimeSpan.FromSeconds(3) });
        await session.ConnectAsync(Open(bench));
        int rounds = 0;
        (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1000, ["010C"], o =>
        {
            if (arguments.Length == 0 && o.Operation.WireCommand == "010C" && ++rounds == 3)
            {
                bench.StopBoard();
            }
        });
        int sent = bench.Witnessed().Length;
        SessionInspectionSnapshot saved = await new SqliteSessionStore(bench.Workspace).InspectAsync(Session);
        await Task.Delay(500);  // Time in which a reader that still ran would have sent again.

        Assert.Multiple(() =>
        {
            Assert.That(result.OperationalOutcome, Is.Not.EqualTo(OperationalOutcome.StoppedNormally), why);
            Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete), why);
            Assert.That(saved.Completeness, Is.EqualTo(result.Completeness), "The saved file says the same.");
            Assert.That(result.CommittedObservationCount, Is.GreaterThan(0), "What was read before is kept.");
            Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
            Assert.That(bench.Witnessed(), Has.Length.EqualTo(sent), "Nothing more reached the bus.");
            Assert.That(seen, Is.Not.Empty);
        });
    }

    [Test]
    public async Task T09_ASleepingPcReturnsTheReaderToListenOnly()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        await using CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, "ATSP6");
        _ = await AskAsync(link, "0105");
        await WaitForAsync(() => bench.Witnessed()[^1] == "START listen");  // 5 s without a command, on the reader's clock.
        string[] log = bench.Witnessed();
        Assert.That(log, Is.EqualTo("START listen|STOP|START active|SEND S 7DF 8 0201050000000000|STOP|START listen".Split('|')));
        Assert.That(await AskAsync(link, "OVLS"), Does.Contain("STATE LISTEN FAULT NONE"));
    }

    [Test]
    public async Task T09_AKilledAppLeavesASilentBus()
    {
        // The saved data of a killed app: CrashRecoveryAndOwnershipTests, which kills a real recording process.
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        CarReaderTransport link = Open(bench);
        _ = await AskAsync(link, "ATZ");
        _ = await AskAsync(link, "ATSP6");
        _ = await AskAsync(link, "0105");
        bench.Board!.StandardInput.Close();
        await bench.Board.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
        Assert.That(bench.Witnessed().Count(static l => l.StartsWith("SEND", StringComparison.Ordinal)), Is.EqualTo(1));
        await link.DisposeAsync();
    }

    [TestCase("lexus-is250-2011")]
    [TestCase("honda-crv-2015")]
    public async Task T10_AWrongBusSpeedIsNoticedWhileListeningAndNothingIsSent(string carId)
    {
        CarProfile car = Car(carId);
        using PretendCarBench bench = NewBench([.. For(car, Permitted), .. Fast, "--wrong-speed"]);
        await using ElmAcquisitionSession session = NewSession(car);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(() => session.ConnectAsync(Open(bench)));
        Assert.That(error!.Message, Does.Contain("errors on the car's network"));
        AssertNothingTransmitted(bench);
        Assert.That(bench.Witnessed().Last(), Is.EqualTo("STOP"));
    }

    [Test]
    [Category("Slow")]
    public async Task T11_ABusyBusWithRequestsLosesNothing()
    {
        // The plan asks for one hour on real boards. This is a short burst with a fixed number of requests.
        const int Rounds = 120;
        using PretendCarBench bench = NewBench([.. Permitted, "--codes", "20", "--busy", "--speed", "10"]);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250, broadcasts: true);
        await session.ConnectAsync(Open(bench));
        int before = bench.Witnessed().Length;
        (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, Rounds, ["010C", "0111"]);

        // "Complete" includes the count check: the reader's own total of passed-on frames equals the frames saved.
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(',', result.CompletenessReasons) + result.FailureDetail);
        await using ICommittedEvidenceReader reader = await new SqliteSessionStore(bench.Workspace).OpenTerminalSnapshotAsync(Session);
        CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(reader)).Summary;
        string[] sent = [.. bench.Witnessed().Skip(before)];
        Assert.Multiple(() =>
        {
            Assert.That((can.InvalidEnvelopeCount, can.UnsupportedFormatCount, can.GapRecordCount), Is.EqualTo((0L, 0L, 0L)));
            Assert.That(can.ValidFrameCount, Is.GreaterThan(5_000));
            Assert.That(seen.Where(static o => o.Operation.WireCommand is "010C" or "0111").Select(static o => o.AdapterStatus), Is.All.EqualTo(ElmResponseStatus.Ok));
            Assert.That(sent.Count(static l => l == "SEND S 7DF 8 02010C0000000000"), Is.EqualTo(Rounds), "One frame for each question.");
            Assert.That(sent.Count(static l => l == "SEND S 7DF 8 0201110000000000"), Is.EqualTo(Rounds));
        });
    }

    [Test]
    [Category("Slow")]
    public async Task T12_TwentyConnectStopCycles()
    {
        using PretendCarBench bench = NewBench([.. Permitted, .. Fast]);
        for (int i = 1; i <= 20; i++)
        {
            int before = bench.Witnessed().Length;
            await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
            await session.ConnectAsync(Open(bench));
            (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, ["0105"], id: $"cycle-{i}");
            string[] log = [.. bench.Witnessed().Skip(before)];
            Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally), $"cycle {i}: {result.FailureDetail}");
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), $"cycle {i}");
            Assert.That(Number(seen.Single(static o => o.Operation.WireCommand == "0105")), Is.EqualTo(90), $"cycle {i}");
            Assert.That(log[0], Is.EqualTo("START listen"), "Every connection listens first.");
            Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        }

        Assert.That(bench.OpenCount, Is.EqualTo(20));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!condition())
        {
            await Task.Delay(20, limit.Token);
        }
    }
}
