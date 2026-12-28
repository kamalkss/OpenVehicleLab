namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>How one value compares with the healthy recordings. Neither answer says that a part is good or bad.</summary>
public enum DriftAssessment
{
    WithinBaseline = 0,
    OutsideBaselineBand = 1,
    NotComparable = 2,
}
