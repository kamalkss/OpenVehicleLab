using System.Collections.Immutable;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Context;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Context;

[TestFixture]
public sealed class RecoverableContextStorageTests
{
    private static readonly object WpfAppLock = new();
    private string _tempRoot = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ovl-d5-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [TearDown]
    public void TearDown()
    {
        if (!string.IsNullOrWhiteSpace(_tempRoot) && Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Test]
    public void CoordinatorClassifiesAllSevenStorageErrorKindsAndDirectOperationalExceptions()
    {
        string samplePath = Path.Combine(_tempRoot, "sample.json");

        foreach (LocalContextStorageErrorKind kind in Enum.GetValues<LocalContextStorageErrorKind>())
        {
            ContextStorageOperationResult<int> result = DesktopContextStorageCoordinator.Execute<int>(
                "Local Research Notes",
                samplePath,
                () => throw new LocalContextStorageException(kind, samplePath, $"Simulated {kind}"));

            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.ErrorKind, Is.EqualTo(kind));
            Assert.That(result.FilePath, Is.EqualTo(samplePath));
            Assert.That(result.ErrorTitle, Is.Not.Null.And.Not.Empty);
            Assert.That(result.UserMessage, Does.Contain(samplePath));
        }

        ContextStorageOperationResult<int> ioFail = DesktopContextStorageCoordinator.Execute<int>(
            "Local Vehicle History",
            samplePath,
            () => throw new IOException("Disk read failure"));
        Assert.That(ioFail.Succeeded, Is.False);
        Assert.That(ioFail.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.IoFailure));

