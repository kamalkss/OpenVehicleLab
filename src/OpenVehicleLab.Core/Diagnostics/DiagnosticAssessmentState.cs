namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit assessment coverage state for a vehicle diagnostic capability.</summary>
public enum DiagnosticAssessmentState : byte
{
    NotAssessed = 0,
    Unverified = 1,
    Unsupported = 2,
    Unavailable = 3,
    Inaccessible = 4,
    ExternallyMeasured = 5,
    Assessed = 6,
}
