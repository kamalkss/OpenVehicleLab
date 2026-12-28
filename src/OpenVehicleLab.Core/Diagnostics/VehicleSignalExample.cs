namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Independent expected application-response example checked when validating a signal definition.</summary>
public sealed record VehicleSignalExample(
    string ResponseHex,
    decimal ExpectedValue,
    string? Note = null);
