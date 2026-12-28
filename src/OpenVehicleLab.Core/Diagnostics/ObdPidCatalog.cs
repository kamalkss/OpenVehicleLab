using System.Collections.Frozen;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Curated, versioned catalog of independently verified SAE J1979 Services 01/02 parameter definitions.
/// Uses exact integer fixed-point math wherever representable and documents rounding explicitly where 1/255 cannot be exact decimal.
/// </summary>
public static class ObdPidCatalog
{
    public const string DefinitionVersion = "2.5";

    private static readonly FrozenDictionary<byte, ObdPidDefinition> Definitions =
        new ObdPidDefinition[]
        {
            new(0x04, "obd.calculated_engine_load", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 04", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x05, "obd.coolant_temp", DiagnosticEntityKind.PhysicalSensor, 1, "degC",
                "SAE J1979 PID 05", "A - 40", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 40L, 0)),

            new(0x06, "obd.short_term_fuel_trim_bank1", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 06", "(A - 128) * 100 / 128 = (A - 128) * 78125 * 10^-5", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)),

            new(0x07, "obd.long_term_fuel_trim_bank1", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 07", "(A - 128) * 100 / 128 = (A - 128) * 78125 * 10^-5", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)),

            new(0x08, "obd.short_term_fuel_trim_bank2", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 08", "(A - 128) * 100 / 128 = (A - 128) * 78125 * 10^-5", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)),

            new(0x09, "obd.long_term_fuel_trim_bank2", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 09", "(A - 128) * 100 / 128 = (A - 128) * 78125 * 10^-5", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)),

            new(0x0A, "obd.fuel_pressure", DiagnosticEntityKind.PhysicalSensor, 1, "kPa",
                "SAE J1979 PID 0A", "3 * A (gauge)", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] * 3L, 0)),

            new(0x0B, "obd.intake_manifold_abs_pressure", DiagnosticEntityKind.PhysicalSensor, 1, "kPa",
                "SAE J1979 PID 0B", "A (absolute)", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0], 0)),

            new(0x0C, "obd.engine_speed", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "rpm",
                "SAE J1979 PID 0C", "((A * 256) + B) / 4 = raw * 25 * 10^-2", IsExactFixedPoint: true,
                static d => new FixedPointValue((((d[0] * 256L) + d[1]) * 25L), -2)),

