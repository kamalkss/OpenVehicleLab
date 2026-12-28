namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Explicit session-level SQLite persistence confirmation state.
/// Never asserts per-observation durability receipts when only session-level finalization exists.
/// </summary>
public enum AcquisitionPersistenceState
{
    /// <summary>No acquisition recording run has been started in the current monitor state.</summary>
    NotStarted = 0,

    /// <summary>Recording is active or stopping; live observations are UI previews only and session-level confirmation is pending.</summary>
    PreviewOnlyPending = 1,

    /// <summary>Session-level SQLite finalization succeeded with <c>CompletenessStatus.Complete</c>.</summary>
    SessionConfirmedComplete = 2,

    /// <summary>Session-level SQLite finalization succeeded as a confirmed incomplete or faulted prefix.</summary>
    SessionConfirmedIncomplete = 3,

    /// <summary>Recording ended without confirmed finalization; SQLite persistence state is unconfirmed/unknown until inspected.</summary>
    UnconfirmedOrFaulted = 4,
}
