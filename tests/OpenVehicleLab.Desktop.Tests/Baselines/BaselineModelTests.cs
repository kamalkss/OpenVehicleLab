using System.Collections.Immutable;
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Tests.Baselines;

/// <summary>CAR-60 on screen. Every car, value and date is invented.</summary>
[TestFixture]
public sealed class BaselineModelTests
{
    private const string Trim = "obd.long_term_fuel_trim_bank1";
    private const string Workspace = @"C:\invented";

    [Test]
    public async Task FewerThanThreeHealthyRecordingsGiveNoVerdict()
    {
        BaselineModel model = await CompareAsync(Trims(0x80), Healthy("h1", 1), Healthy("h2", 2));

        Assert.That(model.Result!.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
        Assert.That(model.StatusText, Does.StartWith("Not enough recordings").And.Contain("2 usable healthy recordings; 3 needed"));
        Assert.That(model.Drift, Is.Empty);
        Assert.That(BaselineModel.Disclosure, Is.EqualTo("A fault present in every baseline session will appear normal."));
    }

    [Test]
    public async Task ThreeHealthyRecordingsShowTheBandAndWhatIsOutsideIt()
    {
        BaselineModel model = await CompareAsync(Trims(0x99), Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3));

        Assert.That(model.StatusText, Does.StartWith("Compared").And.Contain("h1, h2, h3"));
        BaselineDriftRow trim = model.Drift.Single(d => d.SignalId == Trim);
        Assert.That((trim.Assessment, trim.State), Is.EqualTo((DriftAssessment.OutsideBaselineBand, "▲ Outside the usual band, higher")));
        Assert.That((trim.Median, trim.Band, trim.Delta, trim.Regime), Is.EqualTo(("19.531 %", "0 .. 0 %", "+19.531 %", "Warm idle")));
        Assert.That(trim.EvidenceAppendIndices, Is.Not.Empty);
        BaselineDriftRow speed = model.Drift.Single(d => d.SignalId == "obd.engine_speed");
        Assert.That((speed.Assessment, speed.State), Is.EqualTo((DriftAssessment.WithinBaseline, "Within the usual band")));
        Assert.That(model.Drift[0].Assessment, Is.EqualTo(DriftAssessment.OutsideBaselineBand), "differences come first");
        Assert.That(model.Drift.Select(d => d.State), Has.None.Contains("healthy").IgnoreCase);
        Assert.That(model.Limitations, Does.Contain(BaselineComparator.ChronicFaultDisclosure));
    }

