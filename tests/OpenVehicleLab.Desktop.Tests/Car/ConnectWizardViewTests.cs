#if OVL_CAR
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Car;
using OpenVehicleLab.Desktop.Car.Wizard;
using OpenVehicleLab.Desktop.Sensors;
using OpenVehicleLab.Desktop.Tests.Workbench;
using OpenVehicleLab.Storage.Sqlite;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>Whole visits through the wizard, with an invented adapter behind the real opening, reading and saving code.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed partial class ConnectWizardViewTests
{
    private const int Ble = 0;
    private const int Bluetooth = 1;
    private const int Usb = 2;
    private static readonly CarLinkState[] ConnectedOnce = [CarLinkState.ReadingCar, CarLinkState.None];
    private static readonly string[] ExpectedQuestions = ["03", "07", "0A", "010C", "010D", "0600", "0900"];
    private static readonly bool[] BeforeAndDuring = [false, true];
    private static readonly PcState GoodPc = new(true, 80, false, 50L << 30, null);
    private static readonly ReadingLimits Short = new(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(700));
    private static readonly ReadingLimits Endless = new(TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromHours(1));

    private string _directory = string.Empty;
    private string _policy = string.Empty;
    private PretendAdapters _adapters = null!;
    private List<AcquisitionMonitor> _monitors = null!;
    private List<CarLinkState> _links = null!;
    private int _checkUps;
    private PcState _pc = GoodPc;
    private string? _copied;
    private Action<string> _copy = null!;
    private Dictionary<string, string> _kept = null!;
    private IReadOnlyList<GuidedTest>? _guided;

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Directory.CreateTempSubdirectory("ovl-wizard-").FullName;
        _policy = Path.Combine(_directory, OpenPolicyLocation.FileName);
        _adapters = new PretendAdapters(_policy);
        _monitors = [];
        _links = [];
        _checkUps = 0;
        _pc = GoodPc;
        _copied = null;
        _copy = text => _copied = text;
        _kept = [];
        _guided = null;
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [TestCase(Ble)]
    [TestCase(Bluetooth)]
    [TestCase(Usb)]
    public void AWholeVisit(int route) => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, route);
        await view.LookAtPcAsync();
        Press(view.NextButton);
        Press(view.FindButton);
        await view.Job;
        Choose(view);
        Assert.That(_adapters.Opened, Is.Zero, "searching and choosing connect to nothing");
        Assert.That(File.Exists(_policy), Is.False);

        PermissionPanelTests.Allow(view.Permission);
        await view.Job;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Read), view.StatusText);
        Assert.That(view.StatusText, Does.Contain("12.6 V"));
        Assert.That(_adapters.CarCommands, Is.Empty, "the car is asked nothing before Start reading");
        Assert.That(_monitors, Is.Empty);

        Press(view.StartButton);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
            Assert.That(view.ResultsText, Does.Contain("P0301").And.Contain("INCOMPLETE").And.Contain("2 with a value"));
            Assert.That(_links, Is.EqualTo(ConnectedOnce));
            Assert.That(_checkUps, Is.EqualTo(1), "the check-up opens after the reading");
            Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened).And.EqualTo(2), "one check and one reading, both closed");
            Assert.That(_adapters.CarCommands, Is.SupersetOf(ExpectedQuestions));
            Assert.That(_adapters.Commands, Has.No.Member("04").And.No.Member("0902").And.No.Member("ATSP0"));
        });
        CompletenessStatus completeness = await ReadAsync(static r => r.Header.Completeness);
        Assert.That(completeness, Is.EqualTo(CompletenessStatus.Incomplete));

        Press(view.FinishButton);
        Assert.That(view.TitleText, Does.Contain("Unplug"));
        Assert.That(view.Permission.Visibility, Is.EqualTo(Visibility.Visible));
        PermissionPanelTests.Click(view.Permission.RemoveButton);
        Assert.That(OpenPolicy.Load(_policy).Grants, Is.Empty);

        Press(view.NewVisitButton);
        await Settle(view);
        Press(view.NextButton);
        Assert.That(view.Adapters.Items.Count, Is.Zero, "the adapter is confirmed again on each visit");
    });

    [TestCase(Ble, "Bluetooth LE, service FFF0")]
    [TestCase(Bluetooth, "Connection: Bluetooth")]
    [TestCase(Usb, "USB, 115200 baud")]
    public void TheAdapterReportHasSpeedAndCountsButNothingPrivate(int route, string connection) => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, route);
        Assert.That(view.CopyReportButton.Visibility, Is.EqualTo(Visibility.Collapsed), "there is nothing to report yet");
        await Found(view);
        Choose(view);
        PermissionPanelTests.Allow(view.Permission);
        await view.Job;

        string afterCheck = Copied(view);
        Assert.That(afterCheck, Does.Contain(connection).And.Contain("It calls itself: ELM327 v1.5").And.Contain("12.6 V")
            .And.Contain("ATZ ").And.Contain("The car was not read").And.Contain("none noted"));

        Press(view.StartButton);
        await view.Job;

        string afterReading = Copied(view);
        Assert.That(afterReading, Does.Contain("answers per second").And.Contain("Typical reply:").And.Contain("Answered:").And.Contain("No data:")
            .And.Contain("It calls itself: ELM327 v1.5").And.Not.Contain("The connection was lost"));
        Assert.That(afterReading, Does.Contain("Went back to one value in a question"), "this pretend adapter answers no shared question");
        string session = _monitors[^1].LifecycleController.GetSnapshot().ActiveSessionId!;
        foreach (string secret in new[] { "0A1B2C3D4E5F", "SYNTHFT1", session, _directory, Environment.UserName, "COM5", "COM7", route == Usb ? "SYNTH" : "OBDII" })
        {
            Assert.That(afterReading, Does.Not.Contain(secret));
        }

        Assert.That(_kept[session], Is.EqualTo(afterReading), "the exported report gets the same text");
        view.IncludeName.IsChecked = true;
        Assert.That(Copied(view), Does.Contain(route == Usb ? "USB adapter on COM5" : "OBDII"));
        Assert.That(_kept[session], Is.EqualTo(Copied(view)));

        Press(view.FinishButton);
        Press(view.NewVisitButton);
        Assert.That(view.CopyReportButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(view.IncludeName.IsChecked, Is.False, "a new visit asks again");
    });

    [Test]
    public void AFailedSearchCheckOrReadingIsInTheReport() => RunStaWpfTest(async () =>
    {
        _adapters.BluetoothIsOff = true;
        using ConnectWizardView view = View(Short, Ble);
        await Found(view);
        Assert.That(Copied(view), Does.Contain("Bluetooth is off.").And.Contain("Next: Switch Bluetooth on"));

        _adapters.BluetoothIsOff = false;
        Press(view.FindButton);
        await view.Job;
        Choose(view);
        _adapters.LoseOn = "ATI";
        PermissionPanelTests.Allow(view.Permission);
        await view.Job;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Allow));
        Assert.That(Copied(view), Does.Contain("Check the adapter:").And.Contain("ATZ ").And.Contain("Close phone apps").And.Contain("The connection was lost."));
        Assert.That(view.StatusText, Does.Contain("Close phone apps"), "the person sees it too");

        Press(view.CheckButton);
        await view.Job;
        _adapters.LoseOn = "0100";
        Press(view.StartButton);
        await view.Job;
        Assert.That(Copied(view), Does.Contain("Connect to the car:").And.Contain("ignition").And.Contain("Questions to the car: 1"));

        _adapters.LoseOn = "010D";
        Press(view.StartButton);
        await view.Job;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
        Assert.That(Copied(view), Does.Contain("Read the car:").And.Contain("sits firmly"));
    });

    [Test]
    public void ARefusalAndAStopAreInTheReport() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Short);
        File.Delete(_policy);
        Press(view.StartButton);
        await view.Job;
        Assert.That(Copied(view), Does.Contain("Next: Nothing was opened, because there is no permission"));

        _adapters.HangOnConnect = true;
        PermissionPanelTests.Allow(view.Permission);
        await Until(() => _adapters.Opened > 1);
        Assert.That(view.CopyReportButton.IsEnabled, Is.False, "not while something runs");
        await StopNow(view);
        Assert.That(Copied(view), Does.Contain("Check the adapter: Stopped by hand"));
    });

    [Test]
    public void AStoppedFirstSearchCanBeReported() => RunStaWpfTest(async () =>
    {
        _adapters.HangOnSearch = true;
        using ConnectWizardView view = View(Short, Ble);
        await view.LookAtPcAsync();
        Press(view.NextButton);
        Press(view.FindButton);
        await StopNow(view);
        Assert.That(Copied(view), Does.Contain("Search: Stopped by hand"));
    });

    [Test]
    public void AClipboardThatIsBusyIsSaidAndNotFatal() => RunStaWpfTest(async () =>
    {
        _copy = static _ => throw System.Runtime.InteropServices.Marshal.GetExceptionForHR(unchecked((int)0x800401D0))!;
        using ConnectWizardView view = View(Short, Ble);
        await Found(view);
        Press(view.CopyReportButton);
        Assert.That(view.NoteText, Does.Contain("could not be copied"));
    });

    [Test]
    public void TheThreeWaysAreSearchedTogetherAndTheLikelyOnesComeFirst() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, Ble, Bluetooth, Usb);
        await Found(view);

        string[] rows = Rows(view);
        Assert.That(rows, Has.Length.EqualTo(4), string.Join('|', rows));
        Assert.That(rows[..2], Has.All.Contain("OBDII"));
        Assert.That(string.Concat(rows), Does.Contain("Neighbour TV").And.Contain("COM5").And.Not.Contain("phone").And.Not.Contain("0A1B2C"));
        Assert.That(view.Adapters.SelectedItem, Is.Null, "with two likely ones the person chooses");
        Assert.That(view.UseButton.IsEnabled, Is.False);
    });

    [Test]
    public void BluetoothOffStillFindsTheUsbAdapter() => RunStaWpfTest(async () =>
    {
        _adapters.BluetoothIsOff = true;
        using ConnectWizardView view = View(Short, Ble, Bluetooth, Usb);
        await Found(view);

        Assert.That(Rows(view), Has.Length.EqualTo(1));
        Assert.That(view.StatusText, Does.Contain("Bluetooth LE: Bluetooth is off.").And.Contain("Bluetooth: Bluetooth is off."));
    });

    [Test]
    public void ALowBatteryStopsBeforeTheCarIsAsked() => RunStaWpfTest(async () =>
    {
        _adapters.Volts = "10.8V";
        using ConnectWizardView view = View(Short, Ble);
        await Found(view);
        Choose(view);

        PermissionPanelTests.Allow(view.Permission);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Allow));
            Assert.That(view.StatusText, Does.Contain("10.8 V").And.Contain("does not start"));
            Assert.That(view.StartButton.IsEnabled, Is.False);
            Assert.That(_adapters.CarCommands, Is.Empty);
        });

        _adapters.Volts = "11.2V";
        Press(view.CheckButton);
        await view.Job;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Read), "after charging, a new check lets it go on");
    });

    [Test]
    [Category("Slow")] // waits for the adapter's second voltage, 15 s later; the rule itself is in ConnectWizardModelTests
    public void ABatteryThatFallsDuringAReadingStopsAndSavesIt() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Endless);
        _adapters.Volts = "10.8V"; // the adapter is asked at the start and 15 s later

        Press(view.StartButton);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
            Assert.That(view.ResultsText, Does.Contain("below 11.0 V"));
            Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
        });
    });

    [Test]
    public void ARefusedOpenGoesBackToAllowAndOpensNothing() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Short);
        int opened = _adapters.Opened;
        File.Delete(_policy);

        Press(view.StartButton);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Allow));
            Assert.That(view.Permission.IsAsking);
            Assert.That(view.Permission.AdviceText, Does.Contain("Nothing was opened"));
            Assert.That(_adapters.Opened, Is.EqualTo(opened));
            Assert.That(_adapters.CarCommands, Is.Empty);
            Assert.That(_links, Has.No.Member(CarLinkState.ReadingCar));
        });
    });

    [Test]
    public void ALostLinkIsSavedNeverReconnectsAndTheSecondOneEndsTheVisit() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Endless);
        _adapters.LoseOn = "010D";

        Press(view.StartButton);
        await view.Job;

        int opened = _adapters.Opened;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
        Assert.That(view.ResultsText, Does.Contain("lost").And.Contain("does not connect again by itself").And.Contain("P0301"));
        Assert.That(_checkUps, Is.Zero, "the reason must be seen first");
        Press(view.CheckUpButton);
        Assert.That(_checkUps, Is.EqualTo(1));
        Assert.That(view.EngineButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        await Task.Delay(400);
        Assert.That(_adapters.Opened, Is.EqualTo(opened), "only a click connects again");

        Press(view.RepeatButton);
        _adapters.LoseOn = "010D";
        Press(view.StartButton);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.TitleText, Is.EqualTo("This visit is over"));
            Assert.That(view.ResultsText, Does.Contain("twice"));
            foreach (Button button in new[] { view.StartButton, view.RepeatButton, view.EngineButton })
            {
                Assert.That(button.IsEnabled, Is.False, button.Content.ToString());
                Assert.That(button.Visibility, Is.EqualTo(Visibility.Collapsed));
            }

            Assert.That(view.FinishButton.IsEnabled);
            Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
        });
    });

    [Test]
    public void WithTheEngineRunningItReadsForItsOwnTimeAfterAnotherClick() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Short);
        Press(view.StartButton);
        await view.Job;

        Press(view.EngineButton);
        Assert.That(view.TitleText, Does.Contain("engine running"));
        Assert.That(_monitors, Has.Count.EqualTo(1), "nothing connects before the click");
        Press(view.StartButton);
        await view.Job;

        Assert.That(_monitors, Has.Count.EqualTo(2));
        Assert.That(view.ResultsText, Does.Contain("The time for one reading is over"));
    });

    [Test]
    public void StopEndsASearch() => RunStaWpfTest(async () =>
    {
        _adapters.HangOnSearch = true;
        using ConnectWizardView view = View(Short, Ble);
        await view.LookAtPcAsync();
        Assert.That(view.StopButton.IsEnabled, Is.False, "nothing runs");
        Press(view.NextButton);
        Press(view.FindButton);

        await StopNow(view);

        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Find));
        Assert.That(view.FindButton.IsEnabled);
    });

    [Test]
    public void StopEndsACheckAndClosesItsLink() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, Ble);
        await Found(view);
        Choose(view);
        _adapters.HangOnConnect = true;
        PermissionPanelTests.Allow(view.Permission);
        await Until(() => _adapters.Opened == 1);

        await StopNow(view);

        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Allow));
        Assert.That(_adapters.Closed, Is.EqualTo(1));
    });

    [Test]
    public void StopEndsAConnectionThatIsStillBeingMade() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Short);
        _adapters.HangOnConnect = true;
        Press(view.StartButton);
        await Until(() => _adapters.Opened == 2);

        await StopNow(view);

        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Read));
        Assert.That(_adapters.CarCommands, Is.Empty);
        await Until(() => _adapters.Closed == 2);
    });

    [Test]
    public void StopDuringAReadingSavesItAndDisconnects() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Endless);
        Press(view.StartButton);
        await Until(() => _adapters.CarCommands.Count(static c => c == "010C") > 3);
        Assert.That(view.StatusText, Does.Contain("Reading for"));
        Assert.That(view.MarkButton.Visibility, Is.EqualTo(Visibility.Visible));
        Press(view.MarkButton);
        Assert.That(view.MarkButton.Content, Is.EqualTo("Mark event (1)"));

        Press(view.StopButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
            Assert.That(view.ResultsText, Does.Contain("You stopped the reading").And.Contain("P0301").And.Contain("do not read again"));
            Assert.That(_adapters.Closed, Is.EqualTo(2));
            Assert.That(view.StopButton.IsEnabled, Is.False);
            Assert.That(view.MarkButton.Visibility, Is.Not.EqualTo(Visibility.Visible));
            Assert.That(_links, Is.EqualTo(ConnectedOnce));
        });
    });

    /// <summary>The Simple view shows the same reading as cards. Changing the view asks the car nothing and stops nothing.</summary>
    [Test]
    public void LiveValuesAreCardsInTheSimpleView() => RunStaWpfTest(async () =>
    {
        WorkbenchIntegrationTests.EnsureApplication();
        using ConnectWizardView view = await Checked(Endless);
        var window = new Window { Content = view, Width = 1000, Height = 700, Left = -10000, ShowInTaskbar = false };
        window.Show();
        view.UseCards(true);
        Press(view.StartButton);
        await Until(() => view.LiveCards?.Cards.Any(static c => c.Card is { SignalId: "obd.engine_speed", Value: not null }) == true);
        window.UpdateLayout();

        SensorCard speed = view.LiveCards!.Cards.First(static c => c.Card.SignalId == "obd.engine_speed").Card;
        Assert.Multiple(() =>
        {
            Assert.That(view.LiveCards.IsVisible, Is.True);
            Assert.That(view.Monitor!.IsVisible, Is.False);
            Assert.That(speed.Age, Does.EndWith("s ago"));
            Assert.That((speed.Unit, speed.Group), Is.EqualTo(("rpm", SensorGroup.Engine)));
            Assert.That(speed.Lowest, Is.Not.Null);
        });

        view.UseCards(false);
        Assert.That(view.LiveCards.IsVisible, Is.False);
        Assert.That(view.Monitor!.IsVisible, Is.True);
        Assert.That(view.Monitor.IsConnected, Is.True);
        await StopNow(view);
        Assert.That(_links, Is.EqualTo(ConnectedOnce));
        window.Close();
    });

    [Test]
    public void AProblemOnThisPcOrABlockedCarHoldsItOnTheFirstPage() => RunStaWpfTest(async () =>
    {
        _pc = GoodPc with { FolderProblem = "no access" };
        using ConnectWizardView view = View(Short, Ble);
        Assert.That(view.NextButton.IsEnabled, Is.False, "not before this PC was looked at");
        await view.LookAtPcAsync();
        Assert.That(view.NextButton.IsEnabled, Is.False);
        Assert.That(view.PcText, Does.Contain("Fix this first").And.Contain("no access"));

        _pc = GoodPc;
        PermissionPanelTests.Click(view.RecheckButton);
        await Settle(view);
        Assert.That(view.NextButton.IsEnabled);
        using ConnectWizardView serialOnly = View(Short, Bluetooth);
        await serialOnly.LookAtPcAsync();
        serialOnly.Cars.SelectedItem = CarProfile.HondaCivic;
        Assert.That(serialOnly.NextButton.IsEnabled, Is.False, "a serial Bluetooth adapter does not look for the connection type");
    });

    [Test]
    public void TheMakeGroupIsAskedOnlyForTheCarOfAnyMakeAndTravelsWithIt() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, Ble, Bluetooth, Usb);
        await view.LookAtPcAsync();
        Assert.That(view.MakeGroup.Visibility, Is.EqualTo(Visibility.Collapsed));

        view.Cars.SelectedItem = CarProfile.GenericObd;
        view.MakeGroup.SelectedIndex = (int)CarBrandFamily.Vag;

        Assert.Multiple(() =>
        {
            Assert.That(view.MakeGroup.Visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(view.NextButton.IsEnabled);
            Assert.That(view.Car, Is.EqualTo(CarProfile.GenericObd with { BrandFamily = CarBrandFamily.Vag }));
        });
    });

    [Test]
    public void TheSlowerCanSpeedIsTriedOnlyWhenThePersonTicksIt() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, Ble, Bluetooth, Usb);
        await view.LookAtPcAsync();
        view.Cars.SelectedItem = CarProfile.GenericObd;
        bool before = view.Car!.Try250Kbit;

        view.Try250.IsChecked = true;

        Assert.That((view.Try250.Visibility, before, view.Car!.Try250Kbit), Is.EqualTo((Visibility.Visible, false, true)));
    });

    [Test]
    public void ACarOfUnknownProtocolIsReadOverBluetoothLeOrUsbOnly() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = View(Short, Ble, Bluetooth, Usb);
        await view.LookAtPcAsync();
        view.Cars.SelectedItem = CarProfile.HondaCivic;
        Press(view.NextButton);
        Press(view.FindButton);
        await view.Job;
        foreach (object row in view.Adapters.Items)
        {
            view.Adapters.SelectedItem = row;
            if (row.ToString()!.Contains("Bluetooth: ", StringComparison.Ordinal))
            {
                Assert.That(view.UseButton.IsEnabled, Is.False, row.ToString());
            }
        }

        view.Adapters.SelectedItem = view.Adapters.Items[Array.FindIndex(Rows(view), static r => r.Contains("Bluetooth LE: OBDII", StringComparison.Ordinal))];
        Press(view.UseButton);
        PermissionPanelTests.Allow(view.Permission);
        await view.Job;
        Press(view.StartButton);
        await view.Job;

        Assert.Multiple(() =>
        {
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
            Assert.That(view.ResultsText, Does.Contain("P0301"));
            Assert.That(_adapters.Commands, Has.Member("ATSP6").And.No.Member("ATSP0"));
        });
    });

    [Test]
    public void ItRemembersTheCarAndNothingElse() => RunStaWpfTest(async () =>
    {
        using (ConnectWizardView first = View(Short, Ble))
        {
            await first.LookAtPcAsync();
            first.Cars.SelectedItem = CarProfile.HondaCrV;
            Press(first.NextButton);
        }

        using ConnectWizardView second = View(Short, Ble);
        Assert.That(second.Cars.SelectedItem, Is.EqualTo(CarProfile.HondaCrV));
        Assert.That(File.ReadAllText(LastCarPath), Is.EqualTo("""{"Car":"honda-crv-2015"}"""));

        File.WriteAllText(LastCarPath, "damaged");
        Assert.That(new LastCar(LastCarPath).Load(), Is.EqualTo(CarProfile.LexusIs250));
    });

    [Test]
    public void LookingAtTheFolderLeavesNothingBehind()
    {
        string folder = Path.Combine(_directory, "recordings");
        (long? free, string? problem) = PcReader.ReadFolder(folder);
        Assert.That(free, Is.GreaterThan(0));
        Assert.That(problem, Is.Null);
        Assert.That(Directory.GetFileSystemEntries(folder), Is.Empty);
        string file = Path.Combine(_directory, "a-file");
        File.WriteAllText(file, string.Empty);
        Assert.That(PcReader.ReadFolder(file).Problem, Is.Not.Null);
    }

    [Test]
    public void TheMainWindowOpensTheRecordingAndCanExportIt() => RunStaWpfTest(async () =>
    {
        MainWindow window = NewWindow();
        window.Show();
        string reports = Directory.CreateDirectory(Path.Combine(_directory, "reports")).FullName;
        window.PickReportParent = () => reports;
        window.OpenReportFolder = static _ => { };
        using ConnectWizardView view = await Checked(Short, window);

        Press(view.StartButton);
        await view.Job;

        Assert.That(view.ResultsText, Does.Contain("P0301"), view.StatusText);
        Assert.That(window.OpenRecording, Is.Not.Null);
        await window.ExportReportAsync();
        Assert.That(File.ReadAllText(Directory.GetFiles(reports, "report.html", SearchOption.AllDirectories).Single()), Does.Contain("P0301"));
        Assert.That(File.ReadAllText(Directory.GetFiles(reports, "adapter.txt", SearchOption.AllDirectories).Single()),
            Does.Contain("answers per second").And.Contain("service FFF0"));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    });

    [Test]
    public void ClosingTheWindowDuringAReadingSavesItAndClosesTheLink() => RunStaWpfTest(async () =>
    {
        MainWindow window = NewWindow();
        window.Show();
        using ConnectWizardView view = await Checked(Endless, window);
        window.CarViewShutdown = view.ShutdownAsync;
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        Press(view.StartButton);
        await Until(() => _adapters.CarCommands.Count(static c => c == "010C") > 3);

        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(view.Job.IsCompleted);
        Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
        CompletenessStatus completeness = await ReadAsync(static r => r.Header.Completeness);
        Assert.That(completeness, Is.EqualTo(CompletenessStatus.Incomplete), "saved and finished");
    });

    [Test]
    public void TheWizardComesFirstAndTheManualScreensOnlyWhenNothingRuns() => RunStaWpfTest(async () =>
    {
        _adapters.HangOnSearch = true;
        using var home = new CarHomeView(
            () => View(Short, Ble),
            () => new CarLiveView(_monitors.Add, static _ => { }, static (_, _) => { }, _adapters, _policy));
        ConnectWizardView wizard = home.Wizard!;
        await wizard.LookAtPcAsync();
        Press(wizard.NextButton);
        Press(wizard.FindButton);

        PermissionPanelTests.Click(home.SwitchButton);
        Assert.That(home.Wizard, Is.SameAs(wizard));
        Assert.That(home.NoteText, Does.Contain("Stop"));

        await StopNow(wizard);
        PermissionPanelTests.Click(home.SwitchButton);
        Assert.That(home.Manual, Is.Not.Null);
        AcquisitionMonitor manual = _monitors[^1];
        PermissionPanelTests.Click(home.SwitchButton);
        Assert.That(home.Wizard, Is.Not.Null.And.Not.SameAs(wizard));
        Assert.That(manual.IsDisposed);
    });

    [Test]
    public void WithLargeTextInASmallWindowStopStaysInViewAndKeysWork() => RunStaWpfTest(async () =>
    {
        WorkbenchIntegrationTests.EnsureApplication();
        using ConnectWizardView view = View(Endless, Ble);
        var window = new Window { Content = view, FontSize = 24, Width = 640, Height = 520, Left = -10000, ShowInTaskbar = false };
        window.Show();
        window.Activate();
        await Settle(view);
        await Found(view);
        Choose(view);
        PermissionPanelTests.Allow(view.Permission);
        await view.Job;
        foreach (bool reading in BeforeAndDuring)
        {
            if (reading)
            {
                Press(view.StartButton);
                await Until(() => _adapters.CarCommands.Count(static c => c == "010C") > 3);
            }

            window.UpdateLayout();
            Rect stop = view.StopButton.TransformToAncestor(view).TransformBounds(new Rect(view.StopButton.RenderSize));
            Assert.That(stop.Height, Is.GreaterThan(10));
            Assert.That(new Rect(view.RenderSize).Contains(stop), $"reading: {reading}, {stop} in {view.RenderSize}");
            Assert.That(view.Progress.IsVisible, Is.EqualTo(reading));
            Assert.That(view.Monitor?.IsVisible ?? false, Is.EqualTo(reading), "the live values");
            Assert.That(!reading || view.Monitor!.ActualHeight > 100, $"the live values have only {view.Monitor?.ActualHeight}");
        }

        await StopNow(view);
        foreach (Button button in Buttons(view))
        {
            Assert.That(button.IsDefault, Is.False, $"{button.Content}: Enter alone must not press it");
            Assert.That(button.Focusable && KeyboardNavigation.GetIsTabStop(button), button.Content.ToString());
        }

        window.Close();
    });

    private string LastCarPath => Path.Combine(_directory, "last-car.json");

    private string Recordings => Path.Combine(_directory, "recordings");

    private static IEnumerable<Button> Buttons(ConnectWizardView view) =>
    [
        view.StopButton, view.NextButton, view.FindButton, view.UseButton, view.CheckButton, view.StartButton, view.SensorsButton,
        view.ExportButton, view.CopyReportButton, view.EngineButton, view.RepeatButton, view.FinishButton, view.NewVisitButton, view.BackButton,
    ];

    private static string[] Rows(ConnectWizardView view) => [.. view.Adapters.Items.Cast<object>().Select(static r => r.ToString()!)];

    /// <summary>A person can only press what is shown and enabled.</summary>
    private static void Press(Button button)
    {
        Assert.That(button.Visibility, Is.EqualTo(Visibility.Visible), $"{button.Content} is not shown");
        Assert.That(button.IsEnabled, $"{button.Content} cannot be pressed");
        PermissionPanelTests.Click(button);
    }

    private string Copied(ConnectWizardView view)
    {
        _copied = null;
        Press(view.CopyReportButton);
        return _copied ?? throw new AssertionException("nothing was copied");
    }

    private static async Task StopNow(ConnectWizardView view)
    {
        Press(view.StopButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task Until(Func<bool> reached)
    {
        for (int i = 0; i < 400 && !reached(); i++)
        {
            await Task.Delay(25);
        }

        Assert.That(reached(), "it did not happen in time");
    }

    private static async Task Settle(ConnectWizardView view) =>
        await view.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Background);

    private static async Task Found(ConnectWizardView view)
    {
        await view.LookAtPcAsync();
        Press(view.NextButton);
        Press(view.FindButton);
        await view.Job;
    }

    private static void Choose(ConnectWizardView view)
    {
        view.Adapters.SelectedItem ??= view.Adapters.Items[0];
        Press(view.UseButton);
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Allow), view.StatusText);
    }

    private async Task<ConnectWizardView> Checked(ReadingLimits limits, MainWindow? window = null)
    {
        ConnectWizardView view = View(limits, window, Ble);
        await Found(view);
        Choose(view);
        PermissionPanelTests.Allow(view.Permission);
        await view.Job;
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Read), view.StatusText);
        return view;
    }

    private ConnectWizardView View(ReadingLimits limits, params int[] routes) => View(limits, null, routes);

    private ConnectWizardView View(ReadingLimits limits, MainWindow? window, params int[] routes)
    {
        IAdapterRoute[] all = [_adapters.Ble, _adapters.Bluetooth, _adapters.Usb];
        WizardHost? real = window?.NewWizardHost();
        return new ConnectWizardView(
            [.. routes.Select(r => all[r])],
            PermissionPanel.For(_policy),
            new WizardHost
            {
                TestResults = new LocalGuidedTestStore(TestsFile),
                MonitorCreated = monitor =>
                {
                    real?.MonitorCreated(monitor);
                    monitor.SetWorkspaceRoot(Recordings);
                    _monitors.Add(monitor);
                },
                LinkChanged = state =>
                {
                    real?.LinkChanged(state);
                    _links.Add(state);
                },
                OpenRecording = real?.OpenRecording ?? OpenAsync,
                ShowSensors = static () => { },
                ShowCheckUp = () =>
                {
                    real?.ShowCheckUp();
                    _checkUps++;
                },
                ExportReport = static () => Task.CompletedTask,
                CopyText = text => _copy(text),
                KeepAdapterReport = (session, text) =>
                {
                    real?.KeepAdapterReport(session, text);
                    _kept[session] = text;
                },
                KeepGuidedResult = real?.KeepGuidedResult,
                ReadPc = () => Task.FromResult(_pc),
                LastCar = new LastCar(LastCarPath),
                NewCards = real?.NewCards ?? (static _ => new SensorCardsView()),
            },
            limits,
            _guided);
    }

    private static async Task<SessionOverview?> OpenAsync(string workspace, string sessionId)
    {
        var store = new SqliteSessionStore(workspace);
        return (await Task.Run(() => SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync(sessionId, cancellationToken: token)))).Overview();
    }

    private async Task<T> ReadAsync<T>(Func<Core.Replay.ICommittedEvidenceReader, T> read)
    {
        string session = _monitors[^1].LifecycleController.GetSnapshot().ActiveSessionId!;
        await using Core.Replay.ICommittedEvidenceReader reader = await new SqliteSessionStore(Recordings).OpenTerminalSnapshotAsync(session);
        Assert.That(reader.Header.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
        return read(reader);
    }

    private MainWindow NewWindow() => new(
        initialWorkspace: null,
        initialSessionId: null,
        loadDemoOnStartup: false,
        loadEnhancedDemoOnStartup: false,
        historyStore: new LocalVehicleHistoryStore(Path.Combine(_directory, "history.json")),
        noteStore: new LocalResearchNoteStore(Path.Combine(_directory, "notes.json")),
        guidedStore: new LocalGuidedInvestigationStore(Path.Combine(_directory, "guided.json")))
    {
        ShowInTaskbar = false,
        Left = -10000,
    };
}
#endif
