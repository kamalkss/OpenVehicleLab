#if OVL_CAR
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Desktop.Car.Wizard;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>The wizard's steps and safety rules, without a screen.</summary>
[TestFixture]
public sealed class ConnectWizardModelTests
{
    private static readonly PcState GoodPc = new(BluetoothOn: true, BatteryPercent: 80, OnCharger: false, FreeBytes: 50L << 30, FolderProblem: null);

    private DateTimeOffset _now = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AVisitGoesThroughTheFivePagesInOrder()
    {
        ConnectWizardModel model = Model();
        var pages = new List<WizardPage> { model.Page };
        model.Prepared();
        pages.Add(model.Page);
        model.AdapterChosen();
        pages.Add(model.Page);
        model.AdapterChecked(Check(12.6));
        pages.Add(model.Page);
        model.ReadingEnded(ReadingEnd.AllRead);
        pages.Add(model.Page);
        model.Finish();
        pages.Add(model.Page);

        Assert.That(pages, Is.EqualTo(Enum.GetValues<WizardPage>()));
    }

    [TestCase(10.9, false)]
    [TestCase(10.99, false)]
    [TestCase(11.0, true)]
    [TestCase(11.5, true)]
    [TestCase(12.6, true)]
    [TestCase(null, true)]
    public void ALowBatteryWithTheEngineOffDoesNotGetToReading(double? volts, bool allowed)
    {
        ConnectWizardModel model = Chosen();

        model.AdapterChecked(Check(volts));

        Assert.That(model.Page, Is.EqualTo(allowed ? WizardPage.Read : WizardPage.Allow));
        Assert.That(model.CanRead, Is.EqualTo(allowed));
        if (!allowed)
        {
            Assert.That(model.CheckText, Does.Contain("11.0 V").And.Contain("not start"));
        }
    }

    [Test]
    public void TwoLowReadingsInARowStopAReadingWithTheEngineOff()
    {
        ConnectWizardModel model = Ready();

        Assert.That(Stop(model, (10.8, 1)), Is.Null, "one reading may be a fault");
        Assert.That(Stop(model, (10.8, 1)), Is.Null, "the same reading seen twice is one reading");
        Assert.That(Stop(model, (10.7, 2)), Is.EqualTo(ReadingEnd.LowBattery));

        model.ReadingEnded(ReadingEnd.LowBattery);
        Assert.That(model.EndText, Does.Contain("below 11.0 V").And.Contain("saved"));
        Assert.That(model.ShouldRepeat, Is.False);
        model.ReadAgain(engineRunning: false);
        Assert.That(model.NeedsCheck, "the battery is measured again before anything else is read");
    }

    [Test]
    public void ADipThatRecoversAndARunningEngineDoNotStop()
    {
        ConnectWizardModel model = Ready();
        Assert.That(Stop(model, (10.8, 1)), Is.Null);
        Assert.That(Stop(model, (12.1, 2)), Is.Null);
        Assert.That(Stop(model, (10.8, 3)), Is.Null);

        model.ReadingEnded(ReadingEnd.AllRead);
        model.ReadAgain(engineRunning: true);
        Assert.That(Stop(model, (10.0, 1)), Is.Null);
        Assert.That(Stop(model, (10.0, 2)), Is.Null);
    }

    private static ReadingEnd? Stop(ConnectWizardModel model, (double Volts, int Number) battery) =>
        model.WhenToStop(TimeSpan.FromSeconds(1), oneTimeReadsLeft: null, battery);

    [Test]
    public void AnUnknownVoltageAsksForAMeter() => Assert.That(Ready(volts: null).CheckText, Does.Contain("meter"));

    [Test]
    public void ALowVoltageDoesNotBlockWhileTheEngineRuns()
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded(ReadingEnd.AllRead);
        model.ReadAgain(engineRunning: true);

        model.AdapterChecked(Check(10.5));

