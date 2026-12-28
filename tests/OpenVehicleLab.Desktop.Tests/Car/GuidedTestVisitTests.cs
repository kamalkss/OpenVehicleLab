#if OVL_CAR
using System.IO;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Desktop.Car.Wizard;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>Guided tests inside a whole visit, with the invented adapter and steps that last a moment.</summary>
public sealed partial class ConnectWizardViewTests
{
    private string TestsFile => Path.Combine(_directory, "guided-tests.json");

    [Test]
    public void ATestIsOfferedOnlyWithTheEngineRunning() => RunStaWpfTest(async () =>
    {
        using ConnectWizardView view = await Checked(Short);
        Assert.That(view.Tests.Choice.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(view.Tests.Choice.Items.Count, Is.EqualTo(GuidedTestCatalog.All.Count(static t => t.StartsWithEngineOff) + 1),
            "the first reading is with the engine off");

        Press(view.StartButton);
        await view.Job;
        Press(view.EngineButton);

        Assert.That(view.Tests.Choice.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(view.Tests.Choice.Items.Count, Is.EqualTo(GuidedTestCatalog.All.Count(static t => !t.StartsWithEngineOff) + 1));
        Assert.That(view.Tests.Selected, Is.Null, "reading everything is the usual choice");
    });

    [Test]
    public void AChargingTestShowsVoltagesKeepsThemAndAsksTheCarNothingNew() => RunStaWpfTest(async () =>
    {
        RunningCar();
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"));
        string[] usual = [.. _adapters.CarCommands.Distinct()]; // What the first, ordinary reading asked.
        _adapters.Commands.Clear();

        for (int round = 1; round <= 2; round++)
        {
            view.Tests.Choice.SelectedIndex = 1;
            Press(view.StartButton);
            for (int step = 1; step <= 3; step++)
            {
                int wanted = step;
                await Until(() => view.Tests.StepNumber == wanted && view.Tests.ConfirmButton.Visibility == Visibility.Visible);
                Press(view.Tests.ConfirmButton);
            }

            await view.Job;
            Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results), view.StatusText);
            Assert.That(view.ResultsText, Does.Contain("Voltage at the engine computer: 14 V").And.Contain("The test is finished").And.Not.Contain("INCONCLUSIVE"));
            Assert.That(view.ResultsText.Contains("EARLIER", StringComparison.Ordinal), Is.EqualTo(round == 2));
            if (round == 1)
            {
                Press(view.RepeatOrEngine);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(ValuesAsked(_adapters.CarCommands), Is.SubsetOf(ValuesAsked(usual)));
            Assert.That(new LocalGuidedTestStore(TestsFile).Load("lexus-is250-2011", "charging"), Has.Count.EqualTo(2));
            Assert.That(_checkUps, Is.EqualTo(1), "only the ordinary reading opened the check-up");
            Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
        });
    });

    /// <summary>A question for several values counts as each of them: fewer values are grouped differently.</summary>
    private static string[] ValuesAsked(IEnumerable<string> commands) =>
    [
        .. commands.SelectMany(static c => ElmOperationPolicy.IsBatchForm(c)
            ? Enumerable.Range(1, (c.Length / 2) - 1).Select(i => string.Concat("01", c.AsSpan(i * 2, 2)))
            : [c]).Distinct(),
    ];

    [Test]
    public void ATestResultGoesIntoTheReportOfItsOwnRecording() => RunStaWpfTest(async () =>
    {
        RunningCar();
        MainWindow window = NewWindow();
        window.Show();
        string reports = Directory.CreateDirectory(Path.Combine(_directory, "reports")).FullName;
        window.PickReportParent = () => reports;
        window.OpenReportFolder = static _ => { };
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"), window);
        string Report() => File.ReadAllText(Directory.GetFiles(reports, "report.html", SearchOption.AllDirectories).Order().Last());
        await window.ExportReportAsync();
        Assert.That(Report(), Does.Not.Contain("Guided test"), "the first recording had no test");

        view.Tests.Choice.SelectedIndex = 1;
        Press(view.StartButton);
        for (int step = 1; step <= 3; step++)
        {
            int wanted = step;
            await Until(() => view.Tests.StepNumber == wanted && view.Tests.ConfirmButton.Visibility == Visibility.Visible);
            Press(view.Tests.ConfirmButton);
        }

        await view.Job;
        Directory.Delete(reports, recursive: true);
        Directory.CreateDirectory(reports);
        await window.ExportReportAsync();

        Assert.That(Report(), Does.Contain("Guided test").And.Contain("Voltage at the engine computer"));
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    });

    [Test]
    public void AnEngineOffTestRunsBeforeTheEngineIsStartedAndIsNotCutShort() => RunStaWpfTest(async () =>
    {
        _adapters.Extra["0100"] = "7E8 06 41 00 08 18 00 01";
        _adapters.Extra["0105"] = "7E8 03 41 05 37";
        _adapters.Extra["010C"] = "7E8 04 41 0C 00 00";
        _guided = [Quick("cold-soak-agreement")];
        // All one-time reads are done long before the test is.
        using ConnectWizardView view = await Checked(Short with { OffAtLeast = TimeSpan.Zero, OffAtMost = TimeSpan.FromMinutes(1) });
        view.Tests.Choice.SelectedIndex = 1;

        Press(view.StartButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(40));

        Assert.That(view.ResultsText, Does.Contain("The test is finished").And.Not.Contain("INCONCLUSIVE"), view.ResultsText);
        Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
    });

