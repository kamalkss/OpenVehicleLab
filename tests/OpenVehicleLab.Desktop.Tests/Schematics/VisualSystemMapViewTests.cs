using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Schematics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Schematics;
using OpenVehicleLab.Desktop.Tests.Baselines;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Schematics;

/// <summary>The visual map inside the real window. All recordings are invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class VisualSystemMapViewTests
{
    private string _root = string.Empty;

    [SetUp]
    public void CreateFolder() => _root = Directory.CreateTempSubdirectory("ovl-map-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_root, recursive: true);

    private static SyntheticRecording Car() => new SyntheticRecording()
        .Live(1, 0x05, 125).Live(2, 0x05, 126).Live(1, 0x42, 0x36, 0xB0).Raw(3, "7E8", 0x03, null, "43010115");

    [Test]
    public void WithoutARecordingTheLayoutIsShownAsNotReadAndStillLeadsToTheWiki() => RunStaWpfTest(() =>
    {
        using MainWindow window = NewWindow();
        window.MainTabs.SelectedItem = window.MapTab;
        window.UpdateLayout();
        VisualSystemMapView view = window.SystemMap;

        Assert.That(view.EmptyText.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(view.Model.Diagrams, Has.Length.EqualTo(4));
        Click(view.NodeButton("air.maf")!);
        Assert.That(view.TitleText.Text, Is.EqualTo("Air flow"));
        Assert.That(view.StatusText.Text, Is.EqualTo("Not read"));
        Assert.That(view.PlotButton.IsEnabled, Is.False);
        Click(view.WikiButton);
        Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.WikiTab));
        Assert.That(window.Wiki.Model.Article!.Title, Does.StartWith("Air flow"));
        window.Close();
        return Task.CompletedTask;
    });

    [Test]
    public void APartOfTheOpenRecordingShowsItsCodeAndCanBePlottedInReplay() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow();
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.MapTab;
        window.UpdateLayout();
        VisualSystemMapView view = window.SystemMap;
        Assert.That(view.EmptyText.Visibility, Is.EqualTo(Visibility.Collapsed));

        Click(view.SystemButton(SchematicSystemKind.CoolingAndThermostat));
        window.UpdateLayout();
        Click(view.NodeButton("cool.engine")!);
        Assert.That(view.StatusText.Text, Is.EqualTo("Fault / Finding"), "P0115 is about this sensor");
        Assert.That(view.DetailText.Text, Does.Contain("P0115"));
        Assert.That(view.SystemButton(SchematicSystemKind.CoolingAndThermostat).Content, Does.Contain("fault"));
        Assert.That(view.PlotButton.IsEnabled, Is.True);

        Click(view.PlotButton);
        window.UpdateLayout();
        Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.MonitorTab));
        Assert.That(string.Join(",", window.Monitor.Comparison.Pinned.Select(static p => p.SignalId)), Is.EqualTo("obd.coolant_temp"));
        window.Close();
    });

    private MainWindow NewWindow()
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_root, "history.json")))
        {
            Left = -10000,
            ShowInTaskbar = false,
            SessionOpenerOverride = (reference, _) => Task.FromResult(
                BaselineModelTests.Loaded(reference.SessionId, 1, Car(), origin: EvidenceOrigin.Synthetic) with { WorkspaceRoot = _root }),
        };
        window.Show();
        return window;
    }

    private static void Click(Button button)
    {
        Assert.That(button.IsEnabled, Is.True, $"{button.Name} {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
}
