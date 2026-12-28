using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Tests.Workbench;

/// <summary>The Export report button of the main window.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ExportReportTests
{
    private static readonly string[] FileNames = ["report.html", "readings.csv", "summary.txt"];
    private readonly List<string> _opened = [];
    private readonly List<string> _errors = [];
    private string _directory = string.Empty;
    private string _reports = string.Empty;

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _opened.Clear();
        _errors.Clear();
        _directory = Path.Combine(Path.GetTempPath(), "ovl-export-" + Guid.NewGuid().ToString("N"));
        _reports = Path.Combine(_directory, "reports");
        Directory.CreateDirectory(_reports);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    [Category("Slow")]
    public void TheButtonIsOffUntilARecordingIsOpen()
    {
        using MainWindow window = Window();
        window.Show();

        Assert.That(Export(window).IsEnabled, Is.False);
        LoadDemo(window, "LoadDemoButton");
        Assert.That(Export(window).IsEnabled, Is.True);
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void AClickMakesTheFilesAndOpensTheirFolder()
    {
        using MainWindow window = Window();
        window.Show();
        LoadDemo(window, "LoadDemoButton");

        Click(Export(window));
        Pump(window, () => _opened.Count == 1);

        Assert.That(Directory.GetParent(_opened[0])!.FullName, Is.EqualTo(_reports));
        Assert.That(Directory.GetFiles(_opened[0]).Select(Path.GetFileName), Is.EquivalentTo(FileNames));
        Assert.That(Export(window).IsEnabled, Is.True);
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void TheReportHoldsEverySensorTheWindowShowsButNoCodeTypedByHand()
    {
        using MainWindow window = Window();
        window.Show();
        LoadDemo(window, "LoadEnhancedDemoButton");
        ((TextBox)window.FindName("ManualDtcInput")).Text = "P0420";
        Click((Button)window.FindName("AddManualDtcButton"));
        Pump(window, () => window.ManualCodes.Contains("P0420") && ((FrameworkElement)window.FindName("Monitor")).IsEnabled);
        string[] shown = [.. window.SensorRows.Where(static r => r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded && r.ServiceId != 9).Select(static r => r.DisplayName).Distinct()];

        Click(Export(window));
        Pump(window, () => _opened.Count == 1);
        string html = System.Net.WebUtility.HtmlDecode(File.ReadAllText(Path.Combine(_opened[0], "report.html")));

        Assert.That(shown, Is.Not.Empty);
        Assert.That(shown.Where(name => !html.Contains($"<td>{name}</td>", StringComparison.Ordinal)), Is.Empty);
        Assert.That(html, Does.Not.Contain("P0420"));
        window.Close();
    }

    [Test]
    public void CancellingTheFolderChoiceDoesNothing()
    {
        using MainWindow window = Window();
        window.PickReportParent = static () => null;
        window.Show();
        LoadDemo(window, "LoadDemoButton");

        Click(Export(window));
        Pump(window, () => Export(window).IsEnabled);

        Assert.That((_opened.Count, _errors.Count, Directory.GetFileSystemEntries(_reports).Length), Is.EqualTo((0, 0, 0)));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void AFolderThatCannotBeWrittenIsExplained()
    {
        string file = Path.Combine(_directory, "not-a-folder");
        File.WriteAllText(file, "x");
        using MainWindow window = Window();
        window.PickReportParent = () => file;
        window.Show();
        LoadDemo(window, "LoadDemoButton");

        Click(Export(window));
        Pump(window, () => _errors.Count == 1);

        Assert.That(_errors[0], Does.Contain("Choose another folder"));
        Assert.That(_opened, Is.Empty);
        Pump(window, () => Export(window).IsEnabled);
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void ARecordingThatIsGoneIsExplainedAndDoesNotBlameTheFolder()
    {
        using MainWindow window = Window();
        window.Show();
        LoadDemo(window, "LoadDemoButton");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        LoadedDiagnosticSession session = window.OpenRecording!;
        Directory.Delete(Path.Combine(session.WorkspaceRoot, "sessions", session.SessionId), recursive: true);

        Click(Export(window));
        Pump(window, () => _errors.Count == 1);

        Assert.That(_errors[0], Does.Contain("could not be read").And.Not.Contain("Choose another folder"));
        Assert.That(Directory.GetFileSystemEntries(_reports), Is.Empty);
        window.Close();
    }

    private static Button Export(MainWindow window) => (Button)window.FindName("ExportReportButton");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void LoadDemo(MainWindow window, string button)
    {
        Click((Button)window.FindName(button));
        Pump(window, () => window.SensorRows.Count > 0 && ((FrameworkElement)window.FindName("Monitor")).IsEnabled);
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
            PickReportParent = () => _reports,
            OpenReportFolder = _opened.Add,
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
}
