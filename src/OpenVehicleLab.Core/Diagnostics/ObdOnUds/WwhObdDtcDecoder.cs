using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.ObdOnUds;

/// <summary>
/// Offline decoder for the WWH-OBD lists of UDS service 0x19: 0x42 (by status and severity) and 0x55 (permanent codes).
/// Only the two-byte-and-failure-type forms of a code are read (format 0x00 or 0x04). Nothing here sends a request.
/// </summary>
public static class WwhObdDtcDecoder
{
    private const byte ByStatusAndSeverity = 0x42;
    private const byte Permanent = 0x55;

    public static bool Handles(ReadOnlySpan<byte> reply) =>
        reply.Length >= 2 && reply[0] == 0x59 && reply[1] is ByStatusAndSeverity or Permanent;

    public static ObdDtcParseResult Parse(
        ReadOnlySpan<byte> reply,
        string? reportingEcu,
        byte? expectedSubFunction,
        DiagnosticEvidenceReference evidenceReference)
    {
        ArgumentNullException.ThrowIfNull(evidenceReference);
        string rawHex = Convert.ToHexString(reply);
        ObdDtcParseResult Failed(DiagnosticQueryOutcome outcome, string why) => new(
            [], outcome == DiagnosticQueryOutcome.MalformedResponse, IsNegativeResponse: false, NegativeResponseCode: null,
            why, rawHex, outcome, EvidenceReference: evidenceReference);

        if (!Handles(reply))
        {
            return Failed(DiagnosticQueryOutcome.MalformedResponse, "Not a WWH-OBD fault code list.");
        }

        byte subFunction = reply[1];
        if (expectedSubFunction is { } asked && asked != subFunction)
        {
            return Failed(DiagnosticQueryOutcome.UnrelatedResponse, $"Reply 0x{subFunction:X2} does not answer 0x{asked:X2}.");
        }

        bool withSeverity = subFunction == ByStatusAndSeverity;
        // 59, sub-function, functional group, status mask, (severity mask), code format.
        int header = withSeverity ? 6 : 5;
        int size = withSeverity ? 5 : 4;
        if (reply.Length < header || (reply.Length - header) % size != 0)
        {
            return Failed(DiagnosticQueryOutcome.MalformedResponse, $"A WWH-OBD 0x{subFunction:X2} list of {reply.Length} byte(s) is cut short.");
        }

        byte format = reply[header - 1];
        if (format is not (0x00 or 0x04))
        {
            return Failed(DiagnosticQueryOutcome.UnsupportedOperation, $"Fault code format 0x{format:X2} is not decoded.");
        }

        byte statusMask = reply[3];
        string? ecu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
        var codes = ImmutableArray.CreateBuilder<ParsedDiagnosticTroubleCode>((reply.Length - header) / size);
        for (int at = header; at < reply.Length; at += size)
        {
            ReadOnlySpan<byte> record = reply.Slice(at, size);
            ReadOnlySpan<byte> code = record.Slice(withSeverity ? 1 : 0, 3);
            byte status = record[^1];
            (string display, DtcNamespace space) = UdsEnhancedDecoder.FormatThreeByteDtc(code[0], code[1], code[2]);
            codes.Add(new ParsedDiagnosticTroubleCode(
                [code[0], code[1], code[2]],
                "UDS-3Byte-WWHOBD",
                space,
                display,
                ecu,
                withSeverity ? UdsEnhancedDecoder.ClassifyUdsStatus((byte)(status & statusMask)) : DtcStatusCategory.Permanent,
                ProtocolStatusByte: status,
                FailureTypeByte: code[2],
                HasFreezeFrameReference: false,
                rawHex,
                UdsEnhancedDecoder.DtcDecoderId,
                UdsEnhancedDecoder.DecoderVersion,
                evidenceReference,
                StatusAvailabilityMask: statusMask,
                SeverityByte: withSeverity ? record[0] : null));
        }

        return new ObdDtcParseResult(
            codes.ToImmutable(), IsMalformed: false, IsNegativeResponse: false, NegativeResponseCode: null, ErrorDetail: null,
            rawHex, DiagnosticQueryOutcome.PositiveResponse, EvidenceReference: evidenceReference);
    }
}
