namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Decoded SAE J1979 Service 01/02 PID 0x03 dual fuel-system status response.
/// Preserves both independent system fields without collapsing bitmasks into a single numeric scalar.
/// </summary>
public sealed record ObdFuelSystemStatus(
    string? SourceEcu,
    byte ServiceId,
    byte? FrameNumber,
    byte System1RawCode,
    ObdFuelSystemState System1State,
    byte System2RawCode,
    ObdFuelSystemState System2State,
    string RawResponseHex,
    DiagnosticEvidenceReference? EvidenceReference = null)
{
    public const string DecoderId = "ovl.obd.fuel_system_status";
    public const string DecoderVersion = "1.0.0";

    public static bool TryParse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out ObdFuelSystemStatus? result,
        out string? error,
        out DiagnosticQueryOutcome outcome,
        DiagnosticEvidenceReference? evidenceReference = null,
        byte? expectedService = null,
        byte? expectedParameterId = null,
        byte? expectedFrame = null)
    {
        result = null;
        if (rawResponse.Length < 2 || rawResponse[0] is not (0x41 or 0x42))
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"Expected Service 01 (0x41) or 02 (0x42) PID 0x03 response, got {rawResponse.Length} byte(s).";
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

        if (pid != 0x03)
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"Expected PID 0x03, got PID 0x{pid:X2}.";
            return false;
        }

        int expectedLen = sid == 0x02 ? 5 : 4;
        if (rawResponse.Length != expectedLen)
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"PID 0x03 requires {expectedLen} byte(s) for Service 0x{sid:X2}, got {rawResponse.Length}.";
            return false;
        }

        byte? frame = sid == 0x02 ? rawResponse[2] : null;
        if (frame.HasValue && expectedFrame.HasValue && frame.Value != expectedFrame.Value)
        {
            outcome = DiagnosticQueryOutcome.UnrelatedResponse;
            error = $"Freeze-frame index {frame.Value} does not match expected frame {expectedFrame.Value}.";
            return false;
        }

        int dataOffset = sid == 0x02 ? 3 : 2;
        byte sys1 = rawResponse[dataOffset];
        byte sys2 = rawResponse[dataOffset + 1];

        if (!TryMapState(sys1, out ObdFuelSystemState state1) || !TryMapState(sys2, out ObdFuelSystemState state2))
        {
            outcome = DiagnosticQueryOutcome.MalformedResponse;
            error = $"PID 0x03 contains invalid SAE J1979 multi-bit/reserved status byte(s): A=0x{sys1:X2}, B=0x{sys2:X2}.";
            return false;
        }

        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, normalizedEcu, rawHex, false);

        result = new ObdFuelSystemStatus(
            normalizedEcu,
            sid,
            frame,
            sys1,
            state1,
            sys2,
            state2,
            rawHex,
            effectiveRef);
        outcome = DiagnosticQueryOutcome.PositiveResponse;
        error = null;
        return true;
    }

    public static string FormatStateSummary(ObdFuelSystemState state) => state switch
    {
        ObdFuelSystemState.NotReported => "Unused / Not Reported",
        ObdFuelSystemState.OpenLoopInsufficientEngineTemp => "Open loop (insufficient engine temp)",
        ObdFuelSystemState.ClosedLoopUsingO2Feedback => "Closed loop (O2 feedback active)",
        ObdFuelSystemState.OpenLoopDueToLoadOrDecelFuelCut => "Open loop (engine load / decel fuel cut)",
        ObdFuelSystemState.OpenLoopDueToSystemFailure => "Open loop (system failure)",
        ObdFuelSystemState.ClosedLoopWithO2FeedbackFault => "Closed loop (O2 sensor fault, alternate control)",
        _ => $"Unknown (0x{(byte)state:X2})",
    };

    private static bool TryMapState(byte value, out ObdFuelSystemState state)
    {
        if (value is 0x00 or 0x01 or 0x02 or 0x04 or 0x08 or 0x10)
        {
            state = (ObdFuelSystemState)value;
            return true;
        }

        state = ObdFuelSystemState.NotReported;
        return false;
    }
}
