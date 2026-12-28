using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Multi-field SAE J1979 oxygen / wideband air-fuel sensor reading (PIDs 0x14-0x1B, 0x24-0x2B, 0x34-0x3B).
/// Preserves independent sensor voltage/current, fuel-trim validity (0xFF = trim not used), and equivalence ratio.
/// </summary>
public sealed record ObdOxygenSensorReading(
    string? SourceEcu,
    byte ServiceId,
    byte ParameterId,
    byte? FrameNumber,
    byte SensorSlotIndex,
    byte ConventionalBank,
    byte ConventionalSensor,
    ObdOxygenSensorKind Kind,
    FixedPointValue? VoltageVolts,
    FixedPointValue? ShortTermFuelTrimPercent,
    bool? TrimUsedInCalculation,
    FixedPointValue? EquivalenceRatioLambda,
    FixedPointValue? CurrentMilliAmps,
    string RawResponseHex,
    DiagnosticEvidenceReference? EvidenceReference = null)
{
    public const string DecoderId = "ovl.obd.o2_afr";
    public const string DecoderVersion = "1.0.0";

    public static bool IsNarrowbandPid(byte pid) => pid is >= 0x14 and <= 0x1B;

    public static bool IsWidebandPid(byte pid) => pid is (>= 0x24 and <= 0x2B) or (>= 0x34 and <= 0x3B);

    public static bool IsOxygenSensorPid(byte pid) => IsNarrowbandPid(pid) || IsWidebandPid(pid);

    public static bool TryParse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out ObdOxygenSensorReading? reading,
        out string? error,
        out DiagnosticQueryOutcome outcome,
        DiagnosticEvidenceReference? evidenceReference = null,
        byte? expectedService = null,
        byte? expectedParameterId = null,
        byte? expectedFrame = null)
    {
        reading = null;
        if (rawResponse.Length < 2 || rawResponse[0] is not (0x41 or 0x42))
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"Expected Service 01 (0x41) or 02 (0x42) O2/AFR response, got {rawResponse.Length} byte(s).";
            return false;
        }

        byte sid = (byte)(rawResponse[0] - 0x40);
        if (expectedService.HasValue && sid != expectedService.Value)
        {
            outcome = DiagnosticQueryOutcome.UnrelatedResponse;
            error = $"Response service 0x{sid:X2} does not match expected service 0x{expectedService.Value:X2}.";
            return false;
        }

        byte pid = rawResponse[1];
        if (expectedParameterId.HasValue && pid != expectedParameterId.Value)
        {
            outcome = DiagnosticQueryOutcome.UnrelatedResponse;
            error = $"Response PID 0x{pid:X2} does not match expected PID 0x{expectedParameterId.Value:X2}.";
            return false;
        }

        if (!IsOxygenSensorPid(pid))
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"PID 0x{pid:X2} is not an SAE J1979 oxygen/AFR PID.";
            return false;
        }

        int headerLen = sid == 0x02 ? 3 : 2;
        if (rawResponse.Length < headerLen)
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"Truncated Service 0x{sid:X2} O2/AFR response.";
            return false;
        }

        byte? frame = sid == 0x02 ? rawResponse[2] : null;
        if (frame.HasValue && expectedFrame.HasValue && frame.Value != expectedFrame.Value)
        {
            outcome = DiagnosticQueryOutcome.UnrelatedResponse;
            error = $"Freeze-frame index {frame.Value} does not match expected frame {expectedFrame.Value}.";
            return false;
        }

        ReadOnlySpan<byte> data = rawResponse[headerLen..];
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, normalizedEcu, rawHex, false);

        if (IsNarrowbandPid(pid))
        {
            if (data.Length != 2)
            {
                outcome = DiagnosticQueryOutcome.MalformedResponse;
                error = $"Narrowband O2 PID 0x{pid:X2} requires 2 data bytes, got {data.Length}.";
                return false;
            }

            byte slot = (byte)((pid - 0x14) + 1);
            byte bank = (byte)(((slot - 1) / 4) + 1);
            byte sensor = (byte)(((slot - 1) % 4) + 1);
            var voltage = new FixedPointValue(data[0] * 5L, -3);
            bool trimUsed = data[1] != 0xFF;
            FixedPointValue? stft = trimUsed ? new FixedPointValue((data[1] - 128L) * 78_125L, -5) : null;

            reading = new ObdOxygenSensorReading(
                normalizedEcu,
                sid,
                pid,
                frame,
                slot,
                bank,
                sensor,
                ObdOxygenSensorKind.NarrowbandVoltageAndTrim,
                voltage,
                stft,
                trimUsed,
                EquivalenceRatioLambda: null,
                CurrentMilliAmps: null,
                rawHex,
                effectiveRef);
            outcome = DiagnosticQueryOutcome.PositiveResponse;
            error = null;
            return true;
        }

        if (data.Length != 4)
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"Wideband O2/AFR PID 0x{pid:X2} requires 4 data bytes, got {data.Length}.";
            return false;
        }

        int ab = (data[0] << 8) | data[1];
        int cd = (data[2] << 8) | data[3];
        var lambda = new FixedPointValue(((ab * 20_000L) + 32_768L) / 65_536L, -4);

        if (pid is >= 0x24 and <= 0x2B)
        {
            byte slot = (byte)((pid - 0x24) + 1);
            byte bank = (byte)(((slot - 1) / 4) + 1);
            byte sensor = (byte)(((slot - 1) % 4) + 1);
            var voltage = new FixedPointValue(((cd * 80_000L) + 32_768L) / 65_536L, -4);

            reading = new ObdOxygenSensorReading(
                normalizedEcu,
                sid,
                pid,
                frame,
                slot,
                bank,
                sensor,
                ObdOxygenSensorKind.WidebandEquivalenceRatioAndVoltage,
                voltage,
                ShortTermFuelTrimPercent: null,
                TrimUsedInCalculation: null,
                lambda,
                CurrentMilliAmps: null,
                rawHex,
                effectiveRef);
            outcome = DiagnosticQueryOutcome.PositiveResponse;
            error = null;
            return true;
        }
        else
        {
            byte slot = (byte)((pid - 0x34) + 1);
            byte bank = (byte)(((slot - 1) / 4) + 1);
            byte sensor = (byte)(((slot - 1) % 4) + 1);
            long shifted = cd - 32_768L;
            long milliAmps = ((shifted * 1_000L) + (shifted >= 0 ? 128L : -128L)) / 256L;

            reading = new ObdOxygenSensorReading(
                normalizedEcu,
                sid,
                pid,
                frame,
                slot,
                bank,
                sensor,
                ObdOxygenSensorKind.WidebandEquivalenceRatioAndCurrent,
                VoltageVolts: null,
                ShortTermFuelTrimPercent: null,
                TrimUsedInCalculation: null,
                lambda,
                CurrentMilliAmps: new FixedPointValue(milliAmps, -3),
                rawHex,
                effectiveRef);
            outcome = DiagnosticQueryOutcome.PositiveResponse;
            error = null;
            return true;
        }
    }
}
