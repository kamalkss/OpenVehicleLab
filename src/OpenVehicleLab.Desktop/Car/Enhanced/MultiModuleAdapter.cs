using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>One adapter a G4 reading can go through.</summary>
/// <param name="Permission">The G4 permission it needs. It can throw when the device has gone.</param>
/// <param name="OpenAsync">Takes the make group, the CAN speed and the longest time the link may be used.</param>
/// <param name="Profile">How a reading through this adapter is named, so that the recording is recognised later.</param>
internal sealed record MultiModuleAdapter(
    string Label,
    Func<PermissionRequest?> Permission,
    Func<CarBrandFamily, uint, TimeSpan, CancellationToken, Task<IModuleFaultReader>> OpenAsync,
    Func<CarProfile, ElmConnectionProfile> Profile,
    Func<VehicleDefinitionValidationResult, uint, TimeSpan, CancellationToken, Task<ISensorReader>> OpenSensorsAsync,
    Func<VehicleDefinitionValidationResult, string, uint, TimeSpan, CancellationToken, Task<ITrialReader>> OpenTrialAsync);