        ContextStorageOperationResult<int> authFail = DesktopContextStorageCoordinator.Execute<int>(
            "Local Vehicle History",
            samplePath,
            () => throw new UnauthorizedAccessException("Access denied"));
        Assert.That(authFail.Succeeded, Is.False);
        Assert.That(authFail.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.PermissionDenied));

        ContextStorageOperationResult<int> jsonFail = DesktopContextStorageCoordinator.Execute<int>(
            "Local Guided Investigation",
            samplePath,
            () => throw new JsonException("Unexpected token"));
        Assert.That(jsonFail.Succeeded, Is.False);
        Assert.That(jsonFail.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.MalformedJson));
    }

    [Test]
    public void CoordinatorDoesNotSwallowProgrammingDefects()
    {
        string samplePath = Path.Combine(_tempRoot, "sample.json");

        Assert.Throws<ArgumentNullException>(() =>
            DesktopContextStorageCoordinator.Execute<int>("Notes", samplePath, () => throw new ArgumentNullException("param")));
        Assert.Throws<ArgumentException>(() =>
            DesktopContextStorageCoordinator.Execute<int>("Notes", samplePath, () => throw new ArgumentException("bad arg")));
        Assert.Throws<InvalidOperationException>(() =>
            DesktopContextStorageCoordinator.Execute<int>("Notes", samplePath, () => throw new InvalidOperationException("bug")));
        Assert.Throws<InvalidCastException>(() =>
            DesktopContextStorageCoordinator.Execute<int>("Notes", samplePath, () => throw new InvalidCastException("bug")));
        Assert.Throws<IndexOutOfRangeException>(() =>
            DesktopContextStorageCoordinator.Execute<int>("Notes", samplePath, static () =>
            {
                int[] empty = [];
                return empty[0];
            }));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void MalformedNotesJsonStartupAndSavePreserveDamagedFileAndRetainFormEdits()
    {
        RunStaWpfTest(async () =>
        {
            string notesPath = Path.Combine(_tempRoot, "research-notes.json");
            byte[] malformedBytes = Encoding.UTF8.GetBytes("{ this-is-not-valid-json ");
            await File.WriteAllBytesAsync(notesPath, malformedBytes).ConfigureAwait(true);

            var noteStore = new LocalResearchNoteStore(notesPath);
            var historyStore = new LocalVehicleHistoryStore(Path.Combine(_tempRoot, "vehicle-history.json"));
            var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempRoot, "guided-investigations.json"));
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                var notesGrid = (DataGrid)window.FindName("ResearchNotesGrid");
                var notesPathText = (TextBlock)window.FindName("NotesPathText");
                var footer = (TextBlock)window.FindName("FooterStatusText");

                Assert.That(notesGrid.Items.Count, Is.EqualTo(0));
                Assert.That(notesPathText.Text, Does.Contain("LOAD ERROR"));
                Assert.That(footer.Text, Does.Contain("Malformed"));
                Assert.That(await File.ReadAllBytesAsync(notesPath).ConfigureAwait(true), Is.EqualTo(malformedBytes));

                // Fill user inputs and attempt save -> fails safely, retains ALL form fields, preserves damaged file.
                var titleBox = (TextBox)window.FindName("NoteTitleBox");
                var urlBox = (TextBox)window.FindName("NoteUrlBox");
                var findingBox = (TextBox)window.FindName("NoteFindingBox");
                var bodyBox = (TextBox)window.FindName("NoteBodyBox");
                var saveButton = (Button)window.FindName("SaveResearchNoteButton");

                titleBox.Text = "Fuel Trim Observation";
                urlBox.Text = "https://example.invalid/obd";
                findingBox.Text = "LTFT +18% at idle";
                bodyBox.Text = "Check intake manifold boot for cracks.";

                saveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0].Title, Does.Contain("Malformed"));
                Assert.That(titleBox.Text, Is.EqualTo("Fuel Trim Observation"));
                Assert.That(urlBox.Text, Is.EqualTo("https://example.invalid/obd"));
                Assert.That(findingBox.Text, Is.EqualTo("LTFT +18% at idle"));
                Assert.That(bodyBox.Text, Is.EqualTo("Check intake manifold boot for cracks."));
                Assert.That(await File.ReadAllBytesAsync(notesPath).ConfigureAwait(true), Is.EqualTo(malformedBytes));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void MalformedHistoryJsonStartupAndAddPreserveDamagedFileAndRetainHistoryInputs()
    {
        RunStaWpfTest(async () =>
        {
            string historyPath = Path.Combine(_tempRoot, "vehicle-history.json");
            byte[] malformedBytes = Encoding.UTF8.GetBytes("[{\"EntryId\": ");
            await File.WriteAllBytesAsync(historyPath, malformedBytes).ConfigureAwait(true);

            var noteStore = new LocalResearchNoteStore(Path.Combine(_tempRoot, "research-notes.json"));
            var historyStore = new LocalVehicleHistoryStore(historyPath);
            var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempRoot, "guided-investigations.json"));
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                var historyGrid = (DataGrid)window.FindName("VehicleHistoryGrid");
                var footer = (TextBlock)window.FindName("FooterStatusText");

                Assert.That(historyGrid.Items.Count, Is.EqualTo(0));
                Assert.That(footer.Text, Does.Contain("Malformed"));
                Assert.That(await File.ReadAllBytesAsync(historyPath).ConfigureAwait(true), Is.EqualTo(malformedBytes));

                var eventTitleBox = (TextBox)window.FindName("HistoryEventTitleBox");
                var eventDateBox = (TextBox)window.FindName("HistoryEventDateBox");
                var eventDtcsBox = (TextBox)window.FindName("HistoryEventDtcsBox");
                var addButton = (Button)window.FindName("AddHistoryEventButton");

                eventTitleBox.Text = "Replaced PCV hose";
                eventDateBox.Text = "2026-03-14";
                eventDtcsBox.Text = "P0171";

                addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0].Title, Does.Contain("Malformed"));
                Assert.That(eventTitleBox.Text, Is.EqualTo("Replaced PCV hose"));
                Assert.That(eventDateBox.Text, Is.EqualTo("2026-03-14"));
                Assert.That(eventDtcsBox.Text, Is.EqualTo("P0171"));
                Assert.That(await File.ReadAllBytesAsync(historyPath).ConfigureAwait(true), Is.EqualTo(malformedBytes));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void OversizedSidecarsReportFileTooLargeAndPreserveFilesByteForByte()
    {
        RunStaWpfTest(async () =>
        {
            string notesPath = Path.Combine(_tempRoot, "oversized-notes.json");
            string historyPath = Path.Combine(_tempRoot, "oversized-history.json");
            byte[] oversizedNotes = Encoding.UTF8.GetBytes("[" + new string(' ', 400) + "]");
            byte[] oversizedHistory = Encoding.UTF8.GetBytes("[" + new string(' ', 400) + "]");
            await File.WriteAllBytesAsync(notesPath, oversizedNotes).ConfigureAwait(true);
            await File.WriteAllBytesAsync(historyPath, oversizedHistory).ConfigureAwait(true);

            var smallOptions = new LocalJsonStoreOptions(maxReadBytes: 128);
            var noteStore = new LocalResearchNoteStore(notesPath, smallOptions);
            var historyStore = new LocalVehicleHistoryStore(historyPath, smallOptions);
            var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempRoot, "guided.json"), smallOptions);
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                var notesPathText = (TextBlock)window.FindName("NotesPathText");
                Assert.That(notesPathText.Text, Does.Contain("FileTooLarge"));

                ((TextBox)window.FindName("NoteTitleBox")).Text = "Keep my draft";
                ((Button)window.FindName("SaveResearchNoteButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                ((TextBox)window.FindName("HistoryEventTitleBox")).Text = "Keep my event";
                ((Button)window.FindName("AddHistoryEventButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(2));
                Assert.That(errors[0].Title, Does.Contain("Too Large"));
                Assert.That(errors[1].Title, Does.Contain("Too Large"));
                Assert.That(((TextBox)window.FindName("NoteTitleBox")).Text, Is.EqualTo("Keep my draft"));
                Assert.That(((TextBox)window.FindName("HistoryEventTitleBox")).Text, Is.EqualTo("Keep my event"));
                Assert.That(await File.ReadAllBytesAsync(notesPath).ConfigureAwait(true), Is.EqualTo(oversizedNotes));
                Assert.That(await File.ReadAllBytesAsync(historyPath).ConfigureAwait(true), Is.EqualTo(oversizedHistory));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void LockedSidecarRetainsFormInputsAndSucceedsImmediatelyOnceLockClears()
    {
        RunStaWpfTest(() =>
        {
            string notesPath = Path.Combine(_tempRoot, "locked-notes.json");
            string historyPath = Path.Combine(_tempRoot, "locked-history.json");
            var fastLockTimeout = new LocalJsonStoreOptions(
                lockTimeout: TimeSpan.FromMilliseconds(35),
                lockPollInterval: TimeSpan.FromMilliseconds(10));

            var noteStore = new LocalResearchNoteStore(notesPath, fastLockTimeout);
            var historyStore = new LocalVehicleHistoryStore(historyPath, fastLockTimeout);
            var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempRoot, "locked-guided.json"), fastLockTimeout);
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                var titleBox = (TextBox)window.FindName("NoteTitleBox");
                var findingBox = (TextBox)window.FindName("NoteFindingBox");
                var bodyBox = (TextBox)window.FindName("NoteBodyBox");
                var saveNoteBtn = (Button)window.FindName("SaveResearchNoteButton");
                var notesGrid = (DataGrid)window.FindName("ResearchNotesGrid");

                var histTitleBox = (TextBox)window.FindName("HistoryEventTitleBox");
                var histDateBox = (TextBox)window.FindName("HistoryEventDateBox");
                var histDtcsBox = (TextBox)window.FindName("HistoryEventDtcsBox");
                var addHistBtn = (Button)window.FindName("AddHistoryEventButton");
                var histGrid = (DataGrid)window.FindName("VehicleHistoryGrid");

                titleBox.Text = "MAF Sensor Cleaning";
                findingBox.Text = "Trim returned to +2%";
                bodyBox.Text = "Retained across lock failure";

                histTitleBox.Text = "Cleaned MAF";
                histDateBox.Text = "2026-04-01";
                histDtcsBox.Text = "P0101";

                // Hold external OS locks on both .lock files
                using (var noteLock = new FileStream(notesPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                using (var histLock = new FileStream(historyPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    saveNoteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    addHistBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Assert.That(errors, Has.Count.EqualTo(2));
                    Assert.That(errors[0].Title, Does.Contain("Locked"));
                    Assert.That(errors[1].Title, Does.Contain("Locked"));

                    // All form fields remain intact
                    Assert.That(titleBox.Text, Is.EqualTo("MAF Sensor Cleaning"));
                    Assert.That(findingBox.Text, Is.EqualTo("Trim returned to +2%"));
                    Assert.That(bodyBox.Text, Is.EqualTo("Retained across lock failure"));
                    Assert.That(histTitleBox.Text, Is.EqualTo("Cleaned MAF"));
                    Assert.That(histDateBox.Text, Is.EqualTo("2026-04-01"));
                    Assert.That(histDtcsBox.Text, Is.EqualTo("P0101"));
                }

                // Locks cleared -> immediate retry without re-typing succeeds cleanly
                saveNoteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                addHistBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(2));
                Assert.That(notesGrid.Items.Count, Is.EqualTo(1));
                Assert.That(histGrid.Items.Count, Is.EqualTo(1));
                Assert.That(titleBox.Text, Is.Empty);
                Assert.That(histTitleBox.Text, Is.Empty);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void FailedDeleteRetainsSelectionAndSucceedsOnceLockClears()
    {
        RunStaWpfTest(() =>
        {
            string notesPath = Path.Combine(_tempRoot, "del-notes.json");
            string historyPath = Path.Combine(_tempRoot, "del-history.json");
            var fastLockTimeout = new LocalJsonStoreOptions(
                lockTimeout: TimeSpan.FromMilliseconds(35),
                lockPollInterval: TimeSpan.FromMilliseconds(10));

            var noteStore = new LocalResearchNoteStore(notesPath, fastLockTimeout);
            noteStore.SaveNote(new LocalResearchNote("n1", "2026-01-01 00:00", "P0171", "Unknown", null, "Note 1", string.Empty, "Finding", "Body"));

            var historyStore = new LocalVehicleHistoryStore(historyPath, fastLockTimeout);
            historyStore.Upsert(new VehicleHistoryEntry(
                "h1",
                VehicleHistoryEntry.SupportedFormatVersion,
                VehicleApplicabilityProfile.Unknown.ProfileId,
                "Unknown vehicle",
                VehicleHistoryEntryKind.UserNote,
                "User Entry",
                null,
                "2026-01-01",
                "History Event 1",
                string.Empty,
                null,
                null,
                null,
                ReferenceRecordingCategory.None,
                ReferenceValidationTier.UserDesignated,
                null,
                ImmutableArray<string>.Empty,
                string.Empty));

            var guidedStore = new LocalGuidedInvestigationStore(Path.Combine(_tempRoot, "del-guided.json"), fastLockTimeout);
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                var notesGrid = (DataGrid)window.FindName("ResearchNotesGrid");
                var delNoteBtn = (Button)window.FindName("DeleteResearchNoteButton");
                var histGrid = (DataGrid)window.FindName("VehicleHistoryGrid");
                var delHistBtn = (Button)window.FindName("DeleteHistoryEntryButton");

                notesGrid.SelectedIndex = 0;
                histGrid.SelectedIndex = 0;

                using (var noteLock = new FileStream(notesPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                using (var histLock = new FileStream(historyPath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    delNoteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    delHistBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    Assert.That(errors, Has.Count.EqualTo(2));
                    Assert.That(notesGrid.Items.Count, Is.EqualTo(1));
                    Assert.That(notesGrid.SelectedIndex, Is.EqualTo(0));
                    Assert.That(histGrid.Items.Count, Is.EqualTo(1));
                    Assert.That(histGrid.SelectedIndex, Is.EqualTo(0));
                }

                delNoteBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                delHistBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(2));
                Assert.That(notesGrid.Items.Count, Is.EqualTo(0));
                Assert.That(histGrid.Items.Count, Is.EqualTo(0));
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void DamagedSidecarsLeaveSqliteSessionReplayFaultsGuidedEvaluationAndEvidenceIntact()
    {
        RunStaWpfTest(async () =>
        {
            string ws = Path.Combine(_tempRoot, "ws-sqlite-ok");
            Directory.CreateDirectory(ws);
            var sqliteStore = new SqliteSessionStore(ws);
            await using (var source = new SyntheticObdDiagnosticSource())
            {
                RecordingResult rec = await RecordingCoordinator
                    .RecordAsync(source, sqliteStore, RecordingOptions.Default, "run-ok")
                    .ConfigureAwait(true);
                Assert.That(rec.FinalizationConfirmed, Is.True, rec.FailureDetail);
            }

            string notesPath = Path.Combine(_tempRoot, "bad-notes.json");
            string historyPath = Path.Combine(_tempRoot, "bad-history.json");
            string guidedPath = Path.Combine(_tempRoot, "bad-guided.json");
            byte[] badNotes = Encoding.UTF8.GetBytes("{corrupt notes");
            byte[] badHistory = Encoding.UTF8.GetBytes("{corrupt history");
            byte[] badGuided = Encoding.UTF8.GetBytes("{corrupt guided");

            await File.WriteAllBytesAsync(notesPath, badNotes).ConfigureAwait(true);
            await File.WriteAllBytesAsync(historyPath, badHistory).ConfigureAwait(true);
            await File.WriteAllBytesAsync(guidedPath, badGuided).ConfigureAwait(true);

            var noteStore = new LocalResearchNoteStore(notesPath);
            var historyStore = new LocalVehicleHistoryStore(historyPath);
            var guidedStore = new LocalGuidedInvestigationStore(guidedPath);
            var errors = new List<(string Title, string Message)>();

            using var window = CreateHiddenTestWindow(historyStore, noteStore, guidedStore, errors);
            try
            {
                window.Show();

                // Opening real SQLite evidence succeeds completely despite all 3 JSON sidecars being damaged.
                await window.OpenSessionAsync(ws, "run-ok").ConfigureAwait(true);

                Assert.That(errors, Is.Empty);
                Assert.That(window.LoadedSession, Is.Not.Null);
                Assert.That(window.CurrentReport.SessionId, Is.EqualTo("run-ok"));
                Assert.That(window.CurrentReport.ObservedRawResponses.Length, Is.GreaterThan(0));

                var faultGrid = (DataGrid)window.FindName("FaultCodesGrid");
                var sensorsGrid = (DataGrid)window.FindName("SensorsGrid");
                var rawGrid = (DataGrid)window.FindName("RawEvidenceGrid");
                var guidedHypothesesGrid = (DataGrid)window.FindName("GuidedHypothesesGrid");
                var guidedStatusText = (TextBlock)window.FindName("GuidedSaveStatusText");
                var guidedConclusionBox = (TextBox)window.FindName("GuidedConclusionBox");
                var saveGuidedButton = (Button)window.FindName("SaveGuidedInvestigationButton");
                var footer = (TextBlock)window.FindName("FooterStatusText");

                Assert.That(faultGrid.Items.Count, Is.GreaterThan(0));
                Assert.That(sensorsGrid.Items.Count, Is.GreaterThan(0));
                Assert.That(rawGrid.Items.Count, Is.GreaterThan(0));
                Assert.That(guidedHypothesesGrid.Items.Count, Is.GreaterThan(0));
                Assert.That(guidedStatusText.Text, Does.Contain("LOAD ERROR"));
                Assert.That(footer.Text, Does.Contain("WARNING"));

                // Attempt guided save against damaged guided JSON -> retained conclusion & untouched file.
                guidedConclusionBox.Text = "Preserve guided conclusion";
                saveGuidedButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0].Title, Does.Contain("Malformed"));
                Assert.That(guidedConclusionBox.Text, Is.EqualTo("Preserve guided conclusion"));

                Assert.That(await File.ReadAllBytesAsync(notesPath).ConfigureAwait(true), Is.EqualTo(badNotes));
                Assert.That(await File.ReadAllBytesAsync(historyPath).ConfigureAwait(true), Is.EqualTo(badHistory));
                Assert.That(await File.ReadAllBytesAsync(guidedPath).ConfigureAwait(true), Is.EqualTo(badGuided));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static MainWindow CreateHiddenTestWindow(
        LocalVehicleHistoryStore historyStore,
        LocalResearchNoteStore noteStore,
        LocalGuidedInvestigationStore guidedStore,
        List<(string Title, string Message)> capturedErrors) =>
        new(
            initialWorkspace: null,
            initialSessionId: null,
            loadDemoOnStartup: false,
            loadEnhancedDemoOnStartup: false,
            historyStore: historyStore,
            noteStore: noteStore,
            guidedStore: guidedStore)
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
            ErrorNotifier = (title, message) => capturedErrors.Add((title, message)),
        };

    private static void RunStaWpfTest(Func<Task> testBody)
    {
        EnsureWpfApplicationInitialized();
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var frame = new DispatcherFrame();
        Exception? captured = null;

        async Task ExecuteAsync()
        {
            try
            {
                await testBody().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                captured = ex;
            }
            finally
            {
                frame.Continue = false;
            }
        }

        try
        {
            _ = ExecuteAsync();
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static void EnsureWpfApplicationInitialized()
    {
        lock (WpfAppLock)
        {
            if (Application.Current is not null)
            {
                return;
            }

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;
            var appThread = new Thread(() =>
            {
                try
                {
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

                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    startupError = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "OVL-D5-WpfAppHost",
            };
            appThread.SetApartmentState(ApartmentState.STA);
            appThread.Start();
            ready.Wait();
            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }
        }
    }
}
