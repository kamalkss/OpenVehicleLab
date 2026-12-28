using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Local names that tell two cars of one model apart. Every name is invented.</summary>
[TestFixture]
public sealed class GarageSlotTests
{
    [TestCase(null)]
    [TestCase("slot-1")]
    [TestCase("blue-is250")]
    [TestCase("A_2")]
    [TestCase("abcdefghijklmnopqrstuvwxyz012345")]
    public void AShortLocalLabelIsAccepted(string? slot) => Assert.That(GarageSlotValidator.Problem(slot), Is.Null);

    [TestCase("")]
    [TestCase("my car")]
    [TestCase("a.b")]
    [TestCase("ü")]
    [TestCase("abcdefghijklmnopqrstuvwxyz0123456")]
    [TestCase("1HGCM82633A004352")]
    [TestCase("1hgcm82633a004352")]
    [TestCase("car-1HGCM82633A004352")]
    [TestCase("1HGCM826-33A004352")]
    public void AnythingElseIsRefused(string slot) => Assert.That(GarageSlotValidator.Problem(slot), Is.Not.Null);

    [Test]
    public void TheHistoryKeepsTheSlotRefusesAVehicleNumberAndFiltersByIt()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-slot-").FullName;
        try
        {
            var store = new LocalVehicleHistoryStore(Path.Combine(folder, "history.json"));
            store.Upsert(Entry("a", "slot-1"));
            store.Upsert(Entry("b", "slot-2"));
            store.Upsert(Entry("c", null));

            Assert.Multiple(() =>
            {
                Assert.That(Ids(store.LoadForVehicle("car")), Is.EqualTo("cba"));
                Assert.That(Ids(store.LoadForVehicle("car", "slot-1")), Is.EqualTo("ca"), "another car's entries are left out");
                Assert.That(Ids(store.LoadForVehicle("car", CancellationToken.None, "slot-2")), Is.EqualTo("cb"));
                Assert.That(() => store.Upsert(Entry("d", "1HGCM82633A004352")), Throws.ArgumentException);
            });

            // A file changed by hand cannot bring a vehicle number back.
            File.WriteAllText(store.FilePath, File.ReadAllText(store.FilePath).Replace("slot-1", "1HGCM82633A004352", StringComparison.Ordinal));
            Assert.That(store.LoadAll().Single(static e => e.EntryId == "a").GarageSlotId, Is.Null);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void AHistoryFileFromBeforeSlotsStillLoads()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-slot-").FullName;
        try
        {
            var store = new LocalVehicleHistoryStore(Path.Combine(folder, "history.json"));
            store.Upsert(Entry("a", "slot-1"));
            string old = File.ReadAllText(store.FilePath).Replace("\"GarageSlotId\"", "\"Unused\"", StringComparison.Ordinal);
            File.WriteAllText(store.FilePath, old);

            Assert.That(store.LoadAll().Single().GarageSlotId, Is.Null);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string Ids(IReadOnlyList<VehicleHistoryEntry> entries) => string.Concat(entries.Select(static e => e.EntryId));

    private static VehicleHistoryEntry Entry(string id, string? slot) => new(
        id, VehicleHistoryEntry.SupportedFormatVersion, "car", "Invented car", VehicleHistoryEntryKind.UserNote, "test", null, null,
        "Note", "Text", null, null, null, ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [],
        "2026-12-26 10:00:00 UTC", GarageSlotId: slot);
}