    [Test]
    public async Task ALowerValuePointsDown()
    {
        BaselineModel model = await CompareAsync(Trims(0x70), Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3));
        Assert.That(model.Drift.Single(d => d.SignalId == Trim).State, Is.EqualTo("▼ Outside the usual band, lower"));
    }

    [Test]
    public async Task EveryRecordingLeftOutHasItsReasonAndUnmarkedOnesAreNotEvenOpened()
    {
        var opened = new List<string>();
        BaselineModel model = await CompareAsync(
            Trims(0x80),
            opened,
            [Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3), Healthy("later", 25), Entry("plain", 4), Healthy("s", 20), Healthy("gone", 5)],
            adapterOf: id => id == "h3" ? "ovl.acquisition.usb-elm" : "ovl.acquisition.car-reader");

        Dictionary<string, string> left = model.Excluded.ToDictionary(e => e.SessionId, e => e.Reason);
        Assert.That(left.Keys, Is.EquivalentTo("h3 later plain s gone".Split(' ')));
        Assert.That(left["h3"], Does.Contain("another kind of adapter"));
        Assert.That(left["later"], Does.Contain("not made before"));
        Assert.That(left["plain"], Does.Contain("not mark this recording as healthy"));
        Assert.That(left["s"], Does.Contain("recording being judged"));
        Assert.That(left["gone"], Does.Contain("could not be opened"));
        Assert.That(opened, Is.EquivalentTo("h1 h2 h3 later gone".Split(' ')));
        Assert.That(model.Result!.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
    }

    [Test]
    public async Task ARepairStartsTheBaselineAgain()
    {
        VehicleHistoryEntry repair = Entry("", 10) with { EntryKind = VehicleHistoryEntryKind.RepairEvent, SessionId = null, WorkspaceRoot = null, UserEventDate = "2026-06-10" };
        BaselineModel model = await CompareAsync(Trims(0x80), Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3), repair);

        Assert.That(model.Excluded.Select(e => e.Reason), Has.Exactly(3).Contains("2026-06-10"));
    }

    [Test]
    public async Task ACarWithoutANameIsNeverCompared()
    {
        BaselineModel model = await CompareAsync(Trims(0x80), [], [Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3)], vehicle: "unknown");

        Assert.That(model.Result!.Status, Is.EqualTo(BaselineStatus.VehicleMismatch));
        Assert.That(model.StatusText, Does.Contain("make, model and year"));
    }

    [Test]
    public async Task AMissingSignalIsNamed()
    {
        BaselineModel model = await CompareAsync(Trims(null), Healthy("h1", 1), Healthy("h2", 2), Healthy("h3", 3));
        Assert.That(model.Notes, Has.Some.Contains(Trim));
    }

    [Test]
    public async Task ClearingDuringAComparisonDiscardsItsAnswer()
    {
        var gate = new TaskCompletionSource<LoadedDiagnosticSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new BaselineModel();
        Task run = model.CompareAsync(Loaded("s", 20, Trims(0x80)), "car", [Healthy("h1", 1)], (_, _) => gate.Task, CancellationToken.None);
        Assert.That(model.IsBusy, Is.True);
        model.Clear();
        gate.SetResult(Loaded("h1", 1, Trims(0x80)));
        await run;
        Assert.That((model.Result is null, model.IsBusy), Is.EqualTo((true, false)));
    }

    [Test]
    public void OnlyAnExplicitMarkMakesARecordingHealthyAndItCanBeTakenBack()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-healthy-").FullName;
        try
        {
            var store = new LocalVehicleHistoryStore(Path.Combine(folder, "history.json"));
            LoadedDiagnosticSession session = Loaded("s", 20, Trims(0x80));
            Assert.That(HealthyDesignation.IsMarked(store, session, "car"), Is.False);

            HealthyDesignation.Set(store, session, "car", "Invented car", healthy: true);
            VehicleHistoryEntry entry = new LocalVehicleHistoryStore(store.FilePath).LoadAll().Single();
            Assert.That((entry.IsUserDesignatedHealthy, entry.SessionId, entry.VehicleProfileId), Is.EqualTo((true, "s", "car")));
            Assert.That(HealthyDesignation.IsMarked(store, session, "car"), Is.True);
            Assert.That(HealthyDesignation.IsMarked(store, session, "another car"), Is.False);

            store.Upsert(entry with { Notes = "kept", ReferenceCategory = ReferenceRecordingCategory.WarmIdle });
            HealthyDesignation.Set(store, session, "car", "Invented car", healthy: false);
            entry = store.LoadAll().Single();
            Assert.That((entry.IsUserDesignatedHealthy, entry.Notes, entry.ReferenceCategory), Is.EqualTo((false, "kept", ReferenceRecordingCategory.WarmIdle)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void AHistoryFileFromBeforeTheMarkIsReadAsNotMarked()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-healthy-").FullName;
        try
        {
            string path = Path.Combine(folder, "history.json");
            new LocalVehicleHistoryStore(path).Upsert(Healthy("h1", 1) with { IsUserDesignatedHealthy = true });
            string old = File.ReadAllText(path);
            string without = System.Text.RegularExpressions.Regex.Replace(old, @",\s*""IsUserDesignatedHealthy"": true", string.Empty);
            Assert.That(without, Is.Not.EqualTo(old));
            File.WriteAllText(path, without);
            Assert.That(new LocalVehicleHistoryStore(path).LoadAll().Single().IsUserDesignatedHealthy, Is.False);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Task<BaselineModel> CompareAsync(SyntheticRecording today, params VehicleHistoryEntry[] history) => CompareAsync(today, [], history);

    private static async Task<BaselineModel> CompareAsync(
        SyntheticRecording today, List<string> opened, VehicleHistoryEntry[] history, string vehicle = "car", Func<string, string>? adapterOf = null)
    {
        var model = new BaselineModel();
        await model.CompareAsync(
            Loaded("s", 20, today),
            vehicle,
            [.. history.Select(h => h with { VehicleProfileId = vehicle })],
            (reference, _) =>
            {
                lock (opened)
                {
                    opened.Add(reference.SessionId);
                }

                VehicleHistoryEntry entry = history.Single(h => h.SessionId == reference.SessionId);
                return reference.SessionId == "gone"
                    ? Task.FromException<LoadedDiagnosticSession>(new IOException("invented"))
                    : Task.FromResult(Loaded(reference.SessionId, int.Parse(entry.RecordedTimestampUtc![8..10], System.Globalization.CultureInfo.InvariantCulture), Trims(0x80), adapterOf?.Invoke(reference.SessionId)));
            },
            CancellationToken.None);
        return model;
    }

    private static VehicleHistoryEntry Healthy(string id, int day) => Entry(id, day) with { IsUserDesignatedHealthy = true };

    private static VehicleHistoryEntry Entry(string id, int day) => new(
        $"e-{id}-{day}", VehicleHistoryEntry.SupportedFormatVersion, "car", "", VehicleHistoryEntryKind.DiagnosticRecording, "test", $"2026-06-{day:00} 12:00:00 UTC", null,
        "Invented", "", id, Workspace, null, ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], "2026-06-20 08:00:00 UTC");

    /// <summary>Four seconds of warm idle, standing still, with this long-term trim or none.</summary>
    internal static SyntheticRecording Trims(byte? trim)
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < 4; i++)
        {
            car.Live(i, 0x0C, 0x0C, 0x80).Live(i, 0x05, 130).Live(i, 0x0D, 0);
            _ = trim is { } value ? car.Live(i, 0x07, value) : car;
        }

        return car;
    }

    internal static LoadedDiagnosticSession Loaded(string id, int day, SyntheticRecording car, string? adapter = null, EvidenceOrigin origin = EvidenceOrigin.Synthetic) => new(
        Workspace,
        id,
        new SessionInspectionSnapshot(
            id, "1", new Provenance(origin, AcquisitionMethod.Generator, ProvenanceVerification.Verified, adapter ?? "ovl.acquisition.car-reader", "1"),
            new DateTimeOffset(2026, 6, day, 12, 0, 0, TimeSpan.Zero), RuntimeSessionState.Finalized, null, CompletenessStatus.Complete, ImmutableArray<string>.Empty,
            1, 1, 0, 1, 0, false, "wal"),
        car.Report(origin) with { SessionId = id, EvidenceDigest = $"sha256:{id}" });
}