        Assert.That(model.CanRead);
    }

    [Test]
    public void ReadingWithoutACheckIsNotPossibleAndAnOldCheckIsRepeated()
    {
        Assert.That(Chosen().CanRead, Is.False);
        ConnectWizardModel model = Ready();
        Assert.That(model.NeedsCheck, Is.False);

        _now += TimeSpan.FromMinutes(6);

        Assert.That(model.NeedsCheck, "the ignition uses the battery");
        Assert.That(model.CanRead);
    }

    [Test]
    public void AnotherAdapterNeedsItsOwnCheck()
    {
        ConnectWizardModel model = Ready();
        model.Back();
        model.Back();
        model.AdapterChosen();
        Assert.That(model.CanRead, Is.False);
    }

    // At least 2 and at most 5 minutes with the engine off.
    [TestCase(60, 0, null)]
    [TestCase(119, 0, null)]
    [TestCase(120, 0, ReadingEnd.AllRead)]
    [TestCase(120, 3, null)]
    [TestCase(299, 1, null)]
    [TestCase(300, 1, ReadingEnd.TimeUp)]
    [TestCase(200, null, null)]
    [TestCase(300, null, ReadingEnd.TimeUp)]
    public void TheLengthWithTheEngineOffDependsOnTheOneTimeReads(int seconds, int? left, object? expected) =>
        Assert.That(Ready().WhenToStop(TimeSpan.FromSeconds(seconds), left), Is.EqualTo((ReadingEnd?)expected));

    [TestCase(599, null)]
    [TestCase(600, ReadingEnd.TimeUp)]
    public void WithTheEngineRunningItIsTenMinutes(int seconds, object? expected)
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded(ReadingEnd.AllRead);
        model.ReadAgain(engineRunning: true);
        Assert.That(model.WhenToStop(TimeSpan.FromSeconds(seconds), 0), Is.EqualTo((ReadingEnd?)expected));
    }

    [Test]
    public void AfterOneLostLinkThePersonMayReadAgainAfterANewCheck()
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded(ReadingEnd.LinkLost);
        Assert.That(model.VisitOver, Is.False);

        model.ReadAgain(engineRunning: false);

        Assert.That(model.Page, Is.EqualTo(WizardPage.Read));
        Assert.That(model.NeedsCheck);
    }

    [Test]
    public void TheSecondLostLinkEndsTheVisitForGood()
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded(ReadingEnd.LinkLost);
        model.ReadAgain(engineRunning: false);
        model.AdapterChecked(Check(12.6));
        model.ReadingEnded(ReadingEnd.LinkLost);

        Assert.That(model.VisitOver);
        Assert.That(model.EndText, Does.Contain("twice").And.Contain("unplug").IgnoreCase);
        model.ReadAgain(engineRunning: true);
        Assert.That(model.Page, Is.EqualTo(WizardPage.Results));
        Assert.That(model.CanRead, Is.False);
        model.AdapterChecked(Check(12.6));
        Assert.That(model.CanRead, Is.False);
    }

    [Test]
    public void OnlyAPersonStartingANewVisitForgetsTheLosses()
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded(ReadingEnd.LinkLost);
        model.ReadAgain(engineRunning: false);
        model.AdapterChecked(Check(12.6));
        model.ReadingEnded(ReadingEnd.LinkLost);
        model.Finish();

        model.StartOver();

        Assert.That(model.Page, Is.EqualTo(WizardPage.Prepare));
        Assert.That(model.VisitOver, Is.False);
        Assert.That(model.EngineRunning, Is.False);
        Assert.That(model.CanRead, Is.False);
    }

    [TestCase(ReadingEnd.AllRead)]
    [TestCase(ReadingEnd.TimeUp)]
    [TestCase(ReadingEnd.Stopped)]
    [TestCase(ReadingEnd.LinkLost)]
    public void EveryEndExplainsIncomplete(object end)
    {
        ConnectWizardModel model = Ready();
        model.ReadingEnded((ReadingEnd)end);
        Assert.That(model.EndText, Does.Contain("INCOMPLETE"));
    }

    [Test]
    public void ARefusedOpenGoesBackToThePermission()
    {
        ConnectWizardModel model = Ready();
        model.PermissionNeeded();
        Assert.That(model.Page, Is.EqualTo(WizardPage.Allow));
        Assert.That(model.CanRead, Is.False);
    }

    [Test]
    public void AGoodPcHasNothingToFix() =>
        Assert.That(ConnectWizardModel.CheckPc(GoodPc).Select(static c => c.Level), Has.All.EqualTo(CheckLevel.Good));

    [Test]
    public void OnlyWhatWouldLoseTheRecordingBlocks()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Worst(GoodPc with { BluetoothOn = false }), Is.EqualTo(CheckLevel.Warning), "USB still works");
            Assert.That(Worst(GoodPc with { BluetoothOn = null }), Is.EqualTo(CheckLevel.Warning));
            Assert.That(Worst(GoodPc with { BatteryPercent = 15 }), Is.EqualTo(CheckLevel.Warning));
            Assert.That(Worst(GoodPc with { OnCharger = true }), Is.EqualTo(CheckLevel.Warning), "the laptop should run on its battery");
            Assert.That(Worst(GoodPc with { BatteryPercent = null }), Is.EqualTo(CheckLevel.Good), "a desk PC has none");
            Assert.That(Worst(GoodPc with { FreeBytes = 100L << 20 }), Is.EqualTo(CheckLevel.Blocked));
            Assert.That(Worst(GoodPc with { FreeBytes = null }), Is.EqualTo(CheckLevel.Warning));
            Assert.That(Worst(GoodPc with { FolderProblem = "no access" }), Is.EqualTo(CheckLevel.Blocked));
        });
    }

    private static CheckLevel Worst(PcState pc) => ConnectWizardModel.CheckPc(pc).Max(static c => c.Level);

    private static AdapterCheck Check(double? volts) => new("ELM327 v1.5", "ELM327 v1.5", volts, AdaptiveTiming: true);

    private ConnectWizardModel Model() => new(() => _now, ReadingLimits.Default);

    private ConnectWizardModel Chosen()
    {
        ConnectWizardModel model = Model();
        model.Prepared();
        model.AdapterChosen();
        return model;
    }

    private ConnectWizardModel Ready(double? volts = 12.6)
    {
        ConnectWizardModel model = Chosen();
        model.AdapterChecked(Check(volts));
        return model;
    }
}
#endif
