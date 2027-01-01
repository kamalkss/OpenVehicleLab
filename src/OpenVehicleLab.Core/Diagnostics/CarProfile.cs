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

    /// <summary>The make, model and year of a listed car. <c>null</c> for a car of any make.</summary>
    public string? Manufacturer { get; init; }

    public string? Model { get; init; }

    public int? ModelYear { get; init; }

    /// <summary>Through a commercial adapter the app may try its fixed protocol settings in order (ADR 0006 and ADR 0007).</summary>
    public bool CanDetectProtocol { get; init; }

    public override string ToString() => !IsBlocked ? Name
        : CanDetectProtocol ? $"{Name} (connection type is checked over Bluetooth LE or USB)"
        : $"{Name} (blocked: connection type not known yet)";

    public static CarProfile LexusIs250 { get; } = new("lexus-is250-2011", "Lexus IS250 2011", ElmOperationPolicy.AtProtocolCan11)
    {
        Manufacturer = "Lexus",
        Model = "IS250",
        ModelYear = 2011,
    };
    public static CarProfile HondaCrV { get; } = new("honda-crv-2015", "Honda CR-V 2015", ElmOperationPolicy.AtProtocolCan29)
    {
        Manufacturer = "Honda",
        Model = "CR-V",
        ModelYear = 2015,
    };
    public static CarProfile HondaCivic { get; } = new("honda-civic-2008-uk", "Honda Civic 2008 (UK)", ProtocolCommand: null)
    {
        CanDetectProtocol = true,
        Manufacturer = "Honda",
        Model = "Civic",
        ModelYear = 2008,
    };

    /// <summary>The cars with their own profile and car files.</summary>
    public static ImmutableArray<CarProfile> All { get; } = [LexusIs250, HondaCrV, HondaCivic];

    /// <summary>Any other Japanese or European car from 2001 on, read with standard OBD-II only (ADR 0007).</summary>
    public static CarProfile GenericObd { get; } = new("generic-obd2", "Generic OBD-II / EOBD Car (Any Make)", ProtocolCommand: null)
    {
        CanDetectProtocol = true,
    };

    /// <summary>What a person can choose.</summary>
    public static ImmutableArray<CarProfile> Selectable { get; } = [.. All, GenericObd];

    /// <summary>The car of any make, which has no car files of its own.</summary>
    public bool IsGeneric => Id == GenericObd.Id;

    /// <summary>The make group of a listed car, or the one a person chose for a car of any make.</summary>
    public CarBrandFamily MakeGroup => IsGeneric ? BrandFamily : CarBrandFamilies.FromManufacturer(Manufacturer);

    /// <summary>
    /// A person's opt-in to also try CAN 250 kbit/s while looking for the protocol. Off by default: on a silent
    /// 500 kbit/s bus, for example with the ignition left off, a wrong speed can cause bus errors (ADR 0007).
    /// </summary>
    public bool Try250Kbit { get; init; }

    /// <summary>The make group the person chose for a generic car. Never read from the car or checked.</summary>
    public CarBrandFamily BrandFamily { get; init; }

    /// <summary>The car's part of a recording's scenario name.</summary>
    internal string ScenarioKey => BrandFamily == CarBrandFamily.Generic ? Id : $"{Id}.{CarBrandFamilies.Token(BrandFamily)}";
}
