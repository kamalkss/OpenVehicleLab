using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;
using static OpenVehicleLab.Core.Tests.Diagnostics.Diary.DiaryEntries;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Diary;

/// <summary>One timeline of what the person wrote and what was read from the car.</summary>
[TestFixture]
public sealed class CarDiaryTests
{
    private static readonly string[] NewestFirst = ["Reading 5 Jan", "Oil", "Reading 2 Jan", "Old note"];

    [Test]
    public void ReadingsAndEntriesAreOneListWithTheNewestFirst()
    {
        CarDiary diary = CarDiary.Build(
            [Entry("n", VehicleHistoryEntryKind.UserNote, null, "Old note"), Entry("m", VehicleHistoryEntryKind.MaintenanceEvent, "2026-01-04", "Oil")],
            [Reading(2), Reading(5)]);

        Assert.That(diary.Items.Select(static i => i.Title), Is.EqualTo(NewestFirst));
        Assert.That(diary.Items[^1].When, Is.EqualTo("Date not known"));
        Assert.That(diary.Items[1].When, Is.EqualTo("4 Jan 2026"));
        Assert.That(diary.Items.Select(static i => i.Key), Is.Unique);
    }

    [Test]
    public void AReadingWithAMarkIsShownOnce()
    {
        VehicleHistoryEntry mark = Entry("sess", VehicleHistoryEntryKind.DiagnosticRecording, null) with
        {
            SessionId = "s2", WorkspaceRoot = "C:\\CARS\\", IsUserDesignatedHealthy = true, AssociatedDtcs = ["P0301"], RecordedTimestampUtc = "2026-01-02 10:00:00 UTC",
        };

        DiaryItem item = CarDiary.Build([mark], [Reading(2)]).Items.Single();
        Assert.That((item.Title, item.Notes), Is.EqualTo(("Reading 2 Jan", "You marked the car as healthy in this reading.")));
        Assert.That(item.Codes, Has.One.EqualTo("P0301"));
        Assert.That(item.IsYours, Is.False);

        // Without its file it is still in the list, without its technical name.
        item = CarDiary.Build([mark with { Title = "Session 's2'" }], []).Items.Single();
        Assert.That((item.Title, item.When), Is.EqualTo(("A recording that is linked to this car", "2 Jan 2026")));
    }

    /// <summary>The app also stores which recording was open when a repair was written down. That does not make it a reading.</summary>
    [Test]
    public void ARepairThatNamesARecordingStaysARepair()
    {
        VehicleHistoryEntry repair = Entry("r", VehicleHistoryEntryKind.RepairEvent, "2026-01-02") with { SessionId = "s2", WorkspaceRoot = "C:\\cars" };

        Assert.That(CarDiary.Build([repair], [Reading(2)]).Items, Has.Length.EqualTo(2));
    }

    [TestCase(2, 5, "Reading 2 Jan", "Reading 5 Jan")]
    [TestCase(2, 4, "Reading 2 Jan", "Reading 4 Jan")]
    public void ARepairIsComparedWithTheNearestReadings(int first, int second, string before, string after)
    {
        CarDiary diary = CarDiary.Build([Entry("r", VehicleHistoryEntryKind.RepairEvent, "2026-01-04")], [Reading(1), Reading(first), Reading(second), Reading(9)]);

        RepairReadings around = diary.Around(diary.Items.Single(static i => i.Kind == DiaryKind.Repair));
        Assert.That((around.Before?.Name, around.After?.Name), Is.EqualTo((before, second == 4 ? "Reading 9 Jan" : after)));
    }

    [Test]
    public void TwoReadingsOnTheDayOfTheRepairAreBeforeAndAfter()
    {
        CarDiary diary = CarDiary.Build([Entry("r", VehicleHistoryEntryKind.RepairEvent, "2026-01-04")], [Reading(4, 9), Reading(4, 17)]);

        RepairReadings around = diary.Around(diary.Items.Single(static i => i.Kind == DiaryKind.Repair));
        Assert.That((around.Before?.Recorded.Hour, around.After?.Recorded.Hour), Is.EqualTo(((int?)9, (int?)17)));
    }

