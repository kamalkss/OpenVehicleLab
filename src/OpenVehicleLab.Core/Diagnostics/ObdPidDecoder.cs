using System.Buffers.Binary;
using System.Collections.Frozen;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Pure offline decoder for SAE J1979 Services 01 (current) and 02 (freeze-frame) PIDs and support bitmaps.
/// Enforces request-response correlation, preserves Unsupported vs Supported-Undecoded vs Missing vs Valid(0),
/// and never fabricates numeric values on failure.
/// </summary>
public static class ObdPidDecoder
{
    public const string DecoderId = "ovl.obd.pid.j1979";
    public const string DecoderVersion = "2.0.0";
    public const string DefinitionVersion = ObdPidCatalog.DefinitionVersion;

    public static bool TryParseSupportedPidMask(
        ReadOnlySpan<byte> rawResponse,
        out uint mask,
        out string? error)
    {
        return TryParseSupportedPidBitmap(rawResponse, out _, out _, out mask, out error);
    }

    public static bool TryParseSupportedPidBitmap(
        ReadOnlySpan<byte> rawResponse,
        out byte serviceId,
        out byte rangeBase,
        out uint mask,
        out string? error)
    {
        serviceId = 0;
        rangeBase = 0;
        mask = 0;

        if (rawResponse.Length == 0)
        {
            error = "Supported-PID bitmap payload is empty.";
            return false;
        }

        if (rawResponse[0] is not (0x41 or 0x42))
        {
            error = $"Expected Service 01 (0x41) or 02 (0x42) bitmap response, got 0x{rawResponse[0]:X2}.";
            return false;
        }

        serviceId = (byte)(rawResponse[0] - 0x40);
        int expectedLength = serviceId == 0x02 ? 7 : 6;
        if (rawResponse.Length != expectedLength)
        {
            error = $"Expected {expectedLength}-byte Service 0x{serviceId:X2} bitmap response, got {rawResponse.Length} byte(s).";
            return false;
        }

        rangeBase = rawResponse[1];
        if (!ObdCapabilityTracker.IsBitmapParameter(rangeBase))
        {
            error = $"Parameter 0x{rangeBase:X2} is not a supported-PID bitmap range base.";
            return false;
        }

        int maskOffset = serviceId == 0x02 ? 3 : 2;
        mask = BinaryPrimitives.ReadUInt32BigEndian(rawResponse.Slice(maskOffset, 4));
        error = null;
        return true;
    }

    public static bool IsPidSupported(uint mask, byte pid) =>
        ObdCapabilityTracker.IsPidBitSet(0x00, mask, pid);

