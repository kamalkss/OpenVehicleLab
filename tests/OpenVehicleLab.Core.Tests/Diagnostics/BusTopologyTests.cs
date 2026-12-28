using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Topology;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class BusTopologyTests
{
    private static DiagnosticResponseEnvelope Reply(string? ecu, byte service, string hex, byte? pid = null) =>
        new(ecu, service, hex, ExpectedParameterId: pid,
            PayloadKind: hex.Length == 0 ? ObdRawPayloadKind.QueryTimeout : ObdRawPayloadKind.CompleteApplicationPayload);

    private static BusTopologyReport Build(string manufacturer, params DiagnosticResponseEnvelope[] replies) =>
        BusTopologyBuilder.Build(OfflineDiagnosticInvestigator.Investigate(
            new VehicleApplicabilityProfile("car", "1.0", manufacturer: manufacturer), null, replies));

    [Test]
    public void EveryModuleHeardIsListedWithWhatItDid()
    {
        BusTopologyReport map = Build(
            "Toyota",
            Reply("7E8", 0x01, "410C0BB8", 0x0C),
            Reply("7E8", 0x19, "5902FF01001309"),
            Reply("7B8", 0x21, "61010A"),
            Reply("758:2A", 0x22, "62200001"),
            Reply("7B8", 0x22, "7F2231"),
            Reply("7E9", 0x01, string.Empty, 0x0C));

        string listed = string.Join("; ", map.Modules.Select(static m =>
            $"{m.ModuleId} {string.Join('+', m.Protocols)} {m.PositiveReplies}/{m.NegativeReplies}/{m.TimeoutOrMissingCount} {m.DtcCount}"));

        Assert.Multiple(() =>
        {
            Assert.That(listed, Is.EqualTo("758:2A UDS 22 1/0/0 0; 7B8 KWP 21+UDS 22 1/1/0 0; 7E8 OBD+UDS 19 2/0/0 1; 7E9 OBD 0/0/1 0"));
            Assert.That(map.Modules.Single(static m => m.ModuleId == "758:2A").Role, Does.Contain("tyre"));
            Assert.That(map.Modules.Single(static m => m.ModuleId == "7B8").Role, Does.Contain("brakes"));
            Assert.That(map.Modules.Single(static m => m.ModuleId == "7E8").Role, Does.Contain("engine"));
        });
    }

    [Test]
    public void AMakersLabelIsNotGivenToAnotherMakersCar() =>
        Assert.That(Build("Honda", Reply("7B8", 0x21, "61010A")).Modules.Single().Role, Does.Not.Contain("brakes"));

    [Test]
    public void AModuleThatStopsAnsweringWhileOthersGoOnIsMarked()
    {
        DiagnosticResponseEnvelope engine = Reply("7E8", 0x01, "410D00", 0x0D);
        DiagnosticResponseEnvelope gearbox = Reply("7E9", 0x01, "410D00", 0x0D);

        BusTopologyReport dropped = Build("Toyota", engine, gearbox, engine, gearbox, engine, engine, engine);
        BusTopologyReport steady = Build("Toyota", engine, gearbox, engine, gearbox, engine);

        Assert.That(dropped.Modules.Single(static m => m.ModuleId == "7E9").IntermittentDropoutDetected, Is.True);
        Assert.That(dropped.Modules.Single(static m => m.ModuleId == "7E8").IntermittentDropoutDetected, Is.False);
        Assert.That(steady.Modules.Select(static m => m.IntermittentDropoutDetected), Has.All.False);
    }

    [TestCase((byte)0x22, "62F40500")]
    [TestCase((byte)0x21, "610100")]
    public void AnotherModuleAskedByItsOwnAddressIsNoSignOfADropout(byte service, string answer)
    {
        DiagnosticResponseEnvelope engine = Reply("7E8", service, answer);
        DiagnosticResponseEnvelope other = Reply("7E9", service, answer);

        BusTopologyReport map = Build("Toyota", engine, other, other, other);

        Assert.That(map.Modules.Select(static m => m.IntermittentDropoutDetected), Has.All.False);
    }

    [Test]
    public void TwoTimeoutsAfterAnswersAreADropoutAndACodeKeepsItsModulesName()
    {
        BusTopologyReport map = Build(
            "Toyota",
            Reply("758:2A", 0x22, "62200001"),
            Reply("758:2A", 0x22, string.Empty),
            Reply("758:2A", 0x22, string.Empty));

        Assert.That(map.Modules.Single().IntermittentDropoutDetected, Is.True);
        Assert.That(ShareSafeSummary.Module("758:2A"), Is.EqualTo("758:2A"));
    }
}
