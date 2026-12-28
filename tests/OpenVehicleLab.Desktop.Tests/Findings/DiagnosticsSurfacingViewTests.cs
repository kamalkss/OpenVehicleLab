using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Findings;
using OpenVehicleLab.Desktop.Tests.Baselines;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Findings;

/// <summary>Rules, calculated signals and baselines inside the real window. All recordings are invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class DiagnosticsSurfacingViewTests
{
    private const string Limits = """
        {"formatVersion":"ovl.rule-thresholds.v1","thresholds":[
          {"ruleId":"R8","thresholdName":"min_running_voltage","value":13,"unit":"V","source":"Invented Handbook","citation":"page 1"}]}
        """;

    private string _root = string.Empty;

    [SetUp]
    public void CreateFolder() => _root = Directory.CreateTempSubdirectory("ovl-surfacing-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_root, recursive: true);

    [Test]
    public void APhysicalSessionShowsProductionFindingsAndNoDemonstrationFindings() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(_ => Loaded("s", 20, ProductionRulesModelTests.LowVoltageCar(), EvidenceOrigin.Physical));
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.FaultTab;
        ProductionRulesView view = window.ProductionRules;
        window.UpdateLayout();
        Assert.That(view.IsVisible, Is.True);
        Assert.That(view.EmptyText.Text, Does.Contain("not a pass"));
        Assert.That(window.AnomalyFindingsGrid.Items, Is.Empty);

        view.PickLimitsFile = () => Write("limits.json", Limits);
        await view.LoadLimitsAsync();
        window.UpdateLayout();
        ProductionFindingRow finding = view.FindingsGrid.Items.Cast<ProductionFindingRow>().Single(f => f.RuleId == "R8");
        Assert.That(window.AnomalyFindingsGrid.Items, Is.Empty, "demonstration limits never judge real data");
        view.FindingsGrid.SelectedItem = finding;
        window.UpdateLayout();
        Assert.That(view.HypothesesList.Items, Is.Not.Empty);
        Assert.That(view.ChecksList.Items, Is.Not.Empty);

        Button link = Descendants<Button>(view.EvidenceList).First();
        Assert.That(AutomationProperties.GetName(link), Does.StartWith("Open record"));
        Click(link);
        Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.EvidenceTab));
        Assert.That(((RawEvidenceRow)window.RawEvidenceGrid.SelectedItem).RawAppendIndex, Is.EqualTo(finding.EvidenceAppendIndices[0]));
        window.Close();
    });

    [Test]
    public void TheModuleMapIsAnExpertPage() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(_ => Loaded("s", 20, ProductionRulesModelTests.LowVoltageCar(), EvidenceOrigin.Physical));
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.ModulesTab;
        window.UpdateLayout();
        Assert.That(window.ModuleMap.ModulesGrid.Items, Is.Not.Empty);
        Assert.That(window.ModuleMap.FingerprintText.Text, Does.Contain("Address width"));

        Click(window.ViewModeButton);
        window.UpdateLayout();
        Assert.That(window.ModulesTab.Visibility, Is.EqualTo(Visibility.Collapsed));
        window.Close();
    });

    [Test]
    public void ARefusedLimitFileShowsItsErrorsAndTheOffRulesKeepTheirReasons() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(_ => Loaded("s", 20, ProductionRulesModelTests.LowVoltageCar(), EvidenceOrigin.Physical));
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.FaultTab;
        ProductionRulesView view = window.ProductionRules;
        Assert.That(view.ErrorPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
        view.PickLimitsFile = () => Write("bad.json", Limits.Replace("page 1", "", StringComparison.Ordinal));
        await view.LoadLimitsAsync();
        Assert.That(view.ErrorPanel.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(view.ErrorList.Items, Is.Not.Empty);
        Assert.That(view.LimitStatusText.Text, Does.StartWith("Refused"));
        Assert.That(view.RemoveLimitsButton.IsEnabled, Is.False);

        Click(view.NotAssessedModeButton);
        window.UpdateLayout();
        Assert.That((view.NotAssessedGrid.IsVisible, view.FindingsPanel.IsVisible), Is.EqualTo((true, false)));
        RuleNotAssessedRow[] rows = [.. view.NotAssessedGrid.Items.Cast<RuleNotAssessedRow>()];
        Assert.That(rows.Count(r => r.IsOff), Is.GreaterThan(0));
        Assert.That(rows.Select(r => r.Reason), Has.None.Empty);
        window.Close();
    });

    [Test]
    [Category("Slow")]
    public void CalculatedSignalsStandBesideTheHistoryWithValuesAndReasons() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(_ => Loaded("s", 20, BaselineModelTests.Trims(0x99).Live(1, 0x06, 0x80), EvidenceOrigin.Physical));
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.SensorTab;
        window.UpdateLayout();
        Assert.That(window.SensorHistoryGrid.IsVisible, Is.True, "the history stays the first view");
        window.SensorDetailTabs.SelectedIndex = 1;
        window.UpdateLayout();

        DerivedSignalRow[] rows = [.. window.DerivedSignals.SignalsGrid.Items.Cast<DerivedSignalRow>()];
        Assert.That(rows.Select(r => r.SignalId).Distinct().Count(), Is.EqualTo(11));
        Assert.That(rows.Any(r => r.State.StartsWith("Calculated", StringComparison.Ordinal)), Is.True);
        Assert.That(rows.Where(r => r.Value == "Not assessed").Select(r => r.State), Is.Not.Empty.And.None.Empty);
        window.Close();
    });

    [Test]
    public void ABaselineNeedsThreeMarkedRecordingsAndAlwaysWarnsAboutOldFaults() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(id => id == "s"
            ? Loaded(id, 20, BaselineModelTests.Trims(0x99), EvidenceOrigin.Synthetic)
            : Loaded(id, id[1] - '0', BaselineModelTests.Trims(0x80), EvidenceOrigin.Synthetic));
        SetCar(window);
        foreach (string id in "h1 h2".Split(' '))
        {
            await window.OpenSessionAsync(_root, id);
            Click(window.Baseline.HealthyButton);
        }

        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.HistoryCompareTab;
        window.HistoryRightTabs.SelectedIndex = 1;
        window.UpdateLayout();
        BaselineView view = window.Baseline;
        Assert.That(view.DisclosureText.IsVisible, Is.True);
        Assert.That(view.DisclosureText.Text, Does.Contain(BaselineComparator.ChronicFaultDisclosure));
        await window.CompareWithBaselineAsync();
        Assert.That(view.Model.Result!.Status, Is.EqualTo(BaselineStatus.InsufficientSessions));
        Assert.That(view.DriftGrid.Items, Is.Empty);
        Assert.That(view.DisclosureText.IsVisible, Is.True);

        await window.OpenSessionAsync(_root, "h3");
        Click(view.HealthyButton);
        Assert.That(view.HealthyButton.Content, Is.EqualTo("Remove healthy mark"));
        await window.OpenSessionAsync(_root, "s");
        Assert.That(view.Model.Result, Is.Null, "an old answer never stands beside another recording");
        await window.CompareWithBaselineAsync();
        window.UpdateLayout();
        DriftAssessment[] states = [.. view.DriftGrid.Items.Cast<BaselineDriftRow>().Select(r => r.Assessment)];
        Assert.That(states, Does.Contain(DriftAssessment.OutsideBaselineBand).And.Contain(DriftAssessment.WithinBaseline));
        Assert.That(view.DisclosureText.IsVisible, Is.True);
        window.Close();
    });

    [Test]
    public void AssociatingARecordingAgainKeepsItsHealthyMark() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(id => Loaded(id, 1, BaselineModelTests.Trims(0x80), EvidenceOrigin.Synthetic));
        SetCar(window);
        await window.OpenSessionAsync(_root, "h1");
        Click(window.Baseline.HealthyButton);
        window.AssociateCurrentSessionWithVehicleHistory();
        Assert.That(window.Baseline.HealthyButton.Content, Is.EqualTo("Remove healthy mark"));
        Click(window.Baseline.HealthyButton);
        Assert.That(window.Baseline.HealthyButton.Content, Is.EqualTo("Mark this recording as healthy"));
        window.Close();
    });

    [Test]
    public void ACarWithoutANameCannotGetAHealthyMark() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow(id => Loaded(id, 1, BaselineModelTests.Trims(0x80), EvidenceOrigin.Synthetic));
        await window.OpenSessionAsync(_root, "h1");
        Assert.That(window.Baseline.HealthyButton.IsEnabled, Is.False);
        Assert.That(window.Baseline.HealthyStateText.Text, Does.Contain("make, model and year"));
        window.Close();
    });

    [Test]
    public void EveryControlOfTheNewViewsHasAnAccessibleName() => RunStaWpfTest(() =>
    {
        foreach (UserControl view in new UserControl[] { new ProductionRulesView(), new DerivedSignalsView(), new BaselineView() })
        {
            foreach (Control control in Logical(view).OfType<Control>().Where(c => c is ButtonBase or DataGrid or ItemsControl { Focusable: true }))
            {
                Assert.That(AutomationProperties.GetName(control), Is.Not.Empty, $"{view.GetType().Name}: {control.Name}");
            }
        }

        return Task.CompletedTask;
    });

    private static LoadedDiagnosticSession Loaded(string id, int day, SyntheticRecording car, EvidenceOrigin origin) =>
        BaselineModelTests.Loaded(id, day, car, origin: origin);

    private static void SetCar(MainWindow window)
    {
        window.VehicleManufacturerBox.Text = "Invented";
        window.VehicleModelBox.Text = "Car";
        window.VehicleYearBox.Text = "2001";
    }

    private MainWindow NewWindow(Func<string, LoadedDiagnosticSession> session)
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_root, "history.json")))
        {
            Left = -10000,
            ShowInTaskbar = false,
            SessionOpenerOverride = (reference, _) => Task.FromResult(session(reference.SessionId) with { WorkspaceRoot = _root }),
        };
        window.Show();
        return window;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static IEnumerable<DependencyObject> Logical(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(c => Logical(c).Prepend(c));

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (T below in Descendants<T>(child))
            {
                yield return below;
            }
        }
    }
}
