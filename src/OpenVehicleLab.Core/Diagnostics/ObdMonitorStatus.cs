using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Decoded SAE J1979 Service 01 PID 01 MIL &amp; monitor readiness status preserving raw status bytes.</summary>
public sealed record ObdMonitorStatus(
    string? SourceEcu,
    bool MilOn,
    int ConfirmedDtcCount,
    bool IsCompressionIgnition,
    ImmutableArray<byte> RawStatusBytes,
    string RawResponseHex,
    DiagnosticEvidenceReference? EvidenceReference = null)
{
    public static bool TryParse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out ObdMonitorStatus? status,
        out string? error,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        status = null;
        if (rawResponse.Length != 6 || rawResponse[0] != 0x41 || rawResponse[1] != 0x01)
        {
            error = $"Expected 6-byte Service 01 PID 0x01 response starting with '41 01', got {rawResponse.Length} byte(s).";
            return false;
        }

        byte a = rawResponse[2];
        byte b = rawResponse[3];
        byte c = rawResponse[4];
        byte d = rawResponse[5];
        string rawHex = Convert.ToHexString(rawResponse);
        string? normalizedEcu = string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim();

        status = new ObdMonitorStatus(
            normalizedEcu,
            MilOn: (a & 0x80) != 0,
            ConfirmedDtcCount: a & 0x7F,
            IsCompressionIgnition: (b & 0x08) != 0,
            [a, b, c, d],
            rawHex,
            evidenceReference ?? new DiagnosticEvidenceReference(null, null, null, null, null, normalizedEcu, rawHex, false));
        error = null;
        return true;
    }
}
