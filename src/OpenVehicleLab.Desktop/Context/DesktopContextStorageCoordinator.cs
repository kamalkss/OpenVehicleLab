using System.IO;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Context;

/// <summary>
/// Classifies operational storage errors from local JSON sidecar stores (<see cref="LocalContextStorageException"/>,
/// <see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>, <see cref="JsonException"/>,
/// and <see cref="OperationCanceledException"/>) into actionable user messages while allowing
/// programming defects (such as <see cref="ArgumentException"/> or <see cref="NullReferenceException"/>)
/// to propagate unhandled.
/// </summary>
public static class DesktopContextStorageCoordinator
{
    public static ContextStorageOperationResult<T> Execute<T>(
        string storeLabel,
        string? filePath,
        Func<T> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeLabel);
        ArgumentNullException.ThrowIfNull(operation);

        try
        {
            T result = operation();
            return CreateSuccess(result, filePath);
        }
        catch (LocalContextStorageException ex)
        {
            (string title, string message) = FormatUserError(storeLabel, ex.ErrorKind, ex.FilePath, ex.Message);
            return CreateFailure<T>(ex.ErrorKind, ex.FilePath, title, message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            (string title, string message) = FormatUserError(
                storeLabel,
                LocalContextStorageErrorKind.PermissionDenied,
                filePath,
                ex.Message);
            return CreateFailure<T>(
                LocalContextStorageErrorKind.PermissionDenied,
                filePath,
                title,
                message,
                ex);
        }
        catch (JsonException ex)
        {
            (string title, string message) = FormatUserError(
                storeLabel,
                LocalContextStorageErrorKind.MalformedJson,
                filePath,
                ex.Message);
            return CreateFailure<T>(
                LocalContextStorageErrorKind.MalformedJson,
                filePath,
                title,
                message,
                ex);
        }
        catch (IOException ex)
        {
            (string title, string message) = FormatUserError(
                storeLabel,
                LocalContextStorageErrorKind.IoFailure,
                filePath,
                ex.Message);
            return CreateFailure<T>(
                LocalContextStorageErrorKind.IoFailure,
                filePath,
                title,
                message,
                ex);
        }
        catch (OperationCanceledException ex)
        {
            (string title, string message) = FormatUserError(
                storeLabel,
                LocalContextStorageErrorKind.Cancelled,
                filePath,
                ex.Message);
            return CreateFailure<T>(
                LocalContextStorageErrorKind.Cancelled,
                filePath,
                title,
                message,
                ex);
        }
    }

    public static ContextStorageOperationResult<bool> ExecuteAction(
        string storeLabel,
        string? filePath,
        Action operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return Execute(
            storeLabel,
            filePath,
            () =>
            {
                operation();
                return true;
            });
    }

    public static (string Title, string Message) FormatUserError(
        string storeLabel,
        LocalContextStorageErrorKind errorKind,
        string? filePath,
        string detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storeLabel);
        string target = string.IsNullOrWhiteSpace(filePath) ? "(unknown path)" : filePath;
        string safeDetail = string.IsNullOrWhiteSpace(detail) ? "No additional detail." : detail.Trim();

        return errorKind switch
        {
            LocalContextStorageErrorKind.LockTimeout => (
                $"{storeLabel} Is Locked",
                $"{storeLabel} could not acquire the sidecar file lock for '{target}' before the timeout expired ({safeDetail}). Another process or tool may be holding the lock; your existing file was left untouched. Retry once the lock clears."),
            LocalContextStorageErrorKind.Cancelled => (
                $"{storeLabel} Operation Cancelled",
                $"{storeLabel} operation on '{target}' was cancelled before completion ({safeDetail}). Your existing file was left untouched."),
            LocalContextStorageErrorKind.PermissionDenied => (
                $"{storeLabel} Permission Denied",
                $"{storeLabel} access to '{target}' was denied ({safeDetail}). Check file permissions or read-only attributes; your existing file was left untouched."),
            LocalContextStorageErrorKind.FileTooLarge => (
                $"{storeLabel} File Too Large",
                $"{storeLabel} file '{target}' exceeds the bounded read limit ({safeDetail}). The existing file was preserved untouched on disk rather than truncated or overwritten."),
            LocalContextStorageErrorKind.MalformedJson => (
                $"{storeLabel} JSON Is Malformed",
                $"{storeLabel} file '{target}' contains malformed JSON ({safeDetail}). OpenVehicleLab left the file untouched on disk rather than deleting or overwriting it; repair or move the file manually, then retry."),
            LocalContextStorageErrorKind.InvalidContent => (
                $"{storeLabel} Content Invalid",
                $"{storeLabel} file '{target}' failed validation ({safeDetail}). OpenVehicleLab left the existing file untouched on disk."),
            LocalContextStorageErrorKind.IoFailure => (
                $"{storeLabel} I/O Error",
                $"{storeLabel} encountered a filesystem I/O error on '{target}' ({safeDetail}). Your existing file was left untouched."),
            LocalContextStorageErrorKind.Full => (
                $"{storeLabel} Is Full",
                $"{storeLabel} did not store the new entry ({safeDetail}). Nothing was removed from '{target}'."),
            _ => (
                $"{storeLabel} Storage Error",
                $"{storeLabel} failed on '{target}' ({safeDetail}). Your existing file was left untouched."),
        };
    }

    private static ContextStorageOperationResult<T> CreateSuccess<T>(T value, string? filePath) =>
        new(
            Succeeded: true,
            Value: value,
            ErrorKind: null,
            FilePath: filePath,
            ErrorTitle: null,
            UserMessage: null,
            Exception: null);

    private static ContextStorageOperationResult<T> CreateFailure<T>(
        LocalContextStorageErrorKind errorKind,
        string? filePath,
        string errorTitle,
        string userMessage,
        Exception exception) =>
        new(
            Succeeded: false,
            Value: default,
            ErrorKind: errorKind,
            FilePath: filePath,
            ErrorTitle: errorTitle,
            UserMessage: userMessage,
            Exception: exception);
}
