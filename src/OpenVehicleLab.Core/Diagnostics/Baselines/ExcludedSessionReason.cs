namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Why one recording is not part of the baseline.</summary>
public enum ExcludedSessionReason
{
    NotMarkedHealthy = 0,

    /// <summary>The recording being judged, a second copy of another one, or a recording without an id.</summary>
    SameRecording = 1,
    NotEarlierThanTarget = 2,
    AdapterChanged = 3,
    CalibrationChanged = 4,
    RepairOrMaintenance = 5,
    PartialAnalysis = 6,

    /// <summary>It belongs to another garage slot, or it cannot be told to which car it belongs.</summary>
    OtherGarageSlot = 7,
}
