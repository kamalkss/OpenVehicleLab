using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Reads of other modules through an ELM adapter (gate G4), against an invented adapter only.</summary>
[TestFixture]
public sealed class ElmEnhancedReadExecutorTests
{
    private static readonly EnhancedTarget Engine = new("7E0", "7E8");
    private static readonly EnhancedTarget Abs = new("7B0", "7B8");
    private static readonly EnhancedTarget Tpms = new("750", "758", 0x2A);
    private static readonly EnhancedTarget Honda = new("18DA10F1", "18DAF110");
    private static readonly string[] Setup = ["ATZ", "ATE0", "ATL0", "ATH1", "ATAL", "ATCAF1", "ATSTFF"];
    private static readonly string[] Writes = ["04", "14", "27", "2E", "2F", "31", "34", "0902", "22F190"];

    private static VehicleDefinitionValidationResult Pack()
    {
        static string Signal(string id, string service, string identifier, EnhancedTarget at, int level) => $$"""
            {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":"{{service}}","dataIdentifier":"{{identifier}}",
             "expectedMinPayloadBytes":1,"byteOffset":0,"byteLength":1,"isSigned":false,"byteOrder":"BigEndian","scale":1,
             "offset":0,"unit":"count","sourceReference":"test","level":{{level}},"txCanId":"{{at.TxCanId}}","rxCanId":"{{at.RxCanId}}"
             {{(at.ExtendedAddress is { } e ? $",\"extendedAddress\":\"{e:X2}\"" : "")}}}
            """;
        string json = $$"""
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"test-pack","definitionVersion":"1",
             "manufacturer":"Synthetic","model":"Demo","licenseNotice":"test","signals":[
             {{Signal("test.engine", "21", "01", Engine, 3)}},{{Signal("test.reviewed", "21", "02", Engine, 1)}},
             {{Signal("test.tpms", "21", "30", Tpms, 3)}},{{Signal("test.honda", "22", "2610", Honda, 3)}}]}
            """;
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(
            json, new VehicleApplicabilityProfile("car", "1.0", manufacturer: "Synthetic", model: "Demo"));
        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Errors));
        return result;
    }

    private static Task<ElmEnhancedReadExecutor> StartAsync(PretendEnhancedAdapter adapter, ElmEnhancedReadOptions? options = null) =>
        ElmEnhancedReadExecutor.StartAsync(adapter, Pack(), TimeSpan.FromMinutes(1), options);

    private static ImmutableArray<byte> Bytes(string hex) => [.. Convert.FromHexString(hex)];

    private static string Kept(EnhancedReadOutcome outcome) => Convert.ToHexString(outcome.Record.ApplicationPayload.AsSpan());

    [Test]
    public async Task ModulesAreAddressedOnlyWhenTheyChangeAndTheExtraByteNeverLeaks()
    {
        var adapter = new PretendEnhancedAdapter()
            .Answer("7E0 2101", "610107")
            .Answer("750:2A 2130", "613001020304050607")
            .Answer("DA10F1 222610", "62261009");
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);
        await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);
        EnhancedReadOutcome tyres = await executor.ReadSignalAsync(Tpms, Bytes("2130"), CancellationToken.None);
        EnhancedReadOutcome engine = await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);
        EnhancedReadOutcome honda = await executor.ReadSignalAsync(Honda, Bytes("222610"), CancellationToken.None);

        Assert.That(adapter.Commands, Is.EqualTo((string[])
        [
            .. Setup,
            "ATSP6", "ATSH 7E0", "ATCRA 7E8", "2101", "2101",
            "ATSH 750", "ATCRA 758", "ATCEA 2A", "2130",
            "ATCEA", "ATSH 7E0", "ATCRA 7E8", "2101",
            "ATSP7", "ATCP 18", "ATSH DA10F1", "ATCRA 18DAF110", "222610",
        ]));
        Assert.That((tyres.Status, tyres.Record.SourceEcu, Kept(tyres)),
            Is.EqualTo((EnhancedReadStatus.Answered, "758:2A", "613001020304050607")));
        Assert.That((engine.Record.RequestedService, engine.Record.RequestedIdentifier16, engine.Record.TransportContext),
            Is.EqualTo(((byte?)0x21, (ushort?)1, "elm-enhanced")));
        Assert.That((honda.Record.SourceEcu, Kept(honda)), Is.EqualTo(("18DAF110", "62261009")));
    }

    [TestCase("7E0", "7E8", "2102", Description = "level 1 is only reviewed")]
    [TestCase("7E0", "7E8", "2103", Description = "not named")]
    [TestCase("7E1", "7E9", "2101", Description = "not named for this module")]
    [TestCase("7E0", "7E8", "1902FF", Description = "fault codes have their own method")]
    [TestCase("7E0", "7E8", "22F190")]
    [TestCase("7E0", "7E8", "2E100000")]
    public async Task NothingIsSentThatTheGuardOrTheDefinitionDoesNotAllow(string tx, string rx, string request)
    {
        var adapter = new PretendEnhancedAdapter();
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ReadSignalAsync(new EnhancedTarget(tx, rx), Bytes(request), CancellationToken.None));
        Assert.That(adapter.Commands, Is.EqualTo(Setup));
    }

    [TestCase("780", "788", null)]
    [TestCase("7DF", "7E7", null)]
    [TestCase("18DA53F1", "18DAF153", null)]
    [TestCase("18DAB0F1", "18DAF1B0", null)]
    [TestCase("750", "758", (byte)0x40)]
    public async Task FaultCodesAreNotAskedOfAnExcludedOrUnnamedGatewayAddress(string tx, string rx, byte? extended)
    {
        var adapter = new PretendEnhancedAdapter();
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ReadModuleDtcsAsync(new EnhancedTarget(tx, rx, extended), true, CancellationToken.None));
        Assert.That(adapter.Commands, Is.EqualTo(Setup));
    }

    [Test]
    public async Task TwoSilencesStopOneModuleAndLeaveTheOthers()
    {
        var adapter = new PretendEnhancedAdapter().Answer("7B0 1902FF", "5902FF");
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        var statuses = new List<EnhancedReadStatus>();
        for (int i = 0; i < 3; i++)
        {
            statuses.Add((await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None)).Status);
        }

        EnhancedReadOutcome other = (await executor.ReadModuleDtcsAsync(Abs, false, CancellationToken.None)).Single();

        Assert.That(statuses, Is.EqualTo(new[] { EnhancedReadStatus.NoAnswer, EnhancedReadStatus.NoAnswer, EnhancedReadStatus.NotAsked }));
        Assert.That(other.Status, Is.EqualTo(EnhancedReadStatus.Answered));
        Assert.That(adapter.Asked.Count(static a => a == "7E0 2101"), Is.EqualTo(2));
    }

    [TestCase("11")]
    [TestCase("12")]
    [TestCase("31")]
    [TestCase("33")]
    [TestCase("34")]
    public async Task ARefusedReadIsNotRepeated(string code)
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 2101", "7F21" + code);
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        EnhancedReadOutcome first = await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);
        EnhancedReadOutcome second = await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);

        Assert.That((first.Status, second.Status), Is.EqualTo((EnhancedReadStatus.Refused, EnhancedReadStatus.NotAsked)));
        Assert.That(second.Record.PayloadKind, Is.EqualTo(ObdRawPayloadKind.QueryNotAttempted));
        Assert.That(adapter.Asked, Has.Count.EqualTo(1));
    }

    [TestCase(1, EnhancedReadStatus.Answered, 2)]
    [TestCase(99, EnhancedReadStatus.NoAnswer, 3)]
    public async Task PleaseWaitIsRetriedAFewTimesAndNoMore(int waits, EnhancedReadStatus expected, int asked)
    {
        var adapter = new PretendEnhancedAdapter()
            .Answer("7E0 2101", [.. Enumerable.Repeat("7F2178", waits), "610107"]);
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        EnhancedReadOutcome outcome = await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);

        Assert.That(outcome.Status, Is.EqualTo(expected));
        Assert.That(adapter.Asked, Has.Count.EqualTo(asked));
    }

    [TestCase("7E9 03 61 01 07\r\r>", Description = "another module")]
    [TestCase("7E8 03 61 02 07\r\r>", Description = "another question")]
    [TestCase("7E8 10 14 61 01 00 00 00 00\r\r>", Description = "cut off")]
    public async Task AReplyThatDoesNotFitTheQuestionIsNeverKept(string raw)
    {
        var adapter = new PretendEnhancedAdapter();
        adapter.Raw["2101"] = raw;
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        EnhancedReadOutcome outcome = await executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None);

        Assert.That(outcome.Status, Is.EqualTo(EnhancedReadStatus.NoAnswer));
        Assert.That((Kept(outcome), outcome.Record.TransportContext), Is.EqualTo((string.Empty, "elm-enhanced:unreadable-reply")));
    }

    [Test]
    public async Task FaultCodesAreFollowedBySnapshotsAndExtendedDataForAtMostTheLimit()
    {
        string codes = "5902FF" + string.Concat(Enumerable.Range(1, 3).Select(static i => $"52010{i}09"));
        var adapter = new PretendEnhancedAdapter()
            .Answer("7B0 1902FF", codes)
            .Answer("7B0 1904520101FF", "59045201010901011001AABB")
            .Answer("7B0 1906520101FF", "590652010109100123");
        await using ElmEnhancedReadExecutor executor = await StartAsync(adapter, new ElmEnhancedReadOptions { MaxDtcsPerModule = 2 });

        ImmutableArray<EnhancedReadOutcome> outcomes = await executor.ReadModuleDtcsAsync(Abs, true, CancellationToken.None);

        Assert.That(adapter.Asked, Is.EqualTo((string[])
        [
            "7B0 1902FF", "7B0 1904520101FF", "7B0 1906520101FF", "7B0 1904520102FF", "7B0 1906520102FF",
        ]));
        Assert.That(outcomes.Select(static o => (o.Record.RequestedSubFunction, o.Status)).Skip(5), Is.EqualTo(new[]
        {
            // The codes over the limit are recorded as not asked, never dropped without a word.
            ((byte?)0x04, EnhancedReadStatus.NotAsked), ((byte?)0x06, EnhancedReadStatus.NotAsked),
        }));
        Assert.That(adapter.Commands.Intersect(Writes), Is.Empty);
    }

    [TestCase("2101")]
    [TestCase("ATSH 7E0")]
    public async Task ALostLinkEndsTheReadingAndIsNeverOpenedAgain(string failsOn)
    {
        var adapter = new PretendEnhancedAdapter { FailOn = failsOn };
        ElmEnhancedReadExecutor executor = await StartAsync(adapter);

        Assert.ThrowsAsync<IOException>(() => executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None));
        int sent = adapter.Commands.Count;
        Assert.ThrowsAsync<IOException>(() => executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None));
        await executor.DisposeAsync();

        Assert.That((adapter.Commands.Count, adapter.Disposals), Is.EqualTo((sent, 1)));
    }

    [TestCase("ATSH 7E0", "?\r\r>", Description = "an address the adapter did not take")]
    [TestCase("2101", "CAN ERROR\r\r>")]
    [TestCase("2101", "7E8 03 61 01 07\r", Description = "no prompt")]
    public async Task AnAdapterThatCannotBeTrustedEndsTheReading(string command, string reply)
    {
        var adapter = new PretendEnhancedAdapter();
        adapter.Raw[command] = reply;
        await using ElmEnhancedReadExecutor executor = await StartAsync(
            adapter, new ElmEnhancedReadOptions { CommandTimeout = TimeSpan.FromMilliseconds(100) });

        Assert.ThrowsAsync<IOException>(() => executor.ReadSignalAsync(Engine, Bytes("2101"), CancellationToken.None));
        Assert.That(adapter.Disposals, Is.EqualTo(1));
        Assert.That(adapter.Commands[^1], Is.EqualTo(command));
    }

    [Test]
    public void ADefinitionThatDoesNotFitTheCarSendsNothing()
    {
        var adapter = new PretendEnhancedAdapter();
        VehicleDefinitionValidationResult other = VehicleDefinitionLoader.LoadFromJson(
            "{}", new VehicleApplicabilityProfile("car", "1.0", manufacturer: "Other", model: "Demo"));

        Assert.ThrowsAsync<InvalidOperationException>(
            () => ElmEnhancedReadExecutor.StartAsync(adapter, other, TimeSpan.FromMinutes(1)));
        Assert.That((adapter.Commands.Count, adapter.Disposals), Is.EqualTo((0, 1)));
    }
}
