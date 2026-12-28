using System.Text.Json.Serialization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>What the mileage counter showed, in the unit of the car, exactly as it was typed.</summary>
public sealed record Odometer(decimal Value, bool InMiles)
{
    public const decimal KilometresPerMile = 1.609344m;

    [JsonIgnore]
    public decimal Kilometres => InMiles ? Value * KilometresPerMile : Value;
}
