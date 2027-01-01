using System.Buffers.Binary;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Reads of other modules (gate G4), against an invented driver only.</summary>
public sealed partial class J2534AdapterTests
{
    private static readonly EnhancedTarget Engine = new("7E0", "7E8");
    private static readonly EnhancedTarget Tpms = new("750", "758", 0x2A);
    private static readonly EnhancedTarget HondaEngine = new("18DA10F1", "18DAF110");
    private static readonly EnhancedTarget OtherTester = new("18DA62E0", "18DAE062");

    private static VehicleDefinitionValidationResult Pack(int level = 3, string manufacturer = "Synthetic")
    {
        static string Signal(string id, string did, EnhancedTarget at, int level) => $$"""
            {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":"22","dataIdentifier":"{{did}}",
             "expectedMinPayloadBytes":1,"byteOffset":0,"byteLength":1,"isSigned":false,"byteOrder":"BigEndian","scale":1,
             "offset":0,"unit":"count","sourceReference":"test","level":{{level}},"txCanId":"{{at.TxCanId}}","rxCanId":"{{at.RxCanId}}"
             {{(at.ExtendedAddress is { } e ? $",\"extendedAddress\":\"{e:X2}\"" : "")}}
             {{(at.TxCanId.Length == 8 && at.TxCanId.EndsWith("E0", StringComparison.Ordinal) ? ",\"testerAddress\":\"E0\"" : "")}}}
            """;
        string json = $$"""
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"test-pack","definitionVersion":"1",
             "manufacturer":"Synthetic","model":"Demo","licenseNotice":"test","signals":[
             {{Signal("test.a", "1000", Engine, level)}},{{Signal("test.b", "1001", Engine, level)}},
             {{Signal("test.tpms", "2000", Tpms, level)}},{{Signal("test.honda", "2610", HondaEngine, level)}},
             {{Signal("test.e0", "F4B2", OtherTester, level)}}]}
            """;
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(
            json, new VehicleApplicabilityProfile("car", "1.0", manufacturer: manufacturer, model: "Demo"));
        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Errors));
        return result;
    }

    private static EnhancedReadExecutor Executor(World world, VehicleDefinitionValidationResult? pack = null) =>
        EnhancedReadExecutor.Open(world.Config, world.Endpoint, pack ?? Pack(), TimeSpan.FromMinutes(1));

    /// <summary>A reply with the CAN address, and the module's own byte when there is one.</summary>
    private static J2534Message Reply(uint id, string payload) => Can(id, payload);

    private static string Sent(J2534Message message) =>
        $"{BinaryPrimitives.ReadUInt32BigEndian(message.Data.AsSpan()):X} {Convert.ToHexString(message.Data.AsSpan()[4..])} {message.TxFlags:X}";

    [TestCase("7E0", "7E8", null, "221000", 0x7E8u, "62100007", "7E0 221000 40", "7E8", "62100007")]
    [TestCase("750", "758", (byte)0x2A, "222000", 0x758u, "2A62200001", "750 2A222000 C0", "758:2A", "62200001")]
    [TestCase("18DA10F1", "18DAF110", null, "222610", 0x18DAF110u, "62261009", "18DA10F1 222610 140", "18DAF110", "62261009")]
    [TestCase("18DA62E0", "18DAE062", null, "22F4B2", 0x18DAE062u, "62F4B201", "18DA62E0 22F4B2 140", "18DAE062", "62F4B201")]
    public void AnAllowedReadIsSentAndItsReplyKept(
        string tx, string rx, byte? extended, string request, uint replyId, string reply, string sent, string module, string kept)
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);
        world.Library.Replies.Enqueue([Reply(replyId, reply)]);

        EnhancedReadOutcome outcome = executor.Read(new EnhancedTarget(tx, rx, extended), [.. Convert.FromHexString(request)]);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Status, Is.EqualTo(EnhancedReadStatus.Answered));
            Assert.That(Sent(world.Library.Written.Single()), Is.EqualTo(sent));
            Assert.That(outcome.Record!.SourceEcu, Is.EqualTo(module));
            Assert.That(outcome.Record.RequestedService, Is.EqualTo(0x22));
            Assert.That(Convert.ToHexString(outcome.Record.ApplicationPayload.AsSpan()), Is.EqualTo(kept));
        });
    }

    [Test]
    public void AFaultScanReadsAListedModuleAndNothingElse()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = EnhancedReadExecutor.OpenForListedFaults(
            world.Config, world.Endpoint, CarBrandFamily.Vag, TimeSpan.FromMinutes(1));
        world.Library.Replies.Enqueue([Reply(0x77D, "5902FF")]);

        EnhancedReadOutcome brakes = executor.ReadModuleDtcs(new("713", "77D"), includeSnapshotsAndExtended: true, maxDtcs: 4).Single();

        Assert.That(brakes.Status, Is.EqualTo(EnhancedReadStatus.Answered));
        Assert.Throws<InvalidOperationException>(() => executor.Read(Tpms, [0x19, 0x02, 0xFF]));
        Assert.Throws<InvalidOperationException>(() => executor.Read(Engine, [0x22, 0x10, 0x00]));
        Assert.That(world.Library.Written, Has.Count.EqualTo(1));
    }

    [Test]
    public void AModuleWithoutService19IsAskedOnceTheOlderWayOverJ2534()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = EnhancedReadExecutor.OpenForListedFaults(
            world.Config, world.Endpoint, CarBrandFamily.ToyotaLexus, TimeSpan.FromMinutes(1));
        world.Library.Replies.Enqueue([Reply(0x7E8, "7F1911")]);
        world.Library.Replies.Enqueue([Reply(0x7E8, "580152012F")]);

        var outcomes = executor.ReadModuleDtcs(Engine, includeSnapshotsAndExtended: true, maxDtcs: 4);

        Assert.That(outcomes.Select(static o => o.Record.RequestedService), Is.EqualTo((byte?[])[0x19, 0x18]));
    }

    [Test]
    public void TheGatewayFilterNamesTheModulesOwnByte()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);

        executor.Read(Tpms, [0x22, 0x20, 0x00]);

        Assert.That(world.Library.Filters.Single(), Is.EqualTo("FFFFFFFFFF 000007582A 000007502A"));
    }

    [Test]
    public void AFaultListReadKeepsItsSubFunction()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);
        world.Library.Replies.Enqueue([Reply(0x7E8, "5902FF01001309")]);

        EnhancedReadOutcome outcome = executor.Read(Engine, [0x19, 0x02, 0xFF]);

        Assert.That(outcome.Record!.RequestedSubFunction, Is.EqualTo(0x02));
        Assert.That(outcome.Record.RequestedIdentifier16, Is.Null);
    }

    [TestCase(OpenScope.G3J2534Read)]
    [TestCase(OpenScope.G3J2534Adapter)]
    [TestCase(null)]
    public void NoOtherPermissionCoversReadsOfOtherModules(OpenScope? scope)
    {
        using var world = new World(scope);

        Assert.Throws<OpenRefusedException>(() => Executor(world));
        Assert.That(world.Loads, Is.Zero);
    }

    [Test]
    public void ADefinitionThatDoesNotFitTheCarOpensNothing()
    {
        using var world = new World(OpenScope.G4EnhancedRead);

        Assert.Throws<InvalidOperationException>(() => Executor(world, Pack(manufacturer: "Other")));
        Assert.Throws<InvalidOperationException>(() => Executor(world, Pack(level: 1)));
        Assert.That(world.Loads, Is.Zero);
    }

    [TestCase("780", "788", null, "221000")]
    [TestCase("18DA53F1", "18DAF153", null, "221000")]
    [TestCase("7E0", "7E8", null, "22F190")]
    [TestCase("7E0", "7E8", null, "2E100000")]
    [TestCase("7E0", "7E8", null, "221002")]
    [TestCase("7E1", "7E9", null, "221000")]
    [TestCase("7E1", "7E9", null, "1902FF")]
    [TestCase("750", "758", (byte)0x40, "222000")]
    public void NothingIsSentThatTheGuardOrTheDefinitionDoesNotAllow(string tx, string rx, byte? extended, string request)
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);

        Assert.Throws<InvalidOperationException>(
            () => executor.Read(new EnhancedTarget(tx, rx, extended), [.. Convert.FromHexString(request)]));
        Assert.That(world.Library.Written, Is.Empty);
    }

    [Test]
    public void TwoSilencesStopOneModuleAndLeaveTheOthers()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);

        Assert.That(executor.Read(Engine, [0x22, 0x10, 0x00]).Status, Is.EqualTo(EnhancedReadStatus.NoAnswer));
        Assert.That(executor.Read(Engine, [0x22, 0x10, 0x01]).Status, Is.EqualTo(EnhancedReadStatus.NoAnswer));
        EnhancedReadOutcome third = executor.Read(Engine, [0x22, 0x10, 0x00]);
        world.Library.Replies.Enqueue([Reply(0x758, "2A62200001")]);

        Assert.That(third.Status, Is.EqualTo(EnhancedReadStatus.NotAsked));
        Assert.That(third.Record!.PayloadKind, Is.EqualTo(ObdRawPayloadKind.QueryNotAttempted));
        Assert.That(executor.Read(Tpms, [0x22, 0x20, 0x00]).Status, Is.EqualTo(EnhancedReadStatus.Answered));
        Assert.That(world.Library.Written, Has.Count.EqualTo(3));
    }

    [TestCase("33")]
    [TestCase("34")]
    [TestCase("31")]
    public void ARefusedReadIsNotRepeated(string code)
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);
        world.Library.Replies.Enqueue([Reply(0x7E8, "7F22" + code)]);

        Assert.That(executor.Read(Engine, [0x22, 0x10, 0x00]).Status, Is.EqualTo(EnhancedReadStatus.Refused));
        Assert.That(executor.Read(Engine, [0x22, 0x10, 0x00]).Status, Is.EqualTo(EnhancedReadStatus.NotAsked));
        Assert.That(world.Library.Written, Has.Count.EqualTo(1));
    }

    [TestCase(null, 500_000u)]
    [TestCase(500_000u, 500_000u)]
    [TestCase(250_000u, 250_000u)]
    [TestCase(125_000u, 125_000u)]
    public void TheChannelIsOpenedAtTheChosenBaudRate(uint? chosen, uint used)
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        EnhancedReadOptions? options = chosen is { } rate ? new EnhancedReadOptions(rate) : null;
        using EnhancedReadExecutor executor = EnhancedReadExecutor.Open(world.Config, world.Endpoint, Pack(), TimeSpan.FromMinutes(1), options);

        executor.Read(Tpms, [0x22, 0x20, 0x00]);
        Assert.That(world.Library.Connected.Baud, Is.EqualTo(used));
        executor.Read(OtherTester, [0x22, 0xF4, 0xB2]);
        Assert.That(world.Library.Connected.Baud, Is.EqualTo(used));

        // The limits do not move with the rate.
        Assert.Throws<InvalidOperationException>(() => executor.Read(Engine, [0x22, 0xF1, 0x90]));
        Assert.Throws<InvalidOperationException>(() => executor.Read(new EnhancedTarget("18DAB0E0", "18DAE0B0"), [0x22, 0x10, 0x00]));
        Assert.That(world.Library.Written, Has.Count.EqualTo(2));
    }

    [TestCase(0u)]
    [TestCase(100_000u)]
    [TestCase(1_000_000u)]
    public void AnyOtherBaudRateIsRefused(uint rate)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new EnhancedReadOptions(rate));
    }

    [TestCase("780", "788", "221000")]
    [TestCase("7DF", "7E7", "221000")]
    [TestCase("18DA53E0", "18DAE053", "221000")]
    [TestCase("18DAB0F1", "18DAF1B0", "221000")]
    [TestCase("7E0", "7E8", "22F802")]
    [TestCase("7E0", "7E8", "1003")]
    public void TheGuardRefusesExcludedModulesAndReads(string tx, string rx, string request)
    {
        Assert.That(EnhancedReadGuard.Refusal(new EnhancedTarget(tx, rx), Convert.FromHexString(request)), Is.Not.Null);
    }

    [Test]
    public void ALostInterfaceEndsTheReading()
    {
        using var world = new World(OpenScope.G4EnhancedRead);
        using EnhancedReadExecutor executor = Executor(world);
        world.Library.Fails["write"] = J2534Exception.DeviceNotConnected;

        Assert.Throws<IOException>(() => executor.Read(Engine, [0x22, 0x10, 0x00]));
        Assert.Throws<IOException>(() => executor.Read(Engine, [0x22, 0x10, 0x00]));
        world.AssertClosed();
    }
}
