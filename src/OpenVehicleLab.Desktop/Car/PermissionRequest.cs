using System.Collections.Immutable;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>What the person would allow with one click: these purposes, for this device and this build only.</summary>
/// <param name="Device">The name to show. It never holds an address or serial number.</param>
internal sealed record PermissionRequest(
    string Device, DeviceRole Role, string DeviceIdentity, string BuildId, ImmutableArray<OpenScope> Scopes)
{
    /// <summary>The exact entries, for a person who wants to read or write the file by hand. It holds the device's identity.</summary>
    public string Details =>
        $"scope: {string.Join(" and ", Scopes)} (one entry each){Environment.NewLine}role: {Role}{Environment.NewLine}" +
        $"deviceIdentity: {DeviceIdentity}{Environment.NewLine}buildId: {BuildId}";
}

/// <param name="ExpiresUtc">When it ends. Null when it is not allowed now.</param>
/// <param name="Reason">Why it is not allowed.</param>
internal sealed record PermissionStatus(DateTimeOffset? ExpiresUtc, OpenDenialReason Reason)
{
    public bool IsAllowed => ExpiresUtc is not null;
}

/// <param name="Message">What to tell the person. Empty when there is nothing to add.</param>
internal sealed record PermissionChange(bool Succeeded, string Message);
