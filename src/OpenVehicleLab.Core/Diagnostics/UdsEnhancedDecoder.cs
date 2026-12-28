using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Pure offline decoder for selected ISO 14229-1 (UDS) read-only responses:
/// Service 0x19 (ReadDTCInformation sub-functions 0x02/0x0A) and Service 0x22 (ReadDataByIdentifier).
/// Preserves raw bytes, masks status bits against statusAvailabilityMask, avoids guessing unfamiliar 3-byte codes,
/// and decodes 0x22 DIDs strictly from validated and applicable VehicleDefinitionPacks.
/// </summary>
public static class UdsEnhancedDecoder
{
    public const string DtcDecoderId = "ovl.uds.dtc.v1";
    public const string DidDecoderId = "ovl.uds.did.v1";
    public const string DecoderVersion = "1.0.0";

    public static ObdDtcParseResult ParseReadDtcInformation(
        ReadOnlySpan<byte> rawResponse,
        string? reportingEcu,
        byte? expectedSubFunction = null,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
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
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                "UDS 0x19 response payload is empty.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        if (rawResponse[0] == 0x7F)
        {
            return ParseNegativeResponse(rawResponse, expectedService: 0x19, rawHex, effectiveRef);
        }

        if (rawResponse[0] != 0x59)
        {
            if (rawResponse[0] is >= 0x40 and <= 0x7E)
            {
                return new ObdDtcParseResult(
                    [],
                    IsMalformed: false,
                    IsNegativeResponse: false,
                    NegativeResponseCode: null,
                    $"Received positive response SID 0x{rawResponse[0]:X2}, unrelated to UDS 0x19 (expected 0x59).",
                    rawHex,
                    DiagnosticQueryOutcome.UnrelatedResponse,
                    EvidenceReference: effectiveRef);
            }

            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Unexpected UDS response SID 0x{rawResponse[0]:X2}; expected 0x59 or 0x7F.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        if (rawResponse.Length < 3)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Truncated UDS 0x59 response ({rawResponse.Length} byte(s)); expected >= 3 bytes (0x59, sub-function, statusAvailabilityMask).",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        byte subFunction = rawResponse[1];
        if (expectedSubFunction.HasValue && subFunction != expectedSubFunction.Value)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: false,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"UDS 0x59 sub-function 0x{subFunction:X2} is unrelated to expected sub-function 0x{expectedSubFunction.Value:X2}.",
                rawHex,
                DiagnosticQueryOutcome.UnrelatedResponse,
                EvidenceReference: effectiveRef);
        }

