using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class UdsRecordPageTests
{
    private static CheckUpPage Page()
    {
        static DiagnosticResponseEnvelope Reply(string hex, byte sub) => new("7E8", 0x19, hex, ExpectedSubFunction: sub);
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            new VehicleApplicabilityProfile("synthetic-car", "1.0", manufacturer: "Synthetic", model: "Demo"),
            null,
            [
                Reply("5902FF0AA61309", 0x02),
                Reply("59060AA6130910007B0305", 0x06),
                Reply("59040AA61309" + "0101" + "10010C80", 0x04),
            ],
            vehicleDefinition: UdsRecordTests.Definition().Pack);
        return CheckUpBuilder.Build(report, "test", "Complete");
    }

    [Test]
    public void AFaultShowsItsFailureTypeDetailCodeAndCounters()
    {
        CheckUpItem fault = Page().Sections.Single(static s => s.Topic == CheckUpTopic.Faults).Items.Single();

        Assert.That(fault.Title, Does.StartWith("P0AA6-13"));
        Assert.That(
            string.Join("; ", fault.Rows.Select(static r => $"{r.Name}={r.Value}")),
            Is.EqualTo("Failure type=Circuit open; Detail code (INF)=123; Times it happened=3; Drives since it last happened=5"));
    }

    [Test]
    public void SavedValuesOfASnapshotAreShownWithoutRawBytes()
    {
        CheckUpItem saved = Page().Sections.Single(static s => s.Topic == CheckUpTopic.FreezeFrame).Items.Single();

        Assert.That(saved.Title, Is.EqualTo("Saved with P0AA6-13, record 1"));
        Assert.That(saved.Rows.Single().Value, Is.EqualTo("3200 rpm"));
    }

    [Test]
    public void WhatIsKnownAboutACodeIsFoundWithItsFailureType() =>
        Assert.That(
            CarKnowledge.General.Lookup("P0171-13", DtcNamespace.SaeJ2012Standard)?.Code,
            Is.EqualTo("P0171"));
}
