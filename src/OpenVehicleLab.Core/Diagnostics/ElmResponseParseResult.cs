using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of parsing a single prompt-terminated ELM/STN response exchange.</summary>
public sealed record ElmResponseParseResult(
    ElmResponseStatus Status,
    ImmutableArray<ElmParsedResponderPayload> Responders,
    string RawTranscript,
    string? ErrorDetail);
