namespace OpenVehicleLab.Core.Diagnostics.Import;

/// <param name="Promoted">The pack with that one signal at level 2, or null when nothing was promoted.</param>
public sealed record SignalCheckOutcome(VehicleDefinitionPack? Promoted, string Reason, DualAnchorResult? Check = null)
{
    public bool Passed => Promoted is not null;
}
