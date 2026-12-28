using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Diagnostics;

[TestFixture]
public sealed class FaultAttributionDesktopSb19Tests
{
    private static readonly object WpfAppLock = new();

    [Test]
    [Apartment(ApartmentState.STA)]
    public void SyntheticFaultAttributionSessionReopensWithExactAppendRefsAndBindsFreezeFrameStrictlyInDesktop()
    {
        RunStaWpfTest(async () =>
        {
            string workspace = Path.Combine(Path.GetTempPath(), "ovl-sb19-desktop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workspace);
            const string sessionId = "sb19-fault-attr-01";

            try
            {
                var store = new SqliteSessionStore(workspace);
                await using (var source = new SyntheticFaultAttributionSource(seed: 19UL))
                {
                    RecordingResult rec = await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, sessionId).ConfigureAwait(true);
                    Assert.That(rec.FinalizationConfirmed, Is.True);
                    Assert.That(rec.CommittedObservationCount, Is.EqualTo(12));
                }

                // Reopen SQLite session twice and compare exact source append references + digest.
                DiagnosticInvestigationReport replay1;
                await using (ICommittedEvidenceReader reader1 = await store.OpenTerminalSnapshotAsync(sessionId).ConfigureAwait(true))
                {
                    replay1 = await DiagnosticSessionReplay.InvestigateSessionAsync(reader1).ConfigureAwait(true);
                }

                DiagnosticInvestigationReport replay2;
                await using (ICommittedEvidenceReader reader2 = await store.OpenTerminalSnapshotAsync(sessionId).ConfigureAwait(true))
                {
                    replay2 = await DiagnosticSessionReplay.InvestigateSessionAsync(reader2).ConfigureAwait(true);
                }

                Assert.That(replay2.EvidenceDigest, Is.EqualTo(replay1.EvidenceDigest));
                Assert.That(replay1.ObservedRawResponses.All(r => r.ServiceId != 0x04), Is.True);
                Assert.That(replay1.ReportedDtcs, Has.Length.EqualTo(6));
                Assert.That(
                    replay1.ReportedDtcs.Select(d => (d.ReportingEcu, d.DisplayCode, d.StatusCategory, d.ServiceId, d.EvidenceReference?.AppendIndex)),
                    Is.EqualTo(new (string?, string, DtcStatusCategory, byte?, long?)[]
                    {
                        ("7E8", "P0301", DtcStatusCategory.Stored, (byte)0x03, 1L),
                        ("7E8", "P0301", DtcStatusCategory.Pending, (byte)0x07, 2L),
                        ("7E8", "P0301", DtcStatusCategory.Permanent, (byte)0x0A, 3L),
                        ("7E9", "P0301", DtcStatusCategory.Stored, (byte)0x03, 7L),
                        ("7E9", "P0700", DtcStatusCategory.Pending, (byte)0x07, 8L),
                        ("7E9", "P0700", DtcStatusCategory.Permanent, (byte)0x0A, 9L),
                    }));

                using var window = new MainWindow(
                    initialWorkspace: null,
                    initialSessionId: null,
                    loadDemoOnStartup: false,
                    loadEnhancedDemoOnStartup: false)
                {
                    ShowInTaskbar = false,
                    WindowState = WindowState.Minimized,
                };

                try
                {
                    window.Show();
                    await window.OpenWorkspaceAsync(workspace).ConfigureAwait(true);

                    var faultGrid = (DataGrid)window.FindName("FaultCodesGrid");
                    var detailBody = (TextBlock)window.FindName("DtcDetailBody");
                    var rows = ((IReadOnlyList<FaultCodeRow>)faultGrid.ItemsSource).ToList();

                    Assert.That(rows, Has.Count.EqualTo(6));

                    // ECU A (7E8) P0301 rows link strictly to Frame #0 (2 PIDs).
                    FaultCodeRow[] ecuARows = rows.Where(r => r.SourceEcu == "7E8" && r.DisplayCode == "P0301").ToArray();
                    Assert.That(ecuARows, Has.Length.EqualTo(3));
                    Assert.That(ecuARows.All(r => r.FreezeFrame is { SourceEcu: "7E8", FrameNumber: 0 }), Is.True);
                    Assert.That(ecuARows.All(r => r.FreezeFrameLabel == "Frame #0 (2 PID)"), Is.True);
                    Assert.That(ecuARows.Select(r => (r.StatusLabel, r.ServiceLabel, r.AppendIndexLabel)), Is.EqualTo(new[]
                    {
                        ("Stored", "0x03", "1"),
                        ("Pending", "0x07", "2"),
                        ("Permanent", "0x0A", "3"),
                    }));

                    // ECU B (7E9) P0301 has the same code but MUST show Unavailable freeze frame.
                    FaultCodeRow ecuBP301 = rows.Single(r => r.SourceEcu == "7E9" && r.DisplayCode == "P0301");
                    Assert.That(ecuBP301.FreezeFrame, Is.Null);
                    Assert.That(ecuBP301.FreezeFrameLabel, Is.EqualTo("Unavailable"));
                    Assert.That(ecuBP301.ServiceLabel, Is.EqualTo("0x03"));
                    Assert.That(ecuBP301.AppendIndexLabel, Is.EqualTo("7"));

                    // Selecting ECU B P0301 displays full attribution, unavailable freeze frame, incomplete evidence, and unconfirmed status.
                    faultGrid.SelectedItem = ecuBP301;
                    Assert.That(detailBody.Text, Does.Contain("Reporting ECU      : 7E9"));
                    Assert.That(detailBody.Text, Does.Contain("Namespace/Service  : SAE J2012 Standard / Service 0x03"));
                    Assert.That(detailBody.Text, Does.Contain("append_index=7"));
                    Assert.That(detailBody.Text, Does.Contain("Associated Freeze-Frame: Unavailable / Incomplete"));
                    Assert.That(detailBody.Text, Does.Contain("Incomplete / Malformed Freeze-Frame Evidence:"));
                    Assert.That(detailBody.Text, Does.Contain("Unconfirmed"));

                    // Selecting ECU A P0301 displays linked Freeze-Frame #0 with FreezeDTC append_index=4.
                    faultGrid.SelectedItem = ecuARows[0];
                    Assert.That(detailBody.Text, Does.Contain("Reporting ECU      : 7E8"));
                    Assert.That(detailBody.Text, Does.Contain("Associated Freeze-Frame #0 (ECU: 7E8, TriggeringDTC=P0301, FreezeDTC append_index=4)"));
                    Assert.That(detailBody.Text, Does.Contain("Unconfirmed"));
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                if (Directory.Exists(workspace))
                {
                    Directory.Delete(workspace, recursive: true);
                }
            }
        });
    }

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

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative),
            });
        }
    }
}
