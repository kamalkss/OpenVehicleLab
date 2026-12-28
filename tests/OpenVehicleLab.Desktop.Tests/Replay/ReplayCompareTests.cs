using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls.Charts;
using OpenVehicleLab.Desktop.Replay;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.Replay;

/// <summary>Pinning sensors and loading a scope capture in the replay page.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ReplayCompareTests
{
    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void UseDispatcher() => SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());

    [Test]
    public void PinningASensorDrawsBothAndClearingReturnsToOne()
    {
        DiagnosticInvestigationReport report = ReplayRecording.Report();
        DiagnosticSensorCatalogRow[] rows = ReplayRecording.Rows(report);
        ReplayMonitor replay = Replay(report, rows);
        var channels = (ListBox)replay.FindName("Channels");
        var chart = (TelemetryChartControl)replay.FindName("Chart");
        channels.SelectedItem = ReplayRecording.Row(rows, 0x0C);

        Click((Button)replay.FindName("PinButton"));
        Assert.That(chart.MultiProjection, Is.Null, "one sensor is the ordinary chart");
        channels.SelectedItem = ReplayRecording.Row(rows, 0x05);

        Assert.That(chart.MultiProjection!.Traces, Has.Length.EqualTo(2));
        ((Slider)replay.FindName("Seek")).Value = 2;
        Assert.That(chart.PlayheadTimeCoordinate, Is.EqualTo(2.0).Within(0.01));

        Click((Button)replay.FindName("ClearPinsButton"));
        Assert.That(chart.MultiProjection, Is.Null);
        Assert.That(chart.SingleProjection, Is.Not.Null);
    }

    [Test]
    public void ALoadedCaptureShowsAlignedSamplesAndTheLimitation()
    {
        DiagnosticInvestigationReport report = ReplayRecording.Report();
        ReplayMonitor replay = Replay(report, ReplayRecording.Rows(report));
        var panel = (ScopeOverlayPanel)replay.FindName("ScopePanel");
        string path = Path.Combine(Path.GetTempPath(), "ovl-scope-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(path, "Time (s),A (V)\n0,1\n0.5,2\n");
        try
        {
            panel.PickScopeFile = () => path;
            ((Expander)panel.FindName("Panel")).IsExpanded = true;

            Click((Button)panel.FindName("LoadButton"));

            Assert.That(((TextBlock)panel.FindName("LimitationText")).Text, Does.Contain("not hardware-clock locked"));
            Assert.That(((DataGrid)panel.FindName("SampleGrid")).Items.Count, Is.EqualTo(2));
            Click((Button)panel.FindName("ClearButton"));
            Assert.That(((DataGrid)panel.FindName("SampleGrid")).Items.Count, Is.EqualTo(0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static ReplayMonitor Replay(DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow[] rows)
    {
        var replay = new ReplayMonitor();
        replay.LoadReport(report, rows, 0);
        return replay;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
}
