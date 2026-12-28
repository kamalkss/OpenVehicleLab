#if OVL_CAR
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Desktop.Themes;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>Read my car on the Start page only opens the step-by-step page.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CarStartPageTests
{
    private string _directory = string.Empty;

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("ovl-carstart-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void ReadMyCarOpensTheStepsAndConnectsNothing() => RunStaWpfTest(async () =>
    {
        MainWindow window = NewWindow();
        window.Show();
        window.BeginAtStart(new UiPreferences(Path.Combine(_directory, "ui.json")), Path.Combine(_directory, "car-folder"));
        Assert.That(window.MonitorTab.Visibility, Is.EqualTo(Visibility.Collapsed));

        Press(window.StartPanel.ReadCarButton);
        window.UpdateLayout();

        Assert.Multiple(() =>
        {
            Assert.That(window.CurrentView, Is.EqualTo(ViewMode.Simple), "this page belongs to the Simple view");
            Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.MonitorTab));
            Assert.That(window.MonitorTab.Header, Is.EqualTo("Read my car"));
            Assert.That(window.CarView!.Wizard!.IsVisible, Is.True);
            Assert.That(window.CarView.SwitchButton.IsVisible, Is.False);
            Assert.That(window.MonitorModeBar.IsVisible, Is.False);
            Assert.That(window.ContextStrip.IsVisible, Is.True, "it must say that this is the live page");
            Assert.That(window.LinkStateText.Text, Is.EqualTo("OFFLINE"));
        });

        // The way back to a running reading stays in the menu.
        window.MainTabs.SelectedItem = window.StartTab;
        Assert.That(window.MonitorTab.Visibility, Is.EqualTo(Visibility.Visible));
        Press(window.ViewModeButton);
        window.MainTabs.SelectedItem = window.MonitorTab;
        window.UpdateLayout();
        Assert.That(window.MonitorTab.Header, Is.EqualTo("Monitor"));
        Assert.That(window.CarView!.SwitchButton.IsVisible, Is.True);
        await CloseAsync(window);
    });

    [Test]
    public void ARecordingThatOpensByItselfDoesNotTakeThePersonAwayFromStart() => RunStaWpfTest(async () =>
    {
        MainWindow window = NewWindow();
        window.Show();
        string work = Path.Combine(_directory, "work");
        LoadedDiagnosticSession demo = await DesktopSessionService.CreateAndOpenSyntheticDemoAsync(work, null, null);
        window.BeginAtStart(new UiPreferences(Path.Combine(_directory, "ui.json")), Path.Combine(_directory, "car-folder"));

        _ = await window.NewWizardHost().OpenRecording(work, demo.SessionId);

        Assert.That(window.LoadedSession!.SessionId, Is.EqualTo(demo.SessionId));
        Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.StartTab));
        await CloseAsync(window);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    });

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static async Task CloseAsync(MainWindow window)
    {
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private MainWindow NewWindow() => new(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_directory, "history.json")))
    {
        ShowInTaskbar = false,
        Left = -10000,
        MyCars = new Desktop.CarFiles.MyCarFolder(Path.Combine(_directory, "cars")),
    };
}
#endif
