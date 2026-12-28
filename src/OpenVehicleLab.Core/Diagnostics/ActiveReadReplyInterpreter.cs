using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Pure decoding of one reply against the request it would answer: service, PID, exact length and
/// content are all checked, and the status comes from the decoder's own outcome rather than from the first two bytes.
/// It writes nothing, so the reader can decide per responder what a reply is worth only after it is fully understood.
/// </summary>
internal static class ActiveReadReplyInterpreter
{
    public static ActiveReadReplyInterpretation Interpret(
        ActiveReadPlan plan,
        ResponderId from,
        ReadOnlySpan<byte> payload,
        long arrivalOrder)
    {
        ArgumentNullException.ThrowIfNull(plan);
        byte service = plan.Operation.Service;
        byte pid = plan.Operation.Parameter;
        bool isPositive = payload.Length >= 2 && payload[0] == plan.Expected.ResponseService && payload[1] == pid;
        bool isNegative = payload.Length >= 2 && payload[0] == 0x7F && payload[1] == service;

        if (!isPositive && !isNegative)
        {
            return new ActiveReadReplyInterpretation(ActiveReadReplyKind.Unrelated,
                $"Service/PID do not match the outstanding request (expected 0x{plan.Expected.ResponseService:X2} 0x{pid:X2} or 7F 0x{service:X2}).");
        }

        if (payload.Length > ActiveReadPlanValidator.MaxSingleFrameApplicationBytes)
        {
            return new ActiveReadReplyInterpretation(ActiveReadReplyKind.MultiFrame,
                $"Reply of {payload.Length} bytes exceeds one classic CAN single frame; multi-frame is refused and no flow control is sent.");
        }

        if (isPositive && plan.Expected.IsSupportBitmap)
        {
            return ObdPidDecoder.TryParseSupportedPidBitmap(payload, out byte bitmapService, out byte rangeBase, out uint mask, out string? error)
                ? new ActiveReadReplyInterpretation(ActiveReadReplyKind.ValidPositive, "Valid support bitmap.",
                    BitmapService: bitmapService, BitmapRangeBase: rangeBase, BitmapMask: mask)
                : new ActiveReadReplyInterpretation(ActiveReadReplyKind.Malformed, error ?? "Malformed support bitmap.");
        }

        // No append index, session or tick exists for a synthetic reply, so none is invented; the arrival order is the source.
        var evidence = new DiagnosticEvidenceReference(
            SessionId: null,
            AppendIndex: null,
            ClockSegmentId: null,
            TimestampTicks: null,
            SourceSequence: arrivalOrder,
            SourceEcu: from.Value,
            RawHex: Convert.ToHexString(payload),
            IsManualInput: false);
        DecodedDiagnosticMeasurement measurement = ObdPidDecoder.DecodeResponse(
            payload,
            from.Value,
            expectedPid: pid,
            expectedService: service,
            declaredAvailability: CapabilityAvailability.Supported,
            evidenceReference: evidence);
        string reason = measurement.FailureReason ?? "Decoded.";

        if (isNegative)
        {
            ActiveReadReplyKind kind = measurement.QueryOutcome switch
            {
                DiagnosticQueryOutcome.ResponsePending => ActiveReadReplyKind.ResponsePending,
                DiagnosticQueryOutcome.NegativeResponse or DiagnosticQueryOutcome.UnsupportedOperation => ActiveReadReplyKind.Negative,
                _ => ActiveReadReplyKind.Malformed,
            };
            return new ActiveReadReplyInterpretation(kind, reason, measurement);
        }

        bool valid = measurement.QueryOutcome == DiagnosticQueryOutcome.PositiveResponse
            && measurement.Validity == SampleValidity.Valid
            && measurement.Value is not null;
        return new ActiveReadReplyInterpretation(
            valid ? ActiveReadReplyKind.ValidPositive : ActiveReadReplyKind.Malformed, reason, measurement);
    }
}
