using System.IO;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Start;

/// <summary>The newest reading of a car that can be opened, and what its check-up says first.</summary>
/// <param name="Text">The words of the check-up itself, so the two pages cannot disagree.</param>
/// <param name="Cautions">Reasons to trust it less, and newer readings that could not be used.</param>
internal sealed record LastReading(NamedRecording? Recording, string? Car, string Text, IReadOnlyList<string> Cautions)
{
    public static LastReading None { get; } = new(null, null, "No reading of a car is saved yet.", []);

    /// <summary>The recordings it was chosen from. While these stay the same, so does the answer.</summary>
    public IReadOnlyList<NamedRecording> From { get; private init; } = [];

    public static async Task<LastReading> FindAsync(IReadOnlyList<NamedRecording> recordings, CancellationToken cancellationToken)
    {
        var cautions = new List<string>();
        int unreadable = recordings.Count(static r => r.Label is null);
        if (unreadable > 0)
        {
            cautions.Add(unreadable == 1
                ? "1 recording in your folder cannot be read. It may be a newer one."
                : $"{unreadable} recordings in your folder cannot be read. They may be newer.");
        }

        foreach (NamedRecording recording in recordings.Where(static r => r.IsCarReading))
        {
            if (recording.Label!.State is not (RuntimeSessionState.Finalized or RuntimeSessionState.Faulted))
            {
                cautions.Add($"A newer reading was never finished: {recording.Name}.");
                continue;
            }

            try
            {
                var store = new SqliteSessionStore(recording.Reference.WorkspaceRoot!);
                CarKnowledge? car = CarKnowledge.FromScenario(recording.Label.Provenance.ScenarioId);
                CheckUpPage page = CheckUpBuilder.Build(await SessionReport.BuildAsync(
                    token => store.OpenTerminalSnapshotAsync(recording.Reference.SessionId, cancellationToken: token),
                    profile: car?.ToProfile(),
                    cancellationToken: cancellationToken).ConfigureAwait(false));
                cautions.AddRange(page.Cautions);
                return new LastReading(recording, car?.Car?.Name, page.Sections.First(static s => s.Topic == CheckUpTopic.Faults).Summary, cautions) { From = recordings };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            {
                cautions.Add($"A newer reading could not be opened: {recording.Name}.");
            }
        }

        return None with { Cautions = cautions, From = recordings };
    }
}
