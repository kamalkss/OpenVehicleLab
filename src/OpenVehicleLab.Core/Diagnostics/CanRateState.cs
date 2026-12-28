namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>State of an observed frame rate. Unknown is never zero.</summary>
public enum CanRateState : byte
{
    /// <summary>No rate can be computed; see the reason.</summary>
    Unknown = 1,

    /// <summary>Computed from consecutive observed frames with no recorded gap or unreadable record in between.</summary>
    Measured = 2,

    /// <summary>Computed, but a recorded gap or unreadable envelope lies inside the observed span, so frames may be missing.</summary>
    Incomplete = 3,
}
