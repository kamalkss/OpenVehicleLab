#pragma warning disable CA1861 // Expected values are clearest inline.
using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.KeyMoments;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Replay;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.Replay;

/// <summary>Wave 12. Every value is invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ReplayKeyMomentsTests
{
    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [Test]
    public void ChoosingAMomentPinsItsSignalsAndGoesToItsExactTime()
    {
        var car = new SyntheticRecording();
        for (int second = 0; second < 400; second++)
        {
            car.Live(second, 0x0C, 0x0C, 0x80).Live(second, 0x42, (byte)0x36, (byte)0x4C).Live(second, 0x05, 130);
        }

        car.Segment(2).Live(3, 0x0C, 0x0C, 0x80).Live(4, 0x42, 0x2E, 0xE0).Live(5, 0x42, 0x36, 0x4C);
        DiagnosticInvestigationReport report = car.Report();
        var replay = new ReplayMonitor();
        replay.LoadReport(report, [.. DiagnosticSensorCatalogBuilder.Build(report)], 0);
        var list = (ComboBox)replay.FindName("KeyMomentList");
        KeyMomentRow[] rows = [.. list.Items.Cast<KeyMomentRow>()];

        list.SelectedIndex = Array.FindIndex(rows, static r => r.Moment.Kind == KeyMomentKind.LowestBatteryVoltage);

        Assert.That(replay.Comparison.Pinned.Select(static p => p.SignalId),
            Is.EqualTo(new[] { "obd.control_module_voltage", "obd.engine_speed" }));
        Assert.That(((ComboBox)replay.FindName("Segments")).SelectedItem, Is.EqualTo(2));
        Assert.That(replay.PlayheadTicks, Is.EqualTo(4_000_000L));
        Assert.That(list.SelectedIndex, Is.EqualTo(-1), "the same moment can be chosen again");
    }

    [Test]
    public void ARecordingWithoutMomentsHidesTheList()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording().Report();
        var replay = new ReplayMonitor();
        replay.LoadReport(report, [], 0);

        Assert.That(((StackPanel)replay.FindName("KeyMomentPanel")).Visibility, Is.EqualTo(System.Windows.Visibility.Collapsed));
    }
}
