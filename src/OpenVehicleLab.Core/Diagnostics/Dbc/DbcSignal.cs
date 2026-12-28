using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>One signal inside a broadcast message. The layout was checked against the message length by <see cref="DbcParser"/>.</summary>
/// <param name="StartBit">
/// Start bit as written in the file: the lowest bit for <see cref="VehicleSignalByteOrder.LittleEndian"/> (Intel, <c>@1</c>),
/// the highest bit for <see cref="VehicleSignalByteOrder.BigEndian"/> (Motorola, <c>@0</c>).
/// </param>
/// <param name="Minimum">Lowest declared value. Zero together with a zero <paramref name="Maximum"/> means that no range was declared.</param>
/// <param name="ValueLabels">Text for raw values, from <c>VAL_</c>. Empty when the file has none.</param>
public sealed record DbcSignal(
    string Name,
    int StartBit,
    int BitLength,
    VehicleSignalByteOrder ByteOrder,
    bool IsSigned,
    decimal Scale,
    decimal Offset,
    decimal Minimum,
    decimal Maximum,
    string Unit,
    ImmutableDictionary<Int128, string> ValueLabels)
{
    /// <summary>
    /// Every imported signal starts at evidence level 1 (reviewed, unconfirmed). A file cannot raise its own level:
    /// levels 2 and 3 need observations of the owner's own car.
    /// </summary>
    public const int ImportedEvidenceLevel = 1;

    /// <summary>The scale of <see cref="VehicleSignalDefinition.Level"/>: 0 reported, 1 reviewed, 2 observed, 3 cross-checked.</summary>
    public int EvidenceLevel { get; } = ImportedEvidenceLevel;

    /// <summary>The switch of a multiplexed message (<c>M</c>). Its raw value says which page the frame carries.</summary>
    public bool IsMultiplexor { get; init; }

    /// <summary>The switch value under which this signal is present (<c>m3</c>), or null when it is always present.</summary>
    public uint? MultiplexValue { get; init; }

    public bool HasDeclaredRange => Minimum != 0m || Maximum != 0m;
}
