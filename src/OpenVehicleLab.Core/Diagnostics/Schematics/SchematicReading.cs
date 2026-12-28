namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>One value, or one question without a usable answer, as the pictures need it.</summary>
/// <param name="Value">Null when the answer was missing or invalid.</param>
/// <param name="Record">Where it is in the recording, or null.</param>
internal sealed record SchematicReading(string SignalId, string? Ecu, decimal? Value, string? Unit, long Order, long? Record);
