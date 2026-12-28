using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.CarFiles;
using OpenVehicleLab.Desktop.CheckUp;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.CheckUp;

/// <summary>The Check-up page follows the open recording and leads to the technical pages.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CheckUpWindowTests
{
    private readonly List<string> _errors = [];
    private string _directory = string.Empty;

    private string Workspace => Path.Combine(_directory, "work");

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _errors.Clear();
        _directory = Directory.CreateTempSubdirectory("ovl-checkup-").FullName;
        Directory.CreateDirectory(Workspace);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task ThePageShowsWhatTheReportOfTheSameRecordingShows()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Assert.That(Words(window), Has.Some.Contains("No recording is open"));

        Open(window, "one");
        var store = new SqliteSessionStore(Workspace);
        CheckUpPage expected = CheckUpBuilder.Build(await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync("one", cancellationToken: token)));

        string[] words = Words(window);
        Assert.Multiple(() =>
        {
            Assert.That(words, Is.SupersetOf(expected.Sections.Select(static s => s.Title)));
            Assert.That(words, Is.SupersetOf(expected.Sections.SelectMany(static s => s.Items).Select(static i => i.Title)));
            Assert.That(words, Is.SupersetOf(expected.Sections.SelectMany(static s => s.Items).SelectMany(static i => i.LookAtNext)));
            Assert.That(words, Has.None.Contains("No recording is open"));
            Assert.That(words, Has.Some.Contains(expected.Source), "invented data must say so");
        });
        window.Close();
        Assert.That(_errors, Is.Empty);
    }

    [Test]
    public async Task ShowDetailsOpensTheRightPlace()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        var tabs = (TabControl)window.FindName("MainTabs");

        Details(window, "P0118");
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("FaultTab")));
        Assert.That(((FaultCodeRow)((DataGrid)window.FindName("FaultCodesGrid")).SelectedItem).DisplayCode, Is.EqualTo("P0118"));

        Details(window, "Voltage at the engine computer");
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("SensorTab")));
        Assert.That(((DiagnosticSensorCatalogRow)((DataGrid)window.FindName("SensorsGrid")).SelectedItem).SignalId, Is.EqualTo("obd.control_module_voltage"));

        Details(window, "Sensor value at the end of its scale");
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("FaultTab")));
        Assert.That(((TabItem)((TabControl)window.FindName("FaultFindingTabs")).SelectedItem).Header, Is.EqualTo("Production rules"));
        window.Close();
    }

    [Test]
    public async Task ACodeTypedByHandAndTheNextRecordingChangeThePage()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");

        ((TextBox)window.FindName("ManualDtcInput")).Text = "P0171";
        Click((Button)window.FindName("AddManualDtcButton"));
        Pump(window, () => Words(window).Any(static w => w.StartsWith("P0171", StringComparison.Ordinal)));

        Assert.That(Words(window), Has.Some.Contains("Typed in by you, not reported by the car"));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public async Task ItOpensAfterAReadingButNotOverAPageYouChose()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        var tabs = (TabControl)window.FindName("MainTabs");
        Assert.That(window.CheckUpPanel.BackButton.Visibility, Is.EqualTo(Visibility.Collapsed));

        tabs.SelectedItem = window.FindName("SensorTab");
        window.OpenCheckUpAfterReading();
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("SensorTab")));

        tabs.SelectedItem = window.FindName("MonitorTab");
        window.OpenCheckUpAfterReading();
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("CheckUpTab")));
        Click(window.CheckUpPanel.BackButton);
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("MonitorTab")));

        await Record("two", "car-honda-crv-2015");
        Open(window, "two");
        Assert.That(window.CheckUpPanel.BackButton.Visibility, Is.EqualTo(Visibility.Collapsed), "this one was not just read");
        window.Close();
    }

    [Test]
    public async Task EverythingWorksWithTheKeyboardAndHasItsOwnName()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        Show(window);

        Control[] controls = [.. All<Control>(window.CheckUpPanel).Where(static c => c is Button or Expander)];
        string[] names = [.. controls.Select(AutomationProperties.GetName)];

        Assert.Multiple(() =>
        {
            Assert.That(controls.OfType<Button>().Where(static b => !b.Focusable || !b.IsTabStop), Is.Empty);
            Assert.That(names, Has.None.Empty);
            Assert.That(names, Is.Unique, "a screen reader must tell the buttons apart");
        });
        window.Close();
    }

    [Test]
    public async Task LargeTextStaysInsideThePage()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.FontSize = 24;
        window.Show();
        Open(window, "one");
        Show(window);

        TextBlock[] texts = [.. All<TextBlock>(window.CheckUpPanel)];
        Assert.That(texts.Single(static t => t.Text == "Faults").FontSize, Is.GreaterThan(24), "a heading is never smaller than the text");
        double width = window.CheckUpPanel.ActualWidth;
        Assert.That(All<TextBlock>(window.CheckUpPanel).Where(static t => t.IsVisible)
            .Where(t => t.TransformToAncestor(window.CheckUpPanel).Transform(new Point(t.ActualWidth, 0)).X > width + 1).Select(static t => t.Text), Is.Empty);
        window.Close();
    }

    private static void Show(MainWindow window)
    {
        ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("CheckUpTab");
        window.UpdateLayout();
    }

    private static void Details(MainWindow window, string title)
    {
        Show(window);
        Click(All<Button>(window.CheckUpPanel).First(b => AutomationProperties.GetName(b).StartsWith($"Show details: {title}", StringComparison.Ordinal)));
    }

    /// <summary>The logical tree also has the text of a closed part.</summary>
    private static string[] Words(MainWindow window) => [.. All<TextBlock>(window.CheckUpPanel).Select(static t => t.Text)];

    private static IEnumerable<T> All<T>(DependencyObject root) => LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
        .SelectMany(static child => All<T>(child).Concat(child is T found ? [found] : []));

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private async Task Record(string id, string scenario)
    {
        await using var source = new NamedSource(new SyntheticObdDiagnosticSource(), scenario);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(Workspace), RecordingOptions.Default, id, CancellationToken.None).ConfigureAwait(true);
        Assert.That(result.FinalizationConfirmed, Is.True);
    }

    private void Open(MainWindow window, string id)
    {
        Task opening = window.OpenSessionAsync(Workspace, id);
        Pump(window, () => opening.IsCompleted && window.OpenRecording?.SessionId == id);
    }

    private MainWindow Window()
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_directory, "history.json")))
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
            MyCars = new MyCarFolder(Path.Combine(_directory, "cars")),
            ErrorNotifier = (_, message) => _errors.Add(message),
        };
        window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative) });
        window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenVehicleLab.Desktop;component/Themes/LightTokens.xaml", UriKind.Relative) });
        return window;
    }

    private static void Pump(Window window, Func<bool> done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }

        Assert.That(done(), Is.True);
    }

    /// <summary>The same invented data, under the scenario name that a car reading writes.</summary>
    private sealed class NamedSource(IObservationSource inner, string scenario) : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = Rename(inner.Descriptor, scenario);

        public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (SourceEvent item in inner.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return item;
            }
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();

        private static SourceDescriptor Rename(SourceDescriptor old, string scenario)
        {
            Provenance p = old.Provenance;
            return new SourceDescriptor(
                new Provenance(p.Origin, p.AcquisitionMethod, p.Verification, p.SourceId, p.SourceVersion, p.GeneratorId, p.GeneratorVersion, scenario, p.ScenarioVersion, p.ScenarioContentHash, p.Seed),
                old.SchemaVersion,
                old.MaxPayloadBytes,
                old.ExpectedObservationCount);
        }
    }
}
