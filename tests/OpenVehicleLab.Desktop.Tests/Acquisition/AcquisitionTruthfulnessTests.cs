using System.Collections.Immutable;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Acquisition;

[TestFixture]
public sealed class AcquisitionTruthfulnessTests
{
    private static readonly object WpfHostLock = new();
    private static Dispatcher? s_wpfDispatcher;

    [Test]
    public void TrackerSuccessfulRecordingRequiresRealDbAndNeverClaimsPerObservationReceipt()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            const string sessionId = "sim-ok-001";
            var tracker = new AcquisitionTruthfulnessTracker(AcquisitionSourceKind.SyntheticSimulator);

            tracker.SetConnectionState(ElmAcquisitionState.Ready, "ELM327 v2.3", "6", discoveredPidCount: 12);
            tracker.BeginRecording(workspace, sessionId);
            AcquisitionStatusSnapshot during = tracker.RecordLivePreview();
            Assert.That(during.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.PreviewOnlyPending));
            Assert.That(during.PersistenceBannerText, Does.Contain("Preview only"));
            Assert.That(during.Navigation.CanOpenSession, Is.False);
            Assert.That(during.Navigation.CanInspectEvidence, Is.False);
            Assert.That(during.Navigation.CanViewFaults, Is.False);

            string dbPath = WorkspacePaths.GetDatabasePath(workspace, sessionId);
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            File.WriteAllBytes(dbPath, [1, 2, 3]);

            var result = new RecordingResult(
                sessionId,
                RuntimeSessionState.Finalized,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Complete,
                [],
                CommittedCursor: 5,
                CommittedObservationCount: 5,
                CommittedQualityEventCount: 0,
                ClockSegmentCount: 1,
                KnownLostCount: 0,
                HasUnknownLoss: false,
                FailureDetail: null,
                FinalizationConfirmed: true,
                ConfirmedPersistedState: RuntimeSessionState.Finalized);

            AcquisitionStatusSnapshot done = tracker.CompleteRecording(result, errorDetail: null, ElmAcquisitionState.Ready);
            Assert.That(done.SourceKind, Is.EqualTo(AcquisitionSourceKind.SyntheticSimulator));
            Assert.That(done.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
            Assert.That(done.FinalizationBannerText, Does.Contain("Confirmed Complete"));
            Assert.That(done.PersistenceBannerText, Does.Contain("Session confirmed complete (5 obs"));
            Assert.That(done.PersistenceBannerText, Does.Contain("no per-observation receipt"));
            Assert.That(done.Navigation.DatabaseFileExists, Is.True);
            Assert.That(done.Navigation.CanOpenSession, Is.True);
            Assert.That(done.Navigation.CanInspectEvidence, Is.True);
            Assert.That(done.Navigation.CanViewFaults, Is.True);
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public void TrackerFailedRecordingWithoutDbDisablesNavigationAndReportsFault()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            var tracker = new AcquisitionTruthfulnessTracker();
            tracker.BeginRecording(workspace, "sim-fail-nodb");
            tracker.RecordLivePreview();

            AcquisitionStatusSnapshot failed = tracker.CompleteRecording(
                result: null,
                errorDetail: "Simulated SQLite open error",
                ElmAcquisitionState.Faulted);

            Assert.That(failed.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.UnconfirmedOrFaulted));
            Assert.That(failed.FinalizationBannerText, Does.Contain("UNCONFIRMED / FAULTED"));
            Assert.That(failed.FinalizationBannerText, Does.Contain("Simulated SQLite open error"));
            Assert.That(failed.PersistenceBannerText, Does.Contain("Unconfirmed / faulted; SQLite state unknown until inspected"));
            Assert.That(failed.PersistenceBannerText, Does.Contain("No SQLite session file on disk"));
            Assert.That(failed.Navigation.DatabaseFileExists, Is.False);
            Assert.That(failed.Navigation.CanOpenSession, Is.False);
            Assert.That(failed.Navigation.CanInspectEvidence, Is.False);
            Assert.That(failed.Navigation.CanViewFaults, Is.False);
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public void TrackerUnconfirmedPersistenceEvenWhenFileExistsOnDiskDisablesTerminalNavigation()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            const string sessionId = "sim-unconfirmed-001";
            string dbPath = WorkspacePaths.GetDatabasePath(workspace, sessionId);
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            File.WriteAllBytes(dbPath, [0x53, 0x51]);

            var tracker = new AcquisitionTruthfulnessTracker();
            tracker.BeginRecording(workspace, sessionId);
            tracker.RecordLivePreview();

            var unconfirmed = new RecordingResult(
                sessionId,
                RuntimeSessionState.Faulted,
                OperationalOutcome.Faulted,
                CompletenessStatus.Incomplete,
                ["IncompleteFinalization"],
                CommittedCursor: 1,
                CommittedObservationCount: 1,
                CommittedQualityEventCount: 0,
                ClockSegmentCount: 1,
                KnownLostCount: 0,
                HasUnknownLoss: false,
                FailureDetail: "FinalizeAsync timed out",
                FinalizationConfirmed: false,
                ConfirmedPersistedState: null);

            AcquisitionStatusSnapshot done = tracker.CompleteRecording(unconfirmed, errorDetail: null, ElmAcquisitionState.Ready);
            Assert.That(done.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.UnconfirmedOrFaulted));
            Assert.That(done.FinalizationConfirmed, Is.False);
            Assert.That(done.PersistenceBannerText, Does.Contain("Unconfirmed / faulted"));
            Assert.That(done.Navigation.DatabaseFileExists, Is.True);
            Assert.That(done.Navigation.CanOpenSession, Is.False);
            Assert.That(done.Navigation.CanInspectEvidence, Is.False);
            Assert.That(done.Navigation.CanViewFaults, Is.False);
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public void TrackerConfirmedIncompleteRecordingAllowsConservativeNavigationOnlyWhenDbExists()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            const string sessionId = "sim-incomplete-001";
            var tracker = new AcquisitionTruthfulnessTracker();
            tracker.BeginRecording(workspace, sessionId);
            tracker.RecordLivePreview();
            tracker.RecordLivePreview();
            tracker.RecordLivePreview();

            var incompleteResult = new RecordingResult(
                sessionId,
                RuntimeSessionState.Faulted,
                OperationalOutcome.Faulted,
                CompletenessStatus.Incomplete,
                ["SourceFault", "UnknownSourceLoss"],
                CommittedCursor: 1,
                CommittedObservationCount: 1,
                CommittedQualityEventCount: 1,
                ClockSegmentCount: 1,
                KnownLostCount: 0,
                HasUnknownLoss: true,
                FailureDetail: "CAN bus error",
                FinalizationConfirmed: true,
                ConfirmedPersistedState: RuntimeSessionState.Faulted);

            // Without DB on disk -> navigation disabled despite FinalizationConfirmed == true
            AcquisitionStatusSnapshot withoutDb = tracker.CompleteRecording(incompleteResult, errorDetail: null, ElmAcquisitionState.Ready);
            Assert.That(withoutDb.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedIncomplete));
            Assert.That(withoutDb.HasPreviewVsCommitDiscrepancy, Is.True);
            Assert.That(withoutDb.Navigation.DatabaseFileExists, Is.False);
            Assert.That(withoutDb.Navigation.CanOpenSession, Is.False);

            // With DB on disk -> conservative navigation enabled with explicit incomplete reason
            string dbPath = WorkspacePaths.GetDatabasePath(workspace, sessionId);
            Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
            File.WriteAllBytes(dbPath, [1]);

            AcquisitionStatusSnapshot withDb = tracker.Refresh();
            Assert.That(withDb.Navigation.DatabaseFileExists, Is.True);
            Assert.That(withDb.Navigation.CanOpenSession, Is.True);
            Assert.That(withDb.Navigation.CanInspectEvidence, Is.True);
            Assert.That(withDb.Navigation.CanViewFaults, Is.True);
            Assert.That(withDb.Navigation.Reason, Does.Contain("Confirmed incomplete SQLite prefix"));
            Assert.That(withDb.PersistenceBannerText, Does.Contain("Confirmed incomplete prefix (1 obs; reasons: SourceFault, UnknownSourceLoss)"));
            Assert.That(withDb.PersistenceBannerText, Does.Contain("3 live preview(s) vs 1 committed obs"));
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public void TrackerPreviewWithoutCommittedObservationsFlagsDiscrepancy()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            const string sessionId = "sim-preview-only-001";
            var tracker = new AcquisitionTruthfulnessTracker();
            tracker.BeginRecording(workspace, sessionId);
            tracker.RecordLivePreview();
            tracker.RecordLivePreview();
            tracker.RecordLivePreview();

            var zeroCommitted = new RecordingResult(
                sessionId,
                RuntimeSessionState.Faulted,
                OperationalOutcome.Faulted,
                CompletenessStatus.Incomplete,
                ["StorageFailure"],
                CommittedCursor: 0,
                CommittedObservationCount: 0,
                CommittedQualityEventCount: 0,
                ClockSegmentCount: 1,
                KnownLostCount: 0,
                HasUnknownLoss: false,
                FailureDetail: "AppendBatch failed before commit",
                FinalizationConfirmed: true,
                ConfirmedPersistedState: RuntimeSessionState.Faulted);

            AcquisitionStatusSnapshot done = tracker.CompleteRecording(zeroCommitted, errorDetail: null, ElmAcquisitionState.Ready);
            Assert.That(done.LivePreviewObservationCount, Is.EqualTo(3));
            Assert.That(done.CommittedObservationCount, Is.EqualTo(0));
            Assert.That(done.HasPreviewVsCommitDiscrepancy, Is.True);
            Assert.That(done.PersistenceBannerText, Does.Contain("Confirmed incomplete prefix (0 obs"));
            Assert.That(done.PersistenceBannerText, Does.Contain("3 live preview(s) vs 0 committed obs"));
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public void TrackerEmptyAcquisitionCancellationAndFinalizationErrorAreRepresentedTruthfully()
    {
        string workspace = CreateTempWorkspace();
        try
        {
            var tracker = new AcquisitionTruthfulnessTracker();

            // 1. Empty acquisition (0 committed, 0 previews, Complete)
            const string emptyId = "sim-empty-001";
            string emptyDb = WorkspacePaths.GetDatabasePath(workspace, emptyId);
            Directory.CreateDirectory(Path.GetDirectoryName(emptyDb)!);
            File.WriteAllBytes(emptyDb, [1]);

            tracker.BeginRecording(workspace, emptyId);
            AcquisitionStatusSnapshot emptyDone = tracker.CompleteRecording(
                new RecordingResult(
                    emptyId,
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.StoppedNormally,
                    CompletenessStatus.Complete,
                    [],
                    0,
                    0,
                    0,
                    1,
                    0,
                    false,
                    null,
                    FinalizationConfirmed: true,
                    ConfirmedPersistedState: RuntimeSessionState.Finalized),
                errorDetail: null,
                ElmAcquisitionState.Ready);
            Assert.That(emptyDone.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
            Assert.That(emptyDone.CommittedObservationCount, Is.EqualTo(0));
            Assert.That(emptyDone.HasPreviewVsCommitDiscrepancy, Is.False);
            Assert.That(emptyDone.PersistenceBannerText, Does.Contain("0 obs"));

            // 2. Cancellation (confirmed incomplete with CancelledBeforeEnd)
            const string cancelId = "sim-cancel-001";
            string cancelDb = WorkspacePaths.GetDatabasePath(workspace, cancelId);
            Directory.CreateDirectory(Path.GetDirectoryName(cancelDb)!);
            File.WriteAllBytes(cancelDb, [1]);

            tracker.BeginRecording(workspace, cancelId);
            tracker.RecordLivePreview();
            AcquisitionStatusSnapshot cancelled = tracker.CompleteRecording(
                new RecordingResult(
                    cancelId,
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.Cancelled,
                    CompletenessStatus.Incomplete,
                    ["CancelledBeforeEnd", "UnknownTail"],
                    1,
                    1,
                    0,
                    1,
                    0,
                    true,
                    null,
                    FinalizationConfirmed: true,
                    ConfirmedPersistedState: RuntimeSessionState.Finalized),
                errorDetail: null,
                ElmAcquisitionState.Ready);
            Assert.That(cancelled.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedIncomplete));
            Assert.That(cancelled.FinalizationBannerText, Does.Contain("CancelledBeforeEnd"));
            Assert.That(cancelled.Navigation.CanOpenSession, Is.True);

            // 3. Finalization error (FinalizationConfirmed == false)
            const string finErrId = "sim-finerr-001";
            tracker.BeginRecording(workspace, finErrId);
            AcquisitionStatusSnapshot finError = tracker.CompleteRecording(
                new RecordingResult(
                    finErrId,
                    RuntimeSessionState.Faulted,
                    OperationalOutcome.Faulted,
                    CompletenessStatus.Incomplete,
                    ["IncompleteFinalization"],
                    0,
                    0,
                    0,
                    1,
                    0,
                    false,
                    "Finalization failed: disk I/O error",
                    FinalizationConfirmed: false,
                    ConfirmedPersistedState: null),
                errorDetail: null,
                ElmAcquisitionState.Ready);
            Assert.That(finError.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.UnconfirmedOrFaulted));
            Assert.That(finError.FinalizationBannerText, Does.Contain("disk I/O error"));
            Assert.That(finError.Navigation.CanOpenSession, Is.False);
        }
        finally
        {
            CleanupDirectory(workspace);
        }
    }

    [Test]
    public async Task StaWpfSuccessfulRecordingUpdatesTruthfulBannersAndEnablesNavigationWithRealDb()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor();
            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.PreviewOnlyPending));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.False);

                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                AcquisitionStatusSnapshot status = monitor.CurrentStatus;
                Assert.That(status.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
                Assert.That(status.FinalizationConfirmed, Is.True);
                Assert.That(status.Completeness, Is.EqualTo(CompletenessStatus.Complete));
                Assert.That(status.Navigation.DatabaseFileExists, Is.True);
                Assert.That(File.Exists(status.Navigation.DatabasePath), Is.True);

                Assert.That(monitor.AcqFinalizationText.Text, Does.Contain("Confirmed Complete"));
                Assert.That(monitor.AcqPersistenceText.Text, Does.Contain("Session confirmed complete"));
                Assert.That(monitor.AcqPersistenceText.Text, Does.Contain("no per-observation receipt"));
                Assert.That(monitor.AcqReading.Text, Does.StartWith("STALE:"));
                Assert.That(monitor.AcqQualityText.Text, Does.Not.Contain("Durably confirmed"));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.True);
                Assert.That(monitor.InspectCapturedEvidenceButton.IsEnabled, Is.True);
                Assert.That(monitor.ViewCapturedFaultsButton.IsEnabled, Is.True);
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    [Category("Slow")]
    public async Task StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor
            {
                SessionStoreFactory = _ => new FailingCreateSessionStore("Simulated startup failure before SQLite creation"),
            };
            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                AcquisitionStatusSnapshot status = monitor.CurrentStatus;
                Assert.That(status.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.UnconfirmedOrFaulted));
                Assert.That(status.Navigation.DatabaseFileExists, Is.False);
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.False);
                Assert.That(monitor.InspectCapturedEvidenceButton.IsEnabled, Is.False);
                Assert.That(monitor.ViewCapturedFaultsButton.IsEnabled, Is.False);

                string expectedFinalization = monitor.AcqFinalizationText.Text;
                string expectedPersistence = monitor.AcqPersistenceText.Text;
                Assert.That(expectedFinalization, Does.Contain("UNCONFIRMED / FAULTED"));
                Assert.That(expectedFinalization, Does.Contain("Simulated startup failure before SQLite creation"));
                Assert.That(expectedPersistence, Does.Contain("No SQLite session file on disk"));

                // Scenario 7: Selecting different channels after terminal failure MUST preserve terminal failure banners
                Assert.That(monitor.SimChannelsList.Items.Count, Is.GreaterThan(1));
                int currentIdx = monitor.SimChannelsList.SelectedIndex;
                monitor.SimChannelsList.SelectedIndex = currentIdx == 0 ? 1 : 0;
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(monitor.AcqFinalizationText.Text, Is.EqualTo(expectedFinalization));
                Assert.That(monitor.AcqPersistenceText.Text, Is.EqualTo(expectedPersistence));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.False);
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfFinalizationErrorLeavesPersistenceUnconfirmedAndNavigationDisabled()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor
            {
                SessionStoreFactory = ws => new InterceptingSessionStore(
                    new SqliteSessionStore(ws),
                    failOnFinalizeMessage: "Simulated finalization I/O failure"),
            };
            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                AcquisitionStatusSnapshot status = monitor.CurrentStatus;
                Assert.That(status.FinalizationConfirmed, Is.False);
                Assert.That(status.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.UnconfirmedOrFaulted));
                Assert.That(status.Navigation.DatabaseFileExists, Is.True);
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.False);
                Assert.That(monitor.InspectCapturedEvidenceButton.IsEnabled, Is.False);
                Assert.That(monitor.ViewCapturedFaultsButton.IsEnabled, Is.False);
                Assert.That(monitor.AcqFinalizationText.Text, Does.Contain("Simulated finalization I/O failure"));
                Assert.That(monitor.AcqPersistenceText.Text, Does.Contain("Unconfirmed / faulted"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfPreviewWithoutCommittedObservationsAndShorterCommittedPrefixReportDiscrepancyHonestly()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();

            // Case A: Previews observed (live callbacks > 0) while AppendBatch fails before committing any observation (0 committed)
            var monitorZeroCommit = new AcquisitionMonitor
            {
                SessionStoreFactory = ws => new InterceptingSessionStore(
                    new SqliteSessionStore(ws),
                    maxSuccessfulAppendsBeforeFailure: 0,
                    failOnAppendMessage: "Simulated storage write failure before commit"),
            };
            try
            {
                monitorZeroCommit.SetWorkspaceRoot(workspace);
                await monitorZeroCommit.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitorZeroCommit.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitorZeroCommit).ConfigureAwait(true);

                AcquisitionStatusSnapshot zeroSnap = monitorZeroCommit.CurrentStatus;
                Assert.That(zeroSnap.LivePreviewObservationCount, Is.GreaterThan(0));
                Assert.That(zeroSnap.CommittedObservationCount, Is.EqualTo(0));
                Assert.That(zeroSnap.HasPreviewVsCommitDiscrepancy, Is.True);
                Assert.That(zeroSnap.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedIncomplete));
                Assert.That(monitorZeroCommit.AcqPersistenceText.Text, Does.Contain("Confirmed incomplete prefix (0 obs"));
                Assert.That(monitorZeroCommit.AcqPersistenceText.Text, Does.Contain("vs 0 committed obs"));
                Assert.That(monitorZeroCommit.AcqQualityText.Text, Does.Not.Contain("Durably confirmed"));
            }
            finally
            {
                monitorZeroCommit.Dispose();
            }

            // Case B: Shorter committed prefix (first batch commits, then second batch waits until >=committed+2 live previews exist before failing)
            var prefixPreviewsReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitorPrefix = new AcquisitionMonitor
            {
                TransportFactory = () => SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9),
                SessionStoreFactory = ws => new InterceptingSessionStore(
                    new SqliteSessionStore(ws),
                    maxSuccessfulAppendsBeforeFailure: 1,
                    failOnAppendMessage: "Simulated write failure on second batch",
                    beforeFailAppendGate: prefixPreviewsReady.Task),
            };
            monitorPrefix.StatusChanged += snap =>
            {
                if (snap.CommittedObservationCount is null && snap.LivePreviewObservationCount >= 36)
                {
                    prefixPreviewsReady.TrySetResult();
                }
            };
            try
            {
                monitorPrefix.SetWorkspaceRoot(workspace);
                await monitorPrefix.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitorPrefix.StartRecordingAsync(maxCycles: 10, pollInterval: TimeSpan.FromMilliseconds(15)).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitorPrefix).ConfigureAwait(true);

                AcquisitionStatusSnapshot prefixSnap = monitorPrefix.CurrentStatus;
                Assert.That(prefixSnap.FinalizationConfirmed, Is.True);
                Assert.That(prefixSnap.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
                Assert.That(prefixSnap.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedIncomplete));
                Assert.That(prefixSnap.CommittedObservationCount, Is.GreaterThan(0));
                Assert.That(prefixSnap.LivePreviewObservationCount, Is.GreaterThan(prefixSnap.CommittedObservationCount!.Value));
                Assert.That(prefixSnap.HasPreviewVsCommitDiscrepancy, Is.True);
                Assert.That(monitorPrefix.AcqPersistenceText.Text, Does.Contain("Confirmed incomplete prefix"));
                Assert.That(monitorPrefix.AcqPersistenceText.Text, Does.Contain("unpersisted preview tail"));
                // Incomplete DB exists on disk -> navigation allowed with conservative warning
                Assert.That(monitorPrefix.OpenSessionButton.IsEnabled, Is.True);
            }
            finally
            {
                prefixPreviewsReady.TrySetResult();
                monitorPrefix.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfIncompleteRecordingEmptyAcquisitionAndDeterministicCancellation()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();

            // 1. Empty acquisition (0 committed observations when discovery returns NO DATA and polled op returns CAN ERROR QualityEvent)
            var monitorEmpty = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    _ => "CAN ERROR\r>",
                }),
            };
            try
            {
                monitorEmpty.SetWorkspaceRoot(workspace);
                await monitorEmpty.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitorEmpty.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitorEmpty).ConfigureAwait(true);

                AcquisitionStatusSnapshot emptySnap = monitorEmpty.CurrentStatus;
                Assert.That(emptySnap.CommittedObservationCount, Is.EqualTo(0));
                Assert.That(emptySnap.FinalizationConfirmed, Is.True);
                Assert.That(emptySnap.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
                Assert.That(emptySnap.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedIncomplete));
                Assert.That(monitorEmpty.AcqPersistenceText.Text, Does.Contain("0 obs"));
                Assert.That(monitorEmpty.AcqFinalizationText.Text, Does.Contain("Confirmed Incomplete"));
                Assert.That(monitorEmpty.OpenSessionButton.IsEnabled, Is.True);
            }
            finally
            {
                monitorEmpty.Dispose();
            }

            // 2. Deterministic cancellation via TaskCompletionSource barrier (zero sleeps)
            var firstPollEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseOrCancelGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var monitorCancel = new AcquisitionMonitor
            {
                TransportFactory = () => new BlockingControlledTransport(firstPollEntered, releaseOrCancelGate),
            };
            try
            {
                monitorCancel.SetWorkspaceRoot(workspace);
                await monitorCancel.ConnectSimulatorAsync().ConfigureAwait(true);

                Task startTask = monitorCancel.StartRecordingAsync(maxCycles: 10, pollInterval: TimeSpan.Zero);
                await firstPollEntered.Task.ConfigureAwait(true);

                Task stopTask = monitorCancel.StopRecordingAsync();
                releaseOrCancelGate.TrySetCanceled();

                await startTask.ConfigureAwait(true);
                await stopTask.ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitorCancel).ConfigureAwait(true);

                AcquisitionStatusSnapshot cancelSnap = monitorCancel.CurrentStatus;
                Assert.That(
                    cancelSnap.IsTerminal,
                    Is.True,
                    $"Expected terminal snapshot, got Lifecycle={cancelSnap.LifecycleState}, Persistence={cancelSnap.PersistenceState}, TaskStatus={monitorCancel.ActiveRecordingTask?.Status}, Finalization='{cancelSnap.FinalizationBannerText}'");
                Assert.That(
                    cancelSnap.PersistenceState,
                    Is.AnyOf(
                        AcquisitionPersistenceState.SessionConfirmedIncomplete,
                        AcquisitionPersistenceState.UnconfirmedOrFaulted));
                if (cancelSnap.PersistenceState == AcquisitionPersistenceState.SessionConfirmedIncomplete)
                {
                    Assert.That(monitorCancel.AcqFinalizationText.Text, Does.Contain("CancelledBeforeEnd"));
                }
                else
                {
                    Assert.That(monitorCancel.OpenSessionButton.IsEnabled, Is.False);
                }
            }
            finally
            {
                releaseOrCancelGate.TrySetCanceled();
                monitorCancel.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    private static async Task WaitForRecordingTaskAndDispatcherAsync(AcquisitionMonitor monitor)
    {
        if (monitor.ActiveRecordingTask is not null)
        {
            await monitor.ActiveRecordingTask.ConfigureAwait(true);
        }

        await Dispatcher.Yield(DispatcherPriority.Background);
    }

    private static Task RunOnWpfDispatcherAsync(Func<Task> action)
    {
        Dispatcher dispatcher = EnsureWpfDispatcher();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await action().ConfigureAwait(true);
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    private static Dispatcher EnsureWpfDispatcher()
    {
        lock (WpfHostLock)
        {
            if (s_wpfDispatcher is not null)
            {
                return s_wpfDispatcher;
            }

            using var ready = new ManualResetEventSlim(false);
            Dispatcher? created = null;
            Exception? startupError = null;
            var uiThread = new Thread(() =>
            {
                try
                {
                    var dispatcher = Dispatcher.CurrentDispatcher;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                    if (Application.Current is null)
                    {
                        var app = new Application
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown,
                        };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative),
                        });
                    }

                    created = dispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    startupError = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "OVL-D1-WpfTestDispatcher",
            };
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.Start();
            ready.Wait();
            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }

            s_wpfDispatcher = created ?? throw new InvalidOperationException("Failed to start WPF test dispatcher.");
            return s_wpfDispatcher;
        }
    }

    private static string CreateTempWorkspace()
    {
        string path = Path.Combine(Path.GetTempPath(), "ovl-d1-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup in test teardown
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup in test teardown
        }
    }

    private sealed class FailingCreateSessionStore(string message) : ISessionStore
    {
        public ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromException<ISessionWriter>(new IOException(message));
    }

    private sealed class InterceptingSessionStore(
        ISessionStore inner,
        int? maxSuccessfulAppendsBeforeFailure = null,
        string? failOnAppendMessage = null,
        string? failOnFinalizeMessage = null,
        Task? beforeFailAppendGate = null) : ISessionStore
    {
        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            ISessionWriter innerWriter = await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
            return new InterceptingSessionWriter(
                innerWriter,
                maxSuccessfulAppendsBeforeFailure,
                failOnAppendMessage,
                failOnFinalizeMessage,
                beforeFailAppendGate);
        }

        private sealed class InterceptingSessionWriter(
            ISessionWriter inner,
            int? maxSuccessfulAppendsBeforeFailure,
            string? failOnAppendMessage,
            string? failOnFinalizeMessage,
            Task? beforeFailAppendGate) : ISessionWriter
        {
            private int _appendCount;

            public string SessionId => inner.SessionId;
            public long CommittedCursor => inner.CommittedCursor;

            public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
                inner.MarkRecordingAsync(cancellationToken);

            public async ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken)
            {
                if (batch.Records.Count > 0
                    && maxSuccessfulAppendsBeforeFailure.HasValue
                    && _appendCount >= maxSuccessfulAppendsBeforeFailure.Value)
                {
                    if (beforeFailAppendGate is not null)
                    {
                        await beforeFailAppendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }

                    throw new IOException(failOnAppendMessage ?? "Simulated append failure.");
                }

                // A slow computer may save the discovery evidence alone first; only batches holding a reading count.
                if (batch.Records.Any(static r => r.Kind == OpenVehicleLab.Core.Assembly.RecordKind.RawBytes))
                {
                    _appendCount++;
                }

                return await inner.AppendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            }

            public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken)
            {
                if (!string.IsNullOrWhiteSpace(failOnFinalizeMessage))
                {
                    return ValueTask.FromException(new IOException(failOnFinalizeMessage));
                }

                return inner.FinalizeAsync(finalization, cancellationToken);
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    private sealed class BlockingControlledTransport(
        TaskCompletionSource firstPollEntered,
        TaskCompletionSource<string> pollReplyGate) : IElmTextTransport
    {
        private string _lastReply = "OK\r>";

        public ValueTask WriteCommandAsync(string command, CancellationToken cancellationToken)
        {
            string trimmed = command.Trim();
            if (trimmed == "ATZ")
            {
                _lastReply = "ATZ\rELM327 v2.3\r>";
            }
            else if (trimmed is "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0")
            {
                _lastReply = $"{trimmed}\rOK\r>";
            }
            else if (trimmed == "ATDPN")
            {
                _lastReply = "ATDPN\rA6\r>";
            }
            else if (trimmed == "0100")
            {
                _lastReply = "0100\r7E8 06 41 00 BE 3E B8 11\r>";
            }
            else if (trimmed is "0120" or "0140")
            {
                _lastReply = $"{trimmed}\rNO DATA\r>";
            }
            else if (trimmed is "03" or "07" or "0A")
            {
                _lastReply = $"{trimmed}\rNO DATA\r>";
            }
            else
            {
                firstPollEntered.TrySetResult();
                return WaitForGateAsync(cancellationToken);
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            string? reply = _lastReply;
            _lastReply = string.Empty;
            return ValueTask.FromResult<string?>(string.IsNullOrEmpty(reply) ? null : reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private async ValueTask WaitForGateAsync(CancellationToken cancellationToken)
        {
            using CancellationTokenRegistration reg = cancellationToken.Register(
                static s => ((TaskCompletionSource<string>)s!).TrySetCanceled(),
                pollReplyGate);
            _lastReply = await pollReplyGate.Task.ConfigureAwait(false);
        }
    }
}
