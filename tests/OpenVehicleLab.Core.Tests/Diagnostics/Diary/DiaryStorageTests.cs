using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using static OpenVehicleLab.Core.Tests.Diagnostics.Diary.DiaryEntries;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Diary;

/// <summary>Old history files still open, and nothing a person wrote is ever dropped to make room.</summary>
[TestFixture]
public sealed class DiaryStorageTests
{
    private string _directory = string.Empty;

    private string File => Path.Combine(_directory, "history.json");

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("ovl-diary-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void FuelAndMileageAreKeptAsTheyWereTyped()
    {
        VehicleHistoryEntry fuel = Fuel(1, null, 45.32m, full: false, missed: true) with { Odometer = new Odometer(82_350.4m, InMiles: true) };
        new LocalVehicleHistoryStore(File).Upsert(fuel);

        VehicleHistoryEntry read = new LocalVehicleHistoryStore(File).LoadForVehicle(Car).Single();
        Assert.That((read.Odometer, read.Fuel, read.EntryKind), Is.EqualTo((fuel.Odometer, fuel.Fuel, VehicleHistoryEntryKind.FuelFillUp)));
        Assert.That(System.IO.File.ReadAllText(File), Does.Not.Contain("Kilometres"), "only what was typed is stored");
    }

    /// <summary>The text is a file of the app before the diary, with only the old fields.</summary>
    [Test]
    public void AFileFromBeforeTheDiaryStillOpens()
    {
        System.IO.File.WriteAllText(File, """
            [{"EntryId":"a","FormatVersion":"ovl.vehicle-history.v1","VehicleProfileId":"lexus-is250-2011","VehicleSummary":"Car","EntryKind":5,
              "EntrySource":"User Entry (unverified)","RecordedTimestampUtc":null,"UserEventDate":"2025-06","Title":"Repair","Notes":"","SessionId":null,
              "WorkspaceRoot":null,"EvidenceDigest":null,"ReferenceCategory":0,"ReferenceTier":0,"OperatingConditions":null,"AssociatedDtcs":["P0301"],
              "CreatedUtc":"2025-06-01 00:00:00 UTC"}]
            """);

        VehicleHistoryEntry entry = new LocalVehicleHistoryStore(File).LoadAll().Single();
        Assert.That((entry.EntryKind, entry.Odometer, entry.Fuel), Is.EqualTo((VehicleHistoryEntryKind.RepairEvent, (Odometer?)null, (FuelFillUp?)null)));
        var item = OpenVehicleLab.Core.Diagnostics.Diary.CarDiary.Build([entry], []).Items.Single();
        Assert.That(item.When, Is.EqualTo("2025-06"), "a date that is not a full day is shown as it was typed");
    }

    [Test]
    public void AFullDiaryRefusesANewEntryAndKeepsTheOldOnes()
    {
        var seed = Enumerable.Range(0, LocalVehicleHistoryStore.MaxEntries)
            .Select(static i => Entry("id-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), VehicleHistoryEntryKind.UserNote, null)).ToList();
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(seed));
        var store = new LocalVehicleHistoryStore(File);

        LocalContextStorageException refused = Assert.Throws<LocalContextStorageException>(() => store.Upsert(Entry("new", VehicleHistoryEntryKind.UserNote, null)))!;
        Assert.That(refused.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Full));
        Assert.That(store.LoadAll().Select(static e => e.EntryId), Is.EqualTo(seed.Select(static e => e.EntryId)));

        store.Upsert(seed[^1] with { Title = "Changed" });
        Assert.That(store.LoadAll(), Has.Count.EqualTo(LocalVehicleHistoryStore.MaxEntries));
        store.Delete("id-3");
        store.Upsert(Entry("new", VehicleHistoryEntryKind.UserNote, null));
        Assert.That(store.LoadAll()[0].EntryId, Is.EqualTo("new"));
    }

    [Test]
    public void ImpossibleFuelIsRefused()
    {
        var store = new LocalVehicleHistoryStore(File);
        Assert.Throws<ArgumentException>(() => store.Upsert(Fuel(1, 10, 0)));
        Assert.Throws<ArgumentException>(() => store.Upsert(Fuel(1, -1, 10)));
        Assert.Throws<ArgumentException>(() => store.Upsert(Entry("f", VehicleHistoryEntryKind.FuelFillUp, "2026-01-01")));
        Assert.That(System.IO.File.Exists(File), Is.False);
    }
}
