using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One responding ECU's reassembled application payload parsed from an ELM/STN adapter transcript.</summary>
public sealed record ElmParsedResponderPayload(
    string? SourceEcu,
    ImmutableArray<byte> ApplicationPayload,
    bool IsIsoTpReassembled,
    string RawLines);
