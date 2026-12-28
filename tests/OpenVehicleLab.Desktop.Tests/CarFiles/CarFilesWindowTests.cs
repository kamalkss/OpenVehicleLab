using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.CarFiles;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.CarFiles;

/// <summary>A recording chooses its car, and the person's own files are shown as their own words.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CarFilesWindowTests
{
    private const string Lexus = "lexus-is250-2011";
    private const string CrV = "honda-crv-2015";
    private const string Limits = """
        {"formatVersion":"ovl.rule-thresholds.v1","thresholds":[
          {"ruleId":"R8","thresholdName":"min_running_voltage","value":13,"unit":"V","source":"Invented Handbook","citation":"page 1"}]}
        """;

    private readonly List<string> _opened = [];
    private readonly List<string> _errors = [];
    private string _directory = string.Empty;

    private string Workspace => Path.Combine(_directory, "work");

    private string Cars => Path.Combine(_directory, "cars");

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void CreateDirectory()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _opened.Clear();
        _errors.Clear();
        _directory = Directory.CreateTempSubdirectory("ovl-carfiles-").FullName;
        Directory.CreateDirectory(Workspace);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void TheHelpShowsTheShapeOfLimitsWithoutAnyUsableLimit()
    {
        string folder = new MyCarFolder(Cars).Prepare(CarKnowledge.Cars.Single(static c => c.Car!.Id == Lexus).Car!);
        string help = File.ReadAllText(Path.Combine(folder, "HOW-TO.txt"));
        string skeleton = help[help.LastIndexOf("\n{", StringComparison.Ordinal)..(help.LastIndexOf("\n}", StringComparison.Ordinal) + 2)];

        Assert.That(skeleton, Does.Contain(RuleThresholdPackLoader.FormatVersion).And.Contain("\"citation\"").And.Contain("\"source\""));
        Assert.That(RuleThresholdPackLoader.LoadFromJson(skeleton).IsValid, Is.False, "a copied skeleton must never work as a limit");
        Assert.That(File.Exists(Path.Combine(folder, MyCarFolder.LimitsFile)), Is.False);
    }

    [Test]
    [Category("Slow")]
    public async Task ARecordingChoosesItsCarAndTheNextOneDoesNotKeepIt()
    {
        await Record("one", "car-" + Lexus);
        await Record("two", "car-" + CrV);
        await Record("three", "bench-pretend-" + Lexus);
        using MainWindow window = Window();
        window.Show();
        Assert.That(Text(window, "ChoiceText"), Does.StartWith("Choose your car"));

        Open(window, "one");
        Assert.That(Shown(window), Is.EqualTo(Lexus));
        Assert.That(((TextBox)window.FindName("VehicleEngineBox")).Text, Is.EqualTo("4GR-FSE"));
        Assert.That(((CheckBox)window.FindName("VehicleVerifiedCheck")).IsChecked, Is.False);
        Assert.That(Text(window, "ChoiceText"), Is.EqualTo("Chosen by the open recording."));
        Assert.That(Text(window, "FactsText"), Does.Contain("Engine: 4GR-FSE (expected, not confirmed on the car)"));

        Open(window, "two");
        Assert.That(Shown(window), Is.EqualTo(CrV));
        Open(window, "three");
        Assert.That(Shown(window), Is.EqualTo("unknown"), "a desk test is not a car, and the last car must not stay");
        window.Close();
    }

    [Test]
    public async Task YouCanCorrectTheCarOfTheOpenRecording()
    {
        await Record("one", "car-" + Lexus);
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");

        Choice(window).SelectedItem = CarKnowledge.Cars.Single(static c => c.Car!.Id == "honda-civic-2008-uk").Car;
        Pump(window, () => Shown(window) == "honda-civic-2008-uk");

        Assert.That(Text(window, "ChoiceText"), Is.EqualTo("Chosen by you."));
        Assert.That(Text(window, "FactsText"), Does.Contain("only over Bluetooth LE"));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public async Task YourNoteStandsBelowTheBuiltInTextAndSaysWhoseItIs()
    {
        await Record("one", "car-" + Lexus);
        string code = "P0171";
        Own(Lexus, MyCarFolder.NotesFile, $$"""{"formatVersion":"ovl.my-car.v1","car":"{{Lexus}}","notes":"New battery","faults":[{"code":"{{code}}","note":"Since the filter change"}]}""");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        Assert.That(Text(window, "NotesText"), Does.Contain("New battery").And.Contain("P0171: Since the filter change"));

        ((TextBox)window.FindName("ManualDtcInput")).Text = code;
        Click((Button)window.FindName("AddManualDtcButton"));
        Pump(window, () => window.ManualCodes.Contains(code) && ((FrameworkElement)window.FindName("Monitor")).IsEnabled);
        var grid = (DataGrid)window.FindName("FaultCodesGrid");
        grid.SelectedItem = grid.Items.Cast<FaultCodeRow>().First(r => r.DisplayCode == code);
        string body = ((TextBlock)window.FindName("DtcDetailBody")).Text;
        Assert.That(body.IndexOf("Your own note (not checked by the app)", StringComparison.Ordinal), Is.GreaterThan(body.IndexOf("Code Definition", StringComparison.Ordinal)));
        Assert.That(body, Does.Contain("Since the filter change"));

        string reports = Directory.CreateDirectory(Path.Combine(_directory, "reports")).FullName;
        window.PickReportParent = () => reports;
        Click((Button)window.FindName("ExportReportButton"));
        Pump(window, () => _opened.Count == 1);
        string exported = string.Concat(Directory.GetFiles(_opened[0]).Select(File.ReadAllText));
        Assert.That(exported, Is.Not.Empty.And.Not.Contain("filter change").And.Not.Contain("New battery"), "your notes stay on this PC");
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public async Task ASelectedSensorIsExplainedWithItsSourcesAndYourNote()
    {
        await Record("one", "car-" + Lexus);
        Own(Lexus, MyCarFolder.NotesFile, $$"""{"formatVersion":"ovl.my-car.v1","car":"{{Lexus}}","sensors":[{"id":"obd.coolant_temp","note":"New thermostat"}]}""");
        using MainWindow window = Window();
        window.Show();
        var text = (TextBlock)window.FindName("SensorMeaningText");
        Open(window, "one");
        var grid = (DataGrid)window.FindName("SensorsGrid");
        grid.SelectedItem = null;
        Assert.That(text.Text, Is.EqualTo("Select a sensor to see what it means."));

        grid.SelectedItem = grid.Items.Cast<DiagnosticSensorCatalogRow>().First(static r => r.SignalId == "obd.coolant_temp");
        SensorInfo coolant = CarKnowledge.General.Sensor("obd.coolant_temp")!;
        Assert.That(text.Text, Does.StartWith(coolant.Name).And.Contain(coolant.Meaning).And.Contain("Why it matters").And.Contain(coolant.WhyItMatters));
        Assert.That(text.Text, Does.Contain("Wikipedia: OBD-II PIDs").And.Contain("Your own note (not checked by the app)").And.Contain("New thermostat"));

        grid.SelectedItem = grid.Items.Cast<DiagnosticSensorCatalogRow>().First(static r => r.SignalId == "obd.engine_speed");
        Assert.That(text.Text, Does.StartWith("Engine speed").And.Not.Contain("New thermostat"));
        Assert.That(MainWindow.SensorMeaning(CarKnowledge.General, "obd.pid_0x14", null), Does.Contain("No explanation is stored for this value"));
        Assert.That(MainWindow.SensorMeaning(CarKnowledge.General, "obd.catalyst_temp_bank1_sensor1", null), Does.Contain("How this value is made: usually estimated"));
        Assert.That(MainWindow.SensorMeaning(CarKnowledge.General, "obd.engine_oil_temp", null), Does.Contain("How this value is made: not known"));
        window.Close();
    }

    [Test]
    public async Task AWrongFileIsExplainedAndCanBeReadAgain()
    {
        await Record("one", "car-" + Lexus);
        Own(Lexus, MyCarFolder.NotesFile, "{\n\"formatVersion\" \"x\"}");
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        Assert.That(Text(window, "NotesText"), Does.Contain("was not used").And.Contain("line 2"));

        Own(Lexus, MyCarFolder.NotesFile, $$"""{"formatVersion":"ovl.my-car.v1","car":"{{Lexus}}","notes":"Fine now"}""");
        Click(Named<Button>(window, "ReadAgainButton"));
        Assert.That(Text(window, "NotesText"), Is.EqualTo("Fine now"));
        window.Close();
    }

    [Test]
    public async Task YourLimitsAreUsedOnlyForTheirCar()
    {
        await Record("one", "car-" + Lexus);
        await Record("two", "car-" + CrV);
        Own(Lexus, MyCarFolder.LimitsFile, Limits);
        using MainWindow window = Window();
        window.Show();

        Open(window, "one");
        Pump(window, () => Text(window, "LimitsText").Contains("In use: 'limits.json'", StringComparison.Ordinal));
        Open(window, "two");
        Assert.That(Text(window, "LimitsText"), Does.Contain("No limits loaded"));
        window.Close();
    }

    [Test]
    public async Task TheFolderButtonMakesFilesThatWorkAndNeverReplacesYours()
    {
        await Record("one", "car-" + CrV);
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");

        Click(Named<Button>(window, "FolderButton"));
        string folder = Path.Combine(Cars, CrV);
        Assert.That(_opened, Is.EqualTo(new[] { folder }));
        string notes = Path.Combine(folder, MyCarFolder.NotesFile);
        Assert.That(CarFileLoader.LoadMyCarFile(notes, CrV).Errors, Is.Empty);
        string help = File.ReadAllText(Path.Combine(folder, "HOW-TO.txt"));
        // The notes example comes first; the skeleton of the limits file, which must not work, comes after it.
        string example = help[help.IndexOf('{', StringComparison.Ordinal)..(help.LastIndexOf('}', help.IndexOf(MyCarFolder.LimitsFile, StringComparison.Ordinal)) + 1)];
        Assert.That(CarFileLoader.LoadMyCar(example, CrV).Errors, Is.Empty, "the example in the help must work");

        File.WriteAllText(notes, "mine");
        Click(Named<Button>(window, "FolderButton"));
        Assert.That(File.ReadAllText(notes), Is.EqualTo("mine"));

        window.OpenReportFolder = static _ => throw new System.ComponentModel.Win32Exception();
        Click(Named<Button>(window, "FolderButton"));
        Assert.That(_errors.Single(), Does.Contain("could not be made or opened"));
        window.Close();
    }

    [Test]
    [Category("Slow")]
    public async Task ReadingAgainDropsDeletedLimitsAndExplainsWrongOnes()
    {
        await Record("one", "car-" + Lexus);
        Own(Lexus, MyCarFolder.LimitsFile, Limits);
        using MainWindow window = Window();
        window.Show();
        Open(window, "one");
        Pump(window, () => Text(window, "LimitsText").Contains("In use", StringComparison.Ordinal));

        File.Delete(Path.Combine(Cars, Lexus, MyCarFolder.LimitsFile));
        Click(Named<Button>(window, "ReadAgainButton"));
        Pump(window, () => Text(window, "LimitsText").Contains("No limits loaded", StringComparison.Ordinal));

        Own(Lexus, MyCarFolder.LimitsFile, Limits.Replace("\"page 1\"", "\"\"", StringComparison.Ordinal));
        Click(Named<Button>(window, "ReadAgainButton"));
        Pump(window, () => Text(window, "LimitsText").Contains("Refused", StringComparison.Ordinal));
        Assert.That(Text(window, "LimitsText"), Does.Contain("citation"));
        window.Close();
    }

    private static string Shown(MainWindow window) => window.OpenRecording!.Report.VehicleProfile.ProfileId;

    private static ComboBox Choice(MainWindow window) => Named<ComboBox>(window, "CarChoice");

    private static T Named<T>(MainWindow window, string name)
        where T : class => (T)window.CarFilesPanel.FindName(name);

    private static string Text(MainWindow window, string name) => Named<TextBlock>(window, name).Text;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private void Own(string car, string file, string text)
    {
        Directory.CreateDirectory(Path.Combine(Cars, car));
        File.WriteAllText(Path.Combine(Cars, car, file), text);
    }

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
            MyCars = new MyCarFolder(Cars),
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
