namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Explicit eligibility evaluation governing captured-evidence navigation controls
/// (<c>OpenSessionButton</c>, <c>InspectCapturedEvidenceButton</c>, and <c>ViewCapturedFaultsButton</c>).
/// </summary>
public sealed record AcquisitionNavigationEligibility(
    bool CanOpenSession,
    bool CanInspectEvidence,
    bool CanViewFaults,
    bool DatabaseFileExists,
    string? DatabasePath,
    string Reason);
