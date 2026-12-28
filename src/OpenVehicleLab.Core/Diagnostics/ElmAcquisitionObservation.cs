using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Live ELM/STN acquisition observation surfaced to the Monitor before or after durable SQLite confirmation.</summary>
public sealed record ElmAcquisitionObservation(
    ElmApprovedOperation Operation,
    DateTimeOffset ObservedUtc,
    long RelativeTimestampTicks,
    string? SourceEcu,
    DecodedDiagnosticMeasurement? Measurement,
    ImmutableArray<ParsedDiagnosticTroubleCode> Dtcs,
    ElmResponseStatus AdapterStatus,
    DiagnosticQueryOutcome QueryOutcome,
    string RawTranscript,
    bool IsDurablyConfirmed,
    string? ErrorDetail = null);
