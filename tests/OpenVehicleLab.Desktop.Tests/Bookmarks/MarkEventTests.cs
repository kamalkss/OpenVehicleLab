using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Bookmarks;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class MarkEventTests
{
    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void UseDispatcher() => SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

    [Test]
    public void SpaceStaysWithTheControlThatUsesIt()
    {
        object[] owners = [new Button(), new CheckBox(), new TextBox(), new PasswordBox(), new ComboBox(), new ListBoxItem(), new Slider(), new ToggleButton()];

        Assert.Multiple(() =>
        {
            Assert.That(owners, Has.All.Matches<object>(MarkKey.BelongsTo));
            Assert.That(MarkKey.BelongsTo(new TextBlock()), Is.False);
            Assert.That(MarkKey.BelongsTo(new UserControl()), Is.False);
        });
    }

    [Test]
    public void AMomentCanBeMarkedOnlyWhileRecordingAndIsSaved()
    {
        using var monitor = new AcquisitionMonitor();
        var button = (Button)monitor.FindName("MarkEventButton");
        Assert.That(button.IsEnabled, Is.False);
        Assert.That(monitor.MarkEvent(), Is.False);

        Pump(async () =>
        {
            await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
            await monitor.StartRecordingAsync(maxCycles: 25, pollInterval: TimeSpan.FromMilliseconds(100)).ConfigureAwait(true);
            Assert.That(button.IsEnabled, Is.True);
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (!monitor.MarkEvent() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20).ConfigureAwait(true);
            }

            await Task.Delay(200).ConfigureAwait(true);
            await monitor.StopRecordingAsync().ConfigureAwait(true);
            await (monitor.ActiveRecordingTask ?? Task.CompletedTask).ConfigureAwait(true);
        });

        Assert.That(button.IsEnabled, Is.False);
        DiagnosticInvestigationReport report = Task.Run(async () =>
        {
            var store = new SqliteSessionStore(monitor.LastWorkspaceRoot!);
            await using var reader = await store.OpenTerminalSnapshotAsync(monitor.LastSessionId!);
            return await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }).GetAwaiter().GetResult();
        Assert.That(report.Bookmarks.Count(static b => b.Kind == EventBookmarkKind.ManualMark), Is.EqualTo(1));
        AssertReplayJumpsToAMark(report);
    }

    private static void AssertReplayJumpsToAMark(DiagnosticInvestigationReport report)
    {
        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(report)];
        var replay = new ReplayMonitor();
        replay.LoadReport(report, rows, 0);
        var channel = (DiagnosticSensorCatalogRow)((ListBox)replay.FindName("Channels")).SelectedItem;
        DiagnosticSensorHistoryItem[] history = [.. DiagnosticSensorCatalogBuilder.BuildHistory(report, channel).Where(static h => h.TimestampTicks.HasValue).OrderBy(static h => h.AppendIndex)];
        DiagnosticSensorHistoryItem target = history[^2];
        var mark = new SessionEventBookmark(1, target.ClockSegmentId!.Value, target.TimestampTicks!.Value, target.TimestampTicks.Value / 1e6,
            EventBookmarkKind.ManualMark, "Marked by hand", "here");
        replay.LoadReport(report with { Bookmarks = [mark] }, rows, 0);

        var list = (ComboBox)replay.FindName("Bookmarks");
        Assert.That(list.Items.Count, Is.EqualTo(1));
        Assert.That(list.Items[0]!.ToString(), Does.Contain("Marked by hand").And.Contain("here"));
        list.SelectedIndex = 0;

        Assert.That((int)((Slider)replay.FindName("Seek")).Value, Is.EqualTo(history.Length - 2));
        var chart = (Desktop.Controls.Charts.TelemetryChartControl)replay.FindName("Chart");
        Assert.That(chart.Markers.Select(static m => m.Time), Is.EqualTo(new[] { mark.Seconds!.Value }).AsCollection);
        Assert.That(list.SelectedIndex, Is.EqualTo(-1), "the same mark can be chosen again");
    }

    [Test]
    public void SpaceStaysWithAControlWhenItStartsOnSomethingInsideIt()
    {
        var caption = new TextBlock { Text = "Disconnect" };
        _ = new Button { Content = caption };
        var run = new System.Windows.Documents.Run("here");
        _ = new CheckBox { Content = new TextBlock(run) };
        var inside = new Border();
        _ = new ListBox { Items = { new ListBoxItem { Content = inside } } };
        var free = new TextBlock();
        _ = new StackPanel { Children = { free } };

        Assert.That(MarkKey.BelongsTo(caption), Is.True);
        Assert.That(MarkKey.BelongsTo(run), Is.True);
        Assert.That(MarkKey.BelongsTo(inside), Is.True);
        Assert.That(MarkKey.BelongsTo(new ListBox()), Is.True);
        Assert.That(MarkKey.BelongsTo(new MenuItem()), Is.True);
        Assert.That(MarkKey.BelongsTo(new TreeViewItem()), Is.True);
        Assert.That(MarkKey.BelongsTo(free), Is.False);
    }

    private static void Pump(Func<Task> work)
    {
        var frame = new DispatcherFrame();
        Task task = work();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }
}
