using System.Globalization;
using System.IO;
using System.Text.Json;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// The only code that writes the local authorization file (ADR 0005). It exists in the car build only and is used by the
/// Allow button only. What it writes counts for nothing until the ordinary strict reader accepts it at the next open.
/// </summary>
internal sealed class PermissionWriter(string path, Func<DateTimeOffset> clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(4);

    private const string ReviewedBy = "owner, with the Allow button";
    private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffffffZ";
    private const string NotSaved = "The permission was not saved. The old file was not changed. Close other OpenVehicleLab windows and try again.";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(3);
    private const int BusyAttempts = 60;
    private static readonly TimeSpan LockPoll = TimeSpan.FromMilliseconds(25);

    /// <summary>For tests: runs when the new file is ready but the old one is still in place.</summary>
    internal Action? BeforeReplace { get; set; }

    public DateTimeOffset Now => clock();

    /// <summary>Asks the same rules that guard an open. It reads the file and changes nothing.</summary>
    public PermissionStatus Check(PermissionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        OpenPolicy policy = OpenPolicy.Load(path);
        DateTimeOffset now = clock();
        foreach (OpenScope scope in request.Scopes)
        {
            const string name = "chosen";
            OpenDecision decision = OpenAuthorizer.Evaluate(
                policy, scope, request.BuildId, now, name, [new EndpointSnapshot(name, request.DeviceIdentity, name, request.Role)], TimeSpan.Zero);
            if (!decision.IsAllowed)
            {
                return new PermissionStatus(null, decision.Reason);
            }
        }

        return new PermissionStatus(policy.Grants.Where(g => IsFor(g, request)).Min(static g => g.ExpiresUtc), OpenDenialReason.None);
    }

    /// <summary>Call this only from a person's click on Allow.</summary>
    public PermissionChange Allow(PermissionRequest request) => Change(request, allow: true);

    public PermissionChange Remove(PermissionRequest request) => Change(request, allow: false);

    private PermissionChange Change(PermissionRequest request, bool allow)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            if (OpenPolicyLocation.IsInsideGitWorkingTree(path))
            {
                return new PermissionChange(false, "The permission was not saved: its folder is inside a Git project, where it could be shared by accident.");
            }

            if (!allow && !File.Exists(path))
            {
                return new PermissionChange(true, string.Empty);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using FileStream turn = WaitForTurn();
            OpenPolicy old = LoadWhenFree();
            string note = string.Empty;
            if (old.Failure == OpenDenialReason.PolicyInvalid)
            {
                if (!allow)
                {
                    return new PermissionChange(true, "The permission file is damaged, so it allows nothing.");
                }

                note = $"The old permission file was damaged. A copy is kept as '{KeepCopy()}'.";
            }
            else if (!old.IsLoaded && old.Failure != OpenDenialReason.PolicyMissing)
            {
                return new PermissionChange(false, NotSaved);
            }

            DateTimeOffset now = clock();
            List<OpenGrant> grants = [.. old.Grants.Where(g => g.ExpiresUtc > now && !IsFor(g, request))];
            if (allow)
            {
                grants.AddRange(request.Scopes.Select(scope =>
                    new OpenGrant(scope, request.Role, request.DeviceIdentity, request.BuildId, now, now + Lifetime, ReviewedBy)));
            }

            Replace(grants);
            return Check(request).IsAllowed == allow
                ? new PermissionChange(true, note)
                : new PermissionChange(false, "The permission file was saved, but it does not say what was asked. Nothing can be opened with it.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new PermissionChange(false, NotSaved);
        }
    }

    /// <summary>Writes beside the old file, has the strict reader accept it, and only then puts it in place.</summary>
    private void Replace(List<OpenGrant> grants)
    {
        string temporary = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                Write(file, grants);
                file.Flush(flushToDisk: true);
            }

            OpenPolicy written = OpenPolicy.Load(temporary);
            if (!written.IsLoaded || !written.Grants.SequenceEqual(grants))
            {
                throw new InvalidDataException("The new permission file is not valid.");
            }

            BeforeReplace?.Invoke();
            MoveWhenFree(temporary);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    // Virus scanners and backup tools hold a new file for a moment. A file that stays in use is not replaced.
    private void MoveWhenFree(string temporary)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < BusyAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(LockPoll);
            }
        }
    }

    private OpenPolicy LoadWhenFree()
    {
        OpenPolicy policy = OpenPolicy.Load(path);
        for (int attempt = 1; attempt < BusyAttempts && policy.Failure == OpenDenialReason.PolicyUnreadable; attempt++)
        {
            Thread.Sleep(LockPoll);
            policy = OpenPolicy.Load(path);
        }

        return policy;
    }

    private static void Write(Stream file, List<OpenGrant> grants)
    {
        using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteString("schema", OpenPolicy.SchemaId);
        json.WriteStartArray("grants");
        foreach (OpenGrant grant in grants)
        {
            json.WriteStartObject();
            json.WriteString("scope", grant.Scope.ToString());
            json.WriteString("role", grant.Role.ToString());
            json.WriteString("deviceIdentity", grant.DeviceIdentity);
            json.WriteString("buildId", grant.BuildId);
            json.WriteString("reviewedBy", grant.ReviewedBy);
            json.WriteString("issuedUtc", grant.IssuedUtc.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
            json.WriteString("expiresUtc", grant.ExpiresUtc.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    private string KeepCopy()
    {
        string copy = string.Create(CultureInfo.InvariantCulture, $"{path}.damaged-{clock().UtcDateTime:yyyyMMdd-HHmmssfff}");
        File.Copy(path, copy, overwrite: false);
        return Path.GetFileName(copy);
    }

    /// <summary>One window at a time, so that two of them cannot undo each other's change. The lock file stays.</summary>
    private FileStream WaitForTurn()
    {
        long start = Environment.TickCount64;
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 - start < LockTimeout.TotalMilliseconds)
            {
                Thread.Sleep(LockPoll);
            }
        }
    }

    private static bool IsFor(OpenGrant grant, PermissionRequest request) =>
        request.Scopes.Contains(grant.Scope) &&
        string.Equals(grant.DeviceIdentity, request.DeviceIdentity, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(grant.BuildId, request.BuildId, StringComparison.OrdinalIgnoreCase);
}