            new(0x0D, "obd.vehicle_speed", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "km/h",
                "SAE J1979 PID 0D", "A", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0], 0)),

            new(0x0E, "obd.timing_advance", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "deg",
                "SAE J1979 PID 0E", "(A / 2) - 64 = (A - 128) * 5 * 10^-1 BTDC", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 5L, -1)),

            new(0x0F, "obd.intake_air_temp", DiagnosticEntityKind.PhysicalSensor, 1, "degC",
                "SAE J1979 PID 0F", "A - 40", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 40L, 0)),

            new(0x10, "obd.maf_air_flow", DiagnosticEntityKind.PhysicalSensor, 2, "g/s",
                "SAE J1979 PID 10", "((A * 256) + B) * 10^-2", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], -2)),

            new(0x11, "obd.throttle_position", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 11", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x1F, "obd.engine_run_time", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "s",
                "SAE J1979 PID 1F", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),

            new(0x21, "obd.distance_with_mil_on", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "km",
                "SAE J1979 PID 21", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),

            new(0x22, "obd.fuel_rail_pressure_relative", DiagnosticEntityKind.PhysicalSensor, 2, "kPa",
                "SAE J1979 PID 22", "((A * 256) + B) * 0.079 = raw * 79 * 10^-3", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 79L, -3)),

            new(0x23, "obd.fuel_rail_gauge_pressure", DiagnosticEntityKind.PhysicalSensor, 2, "kPa",
                "SAE J1979 PID 23", "((A * 256) + B) * 10", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 10L, 0)),

            new(0x2E, "obd.commanded_evap_purge", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 2E", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x30, "obd.warmups_since_codes_cleared", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "count",
                "SAE J1979 PID 30", "A", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0], 0)),

            new(0x31, "obd.distance_since_codes_cleared", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "km",
                "SAE J1979 PID 31", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),

            new(0x33, "obd.barometric_pressure", DiagnosticEntityKind.PhysicalSensor, 1, "kPa",
                "SAE J1979 PID 33", "A (absolute)", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0], 0)),

            new(0x3C, "obd.catalyst_temp_bank1_sensor1", DiagnosticEntityKind.PhysicalSensor, 2, "degC",
                "SAE J1979 PID 3C", "(((A * 256) + B) / 10) - 40 = (raw - 400) * 10^-1", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) - 400L, -1)),

            new(0x3D, "obd.catalyst_temp_bank2_sensor1", DiagnosticEntityKind.PhysicalSensor, 2, "degC",
                "SAE J1979 PID 3D", "(((A * 256) + B) / 10) - 40 = (raw - 400) * 10^-1", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) - 400L, -1)),

            new(0x42, "obd.control_module_voltage", DiagnosticEntityKind.PhysicalSensor, 2, "V",
                "SAE J1979 PID 42", "((A * 256) + B) * 10^-3", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], -3)),

            new(0x44, "obd.commanded_air_fuel_equiv_ratio", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "lambda",
                "SAE J1979 PID 44", "((A * 256) + B) * 2 / 65536 rounded to 0.0001 (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((((d[0] * 256L) + d[1]) * 20_000L) + 32_768L) / 65_536L, -4)),

            new(0x45, "obd.relative_throttle_position", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 45", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x46, "obd.ambient_air_temp", DiagnosticEntityKind.PhysicalSensor, 1, "degC",
                "SAE J1979 PID 46", "A - 40", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 40L, 0)),

            new(0x47, "obd.absolute_throttle_position_b", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 47", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x49, "obd.accelerator_pedal_position_d", DiagnosticEntityKind.PhysicalSensor, 1, "%",
                "SAE J1979 PID 49", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x4A, "obd.accelerator_pedal_position_e", DiagnosticEntityKind.PhysicalSensor, 1, "%",
                "SAE J1979 PID 4A", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x4C, "obd.commanded_throttle_actuator", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 4C", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x4D, "obd.time_run_with_mil_on", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "min",
                "SAE J1979 PID 4D", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),

            new(0x4E, "obd.time_since_codes_cleared", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "min",
                "SAE J1979 PID 4E", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),

            new(0x5C, "obd.engine_oil_temp", DiagnosticEntityKind.PhysicalSensor, 1, "degC",
                "SAE J1979 PID 5C", "A - 40", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 40L, 0)),

            new(0x2F, "obd.fuel_tank_level", DiagnosticEntityKind.PhysicalSensor, 1, "%",
                "SAE J1979 PID 2F", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x32, "obd.evap_vapor_pressure", DiagnosticEntityKind.PhysicalSensor, 2, "Pa",
                "SAE J1979 PID 32", "((A * 256) + B) as a signed number / 4", IsExactFixedPoint: true,
                static d => new FixedPointValue((short)((d[0] << 8) | d[1]) * 25L, -2)),

            new(0x3E, "obd.catalyst_temp_bank1_sensor2", DiagnosticEntityKind.PhysicalSensor, 2, "degC",
                "SAE J1979 PID 3E", "(((A * 256) + B) / 10) - 40 = (raw - 400) * 10^-1", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) - 400L, -1)),

            new(0x3F, "obd.catalyst_temp_bank2_sensor2", DiagnosticEntityKind.PhysicalSensor, 2, "degC",
                "SAE J1979 PID 3F", "(((A * 256) + B) / 10) - 40 = (raw - 400) * 10^-1", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) - 400L, -1)),

            new(0x43, "obd.absolute_load", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "%",
                "SAE J1979 PID 43", "((A * 256) + B) * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((((d[0] * 256L) + d[1]) * 10_000L) + 127L) / 255L, -2)),

            new(0x48, "obd.absolute_throttle_position_c", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 48", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x4B, "obd.accelerator_pedal_position_f", DiagnosticEntityKind.PhysicalSensor, 1, "%",
                "SAE J1979 PID 4B", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x5E, "obd.engine_fuel_rate", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "L/h",
                "SAE J1979 PID 5E", "((A * 256) + B) / 20", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 5L, -2)),

            new(0x53, "obd.evap_absolute_vapor_pressure", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "kPa",
                "SAE J1979 PID 53", "((A * 256) + B) / 200", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 5L, -3)),

            new(0x55, "obd.short_term_secondary_o2_trim_bank1", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 55", "(A - 128) * 100 / 128; a second byte, for banks 3 and 4, is not decoded", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)) { OtherByteLength = 2 },

            new(0x56, "obd.long_term_secondary_o2_trim_bank1", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 56", "(A - 128) * 100 / 128; a second byte, for banks 3 and 4, is not decoded", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)) { OtherByteLength = 2 },

            new(0x57, "obd.short_term_secondary_o2_trim_bank2", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 57", "(A - 128) * 100 / 128; a second byte, for banks 3 and 4, is not decoded", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)) { OtherByteLength = 2 },

            new(0x58, "obd.long_term_secondary_o2_trim_bank2", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 58", "(A - 128) * 100 / 128; a second byte, for banks 3 and 4, is not decoded", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)) { OtherByteLength = 2 },

            new(0x5A, "obd.relative_accelerator_pedal_position", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 5A", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x5B, "obd.hybrid_battery_remaining_life", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 5B", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            // A says which of the two sensors follow. The second sensor is added beside this one by the decoder.
            new(0x67, "obd.coolant_temp_sensor1", DiagnosticEntityKind.PhysicalSensor, 3, "degC",
                "SAE J1979 PID 67", "B - 40, when bit 0 of A is set", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[1] - 40L, 0)) { IsPresent = static d => (d[0] & 0x01) != 0 },

            new(0xA6, "obd.odometer", DiagnosticEntityKind.EcuCalculatedMeasurement, 4, "km",
                "SAE J1979 PID A6", "(A * 2^24 + B * 2^16 + C * 256 + D) / 10", IsExactFixedPoint: true,
                static d => new FixedPointValue(((long)d[0] << 24) | ((long)d[1] << 16) | ((long)d[2] << 8) | d[3], -1)),

            new(0x5D, "obd.fuel_injection_timing", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "deg",
                "SAE J1979 PID 5D", "((A * 256) + B) / 128 - 210", IsExactFixedPoint: true,
                static d => new FixedPointValue((((d[0] * 256L) + d[1]) * 78_125L) - 2_100_000_000L, -7)),

            new(0x61, "obd.demanded_engine_torque", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 61", "A - 125", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 125L, 0)),

            new(0x62, "obd.actual_engine_torque", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 62", "A - 125", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 125L, 0)),

            new(0x63, "obd.engine_reference_torque", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "Nm",
                "SAE J1979 PID 63", "(A * 256) + B", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] * 256L) + d[1], 0)),
            new(0x2C, "obd.commanded_egr", DiagnosticEntityKind.ActuatorFeedback, 1, "%",
                "SAE J1979 PID 2C", "A * 100 / 255 rounded to 0.01% (half-up integer)", IsExactFixedPoint: false,
                static d => new FixedPointValue(((d[0] * 10_000L) + 127L) / 255L, -2)),

            new(0x2D, "obd.egr_error", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 2D", "(A - 128) * 100 / 128", IsExactFixedPoint: true,
                static d => new FixedPointValue((d[0] - 128L) * 78_125L, -5)),

            new(0x59, "obd.fuel_rail_absolute_pressure", DiagnosticEntityKind.PhysicalSensor, 2, "kPa",
                "SAE J1979 PID 59", "((A * 256) + B) * 10", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 10L, 0)),

            // A says which of the two sensors follow, as in 0x67.
            new(0x66, "obd.maf_sensor_a", DiagnosticEntityKind.PhysicalSensor, 5, "g/s",
                "SAE J1979 PID 66", "((B * 256) + C) / 32, when bit 0 of A is set", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[1] * 256L) + d[2]) * 3_125L, -5)) { IsPresent = static d => (d[0] & 0x01) != 0 },

            // A says which of the four sensors follow. The other three are added beside this one by the decoder.
            new(0x78, "obd.egt_bank1_sensor1", DiagnosticEntityKind.PhysicalSensor, 9, "degC",
                "SAE J1979 PID 78", "((B * 256) + C) / 10 - 40, when bit 0 of A is set", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[1] * 256L) + d[2]) - 400L, -1)) { IsPresent = static d => (d[0] & 0x01) != 0 },

            // A says which of the four sensors follow. The other three are added beside this one by the decoder.
            new(0x79, "obd.egt_bank2_sensor1", DiagnosticEntityKind.PhysicalSensor, 9, "degC",
                "SAE J1979 PID 79", "((B * 256) + C) / 10 - 40, when bit 0 of A is set", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[1] * 256L) + d[2]) - 400L, -1)) { IsPresent = static d => (d[0] & 0x01) != 0 },

            // A says which of the four sensors follow. The other three are added beside this one by the decoder.
            new(0x7C, "obd.dpf_temp_bank1_inlet", DiagnosticEntityKind.PhysicalSensor, 9, "degC",
                "SAE J1979 PID 7C", "((B * 256) + C) / 10 - 40, when bit 0 of A is set", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[1] * 256L) + d[2]) - 400L, -1)) { IsPresent = static d => (d[0] & 0x01) != 0 },

            new(0x8E, "obd.engine_friction_percent_torque", DiagnosticEntityKind.EcuCalculatedMeasurement, 1, "%",
                "SAE J1979 PID 8E", "A - 125", IsExactFixedPoint: true,
                static d => new FixedPointValue(d[0] - 125L, 0)),

            new(0x9D, "obd.engine_fuel_rate_multi", DiagnosticEntityKind.EcuCalculatedMeasurement, 4, "g/s",
                "SAE J1979 PID 9D", "((A * 256) + B) * 0.02; the vehicle fuel rate in C and D is not decoded", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 2L, -2)),

            new(0x9E, "obd.engine_exhaust_flow_rate", DiagnosticEntityKind.EcuCalculatedMeasurement, 2, "kg/h",
                "SAE J1979 PID 9E", "((A * 256) + B) * 0.2", IsExactFixedPoint: true,
                static d => new FixedPointValue(((d[0] * 256L) + d[1]) * 2L, -1)),

        }.ToFrozenDictionary(static d => d.ParameterId);

    public static IReadOnlyCollection<ObdPidDefinition> All => Definitions.Values;

    public static bool TryGet(byte pid, out ObdPidDefinition? definition) =>
        Definitions.TryGetValue(pid, out definition);
}
