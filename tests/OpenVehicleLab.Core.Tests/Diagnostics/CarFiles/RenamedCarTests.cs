using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics.CarFiles;

/// <summary>Two cars got another ID when the car files came. What was saved before must still be found.</summary>
[TestFixture]
public sealed class RenamedCarTests
{
    private string _folder = string.Empty;

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("ovl-renamed-car-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [TestCase("honda-cr-v-2015", "honda-crv-2015")]
    [TestCase("honda-civic-2008", "honda-civic-2008-uk")]
    [TestCase("lexus-is250-2011", "lexus-is250-2011")]
    [TestCase("other-car-1999", "other-car-1999")]
    public void HistoryAndInvestigationsSavedUnderTheOldIdAreFound(string saved, string now)
    {
        var history = new LocalVehicleHistoryStore(Path.Combine(_folder, "history.json"));
        history.Upsert(new VehicleHistoryEntry(
            "e1", VehicleHistoryEntry.SupportedFormatVersion, saved, "A car", VehicleHistoryEntryKind.RepairEvent, "User Entry", null, "2026-12-01",
            "New hose", string.Empty, null, null, null, ReferenceRecordingCategory.None, default, null, [], "2026-12-01 10:00:00 UTC"));
        var guided = new LocalGuidedInvestigationStore(Path.Combine(_folder, "guided.json"));
        var record = new GuidedInvestigationRecord(
            GuidedInvestigationRecord.SupportedFormatVersion, "P0171", "7E8", "s1", saved, "A car", "v1", "none", [1L], [], "first", 1, string.Empty);
        guided.Save(record);

        Assert.That(history.LoadForVehicle(now).Select(static e => (e.Title, e.VehicleProfileId)), Is.EqualTo(new[] { ("New hose", now) }));
        Assert.That(guided.FindMatch("P0171", "7E8", "s1", now)?.ConclusionNote, Is.EqualTo("first"));
        Assert.That(guided.Save(record with { VehicleProfileId = now }).Revision, Is.EqualTo(2), "the same investigation, not a second one");
    }
}
