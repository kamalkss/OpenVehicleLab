namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Outcome of resolving a session selector or history entry to an exact workspace-qualified session.
/// </summary>
public enum SessionResolutionKind
{
    Resolved = 0,
    Ambiguous = 1,
    WorkspaceMissing = 2,
    NotFound = 3,
}
