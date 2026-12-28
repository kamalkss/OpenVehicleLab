using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Tests.Baselines;

/// <summary>Two invented cars of one model, told apart only by their labels.</summary>
[TestFixture]
public sealed class BaselineGarageSlotTests
{
    [Test]
    public async Task ARecordingOfAnotherCarSlotIsExcludedWithThatReason()
    {
        VehicleHistoryEntry[] history = [Entry("mine", 1, "blue"), Entry("other", 2, "red"), Entry("old", 3, null)];
        var model = new BaselineModel();

        await model.CompareAsync(
            BaselineModelTests.Loaded("s", 20, BaselineModelTests.Trims(0x80)),
            "car",
            history,
            (reference, _) => Task.FromResult(BaselineModelTests.Loaded(
                reference.SessionId, int.Parse(history.Single(h => h.SessionId == reference.SessionId).RecordedTimestampUtc![8..10], System.Globalization.CultureInfo.InvariantCulture), BaselineModelTests.Trims(0x80))),
            CancellationToken.None,
            garageSlotId: "blue");

        Assert.That(model.Excluded.Single(e => e.SessionId == "other").Reason, Does.Contain("car's slot").Or.Contain("garage slot"));
        Assert.That(model.Excluded.Select(e => e.SessionId), Has.None.EqualTo("mine").And.None.EqualTo("old"));
    }

    [Test]
    public void TheMarkKeepsTheLabelOfTheCar()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-slot-").FullName;
        try
        {
            var store = new LocalVehicleHistoryStore(Path.Combine(folder, "history.json"));
            LoadedDiagnosticSession session = BaselineModelTests.Loaded("s", 20, BaselineModelTests.Trims(0x80));

            HealthyDesignation.Set(store, session, "car", "Invented car", healthy: true, garageSlotId: "blue");

            Assert.That(store.LoadAll().Single().GarageSlotId, Is.EqualTo("blue"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static VehicleHistoryEntry Entry(string id, int day, string? slot) => new(
        "e-" + id, VehicleHistoryEntry.SupportedFormatVersion, "car", "", VehicleHistoryEntryKind.DiagnosticRecording, "test", $"2026-06-{day:00} 12:00:00 UTC", null,
        "Invented", "", id, @"C:\invented", null, ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], "2026-06-20 08:00:00 UTC")
    {
        IsUserDesignatedHealthy = true,
        GarageSlotId = slot,
    };
}
