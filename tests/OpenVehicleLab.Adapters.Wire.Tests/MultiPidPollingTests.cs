using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Export;
using World = OpenVehicleLab.Adapters.Wire.Tests.BluetoothAdapterTests.World;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Several values in one request, against a pretend adapter. No port and no radio is touched.</summary>
[TestFixture]
public sealed class MultiPidPollingTests
{
    // Supports 05, 07, 0C, 0D, 0F and 14.
    private static readonly string[] SixValues = ["010C", "010D", "0105", "0107", "010F", "0114"];
    private static readonly string[] EveryValue = ["0105", "0107", "010C", "010D", "010F", "0114"];

    private static Dictionary<string, string> Replies() => new()
    {
        ["ATDPN"] = "6",
        ["0100"] = "7E8 06 41 00 0A 1A 10 00",
        ["010C"] = "7E8 04 41 0C 0C 80",
        ["010D"] = "7E8 03 41 0D 00",
        ["0105"] = "7E8 03 41 05 7B",
        ["0107"] = "7E8 03 41 07 80",
        ["010F"] = "7E8 03 41 0F 40",
        ["0114"] = "7E8 04 41 14 5A 80",
        ["010C0D"] = "7E8 06 41 0C 0C 80 0D 00",
        ["01050714"] = "7E8 10 08 41 05 7B 07 80 14\r7E8 21 5A 80",
    };

    [Test]
    public async Task ValuesOfOneTierAreAskedTogetherAndRecordedOneByOne()
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();

        (List<ElmAcquisitionObservation> seen, ElmAcquisitionSession session) = await RecordAsync(world, cycles: 4);

