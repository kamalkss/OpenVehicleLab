using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Acquisition;

[TestFixture]
public sealed class PerEcuMonitorSb18Tests
{
    private static readonly object WpfHostLock = new();
    private static readonly string[] ExpectedDualEcuIds = ["7E8", "7E9"];
    private static Dispatcher? s_wpfDispatcher;

    [Test]
    public async Task StaWpfDecodes1000RpmAnd85CoolantAndPreservesZeroRpmDistinctFromFailures()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            long fakeTicks = 0L;
            var monitor = new AcquisitionMonitor
            {
                MonotonicTickProvider = () => Volatile.Read(ref fakeTicks),
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    "010C" => "7E8 04 41 0C 0F A0\r>", // 1000 rpm
                    "0105" => "7E8 03 41 05 7D\r>",    // 85 C
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand is "010C" or "0105";
                }

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem rpmRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                ElmMonitorChannelItem coolantRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "0105");

                Assert.That(rpmRow.LatestValueSummary, Does.Contain("1000 rpm"));
                Assert.That(coolantRow.LatestValueSummary, Does.Contain("85 degC"));
                Assert.That(monitor.AcqAppendRefText.Text, Does.Contain("Provisional"));
                Assert.That(monitor.InspectChannelEvidenceButton.IsEnabled, Is.False);
                Assert.That(monitor.AcqProvenanceText.Text, Does.Contain("SIMULATOR"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfZeroRpmRemainsValidDistinctFromTimeoutUnsupportedAndUnavailable()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            int rpmCalls = 0;
            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    switch (cmd)
                    {
                        case "ATZ": return "ATZ\rELM327 v2.3\r>";
                        case "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0": return "OK\r>";
                        case "ATDPN": return "A6\r>";
                        case "0100": return "7E8 06 41 00 98 3B A0 11 00\r>";
                        case "0120" or "0140" or "03" or "07" or "0A": return "NO DATA\r>";
                        case "010C":
                            rpmCalls++;
                            return rpmCalls == 1
                                ? "7E8 04 41 0C 00 00\r>" // Legitimate 0 rpm
                                : "?\r>";                 // Failed reply on cycle 2 -> must NOT become 0 rpm
                        case "0105":
                            throw new TimeoutException("Simulated adapter timeout on 0105");
                        default:
                            return "NO DATA\r>";
                    }
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand is "010C" or "0105";
                }

                // Cycle 1: 0 rpm valid on 010C, Timeout on 0105
                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem rpmRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                ElmMonitorChannelItem coolantRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "0105");

                Assert.That(rpmRow.LatestValueSummary, Does.Contain("0 rpm"));
                Assert.That(coolantRow.LatestValueSummary, Does.Contain("(timeout)"));
                Assert.That(coolantRow.LatestValueSummary, Does.Not.Contain("0 °C"));

                monitor.SimChannelsList.SelectedItem = coolantRow;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqQualityText.Text, Does.Contain("Timeout"));
                Assert.That(monitor.AcqTimingText.Text, Is.EqualTo("Timing: Unavailable"));

                // Cycle 2: failed reply on 010C must NOT overwrite with numeric 0 rpm
                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                rpmRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                Assert.That(rpmRow.LatestValueSummary, Does.Not.Contain("0 rpm"));
                Assert.That(rpmRow.LatestValueSummary, Does.Contain("invalid"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfTwoEcusAndSupportedVsUnsupportedConflictRemainSeparateRows()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    // 7E8 declares PID 0x0C supported; 7E9 declares PID 0x0C unsupported (00 00 00 00)
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r7E9 06 41 00 00 00 00 00 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    // Both 7E8 and 7E9 respond to 010C -> 7E9 is Conflict!
                    "010C" => "7E8 04 41 0C 0F A0\r7E9 04 41 0C 1F 40\r>",
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                // Immediately after discovery, 7E8 and 7E9 must already be separate rows for 010C
                ElmMonitorChannelItem[] preRows = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .Where(static c => c.Operation.WireCommand == "010C")
                    .ToArray();
                Assert.That(preRows.Length, Is.EqualTo(2));
                Assert.That(preRows.Select(static r => r.SourceEcu), Is.EquivalentTo(ExpectedDualEcuIds));

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "010C" && !ch.IsDynamicResponderEntry;
                }

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem[] postRows = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .Where(static c => c.Operation.WireCommand == "010C")
                    .ToArray();
                Assert.That(postRows.Length, Is.EqualTo(2));

                ElmMonitorChannelItem row7E8 = postRows.First(static r => r.SourceEcu == "7E8");
                ElmMonitorChannelItem row7E9 = postRows.First(static r => r.SourceEcu == "7E9");
                Assert.That(row7E8.LatestValueSummary, Does.Contain("1000 rpm"));
                Assert.That(row7E9.LatestValueSummary, Does.Contain("2000 rpm"));

                ParameterCapabilityView? capView = monitor.GetCapabilityView(0x01, 0x0C);
                Assert.That(capView, Is.Not.Null);
                Assert.That(capView!.HasConflict, Is.True);
                Assert.That(capView.ForResponder(new ResponderId("7E8"))?.State, Is.EqualTo(CapabilityEvidenceState.Observed));
                Assert.That(capView.ForResponder(new ResponderId("7E9"))?.State, Is.EqualTo(CapabilityEvidenceState.Conflict));

                monitor.SimChannelsList.SelectedItem = row7E9;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqQualityText.Text, Does.Contain("Conflict"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public void PartialWithAdapterErrorPreservesDecodedValueAndStatusLabel()
    {
        ElmApprovedOperation op = ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C");
        var tracker = new ChannelFreshnessTracker("sim-partial");
        var key = MeasurementChannelKey.FromOperation(op, "7E8", "sim-partial");
        var measurement = new DecodedDiagnosticMeasurement(
            "obd.engine_speed",
            DiagnosticEntityKind.EcuCalculatedMeasurement,
            "7E8",
            0x01,
            0x0C,
            FrameNumber: null,
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            "rpm",
            new FixedPointValue(1000, 0),
            "410C0FA0",
            "OVL-Test",
            "1.0",
            "1.0",
            FailureReason: null,
            DiagnosticQueryOutcome.PositiveResponse);

        var obs = new ElmAcquisitionObservation(
            op,
            DateTimeOffset.UtcNow,
            1000L,
            "7E8",
            measurement,
            [],
            ElmResponseStatus.PartialWithAdapterError,
            DiagnosticQueryOutcome.PositiveResponse,
            "7E8 04 41 0C 0F A0\rSEARCHING...",
            IsDurablyConfirmed: false);

        ChannelFreshnessSnapshot snap = tracker.RecordObservation(key, obs);
        Assert.That(snap.LatestAdapterStatus, Is.EqualTo(ElmResponseStatus.PartialWithAdapterError));
        Assert.That(snap.LatestValue, Is.Not.Null);
        Assert.That(snap.ValueDisplayText, Does.Contain("1000 rpm"));
        Assert.That(snap.ValueDisplayText, Does.Contain("PartialWithAdapterError"));
        Assert.That(snap.QualityDisplayText, Does.Contain("PartialWithAdapterError"));
    }

    [Test]
    public async Task StaWpfReplayV1RecordsShowsCommittedAppendRefAndUnavailableTimingAndDiscardsStaleCallbacks()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            string? recordedSessionId = null;

            // Producer monitor writes a real v1 SQLite session (ObdRawEnvelopeV1 records lack t2/t4 timing).
            var producer = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    "010C" => "7E8 04 41 0C 0F A0\r>",
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                producer.SetWorkspaceRoot(workspace);
                await producer.ConnectSimulatorAsync().ConfigureAwait(true);
                foreach (ElmMonitorChannelItem ch in producer.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "010C";
                }

                await producer.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(producer).ConfigureAwait(true);
                recordedSessionId = producer.CurrentStatus.SessionId;
            }
            finally
            {
                producer.Dispose();
            }

            Assert.That(recordedSessionId, Is.Not.Null.And.Not.Empty);

            var monitor = new AcquisitionMonitor();
            try
            {
                long navigatedAppend = -1;
                monitor.InspectChannelEvidence = (_, _, appendIdx) => navigatedAppend = appendIdx;

                await monitor.LoadReplaySessionAsync(workspace, recordedSessionId!).ConfigureAwait(true);

                ElmMonitorChannelItem rpmRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                monitor.SimChannelsList.SelectedItem = rpmRow;
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(monitor.AcqReading.Text, Does.Contain("1000 rpm"));
                Assert.That(monitor.AcqProvenanceText.Text, Does.Contain("REPLAY"));
                Assert.That(monitor.AcqTimingText.Text, Is.EqualTo("Timing: Unavailable"));
                Assert.That(monitor.AcqAppendRefText.Text, Does.Contain("Committed (append #"));
                Assert.That(monitor.InspectChannelEvidenceButton.IsEnabled, Is.True);

                monitor.InspectChannelEvidenceButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.That(navigatedAppend, Is.GreaterThan(0));

                // Switching to a fresh session clears prior labels, disables channel evidence button, and increments generation
                long genBeforeSwitch = monitor.UiSessionGeneration;
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                Assert.That(monitor.UiSessionGeneration, Is.GreaterThan(genBeforeSwitch));
                Assert.That(monitor.InspectChannelEvidenceButton.IsEnabled, Is.False);
                Assert.That(monitor.AcqAppendRefText.Text, Does.Contain("Provisional"));
                Assert.That(monitor.AcqProvenanceText.Text, Does.Not.Contain("REPLAY"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfLoadReplaySupersededBySessionSwitchCancelsCleanlyWithoutOverwritingNewSession()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var enteredOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blockingStore = new BlockingReplayStore(workspace, enteredOpen);

            var monitor = new AcquisitionMonitor
            {
                SessionStoreFactory = _ => blockingStore,
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    "010C" => "7E8 04 41 0C 0F A0\r>",
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                Task replayTask = monitor.LoadReplaySessionAsync(workspace, "superseded-session-1");
                await enteredOpen.Task.ConfigureAwait(true);

                // Switch to a new live synthetic session while replay is blocked opening snapshot
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                // Superseded replay task must finish cleanly (cancelled by session switch, no exception)
                await replayTask.ConfigureAwait(true);

                Assert.That(monitor.AcqProvenanceText.Text, Does.Not.Contain("REPLAY"));
                Assert.That(monitor.InspectChannelEvidenceButton.IsEnabled, Is.False);
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfUnsupportedOperationDisplaysUnsupportedDistinctFromZero()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    "0105" => "7E8 03 7F 01 12\r>", // NRC 0x12 sub-function not supported -> UnsupportedOperation
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "0105";
                }

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem coolantRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "0105");
                Assert.That(coolantRow.LatestValueSummary, Does.Contain("(unsupported)"));
                Assert.That(coolantRow.LatestValueSummary, Does.Not.Contain("0 degC"));

                monitor.SimChannelsList.SelectedItem = coolantRow;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqQualityText.Text, Does.Contain("Unsupported"));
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
    public async Task StaWpfUnknownResponderRemainsSeparateFromNamedEcuRows()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            int rpmCalls = 0;
            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    switch (cmd)
                    {
                        case "ATZ": return "ATZ\rELM327 v2.3\r>";
                        case "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0": return "OK\r>";
                        case "ATDPN": return "A6\r>";
                        case "0100": return "7E8 06 41 00 98 3B A0 11 00\r>";
                        case "0120" or "0140" or "03" or "07" or "0A": return "NO DATA\r>";
                        case "010C":
                            rpmCalls++;
                            return rpmCalls == 1
                                ? "7E8 04 41 0C 0F A0\r>" // Named ECU 7E8: 1000 rpm
                                : "41 0C 1F 40\r>";        // Headerless / unknown responder: 2000 rpm
                        default:
                            return "NO DATA\r>";
                    }
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "010C";
                }

                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem[] rpmRows = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .Where(static c => c.Operation.WireCommand == "010C")
                    .ToArray();

                Assert.That(rpmRows.Length, Is.EqualTo(2));
                ElmMonitorChannelItem namedRow = rpmRows.First(static r => r.SourceEcu == "7E8");
                ElmMonitorChannelItem unknownRow = rpmRows.First(static r => r.SourceEcu == MeasurementChannelKey.UnknownResponder);
                Assert.That(namedRow.LatestValueSummary, Does.Contain("1000 rpm"));
                Assert.That(unknownRow.LatestValueSummary, Does.Contain("2000 rpm"));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public void DesktopAssemblyConstructsZeroPhysicalSerialAdapterTypes()
    {
        Assembly desktopAsm = typeof(AcquisitionMonitor).Assembly;
        string[] forbiddenTypeFragments = ["SerialPort", "ElmSerialTransport", "PhysicalCan"];
        foreach (Type t in desktopAsm.GetTypes())
        {
            foreach (string fragment in forbiddenTypeFragments)
            {
                Assert.That(t.FullName, Does.Not.Contain(fragment), $"Forbidden physical type found: {t.FullName}");
            }
        }
    }

    private static async Task WaitForRecordingTaskAndDispatcherAsync(AcquisitionMonitor monitor)
    {
        if (monitor.ActiveRecordingTask is Task t)
        {
            await t.ConfigureAwait(true);
        }

        await Dispatcher.Yield(DispatcherPriority.Background);
    }

    private static string CreateTempWorkspace()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ovl-sb18-{Guid.NewGuid():N}");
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
        }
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
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ExceptionDispatchInfo.Capture(ex).SourceException);
            }
        });
        return tcs.Task;
    }

    private static Dispatcher EnsureWpfDispatcher()
    {
        lock (WpfHostLock)
        {
            if (Application.Current?.Dispatcher is Dispatcher existingAppDispatcher)
            {
                s_wpfDispatcher = existingAppDispatcher;
                return existingAppDispatcher;
            }

            if (s_wpfDispatcher is not null && !s_wpfDispatcher.HasShutdownStarted)
            {
                return s_wpfDispatcher;
            }

            var ready = new ManualResetEventSlim();
            Exception? startupError = null;
            Dispatcher? created = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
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
                Name = "SB18-WPF-Test-STA",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();

            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }

            s_wpfDispatcher = created!;
            return s_wpfDispatcher;
        }
    }

    private sealed class BlockingReplayStore(string workspaceRoot, TaskCompletionSource enteredOpen) : ISessionStore, ISessionReader
    {
        private readonly SqliteSessionStore _inner = new(workspaceRoot);

        public ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            _inner.CreateSessionAsync(request, cancellationToken);

        public async ValueTask<ICommittedEvidenceReader> OpenTerminalSnapshotAsync(
            string sessionId,
            int readBatchSize = 256,
            CancellationToken cancellationToken = default)
        {
            enteredOpen.TrySetResult();
            var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = cancellationToken.Register(() => never.TrySetCanceled(cancellationToken));
            await never.Task.ConfigureAwait(false);
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
