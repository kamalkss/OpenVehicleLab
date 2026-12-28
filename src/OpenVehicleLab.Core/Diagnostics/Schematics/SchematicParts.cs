using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>
/// The parts of the pictures and what belongs to each. The fault code ranges follow the grouping of the standard SAE J2012
/// powertrain codes. A maker's own code is shown with its module only.
/// </summary>
internal static class SchematicParts
{
    private static readonly string[] SensorIntegrity = ["U1", "U2", "U3", "U4"];

    /// <summary>Number of cylinders used when the recording and the car file do not say.</summary>
    public const int UnknownCylinders = 0;

    public static IEnumerable<SchematicPart> AirAndFuel(int cylinders, bool secondBank)
    {
        yield return new("air.maf", "Air flow", "Air flow meter", 0, 0, "airflow")
        {
            Signals = ["obd.maf_air_flow", "obd.maf_sensor_a", "obd.maf_sensor_b"],
            Rules = ["R11", .. SensorIntegrity], Codes = ["P0100-P0104"],
        };
        yield return new("air.map", "Manifold pressure", "MAP and barometer", 0, 1, "airflow")
        {
            Signals = ["obd.intake_manifold_abs_pressure", "obd.barometric_pressure"],
            Rules = ["R11", "R21", .. SensorIntegrity], Codes = ["P0105-P0109", "P2226-P2230"],
        };
        yield return new("air.iat", "Intake air temperature", "IAT", 0, 2, "airflow")
        {
            Signals = ["obd.intake_air_temp"], Rules = ["R4", .. SensorIntegrity], Codes = ["P0110-P0114"],
        };
        yield return new("air.throttle", "Throttle and pedal", "What is asked against what moves", 1, 1, "throttle-pedal")
        {
            Signals =
            [
                "obd.throttle_position", "obd.relative_throttle_position", "obd.commanded_throttle_actuator",
                "obd.accelerator_pedal_position_d", "obd.accelerator_pedal_position_e", "obd.relative_accelerator_pedal_position",
            ],
            Rules = ["R10"], Codes = ["P0120-P0124", "P0220-P0229", "P2100-P2119", "P2120-P2138"],
        };
        yield return new("air.rail", "High-pressure fuel rail", "Fuel pressure", 2, 1, "fuel-rail")
        {
            Signals = ["obd.fuel_rail_gauge_pressure", "obd.fuel_rail_absolute_pressure", "obd.fuel_rail_pressure_relative", "obd.fuel_pressure"],
            Codes = ["P0087-P0093", "P0190-P0194"],
        };
        yield return Trim(1, 3);
        if (secondBank)
        {
            yield return Trim(2, 4);
        }

        if (cylinders == UnknownCylinders)
        {
            yield return new("air.cylinders", "Cylinders", "Number not known from this recording", 2, 0, "misfire")
            {
                Monitors = [0xA1], Rules = ["R12", "R16"], Codes = ["P0300", "P0301-P0312", "P0201-P0212", "P0351-P0362"],
            };
            yield break;
        }

        // Six cylinders are drawn as a V6 only when the recording holds something of a second bank.
        bool vee = cylinders == 6 && secondBank;
        for (int cylinder = 1; cylinder <= cylinders; cylinder++)
        {
            // Two banks: odd numbers in the upper row, even numbers in the lower one. Else one row or two rows of four.
            (int column, int row) = vee
                ? (2 + ((cylinder - 1) / 2), (cylinder - 1) % 2 * 2)
                : (2 + ((cylinder - 1) % 4), (cylinder - 1) / 4 * 2);
            yield return Cylinder(cylinder, column, row);
        }
    }

