using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;

namespace OpenVehicleLab.Core.Tests.Diagnostics.GuidedTests;

/// <summary>One guided test from start to result, with invented values and a clock that the test moves.</summary>
[TestFixture]
public sealed class GuidedTestRunTests
{
    private const string Rpm = "obd.engine_speed";
    private const string Coolant = "obd.coolant_temp";
    private const string Trim = "obd.short_term_fuel_trim_bank1";
    private const string Speed = "obd.vehicle_speed";
    private const string Volts = "obd.control_module_voltage";

    private static readonly string[] Ids =
        ["warm-up", "two-speed-trim", "charging", "cold-soak-agreement", "o2-response", "evap-idle-stability", "hybrid-hv-load", "cranking-recovery"];
    private static readonly decimal[] OffThenIdleVolts = [12m, 14m];
    private static readonly string[] EngineOffIds = ["cold-soak-agreement", "cranking-recovery"];
    private static readonly decimal[] Voltages = [14.1m, 13.8m, 14.0m];
    private static readonly int[] MarkTimes = [0, 60, 120, 180, 240, 300];
    private GuidedTestRun _run = null!;
    private int _second;

    [Test]
    public void TheShippedTestsAreShortEnoughForOneReadingAndAskOnlyForLiveValues()
    {
        Assert.That(GuidedTestCatalog.All.Select(static t => t.Id), Is.EqualTo(Ids));
        foreach (GuidedTest test in GuidedTestCatalog.All)
        {
            Assert.That(test.Signals, Has.All.StartsWith("obd."), test.Id);
            Assert.That(test.Signals, Has.Member(test.Needs), test.Id);
            Assert.That(test.Steps.Sum(static s => s.Duration.TotalMinutes), Is.LessThanOrEqualTo(9), test.Id);
        }
    }

    [Test]
    public void EveryValueOfEveryTestHasANameAndAUnit()
    {
        foreach (string signal in GuidedTestCatalog.All.SelectMany(static t => t.Signals))
        {
            Assert.That((GuidedTestRun.NameOf(signal), GuidedTestRun.UnitOf(signal)), Is.Not.Null, signal);
        }

        Assert.That((GuidedTestRun.UnitOf("obd.barometric_pressure"), GuidedTestRun.UnitOf(Coolant), GuidedTestRun.UnitOf(Trim)),
            Is.EqualTo(("kPa", "\u00b0C", "%")));
    }

    [Test]
    public void OnlyTheTestsThatStartWithTheEngineOffSaySo()
    {
        Assert.That(GuidedTestCatalog.All.Where(static t => t.StartsWithEngineOff).Select(static t => t.Id),
            Is.EqualTo(EngineOffIds));
    }

    [Test]
    public void TheColdSoakCheckNeedsTheEngineOff()
    {
        Begin("cold-soak-agreement");
        Feed(40, (Rpm, 0), (Coolant, 15));
        Assert.That((_run.IsOver, Result().WhyInconclusive), Is.EqualTo((true, (string?)null)));

        Begin("cold-soak-agreement");
        Feed(5, (Rpm, 750), (Coolant, 15));
        Assert.That(Result().WhyInconclusive, Does.Contain("engine was running"));
    }

    [Test]
    public void TheCrankingCheckGoesFromOffThroughStartToIdle()
    {
        const string volts = "obd.control_module_voltage";
        Begin("cranking-recovery");
        Feed(15, (Rpm, 0), (volts, 12));
        Assert.That(_run.StepNumber, Is.EqualTo(2));

        _run.Confirm();
        Feed(75, (Rpm, 800), (volts, 14));

        GuidedTestResult result = Result();
        Assert.That(result.WhyInconclusive, Is.Null);
        Assert.That(result.Steps.Select(s => s.Values.Single(static v => v.SignalId == volts).Mean), Is.EqualTo(OffThenIdleVolts));
    }

    [Test]
    public void TheTimeCountsOnlyWhileTheEngineSpeedIsHeld()
    {
        Begin("two-speed-trim");
        Feed(30, (Rpm, 700), (Coolant, 88), (Trim, 2));
        Assert.That((_run.StepNumber, _run.Held.TotalSeconds), Is.EqualTo((1, 29d)));

        Feed(20, (Rpm, 1800), (Coolant, 88), (Trim, 9));
        Assert.That((_run.StepNumber, _run.Held.TotalSeconds), Is.EqualTo((1, 29d)));
        Assert.That(_run.Waiting, Does.Contain("between 400 and 1200"));

        Feed(32, (Rpm, 700), (Coolant, 88), (Trim, 4));
        Assert.That(_run.StepNumber, Is.EqualTo(2));
        Feed(62, (Rpm, 2500), (Coolant, 89), (Trim, -1));

        GuidedTestResult result = Result();
        Assert.Multiple(() =>
        {
            Assert.That(_run.IsOver);
            Assert.That(result.WhyInconclusive, Is.Null);
            GuidedValue idle = result.Steps[0].Values.Single(static v => v.SignalId == Trim);
            Assert.That((idle.Lowest, idle.Highest), Is.EqualTo((2m, 4m)), "values at another speed are left out");
            Assert.That(idle.Mean, Is.InRange(2.5m, 3.5m));
            Assert.That(result.Steps[1].Values.Single(static v => v.SignalId == Trim).Mean, Is.EqualTo(-1m));
        });
    }

