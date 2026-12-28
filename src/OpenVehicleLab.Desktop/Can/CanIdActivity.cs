namespace OpenVehicleLab.Desktop.Can;

/// <summary>Whether an identifier still arrives as often as it did. Silence alone is not a fault.</summary>
public enum CanIdActivity
{
    /// <summary>Too little is known to say: one frame only, or a clock that restarted.</summary>
    Unknown = 0,
    Active = 1,
    Silent = 2,
}
