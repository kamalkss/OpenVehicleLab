using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Schematics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Tests.Baselines;
using OpenVehicleLab.Desktop.Wiki;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Wiki;

/// <summary>The offline wiki inside the real window. All recordings are invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class DiagnosisWikiViewTests
{
    private string _root = string.Empty;

    [SetUp]
    public void CreateFolder() => _root = Directory.CreateTempSubdirectory("ovl-wiki-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_root, recursive: true);

    private static SyntheticRecording Car() => new SyntheticRecording().Live(1, 0x05, 125).Live(2, 0x05, 126);

    [Test]
    public void SearchingAndFilteringWorkAndAGuideCanPlotItsSensors() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow();
        await window.OpenSessionAsync(_root, "s");
        window.MainTabs.SelectedItem = window.WikiTab;
        window.UpdateLayout();
        DiagnosisWikiView view = window.Wiki;

        view.SearchBox.Text = "thermostat";
        Assert.That(view.Results.Items.Cast<WikiSearchHit>().Select(static h => h.Id), Does.Contain("cooling"));
        view.SearchBox.Text = string.Empty;
        int all = view.Results.Items.Count;
        view.RelevantOnly.IsChecked = true;
        view.RelevantOnly.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        WikiSearchHit[] relevant = [.. view.Results.Items.Cast<WikiSearchHit>()];
        Assert.That(relevant, Has.Length.LessThan(all).And.All.Matches<WikiSearchHit>(static h => h.IsRelevantToRecording));

        view.Results.SelectedItem = relevant.Single(static h => h.Id == "cooling");
        Assert.That(view.TitleText.Text, Does.StartWith("Cooling"));
        Assert.That(view.Model.Article!.Footer, Does.Contain("general workshop guidance"));
        Assert.That(view.PlotButton.Visibility, Is.EqualTo(Visibility.Visible));
        view.PlotButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.That(window.MainTabs.SelectedItem, Is.SameAs(window.MonitorTab));
        Assert.That(window.Monitor.Comparison.Pinned.Select(static p => p.SignalId), Does.Contain("obd.coolant_temp"));
        window.Close();
    });

    [Test]
    public void WithoutARecordingTheGuidesAreThereAndNothingCanBePlotted() => RunStaWpfTest(() =>
    {
        using MainWindow window = NewWindow();
        window.MainTabs.SelectedItem = window.WikiTab;
        DiagnosisWikiView view = window.Wiki;
        view.SearchBox.Text = "misfire";
        view.Results.SelectedIndex = 0;

        Assert.That(view.Model.Article, Is.Not.Null);
        Assert.That(view.PlotButton.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(view.RelevantOnly.IsEnabled, Is.False);
        window.Close();
        return Task.CompletedTask;
    });

    [Test]
    public void AReloadLeavesTheReaderWhereTheyWereAndNeverMixesTwoRecordings() => RunStaWpfTest(async () =>
    {
        using MainWindow window = NewWindow();
        window.Height = 500;
        window.SystemMap.Model.Show(SchematicSystemKind.CoolingAndThermostat);
        window.SystemMap.Model.Select("cool.engine");
        var stale = 0;
        window.SystemMap.Model.Changed += (_, _) =>
            stale += window.SystemMap.Model is { HasRecording: true, Inspector.PlotSignalIds.IsEmpty: true } ? 1 : 0;
        await window.OpenSessionAsync(_root, "s");
        Assert.That(stale, Is.Zero, "the new recording was shown with the old sensor list");

        window.MainTabs.SelectedItem = window.WikiTab;
        window.Wiki.Model.Open("cooling");
        window.UpdateLayout();
        window.Wiki.ArticleScroll.ScrollToVerticalOffset(120);
        window.UpdateLayout();
        double read = window.Wiki.ArticleScroll.VerticalOffset;
        Assert.That(read, Is.GreaterThan(0));
        window.Wiki.Model.SetRelevantOnly(false);
        window.UpdateLayout();

        Assert.That(window.Wiki.ArticleScroll.VerticalOffset, Is.EqualTo(read));
        window.Close();
    });

    private MainWindow NewWindow()
    {
        var window = new MainWindow(null, null, false, false, new LocalVehicleHistoryStore(Path.Combine(_root, "history.json")))
        {
            Left = -10000,
            ShowInTaskbar = false,
            SessionOpenerOverride = (reference, _) => Task.FromResult(
                BaselineModelTests.Loaded(reference.SessionId, 1, Car(), origin: EvidenceOrigin.Synthetic) with { WorkspaceRoot = _root }),
        };
        window.Show();
        return window;
    }
}