    [Test]
    public void ASpeedThatIsNeverHeldEndsAsInconclusive()
    {
        Begin("two-speed-trim");
        Feed(62, (Rpm, 700), (Coolant, 88), (Trim, 2));
        Feed(200, (Rpm, 1500), (Coolant, 88), (Trim, 2));

        Assert.That(_run.IsOver);
        Assert.That(Result().WhyInconclusive, Does.StartWith("Step 2 was not finished."));
    }

    [TestCase("two-speed-trim", 45, "The engine was not warm")]
    [TestCase("warm-up", 75, "The engine was already warm")]
    public void AWrongStartTemperatureEndsTheTestAtOnce(string test, int degrees, string why)
    {
        Begin(test);
        Feed(2, (Rpm, 700), (Coolant, degrees), (Trim, 2));

        Assert.That(_run.IsOver);
        Assert.That(Result().WhyInconclusive, Does.StartWith(why));
    }

    [Test]
    public void TheWarmUpStopsWhenWarmAndKeepsTheCurve()
    {
        Begin("warm-up");
        for (int degrees = 20; degrees <= 80; degrees += 1)
        {
            Feed(5, (Rpm, 800), (Coolant, degrees));
        }

        Assert.That(_run.IsOver);
        GuidedTestResult result = Result();
        Assert.That(result.WhyInconclusive, Is.Null);
        Assert.That(result.Marks[0], Is.EqualTo(new GuidedMark(0, 20m)));
        Assert.That(result.Marks.Select(static m => m.Seconds), Is.EqualTo(MarkTimes));
        Assert.That(result.Marks[^1].Value, Is.LessThan(81m));
    }

    [Test]
    public void ASlowWarmUpIsStillAResult()
    {
        Begin("warm-up");
        Feed(600, (Rpm, 800), (Coolant, 30));

        Assert.That(_run.IsOver);
        Assert.That(Result().WhyInconclusive, Is.Null);
    }

    [Test]
    public void ChargingWaitsForThePersonAtEveryStep()
    {
        Begin("charging");
        Feed(60, (Rpm, 700), (Volts, 14.1m));
        Assert.That((_run.StepNumber, _run.Held, _run.NeedsConfirm), Is.EqualTo((1, TimeSpan.Zero, true)));

        foreach (decimal volts in Voltages)
        {
            _run.Confirm();
            Feed(47, (Rpm, 700), (Volts, volts));
        }

        GuidedTestResult result = Result();
        Assert.That(result.WhyInconclusive, Is.Null);
        Assert.That(result.Steps.Select(static s => s.Values.Single(static v => v.SignalId == Volts).Mean), Is.EqualTo(Voltages));
    }

    [Test]
    public void SayingICouldNotDoThisEndsItWithoutAJudgement()
    {
        Begin("charging");
        _run.GiveUp();

        Assert.That(_run.IsOver);
        Assert.That(Result().WhyInconclusive, Is.EqualTo("You said you could not do step 1."));
    }

    [Test]
    public void AValueTheCarDoesNotGiveEndsAsInconclusive()
    {
        Begin("charging");
        for (int step = 0; step < 3; step++)
        {
            _run.Confirm();
            Feed(47, (Rpm, 700));
        }

        Assert.That(Result().WhyInconclusive, Is.EqualTo("The car gave too few values for Voltage at the engine computer."));
    }

    [TestCase("warm-up", 30)]
    [TestCase("two-speed-trim", 88)]
    [TestCase("charging", 88)]
    public void AMovingCarEndsTheTestAtOnce(string test, int degrees)
    {
        Begin(test);
        Feed(5, (Speed, 0), (Rpm, 800), (Coolant, degrees));
        Assert.That(_run.Signals, Has.Member(Speed), "the speed must be read to be checked");

        _run.Offer(Speed, 3, 1000, TimeSpan.FromSeconds(_second));

        Assert.That(_run.IsOver);
        Assert.That(Result().WhyInconclusive, Is.EqualTo("The car moved. These tests are only for a parked car."));
        Assert.That(Result().Steps.SelectMany(static s => s.Values).Select(static v => v.SignalId), Has.No.Member(Speed));
    }

    [Test]
    public void AReadingThatEndedEarlyIsInconclusive()
    {
        Begin("warm-up");
        Feed(100, (Rpm, 800), (Coolant, 30));

        Assert.That(Result().WhyInconclusive, Is.EqualTo("The reading ended before the test was finished."));
    }

    [Test]
    public void AnOldValueDoesNotKeepTheClockRunning()
    {
        Begin("two-speed-trim");
        Feed(10, (Rpm, 700), (Coolant, 88), (Trim, 2));
        for (int i = 0; i < 40; i++)
        {
            _run.Advance(TimeSpan.FromSeconds(_second++));
        }

        Assert.That(_run.Held.TotalSeconds, Is.LessThan(30));
    }

    private void Begin(string test)
    {
        _run = new GuidedTestRun(GuidedTestCatalog.All.Single(t => t.Id == test));
        _second = 0;
    }

    /// <summary>One reading of each value every second.</summary>
    private void Feed(int seconds, params (string Signal, decimal Value)[] values)
    {
        for (int i = 0; i < seconds && !_run.IsOver; i++, _second++)
        {
            var now = TimeSpan.FromSeconds(_second);
            foreach ((string signal, decimal value) in values)
            {
                _run.Offer(signal, value, _second, now);
            }

            _run.Advance(now);
        }
    }

    private GuidedTestResult Result() => _run.Result("lexus-is250-2011", new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero));
}
