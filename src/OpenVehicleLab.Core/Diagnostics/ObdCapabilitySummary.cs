using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Summarizes discovered OBD parameter support per ECU and service without merging unknown ECUs.</summary>
public sealed record ObdCapabilitySummary(
    string SourceEcu,
    byte ServiceId,
    ImmutableArray<byte> DiscoveredBitmapRanges,
    ImmutableArray<byte> SupportedParameters,
    ImmutableArray<byte> SupportedUndecodedParameters,
    ImmutableArray<byte> UnsupportedParameters,
    ImmutableDictionary<byte, string> RawBitmapHexByRange,
    string DiscoveryStatus);
