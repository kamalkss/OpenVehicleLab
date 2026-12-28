using System.IO;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// Cross-process locked, bounded, atomic JSON persistence for user research notes outside any evidence database.
/// </summary>
public sealed class LocalResearchNoteStore
{
    public const int MaxNotes = 500;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AtomicLockedJsonFile _file;

    public LocalResearchNoteStore(string? filePath = null, LocalJsonStoreOptions? options = null)
    {
        string resolvedPath = !string.IsNullOrWhiteSpace(filePath)
            ? Path.GetFullPath(filePath)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OpenVehicleLab",
                "research-notes.json");

        _file = new AtomicLockedJsonFile(resolvedPath, options);
    }

    public string FilePath => _file.TargetPath;

    public IReadOnlyList<LocalResearchNote> LoadAll() => LoadAll(CancellationToken.None);

    public IReadOnlyList<LocalResearchNote> LoadAll(CancellationToken cancellationToken) =>
        _file.Read(
            static () => new List<LocalResearchNote>(),
            ValidateNotes,
            JsonOptions,
            cancellationToken);

    public IReadOnlyList<LocalResearchNote> SaveNote(LocalResearchNote note) =>
        SaveNote(note, CancellationToken.None);

    public IReadOnlyList<LocalResearchNote> SaveNote(
        LocalResearchNote note,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(note);

        string? noteError = ValidateNote(note, 0);
        if (!string.IsNullOrEmpty(noteError))
        {
            throw new ArgumentException(noteError, nameof(note));
        }

        return _file.Update(
            static () => new List<LocalResearchNote>(),
            notes =>
            {
                notes.RemoveAll(n => string.Equals(n.Id, note.Id, StringComparison.Ordinal));
                notes.Insert(0, note);
                if (notes.Count > MaxNotes)
                {
                    notes.RemoveRange(MaxNotes, notes.Count - MaxNotes);
                }

                return (notes, true);
            },
            ValidateNotes,
            JsonOptions,
            cancellationToken);
    }

    public IReadOnlyList<LocalResearchNote> DeleteNote(string id) =>
        DeleteNote(id, CancellationToken.None);

    public IReadOnlyList<LocalResearchNote> DeleteNote(string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return LoadAll(cancellationToken);
        }

        return _file.Update(
            static () => new List<LocalResearchNote>(),
            notes =>
            {
                int removed = notes.RemoveAll(n => string.Equals(n.Id, id, StringComparison.Ordinal));
                return (notes, removed > 0);
            },
            ValidateNotes,
            JsonOptions,
            cancellationToken);
    }

    private static string? ValidateNotes(List<LocalResearchNote> notes)
    {
        for (int i = 0; i < notes.Count; i++)
        {
            string? error = ValidateNote(notes[i], i);
            if (!string.IsNullOrEmpty(error))
            {
                return error;
            }
        }

        return null;
    }

    private static string? ValidateNote(LocalResearchNote? note, int index)
    {
        if (note is null)
        {
            return $"Research note at index {index} is null.";
        }

        if (string.IsNullOrWhiteSpace(note.Id))
        {
            return $"Research note at index {index} has a missing or blank Id.";
        }

        if (note.SavedUtc is null
            || note.VehicleContext is null
            || note.SourceTitle is null
            || note.SourceUrl is null
            || note.FindingSummary is null
            || note.Notes is null)
        {
            return $"Research note '{note.Id}' at index {index} is missing a required string field.";
        }

        if (string.IsNullOrWhiteSpace(note.TrustClassification))
        {
            return $"Research note '{note.Id}' at index {index} has a missing or blank TrustClassification.";
        }

        return null;
    }
}
