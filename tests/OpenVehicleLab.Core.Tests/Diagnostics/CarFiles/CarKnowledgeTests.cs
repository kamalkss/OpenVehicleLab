using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Tests.Diagnostics.CarFiles;

/// <summary>The car files that are built into the program.</summary>
[TestFixture]
public sealed class CarKnowledgeTests
{
    [Test]
    public void EveryCarOfTheAppHasItsFilesAndNoOtherCarHas()
    {
        Assert.That(CarKnowledge.Cars.Select(static c => (c.Car!.Id, c.Car.Name)), Is.EqualTo(CarProfile.All.Select(static c => (c.Id, c.Name))));
        string[] folders = [.. Directory.GetDirectories(Path.Combine(TestPaths.FindRepositoryRoot(), "vehicle-profiles")).Select(static d => Path.GetFileName(d)!)];
        Assert.That(folders, Is.EquivalentTo(CarProfile.All.Select(static c => c.Id).Append(CarFileLoader.CommonCar)));
    }

    [Test]
    public void EverySensorTheAppCanReadHasANameAndAGroupAndNoOtherIsListed()
    {
        string[] readable = [.. Enumerable.Range(0, 256).Select(static i => ObdPidDecoder.SignalIdForPid((byte)i)).Where(static s => !s.StartsWith("obd.pid_0x", StringComparison.Ordinal)).Distinct()];
        Assert.That(readable.Where(static s => CarKnowledge.General.Sensor(s) is null), Is.Empty);

        string text = File.ReadAllText(Path.Combine(TestPaths.FindRepositoryRoot(), "vehicle-profiles", "common", "sensors.json"));
        IReadOnlyList<SensorInfo> listed = CarFileLoader.LoadSensors(text, CarFileLoader.CommonCar).Value!;
        // Item 0x67 carries two sensors; the second one has no item number of its own.
        Assert.That(listed.Select(static s => s.SignalId), Is.EquivalentTo(readable.Append("obd.coolant_temp_sensor2").Append("obd.maf_sensor_b")
            .Concat(ObdPidDecoder.FurtherSignalIds)));
        Assert.That(DiagnosticSensorCatalogBuilder.FormatSignalName("obd.coolant_temp"), Is.EqualTo(listed.Single(static s => s.SignalId == "obd.coolant_temp").Name));
    }

    [Test]
    public void EveryExplanationPointsToRealSensors() =>
        Assert.That(
            CarKnowledge.Cars.Append(CarKnowledge.General).SelectMany(static c => c.Faults).SelectMany(static f => f.RelatedSignals).Distinct().Where(static s => CarKnowledge.General.Sensor(s) is null),
            Is.Empty);

    [TestCase("car-lexus-is250-2011", "lexus-is250-2011")]
    [TestCase("car-honda-crv-2015", "honda-crv-2015")]
    [TestCase("bench-pretend-lexus-is250-2011", null)]
    [TestCase("car-unknown-car", null)]
    [TestCase("lexus-is250-2011", null)]
    [TestCase(null, null)]
    [TestCase("car-lexus-is250-2011-ble", "lexus-is250-2011")]
    [TestCase("car-lexus-is250-2011-bluetooth", "lexus-is250-2011")]
    [TestCase("car-lexus-is250-2011-usb", "lexus-is250-2011")]
    [TestCase("car-unknown-car-ble", null)]
    public void TheCarComesFromTheRecording(string? scenario, string? expected) =>
        Assert.That(CarKnowledge.FromScenario(scenario)?.Car!.Id, Is.EqualTo(expected));

    [Test]
    public void EveryWayOfReadingACarKeepsWhichCarItIs()
    {
        foreach (CarProfile car in CarProfile.All.Where(static c => !c.IsBlocked))
        {
            string[] read =
            [
                ElmConnectionProfile.CreateBluetoothAdapter(car).ScenarioId,
                ElmConnectionProfile.CreateBleAdapter(car).ScenarioId,
                ElmConnectionProfile.CreateUsbObdAdapter(car).ScenarioId,
                ElmConnectionProfile.CreateCarReader(car, CarReaderTarget.Car).ScenarioId,
            ];
            Assert.That(read.Select(static s => CarKnowledge.FromScenario(s)?.Car!.Id), Is.All.EqualTo(car.Id), car.Id);
        }
    }

    [TestCase("honda", "cr-v", 2015, "honda-crv-2015")]
    [TestCase("Honda", "Civic", 2008, "honda-civic-2008-uk")]
    [TestCase("Honda", "Civic", 2009, null)]
    [TestCase(null, null, null, null)]
    public void ACarIsFoundByMakeModelAndYear(string? make, string? model, int? year, string? expected) =>
        Assert.That(CarKnowledge.Match(make, model, year)?.Car!.Id, Is.EqualTo(expected));

    [Test]
    public void AFileNeverMakesACarVerifiedOrUnblocksIt()
    {
        Assert.That(CarKnowledge.Cars.Select(static c => c.ToProfile().IsVerified), Has.All.False);
        Assert.That(CarKnowledge.For(CarKnowledge.Cars[0].ToProfile()), Is.SameAs(CarKnowledge.Cars[0]));
        Assert.That(CarKnowledge.For(VehicleApplicabilityProfile.Unknown), Is.SameAs(CarKnowledge.General));
        Assert.That(CarProfile.HondaCivic.IsBlocked, Is.True);
        Assert.That(CarKnowledge.Cars.Single(static c => c.Car!.Id == CarProfile.HondaCivic.Id).ToProfile().DiagnosticProtocol, Is.Null);
    }

    [Test]
    public void ACarFallsBackToTheGeneralWordsAndNeverGuessesAMakersCode()
    {
        CarKnowledge lexus = CarKnowledge.Cars[0];
        Assert.That(lexus.Explain("P0171", DtcNamespace.SaeJ2012Standard), Is.EqualTo(DiagnosticKnowledgeBase.Explain("P0171", DtcNamespace.SaeJ2012Standard)));
        Assert.That(lexus.Sensor("obd.coolant_temp"), Is.SameAs(CarKnowledge.General.Sensor("obd.coolant_temp")));
        Assert.That(CarKnowledge.General.Explain("P1604", DtcNamespace.ManufacturerSpecific).Source, Is.Null);
    }
}
