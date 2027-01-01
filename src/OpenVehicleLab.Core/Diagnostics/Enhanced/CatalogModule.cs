namespace OpenVehicleLab.Core.Diagnostics.Enhanced;

/// <summary>One module a fault scan may ask, with the usual name of what sits at that address.</summary>
public sealed record CatalogModule(string Name, EnhancedTarget Target);
