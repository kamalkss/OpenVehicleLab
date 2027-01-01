using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>One signal of the pack, and whether it may be asked for.</summary>
internal sealed record EnhancedSensorSelectionRow(
    string SignalId, string DisplayName, string Module, string ServiceAndDid, string Unit, int? Level, bool IsAskable,
    string LockReason, bool Included)
{
    public string Text => IsAskable
        ? $"{DisplayName} ({Unit})   {Module}   {ServiceAndDid}   level {Level}"
        : $"{DisplayName} ({Unit})   {Module}   {ServiceAndDid}   Locked: {LockReason}";

    public static EnhancedSensorSelectionRow From(VehicleSignalDefinition signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        string lockReason = !EnhancedReadGuard.MayBeAsked(signal) ? "Verify with Dual-Anchor Trial first"
            : signal.Target is null ? "The pack names no module for it"
            : RequestFor(signal) is not { Length: > 0 } request || EnhancedReadGuard.Refusal(signal.Target, request) is not null
                ? "This request is never sent"
                : string.Empty;
        string identifier = signal.DataIdentifier is { } id
            ? id.ToString(signal.ServiceId == 0x22 ? "X4" : "X2", CultureInfo.InvariantCulture)
            : "?";
        return new(
            signal.SignalId, signal.DisplayName, signal.Module ?? "?",
            string.Create(CultureInfo.InvariantCulture, $"{signal.ServiceId:X2} {identifier}"), signal.Unit, signal.Level,
            lockReason.Length == 0, lockReason, lockReason.Length == 0);
    }

    /// <summary>The request for a 21 or 22 signal, or empty for any other.</summary>
    public static byte[] RequestFor(VehicleSignalDefinition signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        return (signal.ServiceId, signal.DataIdentifier) switch
        {
            (0x21, ushort id and <= 0xFF) => [0x21, (byte)id],
            (0x22, ushort id) => [0x22, (byte)(id >> 8), (byte)id],
            _ => [],
        };
    }
}
