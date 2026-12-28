using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Structured storage exception thrown by local JSON sidecar stores when lock acquisition, bounded reading,
/// JSON parsing, semantic validation, or atomic replacement fails without silently discarding data.
/// </summary>
public sealed class LocalContextStorageException : Exception
{
    public LocalContextStorageException(
        LocalContextStorageErrorKind errorKind,
        string filePath,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorKind = DomainValidation.ValidateDefinedEnum(errorKind, nameof(errorKind));
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    public LocalContextStorageErrorKind ErrorKind { get; }

    public string FilePath { get; }
}
