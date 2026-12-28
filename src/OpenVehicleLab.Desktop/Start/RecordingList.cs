using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Start;

/// <summary>
/// Lists the recordings of a few folders with names for people. It reads only their labels, and the label of a finished
/// recording only once. It can be used from any thread.
/// </summary>
internal sealed class RecordingList
{
    private readonly ConcurrentDictionary<SessionReference, RecordingLabel> _finished = new(SessionReference.IdentityComparer);

    /// <summary>The newest first. Recordings that cannot be read come last, and say so.</summary>
    public IReadOnlyList<NamedRecording> Read(IEnumerable<string?> folders, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var found = new List<NamedRecording>();
        foreach (string folder in folders.OfType<string>().Where(static f => f.Length > 0).Distinct(SessionReference.PathComparer))
        {
            foreach (SessionReference reference in DesktopSessionService.ListSessionReferences(folder))
            {
                cancellationToken.ThrowIfCancellationRequested();
                RecordingLabel? label = Label(reference);
                found.Add(new NamedRecording(
                    reference,
                    label is null ? $"Cannot be read: {reference.SessionId}" : RecordingNames.Name(label.Provenance, label.CreatedUtc, now),
                    label));
            }
        }

        var used = new Dictionary<string, int>(StringComparer.Ordinal);
        return
        [
            .. found.OrderByDescending(static r => r.Label?.CreatedUtc ?? DateTimeOffset.MinValue).Select(r =>
            {
                int count = used[r.Name] = used.GetValueOrDefault(r.Name) + 1;
                return count == 1 ? r : r with { Name = string.Create(CultureInfo.InvariantCulture, $"{r.Name} ({count})") };
            }),
        ];
    }

    private RecordingLabel? Label(SessionReference reference)
    {
        if (_finished.TryGetValue(reference, out RecordingLabel? known))
        {
            return known;
        }

        try
        {
            RecordingLabel label = new SqliteSessionStore(reference.WorkspaceRoot!).ReadLabel(reference.SessionId);
            if (label.State is RuntimeSessionState.Finalized or RuntimeSessionState.Faulted)
            {
                _finished[reference] = label;
            }

            return label;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
