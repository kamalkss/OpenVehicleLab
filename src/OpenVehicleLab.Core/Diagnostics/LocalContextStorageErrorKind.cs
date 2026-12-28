namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Categorizes failures encountered when acquiring locks, reading bounded streams, validating JSON content,
/// or atomically replacing local JSON sidecar files.
/// </summary>
public enum LocalContextStorageErrorKind
{
    LockTimeout = 0,
    Cancelled = 1,
    PermissionDenied = 2,
    FileTooLarge = 3,
    MalformedJson = 4,
    InvalidContent = 5,
    IoFailure = 6,

    /// <summary>No room for a new entry. Nothing was dropped to make room.</summary>
    Full = 7,
}
