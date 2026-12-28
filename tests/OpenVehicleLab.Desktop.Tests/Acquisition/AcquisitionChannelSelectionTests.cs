using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Acquisition;

/// <summary>Verifies Select all / Clear sensor controls for both simulator and real-car acquisition monitors.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class AcquisitionChannelSelectionTests
{
    private static readonly string[] RpmOnly = ["010C"];
    private static readonly string[] RpmAndCoolant = ["010C", "0105"];
    private static readonly byte[] SupportedCoolantAndRpm = [0x05, 0x0C];

    [Test]
    public void SelectAllAndClearToggleEverySelectableChannelBeforeConnect() => RunStaWpfTest(() =>
    {
        using var monitor = new AcquisitionMonitor(ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250), transportFactory: null);
        ElmMonitorChannelItem[] channels = AllChannels(monitor);
        Assert.That(channels.Length, Is.GreaterThan(6));
        Assert.That(channels.Count(static c => c.IsSelectedForPolling), Is.EqualTo(6));

        monitor.SelectAllChannels();
        Assert.That(channels.All(static c => c.IsSelectedForPolling), Is.True);
        Assert.That(SummaryText(monitor), Does.StartWith($"{channels.Length} selected"));

        monitor.ClearChannelSelection();
        Assert.That(channels.All(static c => !c.IsSelectedForPolling), Is.True);
        Assert.That(SummaryText(monitor), Does.StartWith("0 selected"));
        return Task.CompletedTask;
    });

    [Test]
    public void SelectAllAndClearRespectSearchFilter() => RunStaWpfTest(() =>
    {
        using var monitor = new AcquisitionMonitor(ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250), transportFactory: null);
        monitor.ClearChannelSelection();

        var search = (TextBox)monitor.FindName("SimSearch")!;
        search.Text = "010C";
        monitor.SelectAllChannels();

        ElmMonitorChannelItem[] channels = AllChannels(monitor);
        Assert.That(channels.Where(static c => c.IsSelectedForPolling).Select(static c => c.Operation.WireCommand), Is.EqualTo(RpmOnly));

        search.Text = "0105";
        monitor.SelectAllChannels();
        Assert.That(
            channels.Where(static c => c.IsSelectedForPolling).Select(static c => c.Operation.WireCommand),
            Is.EquivalentTo(RpmAndCoolant));

        monitor.ClearChannelSelection();
        Assert.That(channels.Where(static c => c.IsSelectedForPolling).Select(static c => c.Operation.WireCommand), Is.EqualTo(RpmOnly));
        return Task.CompletedTask;
    });

    [Test]
    public void ConnectedCarSelectAllSelectsOnlyCarSupportedSensors() => RunStaWpfTest(async () =>
    {
        // Bitmap 08 10 00 00 marks PID 0x05 (coolant) and PID 0x0C (engine RPM) supported, and nothing else.
        using var monitor = new AcquisitionMonitor(
            ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250),
            () => new ScriptedElmTransport((cmd, _) => cmd switch
            {
                "ATZ" => "ELM327 v1.5\r\r>",
                "ATDPN" => "6\r\r>",
                "0100" => "7E8 06 41 00 08 10 00 00\r\r>",
                "0120" or "0140" => "NO DATA\r\r>",
                _ => "OK\r\r>",
            }));

        await monitor.ConnectSimulatorAsync();
        monitor.SelectAllChannels();

        ElmMonitorChannelItem[] channels = AllChannels(monitor);
        Assert.That(
            channels.Where(static c => c.IsSelectedForPolling).Select(static c => c.ParameterId),
            Is.EquivalentTo(SupportedCoolantAndRpm));
        Assert.That(SummaryText(monitor), Does.StartWith("2 selected"));
        Assert.That(SummaryText(monitor), Does.Contain("supported bit(s) reported"));

        await monitor.DisconnectSimulatorAsync();
    });

    [Test]
    public void SelectionControlsDoNotMutateWhenDisabled() => RunStaWpfTest(() =>
    {
        using var monitor = new AcquisitionMonitor(ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250), transportFactory: null);
        var selectAll = (Button)monitor.FindName("SelectAllChannelsButton")!;
        var clear = (Button)monitor.FindName("ClearChannelsButton")!;
        int initialCount = AllChannels(monitor).Count(static c => c.IsSelectedForPolling);

        selectAll.IsEnabled = false;
        clear.IsEnabled = false;
        monitor.SelectAllChannels();
        monitor.ClearChannelSelection();

        Assert.That(AllChannels(monitor).Count(static c => c.IsSelectedForPolling), Is.EqualTo(initialCount));
        return Task.CompletedTask;
    });

    private static ElmMonitorChannelItem[] AllChannels(AcquisitionMonitor monitor)
    {
        var search = (TextBox)monitor.FindName("SimSearch")!;
        string saved = search.Text;
        search.Text = string.Empty;
        var list = (ListBox)monitor.FindName("SimChannelsList")!;
        ElmMonitorChannelItem[] items = [.. ((IEnumerable<ElmMonitorChannelItem>)list.ItemsSource).Where(static c => !c.IsDynamicResponderEntry)];
        search.Text = saved;
        return items;
    }

    private static string SummaryText(AcquisitionMonitor monitor) =>
        ((TextBlock)monitor.FindName("SimChannelSummary")!).Text;
}
