namespace OpenVehicleLab.Desktop.Can;

/// <summary>One signal of the selected frame, read with definitions the person loaded.</summary>
/// <param name="Value">The value, or "Invalid". It is never a zero that nobody measured.</param>
/// <param name="State">What to know about the value, in words.</param>
/// <param name="Evidence">How well the definition is known. A loaded file never proves that it fits the car.</param>
public sealed record CanSignalRow(string Name, string Value, string Unit, string State, string Evidence);