    [TestCase(1, "There is no reading after this repair.")]
    [TestCase(9, "There is no reading before this repair.")]
    [TestCase(4, "There is only one reading on the day of this repair, so it is not clear if it was before or after.")]
    public void AMissingReadingIsSaid(int day, string why)
    {
        CarDiary diary = CarDiary.Build([Entry("r", VehicleHistoryEntryKind.RepairEvent, "2026-01-04")], [Reading(day)]);

        RepairReadings around = diary.Around(diary.Items.Single(static i => i.Kind == DiaryKind.Repair));
        Assert.That(around.WhyNot, Is.EqualTo(why));
    }

    [Test]
    public void TheCsvHasNoFoldersOrSessionsAndNoFormulas()
    {
        CarDiary diary = CarDiary.Build(
            [Fuel(1, 10_000, 55), Fuel(9, 10_500, 40), Entry("r", VehicleHistoryEntryKind.RepairEvent, "2026-01-04", "=1+1", "two\nlines, \"quoted\"") with { WorkspaceRoot = "C:\\cars", SessionId = "s2" }],
            [Reading(2)]);
        using var writer = new StringWriter();
        DiaryCsv.Write(diary, writer);

        string text = writer.ToString();
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.StartWith("Date,Type,Title,Notes,Fault codes,Mileage,Mileage unit,Litres,Full tank,L/100 km,mpg (UK)"));
            Assert.That(text, Does.Contain("2026-01-09,Fuel,").And.Contain(",10500,km,40,yes,8.00,35.31"));
            Assert.That(text, Does.Contain("\"two").And.Contain("\"\"quoted\"\""));
            Assert.That(text, Does.Not.Contain(",=1+1").And.Not.Contain("C:\\").And.Not.Contain("s2"));
        });
    }

    [TestCase("2026-01-04", "2026-01-04")]
    [TestCase("4/1/2026", "2026-01-04")]
    [TestCase(" 4 Jan 2026 ", "2026-01-04")]
    [TestCase("04.01.2026", "2026-01-04")]
    [TestCase("31/2/2026", null)]
    [TestCase("yesterday", null)]
    [TestCase("4/1/26", null)]
    public void DatesAreReadDayFirst(string typed, string? expected) =>
        Assert.That(DiaryInput.Date(typed)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(expected));

    [TestCase("82350", 82350)]
    [TestCase("82,350", 82350)]
    [TestCase("82.350", 82350)]
    [TestCase("1 082 350", 1082350)]
    [TestCase("82350.4", 82350.4)]
    [TestCase("82,350.4", 82350.4)]
    [TestCase("0", 0)]
    [TestCase("-5", null)]
    [TestCase("12,34,5", null)]
    [TestCase("99999999", null)]
    [TestCase("abc", null)]
    public void MileageKnowsThousands(string typed, double? expected) => Assert.That(DiaryInput.Mileage(typed), Is.EqualTo((decimal?)expected));

    [TestCase("45.32", 45.32)]
    [TestCase("45,32", 45.32)]
    [TestCase("45,321", 45.321)]
    [TestCase("0", null)]
    [TestCase("1,045.2", null)]
    [TestCase("1001", null)]
    public void LitresTakeAPointOrAComma(string typed, double? expected) => Assert.That(DiaryInput.Litres(typed), Is.EqualTo((decimal?)expected));

    private static DiaryReading Reading(int day, int hour = 12) =>
        new($"Reading {day} Jan", new DateTime(2026, 1, day, hour, 0, 0, DateTimeKind.Local), "s" + day.ToString(System.Globalization.CultureInfo.InvariantCulture), "C:\\cars");
}
