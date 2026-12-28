using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Discovery;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.Discovery;

/// <summary>The Discovery page of the main window: only in Expert mode, with the file pickers replaced.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class DiscoveryTabTests
{
    private readonly List<string> _errors = [];
    private string _folder = string.Empty;

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateFolder()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _errors.Clear();
        _folder = Path.Combine(Path.GetTempPath(), "ovl-discotab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void DeleteFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void ThePageIsHiddenInSimpleModeAndShownInExpertMode()
    {
        using MainWindow window = Window();
        window.Show();
        var tab = (TabItem)window.FindName("DiscoveryTab");
        Assert.That(tab.Visibility, Is.EqualTo(Visibility.Visible));

        Click((Button)window.FindName("ViewModeButton"));

        Assert.That(tab.Visibility, Is.EqualTo(Visibility.Collapsed));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void SearchingNeedsAnOpenRecording()
    {
        using MainWindow window = Window();
        window.Show();
        DiscoveryWorkbenchView view = View(window);
        var find = (Button)view.FindName("FindButton");
        Assert.That(find.IsEnabled, Is.False);

        Click((Button)window.FindName("LoadDemoButton"));
        Pump(window, () => find.IsEnabled);

        Assert.That(((TextBlock)view.FindName("BannerText")).Text, Is.EqualTo(DiscoveryWorkbenchModel.Banner));
        window.Close();
    }

    [Test]
    public void ImportingFillsTheTableAndTheSignalChoiceAndCanBeSaved()
    {
        string signalset = Path.Combine(_folder, "signalset.json");
        File.WriteAllText(signalset, """
            {"commands":[{"hdr":"7E0","cmd":{"22":"1001"},"signals":[{"id":"RIGHT","fmt":{"bix":0,"len":16,"div":4,"unit":"rpm"}}]}]}
            """);
        string saved = Path.Combine(_folder, "pack.v2.json");
        using MainWindow window = Window();
        window.Show();
        DiscoveryWorkbenchView view = View(window);
        view.PickSignalsetPath = () => signalset;
        view.PickPackSavePath = () => saved;
        ((TextBox)view.FindName("MakeBox")).Text = "Synthetic";
        ((TextBox)view.FindName("ModelBox")).Text = "Car";
        var save = (Button)view.FindName("SaveButton");

        Click((Button)view.FindName("ImportButton"));
        Pump(window, () => save.IsEnabled);
        Click(save);

        Assert.That(((DataGrid)view.FindName("ImportGrid")).Items.Count, Is.EqualTo(1));
        Assert.That(((ComboBox)view.FindName("SignalBox")).SelectedItem, Is.EqualTo("obdb.RIGHT"));
        Assert.That(((ComboBox)view.FindName("AnchorBox")).Items.Count, Is.EqualTo(4));
        Assert.That(((Button)view.FindName("CheckButton")).IsEnabled, Is.False, "no recording is open");
        Assert.That(File.Exists(saved), Is.True);
        window.Close();
    }

    [Test]
    public void ImportWithoutMakeAndModelAsksForThemAndOpensNoFile()
    {
        using MainWindow window = Window();
        window.Show();
        DiscoveryWorkbenchView view = View(window);
        int asked = 0;
        view.PickSignalsetPath = () => { asked++; return null; };

        Click((Button)view.FindName("ImportButton"));

        Assert.That(asked, Is.EqualTo(0));
        Assert.That(((TextBlock)view.FindName("StatusText")).Text, Does.Contain("make and model"));
        window.Close();
    }

    private static DiscoveryWorkbenchView View(MainWindow window) => (DiscoveryWorkbenchView)window.FindName("Discovery");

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
