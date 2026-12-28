using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.AskAi;
using OpenVehicleLab.Desktop.CarFiles;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Sensors;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Desktop.Themes;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Start;

/// <summary>The Start page, and what the Simple view may and may not hide.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class StartWindowTests
{
    private static readonly string[] SimplePages = ["Start", "Check-up", "Visual map", "Wiki", "Diary", "Trends", "Sensors"];

    private readonly List<string> _errors = [];
    private string _directory = string.Empty;

    private string CarFolder => Path.Combine(_directory, "car-folder");

    private UiPreferences Preferences => new(Path.Combine(_directory, "ui-preferences.json"));

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _errors.Clear();
        _directory = Directory.CreateTempSubdirectory("ovl-start-").FullName;
        Directory.CreateDirectory(CarFolder);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void TheFirstStartIsSimpleAndOpensOnTheStartPage()
    {
        using MainWindow window = Window();
        window.Show();

        Assert.Multiple(() =>
        {
            Assert.That(Page(window), Is.EqualTo("Start"));
            Assert.That(Pages(window), Is.EqualTo(SimplePages));
            Assert.That(Words(window.StartPanel), Has.Some.EqualTo("No reading of a car is saved yet."));
            Assert.That(window.StartPanel.OpenLastButton.IsEnabled, Is.False);
            Assert.That(window.StartPanel.ExportButton.IsEnabled, Is.False);
            Assert.That(window.StartPanel.DemoButton.IsEnabled, Is.True);
            Assert.That(Find<Button>(window, "OpenWorkspaceButton").IsVisible, Is.False);
            Assert.That(Find<TextBox>(window, "ManualDtcInput").IsVisible, Is.False);
            Assert.That(Find<FrameworkElement>(window, "LinkStateChip").IsVisible, Is.True, "a connection must always show");
        });
        if (window.ReadCar is null)
        {
            Assert.That(window.StartPanel.ReadCarButton.IsEnabled, Is.False);
            Assert.That(Words(window.StartPanel), Has.Some.Contains("Install car app"));
        }

        window.Close();
        Assert.That(_errors, Is.Empty);
    }

    [Test]
    public void TheChoiceOfViewIsKeptAndExpertHasEveryPage()
    {
        using (MainWindow window = Window())
        {
            window.Show();
            Click(Find<Button>(window, "ViewModeButton"));

            Assert.That(Pages(window), Has.Length.EqualTo(Find<TabControl>(window, "MainTabs").Items.Count));
            Assert.That(Find<Button>(window, "OpenWorkspaceButton").IsVisible, Is.True);
            window.Close();
        }

        Assert.That(Preferences.View, Is.EqualTo(ViewMode.Expert));
        using MainWindow second = Window();
        second.Show();
        Assert.That(second.CurrentView, Is.EqualTo(ViewMode.Expert));
        Assert.That(Page(second), Is.EqualTo("Start"));
        second.Close();
    }

    [Test]
    public async Task TheStartPageShowsTheLastReadingOfACarAndNotANewerDemo()
    {
        await Record("reading", "car-lexus-is250-2011");
        await Record("newer-demo", null);
        using MainWindow window = Window();
        window.Show();
        Pump(window, () => window.StartPanel.OpenLastButton.IsEnabled);

        string[] words = Words(window.StartPanel);
        Assert.Multiple(() =>
        {
            Assert.That(words, Has.Some.EqualTo("Lexus IS250 2011"));
            Assert.That(Find<TextBlock>(window, "CarText").Text, Is.EqualTo("Car: Lexus IS250 2011"), "the top of the window agrees");
            Assert.That(Find<FrameworkElement>(window, "BannerBorder").IsVisible, Is.False, "nothing is open, so there is nothing to say about it");
            Assert.That(words, Has.Some.StartsWith("Lexus IS250, "));
            Assert.That(words, Has.Some.StartsWith("The car reports 2 fault codes."), "the same words as the check-up");
        });

        Click(window.StartPanel.OpenLastButton);
        Pump(window, () => Page(window) == "Check-up");
        Assert.That(window.LoadedSession!.SessionId, Is.EqualTo("reading"));
        Assert.That(Words(window.CheckUpPanel), Has.Some.StartsWith("The car reports 2 fault codes."));

        // The names in the list are for people, and the ID is still there in Expert.
        var list = Find<ComboBox>(window, "SessionSelector");
        string[] names = [.. list.Items.Cast<SessionReference>().Select(static r => r.FriendlyName!)];
        Assert.That(names[0], Does.StartWith("Demo, "));
        Assert.That(names[1], Does.StartWith("Lexus IS250, "));
        Assert.That(list.DisplayMemberPath, Is.EqualTo("FriendlyName"));
        Click(Find<Button>(window, "ViewModeButton"));
        Assert.That(list.DisplayMemberPath, Is.EqualTo("EffectiveDisplayLabel"));
        Assert.That(((SessionReference)list.SelectedItem).SessionId, Is.EqualTo("reading"));
        window.Close();
        Assert.That(_errors, Is.Empty);
    }

    [Test]
    public async Task ANewerReadingThatCannotBeUsedIsNotHidden()
    {
        await Record("good", "car-lexus-is250-2011");
        await Task.Delay(20);
        await Record("broken", "car-honda-crv-2015");
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={WorkspacePaths.GetDatabasePath(CarFolder, "broken")};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM records";
            command.ExecuteNonQuery();
        }

        string garbage = WorkspacePaths.GetDatabasePath(CarFolder, "garbage");
        Directory.CreateDirectory(Path.GetDirectoryName(garbage)!);
        await File.WriteAllTextAsync(garbage, "this is not a database");

        using MainWindow window = Window();
        window.Show();
        Pump(window, () => window.StartPanel.OpenLastButton.IsEnabled);

        string[] words = Words(window.StartPanel);
        Assert.Multiple(() =>
        {
            Assert.That(words, Has.Some.StartsWith("Lexus IS250, "));
            Assert.That(words, Has.Some.StartsWith("A newer reading could not be opened: Honda CR-V, "));
            Assert.That(words, Has.Some.EqualTo("1 recording in your folder cannot be read. It may be a newer one."));
        });
        window.Close();
    }

    [Test]
    public async Task ARecordingOpenedFromStartIsWhatYouSee()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Click(Find<Button>(window, "ViewModeButton"));
        TabControl pages = Find<TabControl>(window, "MainTabs");

        async Task OpenFromStart()
        {
            pages.SelectedItem = window.FindName("StartTab");
            await window.OpenWorkspaceAsync(CarFolder).ConfigureAwait(true);
        }

        Task opening = OpenFromStart();
        Pump(window, () => opening.IsCompleted);
        Assert.That(Page(window), Is.EqualTo("Monitor"));

        // Monitor now shows something else than the recording.
        ((ToggleButton)window.FindName("MonitorModeSimulatorButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        opening = OpenFromStart();
        Pump(window, () => opening.IsCompleted);
        Assert.That(Page(window), Is.EqualTo("Check-up"));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public void TheDemoOpensItsCheckUpAndStaysOutOfTheCarFolder()
    {
        using MainWindow window = Window();
        window.Show();
        Click(window.StartPanel.DemoButton);
        Pump(window, () => Page(window) == "Check-up");

        var strip = Find<SessionContextStrip>(window, "ContextStrip");
        Assert.Multiple(() =>
        {
            Assert.That(window.ActiveWorkspace, Is.EqualTo(MainWindow.DemoWorkspace));
            Assert.That(Directory.Exists(Path.Combine(CarFolder, "sessions")), Is.False);
            Assert.That(strip.IsVisible, Is.True);
            Assert.That(strip.OriginText.Text, Is.EqualTo("INVENTED VALUES, NOT A CAR"));
            Assert.That(Find<TextBlock>(window, "FooterStatusText").Text, Does.StartWith("Opened 'Demo, ").And.Not.Contains("\\"));
        });
        window.Close();
        Assert.That(_errors, Is.Empty);
    }

    [Test]
    public async Task EveryWarningIsShownInBothViews()
    {
        await Record("one", "car-lexus-is250-2011", complete: false);
        using MainWindow window = Window();
        window.Show();
        Pump(window, () => window.StartPanel.OpenLastButton.IsEnabled);
        Assert.That(Words(window.StartPanel), Has.Some.StartsWith("Not complete:"));
        Click(window.StartPanel.OpenLastButton);
        Pump(window, () => Page(window) == "Check-up");
        Find<TextBox>(window, "ManualDtcInput").Text = "P0171";
        Task typed = window.SubmitManualDtcAsync();
        Pump(window, () => typed.IsCompleted);

        var strip = Find<SessionContextStrip>(window, "ContextStrip");
        foreach (ViewMode view in new[] { ViewMode.Simple, ViewMode.Expert })
        {
            if (window.CurrentView != view)
            {
                Click(Find<Button>(window, "ViewModeButton"));
            }

            window.UpdateLayout();
            Assert.Multiple(() =>
            {
                Assert.That(window.CurrentView, Is.EqualTo(view));
                Assert.That(strip.OriginPill.IsVisible, Is.True, $"{view}: where it is from");
                Assert.That(strip.CompletenessButton.IsVisible, Is.True, $"{view}: whether it is complete");
                Assert.That(strip.CompletenessText.Text, Does.Contain("INCOMPLETE").Or.Contain("NOT COMPLETE"), $"{view}");
                Assert.That(strip.WarningLine.IsVisible, Is.True, $"{view}: the warning line");
                Assert.That(strip.WarningText, Does.Contain("1 code(s)").And.Contain("Source: "), $"{view}");
                Assert.That(Find<FrameworkElement>(window, "LinkStateChip").IsVisible, Is.True, $"{view}: the connection");
                Assert.That(Find<FrameworkElement>(window, "FooterStatusText").IsVisible, Is.True, $"{view}");
            });
        }

        window.Close();
    }

    [Test]
    public async Task DetailsOpenInExpertWithAWayBackAndDoNotChangeTheChoice()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Pump(window, () => window.StartPanel.OpenLastButton.IsEnabled);
        Click(window.StartPanel.OpenLastButton);
        Pump(window, () => Page(window) == "Check-up");
        window.UpdateLayout();

        Click(All<Button>(window.CheckUpPanel).First(static b => AutomationProperties.GetName(b).StartsWith("Show details: P0118", StringComparison.Ordinal)));
        Assert.That(Page(window), Is.EqualTo("Fault Codes"));
        Assert.That(window.CurrentView, Is.EqualTo(ViewMode.Expert));
        Assert.That(Find<FrameworkElement>(window, "ReturnBar").IsVisible, Is.True);
        Assert.That(Find<Button>(window, "ReturnButton").Content, Is.EqualTo("Back to Check-up"));
        Assert.That(Preferences.View, Is.EqualTo(ViewMode.Simple));

        Click(Find<Button>(window, "ReturnButton"));
        Assert.That((Page(window), window.CurrentView), Is.EqualTo(("Check-up", ViewMode.Simple)));
        Assert.That(Find<FrameworkElement>(window, "ReturnBar").IsVisible, Is.False);

        // A link that knows nothing of the two views gets the same way back.
        Click(Find<SessionContextStrip>(window, "ContextStrip").CompletenessButton);
        Assert.That(window.CurrentView, Is.EqualTo(ViewMode.Expert));
        Click(Find<Button>(window, "StayInExpertButton"));
        Assert.That(Find<FrameworkElement>(window, "ReturnBar").IsVisible, Is.False);
        Assert.That(Preferences.View, Is.EqualTo(ViewMode.Expert));

        // Leaving a page that Simple does not have ends on the Start page.
        Click(Find<Button>(window, "ViewModeButton"));
        Assert.That((Page(window), window.CurrentView), Is.EqualTo(("Start", ViewMode.Simple)));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public async Task SimpleShowsSensorCardsAndExpertKeepsTheWholeTable()
    {
        await Record("one", "car-lexus-is250-2011");
        using MainWindow window = Window();
        window.Show();
        Find<TabControl>(window, "MainTabs").SelectedItem = window.FindName("SensorTab");
        window.UpdateLayout();
        Assert.That(window.SensorCardsPanel.StatusText, Does.StartWith("No recording is open."));

        Find<TabControl>(window, "MainTabs").SelectedIndex = 0;
        Pump(window, () => window.StartPanel.OpenLastButton.IsEnabled);
        Click(window.StartPanel.OpenLastButton);
        Pump(window, () => Page(window) == "Check-up");
        Find<TabControl>(window, "MainTabs").SelectedItem = window.FindName("SensorTab");
        window.UpdateLayout();

        var table = Find<DataGrid>(window, "SensorsGrid");
        SensorCardView card = window.SensorCardsPanel.Cards[0];
        Assert.That(card.IsVisible, Is.True);
        Assert.That(table.IsVisible, Is.False);

        // The star belongs to the car of the recording.
        card.FavouriteButton.IsChecked = true;
        card.FavouriteButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.That(window.Favourites.Contains("lexus-is250-2011", card.Card.SignalId), Is.True);

        // "Show details" goes to the same sensor in the table, and there is a way back.
        Click(card.OpenButton);
        Click(All<Button>(window.SensorCardsPanel).Single(static b => b.Content is "Show details"));
        window.UpdateLayout();
        Assert.That(table.IsVisible, Is.True);
        Assert.That(((DiagnosticSensorCatalogRow)table.SelectedItem).SignalId, Is.EqualTo(card.Card.SignalId));
        Assert.That(Shown(table), Has.Length.EqualTo(table.Columns.Count));
        Click(Find<Button>(window, "ReturnButton"));
        window.UpdateLayout();
        Assert.That(table.IsVisible, Is.False);
        Assert.That(window.SensorCardsPanel.BackButton.IsVisible, Is.True, "back at the same sensor");
        window.Close();
    }

    [Test]
    public void TheStartPageWorksWithTheKeyboardAndWithLargeText()
    {
        using MainWindow window = Window();
        window.FontSize = 24;
        window.Show();
        window.UpdateLayout();

        Button[] buttons = [.. All<Button>(window.StartPanel)];
        string[] names = [.. buttons.Select(static b => AutomationProperties.GetName(b) is { Length: > 0 } name ? name : (string)b.Content)];
        double width = window.StartPanel.ActualWidth;
        Assert.Multiple(() =>
        {
            Assert.That(buttons.Where(static b => !b.Focusable || !b.IsTabStop), Is.Empty);
            Assert.That(names, Is.Unique);
            Assert.That(All<TextBlock>(window.StartPanel).Where(t => t.TransformToAncestor(window.StartPanel).Transform(new Point(t.ActualWidth, 0)).X > width + 1), Is.Empty);
            foreach (Button button in buttons)
            {
                button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.That(button.DesiredSize.Width - button.Margin.Left - button.Margin.Right, Is.LessThanOrEqualTo(button.ActualWidth + 1), $"'{button.Content}' is cut off");
            }
        });
        window.Close();
    }

    [Test]
    public void AskAiOpensFromTheStartPageAndCopiesOneCommandThatKeepsWorking()
    {
        string app = Path.Combine(_directory, "O'Brien", "car-20300101-000000");
        string server = Path.Combine(_directory, "O'Brien", "mcp", "ovl-mcp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(server)!);
        File.WriteAllText(server, "pretend");
        string? copied = null;
        using MainWindow window = Window();
        window.AppFolder = app;
        window.CopyForAi = text => copied = text;
        window.Show();

        Click(window.StartPanel.AskAiButton);
        AskAiWindow ask = window.OwnedWindows.OfType<AskAiWindow>().Single();
        Click(ask.ClaudeButton);
        string claude = copied!;
        Click(ask.CodexButton);

        string words = string.Join('\n', Words(ask));
        string quoted = $"-- '{server.Replace("'", "''", StringComparison.Ordinal)}' --workspace '{CarFolder.Replace("'", "''", StringComparison.Ordinal)}'";
        Assert.Multiple(() =>
        {
            Assert.That(claude, Is.EqualTo("claude mcp add openvehiclelab " + quoted), "not the folder of this version, which an update removes");
            Assert.That(copied, Is.EqualTo("codex mcp add openvehiclelab " + quoted));
            Assert.That(words, Does.Contain("goes to that AI").And.Contain("cannot reach the car").And.Contain("your own notes").And.Contain("diary"));
            Assert.That(All<Button>(ask).Where(static b => !b.Focusable || !b.IsTabStop), Is.Empty);
        });
        ask.Close();
        window.Close();
        Assert.That(_errors, Is.Empty);
    }

    [Test]
    public void AskAiSaysHowToGetTheServerWhenItIsNotInstalled()
    {
        using MainWindow window = Window();
        window.AppFolder = Path.Combine(_directory, "not-installed", "app");
        window.Show();

        Click(window.StartPanel.AskAiButton);
        AskAiWindow ask = window.OwnedWindows.OfType<AskAiWindow>().Single();

        Assert.That(ask.ClaudeButton.IsEnabled, Is.False);
        Assert.That(ask.CodexButton.IsEnabled, Is.False);
        Assert.That(string.Join('\n', Words(ask)), Does.Contain("Install car app"));
        ask.Close();
        window.Close();
    }

    private static string Page(MainWindow window) => (string)((TabItem)Find<TabControl>(window, "MainTabs").SelectedItem).Header;

    private static string[] Pages(MainWindow window) =>
        [.. Find<TabControl>(window, "MainTabs").Items.Cast<TabItem>().Where(static t => t.Visibility == Visibility.Visible).Select(static t => (string)t.Header)];

    private static string[] Shown(DataGrid table) => [.. table.Columns.Where(static c => c.Visibility == Visibility.Visible).Select(static c => (string)c.Header)];

    private static T Find<T>(MainWindow window, string name)
        where T : FrameworkElement => (T)window.FindName(name);

    private static string[] Words(DependencyObject root) => [.. All<TextBlock>(root).Select(static t => t.Text)];

    private static IEnumerable<T> All<T>(DependencyObject root) => LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
        .SelectMany(static child => All<T>(child).Concat(child is T found ? [found] : []));

    private static void Click(Button button)
    {
        Assert.That(button.IsEnabled, Is.True, $"{button.Name} {button.Content}");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>Without a scenario it is an ordinary demo. With one it looks as if it came from hardware.</summary>
    private async Task Record(string id, string? scenario, bool complete = true)
    {
        await using var inner = new SyntheticObdDiagnosticSource();
        await using IObservationSource source = scenario is null ? inner : new HardwareLikeSource(inner, scenario, complete);
        await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(CarFolder), RecordingOptions.Default, id, CancellationToken.None).ConfigureAwait(true);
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
        window.BeginAtStart(Preferences, CarFolder);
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
