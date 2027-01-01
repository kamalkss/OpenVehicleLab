using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Pure offline parser for SAE J2012 manual codes and CAN SAE J1979 Services 03/07/0A raw responses.
/// Preserves original bytes, enforces request-response correlation, classifies J2012 namespaces accurately,
/// and never invents freeze-frame links or descriptions.
/// </summary>
public static class ObdDtcParser
{
    public const string DecoderId = "ovl.obd.dtc.j2012";
    public const string DecoderVersion = "1.1.0";

    public static bool TryParseManual(
        string? input,
        out ParsedDiagnosticTroubleCode? code,
        out string? error)
    {
        code = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Diagnostic code input cannot be empty.";
            return false;
        }

        string normalized = input.Trim().ToUpperInvariant();
        if (normalized.Length != 5)
        {
            error = $"Expected a 5-character SAE J2012 code (for example 'P0118'), got '{input.Trim()}'.";
            return false;
        }

        int systemBits = normalized[0] switch
        {
            'P' => 0,
            'C' => 1,
            'B' => 2,
            'U' => 3,
            _ => -1,
        };

        if (systemBits < 0)
        {
            error = $"Unsupported DTC system prefix '{normalized[0]}'; expected P, C, B, or U.";
            return false;
        }

        if (normalized[1] is < '0' or > '3')
        {
            error = $"Unsupported DTC category digit '{normalized[1]}' in '{normalized}'; expected 0..3.";
            return false;
        }

        if (!TryParseHexNibble(normalized[2], out int n2)
            || !TryParseHexNibble(normalized[3], out int n3)
            || !TryParseHexNibble(normalized[4], out int n4))
        {
            error = $"Invalid hexadecimal digit in DTC '{normalized}'.";
            return false;
        }

        int n1 = normalized[1] - '0';
        byte b0 = (byte)((systemBits << 6) | (n1 << 4) | n2);
        byte b1 = (byte)((n3 << 4) | n4);
        DtcNamespace dtcNamespace = ClassifyNamespace(normalized[0], normalized[1], normalized[2]);

        var evidenceRef = new DiagnosticEvidenceReference(
            SessionId: null,
            AppendIndex: null,
            ClockSegmentId: null,
            TimestampTicks: null,
            SourceSequence: null,
            SourceEcu: null,
            RawHex: Convert.ToHexString([b0, b1]),
            IsManualInput: true);

