using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>The state of one identifier at one moment.</summary>
/// <param name="Count">Data frames seen so far.</param>
/// <param name="Latest">The latest data frame, or null when only remote requests were seen.</param>
/// <param name="Bytes">Its bytes, each compared with the data frame before it.</param>
/// <param name="IsLengthChanged">The latest data frame is longer or shorter than the one before.</param>
public sealed record CanIdRow(
    CanIdKey Key,
    long Count,
    long RemoteRequests,
    string RateText,
    CanIdActivity Activity,
    string ActivityText,
    CanRawEnvelopeV1? Latest,
    ImmutableArray<CanByteCell> Bytes,
    bool IsLengthChanged)
{
    public string IdText => Key.IsExtended ? $"0x{Key.CanId:X8}" : $"0x{Key.CanId:X3}";

    public string Format => (Key.IsExtended ? "EXT" : "STD")
        + (RemoteRequests > 0 ? string.Create(CultureInfo.InvariantCulture, $" + {RemoteRequests} RTR") : string.Empty);

    public int? Dlc => Latest?.Dlc;

    public string DlcText => Latest is null
        ? "-"
        : Latest.Dlc.ToString(CultureInfo.InvariantCulture) + (IsLengthChanged ? " (changed)" : string.Empty);

    /// <summary>Data frames of this identifier in the whole recording, when that is known.</summary>
    public long? TotalCount { get; init; }

    public string CountText => TotalCount is { } total
        ? string.Create(CultureInfo.InvariantCulture, $"{Count} of {total}")
        : Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>The whole row in words, for a screen reader.</summary>
    public string AccessibleName =>
        $"{IdText} {Format}, bus {Key.BusId}, {CountText} frames, {ActivityText}, {string.Join("; ", Bytes.Select(static b => b.AccessibleName))}";
}
