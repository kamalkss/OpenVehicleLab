using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Controls.Charts;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Tests.Workbench;

/// <summary>The live screens host the new controls, in both themes, without binding errors.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class WorkbenchIntegrationTests
{
    private static readonly BindingErrors Errors = new();
    private static readonly string[] CardNames = ["DemoCard", "SqliteCard", "CsvCard"];
    private string _directory = string.Empty;

    [OneTimeSetUp]
    public void ListenForBindingErrors()
    {
        EnsureApplication();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(Errors);
    }

    [OneTimeTearDown]
    public void StopListening() => PresentationTraceSources.DataBindingSource.Listeners.Remove(Errors);

    [SetUp]
    public void Reset()
    {
        Errors.Messages.Clear();
        // Loading a demo continues asynchronously, and must come back to this thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _directory = Path.Combine(Path.GetTempPath(), "ovl-workbench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [TestCase("Light")]
    [TestCase("Dark")]
    [Category("Slow")]
    public void MainWindowHostsTheNewControls(string theme)
    {
        using var window = Window(theme);
        window.Show();
        window.UpdateLayout();

        var strip = (SessionContextStrip)window.FindName("ContextStrip");
        Assert.That(strip.OriginText.Text, Is.EqualTo("ORIGIN UNKNOWN"));
        Assert.That(strip.ModeText.Text, Is.EqualTo("REPLAY"));
        var bar = (SlidingSegmentedBar)window.FindName("MonitorModeBar");
        Assert.That(bar.SelectedIndex, Is.Zero);
        if (window.FindName("MonitorModePhysicalButton") is ToggleButton physical)
        {
            Assert.That(physical.IsEnabled, Is.False);
            Assert.That(AutomationProperties.GetName(physical), Is.EqualTo("Physical live acquisition locked"));
        }
        else
        {
            // The opt-in builds put their live mode where the locked segment was, and never call it locked.
            var live = (ToggleButton?)window.FindName("MonitorModeCarButton") ?? (ToggleButton)window.FindName("MonitorModeBenchButton");
            live.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.That(strip.ModeText.Text, Does.StartWith("LIVE "));
            Assert.That(strip.OriginText.Text, Is.EqualTo("ORIGIN UNKNOWN"));
            ((ToggleButton)window.FindName("MonitorModeReplayButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        Assert.That(AutomationProperties.GetName((ToggleButton)window.FindName("MonitorModeSimulatorButton")), Is.EqualTo("Monitor simulator mode"));
        var tabs = (TabControl)window.FindName("MainTabs");
        Geometry?[] icons = [.. tabs.Items.Cast<TabItem>().Select(RailIcon.GetData)];
        Assert.That(icons, Has.None.Null);
        Assert.That(icons.Distinct().Count(), Is.EqualTo(icons.Length));
        Assert.That(window.FindName("SensorChart"), Is.InstanceOf<TelemetryChartControl>());
        Assert.That(window.FindName("SessionCompareChart"), Is.InstanceOf<TelemetryChartControl>());

        foreach (TabItem tab in tabs.Items.Cast<TabItem>())
        {
            tabs.SelectedItem = tab;
            window.UpdateLayout();
        }

        window.Close();
        Assert.That(Errors.Messages, Is.Empty);
    }

    [Test]
    public void StripFollowsTheModeAndCompletenessOpensEvidence()
    {
        using var window = Window("Light");
        window.Show();
        var strip = (SessionContextStrip)window.FindName("ContextStrip");
        var tabs = (TabControl)window.FindName("MainTabs");
        var simulator = (ToggleButton)window.FindName("MonitorModeSimulatorButton");

        tabs.SelectedItem = window.FindName("MonitorTab");
        simulator.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Assert.That(((AcquisitionMonitor)window.FindName("SimulatorMonitor")).Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(strip.ModeText.Text, Is.EqualTo("SIMULATOR"));
        Assert.That(strip.OriginText.Text, Is.EqualTo("SYNTHETIC"));
        Assert.That(strip.CompletenessText.Text, Is.EqualTo("COMPLETENESS UNKNOWN"));
        Assert.That(((SlidingSegmentedBar)window.FindName("MonitorModeBar")).SelectedIndex, Is.EqualTo(1));

        tabs.SelectedItem = window.FindName("SensorTab");
        Assert.That(strip.OriginText.Text, Is.EqualTo("ORIGIN UNKNOWN"), "other tabs show the loaded session, and none is loaded");

        strip.CompletenessButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(tabs.SelectedItem, Is.SameAs(window.FindName("EvidenceTab")));
        window.Close();
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    [Category("Slow")]
    public void ReplayMonitorShowsThreeEqualEntryCardsThenATileAndChart(string theme)
    {
        using var window = Window(theme);
        window.Show();
        var monitor = (ReplayMonitor)window.FindName("Monitor");
        int opened = 0, imported = 0;
        monitor.OpenDatabase = () => opened++;
        monitor.ImportCsv = () => imported++;
        window.UpdateLayout();

        var cards = CardNames.Select(n => (Border)monitor.FindName(n)).ToArray();
        Assert.That(cards.Select(c => Math.Round(c.ActualWidth, 1)).Distinct().Count(), Is.EqualTo(1));
        Assert.That(cards.Select(c => c.ActualHeight).Distinct().Count(), Is.EqualTo(1));
        ((Button)monitor.FindName("OpenSqliteCard")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        ((Button)monitor.FindName("ImportCsvCard")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That((opened, imported), Is.EqualTo((1, 1)));

        ((Button)monitor.FindName("Start")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window, () => monitor.IsEnabled && ((FrameworkElement)monitor.FindName("Detail")).IsVisible);

        var tile = (InstrumentReadoutTile)monitor.FindName("Tile");
        var chart = (TelemetryChartControl)monitor.FindName("Chart");
        Assert.That(tile.Reading!.State, Is.EqualTo(InstrumentVisualState.Valid));
        Assert.That(chart.SingleProjection, Is.Not.Null);
        Assert.That(chart.PlayheadTimeCoordinate, Is.Not.Null);
        double first = chart.PlayheadTimeCoordinate!.Value;
        ((Slider)monitor.FindName("Seek")).Value = 1;
        Assert.That(chart.PlayheadTimeCoordinate, Is.GreaterThan(first));
        Assert.That(AutomationProperties.GetName((Button)monitor.FindName("Play")), Is.EqualTo("Play samples"));
        Assert.That(((SessionContextStrip)window.FindName("ContextStrip")).OriginText.Text, Does.StartWith("SYNTHETIC"));
        window.Close();
        Assert.That(Errors.Messages, Is.Empty);
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void AcquisitionMonitorKeepsReadingChartAndStopVisibleAndFoldsMetadataAway(string theme)
    {
        var monitor = new AcquisitionMonitor();
        monitor.Resources.MergedDictionaries.Add(Dictionary("Workbench.xaml"));
        monitor.Resources.MergedDictionaries.Add(Dictionary($"Themes/{theme}Tokens.xaml"));
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("t") { Width = 800, Height = 560, WindowStyle = 0 });
        source.RootVisual = monitor;
        monitor.UpdateLayout();

        var expander = (Expander)monitor.FindName("CaptureMetadata");
        Assert.That(expander.IsExpanded, Is.False);
        Assert.That(expander.Header, Is.EqualTo("Capture & Timing Metadata"));
        foreach (string name in new[] { "Session finalization status", "Session persistence status", "Append reference state", "Exchange timing metadata" })
        {
            Assert.That(
                ((Panel)expander.Content).Children.OfType<TextBlock>().Select(AutomationProperties.GetName), Does.Contain(name));
        }

        Assert.That(((InstrumentReadoutTile)monitor.FindName("Tile")).Reading!.State, Is.EqualTo(InstrumentVisualState.Missing));
        Assert.That(((FrameworkElement)monitor.FindName("StopRecordingButton")).IsVisible, Is.True);
        Assert.That(((FrameworkElement)monitor.FindName("Tile")).IsVisible, Is.True);
        Assert.That(monitor.FindName("AcqChart"), Is.InstanceOf<TelemetryChartControl>());
        Assert.That(Errors.Messages, Is.Empty);
    }

    [Test]
    [Category("Slow")]
    public void ReadingChartAndControlsFitTheSmallestSupportedWindow()
    {
        using var window = Window("Light");
        window.Show();
        var monitor = (ReplayMonitor)window.FindName("Monitor");
        ((Button)monitor.FindName("Start")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window, () => monitor.IsEnabled && ((FrameworkElement)monitor.FindName("Detail")).IsVisible);

        var detail = (ScrollViewer)monitor.FindName("Detail");
        AssertFits((FrameworkElement)monitor.FindName("Tile"), detail, "replay reading");
        AssertFits((FrameworkElement)monitor.FindName("Chart"), detail, "replay chart");
        AssertFits((FrameworkElement)monitor.FindName("Play"), detail, "replay controls");
        Assert.That(((FrameworkElement)monitor.FindName("Chart")).ActualHeight, Is.GreaterThanOrEqualTo(80));

        ((ToggleButton)window.FindName("MonitorModeSimulatorButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.UpdateLayout();
        var simulator = (AcquisitionMonitor)window.FindName("SimulatorMonitor");
        var readings = (ScrollViewer)simulator.FindName("Readings");
        AssertFits((FrameworkElement)simulator.FindName("Tile"), readings, "live reading");
        AssertFits((FrameworkElement)simulator.FindName("ChartArea"), readings, "live chart");
        Assert.That(((FrameworkElement)window.FindName("SessionFacts")).IsVisible, Is.False, "another session's facts");
        ((ToggleButton)window.FindName("MonitorModeReplayButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        window.UpdateLayout();
        Assert.That(((FrameworkElement)window.FindName("SessionFacts")).IsVisible, Is.True);
        window.Close();
    }

    [TestCase("Valid", "PositiveResponse", "750", "Valid", "750")]
    [TestCase("Valid", "PositiveResponse", "0", "Valid", "0")]
    [TestCase("Missing", "NoResponse", "(unavailable)", "Missing", null)]
    [TestCase("Invalid", "MalformedResponse", "(invalid)", "Error", null)]
    [TestCase("Error", "NegativeResponse", "(invalid)", "Error", null)]
    [TestCase("Timeout", "Timeout", "(invalid)", "Timeout", null)]
    [TestCase("Missing", "UnsupportedOperation", "(unsupported)", "Unsupported", null)]
    [TestCase("Invalid", "UnverifiedApplicability", "(invalid)", "Undecoded", null)]
    public void RecordedSamplesMapToHonestStates(string validity, string outcome, string display, string state, string? value)
    {
        var sample = new DiagnosticSensorHistoryItem(1, 0, "0 s", 0, display, "rpm", validity, outcome, "41 0C 1F 40", "-", string.Empty);

        InstrumentReadingModel reading = ReplayMonitor.ReadingFor("Engine speed", sample);

        Assert.That(reading.State.ToString(), Is.EqualTo(state));
        Assert.That(reading.FormattedValue, Is.EqualTo(value));
    }

    [TestCase(false, "Valid")]
    [TestCase(true, "Stale")]
    public void LiveChannelMapsFreshAndStale(bool stale, string expected)
    {
        ChannelFreshnessSnapshot snapshot = ChannelFreshnessSnapshot.CreateUnsampled(
            new MeasurementChannelKey("s", 0x01, 0x0C, "obd.010c", "obd.engine_speed", "7E8"), "Engine speed", "010C", isAcquisitionActive: true) with
        {
            IsSampled = true,
            IsStale = stale,
            Age = TimeSpan.FromSeconds(3),
            LatestValidity = SampleValidity.Valid,
            LatestValue = new FixedPointValue(0, 0),
            Unit = "rpm",
        };

        InstrumentReadingModel reading = AcquisitionMonitor.ReadingFor("Engine speed", snapshot);

        Assert.That(reading.State.ToString(), Is.EqualTo(expected));
        Assert.That(reading.FormattedValue, Is.EqualTo("0"));
        Assert.That(reading.AgeLabel, stale ? Does.Contain("3.0s") : Is.Empty);
        Assert.That(AcquisitionMonitor.ReadingFor("Engine speed", null).State, Is.EqualTo(InstrumentVisualState.Missing));
    }

    /// <summary>The views resolve styles as they load, so they need an application holding the workbench resources.</summary>
    internal static void EnsureApplication()
    {
        if (Application.Current is not null)
        {
            return;
        }

        using var ready = new ManualResetEventSlim(false);
        var host = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(Dictionary("Workbench.xaml"));
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
        };
        host.SetApartmentState(ApartmentState.STA);
        host.Start();
        ready.Wait();
    }

    private static void AssertFits(FrameworkElement element, FrameworkElement viewport, string what)
    {
        Rect bounds = element.TransformToAncestor(viewport).TransformBounds(new Rect(element.RenderSize));
        Assert.That(element.IsVisible, Is.True, what);
        Assert.That(bounds.Bottom, Is.LessThanOrEqualTo(viewport.ActualHeight + 0.5), what + " is below the fold");
    }

    private MainWindow Window(string theme)
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_directory, "history.json")))
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
        };
        window.Resources.MergedDictionaries.Add(Dictionary("Workbench.xaml"));
        window.Resources.MergedDictionaries.Add(Dictionary($"Themes/{theme}Tokens.xaml"));
        return window;
    }

    private static ResourceDictionary Dictionary(string path) => new() { Source = new Uri("/OpenVehicleLab.Desktop;component/" + path, UriKind.Relative) };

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
        window.UpdateLayout();
    }

    private sealed class BindingErrors : TraceListener
    {
        public List<string> Messages { get; } = [];

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => Messages.Add(message ?? string.Empty);
    }
}
