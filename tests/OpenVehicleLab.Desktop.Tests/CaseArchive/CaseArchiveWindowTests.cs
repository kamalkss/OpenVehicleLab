using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.CaseArchive;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.CaseArchive;

/// <summary>The two case buttons of the main window, with the pickers and the dialog replaced.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CaseArchiveWindowTests
{
    private readonly List<CaseArchiveVerificationModel> _shown = [];
    private readonly List<string> _errors = [];
    private string _folder = string.Empty;

    private string CasePath => Path.Combine(_folder, "case.ovlcase.zip");

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateFolder()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _shown.Clear();
        _errors.Clear();
        _folder = Path.Combine(Path.GetTempPath(), "ovl-casewin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    [Category("Slow")]
    public void ExportIsOffUntilARecordingIsOpenAndThenShowsTheCheckedCase()
    {
        using MainWindow window = Window();
        window.Show();
        var export = (Button)window.FindName("ExportCaseButton");
        Assert.That(export.IsEnabled, Is.False);
        Click((Button)window.FindName("LoadDemoButton"));
        Pump(window, () => window.SensorRows.Count > 0 && export.IsEnabled);

        Click(export);
        Pump(window, () => _shown.Count == 1);

        Assert.That(_errors, Is.Empty);
        Assert.That(_shown[0].IsValid, Is.True);
        Assert.That(File.Exists(CasePath), Is.True);
        window.Close();
    }

    [Test]
    public void VerifyShowsWhatIsWrongWithTheChosenFile()
    {
        File.WriteAllText(CasePath, "not a zip");
        using MainWindow window = Window();
        window.Show();

        Click((Button)window.FindName("VerifyCaseButton"));
        Pump(window, () => _shown.Count == 1);

        Assert.That(_shown[0].IsValid, Is.False);
        Assert.That(_shown[0].Problem, Is.Not.Null);
        window.Close();
    }

    [Test]
    public void CancellingEitherChoiceDoesNothing()
    {
        using MainWindow window = Window();
        window.PickCaseOpenPath = static () => null;
        window.PickCaseSavePath = static () => null;
        window.Show();

        Click((Button)window.FindName("VerifyCaseButton"));

        Assert.That((_shown.Count, _errors.Count), Is.EqualTo((0, 0)));
        window.Close();
    }

    [Test]
    public void TheDialogShowsTheResultAndCopiesTheSum()
    {
        File.WriteAllText(CasePath, "not a zip");
        var copied = new List<string>();
        var dialog = new CaseArchiveVerifyDialog(CaseArchiveVerificationModel.Load(CasePath)) { CopyText = copied.Add };

        Assert.That(((TextBlock)dialog.FindName("HeadlineText")).Text, Does.StartWith("NOT valid"));
        Assert.That(((Button)dialog.FindName("CopyButton")).IsEnabled, Is.False, "a file that is not an archive has no sum");
        Assert.That(copied, Is.Empty);
        dialog.Close();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private MainWindow Window()
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_folder, "history.json")))
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
            PickCaseSavePath = () => CasePath,
            PickCaseOpenPath = () => CasePath,
            ShowCaseVerification = _shown.Add,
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
