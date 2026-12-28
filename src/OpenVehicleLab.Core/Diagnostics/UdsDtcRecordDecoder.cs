using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One identifier in a snapshot record, or the whole body of an extended record.</summary>
/// <param name="Identifier">The data identifier, or null for an extended record.</param>
public sealed record UdsRecordValue(
    ushort? Identifier, string RawHex, ImmutableArray<DecodedDiagnosticMeasurement> Decoded);

/// <summary>One saved record of one fault code: a snapshot (0x19 0x04) or extended data (0x19 0x06).</summary>
public sealed record UdsDtcRecord(
    string? SourceEcu,
    byte SubFunction,
    string DisplayCode,
    DtcNamespace Namespace,
    byte Status,
    byte RecordNumber,
    ImmutableArray<UdsRecordValue> Values,
    DiagnosticEvidenceReference Evidence)
{
    /// <summary>Toyota's three-digit detail code, when a definition says where it is.</summary>
    public string? InfCode { get; init; }

    public int? OccurrenceCounter { get; init; }

    public int? AgingCounter { get; init; }

    /// <summary>Why part of the record is shown only as sent.</summary>
    public string? Note { get; init; }
}

public sealed record UdsDtcRecordResult(
    DiagnosticQueryOutcome Outcome, ImmutableArray<UdsDtcRecord> Records, string? ErrorDetail);

/// <summary>
/// Offline decoder for the replies "59 04" (saved values) and "59 06" (extended data) of one fault code. Neither reply
/// says how long its values are, so they are split only by the lengths an applicable definition declares.
/// </summary>
public static class UdsDtcRecordDecoder
{
    public const string InfCodeSignalId = "dtc.inf_code";
    public const string OccurrenceSignalId = "dtc.occurrence_counter";
    public const string AgingSignalId = "dtc.aging_counter";

    private const int HeaderLength = 6;
    private const string NotSplit = "A length is not known, so the rest of the reply is kept as sent and not split.";

    public static bool Handles(ReadOnlySpan<byte> rawResponse, byte? expectedSubFunction) =>
        expectedSubFunction is 0x04 or 0x06
        || (rawResponse.Length >= 2 && rawResponse[0] == 0x59 && rawResponse[1] is 0x04 or 0x06);

    public static UdsDtcRecordResult Parse(
        ReadOnlySpan<byte> rawResponse,
        string? reportingEcu,
        byte? expectedSubFunction,
        VehicleDefinitionValidationResult? definition,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        string rawHex = Convert.ToHexString(rawResponse);
        string? ecu = string.IsNullOrWhiteSpace(reportingEcu) ? null : reportingEcu.Trim();
        DiagnosticEvidenceReference evidence = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, ecu, rawHex, false);

        if (rawResponse.Length == 3 && rawResponse[0] == 0x7F && rawResponse[1] == 0x19)
        {
            DiagnosticQueryOutcome refused = rawResponse[2] switch
            {
                0x78 => DiagnosticQueryOutcome.ResponsePending,
                0x11 or 0x12 or 0x31 => DiagnosticQueryOutcome.UnsupportedOperation,
                _ => DiagnosticQueryOutcome.NegativeResponse,
            };
            return new UdsDtcRecordResult(refused, [], $"UDS service 0x19 returned negative response 0x{rawResponse[2]:X2}.");
        }

        if (rawResponse.Length < HeaderLength || rawResponse[0] != 0x59 || rawResponse[1] is not (0x04 or 0x06))
        {
            return Malformed("Not a complete 0x59 0x04 or 0x59 0x06 reply.");
        }

        byte subFunction = rawResponse[1];
        if (expectedSubFunction is { } asked && asked != subFunction)
        {
            return new UdsDtcRecordResult(
                DiagnosticQueryOutcome.UnrelatedResponse, [], $"0x59 0x{subFunction:X2} answers a different question.");
        }

        (string code, DtcNamespace space) = UdsEnhancedDecoder.FormatThreeByteDtc(rawResponse[2], rawResponse[3], rawResponse[4]);
        byte status = rawResponse[5];
        VehicleDefinitionPack? pack = definition is { IsValid: true, Pack: not null }
            && VehicleDefinitionEvaluator.AllowsDecoding(definition.ApplicabilityStatus)
                ? definition.Pack
                : null;
        var records = ImmutableArray.CreateBuilder<UdsDtcRecord>();

