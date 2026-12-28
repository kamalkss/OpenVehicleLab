using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Context;

/// <summary>
/// Result of an operational local JSON sidecar store read, save, or delete operation,
/// distinguishing clean success from recoverable operational storage failures without
/// mutating damaged user files or swallowing programming defects.
/// </summary>
public sealed record ContextStorageOperationResult<T>(
    bool Succeeded,
    T? Value,
    LocalContextStorageErrorKind? ErrorKind,
    string? FilePath,
    string? ErrorTitle,
    string? UserMessage,
    Exception? Exception);
