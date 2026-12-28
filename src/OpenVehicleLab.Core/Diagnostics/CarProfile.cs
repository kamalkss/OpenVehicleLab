using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One supported car. Mirrors a row of vehicle-profiles/car-profiles.v1.txt; a test fails if they differ.
/// Nothing here is confirmed on the real car yet.
/// </summary>
/// <param name="ProtocolCommand">The one fixed protocol to select. <c>null</c> when the protocol is unknown, so the car is blocked
/// unless the app may look for it (<see cref="CanDetectProtocol"/>).</param>
public sealed record CarProfile(string Id, string Name, ElmApprovedOperation? ProtocolCommand)
{
    public bool IsBlocked => ProtocolCommand is null;

    /// <summary>Over Bluetooth LE the app may try the two CAN 500 kbit/s settings for this car (ADR 0006).</summary>
    public bool CanDetectProtocol { get; init; }

    public override string ToString() => !IsBlocked ? Name
        : CanDetectProtocol ? $"{Name} (connection type is checked over Bluetooth LE)"
        : $"{Name} (blocked: connection type not known yet)";

    public static CarProfile LexusIs250 { get; } = new("lexus-is250-2011", "Lexus IS250 2011", ElmOperationPolicy.AtProtocolCan11);
    public static CarProfile HondaCrV { get; } = new("honda-crv-2015", "Honda CR-V 2015", ElmOperationPolicy.AtProtocolCan29);
    public static CarProfile HondaCivic { get; } = new("honda-civic-2008-uk", "Honda Civic 2008 (UK)", ProtocolCommand: null)
    {
        CanDetectProtocol = true,
    };

    public static ImmutableArray<CarProfile> All { get; } = [LexusIs250, HondaCrV, HondaCivic];
}
