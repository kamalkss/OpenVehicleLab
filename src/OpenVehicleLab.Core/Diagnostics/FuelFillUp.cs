namespace OpenVehicleLab.Core.Diagnostics;

/// <param name="IsFull">The tank was filled until the pump stopped. Fuel use is only known between two full tanks.</param>
/// <param name="MissedBefore">A fill-up between this one and the one before it was not written down.</param>
public sealed record FuelFillUp(decimal Litres, bool IsFull, bool MissedBefore);
