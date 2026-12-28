using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>A screen that finds commercial adapters. It says which one is chosen; it cannot give permission.</summary>
internal interface IAdapterView
{
    /// <summary>What the chosen adapter needs. Null while no usable adapter is chosen.</summary>
    PermissionRequest? Permission { get; }

    /// <summary>True while it searches or checks.</summary>
    bool IsBusy { get; }

    /// <summary>The choice or the busy state may have changed.</summary>
    event Action? StateChanged;

    event Action<OpenDenialReason>? Refused;

    void SearchAgain();
}