        for (int at = HeaderLength; at < rawResponse.Length;)
        {
            byte number = rawResponse[at++];
            var values = ImmutableArray.CreateBuilder<UdsRecordValue>();
            string? note = null;
            if (subFunction == 0x06)
            {
                if (at == rawResponse.Length)
                {
                    return Malformed($"Extended record 0x{number:X2} has no data.");
                }

                int? length = DeclaredLength(pack, 0x19, number, ecu);
                if (length > rawResponse.Length - at)
                {
                    return Malformed($"Extended record 0x{number:X2} is cut off.");
                }

                ReadOnlySpan<byte> body = rawResponse[at..(at + (length ?? (rawResponse.Length - at)))];
                values.Add(new UdsRecordValue(
                    null, Convert.ToHexString(body), Decode(body, 0x19, number, length, definition, ecu, rawHex, evidence)));
                note = length is null ? NotSplit : null;
                at += body.Length;
            }
            else
            {
                if (at == rawResponse.Length)
                {
                    return Malformed($"Snapshot record 0x{number:X2} is cut off.");
                }

                for (int left = rawResponse[at++]; left > 0 && note is null; left--)
                {
                    if (rawResponse.Length - at < 3)
                    {
                        return Malformed($"Snapshot record 0x{number:X2} is cut off.");
                    }

                    ushort identifier = BinaryPrimitives.ReadUInt16BigEndian(rawResponse.Slice(at, 2));
                    at += 2;
                    int? length = DeclaredLength(pack, 0x22, identifier, ecu);
                    if (length > rawResponse.Length - at)
                    {
                        return Malformed($"Identifier 0x{identifier:X4} is cut off.");
                    }

                    ReadOnlySpan<byte> body = rawResponse[at..(at + (length ?? (rawResponse.Length - at)))];
                    values.Add(new UdsRecordValue(
                        identifier, Convert.ToHexString(body),
                        Decode(body, 0x22, identifier, length, definition, ecu, rawHex, evidence)));
                    note = length is null ? NotSplit : null;
                    at += body.Length;
                }
            }

            UdsRecordValue[] parts = [.. values];
            records.Add(new UdsDtcRecord(ecu, subFunction, code, space, status, number, values.ToImmutable(), evidence)
            {
                Note = note,
                InfCode = Whole(parts, InfCodeSignalId) is int inf and <= 999
                    ? inf.ToString("000", CultureInfo.InvariantCulture)
                    : null,
                OccurrenceCounter = Whole(parts, OccurrenceSignalId),
                AgingCounter = Whole(parts, AgingSignalId),
            });
        }

        return new UdsDtcRecordResult(DiagnosticQueryOutcome.PositiveResponse, records.ToImmutable(), null);

        static UdsDtcRecordResult Malformed(string why) => new(DiagnosticQueryOutcome.MalformedResponse, [], why);
    }

    private static int? DeclaredLength(VehicleDefinitionPack? pack, byte service, ushort identifier, string? ecu) =>
        pack?.Signals.FirstOrDefault(s => s.ServiceId == service && s.DataIdentifier == identifier && s.DataLength is not null && s.IsFrom(ecu))?.DataLength;

    private static ImmutableArray<DecodedDiagnosticMeasurement> Decode(
        ReadOnlySpan<byte> body,
        byte service,
        ushort identifier,
        int? length,
        VehicleDefinitionValidationResult? definition,
        string? ecu,
        string rawHex,
        DiagnosticEvidenceReference evidence) =>
        length is null ? [] : UdsEnhancedDecoder.DecodeSignals(body, service, identifier, ecu, rawHex, definition!, evidence);

    private static int? Whole(UdsRecordValue[] values, string signalId)
    {
        DecodedDiagnosticMeasurement? found = values.SelectMany(static v => v.Decoded)
            .FirstOrDefault(m => m.SignalId == signalId && m.Validity == SampleValidity.Valid);
        return found?.Value is { } value && value.ScaleExponent == 0 && value.Mantissa is >= 0 and <= int.MaxValue
            ? (int)value.Mantissa
            : null;
    }
}
