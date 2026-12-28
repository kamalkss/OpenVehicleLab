using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>How a value is made, as the car files say it.</summary>
[TestFixture]
public sealed class DataOriginTests
{
    [TestCase("\"dataOrigin\": \"Guessed\",")]
    [TestCase("\"dataOrigin\": \"calculated\",")]
    [TestCase("\"dataOrigin\": \"2\",")]
    [TestCase("\"dataOrigin\": 2,")]
    public void AnOriginThatIsNotInTheListRefusesTheFile(string origin) =>
        Assert.That(Load(origin).Errors, Has.Some.Contains("dataOrigin"));

    [Test]
    public void AnOriginIsReadAndItsAbsenceIsUnknown()
    {
        Assert.That(Load("\"dataOrigin\": \"Commanded\",").Value![0].Origin, Is.EqualTo(DataOrigin.Commanded));
        Assert.That(Load(string.Empty).Value![0].Origin, Is.EqualTo(DataOrigin.Unknown));
    }

    [TestCase("obd.catalyst_temp_bank1_sensor1", DataOrigin.EstimatedModelled)]
    [TestCase("obd.catalyst_temp_bank2_sensor2", DataOrigin.EstimatedModelled)]
    [TestCase("obd.calculated_engine_load", DataOrigin.Calculated)]
    [TestCase("obd.absolute_load", DataOrigin.Calculated)]
    [TestCase("obd.long_term_fuel_trim_bank1", DataOrigin.LearnedAdaptation)]
    [TestCase("obd.long_term_fuel_trim_bank2", DataOrigin.LearnedAdaptation)]
    [TestCase("obd.commanded_evap_purge", DataOrigin.Commanded)]
    [TestCase("obd.commanded_air_fuel_equiv_ratio", DataOrigin.Commanded)]
    [TestCase("obd.commanded_throttle_actuator", DataOrigin.Commanded)]
    [TestCase("obd.control_module_voltage", DataOrigin.DirectPhysical)]
    [TestCase("obd.coolant_temp", DataOrigin.DirectPhysical)]
    [TestCase("obd.intake_air_temp", DataOrigin.DirectPhysical)]
    [TestCase("obd.maf_air_flow", DataOrigin.DirectPhysical)]
    [TestCase("obd.fuel_rail_gauge_pressure", DataOrigin.DirectPhysical)]
    [TestCase("obd.distance_since_codes_cleared", DataOrigin.Counter)]
    [TestCase("obd.engine_oil_temp", DataOrigin.Unknown)]
    public void TheGeneralFileSaysHowTheValueIsMade(string signalId, DataOrigin origin) =>
        Assert.That(CarKnowledge.General.Sensor(signalId)?.Origin, Is.EqualTo(origin));

    private static CarFileResult<IReadOnlyList<SensorInfo>> Load(string origin) => CarFileLoader.LoadSensors(
        $$"""
        { "formatVersion": "ovl.car-sensors.v1", "car": "common", "sources": [],
          "sensors": [ { "id": "obd.engine_speed", {{origin}} "name": "Engine speed", "group": "Engine" } ] }
        """,
        CarFileLoader.CommonCar);
}
