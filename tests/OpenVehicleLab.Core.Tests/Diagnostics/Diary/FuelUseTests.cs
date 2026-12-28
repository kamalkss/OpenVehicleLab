using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;
using static OpenVehicleLab.Core.Tests.Diagnostics.Diary.DiaryEntries;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Diary;

/// <summary>Fuel use is only given between two full tanks. In every other case there are words and no number.</summary>
[TestFixture]
public sealed class FuelUseTests
{
    [Test]
    public void TwoFullTanksGiveTheFuelUse()
    {
        FuelUse use = FuelUse.Of([Fuel(9, 10_500, 40), Fuel(1, 10_000, 55)]);

        Assert.Multiple(() =>
        {
            Assert.That(use["fuel-1"].WhyNot, Does.StartWith("The first full tank."));
            Assert.That(use["fuel-9"].LitresPer100Km, Is.EqualTo(8m));
            Assert.That(use["fuel-9"].MilesPerGallon, Is.EqualTo(35.31m).Within(0.01m));
            Assert.That(use["fuel-9"].Text, Is.EqualTo("8.0 L/100 km (35.3 mpg UK) over 500 km"));
        });
    }

    [Test]
    public void FuelOfAPartFilledTankCountsAtTheNextFullTank()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(5, 10_300, 15, full: false), Fuel(7, null, 5, full: false), Fuel(9, 10_500, 20)]);

        Assert.That(use["fuel-5"].LitresPer100Km, Is.Null);
        Assert.That(use["fuel-5"].WhyNot, Does.StartWith("Not a full tank."));
        Assert.That(use["fuel-9"].LitresPer100Km, Is.EqualTo(8m));
    }

    [Test]
    public void AForgottenFillUpGivesNoNumberAndTheNextOneIsGoodAgain()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(5, 11_000, 40, missed: true), Fuel(9, 11_500, 40)]);

        Assert.That((use["fuel-5"].LitresPer100Km, use["fuel-5"].WhyNot), Is.EqualTo(((decimal?)null, "A fill-up before this one is not in the diary.")));
        Assert.That(use["fuel-9"].LitresPer100Km, Is.EqualTo(8m));
        Assert.That(use.Kilometres, Is.EqualTo(500));
    }

    [Test]
    public void AForgottenFillUpBeforeAPartFilledTankStillCounts()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(5, 10_300, 15, full: false, missed: true), Fuel(9, 10_500, 20)]);

        Assert.That(use["fuel-9"].WhyNot, Is.EqualTo("A fill-up before this one is not in the diary."));
    }

    [Test]
    public void AMileageThatGoesBackGivesNoNumber()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(5, 9_000, 40), Fuel(6, 9_000, 1), Fuel(9, 9_500, 40)]);

        Assert.That(use["fuel-5"].WhyNot, Does.StartWith("The mileage is lower than at an earlier fill-up."));
        Assert.That(use["fuel-6"].WhyNot, Does.StartWith("The mileage is the same as at the last full tank."));
        Assert.That(use["fuel-9"].LitresPer100Km, Is.EqualTo(8m));
    }

    [Test]
    public void AFullTankWithoutAMileageIsCountedLater()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(5, null, 20), Fuel(9, 10_500, 20)]);

        Assert.That(use["fuel-5"].WhyNot, Does.StartWith("There is no mileage."));
        Assert.That(use["fuel-9"].LitresPer100Km, Is.EqualTo(8m));
    }

    [Test]
    public void MilesAndKilometresCanBeMixed()
    {
        VehicleHistoryEntry miles = Fuel(9, null, 45.46090m) with { Odometer = new Odometer(10_400, InMiles: true) };
        FuelUse use = FuelUse.Of([Fuel(1, 10_000 * 1.609344m, 55), miles]);

        Assert.That(use["fuel-9"].MilesPerGallon, Is.EqualTo(40m).Within(0.0001m));
        Assert.That(use["fuel-9"].Text, Does.EndWith("over 400 miles"));
    }

    /// <summary>The mean of the single results would give a short trip as much weight as a long one.</summary>
    [Test]
    public void TheAverageIsAllFuelOverAllDistance()
    {
        FuelUse use = FuelUse.Of([Fuel(1, 10_000, 55), Fuel(2, 10_100, 20), Fuel(9, 11_000, 60)]);

        Assert.That((use.Kilometres, use.LitresPer100Km), Is.EqualTo((1000m, 8m)));
        Assert.That(use.Summary, Is.EqualTo("8.0 L/100 km (35.3 mpg UK) over 1,000 km, from 2 full tanks"));
    }

    [Test]
    public void WithoutAResultTheSummarySaysWhatIsNeeded()
    {
        Assert.That(FuelUse.Of([]).Summary, Is.EqualTo("Add two fill-ups with a full tank and the mileage. Then the fuel use is shown here."));
        VehicleHistoryEntry undated = Fuel(1, 10_000, 55) with { UserEventDate = null };
        Assert.That(FuelUse.Of([undated])["fuel-1"].WhyNot, Is.EqualTo("There is no date."));
    }
}
