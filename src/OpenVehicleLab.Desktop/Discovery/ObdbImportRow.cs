using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Import;

namespace OpenVehicleLab.Desktop.Discovery;

/// <summary>One imported signal, or one item of the file that was left out and why.</summary>
public sealed record ObdbImportRow(
    string SignalId, string Target, string Request, string Unit, int? Level, string Status, string Reason)
{
    public static ObdbImportRow From(VehicleSignalDefinition signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return new(
            signal.SignalId,
            signal.Module ?? "any module",
            string.Create(CultureInfo.InvariantCulture, $"{signal.ServiceId:X2} {signal.DataIdentifier:X4}"),
            signal.Unit, signal.Level, "imported", string.Empty);
    }

    public static ObdbImportRow From(ObdbSkippedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(string.Empty, string.Empty, item.Item, string.Empty, null, "skipped", item.Reason);
    }
}
