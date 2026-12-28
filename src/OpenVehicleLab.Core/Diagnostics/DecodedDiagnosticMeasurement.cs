using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Decoded OBD-II parameter measurement preserving availability, validity, correlation outcome, and evidence reference.</summary>
public sealed record DecodedDiagnosticMeasurement(
    string SignalId,
    DiagnosticEntityKind EntityKind,
    string? SourceEcu,
    byte ServiceId,
    byte ParameterId,
    byte? FrameNumber,
    CapabilityAvailability Availability,
    SampleValidity Validity,
    string? Unit,
    FixedPointValue? Value,
    string RawResponseHex,
    string DecoderId,
    string DecoderVersion,
    string DefinitionVersion,
    string? FailureReason,
    DiagnosticQueryOutcome QueryOutcome = DiagnosticQueryOutcome.PositiveResponse,
    DiagnosticEvidenceReference? EvidenceReference = null,
    ushort? EnhancedIdentifier16 = null)
{
    /// <summary>The reply as a Service 01 or 02 reply reads. A reading by 22 F4xx keeps its own bytes in the raw hex.</summary>
    public string ServiceReplyHex => ObdOnUds.ObdOnUdsDidMapper.ToServiceReplyHex(RawResponseHex);
}