        Assert.Multiple(() =>
        {
            Assert.That(world.Adapter.Commands.Count(c => c == "010C0D"), Is.EqualTo(4));
            Assert.That(world.Adapter.Commands.Count(c => c == "01050714"), Is.EqualTo(2)); // rounds 0 and 3
            Assert.That(world.Adapter.Commands, Has.None.EqualTo("010C").And.None.EqualTo("0105"));
            Assert.That(world.Adapter.Commands, Has.Member("010F")); // alone in its tier
            Assert.That(Asked(seen), Is.EquivalentTo(EveryValue));
            Assert.That(seen.Where(o => o.Measurement is not null).Select(o => o.SourceEcu).Distinct(), Is.EqualTo(Engine));
            var first = seen.Where(o => o.Operation.WireCommand is "010C" or "010D").Take(2).ToArray();
            Assert.That(first[0].RelativeTimestampTicks, Is.EqualTo(first[1].RelativeTimestampTicks));
            Assert.That(session.BatchedRequests, Is.EqualTo(6));
            Assert.That(session.BatchingStoppedReason, Is.Null);
        });
    }

    [TestCase("?")]
    [TestCase("NO DATA")]
    [TestCase("7E8 03 7F 01 12")]
    [TestCase("7E8 05 41 0C 0C 80 0D")] // cut off
    [TestCase("7E8 04 41 0C 0C 80")] // only the first value answered
    [TestCase("junk")]
    public async Task ARefusedRequestEndsBatchingAndLosesNoValue(string refusal)
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();
        world.Adapter.CarReplies["010C0D"] = refusal;

        (List<ElmAcquisitionObservation> seen, ElmAcquisitionSession session) = await RecordAsync(world, cycles: 4);

        Assert.Multiple(() =>
        {
            Assert.That(world.Adapter.Commands.Count(c => c == "010C0D"), Is.EqualTo(1));
            Assert.That(world.Adapter.Commands, Has.None.EqualTo("01050714"));
            Assert.That(world.Adapter.Commands.Count(c => c == "010C"), Is.EqualTo(4));
            Assert.That(world.Adapter.Commands.Count(c => c == "010D"), Is.EqualTo(4));
            Assert.That(Asked(seen), Is.EquivalentTo(EveryValue));
            Assert.That(session.BatchingStoppedReason, Is.Not.Null);
            var report = new AdapterReport { App = "a", System = "s", ReadingNotes = session.LinkNotes };
            Assert.That(report.Write(includeName: false), Does.Contain("Went back to one value in a question."));
        });
    }

    [Test]
    public async Task EveryValueIsAttributedToTheModuleThatGaveIt()
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();
        world.Adapter.CarReplies["010C0D"] = "7E8 06 41 0C 0C 80 0D 00\r7E9 03 41 0D 05";

        (List<ElmAcquisitionObservation> seen, ElmAcquisitionSession session) = await RecordAsync(world, cycles: 1);

        var fast = seen.Where(o => o.Operation.WireCommand is "010C" or "010D")
            .Select(o => $"{o.SourceEcu} {o.Operation.WireCommand} {o.Measurement!.Value}").ToArray();
        Assert.That(fast, Is.EqualTo(TwoModules));
        Assert.That(session.BatchingStoppedReason, Is.Null);
    }

    [Test]
    public async Task ARequestIsNeverCounted()
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();

        await RecordAsync(world, cycles: 8, replyCounts: true);

        Assert.That(world.Adapter.Commands, Has.None.EqualTo("010C0D1").And.None.EqualTo("010C0D2"));
    }

    [TestCase("010C0D05060710 11")]
    [TestCase("010C0C")]
    [TestCase("01000C")]
    [TestCase("010C0")]
    [TestCase("010C0D\r04")]
    [TestCase("040C0D")]
    [TestCase("010C0D1")]
    public async Task TheLastGateRefusesEverythingElse(string command)
    {
        using var world = NewWorld();
        await using CarReaderTransport link = world.Open(forReading: true);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command + "\r", CancellationToken.None));
        Assert.That(world.Adapter.Commands, Is.Empty);
    }

    [Test]
    public async Task ALinkThatOnlyChecksAnAdapterTakesNoRequest()
    {
        using var world = new World(OpenScope.G3BluetoothAdapter, DeviceRole.BluetoothSerial);
        await using CarReaderTransport link = world.Open();

        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("010C0D\r", CancellationToken.None));
    }

    [Test]
    public async Task OurOwnReaderNeverTakesSeveralValuesAtOnce()
    {
        await using var session = new ElmAcquisitionSession(
            ElmConnectionProfile.CreateCarReader(Car, CarReaderTarget.BenchPretendCar));

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await session.ExecuteExchangeAsync(ElmOperationPolicy.TryCreateBatch([0x0C, 0x0D])!));
    }

    [Test]
    public async Task ACommercialReadLinkMayAskTheAdapterForItsVoltageAndNothingElseAboutIt()
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();
        await using CarReaderTransport link = world.Open(forReading: true);

        await link.WriteCommandAsync("ATRV\r", CancellationToken.None);

        Assert.That(world.Adapter.Commands, Has.Member("ATRV"));
        foreach (string checkOnly in new[] { "ATI", "STI", "ATAT1" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(checkOnly + "\r", CancellationToken.None), checkOnly);
        }
    }

    [Test]
    public async Task TheVoltageIsAskedWhileReadingTheCar()
    {
        using var world = NewWorld();
        world.Adapter.CarReplies = Replies();
        world.Adapter.CarReplies["ATRV"] = "12.6V";

        (_, ElmAcquisitionSession session) = await RecordAsync(world, cycles: 3);

        Assert.That(world.Adapter.Commands.Count(c => c == "ATRV"), Is.EqualTo(1)); // once, then every 15 s
        Assert.That(session.BatteryReading, Is.Not.Null);
        Assert.That(session.BatteryReading!.Value.Volts, Is.EqualTo(12.6).Within(0.001));
        Assert.That(session.BatteryReading.Value.Number, Is.EqualTo(1));
    }

    private static readonly string[] Engine = ["7E8"];
    private static readonly string[] TwoModules = ["7E8 010C 80000e-2", "7E8 010D 0e0", "7E9 010D 5e0"];
    private static CarProfile Car => CarProfile.All.Single(c => c.Id == "lexus-is250-2011");

    private static World NewWorld() => new(OpenScope.G3BluetoothRead, DeviceRole.BluetoothSerial);

    private static IEnumerable<string> Asked(List<ElmAcquisitionObservation> seen) =>
        seen.Where(o => o.Measurement?.Value is not null || o.Operation.WireCommand == "0114" && o.Measurement is not null)
            .Select(o => o.Operation.WireCommand).Distinct();

    private static async Task<(List<ElmAcquisitionObservation>, ElmAcquisitionSession)> RecordAsync(World world, int cycles, bool replyCounts = false)
    {
        var seen = new List<ElmAcquisitionObservation>();
        await using var session = new ElmAcquisitionSession(
            ElmConnectionProfile.CreateBluetoothAdapter(Car) with { UseReplyCounts = replyCounts });
        await session.ConnectAsync(world.Open(forReading: true));
        ElmApprovedOperation[] chosen = [.. SixValues.Select(Op)];
        await using (ElmObservationSource source = session.CreateRecordingSource(chosen, TimeSpan.Zero, cycles, seen.Add))
        {
            await foreach (var _ in source.ReadAsync(CancellationToken.None))
            {
            }
        }

        return (seen, session);
    }

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);
}
