using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Topology;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>The car of any make, and what may be said about its modules from the make group a person chose.</summary>
[TestFixture]
public sealed class GenericCarAndBrandTests
{
    [Test]
    public void TheGenericCarCanBeChosenButHasNoCarFilesAndNoReaderProfile()
    {
        Assert.That(CarProfile.Selectable, Is.EqualTo(CarProfile.All.Append(CarProfile.GenericObd)));
        Assert.That(CarProfile.All, Has.No.Member(CarProfile.GenericObd));
        Assert.That(CarProfile.GenericObd.IsBlocked && CarProfile.GenericObd.CanDetectProtocol, Is.True);
        Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateCarReader(CarProfile.GenericObd, CarReaderTarget.Car));
        Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateBluetoothAdapter(CarProfile.GenericObd));
    }

    [TestCase(CarBrandFamily.Generic, "car-generic-obd2-ble", null)]
    [TestCase(CarBrandFamily.Vag, "car-generic-obd2.vag-ble", "VAG group (chosen by you)")]
    [TestCase(CarBrandFamily.MazdaFordEu, "car-generic-obd2.mazdafordeu-ble", "Mazda / Ford Europe (chosen by you)")]
    public void TheChosenMakeGroupTravelsWithTheRecordingAsAChoiceAndNeverAsAFact(CarBrandFamily family, string scenario, string? maker)
    {
        ElmConnectionProfile profile = ElmConnectionProfile.CreateBleAdapter(CarProfile.GenericObd with { BrandFamily = family });
        VehicleApplicabilityProfile? car = CarBrandFamilies.ProfileFromScenario(profile.ScenarioId);

        Assert.That(profile.ScenarioId, Is.EqualTo(scenario));
        Assert.That((car!.ProfileId, car.Manufacturer, car.IsVerified), Is.EqualTo(("generic-obd2", maker, false)));
        Assert.That(CarKnowledge.FromScenario(scenario), Is.Null);
    }

    [TestCase("car-lexus-is250-2011-ble")]
    [TestCase("car-generic-obd2.nonsense-ble")]
    [TestCase("bench-pretend-generic-obd2")]
    [TestCase(null)]
    public void OnlyAGenericCarRecordingGivesAGenericProfile(string? scenario) =>
        Assert.That(CarBrandFamilies.ProfileFromScenario(scenario), Is.Null);

    [TestCase("5WK9 1234", "Continental/Siemens")]
    [TestCase("SIMOS18.1", "Continental/Siemens")]
    [TestCase("IAW 7GF", "Magneti Marelli")]
    [TestCase("89663-TEST", "Denso")]
    [TestCase("MYSTERY-5WK9", "Unknown")]
    public void TheSupplierComesFromTheStartOfWhatTheModuleSaysOrIsUnknown(string calibration, string supplier)
    {
        DiagnosticInvestigationReport report = Report(VehicleApplicabilityProfile.Unknown, ["7E8"], calibration);

        Assert.That(VehicleFingerprinter.Build(report).EcuSupplierFamily, Is.EqualTo(supplier));
    }

    [Test]
    public void AKLineCarIsNotCalledAnElevenBitOne() =>
        Assert.That(VehicleFingerprinter.Build(Report(VehicleApplicabilityProfile.Unknown, ["KLINE:10"])).CanIdWidth, Is.EqualTo("K-line"));

    [TestCase("VAG group (chosen by you)", "77D", "usually the brakes and stability control")]
    [TestCase("VAG group (chosen by you)", "77E", "usually the instrument cluster")]
    [TestCase("VAG group (chosen by you)", "77A", "usually the CAN gateway")]
    [TestCase("VAG group (chosen by you)", "77C", "usually the power steering")]
    [TestCase("VAG group (chosen by you)", "7B0", "usually the heating and air conditioning")]
    [TestCase("Mazda / Ford Europe (chosen by you)", "768", "usually the brakes and stability control")]
    [TestCase("Mazda / Ford Europe (chosen by you)", "728", "usually the instrument cluster")]
    [TestCase("Mazda / Ford Europe (chosen by you)", "72E", "usually the body control")]
    [TestCase("Mazda / Ford Europe (chosen by you)", "738", "usually the power steering")]
    [TestCase("Mazda / Ford Europe (chosen by you)", "73B", "usually the heating and air conditioning")]
    [TestCase("Toyota / Lexus (chosen by you)", "7B8", "usually the brakes and stability control")]
    [TestCase("Lexus", "758:2A", "usually the tyre pressures")]
    [TestCase("Honda / Acura (chosen by you)", "18DAF128", "usually the brakes and stability control")]
    [TestCase("Honda", "7E8", "usually the engine")]
    [TestCase("Toyota", "77D", "not known")]
    [TestCase("Honda", "768", "not known")]
    [TestCase(null, "77D", "not known")]
    public void AModuleIsNamedOnlyByTheChosenMakesOwnList(string? maker, string module, string role)
    {
        DiagnosticInvestigationReport report = Report(new("generic-obd2", "1.0", manufacturer: maker), [module]);

        Assert.That(BusTopologyBuilder.Build(report).Modules.Single().Role, Is.EqualTo(role));
    }

    private static DiagnosticInvestigationReport Report(VehicleApplicabilityProfile car, string[] modules, string? calibration = null) =>
        OfflineDiagnosticInvestigator.Investigate(
            car,
            null,
            [.. modules.Select(static m => new DiagnosticResponseEnvelope(m, 0x01, "410C0C80", ExpectedParameterId: 0x0C))]) with
        {
            CalibrationIds = calibration is null ? [] : [new ObdCalibrationId(modules[0], calibration)],
        };
}
