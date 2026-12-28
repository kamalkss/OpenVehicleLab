using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. One synthetic ECU: a label (never a CAN identifier), its Service 01 bitmap for PIDs 01-20,
/// the data bytes it reports per PID and any scripted faults.
/// </summary>
internal sealed record SyntheticEcu(
    ResponderId Id,
    uint SupportBitmap0100,
    ImmutableDictionary<byte, ImmutableArray<byte>> Data,
    ImmutableDictionary<byte, SyntheticEcuFault> Faults);
