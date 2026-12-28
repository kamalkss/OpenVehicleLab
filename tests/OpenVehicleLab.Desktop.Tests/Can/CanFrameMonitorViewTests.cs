using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Can;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>The raw CAN screen inside the real window, with the invented demo recording.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CanFrameMonitorViewTests
{
    private string _root = string.Empty;

    [SetUp]
    public void CreateFolder() => _root = Directory.CreateTempSubdirectory("ovl-can-view-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_root, recursive: true);

    [Test]
    public void ByIdShowsSymbolsAndWordsForChangedBytesAndFollowsTheSteps() => RunStaWpfTest(async () =>
    {
        using MainWindow window = await OpenAsync();
        CanFrameMonitor view = window.CanMonitor;
        Assert.That(view.FramesGrid.IsVisible, Is.True, "the stream stays the first view");

        Click(view.ByIdModeButton);
        window.UpdateLayout();
        Assert.That((view.FramesGrid.IsVisible, view.IdTable.IsVisible, view.StepPanel.IsVisible), Is.EqualTo((false, true, true)));
        TextBlock[] bytes = ByteTexts(view);
        TextBlock down = bytes.First(t => t.Text == "00▼");
        Assert.That(AutomationProperties.GetName(down), Does.EndWith("lower than before"));
        Assert.That(((SolidColorBrush)down.Foreground).Color, Is.EqualTo(((SolidColorBrush)view.FindResource("Fault")).Color));
        TextBlock same = bytes.First(t => t.Text == "41");
        Assert.That(((SolidColorBrush)same.Foreground).Color, Is.EqualTo(((SolidColorBrush)view.FindResource("Muted")).Color));

        view.PositionSlider.Value = 3;
        window.UpdateLayout();
        TextBlock up = ByteTexts(view).First(t => t.Text == "FF▲");
        Assert.That(((SolidColorBrush)up.Foreground).Color, Is.EqualTo(((SolidColorBrush)view.FindResource("Good")).Color));
        Assert.That(view.PositionText.Text, Does.Contain("record 3 of 13"));

        Click(view.StreamModeButton);
        Assert.That(view.FramesGrid.Visibility, Is.EqualTo(Visibility.Visible));
        window.Close();
    });

    [Test]
    [Category("Slow")]
    public void ASelectedIdentifierStaysSelectedAndDecodedWhileStepping() => RunStaWpfTest(async () =>
    {
        using MainWindow window = await OpenAsync();
        CanFrameMonitor view = window.CanMonitor;
        string dbc = Path.Combine(_root, "demo.dbc");
        await File.WriteAllTextAsync(dbc, "BO_ 256 DEMO: 2 A\n SG_ Low : 0|8@1+ (1,0) [0|0] \"\" A\n");
        view.PickDbcFile = () => dbc;
        await view.LoadDbcAsync();
        Assert.That(view.DecoderNoteText.Text, Does.Not.Contain("No decoder is applied"));

        Click(view.ByIdModeButton);
        window.UpdateLayout();
        view.IdTable.IdGrid.SelectedIndex = 0;
        Assert.That(Value(view), Is.EqualTo("0"));
        view.PositionSlider.Value = 1;
        Assert.That(view.IdTable.IdGrid.SelectedIndex, Is.EqualTo(0));
        Assert.That(Value(view), Is.EqualTo("254"));

        Click(view.ClearDbcButton);
        Assert.That(view.SignalsPanel.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(view.DecoderNoteText.Text, Does.StartWith("Raw bytes only. No decoder is applied"));
        window.Close();
    });

    [Test]
    public void TheExportGoesIntoANewFolderAndCancellingDoesNothing() => RunStaWpfTest(async () =>
    {
        using MainWindow window = await OpenAsync();
        CanFrameMonitor view = window.CanMonitor;
        view.PickExportParent = () => null;
        await view.ExportAsync();
        Assert.That(view.ExportText.Visibility, Is.EqualTo(Visibility.Collapsed));

        string parent = Directory.CreateDirectory(Path.Combine(_root, "exports")).FullName;
        view.PickExportParent = () => parent;
        await view.ExportAsync();
        string folder = Directory.GetDirectories(parent).Single();
        Assert.That(Path.GetFileName(folder), Does.StartWith("savvycan-demo-can-"));
        Assert.That(view.ExportText.Text, Does.Contain(Path.Combine(folder, "manifest.json")));
        Assert.That(view.ExportButton.IsEnabled, Is.True);
        window.Close();
    });

    [Test]
    public void EveryNewControlHasAnAccessibleName() => RunStaWpfTest(async () =>
    {
        using MainWindow window = await OpenAsync();
        CanFrameMonitor view = window.CanMonitor;
        FrameworkElement[] controls =
        [
            view.StreamModeButton, view.ByIdModeButton, view.LoadDbcButton, view.ClearDbcButton, view.ExportButton, view.StepStartButton,
            view.StepBackButton, view.StepForwardButton, view.StepEndButton, view.PositionSlider, view.SignalsGrid, view.IdTable.IdGrid,
        ];
        Assert.That(controls.Select(AutomationProperties.GetName), Has.None.Empty);
        window.Close();
    });

    [Test]
    public void RowsThatStayAreUpdatedInPlace() => RunStaWpfTest(() =>
    {
        var view = new CanIdTableView();
        view.Show(Rows(1, 2, 3));
        view.IdGrid.SelectedIndex = 1;
        object kept = view.IdGrid.SelectedItem;

        view.Show(Rows(2, 3, 4));
        Assert.That(view.IdGrid.SelectedItem, Is.SameAs(kept));
        Assert.That(view.IdGrid.Items.Cast<CanIdTableItem>().Select(i => i.Row.Key.CanId), Is.EqualTo(new uint[] { 2, 3, 4 }));
        view.Show(Rows(1, 2));
        Assert.That(view.IdGrid.Items.Cast<CanIdTableItem>().Select(i => i.Row.Key.CanId), Is.EqualTo(new uint[] { 1, 2 }));
        view.Show([]);
        Assert.That(view.IdGrid.Items, Is.Empty);
        return Task.CompletedTask;
    });

    private static CanIdRow[] Rows(params uint[] ids)
    {
        var table = new CanIdTable();
        foreach (uint id in ids)
        {
            table.Add(new CanRawEnvelopeV1(1, id, false, false, false, 1, [0]), 1, 0, 1);
        }

        return [.. table.Rows()];
    }

    private async Task<MainWindow> OpenAsync()
    {
        var history = new LocalVehicleHistoryStore(Path.Combine(_root, "history.json"));
        var window = new MainWindow(null, null, false, false, history)
        {
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Width = 1300, Height = 900,
        };
        window.Show();
        window.MainTabs.SelectedItem = window.MonitorTab;
        window.Monitor.Visibility = Visibility.Collapsed;
        window.CanMonitor.Visibility = Visibility.Visible;
        Assert.That(await window.CanMonitor.Model.RecordDemoAndLoadAsync(_root), Is.True);
        window.UpdateLayout();
        return window;
    }

    private static string Value(CanFrameMonitor view) => ((CanSignalRow)view.SignalsGrid.Items[0]).Value;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static TextBlock[] ByteTexts(CanFrameMonitor view) =>
        [.. Descendants(view.IdTable).OfType<TextBlock>().Where(t => t.DataContext is CanByteCell)];

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject deeper in Descendants(child))
            {
                yield return deeper;
            }
        }
    }
}
