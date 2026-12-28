using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Findings;

namespace OpenVehicleLab.Desktop.Tests.Findings;

/// <summary>Calculated signals on screen. All readings are invented.</summary>
[TestFixture]
public sealed class DerivedSignalRowsTests
{
    [Test]
    public void EverySignalOfTheCatalogueIsListedWithAValueOrAReason()
    {
        var car = new SyntheticRecording();
        car.Live(0, 0x06, 0x80).Live(0.1, 0x07, 0x99).Live(1, 0x06, 0x80).Live(1.1, 0x07, 0x80);
        IReadOnlyList<DerivedSignalRow> rows = DerivedSignalRow.From(car.Report());

        Assert.That(rows.Select(r => r.SignalId).Distinct(), Is.EqualTo(DerivedSignalCatalog.All.Select(d => d.SignalId)));
        DerivedSignalRow trim = rows.Single(r => r.SignalId == DerivedSignalCatalog.TotalFuelTrimBank1);
        Assert.That((trim.Name, trim.SourceEcu, trim.Value, trim.Unit, trim.FormulaVersion), Is.EqualTo(("Total fuel trim, bank 1", "7E8", "0", "%", "1.0.0")));
        Assert.That(trim.State, Does.StartWith("Calculated").And.Contain("latest of"));

        DerivedSignalRow[] missing = [.. rows.Where(r => r.SignalId != DerivedSignalCatalog.TotalFuelTrimBank1)];
        Assert.That(missing.Select(r => r.Value).Distinct(), Is.EqualTo("Not assessed".Split('|')));
        Assert.That(missing.Select(r => r.State), Has.None.Empty);
    }

    [Test]
    public void AirFlowFromLoadSaysThatPressureWasNotMeasured()
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < 4; i++)
        {
            car.Live(i, 0x0C, 0x0C, 0x80).Live(i, 0x10, 0x03, 0xE8).Live(i, 0x0F, 60).Live(i, 0x33, 100).Live(i, 0x04, 102);
        }

        DerivedSignalRow air = DerivedSignalRow.From(car.Report()).First(r => r.SignalId == DerivedSignalCatalog.MafVsSpeedDensityRatio);
        Assert.That(air.Value, Is.Not.EqualTo("Not assessed"), air.State);
        Assert.That(air.Subject, Does.Contain("barometric pressure and load").And.Contain("not measured"));
    }
}
