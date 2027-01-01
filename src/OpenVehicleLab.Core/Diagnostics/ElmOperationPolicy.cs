using System.Collections.Frozen;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Strict closed allowlist of read-only ELM/STN adapter setup and standardized OBD-II requests.
/// Explicitly rejects Mode 04 clear DTCs, Mode 08, every Mode 09 request except the module identity parts (never the VIN), arbitrary AT/ST strings,
/// and arbitrary UDS services.
/// </summary>
public static class ElmOperationPolicy
{
    public static ElmApprovedOperation AtReset { get; } = new("at.reset", "ATZ", "Adapter Reset", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtEchoOff { get; } = new("at.echo_off", "ATE0", "Disable Command Echo", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtLinefeedsOff { get; } = new("at.linefeeds_off", "ATL0", "Disable Linefeeds", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtSpacesOn { get; } = new("at.spaces_on", "ATS1", "Enable Byte Spaces", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtHeadersOn { get; } = new("at.headers_on", "ATH1", "Enable CAN Headers", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtAutoProtocol { get; } = new("at.auto_protocol", "ATSP0", "Auto Protocol Search", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtProtocolCan11 { get; } = new("at.protocol_can11_500", "ATSP6", "CAN 500 kbit/s, 11-bit", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtProtocolCan29 { get; } = new("at.protocol_can29_500", "ATSP7", "CAN 500 kbit/s, 29-bit", null, null, null, isAdapterConfig: true);

    // ADR 0007: explicit settings for a commercial adapter only. The adapter's own search (ATSP0) stays forbidden.
    public static ElmApprovedOperation AtProtocolCan11At250 { get; } = new("at.protocol_can11_250", "ATSP8", "CAN 250 kbit/s, 11-bit", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtProtocolCan29At250 { get; } = new("at.protocol_can29_250", "ATSP9", "CAN 250 kbit/s, 29-bit", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtProtocolKwpFast { get; } = new("at.protocol_kwp_fast", "ATSP5", "K-line, ISO 14230-4 fast wake-up", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtProtocolIso9141 { get; } = new("at.protocol_iso9141", "ATSP3", "K-line, ISO 9141-2", null, null, null, isAdapterConfig: true);

    /// <summary>Settings our own reader does not know and is never sent.</summary>
    public static bool IsCommercialAdapterOnly(ElmApprovedOperation operation) =>
        operation == AtProtocolCan11At250 || operation == AtProtocolCan29At250 || operation == AtProtocolKwpFast || operation == AtProtocolIso9141;
    public static ElmApprovedOperation ReaderStatus { get; } = new("reader.status", "OVLS", "Car reader status", null, null, null, isAdapterConfig: true);

    // CAR-27: our reader only passes on what it receives anyway. Neither command sends anything on the car's network.
    public static ElmApprovedOperation ReaderBroadcastsOn { get; } = new("reader.broadcasts_on", "OVLB 1", "Pass on received frames", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation ReaderBroadcastsOff { get; } = new("reader.broadcasts_off", "OVLB 0", "Stop passing on frames", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtDescribeProtocolNumber { get; } = new("at.protocol_num", "ATDPN", "Describe Protocol Number", null, null, null, isAdapterConfig: true);

    // CAR-44: asked of the adapter only, never passed to the car. Allowed only on the adapter-check link.
    public static ElmApprovedOperation AtIdentify { get; } = new("at.identify", "ATI", "Adapter Identity", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtReadVoltage { get; } = new("at.read_voltage", "ATRV", "Voltage At The Adapter", null, null, null, isAdapterConfig: true);
    public static ElmApprovedOperation AtAdaptiveTiming { get; } = new("at.adaptive_timing", "ATAT1", "Automatic Timing", null, null, null, isAdapterConfig: true);

    public static ElmApprovedOperation StIdentify { get; } = new("st.identify", "STI", "Adapter Chip Identity", null, null, null, isAdapterConfig: true);

    /// <summary>
    /// Allowed while checking an adapter, never on a link that reads a car; except that a commercial adapter's link may
    /// also ask <see cref="AtReadVoltage"/> (ADR 0004 point 16). Our own reader knows none of them.
    /// </summary>
    public static bool IsAdapterCheckOnly(ElmApprovedOperation operation) =>
        operation == AtIdentify || operation == AtReadVoltage || operation == AtAdaptiveTiming || operation == StIdentify;

    /// <summary>Known only to our own reader's firmware, never sent to a commercial adapter.</summary>
    public static bool IsOwnReaderOnly(ElmApprovedOperation operation) =>
        operation == ReaderStatus || operation == ReaderBroadcastsOn || operation == ReaderBroadcastsOff;

    public static ImmutableArray<ElmApprovedOperation> InitializationSequence { get; } =
    [
        AtReset,
        AtEchoOff,
        AtLinefeedsOff,
        AtSpacesOn,
        AtHeadersOn,
        AtAutoProtocol,
        AtDescribeProtocolNumber,
    ];

    public static ElmApprovedOperation Discovery0100 { get; } = new("obd.disc.0100", "0100", "Supported PIDs [01-20]", 0x01, 0x00, null, isAdapterConfig: false);
    public static ElmApprovedOperation Discovery0120 { get; } = new("obd.disc.0120", "0120", "Supported PIDs [21-40]", 0x01, 0x20, null, isAdapterConfig: false);
    public static ElmApprovedOperation Discovery0140 { get; } = new("obd.disc.0140", "0140", "Supported PIDs [41-60]", 0x01, 0x40, null, isAdapterConfig: false);
    public static ElmApprovedOperation Discovery0200 { get; } = new("obd.disc.0200", "020000", "Freeze-Frame Supported PIDs [01-20]", 0x02, 0x00, 0x00, isAdapterConfig: false);

    public static ImmutableArray<ElmApprovedOperation> DiscoveryOperations { get; } =
    [
        Discovery0100,
        Discovery0120,
        Discovery0140,
    ];

    public static ElmApprovedOperation ReadStoredDtcs { get; } = new("obd.dtc.stored", "03", "Read Stored DTCs (Service 03)", 0x03, null, null, isAdapterConfig: false);
    public static ElmApprovedOperation ReadPendingDtcs { get; } = new("obd.dtc.pending", "07", "Read Pending DTCs (Service 07)", 0x07, null, null, isAdapterConfig: false);
    public static ElmApprovedOperation ReadPermanentDtcs { get; } = new("obd.dtc.permanent", "0A", "Read Permanent DTCs (Service 0A)", 0x0A, null, null, isAdapterConfig: false);

    public static ElmApprovedOperation FreezeFrameDtc { get; } = new("obd.ff.02", "020200", "Freeze-Frame Trigger DTC (FF#0)", 0x02, 0x02, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrameCoolantTemp { get; } = new("obd.ff.05", "020500", "Freeze-Frame Coolant Temp (FF#0)", 0x02, 0x05, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrameEngineSpeed { get; } = new("obd.ff.0c", "020C00", "Freeze-Frame Engine RPM (FF#0)", 0x02, 0x0C, 0x00, isAdapterConfig: false);

    public static ElmApprovedOperation FreezeFrame04 { get; } = new("obd.ff.04", "020400", "Freeze-Frame Load (FF#0)", 0x02, 0x04, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame06 { get; } = new("obd.ff.06", "020600", "Freeze-Frame Short Trim B1 (FF#0)", 0x02, 0x06, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame07 { get; } = new("obd.ff.07", "020700", "Freeze-Frame Long Trim B1 (FF#0)", 0x02, 0x07, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame0B { get; } = new("obd.ff.0B", "020B00", "Freeze-Frame Intake Pressure (FF#0)", 0x02, 0x0B, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame0D { get; } = new("obd.ff.0D", "020D00", "Freeze-Frame Vehicle Speed (FF#0)", 0x02, 0x0D, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame0F { get; } = new("obd.ff.0F", "020F00", "Freeze-Frame Intake Air Temp (FF#0)", 0x02, 0x0F, 0x00, isAdapterConfig: false);
    public static ElmApprovedOperation FreezeFrame11 { get; } = new("obd.ff.11", "021100", "Freeze-Frame Throttle (FF#0)", 0x02, 0x11, 0x00, isAdapterConfig: false);

    /// <summary>More stored-picture values, asked only when the car says it kept them.</summary>
    public static ImmutableArray<ElmApprovedOperation> FreezeFrameExtras { get; } =
    [
        FreezeFrame04, FreezeFrame06, FreezeFrame07, FreezeFrame0B, FreezeFrame0D, FreezeFrame0F, FreezeFrame11,
    ];

    public static ElmApprovedOperation CalibrationId { get; } = new("obd.info.04", "0904", "Calibration Identifiers (Service 09, part 04 only)", 0x09, 0x04, null, isAdapterConfig: false);
    public static ElmApprovedOperation CalibrationVerificationNumber { get; } = new("obd.info.06", "0906", "Calibration Check Numbers (Service 09, part 06)", 0x09, 0x06, null, isAdapterConfig: false);
    public static ElmApprovedOperation EcuName { get; } = new("obd.info.0A", "090A", "Module Name (Service 09, part 0A)", 0x09, 0x0A, null, isAdapterConfig: false);

    public static ElmApprovedOperation SupportedMonitors { get; } = new("obd.mon.A0", "06A0", "Supported Monitor Results A1-C0", 0x06, 0xA0, null, isAdapterConfig: false);

    /// <summary>Misfire results: A1 is the whole engine, A2 to A7 are cylinders 1 to 6.</summary>
    public static ImmutableArray<ElmApprovedOperation> MisfireMonitors { get; } =
    [
        new("obd.mon.A1", "06A1", "Misfire Monitor, All Cylinders", 0x06, 0xA1, null, false),
        new("obd.mon.A2", "06A2", "Misfire Counts, Cylinder 1", 0x06, 0xA2, null, false),
        new("obd.mon.A3", "06A3", "Misfire Counts, Cylinder 2", 0x06, 0xA3, null, false),
        new("obd.mon.A4", "06A4", "Misfire Counts, Cylinder 3", 0x06, 0xA4, null, false),
        new("obd.mon.A5", "06A5", "Misfire Counts, Cylinder 4", 0x06, 0xA5, null, false),
        new("obd.mon.A6", "06A6", "Misfire Counts, Cylinder 5", 0x06, 0xA6, null, false),
        new("obd.mon.A7", "06A7", "Misfire Counts, Cylinder 6", 0x06, 0xA7, null, false),
    ];

    public static ImmutableArray<ElmApprovedOperation> PolledMeasurementOperations { get; } =
    [
        new("obd.monitor_status", "0101", "MIL & Readiness Status (PID 01)", 0x01, 0x01, null, false),
        new("obd.fuel_system_status", "0103", "Fuel System Status (PID 03)", 0x01, 0x03, null, false),
        new("obd.calculated_engine_load", "0104", "Calculated Engine Load (PID 04)", 0x01, 0x04, null, false),
        new("obd.coolant_temp", "0105", "Engine Coolant Temp (PID 05)", 0x01, 0x05, null, false),
        new("obd.short_term_fuel_trim_bank1", "0106", "Short Term Fuel Trim B1 (PID 06)", 0x01, 0x06, null, false),
        new("obd.long_term_fuel_trim_bank1", "0107", "Long Term Fuel Trim B1 (PID 07)", 0x01, 0x07, null, false),
        new("obd.short_term_fuel_trim_bank2", "0108", "Short Term Fuel Trim B2 (PID 08)", 0x01, 0x08, null, false),
        new("obd.long_term_fuel_trim_bank2", "0109", "Long Term Fuel Trim B2 (PID 09)", 0x01, 0x09, null, false),
        new("obd.fuel_pressure", "010A", "Fuel Pressure Gauge (PID 0A)", 0x01, 0x0A, null, false),
        new("obd.intake_manifold_abs_pressure", "010B", "Intake Manifold MAP (PID 0B)", 0x01, 0x0B, null, false),
        new("obd.engine_speed", "010C", "Engine Speed RPM (PID 0C)", 0x01, 0x0C, null, false),
        new("obd.vehicle_speed", "010D", "Vehicle Speed (PID 0D)", 0x01, 0x0D, null, false),
        new("obd.timing_advance", "010E", "Timing Advance (PID 0E)", 0x01, 0x0E, null, false),
        new("obd.intake_air_temp", "010F", "Intake Air Temp (PID 0F)", 0x01, 0x0F, null, false),
        new("obd.maf_air_flow", "0110", "MAF Air Flow (PID 10)", 0x01, 0x10, null, false),
        new("obd.throttle_position", "0111", "Throttle Position (PID 11)", 0x01, 0x11, null, false),
        new("obd.engine_run_time", "011F", "Engine Run Time (PID 1F)", 0x01, 0x1F, null, false),
        new("obd.fuel_rail_gauge_pressure", "0123", "Fuel Rail Gauge Pressure (PID 23)", 0x01, 0x23, null, false),
        new("obd.control_module_voltage", "0142", "Control Module Voltage (PID 42)", 0x01, 0x42, null, false),
        new("obd.ambient_air_temp", "0146", "Ambient Air Temp (PID 46)", 0x01, 0x46, null, false),
        new("obd.engine_oil_temp", "015C", "Engine Oil Temp (PID 5C)", 0x01, 0x5C, null, false),
        new("obd.hybrid_battery_remaining_life", "015B", "Hybrid Battery Remaining Life (PID 5B)", 0x01, 0x5B, null, false),
        new("obd.coolant_temp_sensor1", "0167", "Coolant Temp Sensors 1 and 2 (PID 67)", 0x01, 0x67, null, false),
        new("obd.distance_with_mil_on", "0121", "Distance With Warning Lamp On (PID 21)", 0x01, 0x21, null, false),
        new("obd.fuel_rail_pressure_relative", "0122", "Fuel Rail Pressure (Relative) (PID 22)", 0x01, 0x22, null, false),
        new("obd.commanded_evap_purge", "012E", "Commanded EVAP Purge (PID 2E)", 0x01, 0x2E, null, false),
        new("obd.fuel_tank_level", "012F", "Fuel Tank Level (PID 2F)", 0x01, 0x2F, null, false),
        new("obd.warmups_since_codes_cleared", "0130", "Warm-ups Since Clearing (PID 30)", 0x01, 0x30, null, false),
        new("obd.distance_since_codes_cleared", "0131", "Distance Since Clearing (PID 31)", 0x01, 0x31, null, false),
        new("obd.evap_vapor_pressure", "0132", "EVAP Vapour Pressure (PID 32)", 0x01, 0x32, null, false),
        new("obd.barometric_pressure", "0133", "Barometric Pressure (PID 33)", 0x01, 0x33, null, false),
        new("obd.catalyst_temp_bank1_sensor1", "013C", "Catalyst Temp B1S1 (PID 3C)", 0x01, 0x3C, null, false),
        new("obd.catalyst_temp_bank2_sensor1", "013D", "Catalyst Temp B2S1 (PID 3D)", 0x01, 0x3D, null, false),
        new("obd.catalyst_temp_bank1_sensor2", "013E", "Catalyst Temp B1S2 (PID 3E)", 0x01, 0x3E, null, false),
        new("obd.catalyst_temp_bank2_sensor2", "013F", "Catalyst Temp B2S2 (PID 3F)", 0x01, 0x3F, null, false),
        new("obd.absolute_load", "0143", "Absolute Load (PID 43)", 0x01, 0x43, null, false),
        new("obd.commanded_air_fuel_equiv_ratio", "0144", "Commanded Air-Fuel Ratio (PID 44)", 0x01, 0x44, null, false),
        new("obd.relative_throttle_position", "0145", "Relative Throttle (PID 45)", 0x01, 0x45, null, false),
        new("obd.absolute_throttle_position_b", "0147", "Throttle Position B (PID 47)", 0x01, 0x47, null, false),
        new("obd.absolute_throttle_position_c", "0148", "Throttle Position C (PID 48)", 0x01, 0x48, null, false),
        new("obd.accelerator_pedal_position_d", "0149", "Accelerator Pedal D (PID 49)", 0x01, 0x49, null, false),
        new("obd.accelerator_pedal_position_e", "014A", "Accelerator Pedal E (PID 4A)", 0x01, 0x4A, null, false),
        new("obd.accelerator_pedal_position_f", "014B", "Accelerator Pedal F (PID 4B)", 0x01, 0x4B, null, false),
        new("obd.commanded_throttle_actuator", "014C", "Commanded Throttle (PID 4C)", 0x01, 0x4C, null, false),
        new("obd.time_run_with_mil_on", "014D", "Run Time With Warning Lamp On (PID 4D)", 0x01, 0x4D, null, false),
        new("obd.time_since_codes_cleared", "014E", "Time Since Clearing (PID 4E)", 0x01, 0x4E, null, false),
        new("obd.engine_fuel_rate", "015E", "Engine Fuel Rate (PID 5E)", 0x01, 0x5E, null, false),
        new("obd.o2_sensor_0x14", "0114", "Oxygen Sensor 1 (PID 14)", 0x01, 0x14, null, false),
        new("obd.o2_sensor_0x15", "0115", "Oxygen Sensor 2 (PID 15)", 0x01, 0x15, null, false),
        new("obd.o2_sensor_0x16", "0116", "Oxygen Sensor 3 (PID 16)", 0x01, 0x16, null, false),
        new("obd.o2_sensor_0x17", "0117", "Oxygen Sensor 4 (PID 17)", 0x01, 0x17, null, false),
        new("obd.o2_sensor_0x18", "0118", "Oxygen Sensor 5 (PID 18)", 0x01, 0x18, null, false),
        new("obd.o2_sensor_0x19", "0119", "Oxygen Sensor 6 (PID 19)", 0x01, 0x19, null, false),
        new("obd.o2_sensor_0x1A", "011A", "Oxygen Sensor 7 (PID 1A)", 0x01, 0x1A, null, false),
        new("obd.o2_sensor_0x1B", "011B", "Oxygen Sensor 8 (PID 1B)", 0x01, 0x1B, null, false),
        new("obd.o2_sensor_0x24", "0124", "Oxygen Sensor 1 (PID 24)", 0x01, 0x24, null, false),
        new("obd.o2_sensor_0x25", "0125", "Oxygen Sensor 2 (PID 25)", 0x01, 0x25, null, false),
        new("obd.o2_sensor_0x26", "0126", "Oxygen Sensor 3 (PID 26)", 0x01, 0x26, null, false),
        new("obd.o2_sensor_0x27", "0127", "Oxygen Sensor 4 (PID 27)", 0x01, 0x27, null, false),
        new("obd.o2_sensor_0x28", "0128", "Oxygen Sensor 5 (PID 28)", 0x01, 0x28, null, false),
        new("obd.o2_sensor_0x29", "0129", "Oxygen Sensor 6 (PID 29)", 0x01, 0x29, null, false),
        new("obd.o2_sensor_0x2A", "012A", "Oxygen Sensor 7 (PID 2A)", 0x01, 0x2A, null, false),
        new("obd.o2_sensor_0x2B", "012B", "Oxygen Sensor 8 (PID 2B)", 0x01, 0x2B, null, false),
        new("obd.o2_sensor_0x34", "0134", "Oxygen Sensor 1 (PID 34)", 0x01, 0x34, null, false),
        new("obd.o2_sensor_0x35", "0135", "Oxygen Sensor 2 (PID 35)", 0x01, 0x35, null, false),
        new("obd.o2_sensor_0x36", "0136", "Oxygen Sensor 3 (PID 36)", 0x01, 0x36, null, false),
        new("obd.o2_sensor_0x37", "0137", "Oxygen Sensor 4 (PID 37)", 0x01, 0x37, null, false),
        new("obd.o2_sensor_0x38", "0138", "Oxygen Sensor 5 (PID 38)", 0x01, 0x38, null, false),
        new("obd.o2_sensor_0x39", "0139", "Oxygen Sensor 6 (PID 39)", 0x01, 0x39, null, false),
        new("obd.o2_sensor_0x3A", "013A", "Oxygen Sensor 7 (PID 3A)", 0x01, 0x3A, null, false),
        new("obd.o2_sensor_0x3B", "013B", "Oxygen Sensor 8 (PID 3B)", 0x01, 0x3B, null, false),
    ];

    /// <summary>
    /// Every other standard read in services 01, 02, 06 and the parts of 09 that do not identify the vehicle.
    /// The recording asks one of these only after the car has listed it as supported, and only once per connection.
    /// </summary>
    public static ImmutableArray<ElmApprovedOperation> ExtendedReads { get; } = BuildExtended();

    private static readonly FrozenDictionary<(byte, byte), ElmApprovedOperation> ExtendedByParameter =
        ExtendedReads.ToFrozenDictionary(static o => (o.ExpectedService!.Value, o.ExpectedParameterId!.Value));

    public static bool TryGetExtendedRead(byte service, byte parameter, out ElmApprovedOperation? operation) =>
        ExtendedByParameter.TryGetValue((service, parameter), out operation);

    public static ImmutableArray<ElmApprovedOperation> AllAllowedOperations { get; } = BuildAll();

    private static readonly FrozenSet<ElmApprovedOperation> ApprovedSet =
        FrozenSet.ToFrozenSet(AllAllowedOperations);

    private static readonly FrozenDictionary<string, ElmApprovedOperation> ByCommand =
        AllAllowedOperations.ToFrozenDictionary(static o => WithoutSpaces(o.WireCommand), StringComparer.OrdinalIgnoreCase);

    public static bool IsApproved(ElmApprovedOperation? operation) =>
        operation is not null && (ApprovedSet.Contains(operation) || IsBatch(operation));

    private const string BatchOperationId = "obd.batch";

    /// <summary>Several current values in one request (ADR 0004 point 15): commercial CAN adapters only.</summary>
    public static bool IsBatch(ElmApprovedOperation operation) =>
        operation is { OperationId: BatchOperationId, ExpectedService: 0x01, ExpectedParameterId: null, IsAdapterConfig: false }
        && IsBatchForm(operation.WireCommand);

    /// <summary>"01" and 2 to 6 different polled values of known length, in upper case with nothing between them.</summary>
    public static bool IsBatchForm(string? commandText)
    {
        if (commandText is not { Length: >= 6 and <= 2 + (2 * ObdMultiPid.MaxParameters) }
            || commandText.Length % 2 != 0 || !commandText.StartsWith("01", StringComparison.Ordinal))
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int at = 2; at < commandText.Length; at += 2)
        {
            string parameter = commandText.Substring(at, 2);
            if (!seen.Add(parameter) || !BatchableParameters.Contains(parameter))
            {
                return false;
            }
        }

        return true;
    }

    public static ElmApprovedOperation? TryCreateBatch(IReadOnlyList<byte> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        string command = "01" + string.Concat(parameters.Select(static p => p.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
        return IsBatchForm(command)
            ? new ElmApprovedOperation(BatchOperationId, command, $"{parameters.Count} values at once", 0x01, null, null, isAdapterConfig: false)
            : null;
    }

    private static readonly FrozenSet<string> BatchableParameters = PolledMeasurementOperations
        .Where(static o => ObdMultiPid.TryGetDataLength(o.ExpectedParameterId!.Value, out _))
        .Select(static o => o.WireCommand[2..])
        .ToFrozenSet(StringComparer.Ordinal);

    /// <summary>
    /// CAR-51: an approved current-value read followed by "1" or "2", the number of replies a generic adapter should
    /// wait for. The adapter consumes the digit; the request on the car's bus is the approved one, unchanged.
    /// </summary>
    public static bool IsReplyCountForm(string? commandText) =>
        commandText is { Length: 5 } && commandText[4] is '1' or '2'
        && TryGetApprovedByCommand(commandText[..4], out ElmApprovedOperation? operation)
        && TakesReplyCount(operation!);

    internal static bool TakesReplyCount(ElmApprovedOperation operation) =>
        operation.ExpectedService == 0x01 && operation.ExpectedParameterId is byte pid
        && !ObdCapabilityTracker.IsBitmapParameter(pid) && operation.WireCommand.Length == 4;

    public static bool TryGetApprovedByCommand(string? commandText, out ElmApprovedOperation? operation)
    {
        if (string.IsNullOrWhiteSpace(commandText))
        {
            operation = null;
            return false;
        }

        return ByCommand.TryGetValue(WithoutSpaces(commandText), out operation);
    }

    private static string WithoutSpaces(string text) => string.Concat(text.Where(static ch => !char.IsWhiteSpace(ch)));

    private const int LastStandardParameter = 0xDF;

    private static ImmutableArray<ElmApprovedOperation> BuildExtended()
    {
        var named = new HashSet<string>(
            PolledMeasurementOperations.Concat(FreezeFrameExtras).Concat(MisfireMonitors).Concat(DiscoveryOperations)
                .Append(Discovery0200).Append(FreezeFrameDtc).Append(FreezeFrameCoolantTemp).Append(FreezeFrameEngineSpeed)
                .Append(CalibrationId).Append(CalibrationVerificationNumber).Append(EcuName).Append(SupportedMonitors)
                .Select(static o => o.WireCommand),
            StringComparer.Ordinal);
        var builder = ImmutableArray.CreateBuilder<ElmApprovedOperation>();

        void Add(byte service, int parameter)
        {
            byte? frame = service == 0x02 ? (byte)0 : null;
            string command = $"{service:X2}{parameter:X2}{(frame is null ? "" : "00")}";
            if (!named.Contains(command))
            {
                builder.Add(new ElmApprovedOperation(
                    $"obd.x{service:X2}.{parameter:X2}", command, $"Service {service:X2}, item {parameter:X2}",
                    service, (byte)parameter, frame, isAdapterConfig: false));
            }
        }

        foreach (byte service in (ReadOnlySpan<byte>)[0x01, 0x02, 0x06])
        {
            for (int parameter = service == 0x06 ? 0 : 1; parameter <= LastStandardParameter; parameter++)
            {
                Add(service, parameter);
            }
        }

        Add(0x02, 0);

        // Service 09 by name only: 02 is the VIN and is never in this list.
        foreach (byte part in (ReadOnlySpan<byte>)[0x00, 0x08, 0x0B])
        {
            Add(0x09, part);
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<ElmApprovedOperation> BuildAll()
    {
        var builder = ImmutableArray.CreateBuilder<ElmApprovedOperation>();
        builder.AddRange(InitializationSequence);
        builder.Add(AtProtocolCan11);
        builder.Add(AtProtocolCan29);
        builder.Add(AtProtocolCan11At250);
        builder.Add(AtProtocolCan29At250);
        builder.Add(AtProtocolKwpFast);
        builder.Add(AtProtocolIso9141);
        builder.Add(ReaderStatus);
        builder.Add(ReaderBroadcastsOn);
        builder.Add(ReaderBroadcastsOff);
        builder.Add(AtIdentify);
        builder.Add(AtReadVoltage);
        builder.Add(AtAdaptiveTiming);
        builder.Add(StIdentify);
        builder.AddRange(DiscoveryOperations);
        builder.Add(Discovery0200);
        builder.Add(ReadStoredDtcs);
        builder.Add(ReadPendingDtcs);
        builder.Add(ReadPermanentDtcs);
        builder.Add(FreezeFrameDtc);
        builder.Add(FreezeFrameCoolantTemp);
        builder.Add(FreezeFrameEngineSpeed);
        builder.AddRange(PolledMeasurementOperations);
        builder.AddRange(FreezeFrameExtras);
        builder.Add(CalibrationId);
        builder.Add(CalibrationVerificationNumber);
        builder.Add(EcuName);
        builder.Add(SupportedMonitors);
        builder.AddRange(MisfireMonitors);
        builder.AddRange(ExtendedReads);
        return builder.ToImmutable();
    }
}