        code = new ParsedDiagnosticTroubleCode(
            [b0, b1],
            "SAE-J2012-2Byte",
            dtcNamespace,
            normalized,
            ReportingEcu: null,
            DtcStatusCategory.ManualEntry,
            ProtocolStatusByte: null,
            FailureTypeByte: null,
            HasFreezeFrameReference: false,
            SourceResponseHex: string.Empty,
            DecoderId,
            DecoderVersion,
            evidenceRef);
        error = null;
        return true;
    }

    public static ObdDtcParseResult ParseObdResponse(
        ReadOnlySpan<byte> rawResponse,
        string? reportingEcu,
        byte? expectedService = null,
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
                "OBD DTC response payload is empty.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        if (rawResponse[0] == 0x7F)
        {
            if (rawResponse.Length != 3)
            {
                return new ObdDtcParseResult(
                    [],
                    IsMalformed: true,
                    IsNegativeResponse: false,
                    NegativeResponseCode: null,
                    $"Malformed UDS/OBD negative response length {rawResponse.Length}; expected 3 bytes.",
                    rawHex,
                    DiagnosticQueryOutcome.MalformedResponse,
                    EvidenceReference: effectiveRef);
            }

            byte negSid = rawResponse[1];
            byte nrc = rawResponse[2];
            if (expectedService.HasValue && negSid != expectedService.Value)
            {
                return new ObdDtcParseResult(
                    [],
                    IsMalformed: false,
                    IsNegativeResponse: true,
                    nrc,
                    $"Negative response targets service 0x{negSid:X2}, unrelated to expected service 0x{expectedService.Value:X2} (nrc=0x{nrc:X2}).",
                    rawHex,
                    DiagnosticQueryOutcome.UnrelatedResponse,
                    negSid,
                    effectiveRef);
            }

            DiagnosticQueryOutcome nrcOutcome = nrc switch
            {
                0x78 => DiagnosticQueryOutcome.ResponsePending,
                0x11 or 0x12 => DiagnosticQueryOutcome.UnsupportedOperation,
                _ => DiagnosticQueryOutcome.NegativeResponse,
            };

            return new ObdDtcParseResult(
                [],
                IsMalformed: false,
                IsNegativeResponse: true,
                nrc,
                $"OBD service 0x{negSid:X2} returned negative response 0x{nrc:X2}.",
                rawHex,
                nrcOutcome,
                negSid,
                effectiveRef);
        }

        DtcStatusCategory statusCategory = rawResponse[0] switch
        {
            0x43 => DtcStatusCategory.Stored,
            0x47 => DtcStatusCategory.Pending,
            0x4A => DtcStatusCategory.Permanent,
            _ => DtcStatusCategory.Unknown,
        };

        if (statusCategory == DtcStatusCategory.Unknown)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Unexpected OBD DTC response service ID 0x{rawResponse[0]:X2}; expected 0x43, 0x47, or 0x4A.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        byte actualService = (byte)(rawResponse[0] - 0x40);
        if (expectedService.HasValue && actualService != expectedService.Value)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: false,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"Received DTC response for service 0x{actualService:X2}, unrelated to expected service 0x{expectedService.Value:X2}.",
                rawHex,
                DiagnosticQueryOutcome.UnrelatedResponse,
                EvidenceReference: effectiveRef);
        }

        // K-line has no count byte: [SID, dtc0_hi, dtc0_lo, ...], filled up with zeros.
        bool kLine = KLineResponseParser.IsKLineSource(normalizedEcu);
        if (kLine ? rawResponse.Length % 2 == 0 : rawResponse.Length < 2)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                kLine ? "The K-line code list is cut off." : "Truncated OBD DTC response missing DTC count byte.",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        int first = kLine ? 1 : 2;
        int declaredCount = kLine ? (rawResponse.Length - 1) / 2 : rawResponse[1];
        int expectedLength = checked(first + (declaredCount * 2));
        if (rawResponse.Length != expectedLength)
        {
            return new ObdDtcParseResult(
                [],
                IsMalformed: true,
                IsNegativeResponse: false,
                NegativeResponseCode: null,
                $"OBD DTC response length {rawResponse.Length} does not match declared DTC count {declaredCount} (expected {expectedLength} bytes).",
                rawHex,
                DiagnosticQueryOutcome.MalformedResponse,
                EvidenceReference: effectiveRef);
        }

        ImmutableArray<ParsedDiagnosticTroubleCode>.Builder codes = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>(declaredCount);
        for (int i = 0; i < declaredCount; i++)
        {
            int offset = first + (i * 2);
            byte b0 = rawResponse[offset];
            byte b1 = rawResponse[offset + 1];
            if (b0 == 0 && b1 == 0)
            {
                continue;
            }

            string displayCode = DecodeTwoByteWord(b0, b1);
            DtcNamespace dtcNamespace = ClassifyNamespace(displayCode[0], displayCode[1], displayCode[2]);
            codes.Add(new ParsedDiagnosticTroubleCode(
                [b0, b1],
                "SAE-J2012-2Byte",
                dtcNamespace,
                displayCode,
                normalizedEcu,
                statusCategory,
                ProtocolStatusByte: null,
                FailureTypeByte: null,
                HasFreezeFrameReference: false,
                rawHex,
                DecoderId,
                DecoderVersion,
                effectiveRef,
                ServiceId: actualService));
        }

        return new ObdDtcParseResult(
            codes.ToImmutable(),
            IsMalformed: false,
            IsNegativeResponse: false,
            NegativeResponseCode: null,
            ErrorDetail: null,
            rawHex,
            DiagnosticQueryOutcome.PositiveResponse,
            EvidenceReference: effectiveRef);
    }

    internal static string DecodeTwoByteWord(byte b0, byte b1)
    {
        char prefix = ((b0 >> 6) & 0x03) switch
        {
            0 => 'P',
            1 => 'C',
            2 => 'B',
            _ => 'U',
        };
        int d1 = (b0 >> 4) & 0x03;
        int d2 = b0 & 0x0F;
        int d3 = (b1 >> 4) & 0x0F;
        int d4 = b1 & 0x0F;
        return string.Create(CultureInfo.InvariantCulture, $"{prefix}{d1}{d2:X}{d3:X}{d4:X}");
    }

    /// <summary>
    /// Classifies SAE J2012 code ranges across P, C, B, U without guessing reserved sub-ranges.
    /// P0/P2/P34-P39/C0/B0/U0 -> Standard; P1/P30-P33/C1/C2/B1/B2/U1/U2 -> ManufacturerSpecific;
    /// P3A-P3F/C3/B3/U3 -> Reserved.
    /// </summary>
    internal static DtcNamespace ClassifyNamespace(char prefix, char categoryDigit, char thirdHexDigit)
    {
        if (categoryDigit == '0')
        {
            return DtcNamespace.SaeJ2012Standard;
        }

        if (categoryDigit == '1')
        {
            return DtcNamespace.ManufacturerSpecific;
        }

        if (categoryDigit == '2')
        {
            return prefix == 'P'
                ? DtcNamespace.SaeJ2012Standard
                : DtcNamespace.ManufacturerSpecific;
        }

        if (categoryDigit == '3')
        {
            if (prefix == 'P')
            {
                if (thirdHexDigit is >= '0' and <= '3')
                {
                    return DtcNamespace.ManufacturerSpecific;
                }

                if (thirdHexDigit is >= '4' and <= '9')
                {
                    return DtcNamespace.SaeJ2012Standard;
                }

                return DtcNamespace.Reserved;
            }

            return DtcNamespace.Reserved;
        }

        return DtcNamespace.Unknown;
    }

    private static bool TryParseHexNibble(char ch, out int value)
    {
        if (ch is >= '0' and <= '9')
        {
            value = ch - '0';
            return true;
        }

        if (ch is >= 'A' and <= 'F')
        {
            value = 10 + (ch - 'A');
            return true;
        }

        value = 0;
        return false;
    }
}
