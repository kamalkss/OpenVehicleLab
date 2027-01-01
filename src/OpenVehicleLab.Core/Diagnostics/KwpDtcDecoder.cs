using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Offline decoder for "58", the reply to KWP2000 ReadDiagnosticTroubleCodesByStatus (ISO 14230-3): a count, then two
/// bytes of code and one status byte for each. The status byte is kept as sent; its bits are not interpreted.
/// </summary>
public static class KwpDtcDecoder
{
    public const string DecoderId = "ovl.kwp.dtc.iso14230";
    public const string DecoderVersion = "1.0.0";
    public const string CodeFormat = "KWP-2Byte-ISO14230";

    public static ObdDtcParseResult Parse(
        ReadOnlySpan<byte> rawResponse, string? reportingEcu, DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? ecu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
        DiagnosticEvidenceReference evidence = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, ecu, rawHex, false);

        if (rawResponse.Length == 3 && rawResponse[0] == 0x7F && rawResponse[1] == 0x18)
        {
            DiagnosticQueryOutcome refused = rawResponse[2] switch
            {
                0x78 => DiagnosticQueryOutcome.ResponsePending,
                0x11 or 0x12 or 0x31 => DiagnosticQueryOutcome.UnsupportedOperation,
                _ => DiagnosticQueryOutcome.NegativeResponse,
            };
            return new ObdDtcParseResult(
                [], IsMalformed: false, IsNegativeResponse: true, rawResponse[2],
                $"KWP service 0x18 returned negative response 0x{rawResponse[2]:X2}.", rawHex, refused,
                NegativeResponseService: 0x18, EvidenceReference: evidence);
        }

        if (rawResponse.Length < 2 || rawResponse[0] != 0x58 || rawResponse.Length != 2 + (3 * rawResponse[1]))
        {
            return new ObdDtcParseResult(
                [], IsMalformed: true, IsNegativeResponse: false, NegativeResponseCode: null,
                "Not a complete 0x58 reply: its length does not match its count of codes.", rawHex,
                DiagnosticQueryOutcome.MalformedResponse, EvidenceReference: evidence);
        }

        var codes = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>(rawResponse[1]);
        for (int at = 2; at < rawResponse.Length; at += 3)
        {
            byte high = rawResponse[at];
            byte low = rawResponse[at + 1];
            if (high == 0 && low == 0)
            {
                continue;
            }

            string display = ObdDtcParser.DecodeTwoByteWord(high, low);
            codes.Add(new ParsedDiagnosticTroubleCode(
                [high, low], CodeFormat, ObdDtcParser.ClassifyNamespace(display[0], display[1], display[2]), display, ecu,
                DtcStatusCategory.Stored, ProtocolStatusByte: rawResponse[at + 2], FailureTypeByte: null,
                HasFreezeFrameReference: false, rawHex, DecoderId, DecoderVersion, evidence, ServiceId: 0x18));
        }

        return new ObdDtcParseResult(
            codes.ToImmutable(), IsMalformed: false, IsNegativeResponse: false, NegativeResponseCode: null,
            ErrorDetail: null, rawHex, EvidenceReference: evidence);
    }
}
