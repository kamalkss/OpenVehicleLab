using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of parsing a raw OBD DTC response payload, including correlation mismatches and negative/malformed responses.</summary>
public sealed record ObdDtcParseResult(
    ImmutableArray<ParsedDiagnosticTroubleCode> Codes,
    bool IsMalformed,
    bool IsNegativeResponse,
    byte? NegativeResponseCode,
    string? ErrorDetail,
    string RawResponseHex,
    DiagnosticQueryOutcome QueryOutcome = DiagnosticQueryOutcome.PositiveResponse,
    byte? NegativeResponseService = null,
    DiagnosticEvidenceReference? EvidenceReference = null,
    ImmutableArray<ParsedDiagnosticTroubleCode> SupportedNotDetectedCodes = default);