        if (subFunction is not (0x02 or 0x0A))
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: false,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"UDS 0x19 sub-function 0x{subFunction:X2} is outside supported offline sub-functions (0x02 reportDTCByStatusMask, 0x0A reportSupportedDTC).",
                rawHex,
                DiagnosticQueryOutcome.UnsupportedOperation,
                EvidenceReference: effectiveRef);
        }

        byte statusAvailabilityMask = rawResponse[2];
        int payloadLen = rawResponse.Length - 3;
        if ((payloadLen % 4) != 0)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Malformed UDS 0x59 0x{subFunction:X2} DTC list length {payloadLen}; expected a multiple of 4 bytes ([3-byte DTC + 1-byte status]*).",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        int dtcCount = payloadLen / 4;
        var detectedCodes = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>();
        var supportedOnlyCodes = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>();
        for (int i = 0; i < dtcCount; i++)
        {
            int offset = 3 + (i * 4);
            byte b0 = rawResponse[offset];
            byte b1 = rawResponse[offset + 1];
            byte b2 = rawResponse[offset + 2];
            byte status = rawResponse[offset + 3];

            (string displayCode, DtcNamespace dtcNamespace) = FormatThreeByteDtc(b0, b1, b2);
            byte effectiveStatus = (byte)(status & statusAvailabilityMask);
            byte unsupportedBits = (byte)(status & ~statusAvailabilityMask);
            string? unsupportedNote = unsupportedBits != 0
                ? $"Status byte 0x{status:X2} sets bit(s) 0x{unsupportedBits:X2} not declared in statusAvailabilityMask 0x{statusAvailabilityMask:X2}."
                : null;

            DtcStatusCategory category = ClassifyUdsStatus(effectiveStatus);
            var parsedCode = new ParsedDiagnosticTroubleCode(
                [b0, b1, b2],
                "UDS-3Byte-ISO14229",
                dtcNamespace,
                displayCode,
                normalizedEcu,
                category,
                ProtocolStatusByte: status,
                FailureTypeByte: b2,
                HasFreezeFrameReference: false,
                rawHex,
                DtcDecoderId,
                DecoderVersion,
                effectiveRef,
                StatusAvailabilityMask: statusAvailabilityMask,
                UnsupportedStatusBitsNote: unsupportedNote);

            // In reportSupportedDTC (0x0A), entries with zero testFailed/pending/confirmed bits (mask 0x0F)
            // represent ECU capabilities rather than active or stored detected faults.
            if (subFunction == 0x0A && (effectiveStatus & 0x0F) == 0)
            {
                supportedOnlyCodes.Add(parsedCode);
            }
            else
            {
                detectedCodes.Add(parsedCode);
            }
        }

        return new ObdDtcParseResult(
            detectedCodes.ToImmutable(),
            IsMalformed: false,
            IsNegativeResponse: false,
            NegativeResponseCode: null,
            ErrorDetail: null,
            rawHex,
            DiagnosticQueryOutcome.PositiveResponse,
            EvidenceReference: effectiveRef,
            SupportedNotDetectedCodes: supportedOnlyCodes.ToImmutable());
    }

    public static ImmutableArray<DecodedDiagnosticMeasurement> DecodeReadDataByIdentifier(
        ReadOnlySpan<byte> rawResponse,
        string? reportingEcu,
        ushort? expectedIdentifier16,
        VehicleDefinitionValidationResult? vehicleDefinitionResult,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            SessionId: null,
            AppendIndex: null,
            ClockSegmentId: null,
            TimestampTicks: null,
            SourceSequence: null,
            SourceEcu: normalizedEcu,
            RawHex: rawHex,
            IsManualInput: false);

        string sigFallback = expectedIdentifier16.HasValue ? $"uds.did_0x{expectedIdentifier16.Value:X4}" : "uds.did_unknown";
        if (rawResponse.IsEmpty)
        {
            return [BuildFailedMeasurement(sigFallback, normalizedEcu, expectedIdentifier16, SampleValidity.Invalid, CapabilityAvailability.Unknown, rawHex, DiagnosticQueryOutcome.MalformedResponse, "UDS 0x22 response payload is empty.", effectiveRef)];
        }

        if (rawResponse[0] == 0x7F)
        {
            ObdDtcParseResult nrc = ParseNegativeResponse(rawResponse, expectedService: 0x22, rawHex, effectiveRef);
            SampleValidity validity = nrc.IsMalformed ? SampleValidity.Invalid : SampleValidity.Missing;
            CapabilityAvailability avail = nrc.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation
                ? CapabilityAvailability.Unsupported
                : CapabilityAvailability.Unknown;
            return [BuildFailedMeasurement(sigFallback, normalizedEcu, expectedIdentifier16, validity, avail, rawHex, nrc.QueryOutcome, nrc.ErrorDetail, effectiveRef)];
        }

        if (rawResponse[0] != 0x62)
        {
            DiagnosticQueryOutcome outcome = rawResponse[0] is >= 0x40 and <= 0x7E
                ? DiagnosticQueryOutcome.UnrelatedResponse
                : DiagnosticQueryOutcome.MalformedResponse;
            return [BuildFailedMeasurement(sigFallback, normalizedEcu, expectedIdentifier16, SampleValidity.Invalid, CapabilityAvailability.Unknown, rawHex, outcome, $"Unexpected UDS SID 0x{rawResponse[0]:X2}; expected 0x62.", effectiveRef)];
        }

        if (rawResponse.Length < 4)
        {
            return [BuildFailedMeasurement(sigFallback, normalizedEcu, expectedIdentifier16, SampleValidity.Invalid, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.MalformedResponse, $"Truncated UDS 0x62 response ({rawResponse.Length} byte(s)); expected >= 4 bytes (0x62 + 2-byte DID + data).", effectiveRef)];
        }

        ushort actualDid = BinaryPrimitives.ReadUInt16BigEndian(rawResponse.Slice(1, 2));
        string didSignalFallback = $"uds.did_0x{actualDid:X4}";
        if (expectedIdentifier16.HasValue && actualDid != expectedIdentifier16.Value)
        {
            return [BuildFailedMeasurement(didSignalFallback, normalizedEcu, actualDid, SampleValidity.Invalid, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.UnrelatedResponse, $"UDS 0x62 DID 0x{actualDid:X4} does not match expected DID 0x{expectedIdentifier16.Value:X4}.", effectiveRef)];
        }

        if (vehicleDefinitionResult is null)
        {
            return [BuildFailedMeasurement(didSignalFallback, normalizedEcu, actualDid, SampleValidity.Missing, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.PositiveResponse, $"Positive UDS 0x22 DID 0x{actualDid:X4} preserved verbatim; no local vehicle definition loaded.", effectiveRef)];
        }

        if (!vehicleDefinitionResult.IsValid || vehicleDefinitionResult.Pack is null || !VehicleDefinitionEvaluator.AllowsDecoding(vehicleDefinitionResult.ApplicabilityStatus))
        {
            string blockedReason = $"Decoding blocked for DID 0x{actualDid:X4} ({vehicleDefinitionResult.ApplicabilityStatus}): {vehicleDefinitionResult.ApplicabilitySummary}";
            return [BuildFailedMeasurement(didSignalFallback, normalizedEcu, actualDid, SampleValidity.Missing, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.PositiveResponse, blockedReason, effectiveRef)];
        }

        return DecodeSignals(rawResponse.Slice(3), 0x22, actualDid, normalizedEcu, rawHex, vehicleDefinitionResult, effectiveRef);
    }

    /// <summary>Decodes a "61 id data" reply to a 0x21 read. Nothing here sends a request.</summary>
    public static ImmutableArray<DecodedDiagnosticMeasurement> DecodeReadDataByLocalIdentifier(
        ReadOnlySpan<byte> rawResponse,
        string? reportingEcu,
        ushort? expectedIdentifier,
        VehicleDefinitionValidationResult? vehicleDefinitionResult,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? ecu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, ecu, rawHex, false);

        DecodedDiagnosticMeasurement Failed(SampleValidity validity, DiagnosticQueryOutcome outcome, string? reason) =>
            BuildFailedMeasurement(
                expectedIdentifier.HasValue ? $"local.id_0x{expectedIdentifier.Value:X2}" : "local.id_unknown",
                ecu, expectedIdentifier, validity, CapabilityAvailability.Unknown, rawHex, outcome, reason, effectiveRef)
                with { ServiceId = 0x21 };

        if (rawResponse.Length == 3 && rawResponse[0] == 0x7F)
        {
            ObdDtcParseResult refused = ParseNegativeResponse(rawResponse, expectedService: 0x21, rawHex, effectiveRef);
            return [Failed(SampleValidity.Missing, refused.QueryOutcome, refused.ErrorDetail)];
        }

        if (rawResponse.Length < 3 || rawResponse[0] != 0x61 || (expectedIdentifier.HasValue && rawResponse[1] != expectedIdentifier.Value))
        {
            return [Failed(SampleValidity.Invalid, DiagnosticQueryOutcome.MalformedResponse, "Not a complete reply to this 0x21 read.")];
        }

        ushort id = rawResponse[1];
        if (vehicleDefinitionResult is not { IsValid: true, Pack: not null }
            || !VehicleDefinitionEvaluator.AllowsDecoding(vehicleDefinitionResult.ApplicabilityStatus))
        {
            return [Failed(SampleValidity.Missing, DiagnosticQueryOutcome.PositiveResponse,
                $"Reply to 0x21 0x{id:X2} kept as sent: no vehicle definition applies.")];
        }

        return DecodeSignals(rawResponse.Slice(2), 0x21, id, ecu, rawHex, vehicleDefinitionResult, effectiveRef);
    }

    internal static ImmutableArray<DecodedDiagnosticMeasurement> DecodeSignals(
        ReadOnlySpan<byte> dataBytes,
        byte serviceId,
        ushort actualDid,
        string? normalizedEcu,
        string rawHex,
        VehicleDefinitionValidationResult vehicleDefinitionResult,
        DiagnosticEvidenceReference effectiveRef)
    {
        VehicleDefinitionPack pack = vehicleDefinitionResult.Pack!;
        VehicleSignalDefinition[] matchingSignals = pack.Signals
            .Where(s => s.ServiceId == serviceId && s.DataIdentifier == actualDid && s.IsFrom(normalizedEcu))
            .ToArray();
        if (matchingSignals.Length == 0)
        {
            return [BuildFailedMeasurement($"uds.did_0x{actualDid:X4}", normalizedEcu, actualDid, SampleValidity.Missing, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.PositiveResponse, $"No signal defined in '{pack.DefinitionId}' for 0x{serviceId:X2} identifier 0x{actualDid:X4}.", effectiveRef) with { ServiceId = serviceId }];
        }

        string defVer = $"{pack.DefinitionId}@{pack.DefinitionVersion} ({vehicleDefinitionResult.ApplicabilityStatus})";
        var results = ImmutableArray.CreateBuilder<DecodedDiagnosticMeasurement>(matchingSignals.Length);

        foreach (VehicleSignalDefinition sig in matchingSignals)
        {
            if (sig.Level == 0)
            {
                results.Add(BuildFailedMeasurement(sig.SignalId, normalizedEcu, actualDid, SampleValidity.Missing, CapabilityAvailability.Supported, rawHex, DiagnosticQueryOutcome.PositiveResponse, $"'{sig.SignalId}' is level 0 (only reported): no value is shown.", effectiveRef) with { ServiceId = serviceId });
                continue;
            }

            if (sig.TryDecodeDataBytes(dataBytes, out FixedPointValue? fp, out _, out string? decodeError))
            {
                results.Add(new DecodedDiagnosticMeasurement(
                    sig.SignalId,
                    DiagnosticEntityKind.EcuCalculatedMeasurement,
                    normalizedEcu,
                    serviceId,
                    (byte)(actualDid & 0xFF),
                    FrameNumber: null,
                    CapabilityAvailability.Supported,
                    SampleValidity.Valid,
                    sig.Unit,
                    fp,
                    rawHex,
                    DidDecoderId,
                    DecoderVersion,
                    defVer,
                    FailureReason: sig.Level is 1 or 2
                        ? $"Level {sig.Level} definition, unconfirmed: not yet cross-checked."
                        : vehicleDefinitionResult.ApplicabilityStatus == VehicleDefinitionApplicabilityStatus.CandidateApplicable
                        ? $"Candidate/Unverified definition ({sig.VerificationStatus}); raw bytes verified only within loaded definition."
                        : null,
                    DiagnosticQueryOutcome.PositiveResponse,
                    effectiveRef,
                    EnhancedIdentifier16: actualDid));
            }
            else
            {
                results.Add(new DecodedDiagnosticMeasurement(
                    sig.SignalId,
                    DiagnosticEntityKind.EcuCalculatedMeasurement,
                    normalizedEcu,
                    serviceId,
                    (byte)(actualDid & 0xFF),
                    FrameNumber: null,
                    CapabilityAvailability.Supported,
                    SampleValidity.Invalid,
                    sig.Unit,
                    Value: null,
                    rawHex,
                    DidDecoderId,
                    DecoderVersion,
                    defVer,
                    FailureReason: decodeError,
                    DiagnosticQueryOutcome.MalformedResponse,
                    effectiveRef,
                    EnhancedIdentifier16: actualDid));
            }
        }

        return results.ToImmutable();
    }

    private static ObdDtcParseResult ParseNegativeResponse(
        ReadOnlySpan<byte> rawResponse,
        byte expectedService,
        string rawHex,
        DiagnosticEvidenceReference effectiveRef)
    {
        if (rawResponse.Length != 3)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Malformed UDS negative response length {rawResponse.Length}; expected 3 bytes.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        byte negSid = rawResponse[1];
        byte nrc = rawResponse[2];
        if (negSid != expectedService)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: false,
                IsNegativeResponse: true,
                nrc,
                $"Negative response targets service 0x{negSid:X2}, unrelated to expected service 0x{expectedService:X2} (nrc=0x{nrc:X2}).",
                rawHex,
                DiagnosticQueryOutcome.UnrelatedResponse,
                negSid,
                effectiveRef);
        }

        DiagnosticQueryOutcome nrcOutcome = nrc switch
        {
            0x78 => DiagnosticQueryOutcome.ResponsePending,
            0x11 or 0x12 or 0x31 => DiagnosticQueryOutcome.UnsupportedOperation,
            _ => DiagnosticQueryOutcome.NegativeResponse,
        };

        return new ObdDtcParseResult(
            [],
            IsMalformed: false,
            IsNegativeResponse: true,
            nrc,
            $"UDS service 0x{negSid:X2} returned negative response 0x{nrc:X2}.",
            rawHex,
            nrcOutcome,
            negSid,
            effectiveRef);
    }

    internal static (string DisplayCode, DtcNamespace Namespace) FormatThreeByteDtc(byte b0, byte b1, byte b2)
    {
        char prefix = ((b0 >> 6) & 0x03) switch
        {
            0 => 'P',
            1 => 'C',
            2 => 'B',
            _ => 'U',
        };
        int catDigit = (b0 >> 4) & 0x03;
        bool standard = catDigit == 0 || (catDigit == 2 && prefix == 'P');
        string code = $"{prefix}{catDigit}{b0 & 0x0F:X1}{b1:X2}";

        // With a failure type byte the code is written with it, as in P0100-13. A maker's own code stays the maker's.
        if (b2 != 0x00)
        {
            return ($"{code}-{b2:X2}", standard ? DtcNamespace.SaeJ2012Standard : DtcNamespace.ManufacturerSpecific);
        }

        // Without one, a maker's code stays as its three bytes, so it is never read as a generic code.
        return standard
            ? (code, DtcNamespace.SaeJ2012Standard)
            : ($"UDS-0x{b0:X2}{b1:X2}{b2:X2}", DtcNamespace.RawProtocolSpecific);
    }

    internal static DtcStatusCategory ClassifyUdsStatus(byte effectiveStatus)
    {
        if ((effectiveStatus & 0x08) != 0)
        {
            return DtcStatusCategory.Stored;
        }

        if ((effectiveStatus & 0x04) != 0)
        {
            return DtcStatusCategory.Pending;
        }

        return effectiveStatus != 0 ? DtcStatusCategory.Stored : DtcStatusCategory.Unknown;
    }

    private static DecodedDiagnosticMeasurement BuildFailedMeasurement(
        string signalId,
        string? ecu,
        ushort? did,
        SampleValidity validity,
        CapabilityAvailability availability,
        string rawHex,
        DiagnosticQueryOutcome outcome,
        string? failureReason,
        DiagnosticEvidenceReference effectiveRef) =>
        new(
            signalId,
            DiagnosticEntityKind.EcuCalculatedMeasurement,
            ecu,
            0x22,
            did.HasValue ? (byte)(did.Value & 0xFF) : (byte)0x00,
            FrameNumber: null,
            availability,
            validity,
            Unit: null,
            Value: null,
            rawHex,
            DidDecoderId,
            DecoderVersion,
            DefinitionVersion: "none",
            FailureReason: failureReason,
            QueryOutcome: outcome,
            EvidenceReference: effectiveRef,
            EnhancedIdentifier16: did);
}
