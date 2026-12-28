using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Raw SAE J1979 CAN Service 06 monitor test result record.
/// Preserves MID, TID, UASID, and raw 16-bit values without inventing unverified units or pass/fail status.
/// </summary>
public sealed record ObdMonitorTestResult(
    string? SourceEcu,
    byte MonitorId,
    byte TestId,
    byte UnitAndScalingId,
    ushort RawTestValue,
    ushort RawMinLimit,
    ushort RawMaxLimit,
    string RawResponseHex,
    DiagnosticEvidenceReference? EvidenceReference = null)
{
    public static bool TryParseResponse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out ImmutableArray<ObdMonitorTestResult> results,
        out string? error,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        results = [];
        if (rawResponse.Length < 10 || rawResponse[0] != 0x46 || ((rawResponse.Length - 1) % 9) != 0)
        {
            error = $"Expected CAN Service 06 response (0x46 + N*9 bytes, >= 10 bytes), got {rawResponse.Length} byte(s).";
            return false;
        }

        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();
        DiagnosticEvidenceReference effectiveRef = evidenceReference ?? new DiagnosticEvidenceReference(
            null, null, null, null, null, normalizedEcu, rawHex, false);

        int count = (rawResponse.Length - 1) / 9;
        var builder = ImmutableArray.CreateBuilder<ObdMonitorTestResult>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> rec = rawResponse.Slice(1 + (i * 9), 9);
            builder.Add(new ObdMonitorTestResult(
                normalizedEcu,
                MonitorId: rec[0],
                TestId: rec[1],
                UnitAndScalingId: rec[2],
                RawTestValue: BinaryPrimitives.ReadUInt16BigEndian(rec.Slice(3, 2)),
                RawMinLimit: BinaryPrimitives.ReadUInt16BigEndian(rec.Slice(5, 2)),
                RawMaxLimit: BinaryPrimitives.ReadUInt16BigEndian(rec.Slice(7, 2)),
                rawHex,
                effectiveRef));
        }

        results = builder.ToImmutable();
        error = null;
        return true;
    }
}
