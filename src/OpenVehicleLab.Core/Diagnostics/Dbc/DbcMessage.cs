using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>One broadcast message definition.</summary>
/// <param name="CanId">Identifier without the extended marker bit.</param>
/// <param name="IsExtended">True for a 29-bit identifier.</param>
/// <param name="Dlc">Declared number of data bytes, 0 to 8, or up to 64 for CAN FD.</param>
public sealed record DbcMessage(
    uint CanId,
    bool IsExtended,
    string Name,
    int Dlc,
    string Sender,
    ImmutableArray<DbcSignal> Signals);