    [Test]
    public void ICouldNotDoThisEndsTheReadingAsInconclusive() => RunStaWpfTest(async () =>
    {
        RunningCar();
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"));
        view.Tests.Choice.SelectedIndex = 1;
        Press(view.StartButton);
        await Until(() => view.Tests.StepNumber == 1);

        Press(view.Tests.GiveUpButton);
        await view.Job;

        Assert.That(view.ResultsText, Does.StartWith("INCONCLUSIVE: You said you could not do step 1.").And.Contain("The test ended."));
        Assert.That(view.Model.Page, Is.EqualTo(WizardPage.Results));
        Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
    });

    [Test]
    public void StopDuringATestDisconnectsAndKeepsNothingAsAResult() => RunStaWpfTest(async () =>
    {
        RunningCar();
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"));
        view.Tests.Choice.SelectedIndex = 1;
        Press(view.StartButton);
        await Until(() => view.Tests.StepNumber == 1);

        Press(view.StopButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.That(view.ResultsText, Does.Contain("INCONCLUSIVE: The reading ended before the test was finished.").And.Contain("You stopped the reading"));
        Assert.That(File.Exists(TestsFile), Is.False, "a test that was not done is not kept");
        Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
    });

    [Test]
    public void ACarThatMovesEndsTheTestAndDisconnects() => RunStaWpfTest(async () =>
    {
        RunningCar();
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"));
        _adapters.Extra["010D"] = "7E8 03 41 0D 05";
        view.Tests.Choice.SelectedIndex = 1;

        Press(view.StartButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.That(view.ResultsText, Does.StartWith("INCONCLUSIVE: The car moved.").And.Contain("The test ended."));
        Assert.That(_adapters.Closed, Is.EqualTo(_adapters.Opened));
        Assert.That(File.Exists(TestsFile), Is.False);
    });

    /// <summary>With large text in the smallest usual window, and with the keyboard only.</summary>
    [Test]
    public void TheButtonsOfATestStayInViewAndKeepTheFocus() => RunStaWpfTest(async () =>
    {
        OpenVehicleLab.Desktop.Tests.Workbench.WorkbenchIntegrationTests.EnsureApplication();
        RunningCar();
        using ConnectWizardView view = await OnTheTestPage(Quick("charging"));
        var window = new Window { Content = view, Width = 1020, Height = 680, FontSize = 22, Left = -10000, ShowInTaskbar = false };
        window.Show();
        view.Tests.Choice.SelectedIndex = 1;
        Press(view.StartButton);
        await Until(() => view.Tests.ConfirmButton.Visibility == Visibility.Visible && view.Tests.ConfirmButton.IsVisible);
        window.UpdateLayout();

        Assert.Multiple(() =>
        {
            foreach (Button button in new[] { view.Tests.ConfirmButton, view.Tests.GiveUpButton, view.StopButton })
            {
                Point corner = button.TransformToAncestor(view).Transform(new Point(button.ActualWidth, button.ActualHeight));
                Assert.That(corner.Y, Is.LessThanOrEqualTo(view.ActualHeight), $"{button.Content} is below the window");
                Assert.That(corner.X, Is.LessThanOrEqualTo(view.ActualWidth), $"{button.Content} is beside the window");
                if (button != view.StopButton)
                {
                    Point inPanel = button.TransformToAncestor(view.Tests).Transform(new Point(0, button.ActualHeight));
                    Assert.That(inPanel.Y, Is.LessThanOrEqualTo(view.Tests.ActualHeight), $"{button.Content} needs scrolling");
                }

                Assert.That(button is { Focusable: true, IsTabStop: true }, $"{button.Content} is not reached with Tab");
            }
        });

        view.Tests.ConfirmButton.Focus();
        Press(view.Tests.ConfirmButton);
        var focused = System.Windows.Input.FocusManager.GetFocusedElement(window);
        Assert.That(focused, Is.InstanceOf<TextBlock>(), "not lost with the button that is gone, and not on a button that ends something");
        Assert.That(((TextBlock)focused).Text, Does.StartWith("Charging: step 1 of 3"));

        Press(view.StopButton);
        await view.Job.WaitAsync(TimeSpan.FromSeconds(20));
        window.Close();
    });

    /// <summary>Engine speed, coolant and voltage of an idling engine.</summary>
    private void RunningCar()
    {
        _adapters.Extra["0100"] = "7E8 06 41 00 0E 18 00 01";
        _adapters.Extra["0120"] = "7E8 06 41 20 00 00 00 01";
        _adapters.Extra["0140"] = "7E8 06 41 40 40 00 00 00";
        _adapters.Extra["0105"] = "7E8 03 41 05 80";
        _adapters.Extra["0106"] = "7E8 03 41 06 83";
        _adapters.Extra["0142"] = "7E8 04 41 42 36 B0";
    }

    /// <summary>One shipped test with steps of a moment.</summary>
    private static GuidedTest Quick(string id)
    {
        GuidedTest test = GuidedTestCatalog.All.Single(t => t.Id == id);
        return test with
        {
            Steps = [.. test.Steps.Select(static s => s with { Duration = TimeSpan.FromSeconds(1.5), Settle = TimeSpan.Zero })],
        };
    }

    /// <summary>After a first reading with the engine off, ready to read with it running.</summary>
    private async Task<ConnectWizardView> OnTheTestPage(GuidedTest test, MainWindow? window = null)
    {
        _guided = [test];
        // Long enough with the engine running for a whole test.
        ConnectWizardView view = await Checked(Short with { Running = TimeSpan.FromMinutes(1) }, window);
        Press(view.StartButton);
        await view.Job;
        Press(view.EngineButton);
        return view;
    }
}
#endif
