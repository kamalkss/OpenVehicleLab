using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Parsed diagnostic trouble code preserving raw bytes, namespace, ECU context, and evidence reference.</summary>
public sealed record ParsedDiagnosticTroubleCode(
    ImmutableArray<byte> RawBytes,
    string CodeFormat,
    DtcNamespace Namespace,
    string DisplayCode,
    string? ReportingEcu,
    DtcStatusCategory StatusCategory,
    byte? ProtocolStatusByte,
    byte? FailureTypeByte,
    bool HasFreezeFrameReference,
    string SourceResponseHex,
    string DecoderId,
    string DecoderVersion,
    DiagnosticEvidenceReference? EvidenceReference = null,
    byte? StatusAvailabilityMask = null,
    string? UnsupportedStatusBitsNote = null,
    byte? ServiceId = null,
    byte? SeverityByte = null)
{
    private bool HasSuffix => FailureTypeByte is > 0 && DisplayCode.Length == 8 && DisplayCode[5] == '-';

    /// <summary>The five-character code without its failure type, which is what knowledge is filed under.</summary>
    public string BaseCode => HasSuffix ? DisplayCode[..5] : DisplayCode;

    public string? FailureTypeDescription => HasSuffix ? UdsFailureTypeByteCatalog.Describe(FailureTypeByte!.Value) : null;
}
