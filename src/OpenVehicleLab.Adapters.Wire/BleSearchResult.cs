namespace OpenVehicleLab.Adapters.Wire;

/// <param name="HiddenCount">Devices nearby that gave no name and do not look like an adapter.</param>
public sealed record BleSearchResult(IReadOnlyList<BleAdapterChoice> Choices, int HiddenCount);