    public static IEnumerable<SchematicPart> Exhaust(bool secondBank)
    {
        foreach (byte bank in secondBank ? new byte[] { 1, 2 } : [1])
        {
            int row = bank - 1;
            string b = bank.ToString(CultureInfo.InvariantCulture);
            yield return new($"exhaust.af{b}", $"Upstream sensor, bank {b}", "Air/fuel or oxygen sensor before the catalyst", 0, row, "air-fuel-sensors")
            {
                Signals = bank == 1 ? ["obd.commanded_air_fuel_equiv_ratio"] : [],
                SharedSignals = ["obd.commanded_air_fuel_equiv_ratio"],
                OxygenSensor = (bank, 1), Monitors = [(byte)(bank == 1 ? 0x01 : 0x05), (byte)(bank == 1 ? 0x41 : 0x45)],
                Rules = ["R13", "R15", "U1"],
                Codes = bank == 1 ? ["P0030-P0032", "P0130-P0135", "P2195-P2196"] : ["P0050-P0052", "P0150-P0155", "P2197-P2198"],
            };
            yield return new($"exhaust.cat{b}", $"Catalytic converter, bank {b}", "Self-test margin and temperature", 1, row, "catalyst")
            {
                Signals = [$"obd.catalyst_temp_bank{b}_sensor1", $"obd.catalyst_temp_bank{b}_sensor2"],
                Monitors = [(byte)(0x20 + bank)], Rules = ["R1", "R2", "R17"], Codes = [bank == 1 ? "P0420-P0424" : "P0430-P0434"],
            };
            yield return new($"exhaust.o2down{b}", $"Downstream sensor, bank {b}", "Oxygen sensor after the catalyst", 2, row, "air-fuel-sensors")
            {
                OxygenSensor = (bank, 2), Monitors = [(byte)(bank == 1 ? 0x02 : 0x06), (byte)(bank == 1 ? 0x42 : 0x46)],
                Rules = ["R13", "U1"],
                Codes = bank == 1 ? ["P0036-P0038", "P0136-P0141"] : ["P0056-P0058", "P0156-P0161"],
            };
        }
    }

    public static IEnumerable<SchematicPart> Cooling()
    {
        yield return new("cool.engine", "Engine coolant", "Temperature at the engine", 0, 0, "cooling")
        {
            Signals = ["obd.coolant_temp", "obd.coolant_temp_sensor1"], Rules = ["R4", "R5", "R20", .. SensorIntegrity], Codes = ["P0115-P0119"],
        };
        yield return new("cool.thermostat", "Thermostat", "Warm-up and two-sensor check", 1, 0, "cooling")
        {
            Signals = ["calc.coolant_warmup_rate"], Rules = ["R5", "R20"], Codes = ["P0125", "P0128"],
        };
        yield return new("cool.radiator", "Radiator outlet", "Second coolant sensor", 2, 0, "cooling")
        {
            Signals = ["obd.coolant_temp_sensor2"], Rules = ["R20"], Codes = ["P2181-P2186"],
        };
        yield return new("cool.ambient", "Outside air", "Ambient temperature", 2, 1, "cooling")
        {
            Signals = ["obd.ambient_air_temp"], Rules = [.. SensorIntegrity], Codes = ["P0070-P0074"],
        };
        yield return new("cool.iat", "Intake air", "Air temperature, to compare when cold", 1, 1, "cooling")
        {
            Signals = ["obd.intake_air_temp"], Rules = ["R4"],
        };
    }

    public static IEnumerable<SchematicPart> Power()
    {
        yield return new("bus.battery", "12 V battery", "Voltage measured by the adapter", 0, 0, "charging")
        {
            Signals = ["at.read_voltage"], Rules = ["R8"],
        };
        yield return new("bus.alternator", "Charging voltage", "Voltage at the engine computer", 1, 0, "charging")
        {
            Signals = ["obd.control_module_voltage"], Rules = ["R8"], Codes = ["P0560-P0563", "P0620-P0626"],
        };
    }

    private static SchematicPart Trim(int bank, int column) =>
        new($"air.trim{bank}", $"Fuel trim, bank {bank}", "Correction by the engine computer", column, 1, "fuel-trims")
        {
            Signals =
            [
                $"obd.short_term_fuel_trim_bank{bank}", $"obd.long_term_fuel_trim_bank{bank}",
                $"calc.total_fuel_trim_bank{bank}",
            ],
            Monitors = [(byte)(0x80 + bank)],
            Rules = ["R6", "R7"],
            Codes = bank == 1 ? ["P0171-P0172"] : ["P0174-P0175"],
        };

    private static SchematicPart Cylinder(int cylinder, int column, int row)
    {
        string n = cylinder.ToString(CultureInfo.InvariantCulture);
        byte monitor = (byte)(0xA1 + cylinder);
        return new($"air.cyl{n}", $"Cylinder {n}", "Misfires counted by the car", column, row, "misfire")
        {
            Signals = [$"obd.misfire_{monitor:X2}_0B", $"obd.misfire_{monitor:X2}_0C"],
            Monitors = [monitor],
            Rules = ["R12", "R16"],
            Codes =
            [
                "P0300", string.Create(CultureInfo.InvariantCulture, $"P03{cylinder:00}"),
                string.Create(CultureInfo.InvariantCulture, $"P02{cylinder:00}"),
                string.Create(CultureInfo.InvariantCulture, $"P03{cylinder + 50:00}"),
            ],
        };
    }
}
