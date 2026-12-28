using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Lifecycle;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Desktop.Tests.Lifecycle;

[TestFixture]
public sealed class WindowAndMonitorLifecycleTests
{
    private static readonly object AppLock = new();

    [TestCase(CarReaderTarget.BenchPretendCar, "--flow", "bench-car-", "DESK PRETEND CAR", true)]
    [TestCase(CarReaderTarget.Car, "--flow", "car-", "REAL CAR (unverified)", true, Category = "Slow")]
    [TestCase(CarReaderTarget.Car, null, "car-", "REAL CAR (unverified)", false, Category = "Slow")]
    [Apartment(ApartmentState.STA)]
    public void CarMonitorNamesItsSourceAndNeverHidesUnreadFaultCodes(
        CarReaderTarget target, string? flow, string sessionPrefix, string label, bool codesReadable)
    {
        RunStaWpfTest(async () =>
        {
            string[] arguments = flow is null ? ["--active", "--codes", "12"] : ["--active", flow, "--codes", "12"];
            using PretendCarBench bench = new PretendCarBench(arguments)
                .Grant(target == CarReaderTarget.Car ? OpenScope.G3CarRead : OpenScope.BenchPretendCar);
            var monitor = new AcquisitionMonitor(
                ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, target),
                () => CarReaderTransport.Open(bench.Config, target, bench.Endpoint, TimeSpan.FromMinutes(30)));
            var window = new Window { Content = monitor, ShowInTaskbar = false, Left = -10000, Width = 900, Height = 600 };
            try
            {
                monitor.SetWorkspaceRoot(bench.Workspace);
                window.Show();
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                Assert.That(monitor.IsConnected, Is.True, monitor.AcqQualityText.Text);

                await monitor.StartRecordingAsync(maxCycles: 2).ConfigureAwait(true);
                await monitor.ActiveRecordingTask!.ConfigureAwait(true);
                await Dispatcher.Yield(DispatcherPriority.Background);

                string sessionId = monitor.CurrentStatus.SessionId!;
                Assert.That(sessionId, Does.StartWith(sessionPrefix));
                Assert.That(monitor.CurrentStatus.SourceBannerText, Does.StartWith(label.Split(' ')[0]));
                Assert.That(monitor.AcqProvenanceText.Text, Does.Contain(label));
                foreach (System.Windows.Controls.TextBlock text in new[]
                         { monitor.ChannelsTitle, monitor.AcqChannelName, monitor.AcqQualityText, monitor.AcqProvenanceText, monitor.AcqChartTitle })
                {
                    Assert.That(text.Text, Does.Not.Contain("simulat").IgnoreCase.And.Not.Contain("synthetic").IgnoreCase);
                }

                LoadedDiagnosticSession loaded = await DesktopSessionService.OpenSessionReadOnlyAsync(bench.Workspace, sessionId, null, null).ConfigureAwait(true);
                if (codesReadable)
                {
                    Assert.That(monitor.AcqDtcSummaryText.Text, Does.Contain("(12)").And.Contain("P0301").And.Not.Contain("Could not read"));
                    Assert.That(loaded.Report.ReportedDtcs.Select(static d => d.DisplayCode), Does.Contain("P0301").And.Contain("P030C"));
                }
                else
                {
                    Assert.That(monitor.AcqDtcSummaryText.Text, Does.Contain("Could not read: stored").And.Not.Contain("none"));
                }

                await monitor.DisconnectSimulatorAsync().ConfigureAwait(true);
                Assert.That(monitor.IsConnected, Is.False);
            }
            finally
            {
                await monitor.ShutdownAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ClosingMainWindowDuringActiveRecordingCancelsDrainsFinalizesAndClosesWithoutDeadlock()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var firstPollEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pollGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var window = new MainWindow
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };
            window.Closed += (_, _) => closedTcs.TrySetResult();

            try
            {
                window.SimulatorMonitor.SetWorkspaceRoot(workspace);
                window.SimulatorMonitor.TransportFactory = () => new ControlledElmTransport(
                    onPollAsync: (_, ct) =>
                    {
                        firstPollEntered.TrySetResult();
                        return WaitForGateOrCancelAsync(pollGate, ct);
                    });

                window.Show();
                await window.SimulatorMonitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await window.SimulatorMonitor.StartRecordingAsync(maxCycles: 10, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await firstPollEntered.Task.ConfigureAwait(true);

                Assert.That(window.SimulatorMonitor.IsRecording, Is.True);

                // Close() completes asynchronously via non-blocking bounded drain or finishes synchronously if already cancelled.
                window.Close();

                // Dispatcher remains responsive while shutdown cancels, drains, and finalizes SQLite.
                await Dispatcher.Yield(DispatcherPriority.Background);
                await closedTcs.Task.ConfigureAwait(true);

                AcquisitionShutdownOutcome? outcome = window.LastShutdownOutcome;
                Assert.That(outcome, Is.Not.Null);
                Assert.That(
                    outcome!.StateAtShutdownStart,
                    Is.AnyOf(
                        AcquisitionLifecycleState.Starting,
                        AcquisitionLifecycleState.Recording,
                        AcquisitionLifecycleState.Stopping));
                Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
                Assert.That(outcome.CompletedWithinBudget, Is.True);
                Assert.That(outcome.FinalizationConfirmed, Is.True);
                Assert.That(outcome.RequiresRecoveryInspection, Is.False);
                Assert.That(outcome.SessionId, Is.Not.Null.And.Not.Empty);

                var store = new SqliteSessionStore(workspace);
                await using ICommittedEvidenceReader reader = await store
                    .OpenTerminalSnapshotAsync(outcome.SessionId!)
                    .ConfigureAwait(true);
                Assert.That(reader.Header.RuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
            }
            finally
            {
                pollGate.TrySetCanceled();
                window.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void TabSwitchUnloadAndReloadDuringRecordingKeepsRecordingRunningAndResyncsCompletedState()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var firstPollEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRemainingPolls = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int rpmPollIndex = 0;

            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ControlledElmTransport(
                    onPollAsync: async (cmd, ct) =>
                    {
                        if (cmd == "010C")
                        {
                            int idx = Interlocked.Increment(ref rpmPollIndex);
                            if (idx == 1)
                            {
                                firstPollEntered.TrySetResult();
                                return "010C\r7E8 04 41 0C 0F A0\r>";
                            }

                            await releaseRemainingPolls.Task.WaitAsync(ct).ConfigureAwait(false);
                            return "010C\r7E8 04 41 0C 17 70\r>";
                        }

                        return "NO DATA\r>";
                    }),
            };

            var tabControl = new TabControl();
            var monitorTab = new TabItem { Header = "Sim", Content = monitor };
            var otherTab = new TabItem { Header = "Other", Content = new TextBlock { Text = "Other tab" } };
            tabControl.Items.Add(monitorTab);
            tabControl.Items.Add(otherTab);

            var hostWindow = new Window
            {
                Content = tabControl,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                hostWindow.Show();
                await Dispatcher.Yield(DispatcherPriority.Loaded);

                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await firstPollEntered.Task.ConfigureAwait(true);

                // Switch tab away -> fires Unloaded on AcquisitionMonitor; must NOT cancel or stop recording!
                tabControl.SelectedItem = otherTab;
                await Dispatcher.Yield(DispatcherPriority.Loaded);

                Assert.That(monitor.LifecycleController.IsUiAttached, Is.False);
                Assert.That(monitor.IsRecording, Is.True);
                Assert.That(monitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Recording));

                // Let the recording run to completion and finalize while detached.
                releaseRemainingPolls.TrySetResult();
                if (monitor.ActiveRecordingTask is not null)
                {
                    await monitor.ActiveRecordingTask.ConfigureAwait(true);
                }

                Assert.That(monitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Completed));
                Assert.That(monitor.LifecycleController.IsUiAttached, Is.False);

                // Switch back to monitor tab -> fires Loaded and resyncs full completed state & truthfulness banners.
                tabControl.SelectedItem = monitorTab;
                await Dispatcher.Yield(DispatcherPriority.Loaded);

                Assert.That(monitor.LifecycleController.IsUiAttached, Is.True);
                Assert.That(monitor.CurrentStatus.IsTerminal, Is.True);
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
                Assert.That(monitor.AcqFinalizationText.Text, Does.Contain("Confirmed Complete"));
                Assert.That(monitor.AcqPersistenceText.Text, Does.Contain("Session confirmed complete"));
                Assert.That(monitor.AcqReading.Text, Does.StartWith("STALE:"));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.True);
                Assert.That(monitor.InspectCapturedEvidenceButton.IsEnabled, Is.True);
                Assert.That(monitor.ViewCapturedFaultsButton.IsEnabled, Is.True);
            }
            finally
            {
                releaseRemainingPolls.TrySetResult();
                hostWindow.Close();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void TabSwitchUnloadAndReloadMidRecordingResumesLiveUpdatesAndTimer()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var firstPollEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondPollObservedWhileDetached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowThirdPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int rpmPollIndex = 0;

            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ControlledElmTransport(
                    onPollAsync: async (cmd, ct) =>
                    {
                        if (cmd == "010C")
                        {
                            int idx = Interlocked.Increment(ref rpmPollIndex);
                            if (idx == 1)
                            {
                                firstPollEntered.TrySetResult();
                                return "010C\r7E8 04 41 0C 0B B8\r>";
                            }

                            if (idx == 2)
                            {
                                secondPollObservedWhileDetached.TrySetResult();
                                return "010C\r7E8 04 41 0C 13 88\r>";
                            }

                            await allowThirdPoll.Task.WaitAsync(ct).ConfigureAwait(false);
                            return "010C\r7E8 04 41 0C 1B 58\r>";
                        }

                        return "NO DATA\r>";
                    }),
            };

            var tabControl = new TabControl();
            var monitorTab = new TabItem { Header = "Sim", Content = monitor };
            var otherTab = new TabItem { Header = "Other", Content = new TextBlock { Text = "Other tab" } };
            tabControl.Items.Add(monitorTab);
            tabControl.Items.Add(otherTab);

            var hostWindow = new Window
            {
                Content = tabControl,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                hostWindow.Show();
                await Dispatcher.Yield(DispatcherPriority.Loaded);

                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitor.StartRecordingAsync(maxCycles: 3, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await firstPollEntered.Task.ConfigureAwait(true);

                // Detach mid-recording
                tabControl.SelectedItem = otherTab;
                await Dispatcher.Yield(DispatcherPriority.Loaded);
                Assert.That(monitor.LifecycleController.IsUiAttached, Is.False);

                // Second poll happens while detached
                await secondPollObservedWhileDetached.Task.ConfigureAwait(true);

                // Re-attach while still recording (waiting on allowThirdPoll)
                tabControl.SelectedItem = monitorTab;
                await Dispatcher.Yield(DispatcherPriority.Loaded);

                Assert.That(monitor.LifecycleController.IsUiAttached, Is.True);
                Assert.That(monitor.IsRecording, Is.True);
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.PreviewOnlyPending));
                Assert.That(monitor.CurrentStatus.LivePreviewObservationCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(monitor.AcqReading.Text, Does.Not.StartWith("STALE:"));

                allowThirdPoll.TrySetResult();
                if (monitor.ActiveRecordingTask is not null)
                {
                    await monitor.ActiveRecordingTask.ConfigureAwait(true);
                }

                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
                Assert.That(monitor.AcqReading.Text, Does.StartWith("STALE:"));
            }
            finally
            {
                allowThirdPoll.TrySetResult();
                hostWindow.Close();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ClosingMainWindowDuringConnectingCancelsConnectAndClosesCleanly()
    {
        RunStaWpfTest(async () =>
        {
            var connectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var window = new MainWindow
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };
            window.Closed += (_, _) => closedTcs.TrySetResult();

            try
            {
                window.SimulatorMonitor.TransportFactory = () => new BlockingConnectTransport(connectEntered);
                window.Show();

                Task connectTask = window.SimulatorMonitor.ConnectSimulatorAsync();
                await connectEntered.Task.ConfigureAwait(true);

                Assert.That(window.SimulatorMonitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Connecting));

                window.Close();
                await closedTcs.Task.ConfigureAwait(true);
                await connectTask.ConfigureAwait(true);

                AcquisitionShutdownOutcome? outcome = window.LastShutdownOutcome;
                Assert.That(outcome, Is.Not.Null);
                Assert.That(outcome!.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Connecting));
                Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
                Assert.That(outcome.CompletedWithinBudget, Is.True);
                Assert.That(outcome.RequiresRecoveryInspection, Is.False);
            }
            finally
            {
                window.Dispose();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ClosingMainWindowDuringStartingCancelsStartupAndClosesCleanly()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var createEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var window = new MainWindow
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };
            window.Closed += (_, _) => closedTcs.TrySetResult();

            try
            {
                window.SimulatorMonitor.SetWorkspaceRoot(workspace);
                window.SimulatorMonitor.SessionStoreFactory = _ => new BlockingCreateSessionStore(createEntered);
                window.Show();

                await window.SimulatorMonitor.ConnectSimulatorAsync().ConfigureAwait(true);
                Task startTask = window.SimulatorMonitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero);
                await createEntered.Task.ConfigureAwait(true);

                window.Close();
                await closedTcs.Task.ConfigureAwait(true);
                await startTask.ConfigureAwait(true);

                AcquisitionShutdownOutcome? outcome = window.LastShutdownOutcome;
                Assert.That(outcome, Is.Not.Null);
                Assert.That(outcome!.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
                Assert.That(outcome.CompletedWithinBudget, Is.True);
                Assert.That(outcome.RequiresRecoveryInspection, Is.False);
            }
            finally
            {
                window.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ClosingMainWindowOnShutdownTimeoutSurfacesRecoveryWarningAndIgnoresLateCallbacks()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var stuckEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stuckRelease = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var closedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var window = new MainWindow
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
                AcquisitionShutdownTimeout = TimeSpan.FromMilliseconds(40),
            };
            window.Closed += (_, _) => closedTcs.TrySetResult();

            try
            {
                window.SimulatorMonitor.SetWorkspaceRoot(workspace);
                window.SimulatorMonitor.TransportFactory = () => new ControlledElmTransport(
                    onPollAsync: async (_, _) =>
                    {
                        stuckEntered.TrySetResult();
                        return await stuckRelease.Task.ConfigureAwait(false);
                    });

                window.Show();
                await window.SimulatorMonitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await window.SimulatorMonitor.StartRecordingAsync(maxCycles: 5, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await stuckEntered.Task.ConfigureAwait(true);

                window.Close();
                await closedTcs.Task.ConfigureAwait(true);

                AcquisitionShutdownOutcome? outcome = window.LastShutdownOutcome;
                Assert.That(outcome, Is.Not.Null);
                Assert.That(outcome!.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
                Assert.That(outcome.CompletedWithinBudget, Is.False);
                Assert.That(outcome.FinalizationConfirmed, Is.False);
                Assert.That(outcome.RequiresRecoveryInspection, Is.True);
                Assert.That(window.ShutdownWarning, Does.Contain("recovery inspection"));
                Assert.That(window.FooterStatusText.Text, Does.Contain("recovery inspection"));

                // Release non-cooperative transport late after window close/dispose and verify no crash/late UI mutation.
                string statusBeforeLateRelease = window.SimulatorMonitor.AcqFinalizationText.Text;
                stuckRelease.TrySetResult("010C\r7E8 04 41 0C 0F A0\r>");
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(window.SimulatorMonitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
                Assert.That(window.SimulatorMonitor.AcqFinalizationText.Text, Is.EqualTo(statusBeforeLateRelease));
            }
            finally
            {
                stuckRelease.TrySetCanceled();
                window.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void UsingMainWindowDisposeIsSynchronousSafe()
    {
        RunStaWpfTest(() =>
        {
            using var window = new MainWindow();
            Assert.That(window.SimulatorMonitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Idle));
            window.Dispose();
            Assert.That(window.SimulatorMonitor.LifecycleState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
            return Task.CompletedTask;
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void MainWindowTabSwitchingDuringActiveRecordingAllowsSwitchingAndKeepsRecordingActive()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            var firstPollEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pollGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var window = new MainWindow
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
            };

            try
            {
                window.SimulatorMonitor.SetWorkspaceRoot(workspace);
                window.SimulatorMonitor.TransportFactory = () => new ControlledElmTransport(
                    onPollAsync: (_, ct) =>
                    {
                        firstPollEntered.TrySetResult();
                        return WaitForGateOrCancelAsync(pollGate, ct);
                    });

                window.Show();
                await window.SimulatorMonitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await window.SimulatorMonitor.StartRecordingAsync(maxCycles: 5, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await firstPollEntered.Task.ConfigureAwait(true);

                var tabs = (TabControl)window.FindName("MainTabs");
                var monitorTab = window.FindName("MonitorTab");
                var evidenceTab = window.FindName("EvidenceTab");
                var footer = (TextBlock)window.FindName("FooterStatusText");

                tabs.SelectedItem = evidenceTab;
                window.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(tabs.SelectedItem, Is.SameAs(evidenceTab));
                Assert.That(window.SimulatorMonitor.IsRecording, Is.True);
                Assert.That(footer.Text, Does.Contain("Background recording remains active"));

                tabs.SelectedItem = monitorTab;
                window.UpdateLayout();
                Assert.That(tabs.SelectedItem, Is.SameAs(monitorTab));
                Assert.That(window.SimulatorMonitor.IsRecording, Is.True);

                pollGate.TrySetResult("010C\r7E8 04 41 0C 0F A0\r>");
                await window.SimulatorMonitor.StopRecordingAsync().ConfigureAwait(true);
                Assert.That(window.SimulatorMonitor.IsRecording, Is.False);
            }
            finally
            {
                pollGate.TrySetCanceled();
                window.Close();
                window.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    private static readonly string[] SingleCompareSignalList = ["obd.rpm"];

    [Test]
    [Apartment(ApartmentState.STA)]
    public void ClosingWindowDuringPendingComparisonCancelsWithoutPostCloseErrorNotification()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = CreateTempWorkspace();
            Directory.CreateDirectory(WorkspacePaths.GetSessionDirectory(workspace, "s1"));
            await File.WriteAllBytesAsync(WorkspacePaths.GetDatabasePath(workspace, "s1"), []).ConfigureAwait(true);
            Directory.CreateDirectory(WorkspacePaths.GetSessionDirectory(workspace, "s2"));
            await File.WriteAllBytesAsync(WorkspacePaths.GetDatabasePath(workspace, "s2"), []).ConfigureAwait(true);

            var openerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var openerRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allErrors = new List<string>();
            var postCloseErrors = new List<string>();
            bool closed = false;

            var window = new MainWindow(
                initialWorkspace: null,
                initialSessionId: null,
                loadDemoOnStartup: false,
                loadEnhancedDemoOnStartup: false,
                historyStore: new LocalVehicleHistoryStore(Path.Combine(workspace, "history.json")),
                noteStore: new LocalResearchNoteStore(Path.Combine(workspace, "notes.json")),
                guidedStore: new LocalGuidedInvestigationStore(Path.Combine(workspace, "guided.json")))
            {
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Width = 800,
                Height = 600,
                ErrorNotifier = (title, msg) =>
                {
                    allErrors.Add($"{title}: {msg}");
                    if (closed)
                    {
                        postCloseErrors.Add($"{title}: {msg}");
                    }
                },
            };
            window.Closed += (_, _) => closed = true;

            try
            {
                window.Show();
                window.SessionOpenerOverride = async (req, ct) =>
                {
                    openerEntered.TrySetResult();
                    using CancellationTokenRegistration reg = ct.Register(() => openerRelease.TrySetCanceled(ct));
                    await openerRelease.Task.ConfigureAwait(false);
                    throw new IOException("Delayed failure after close");
                };

                var compareA = (ComboBox)window.FindName("CompareSessionASelector");
                var compareB = (ComboBox)window.FindName("CompareSessionBSelector");
                var signalSel = (ComboBox)window.FindName("CompareSessionsSignalSelector");
                var refA = new OpenVehicleLab.Desktop.Sessions.SessionReference(workspace, "s1");
                var refB = new OpenVehicleLab.Desktop.Sessions.SessionReference(workspace, "s2");
                compareA.ItemsSource = new[] { refA, refB };
                compareB.ItemsSource = new[] { refA, refB };
                compareA.SelectedItem = refA;
                compareB.SelectedItem = refB;
                signalSel.ItemsSource = SingleCompareSignalList;
                signalSel.SelectedItem = "obd.rpm";

                Task cmpTask = window.RunSessionCompareAsync();
                await openerEntered.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);

                window.Close();
                await Dispatcher.Yield(DispatcherPriority.Background);
                await cmpTask.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);

                Assert.That(closed, Is.True);
                Assert.That(postCloseErrors, Is.Empty);
                Assert.That(allErrors, Is.Empty);
            }
            finally
            {
                openerRelease.TrySetCanceled();
                window.Dispose();
                CleanupDirectory(workspace);
            }
        });
    }

    internal static void RunStaWpfTest(Func<Task> testBody)
    {
        EnsureWpfApplicationInitialized();
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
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

        _ = ExecuteAsync();
        Dispatcher.PushFrame(frame);

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static void EnsureWpfApplicationInitialized()
    {
        lock (AppLock)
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
                Name = "OVL-D3-WpfAppHost",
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

    private static async Task<string> WaitForGateOrCancelAsync(
        TaskCompletionSource<string> gate,
        CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration reg = cancellationToken.Register(
            static s => ((TaskCompletionSource<string>)s!).TrySetCanceled(),
            gate);
        return await gate.Task.ConfigureAwait(false);
    }

    private static string CreateTempWorkspace()
    {
        string path = Path.Combine(Path.GetTempPath(), "ovl-d3-ui-tests", Guid.NewGuid().ToString("N"));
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

    private sealed class ControlledElmTransport(
        Func<string, CancellationToken, Task<string>> onPollAsync) : IElmTextTransport
    {
        private string _lastReply = "OK\r>";

        public async ValueTask WriteCommandAsync(string command, CancellationToken cancellationToken)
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
                _lastReply = await onPollAsync(trimmed, cancellationToken).ConfigureAwait(false);
            }
        }

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            string? reply = _lastReply;
            _lastReply = string.Empty;
            return ValueTask.FromResult<string?>(string.IsNullOrEmpty(reply) ? null : reply);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BlockingConnectTransport(TaskCompletionSource connectEntered) : IElmTextTransport
    {
        public async ValueTask WriteCommandAsync(string command, CancellationToken cancellationToken)
        {
            connectEntered.TrySetResult();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cancellationToken.Register(
                static s => ((TaskCompletionSource)s!).TrySetCanceled(),
                tcs);
            await tcs.Task.ConfigureAwait(false);
        }

        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BlockingCreateSessionStore(TaskCompletionSource createEntered) : ISessionStore
    {
        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            createEntered.TrySetResult();
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cancellationToken.Register(
                static s => ((TaskCompletionSource)s!).TrySetCanceled(),
                tcs);
            await tcs.Task.ConfigureAwait(false);
            throw new InvalidOperationException("Unreachable");
        }
    }
}
