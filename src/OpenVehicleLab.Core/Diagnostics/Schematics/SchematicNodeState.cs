namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>What one recording shows of one part. There is no state for "good".</summary>
public enum SchematicNodeState
{
    Fault,
    Borderline,
    Observed,
    MissingOrInvalid,
    NotRead,
}
