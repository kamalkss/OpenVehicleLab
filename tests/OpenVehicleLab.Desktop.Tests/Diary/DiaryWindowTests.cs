using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.CarFiles;
using OpenVehicleLab.Desktop.Diary;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Desktop.Tests.Start;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Desktop.Themes;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Diary;

/// <summary>The car diary in the real window: what is written, shown, compared and shared.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class DiaryWindowTests
{
    private const string Lexus = "lexus-is250-2011";
    private readonly List<string> _errors = [];
    private string _directory = string.Empty;

    private string CarFolder => Path.Combine(_directory, "car-folder");

    private LocalVehicleHistoryStore Store => new(Path.Combine(_directory, "history.json"));

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _errors.Clear();
        _directory = Directory.CreateTempSubdirectory("ovl-diary-").FullName;
        Directory.CreateDirectory(CarFolder);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void WithoutACarThePersonChoosesOneOnThePage()
    {
        using MainWindow window = OnDiary();

        Assert.That(window.DiaryPanel.AddFuelButton.IsEnabled, Is.False);
        Assert.That(Words(window.DiaryPanel), Has.Some.StartsWith("Choose the car first."));

        window.DiaryPanel.CarBox.SelectedItem = window.DiaryPanel.CarBox.Items.Cast<DiaryCar>().Single(static c => c.Id.StartsWith("honda-civic", StringComparison.Ordinal));
        Pump(() => window.DiaryPanel.AddFuelButton.IsEnabled);
        AddFuel(window.DiaryPanel, "1/12/2026", "82000", "50");
        Assert.That(Store.LoadAll().Single().VehicleProfileId, Is.EqualTo("honda-civic-2008-uk"));
        Assert.That(window.CarText.Text, Is.EqualTo("Car: not chosen"), "only the diary goes to that car");
        window.Close();
    }

    /// <summary>Only looking at the page must not write anything.</summary>
    [Test]
    public async Task ReadingsOfThisCarAreThereByThemselvesAndNothingIsStored()
    {
        await Record("other-car", "car-honda-crv-2015");
        await Record("mine", "car-lexus-is250-2011");
        await Record("demo", null);
        using MainWindow window = OnDiary();
        Pump(() => window.DiaryPanel.Items.Count > 0);

        DiaryItem item = window.DiaryPanel.Items.Single();
        Assert.That(item.Title, Does.StartWith("Lexus IS250, "));
        Assert.That(File.Exists(Store.FilePath), Is.False);

        Click(Button(window, "Open check-up", item));
        Pump(() => Page(window) == "Check-up");
        window.Close();
    }

    [Test]
    public async Task TwoFillUpsGiveTheFuelUse()
    {
        await Record("mine", "car-lexus-is250-2011");
        using MainWindow window = OnDiary();
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.AddFuelButton.IsEnabled);

        AddFuel(diary, "1/12/2026", "82,000", "50");
        AddFuel(diary, "8/12/2026", "82,300", "45.46");
        Pump(() => diary.Items.Count == 3);

        VehicleHistoryEntry stored = Store.LoadForVehicle(Lexus)[0];
        Assert.Multiple(() =>
        {
            Assert.That(stored.Odometer, Is.EqualTo(new Odometer(82_300, InMiles: true)));
            Assert.That(stored.Fuel, Is.EqualTo(new FuelFillUp(45.46m, IsFull: true, MissedBefore: false)));
            Assert.That(diary.FuelText, Does.Contain("30.0 mpg UK").And.Contain("300 miles"));
            Assert.That(Words(diary), Has.Some.EqualTo("45.46 litres, full tank, at 82,300 miles"));
            Assert.That(diary.Form.IsVisible, Is.False);
        });
        window.Close();
    }

    /// <summary>One window for every mistake: opening a window for each costs seconds and shows nothing more.</summary>
    [Test]
    public async Task AMistakeIsExplainedAndNothingIsStored()
    {
        (string Date, string Mileage, string Litres, string Words)[] mistakes =
        [
            ("", "82000", "50", "The date is missing."),
            ("1/13/2026", "82000", "50", "The date was not understood."),
            ("1/1/2099", "82000", "50", "The date is in the future."),
            ("1/12/2026", "", "50", "The mileage is missing."),
            ("1/12/2026", "many", "50", "The mileage was not understood."),
            ("1/12/2026", "82000", "-1", "The litres were not understood."),
        ];
        await Record("mine", "car-lexus-is250-2011");
        using MainWindow window = OnDiary();
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.AddFuelButton.IsEnabled);

        foreach ((string date, string mileage, string litres, string words) in mistakes)
        {
            AddFuel(diary, date, mileage, litres);

            Assert.That(diary.Form.ProblemText, Does.StartWith(words), words);
            Assert.That(diary.Form.IsVisible, Is.True, words);
            Assert.That(diary.Form.LitresBox.Text, Is.EqualTo(litres), "what was typed stays");
            Assert.That(File.Exists(Store.FilePath), Is.False, words);
        }

        window.Close();
    }

    [Test]
    public async Task AnEntryCanBeChangedAndIsOnlyDeletedAfterASecondClick()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2026-12-04") with { Notes = "Old words", EvidenceDigest = "kept" });
        using MainWindow window = OnDiary();
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.Items.Any(static i => i.Kind == DiaryKind.Repair));

        Click(Button(window, "Change", diary.Items.Single(static i => i.IsYours)));
        Assert.That((diary.Form.DateBox.Text, diary.Form.TitleBox.Text, diary.Form.CodesBox.Text), Is.EqualTo(("4 Dec 2026", "New coil", "P0301")));
        diary.Form.TitleBox.Text = "New coil and plug";
        Click(diary.Form.SaveButton);
        VehicleHistoryEntry changed = Store.LoadAll().Single();
        Assert.That((changed.EntryId, changed.Title, changed.Notes, changed.EvidenceDigest), Is.EqualTo(("r", "New coil and plug", "Old words", "kept")));

        Pump(() => diary.Items.Any(static i => i.Title == "New coil and plug"));
        DiaryItem item = diary.Items.Single(static i => i.IsYours);
        Click(Button(window, "Delete", item));
        Assert.That(Store.LoadAll(), Has.Count.EqualTo(1));
        Click(Button(window, "Keep it", item));
        Click(Button(window, "Delete", item));
        Click(Button(window, "Yes, delete it", item));
        Assert.That(Store.LoadAll(), Is.Empty);
        window.Close();
    }

    [Test]
    public async Task ARepairOpensTheComparisonOfTheReadingsAroundIt()
    {
        await Record("before", "car-lexus-is250-2011");
        await Record("after", "car-lexus-is250-2011");
        string today = CarDiary.ForStorage(DateOnly.FromDateTime(DateTime.Now));
        Store.Upsert(Repair("r", today));
        using MainWindow window = OnDiary();
        Pump(() => window.DiaryPanel.Items.Count == 3);

        Click(Button(window, "Compare before and after", window.DiaryPanel.Items.Single(static i => i.IsYours)));
        Pump(() => Page(window).StartsWith("History", StringComparison.Ordinal) && window.DiaryIsIdle);
        Assert.That(((SessionReference)Find<ComboBox>(window, "CompareSessionASelector").SelectedItem).SessionId, Is.EqualTo("before"));
        Assert.That(((SessionReference)Find<ComboBox>(window, "CompareSessionBSelector").SelectedItem).SessionId, Is.EqualTo("after"));
        Assert.That(Find<DataGrid>(window, "SessionCompareStatsGrid").Items, Is.Not.Empty);

        Click(Find<Button>(window, "ReturnButton"));
        Assert.That(Page(window), Is.EqualTo("Diary"));
        Assert.That(_errors, Is.Empty);
        window.Close();
    }

    [Test]
    public async Task ARepairWithoutReadingsSaysWhyItCannotBeCompared()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2020-01-01"));
        using MainWindow window = OnDiary();
        Pump(() => window.DiaryPanel.Items.Count == 2);

        Assert.That(Button(window, "Compare before and after", window.DiaryPanel.Items.Single(static i => i.IsYours)).IsEnabled, Is.False);
        Assert.That(Words(window.DiaryPanel), Has.Some.EqualTo("There is no reading before this repair."));
        window.Close();
    }

    [Test]
    public async Task TheDiaryIsInAReportOnlyAfterATick()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2026-12-04"));
        string reports = Path.Combine(_directory, "reports");
        Directory.CreateDirectory(reports);
        var opened = new List<string>();
        using MainWindow window = OnDiary();
        window.PickReportParent = () => reports;
        window.OpenReportFolder = opened.Add;
        Pump(() => window.DiaryPanel.Items.Count == 2);
        Click(Button(window, "Open check-up", window.DiaryPanel.Items.Single(static i => !i.IsYours)));
        Pump(() => Page(window) == "Check-up");

        Assert.That(window.DiaryPanel.InReportsBox.IsChecked, Is.False);
        await Export(window, opened, 1);
        Assert.That(File.Exists(Path.Combine(opened[0], "diary.csv")), Is.False);

        window.DiaryPanel.InReportsBox.IsChecked = true;
        await Export(window, opened, 2);
        Assert.That(File.ReadAllText(Path.Combine(opened[1], "diary.csv")), Does.Contain("New coil"));

        File.WriteAllText(Store.FilePath, "damaged");
        await Export(window, opened, 3);
        Assert.That(File.Exists(Path.Combine(opened[2], "diary.csv")), Is.False);
        Assert.That(Find<TextBlock>(window, "FooterStatusText").Text, Does.EndWith("Your diary is not in it, because the diary file could not be read."));
        window.Close();
    }

    [Test]
    public async Task TheDiaryCanBeSavedAsATable()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2026-12-04"));
        string file = Path.Combine(_directory, "my diary.csv");
        using MainWindow window = OnDiary();
        window.PickDiaryFile = _ => file;
        Pump(() => window.DiaryPanel.Items.Count == 2);

        Click(window.DiaryPanel.SaveTableButton);
        Assert.That(File.ReadAllLines(file), Has.Length.EqualTo(3));

        window.PickDiaryFile = _ => _directory; // Not a file.
        Click(window.DiaryPanel.SaveTableButton);
        Assert.That(_errors, Has.Count.EqualTo(1));
        window.Close();
    }

    [TestCase(LocalVehicleHistoryStore.MaxEntries - 40, "Your diary has room for 40 more entries.")]
    [TestCase(LocalVehicleHistoryStore.MaxEntries, "Your diary is full.")]
    [Category("Slow")]
    public async Task AFullDiaryIsSaidBeforeItHurts(int count, string words)
    {
        await Record("mine", "car-lexus-is250-2011");
        File.WriteAllText(Store.FilePath, System.Text.Json.JsonSerializer.Serialize(
            Enumerable.Range(0, count).Select(static i => Repair("r" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), "2026-01-04"))));
        using MainWindow window = OnDiary();
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.Items.Count > count);
        Assert.That(Words(diary), Has.Some.StartsWith(words));
        Assert.That(All<Button>(diary).Count(static b => b.Content is "Change"), Is.LessThanOrEqualTo(100), "a long diary opens quickly");
        Click(diary.ShowMoreButton);
        Assert.That(All<Button>(diary).Count(static b => b.Content is "Change"), Is.GreaterThan(100));

        if (count == LocalVehicleHistoryStore.MaxEntries)
        {
            AddFuel(diary, "1/12/2026", "82000", "50");
            Assert.That(diary.Form.ProblemText, Does.StartWith("Your diary is full."));
            Assert.That(Store.LoadAll(), Has.Count.EqualTo(count));
        }

        window.Close();
    }

    [Test]
    public async Task ADamagedDiaryFileIsSaidAndLeftAlone()
    {
        await Record("mine", "car-lexus-is250-2011");
        File.WriteAllText(Store.FilePath, "damaged");
        using MainWindow window = OnDiary();
        Pump(() => window.DiaryPanel.Items.Count == 1);

        Assert.That(Words(window.DiaryPanel), Has.Some.StartsWith("The diary file is damaged"));
        Assert.That(window.DiaryPanel.AddFuelButton.IsEnabled, Is.False);
        Assert.That(File.ReadAllText(Store.FilePath), Is.EqualTo("damaged"));
        window.Close();
    }

    [Test]
    public async Task ItWorksWithTheKeyboardAndWithLargeText()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2026-12-04"));
        Store.Upsert(Repair("r2", "2026-12-05"));
        using MainWindow window = OnDiary();
        window.FontSize = 24;
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.Items.Count == 3);
        window.UpdateLayout();
        double width = ((FrameworkElement)((ScrollViewer)diary.Content).Content).ActualWidth;
        Click(diary.AddRepairButton);
        window.UpdateLayout();

        Control[] controls = [.. All<Control>(diary).Where(static c => c is ButtonBase or TextBox or ComboBox && c.IsVisible)];
        Assert.Multiple(() =>
        {
            Assert.That(controls.Select(static c => AutomationProperties.GetName(c) is { Length: > 0 } name ? name : (c as ContentControl)?.Content as string), Is.Unique.And.All.Not.Null);
            Assert.That(controls.Where(static c => !c.Focusable || !c.IsTabStop), Is.Empty);
            Assert.That(((FrameworkElement)((ScrollViewer)diary.Content).Content).ActualWidth, Is.EqualTo(width).Within(1), "nothing jumps when the form opens");
            foreach (Control control in controls)
            {
                Assert.That(control.TransformToAncestor(diary).Transform(new Point(control.ActualWidth, 0)).X, Is.LessThanOrEqualTo(diary.ActualWidth), AutomationProperties.GetName(control));
            }
        });
        window.Close();
    }

    [Test]
    public async Task ACarLabelIsStoredAndTheDiaryCanBeFilteredByIt()
    {
        await Record("mine", "car-lexus-is250-2011");
        Store.Upsert(Repair("r", "2026-12-04") with { GarageSlotId = "red" });
        using MainWindow window = OnDiary();
        DiaryView diary = window.DiaryPanel;
        Pump(() => diary.Items.Count == 2);

        Click(diary.AddNoteButton);
        diary.Form.TitleBox.Text = "Washed";
        diary.Form.SlotBox.Text = "1HGCM826-33A004352";
        Click(diary.Form.SaveButton);
        Assert.That(diary.Form.ProblemText, Does.Contain("vehicle number"));
        Assert.That(Store.LoadAll(), Has.Count.EqualTo(1));

        diary.Form.SlotBox.Text = "blue";
        Click(diary.Form.SaveButton);
        Pump(() => diary.Items.Count == 3);
        Assert.That(Store.LoadAll().Single(static e => e.Title == "Washed").GarageSlotId, Is.EqualTo("blue"));

        diary.SlotBox.SelectedItem = "blue";
        Pump(() => diary.Items.Count == 2);
        Assert.That(diary.Items.Where(static i => i.IsYours).Select(static i => i.Title), Is.EquivalentTo("Washed".Split(' ')));
        window.Close();
    }

    private static VehicleHistoryEntry Repair(string id, string date) => new(
        id, VehicleHistoryEntry.SupportedFormatVersion, Lexus, "Lexus", VehicleHistoryEntryKind.RepairEvent, "User Entry (unverified)", null, date, "New coil", string.Empty,
        null, null, null, ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, ["P0301"], "2026-12-04 00:00:00 UTC");

    private static void AddFuel(DiaryView diary, string date, string mileage, string litres)
    {
        Click(diary.AddFuelButton);
        Assert.That(DiaryInput.Date(diary.Form.DateBox.Text), Is.EqualTo(DateOnly.FromDateTime(DateTime.Now)), "today is filled in");
        diary.Form.DateBox.Text = date;
        diary.Form.MileageBox.Text = mileage;
        diary.Form.LitresBox.Text = litres;
        Click(diary.Form.SaveButton);
    }

    private static async Task Export(MainWindow window, List<string> opened, int count)
    {
        await window.ExportReportAsync();
        Assert.That(opened, Has.Count.EqualTo(count));
    }

    private MainWindow OnDiary()
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Store.FilePath))
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
            MyCars = new MyCarFolder(Path.Combine(_directory, "cars")),
            ErrorNotifier = (_, message) => _errors.Add(message),
        };
        foreach (string file in new[] { "Workbench.xaml", "Themes/LightTokens.xaml" })
        {
            window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/OpenVehicleLab.Desktop;component/{file}", UriKind.Relative) });
        }

        window.BeginAtStart(new UiPreferences(Path.Combine(_directory, "ui-preferences.json")), CarFolder);
        window.Show();
        Click(window.StartPanel.DiaryButton);
        Assert.That(Page(window), Is.EqualTo("Diary"));
        Pump(() => window.DiaryIsIdle);
        return window;
    }

    private static string Page(MainWindow window) => (string)((TabItem)Find<TabControl>(window, "MainTabs").SelectedItem).Header;

    private static T Find<T>(MainWindow window, string name)
        where T : class => (T)window.FindName(name);

    private static Button Button(MainWindow window, string text, DiaryItem item) =>
        All<Button>(window.DiaryPanel).Single(b => b.Content is string content && content == text && ReferenceEquals(b.Tag, item));

    private static string[] Words(DependencyObject root) => [.. All<TextBlock>(root).Select(static t => t.Text)];

    private static IEnumerable<T> All<T>(DependencyObject root) => LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
        .SelectMany(static child => (child is T found ? (IEnumerable<T>)[found] : []).Concat(All<T>(child)));

    private static void Click(Button button)
    {
        Assert.That(button.IsEnabled, Is.True, $"{button.Content}");
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private async Task Record(string id, string? scenario)
    {
        await using var inner = new SyntheticObdDiagnosticSource();
        await using IObservationSource source = scenario is null ? inner : new HardwareLikeSource(inner, scenario, complete: true);
        await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(CarFolder), RecordingOptions.Default, id, CancellationToken.None).ConfigureAwait(true);
    }

    private static void Pump(Func<bool> done)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!done() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }

        Assert.That(done(), Is.True);
    }
}
