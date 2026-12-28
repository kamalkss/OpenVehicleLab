using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Input envelope pairing an observed raw diagnostic payload with request, ECU, verification, and evidence context.</summary>
public sealed record DiagnosticResponseEnvelope(
    string? SourceEcu,
    byte ServiceId,
    string RawHex,
    byte? ExpectedParameterId = null,
    string? Note = null,
    byte? ExpectedFrame = null,
    ObdRawPayloadKind PayloadKind = ObdRawPayloadKind.CompleteApplicationPayload,
    DiagnosticEvidenceReference? EvidenceReference = null,
    ProvenanceVerification EcuVerification = ProvenanceVerification.Unverified,
    ushort? ExpectedIdentifier16 = null,
    byte? ExpectedSubFunction = null);
