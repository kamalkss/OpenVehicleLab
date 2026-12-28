namespace OpenVehicleLab.Storage.Sqlite;

public static class WorkspacePaths
{
    public const string DatabaseFileName = "session.ovl.sqlite";
    public const string LockFileName = "session.lock";

    public static string ValidateWorkspaceRoot(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            throw new ArgumentException(
                "Workspace root path must not be empty.",
                nameof(workspaceRoot)
            );
        }

        return Path.GetFullPath(workspaceRoot);
    }

    public static string ValidateSessionId(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 64)
        {
            throw new ArgumentException("Session ID must be 1..64 characters.", nameof(sessionId));
        }

        foreach (char c in sessionId)
        {
            bool allowed =
                (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '-' or '_';
            if (!allowed)
            {
                throw new ArgumentException(
                    $"Session ID '{sessionId}' contains disallowed character '{c}'. Only [A-Za-z0-9_-] allowed.",
                    nameof(sessionId)
                );
            }
        }

        return sessionId;
    }

    public static string GetSessionDirectory(string workspaceRoot, string sessionId)
    {
        string fullRoot = ValidateWorkspaceRoot(workspaceRoot);
        string validId = ValidateSessionId(sessionId);
        string sessionsRoot = Path.Combine(fullRoot, "sessions");
        string sessionDir = Path.GetFullPath(Path.Combine(sessionsRoot, validId));
        string expectedPrefix = Path.GetFullPath(sessionsRoot) + Path.DirectorySeparatorChar;
        if (!sessionDir.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Session path escapes workspace root: '{sessionId}'."
            );
        }

        return sessionDir;
    }

    public static string GetDatabasePath(string workspaceRoot, string sessionId) =>
        Path.Combine(GetSessionDirectory(workspaceRoot, sessionId), DatabaseFileName);

    public static string GetLockPath(string workspaceRoot, string sessionId) =>
        Path.Combine(GetSessionDirectory(workspaceRoot, sessionId), LockFileName);
}
