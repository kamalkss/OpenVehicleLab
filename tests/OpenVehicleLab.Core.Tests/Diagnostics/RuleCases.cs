using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Rules;
using static OpenVehicleLab.Core.Diagnostics.Rules.DiagnosticFindingConfidence;
using static OpenVehicleLab.Core.Tests.Diagnostics.RuleCaseKind;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Every rule with a fault, a normal car, a borderline car and missing data. All values are invented.</summary>
internal static class RuleCases
{
    private const byte Cold = 60;    // 20 degC
    private const byte Hot = 130;    // 90 degC

    private static SyntheticRecording Car() => new();

    public static IEnumerable<RuleCase> All() =>
        [.. Integrity(), .. OwnJudgement(), .. Temperatures(), .. Fuel(), .. Electrical(), .. Sensors(), .. Wheels(), .. Physics()];

    // ---- R15 to R21 ----

    private const ushort One = 0x8000; // Equivalence ratio 1.

    private static (string, decimal, string)[] Lim(string name, decimal value, string unit) => [(name, value, unit)];

    /// <summary>Warm, closed loop, with the commanded ratio and one wideband sensor, once a second.</summary>
    private static SyntheticRecording Wide(byte sensor, params (ushort Commanded, ushort Measured)[] readings)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < readings.Length; i++)
        {
            (ushort commanded, ushort measured) = readings[i];
            car.Live(i, 0x05, Hot).Live(i, 0x03, 0x02, 0x00).Live(i, 0x44, (byte)(commanded >> 8), (byte)commanded)
                .Live(i, sensor, (byte)(measured >> 8), (byte)measured, 0x60, 0x00);
        }

        return car;
    }

    private static SyntheticRecording CatTemps(int bank1, int bank2)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 3; i++)
        {
            int one = (bank1 + 40) * 10, two = (bank2 + 40) * 10;
            car.Live(i, 0x3C, (byte)(one >> 8), (byte)one).Live(i + 0.1, 0x3D, (byte)(two >> 8), (byte)two);
        }

        return car;
    }

    private static byte[] Egt(int celsius)
    {
        int raw = (celsius + 40) * 10;
        return [0x01, (byte)(raw >> 8), (byte)raw, 0, 0, 0, 0, 0, 0];
    }

    private static SyntheticRecording Exhaust(int bank1, int? bank2)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 3; i++)
        {
            car.Live(i, 0x78, Egt(bank1));
            if (bank2 is { } other)
            {
                car.Live(i + 0.1, 0x79, Egt(other));
            }
        }

        return car;
    }

    /// <summary>Both coolant sensors, every 20 s.</summary>
    private static SyntheticRecording Coolants(params (int First, int Second)[] degrees)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < degrees.Length; i++)
        {
            car.Live(i * 20, 0x67, 0x03, (byte)(degrees[i].First + 40), (byte)(degrees[i].Second + 40));
        }

        return car;
    }

    private static SyntheticRecording KeyOn(int rpm, byte map, byte baro)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 3; i++)
        {
            car.Live(i, 0x0C, (byte)((rpm * 4) >> 8), (byte)(rpm * 4)).Live(i + 0.1, 0x0B, map).Live(i + 0.2, 0x33, baro);
        }

        return car;
    }

    private static SyntheticRecording Blocks(int low, int high) => Car()
        .Hv(1, SyntheticRecording.BlockMin, low).Hv(1.1, SyntheticRecording.BlockMax, high)
        .Hv(2, SyntheticRecording.BlockMin, low).Hv(2.1, SyntheticRecording.BlockMax, high);

    private static SyntheticRecording Pack(int volts, int loadedVolts) => Car()
        .Hv(1, SyntheticRecording.PackVolts, volts).Hv(1.1, SyntheticRecording.PackAmps, 0)
        .Hv(5, SyntheticRecording.PackVolts, loadedVolts).Hv(5.1, SyntheticRecording.PackAmps, 400);

    private static IEnumerable<RuleCase> Physics()
    {
        var tracking = Lim("max_lambda_tracking_error", 0.0625m, "lambda");
        yield return new("R15", Fault, "reads lean of the request", Wide(0x24, (One, 0x8CCD), (One, 0x8CCD), (One, 0x8CCD)), "0.1 from the commanded", Medium, tracking);
        yield return new("R15", Fault, "does not follow the request", Wide(0x34, (One, One), (0x7000, One), (One, One)), "moved only 0", Low,
            Lim("min_wideband_response_span", 0.05m, "lambda"));
        yield return new("R15", Normal, "follows", Wide(0x24, (One, One), (One, One), (One, One)), Limits: tracking);
        yield return new("R15", Borderline, "exactly the limit", Wide(0x24, (One, 0x8800), (One, 0x8800), (One, 0x8800)), Limits: tracking);
        yield return new("R15", Missing, "only a sensor after the catalyst", Wide(0x25, (One, One), (One, One), (One, One)), "no wideband sensor before", Limits: tracking);

        yield return new("R16", Fault, "one cylinder", Misfires(0, 0, 25, 0), "Cylinder 3 holds 25 of 25", Low);
        yield return new("R16", Fault, "several cylinders", Misfires(12, 0, 9, 11), "3 cylinders", Low);
        yield return new("R16", Normal, "none", Misfires(0, 0, 0));
        yield return new("R16", Borderline, "one cylinder, four misfires", Misfires(0, 4, 0));
        yield return new("R16", Missing, "never run", Car().Raw(1, "7E8", 0x06, 0xA2, SelfTest(0xA2, 0x0B, 0x24, 0, 0, 0)), "not run");

        var bankDelta = Lim("max_catalyst_bank_temp_delta", 50, "degC");
        yield return new("R17", Fault, "close to the car's own limit", Test(1, 0x21, 0x80, 0x01, 196, 0, 200), "196", Low);
        yield return new("R17", Fault, "banks differ", CatTemps(500, 400), "100 degC apart", Low, bankDelta);
        yield return new("R17", Normal, "well inside", Test(1, 0x21, 0x80, 0x01, 100, 0, 200));
        yield return new("R17", Borderline, "exactly 5 percent left", Test(1, 0x21, 0x80, 0x01, 190, 0, 200));
        yield return new("R17", Missing, "nothing about a catalyst", Car().Live(1, 0x05, Hot), "was not recorded");

        yield return new("R18", Fault, "lowest above highest", Blocks(1500, 1400), "lowest block 15 V above the highest 14 V", Medium);
        yield return new("R18", Fault, "blocks spread", Blocks(1400, 1450), "0.5 V apart", Low, Lim("max_hv_block_spread", 0.3m, "V"));
        yield return new("R18", Fault, "high internal resistance", Pack(2000, 1900), "250 mOhm", Low, Lim("max_hv_internal_resistance", 200, "mOhm"));
        yield return new("R18", Normal, "blocks close", Blocks(1400, 1420));
        yield return new("R18", Borderline, "equal blocks without a current swing", Blocks(1400, 1400));
        yield return new("R18", Missing, "only the car's own estimate", Car().Live(1, 0x5B, 0xFF), "car's own estimate");

        var egt = Lim("max_egt_bank_delta", 100, "degC");
        yield return new("R19", Fault, "exhaust banks differ", Exhaust(600, 450), "150 degC", Medium, egt);
        yield return new("R19", Fault, "filter too hot", Repeat(3, 0x7C, 0x01, 0x1E, 0xDC, 0, 0, 0, 0, 0, 0), "750 degC", Medium,
            Lim("max_dpf_temp", 700, "degC"));
        yield return new("R19", Normal, "banks close", Exhaust(600, 590), Limits: egt);
        yield return new("R19", Borderline, "exactly the limit", Exhaust(600, 500), Limits: egt);
        yield return new("R19", Missing, "one bank only", Exhaust(600, null), "both banks", Limits: egt);

        yield return new("R20", Fault, "second sensor warmer while cold", Coolants((30, 30), (40, 45), (50, 60), (60, 75)), "sensor 2 above sensor 1", Low);
        yield return new("R20", Fault, "both rise together", Coolants((30, 29), (40, 39), (50, 49), (65, 64)), "rose together", Low);
        yield return new("R20", Fault, "far apart when warm", Coolants((90, 50), (90, 50), (90, 50)), "40 degC", Medium, Lim("max_dual_coolant_delta", 20, "degC"));
        yield return new("R20", Normal, "second stays cold", Coolants((30, 20), (45, 20), (60, 21), (70, 22)));
        yield return new("R20", Borderline, "a short rise", Coolants((30, 30), (35, 35), (45, 45)));
        yield return new("R20", Missing, "one sensor", Repeat(3, 0x67, 0x01, 80, 0), "obd.coolant_temp_sensor2");

        var baro = Lim("max_key_on_map_baro_delta", 5, "kPa");
        yield return new("R21", Fault, "manifold below the air", KeyOn(0, 90, 100), "10 kPa", Medium, baro);
        yield return new("R21", Normal, "agree", KeyOn(0, 99, 100), Limits: baro);
        yield return new("R21", Borderline, "exactly the limit", KeyOn(0, 95, 100), Limits: baro);
        yield return new("R21", Missing, "engine running", KeyOn(800, 35, 100), "engine off", Limits: baro);
    }

    // ---- U1 to U4 ----

    private static IEnumerable<RuleCase> Integrity()
    {
        yield return new("U1", Fault, "coolant always at the bottom", Repeat(3, 0x05, 0x00), "obd.coolant_temp was -40 degC in 3 of 3 readings", Medium);
        yield return new("U1", Fault, "one intake reading at the top", Car().Live(1, 0x0F, 0xFF).Live(2, 0x0F, 0x41), "215 degC in 1 of 2", Low);
        yield return new("U1", Fault, "oxygen sensor always 0 V", Repeat(10, 0x14, 0x00, 0x80), "PID 14 was 0 V in 10 of 10", Medium);
        yield return new("U1", Fault, "oxygen sensor always at the top", Repeat(10, 0x15, 0xFF, 0x80), "1.275 V", Medium);
        yield return new("U1", Normal, "ordinary temperatures", Repeat(3, 0x05, Hot).Live(5, 0x0F, Cold));
        yield return new("U1", Normal, "oxygen sensor at 0 V only sometimes", Repeat(9, 0x14, 0x00, 0x80).Live(10, 0x14, 0x20, 0x80));
        yield return new("U1", Borderline, "one step above the bottom", Repeat(3, 0x05, 0x01));
        yield return new("U1", Missing, "only a freeze frame", Car().Raw(1, "7E8", 0x02, 0x05, "42050000"), "only seen in a freeze frame");
        yield return new("U1", Missing, "too few oxygen sensor readings", Repeat(9, 0x14, 0x00, 0x80), "9 readings of PID 14; 10 needed");

        yield return new("U2", Fault, "air flow frozen", Frozen(12, 6, 0x0C80, 0x1130), "obd.maf_air_flow stayed at 10 g/s for 66 s", Medium);
        yield return new("U2", Fault, "cold coolant frozen", Coolant(Cold), "obd.coolant_temp stayed at 20 degC", Low);
        yield return new("U2", Normal, "air flow moves", Frozen(12, 6, 0x0C80, 0x1130, moves: true));
        yield return new("U2", Normal, "engine steady", Frozen(12, 6, 0x0C80, 0x0C90));
        yield return new("U2", Normal, "coolant steady only for a while", Coolant(Hot).Live(80, 0x05, Hot + 1));
        yield return new("U2", Borderline, "exactly 60 s and 300 rpm", Frozen(11, 6, 0x0C80, 0x1130), "60 s", Medium);
        yield return new("U2", Borderline, "just under 300 rpm", Frozen(11, 6, 0x0C80, 0x112F));
        yield return new("U2", Missing, "nine readings", Frozen(9, 8, 0x0C80, 0x1130), "10 readings over 60 s");
        yield return new("U2", Missing, "too long between readings", Frozen(12, 31, 0x0C80, 0x1130), "10 readings over 60 s");

        yield return new("U3", Fault, "coolant drops 60 degC in a second", Car().Live(1, 0x05, Hot).Live(2, 0x05, 70), "from 90 to 30 degC in 1 s", Low);
        yield return new("U3", Fault, "three jumps", Car().Live(1, 0x0F, 60).Live(2, 0x0F, 100).Live(3, 0x0F, 60).Live(4, 0x0F, 100), "3 jumps", Medium);
        yield return new("U3", Normal, "warming up", Car().Live(1, 0x05, 60).Live(2, 0x05, 61));
        yield return new("U3", Borderline, "30 degC in 2 s", Car().Live(1, 0x05, 60).Live(3, 0x05, 90), "from 20 to 50 degC in 2 s", Low);
        yield return new("U3", Borderline, "29 degC in 2 s", Car().Live(1, 0x05, 60).Live(3, 0x05, 89));
        yield return new("U3", Missing, "readings too far apart", Car().Live(1, 0x05, 60).Live(3.1, 0x05, 120), "within 2 s");

        yield return new("U4", Fault, "answers what it calls unsupported", Car().Live(1, 0x00, 0x00, 0x10, 0x00, 0x00).Live(2, 0x05, Hot), "PID 05", Medium);
        yield return new("U4", Fault, "own largest pressure", Car().Live(1, 0x4F, 0, 0, 0, 0x32), "PID 4F", Medium);
        yield return new("U4", Fault, "own largest air flow", Car().Live(1, 0x50, 0x20, 0, 0, 0), "PID 50", Medium);
        yield return new("U4", Normal, "list and reply agree", Car().Live(1, 0x00, 0x08, 0, 0, 0).Live(2, 0x05, Hot));
        yield return new("U4", Normal, "usual scale", Car().Live(1, 0x4F, 0, 0, 0, 0));
        yield return new("U4", Borderline, "reply outside the listed range", Car().Live(1, 0x00, 0x08, 0, 0, 0).Live(2, 0x42, 0x37, 0x2D));
        yield return new("U4", Missing, "no support list", Car().Live(1, 0x05, Hot), "obd.supported_pids");
    }

    // ---- R1, R2, R3, R3b, R12 ----

    private static IEnumerable<RuleCase> OwnJudgement()
    {
        yield return new("R1", Fault, "above the highest", Test(1, 0x21, 0x80, 0x01, 300, 0, 200), "OUTSIDE", High);
        yield return new("R1", Fault, "signed value below the lowest", Test(1, 0x21, 0x80, 0x81, 0xFFF0, 0xFFF8, 8), "OUTSIDE", High);
        yield return new("R1", Normal, "inside", Test(1, 0x21, 0x80, 0x01, 100, 0, 200));
        yield return new("R1", Borderline, "exactly on the limit", Test(1, 0x21, 0x80, 0x01, 200, 0, 200));
        yield return new("R1", Missing, "never run", Test(1, 0x21, 0x80, 0x01, 0, 0, 0), "all zero");
        yield return new("R1", Missing, "unknown unit, unclear sign", Test(1, 0x21, 0x80, 0x7E, 0xFFF0, 0, 0xFFFF).Raw(2, "7E8", 0x06, 0x22, SelfTest(0x22, 1, 0x7E, 0xFFF0, 0xFFE0, 5)), "cannot be compared");

        SyntheticRecording now = Test(1, 0x21, 0x80, 0x01, 180, 0, 200);
        yield return new("R2", Fault, "closer than last time", now, "50, then 20", Low, Earlier: [Earlier("a", 150)]);
        yield return new("R2", Fault, "closer every time", now, "100, then 50, then 20", Medium, Earlier: [Earlier("a", 100), Earlier("b", 150)]);
        yield return new("R2", Normal, "further away", now, Earlier: [Earlier("a", 190)]);
        yield return new("R2", Normal, "up and down", now, Earlier: [Earlier("a", 190), Earlier("b", 100)]);
        yield return new("R2", Borderline, "no change", now, Earlier: [Earlier("a", 180)]);
        yield return new("R2", Missing, "one session", now, "one session");
        yield return new("R2", Missing, "the same session given twice", now, "one session", Earlier: [Earlier("s", 100)]);
        yield return new("R2", Missing, "the limit changed", now, "same limits", Earlier: [Earlier("a", 100) with { RawMaxLimit = 201 }]);
        yield return new("R2", Missing, "only the end of the scale as limit", Test(1, 0x21, 0x80, 0x01, 180, 0, 0xFFFF), "same limits",
            Earlier: [Earlier("a", 100) with { RawMaxLimit = 0xFFFF }]);

        yield return new("R3", Fault, "lamp on, list empty", Lamp(0x81, "4300"), "lamp is on and counts 1 code, but the list holds 0", High);
        yield return new("R3", Fault, "lamp off, list not empty", Lamp(0x00, "43010118"), "counts 0 codes, but the list holds 1", High);
        yield return new("R3", Normal, "they agree", Lamp(0x81, "43010118"));
        yield return new("R3", Borderline, "code stored, lamp still off", Lamp(0x01, "43010118"));
        yield return new("R3", Borderline, "60 s apart", Lamp(0x81, "4300", 61), "0 codes", High);
        yield return new("R3", Missing, "more than 60 s apart", Lamp(0x81, "4300", 61.1), "within 60 s");
        yield return new("R3", Missing, "the list was refused", Lamp(0x81, "7F0312"), "obd.stored_codes");

        yield return new("R3b", Fault, "stored hot, now cold", Freeze(Hot, "43010118"), "obd.coolant_temp 90 degC then, 20 to 40 degC now", Low);
        yield return new("R3b", Normal, "same conditions", Freeze(70, "43010118"));
        yield return new("R3b", Borderline, "at the edge of what is seen now", Freeze(80, "43010118"));
        yield return new("R3b", Missing, "no code list", Freeze(Hot, null), "obd.stored_codes");

        yield return new("R12", Fault, "cylinder 3 counts misfires", Misfires(0, 0, 25), "cylinder 3: 25", Low);
        yield return new("R12", Fault, "over the car's own limit", Misfires(300, 0, 25), "cylinder 1: 300", Medium);
        yield return new("R12", Normal, "no misfires", Misfires(0, 0, 0));
        yield return new("R12", Borderline, "a single misfire", Misfires(1, 0, 0), "cylinder 1: 1", Low);
        yield return new("R12", Missing, "never run", Car().Raw(1, "7E8", 0x06, 0xA2, SelfTest(0xA2, 0x0B, 0x24, 0, 0, 0)), "not run");
    }

    // ---- R4, R5 ----

    private static IEnumerable<RuleCase> Temperatures()
    {
        (string, decimal, string)[] soak = [("max_cold_soak_difference", 10, "degC")];
        yield return new("R4", Fault, "coolant far above the air", Soak(90, 60, 60), "30 degC apart", Low, soak);
        yield return new("R4", Fault, "outside air is the odd one", Soak(60, 60, 75), "15 degC apart", Low, soak);
        yield return new("R4", Normal, "a car parked all night", Soak(62, 60, 61), Limits: soak);
        yield return new("R4", Borderline, "exactly at the limit", Soak(70, 60, 60), Limits: soak);
        yield return new("R4", Missing, "engine already running", Car().Live(0, 0x0C, 0x0C, 0x80).Live(0.1, 0x05, 90).Live(0.2, 0x0F, 60), "engine off", Limits: soak);
        yield return new("R4", Missing, "no intake temperature", Car().Live(0, 0x0C, 0, 0).Live(0.1, 0x05, 90), "obd.intake_air_temp", Limits: soak);

        (string, decimal, string)[] rate = [("min_warmup_rate", 5, "degC/min")];
        yield return new("R5", Fault, "too slow", Warmup(60, 63), "3 degC/min", Medium, rate);
        yield return new("R5", Normal, "fast enough", Warmup(60, 80), Limits: rate);
        yield return new("R5", Normal, "slow on average, but it did get hot", Warmup(108, 111), Limits: rate);
        yield return new("R5", Borderline, "exactly at the limit", Warmup(60, 65), Limits: rate);
        yield return new("R5", Missing, "already hot", Warmup(Hot, Hot), "already", Limits: rate);
        yield return new("R5", Missing, "too short", Warmup(60, 61, 5), "60 s needed", Limits: rate);

        (string, decimal, string)[] hottest = [("max_coolant_temperature", 110, "degC")];
        yield return new("R5", Fault, "too hot", Repeat(3, 0x05, 156), "reached 116 degC", Medium, hottest);
        yield return new("R5", Fault, "too hot once", Repeat(3, 0x05, Hot).Live(4, 0x05, 156), "reached 116 degC", Low, hottest);
        yield return new("R5", Borderline, "exactly as hot as allowed", Repeat(3, 0x05, 150), Limits: hottest);
    }

    // ---- R6, R7, R11 ----

    private static IEnumerable<RuleCase> Fuel()
    {
        (string, decimal, string)[] change = [("max_trim_change", 10, "%")];
        yield return new("R6", Fault, "only idle needs correction", TwoSpeeds(0x9A, 0x80), "20.3125 % at idle and 0 % near 2,500 rpm", Medium, change);
        yield return new("R6", Normal, "same at both speeds", TwoSpeeds(0x82, 0x80), Limits: change);
        yield return new("R6", Borderline, "exactly at the limit", TwoSpeeds(0x9A, 0x80), Limits: [("max_trim_change", 20.3125m, "%")]);
        yield return new("R6", Missing, "cold engine", TwoSpeeds(0x9A, 0x80, coolant: Cold), "0 warm closed-loop readings at idle", Limits: change);
        yield return new("R6", Missing, "open loop", TwoSpeeds(0x9A, 0x80, loop: 0x01), "0 warm closed-loop readings at idle", Limits: change);
        yield return new("R6", Missing, "idle only", TwoSpeeds(0x9A, 0x80, fastRpm: 0x0C80), "0 near 2,500 rpm", Limits: change);

        (string, decimal, string)[] banks = [("max_bank_difference", 10, "%")];
        yield return new("R7", Fault, "bank 1 needs far more fuel", Banks(0x9A), "20.3125 %", Medium, banks);
        yield return new("R7", Normal, "banks alike", Banks(0x82), Limits: banks);
        yield return new("R7", Borderline, "exactly at the limit", Banks(0x9A), Limits: [("max_bank_difference", 20.3125m, "%")]);
        yield return new("R7", Missing, "one bank", TwoSpeeds(0x9A, 0x80), "obd.short_term_fuel_trim_bank2", Limits: banks);
        yield return new("R7", Missing, "cold engine", Banks(0x9A, Cold), "0 warm closed-loop readings", Limits: banks);

        // 120 * 0.28705 * 10 * 293.15 / (800 * 40) = 3.1556.
        (string, decimal, string)[] index = [("min_air_flow_index", 1.8m, "L"), ("max_air_flow_index", 2.9m, "L")];
        yield return new("R11", Fault, "too much air reported", AirFlow(40), "3.1556 L", Medium, index);
        yield return new("R11", Fault, "too little air reported", AirFlow(80), "1.5778 L", Medium, index);
        yield return new("R11", Normal, "inside the band", AirFlow(50), Limits: index);
        yield return new("R11", Borderline, "exactly at the top", AirFlow(40), Limits: [index[0], ("max_air_flow_index", 3.1556m, "L")]);
        yield return new("R11", Missing, "pressure worked out from load", AirFlow(null), "barometric pressure and load", Limits: index);
        yield return new("R11", Missing, "two readings", AirFlow(40, 2), "2 readings; 3 needed", Limits: index);
    }

    // ---- R8, R10 ----

    private static IEnumerable<RuleCase> Electrical()
    {
        (string, decimal, string)[] low = [("min_running_voltage", 13, "V")];
        yield return new("R8", Fault, "low", Volts(0x2EE0, 0x2EE0, 0x2EE0), "12 V", Medium, low);
        yield return new("R8", Fault, "high", Volts(0x3E80, 0x36B0), "16 V", Low, [("max_running_voltage", 15, "V")]);
        yield return new("R8", Fault, "uneven", Volts(0x36B0, 0x2EE0), "2 V", Low, [("max_voltage_spread", 1, "V")]);
        yield return new("R8", Normal, "14 V", Volts(0x36B0, 0x36B0), Limits: [("min_running_voltage", 13, "V"), ("max_running_voltage", 15, "V"), ("max_voltage_spread", 1, "V")]);
        yield return new("R8", Borderline, "exactly at the limit", Volts(0x2EE0), Limits: [("min_running_voltage", 12, "V")]);
        yield return new("R8", Missing, "engine off", Volts([0x2EE0], rpm: 0), "400 rpm or more", Limits: low);
        yield return new("R8", Missing, "adapter voltage never recorded", Volts(0x36B0), "Adapter voltage not recorded", Limits: [("max_supply_drop", 0.5m, "V")]);

        (string, decimal, string)[] tracking = [("max_pedal_throttle_difference", 20, "%")];
        yield return new("R10", Fault, "throttle does not follow", Pair(0x5A, 0x45, 0xFF, 0x99, 3), "40 % apart", Medium, tracking);
        yield return new("R10", Normal, "throttle follows", Pair(0x5A, 0x45, 0x99, 0x99, 3), Limits: tracking);
        yield return new("R10", Borderline, "exactly at the limit", Pair(0x5A, 0x45, 0xFF, 0x99, 3), Limits: [("max_pedal_throttle_difference", 40, "%")]);
        yield return new("R10", Borderline, "apart only twice, as in a fast movement", Pair(0x5A, 0x45, 0xFF, 0x99, 2).Live(20, 0x5A, 0x99).Live(20.1, 0x45, 0x99), Limits: tracking);
        yield return new("R10", Missing, "two readings", Pair(0x5A, 0x45, 0xFF, 0x99, 2), "2 readings; 3 needed", Limits: tracking);
        yield return new("R10", Missing, "only the absolute throttle", Pair(0x5A, 0x11, 0xFF, 0x99, 3), "absolute throttle", Limits: tracking);
        (string, decimal, string)[] pedals = [("max_pedal_sensor_difference", 20, "%")];
        yield return new("R10", Fault, "pedal sensors apart", Pair(0x49, 0x4A, 0xFF, 0x99, 3), "obd.accelerator_pedal_position_e", Medium, pedals);
        yield return new("R10", Missing, "one pedal sensor", Repeat(3, 0x49, 0xFF), "obd.accelerator_pedal_position_e", Limits: pedals);
    }

    // ---- R13 ----

    private static IEnumerable<RuleCase> Sensors()
    {
        (string, decimal, string)[] rate = [("min_switching_rate", 0.5m, "Hz")];
        yield return new("R13", Fault, "front sensor does not move", Upstream(0xA0, 0xA0), "0 Hz", Medium, rate);
        yield return new("R13", Normal, "front sensor switches", Upstream(0x20, 0xA0), Limits: rate);
        yield return new("R13", Borderline, "exactly at the limit", Upstream(0x20, 0xA0), Limits: [("min_switching_rate", 4, "Hz")]);
        yield return new("R13", Missing, "cold engine", Upstream(0xA0, 0xA0, coolant: Cold), "warm", Limits: rate);
        yield return new("R13", Missing, "open loop", Upstream(0xA0, 0xA0, loop: 0x01), "closed loop", Limits: rate);
        yield return new("R13", Missing, "too slow a reading rate", Repeat(12, 0x14, 0xA0, 0x80), "readings per second", Limits: rate);

        (string, decimal, string)[] spread = [("max_downstream_spread", 0.3m, "V")];
        yield return new("R13", Fault, "rear sensor copies the front one", Downstream(0x20, 0xA0), "0.64 V", Medium, spread);
        yield return new("R13", Normal, "rear sensor steady", Downstream(0x88, 0x90), Limits: spread);
        yield return new("R13", Borderline, "exactly as much as allowed", Downstream(0x20, 0xA0), Limits: [("max_downstream_spread", 0.64m, "V")]);
    }

    // ---- R14 ----

    private static IEnumerable<RuleCase> Wheels()
    {
        (string, decimal, string)[] speed = [("max_wheel_difference", 5, "km/h")];
        yield return new("R14", Fault, "rear right too fast", Car(), "RearRight", Medium, speed, WheelSets(3, 60));
        yield return new("R14", Fault, "in percent", Car(), "RearRight", Medium, [("max_wheel_difference", 10, "%")], WheelSets(3, 60));
        yield return new("R14", Normal, "four alike", Car(), Limits: speed, Wheels: WheelSets(3, 51));
        yield return new("R14", Borderline, "exactly at the limit", Car(), Limits: speed, Wheels: WheelSets(3, 55));
        yield return new("R14", Borderline, "only twice", Car(), Limits: speed, Wheels: [.. WheelSets(2, 60), .. WheelSets(1, 50, start: 10)]);
        yield return new("R14", Missing, "nothing decoded", Car(), "broadcast.wheel_speeds", Limits: speed);
        yield return new("R14", Missing, "one wheel missing", Car(), "four wheels", Limits: speed, Wheels: [.. WheelSets(3, 60).Where(w => w.Wheel != WheelPosition.FrontLeft)]);
        yield return new("R14", Missing, "meaning not confirmed", Car(), "level 3", Limits: speed, Wheels: [.. WheelSets(3, 60).Select(w => w with { EvidenceLevel = 2 })]);
        yield return new("R14", Missing, "wheels not read together", Car(), "four wheels", Limits: speed,
            Wheels: [.. WheelSets(3, 60).Select(w => w.Wheel == WheelPosition.RearRight ? w with { TimestampTicks = w.TimestampTicks + 200_000 } : w)]);
    }

    // ---- invented cars ----

    private static SyntheticRecording Repeat(int count, byte pid, params byte[] data)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < count; i++)
        {
            car.Live(i, pid, data);
        }

        return car;
    }

    private static SyntheticRecording Frozen(int count, int step, int firstRpm, int lastRpm, bool moves = false)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < count; i++)
        {
            int rpm = i == count - 1 ? lastRpm : firstRpm;
            car.Live(i * step, 0x10, 0x03, (byte)(0xE8 + (moves ? i : 0))).Live(i * step, 0x0C, (byte)(rpm >> 8), (byte)rpm);
        }

        return car;
    }

    private static SyntheticRecording Coolant(byte value)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 12; i++)
        {
            car.Live(i * 6, 0x05, value).Live(i * 6, 0x0C, (byte)(0x0C + i), 0x80);
        }

        return car;
    }

    private static string SelfTest(byte monitor, byte test, byte unit, ushort value, ushort min, ushort max) =>
        $"46{monitor:X2}{test:X2}{unit:X2}{value:X4}{min:X4}{max:X4}";

    private static SyntheticRecording Test(double t, byte monitor, byte test, byte unit, ushort value, ushort min, ushort max) =>
        Car().Raw(t, "7E8", 0x06, monitor, SelfTest(monitor, test, unit, value, min, max));

    private static ObdMonitorTestResult Earlier(string session, ushort value) =>
        new("7E8", 0x21, 0x80, 0x01, value, 0, 200, "46", new DiagnosticEvidenceReference(session, 1, 1, 1, 1, "7E8", "46", false));

    private static SyntheticRecording Lamp(byte status, string list, double listTime = 2) =>
        Car().Live(1, 0x01, status, 0, 0, 0).Raw(listTime, "7E8", 0x03, null, list);

    private static SyntheticRecording Freeze(byte stored, string? list)
    {
        SyntheticRecording car = Car().Live(1, 0x05, 60).Live(2, 0x05, 80).Raw(3, "7E8", 0x02, 0x05, $"420500{stored:X2}");
        return list is null ? car : car.Raw(4, "7E8", 0x03, null, list);
    }

    private static SyntheticRecording Misfires(params ushort[] cylinders)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < cylinders.Length; i++)
        {
            byte monitor = (byte)(0xA2 + i);
            car.Raw(i, "7E8", 0x06, monitor, SelfTest(monitor, 0x0B, 0x24, cylinders[i], 0, 200));
        }

        return car;
    }

    private static SyntheticRecording Soak(byte coolant, byte intake, byte outside) =>
        Car().Live(0, 0x0C, 0, 0).Live(0.1, 0x05, coolant).Live(0.2, 0x0F, intake).Live(0.3, 0x46, outside)
            .Live(5, 0x0C, 0x0C, 0x80).Live(5.1, 0x05, 200);

    private static SyntheticRecording Warmup(byte first, byte last, int step = 20)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i <= 3; i++)
        {
            car.Live(i * step, 0x0C, 0x0C, 0x80).Live(i * step, 0x05, (byte)(first + ((last - first) * i / 3)));
        }

        return car;
    }

    private static SyntheticRecording TwoSpeeds(byte idleTrim, byte fastTrim, byte coolant = Hot, byte loop = 0x02, int fastRpm = 0x2710)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 6; i++)
        {
            int rpm = i < 3 ? 0x0C80 : fastRpm;
            double t = i * 10;
            car.Live(t, 0x0C, (byte)(rpm >> 8), (byte)rpm).Live(t, 0x05, coolant).Live(t, 0x03, loop, 0x00)
                .Live(t, 0x06, i < 3 ? idleTrim : fastTrim).Live(t, 0x07, 0x80);
        }

        return car;
    }

    private static SyntheticRecording Banks(byte bank1, byte coolant = Hot)
    {
        SyntheticRecording car = TwoSpeeds(bank1, bank1, coolant);
        for (int i = 0; i < 6; i++)
        {
            car.Live(i * 10, 0x08, 0x80).Live(i * 10, 0x09, 0x80);
        }

        return car;
    }

    private static SyntheticRecording AirFlow(byte? kiloPascal, int count = 3)
    {
        SyntheticRecording car = Car();
        for (int t = 0; t < count * 10; t += 10)
        {
            car.Live(t, 0x10, 0x03, 0xE8).Live(t, 0x0C, 0x0C, 0x80).Live(t, 0x0F, Cold);
            _ = kiloPascal is { } pressure ? car.Live(t, 0x0B, pressure) : car.Live(t, 0x33, 100).Live(t, 0x04, 102);
        }

        return car;
    }

    private static SyntheticRecording Volts(params int[] milliVolts) => Volts(milliVolts, 0x0C80);

    private static SyntheticRecording Volts(int[] milliVolts, int rpm)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < milliVolts.Length; i++)
        {
            car.Live(i * 10, 0x0C, (byte)(rpm >> 8), (byte)rpm).Live(i * 10, 0x42, (byte)(milliVolts[i] >> 8), (byte)milliVolts[i]);
        }

        return car;
    }

    private static SyntheticRecording Pair(byte firstPid, byte secondPid, byte first, byte second, int count)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < count; i++)
        {
            car.Live(i * 5, firstPid, first).Live((i * 5) + 0.1, secondPid, second);
        }

        return car;
    }

    /// <summary>Twelve readings, four a second.</summary>
    private static SyntheticRecording Upstream(byte even, byte odd, byte coolant = Hot, byte loop = 0x02)
    {
        SyntheticRecording car = Car().Live(0, 0x05, coolant).Live(0, 0x03, loop, 0x00);
        for (int i = 0; i < 12; i++)
        {
            car.Live(i * 0.25, 0x14, i % 2 == 0 ? even : odd, 0x80);
        }

        return car.Live(2.75, 0x05, coolant).Live(2.75, 0x03, loop, 0x00);
    }

    private static SyntheticRecording Downstream(byte even, byte odd)
    {
        SyntheticRecording car = Car();
        for (int i = 0; i < 10; i++)
        {
            car.Live(i, 0x15, i % 2 == 0 ? even : odd, 0x80).Live(i, 0x05, Hot).Live(i, 0x03, 0x02, 0x00);
        }

        return car;
    }

    private static WheelSpeedSample[] WheelSets(int count, decimal rearRight, int start = 0) =>
        [.. Enumerable.Range(start, count).SelectMany(t => Enum.GetValues<WheelPosition>().Select(w =>
        {
            long ticks = t * SyntheticRecording.Hz;
            long index = 1_000 + (t * 10) + (long)w;
            return new WheelSpeedSample(w, w == WheelPosition.RearRight ? rearRight : 50, "ABS", 1, ticks, 3,
                new DiagnosticEvidenceReference("s", index, 1, ticks, index, "ABS", "00", false));
        }))];
}