    public static DecodedDiagnosticMeasurement DecodeResponse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        uint? supportedPidMask = null,
        byte? expectedPid = null,
        byte? expectedService = null,
        byte? expectedFrame = null,
        CapabilityAvailability? declaredAvailability = null,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            SessionId: null,
            AppendIndex: null,
            ClockSegmentId: null,
            TimestampTicks: null,
            SourceSequence: null,
            SourceEcu: normalizedEcu,
            RawHex: rawHex,
            IsManualInput: false);

        if (rawResponse.IsEmpty)
        {
            return FailureResult(
                normalizedEcu,
                expectedService ?? 0,
                expectedPid ?? 0,
                expectedFrame,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                DiagnosticQueryOutcome.MalformedResponse,
                rawHex,
                effectiveRef,
                "OBD PID response payload is empty.");
        }

        if (rawResponse[0] == 0x7F)
        {
            if (rawResponse.Length != 3)
            {
                return FailureResult(
                    normalizedEcu,
                    expectedService ?? 0,
                    expectedPid ?? 0,
                    expectedFrame,
                    CapabilityAvailability.Unknown,
                    SampleValidity.Invalid,
                    DiagnosticQueryOutcome.MalformedResponse,
                    rawHex,
                    effectiveRef,
                    $"Malformed negative response length {rawResponse.Length}; expected 3 bytes.");
            }

            byte negSid = rawResponse[1];
            byte nrc = rawResponse[2];
            if (expectedService.HasValue && negSid != expectedService.Value)
            {
                return FailureResult(
                    normalizedEcu,
                    negSid,
                    expectedPid ?? 0,
                    expectedFrame,
                    CapabilityAvailability.Unknown,
                    SampleValidity.Missing,
                    DiagnosticQueryOutcome.UnrelatedResponse,
                    rawHex,
                    effectiveRef,
                    $"Negative response targets service 0x{negSid:X2}, unrelated to expected service 0x{expectedService.Value:X2} (nrc=0x{nrc:X2}).");
            }

            DiagnosticQueryOutcome nrcOutcome = nrc switch
            {
                0x78 => DiagnosticQueryOutcome.ResponsePending,
                0x11 or 0x12 => DiagnosticQueryOutcome.UnsupportedOperation,
                _ => DiagnosticQueryOutcome.NegativeResponse,
            };
            CapabilityAvailability availability = nrc is 0x11 or 0x12
                ? CapabilityAvailability.Unsupported
                : CapabilityAvailability.Unknown;
            return FailureResult(
                normalizedEcu,
                negSid,
                expectedPid ?? 0,
                expectedFrame,
                availability,
                SampleValidity.Missing,
                nrcOutcome,
                rawHex,
                effectiveRef,
                $"ECU returned negative response 0x7F (service=0x{negSid:X2}, nrc=0x{nrc:X2}).");
        }

        byte responseSid = rawResponse[0];
        if (responseSid is not (0x41 or 0x42))
        {
            return FailureResult(
                normalizedEcu,
                responseSid,
                expectedPid ?? 0,
                expectedFrame,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                DiagnosticQueryOutcome.MalformedResponse,
                rawHex,
                effectiveRef,
                $"Unexpected OBD PID response service ID 0x{responseSid:X2}; expected 0x41 or 0x42.");
        }

        byte serviceId = (byte)(responseSid - 0x40);
        bool isFreezeFrame = responseSid == 0x42;
        int headerLength = isFreezeFrame ? 3 : 2;
        if (rawResponse.Length < headerLength)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                expectedPid ?? 0,
                expectedFrame,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                DiagnosticQueryOutcome.MalformedResponse,
                rawHex,
                effectiveRef,
                $"Truncated OBD Service 0x{serviceId:X2} response ({rawResponse.Length} byte(s)).");
        }

        byte pid = rawResponse[1];
        byte? frameNumber = isFreezeFrame ? rawResponse[2] : null;

        if (expectedService.HasValue && serviceId != expectedService.Value)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Unknown,
                SampleValidity.Missing,
                DiagnosticQueryOutcome.UnrelatedResponse,
                rawHex,
                effectiveRef,
                $"Response service 0x{serviceId:X2} does not match expected service 0x{expectedService.Value:X2}.");
        }

        if (expectedPid.HasValue && pid != expectedPid.Value)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Unknown,
                SampleValidity.Missing,
                DiagnosticQueryOutcome.UnrelatedResponse,
                rawHex,
                effectiveRef,
                $"Response PID 0x{pid:X2} does not match expected PID 0x{expectedPid.Value:X2}.");
        }

        if (isFreezeFrame && expectedFrame.HasValue && frameNumber != expectedFrame.Value)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Unknown,
                SampleValidity.Missing,
                DiagnosticQueryOutcome.UnrelatedResponse,
                rawHex,
                effectiveRef,
                $"Freeze-frame index {frameNumber} does not match expected frame {expectedFrame.Value}.");
        }

        CapabilityAvailability? effectiveSupport = declaredAvailability;
        if (effectiveSupport is null && supportedPidMask.HasValue && pid is >= 0x01 and <= 0x20)
        {
            effectiveSupport = IsPidSupported(supportedPidMask.Value, pid)
                ? CapabilityAvailability.Supported
                : CapabilityAvailability.Unsupported;
        }

        if (effectiveSupport == CapabilityAvailability.Unsupported)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Unsupported,
                SampleValidity.Missing,
                DiagnosticQueryOutcome.UnsupportedOperation,
                rawHex,
                effectiveRef,
                $"PID 0x{pid:X2} is marked unsupported by ECU capability bitmap.");
        }

        ReadOnlySpan<byte> data = rawResponse[headerLength..];
        if (!ObdPidCatalog.TryGet(pid, out ObdPidDefinition? def) || def is null)
        {
            CapabilityAvailability avail = effectiveSupport ?? CapabilityAvailability.Unknown;
            string reason = avail == CapabilityAvailability.Supported
                ? $"PID 0x{pid:X2} is declared supported by the ECU, but has no verified offline decoder in {DecoderId} {DecoderVersion}."
                : $"PID 0x{pid:X2} does not have a verified offline decoder in {DecoderId} {DecoderVersion}.";
            return new DecodedDiagnosticMeasurement(
                SignalIdForPid(pid),
                DiagnosticEntityKind.EcuCalculatedMeasurement,
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                avail,
                SampleValidity.Missing,
                Unit: null,
                Value: null,
                rawHex,
                DecoderId,
                DecoderVersion,
                DefinitionVersion,
                reason,
                DiagnosticQueryOutcome.PositiveResponse,
                effectiveRef);
        }

        if (data.Length != def.ExpectedByteLength && data.Length != def.OtherByteLength)
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                DiagnosticQueryOutcome.MalformedResponse,
                rawHex,
                effectiveRef,
                $"PID 0x{pid:X2} requires {def.ExpectedByteLength} data byte(s), got {data.Length}.");
        }

        if (def.IsPresent is { } present && !present(data))
        {
            return FailureResult(
                normalizedEcu,
                serviceId,
                pid,
                frameNumber,
                CapabilityAvailability.Supported,
                SampleValidity.Missing,
                DiagnosticQueryOutcome.PositiveResponse,
                rawHex,
                effectiveRef,
                $"The module says it has no {def.SignalId}.") with { SignalId = def.SignalId };
        }

        return new DecodedDiagnosticMeasurement(
            def.SignalId,
            def.EntityKind,
            normalizedEcu,
            serviceId,
            pid,
            frameNumber,
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            def.Unit,
            def.DecodeValue(data),
            rawHex,
            DecoderId,
            DecoderVersion,
            DefinitionVersion,
            FailureReason: null,
            DiagnosticQueryOutcome.PositiveResponse,
            effectiveRef);
    }

    /// <summary>The second coolant sensor of item 0x67, or null when the module did not send one.</summary>
    public static DecodedDiagnosticMeasurement? SecondCoolantSensor(DecodedDiagnosticMeasurement first)
    {
        ArgumentNullException.ThrowIfNull(first);
        if (first.ServiceId is not (0x01 or 0x02) || first.ParameterId != 0x67 || first.Availability != CapabilityAvailability.Supported)
        {
            return null;
        }

        byte[] reply = Convert.FromHexString(first.ServiceReplyHex);
        int at = first.ServiceId == 0x02 ? 3 : 2;
        return reply.Length == at + 3 && (reply[at] & 0x02) != 0
            ? first with
            {
                SignalId = "obd.coolant_temp_sensor2",
                Validity = SampleValidity.Valid,
                Unit = "degC",
                Value = new FixedPointValue(reply[at + 2] - 40L, 0),
                FailureReason = null,
            }
            : null;
    }

    /// <summary>The sensors after the first of items 0x78, 0x79 and 0x7C, by the bit of A that says each is there.</summary>
    private static readonly FrozenDictionary<byte, string[]> Further = new Dictionary<byte, string[]>
    {
        [0x78] = ["obd.egt_bank1_sensor2", "obd.egt_bank1_sensor3", "obd.egt_bank1_sensor4"],
        [0x79] = ["obd.egt_bank2_sensor2", "obd.egt_bank2_sensor3", "obd.egt_bank2_sensor4"],
        [0x7C] = ["obd.dpf_temp_bank1_outlet", "obd.dpf_temp_bank2_inlet", "obd.dpf_temp_bank2_outlet"],
    }.ToFrozenDictionary();

    /// <summary>The signals of the temperature items that share one reply with the first sensor.</summary>
    public static IEnumerable<string> FurtherSignalIds => Further.Values.SelectMany(static ids => ids);

    /// <summary>Whether this signal is one that a standard reply to this PID carries.</summary>
    public static bool IsReadingOf(byte pid, string signalId) =>
        (ObdPidCatalog.TryGet(pid, out ObdPidDefinition? definition) && definition!.SignalId == signalId)
        || (pid == 0x67 && signalId == "obd.coolant_temp_sensor2")
        || (pid == 0x66 && signalId == "obd.maf_sensor_b")
        || (Further.TryGetValue(pid, out string[]? others) && others.Contains(signalId, StringComparer.Ordinal));

    /// <summary>The values beside the first one in a reply that says which sensors it carries. Absent ones are not listed.</summary>
    public static IReadOnlyList<DecodedDiagnosticMeasurement> AdditionalSensors(DecodedDiagnosticMeasurement first)
    {
        ArgumentNullException.ThrowIfNull(first);
        if (SecondCoolantSensor(first) is { } coolant)
        {
            return [coolant];
        }

        byte pid = first.ParameterId;
        if (first.ServiceId is not (0x01 or 0x02)
            || first.Availability != CapabilityAvailability.Supported || (pid != 0x66 && !Further.ContainsKey(pid)))
        {
            return [];
        }

        byte[] data = Convert.FromHexString(first.ServiceReplyHex)[(first.ServiceId == 0x02 ? 3 : 2)..];
        DecodedDiagnosticMeasurement Sensor(string signal, long mantissa, sbyte exponent) => first with
        {
            SignalId = signal,
            Validity = SampleValidity.Valid,
            Value = new FixedPointValue(mantissa, exponent),
            FailureReason = null,
        };

        if (pid == 0x66)
        {
            return data.Length == 5 && (data[0] & 0x02) != 0
                ? [Sensor("obd.maf_sensor_b", ((data[3] * 256L) + data[4]) * 3_125L, -5)]
                : [];
        }

        var found = new List<DecodedDiagnosticMeasurement>(3);
        for (int i = 0; i < 3 && data.Length == 9; i++)
        {
            if ((data[0] & (0x02 << i)) != 0)
            {
                found.Add(Sensor(Further[pid][i], ((data[3 + (2 * i)] * 256L) + data[4 + (2 * i)]) - 400L, -1));
            }
        }

        return found;
    }

    public static bool TryDecodeFreezeFrameDtc(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out byte frameNumber,
        out ParsedDiagnosticTroubleCode? dtc,
        out string? error,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        frameNumber = 0;
        dtc = null;
        if (rawResponse.Length != 5 || rawResponse[0] != 0x42 || rawResponse[1] != 0x02)
        {
            error = $"Expected 5-byte Service 02 PID 0x02 (FreezeDTC) response starting with '42 02', got {rawResponse.Length} byte(s).";
            return false;
        }

        frameNumber = rawResponse[2];
        byte b0 = rawResponse[3];
        byte b1 = rawResponse[4];
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();
        if (b0 == 0 && b1 == 0)
        {
            error = null;
            return true;
        }

        string display = ObdDtcParser.DecodeTwoByteWord(b0, b1);
        DtcNamespace ns = ObdDtcParser.ClassifyNamespace(display[0], display[1], display[2]);
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, normalizedEcu, rawHex, false);

        dtc = new ParsedDiagnosticTroubleCode(
            [b0, b1],
            "SAE-J2012-2Byte",
            ns,
            display,
            normalizedEcu,
            DtcStatusCategory.Stored,
            ProtocolStatusByte: null,
            FailureTypeByte: null,
            HasFreezeFrameReference: true,
            rawHex,
            DecoderId,
            DecoderVersion,
            effectiveRef);
        error = null;
        return true;
    }

    public static string SignalIdForPid(byte pid) =>
        ObdPidCatalog.TryGet(pid, out ObdPidDefinition? def) && def is not null
            ? def.SignalId
            : $"obd.pid_0x{pid:X2}";

    private static DecodedDiagnosticMeasurement FailureResult(
        string? ecu,
        byte serviceId,
        byte pid,
        byte? frameNumber,
        CapabilityAvailability availability,
        SampleValidity validity,
        DiagnosticQueryOutcome outcome,
        string rawHex,
        DiagnosticEvidenceReference evidenceRef,
        string reason)
    {
        ObdPidCatalog.TryGet(pid, out ObdPidDefinition? def);
        return new DecodedDiagnosticMeasurement(
            def?.SignalId ?? $"obd.pid_0x{pid:X2}",
            def?.EntityKind ?? DiagnosticEntityKind.EcuCalculatedMeasurement,
            ecu,
            serviceId,
            pid,
            frameNumber,
            availability,
            validity,
            def?.Unit,
            Value: null,
            rawHex,
            DecoderId,
            DecoderVersion,
            DefinitionVersion,
            reason,
            outcome,
            evidenceRef);
    }
}
