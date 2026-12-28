#pragma warning disable CA1861 // Expected values are clearest inline.
using System.Windows.Controls;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Cockpit;
using OpenVehicleLab.Desktop.Controls.Instruments;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.Cockpit;

/// <summary>Wave 12. Every value is invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CockpitDashboardModelTests
{
    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [Test]
    public void GaugesShowTheValueOfThePlayheadTime()
    {
        var model = new CockpitDashboardModel(Recording().Report());

        CockpitGaugeSnapshot first = model.At(1, 1_000_000);
        CockpitGaugeSnapshot later = model.At(1, 5_000_000);

        Assert.That(first.EngineRpm, Is.EqualTo(new CockpitReading(GaugeVisualState.Valid, 800m)));
        Assert.That(later.EngineRpm.Value, Is.EqualTo(2000m));
        Assert.That(later.CoolantTemp.Value, Is.EqualTo(90m));
    }

    [Test]
    public void AnUnreadSensorIsNotReadAndAStaleOrLaterOneIsMissing()
    {
        var model = new CockpitDashboardModel(Recording().Report());

        Assert.That(model.At(1, 5_000_000).LtftBank1, Is.EqualTo(new CockpitReading(GaugeVisualState.NotRead)));
        Assert.That(model.At(1, 500_000).EngineRpm, Is.EqualTo(new CockpitReading(GaugeVisualState.Missing)), "read only later");
        Assert.That(model.At(1, 60_000_000).EngineRpm.State, Is.EqualTo(GaugeVisualState.Missing), "too old");
        Assert.That(model.At(2, 5_000_000).EngineRpm.State, Is.EqualTo(GaugeVisualState.Missing), "another clock");
    }

    [Test]
    public void MisfireCountsAreMarkedOnlyWhenTheyOccurred()
    {
        CockpitGaugeSnapshot now = new CockpitDashboardModel(Recording()
            .Raw(1, "7E8", 0x06, 0xA2, "46A20C2400030000FFFF")
            .Raw(1, "7E8", 0x06, 0xA3, "46A30C2400000000FFFF")
            .Raw(1, "7E8", 0x06, 0xA4, "46A40C24000900000005")
            .Report()).At(1, 5_000_000);

        Assert.That(now.CylinderMisfires, Is.EqualTo(new[]
        {
            new CylinderMisfireCount(1, 3, GaugeVisualState.Caution),
            new CylinderMisfireCount(2, 0, GaugeVisualState.Valid),
            new CylinderMisfireCount(3, 9, GaugeVisualState.Fault),
        }));
    }

    [Test]
    public void LiveValuesThatAreOldAreNotShownAsCurrent()
    {
        CockpitGaugeSnapshot live = CockpitDashboardModel.FromLive(
            [new CockpitLiveSample("obd.engine_speed", 750m, false), new CockpitLiveSample("obd.coolant_temp", 80m, true)]);

        Assert.That(live.EngineRpm.Value, Is.EqualTo(750m));
        Assert.That(live.CoolantTemp, Is.EqualTo(new CockpitReading(GaugeVisualState.Missing)));
        Assert.That(live.BatteryVoltage.State, Is.EqualTo(GaugeVisualState.NotRead));
    }

    [TestCase(GaugeVisualState.Missing)]
    [TestCase(GaugeVisualState.NotRead)]
    public void AGaugeWithoutAValueShowsDashesAndNeverZero(GaugeVisualState state)
    {
        var gauge = new ArcGaugeControl { Title = "Engine", ValueText = "0", Unit = "rpm", NormalizedFill = 0.5, VisualState = state };

        Assert.That(gauge.ShownText, Is.EqualTo("--"));
        Assert.That(gauge.ShowsFill, Is.False);
    }

    [Test]
    public void ReplayMovesTheGaugesWithThePlayhead()
    {
        DiagnosticInvestigationReport report = Recording().Report();
        var replay = new ReplayMonitor();
        replay.LoadReport(report, [.. DiagnosticSensorCatalogBuilder.Build(report)], 0);
        replay.PinSignals(["obd.engine_speed"]);
        var seek = (Slider)replay.FindName("Seek");
        var panel = (CockpitDashboardPanel)replay.FindName("Cockpit");

        seek.Value = 0;
        Assert.That(panel.Gauge("Engine speed")!.ShownText, Is.EqualTo("800"));
        seek.Value = 1;
        Assert.That(panel.Gauge("Engine speed")!.ShownText, Is.EqualTo("2000"));
        Assert.That(panel.Gauge("LTFT bank 1"), Is.Null, "a sensor that was not read has no gauge");
    }

    private static SyntheticRecording Recording() => new SyntheticRecording()
        .Live(1, 0x0C, 0x0C, 0x80).Live(1, 0x05, 130)
        .Live(5, 0x0C, 0x1F, 0x40).Live(5, 0x05, 130);
}
