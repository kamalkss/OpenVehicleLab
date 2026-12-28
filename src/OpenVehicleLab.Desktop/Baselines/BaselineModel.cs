using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>
/// Compares the open recording with earlier ones of the same car that the user marked as healthy. Recordings are read and
/// compared on a worker thread. Use it from one thread.
/// </summary>
public sealed class BaselineModel
{
    /// <summary>The newest marked recordings that are read. More would take long and add little.</summary>
    public const int MaxHealthySessions = 30;

    private const string Ready = "Mark at least three recordings as healthy, then compare.";

    private long _generation;

    public event EventHandler? Changed;

    /// <summary>Always shown with a comparison.</summary>
    public static string Disclosure => BaselineComparator.ChronicFaultDisclosure;

    public bool IsBusy { get; private set; }

    public BaselineComparisonResult? Result { get; private set; }

    public string StatusText { get; private set; } = Ready;

    /// <summary>Differences first.</summary>
    public IReadOnlyList<BaselineDriftRow> Drift { get; private set; } = [];

    public IReadOnlyList<BaselineExcludedRow> Excluded { get; private set; } = [];

    public IReadOnlyList<string> Notes { get; private set; } = [];

    public IReadOnlyList<string> Limitations { get; private set; } = [];

    /// <summary>Forgets the answer, for example because another recording was opened or the history changed.</summary>
    public void Clear()
    {
        _generation++;
        IsBusy = false;
        Reset(Ready);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <param name="vehicleKey">Local name of the car. "unknown" means that nobody chose one.</param>
    /// <param name="history">Entries of this car, with its repairs.</param>
    /// <param name="garageSlotId">The label of this car, or null when the person uses none.</param>
    public async Task CompareAsync(
        LoadedDiagnosticSession target,
        string vehicleKey,
        IReadOnlyList<VehicleHistoryEntry> history,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> open,
        CancellationToken cancellationToken,
        string? garageSlotId = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(open);
        long generation = ++_generation;
        Reset("Reading the healthy recordings...");
        IsBusy = true;
        Changed?.Invoke(this, EventArgs.Empty);
        string status;
        BaselineComparisonResult? result = null;
        List<BaselineExcludedRow> left = [];
        try
        {
            (result, left) = await Task.Run(() => RunAsync(target, vehicleKey, garageSlotId, history, open, cancellationToken), cancellationToken).ConfigureAwait(true);
            status = Describe(result);
        }
        catch (OperationCanceledException)
        {
            status = "The comparison was cancelled.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            status = $"The comparison failed: {ex.Message}";
        }

        if (generation != _generation)
        {
            return;
        }

        IsBusy = false;
        Result = result;
        StatusText = status;
        if (result is not null)
        {
            Drift = [.. result.Comparisons
                .Select(c => BaselineDriftRow.From(c, target.SessionId))
                .OrderBy(static r => r.Assessment switch { DriftAssessment.OutsideBaselineBand => 0, DriftAssessment.WithinBaseline => 1, _ => 2 })];
            Excluded = [.. result.ExcludedSessions.Select(static e => new BaselineExcludedRow(e.SessionId, e.Detail)), .. left];
            Notes = result.Notes;
            Limitations = result.Limitations;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static async Task<(BaselineComparisonResult Result, List<BaselineExcludedRow> Left)> RunAsync(
        LoadedDiagnosticSession target,
        string vehicleKey,
        string? garageSlotId,
        IReadOnlyList<VehicleHistoryEntry> history,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> open,
        CancellationToken cancellationToken)
    {
        var left = new List<BaselineExcludedRow>();
        var candidates = new List<BaselineSessionSnapshot>();
        var self = new SessionReference(target.WorkspaceRoot, target.SessionId);
        var seen = new HashSet<SessionReference>(SessionReference.IdentityComparer);
        ReferenceRecordingCategory ownCategory = ReferenceRecordingCategory.None;
        int read = 0;
        foreach (VehicleHistoryEntry entry in history
            .Where(static e => !string.IsNullOrWhiteSpace(e.SessionId))
            .OrderByDescending(static e => e.IsUserDesignatedHealthy)
            .ThenByDescending(static e => e.RecordedTimestampUtc ?? e.CreatedUtc, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string id = entry.SessionId!;
            if (string.IsNullOrWhiteSpace(entry.WorkspaceRoot) || !SessionReference.IsValidSessionId(id))
            {
                left.Add(new(id, "its history entry does not say where the recording is"));
                continue;
            }

            var reference = new SessionReference(entry.WorkspaceRoot, id);
            if (!seen.Add(reference))
            {
                continue;
            }

            if (reference.HasSameIdentity(self))
            {
                ownCategory = entry.ReferenceCategory;
                left.Add(new(id, "this is the recording being judged"));
            }
            else if (!entry.IsUserDesignatedHealthy)
            {
                left.Add(new(id, "you did not mark this recording as healthy"));
            }
            else if (++read > MaxHealthySessions)
            {
                left.Add(new(id, string.Create(CultureInfo.InvariantCulture, $"only the newest {MaxHealthySessions} healthy recordings are read")));
            }
            else
            {
                try
                {
                    LoadedDiagnosticSession loaded = await open(reference, cancellationToken).ConfigureAwait(false);
                    candidates.Add(Snapshot(loaded, entry.VehicleProfileId, isHealthy: true, entry.ReferenceCategory, entry.GarageSlotId));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    left.Add(new(id, $"it could not be opened: {ex.Message}"));
                }
            }
        }

        return (BaselineComparator.Compare(Snapshot(target, vehicleKey, isHealthy: false, ownCategory, garageSlotId), [.. candidates.OrderBy(static c => c.RecordedUtc)], [.. history]), left);
    }

    /// <summary>The recorded source names the kind of adapter and never a port or a device address.</summary>
    internal static BaselineSessionSnapshot Snapshot(LoadedDiagnosticSession session, string vehicleKey, bool isHealthy, ReferenceRecordingCategory category, string? garageSlotId) => new(
        session.SessionId,
        session.Snapshot?.CreatedUtc ?? DateTimeOffset.MinValue,
        session.Snapshot?.Provenance.Origin ?? EvidenceOrigin.Unknown,
        vehicleKey == VehicleApplicabilityProfile.Unknown.ProfileId ? string.Empty : vehicleKey,
        isHealthy,
        session.Snapshot?.Provenance.SourceId ?? string.Empty,
        session.Report.CalibrationIds,
        session.Report,
        category,
        GarageSlotId: garageSlotId);

    private static string Describe(BaselineComparisonResult result) => result.Status switch
    {
        BaselineStatus.Ready => $"Compared with {string.Join(", ", result.BaselineSessionIds)}. {result.StatusReason}",
        BaselineStatus.InsufficientSessions => $"Not enough recordings. {result.StatusReason}",
        BaselineStatus.OriginMismatch => $"Not compared: the data is of different kinds. {result.StatusReason}",
        BaselineStatus.VehicleMismatch => $"Not compared: the car is not clear. {result.StatusReason} Enter make, model and year of the car and apply the profile.",
        _ => result.StatusReason,
    };

    private void Reset(string status)
    {
        Result = null;
        StatusText = status;
        Drift = [];
        Excluded = [];
        Notes = [];
        Limitations = [];
    }
}
