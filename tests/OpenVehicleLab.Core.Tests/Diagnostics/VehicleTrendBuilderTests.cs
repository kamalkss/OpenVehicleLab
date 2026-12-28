#pragma warning disable CA1861 // Expected values read best beside their assertion.
using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Trends;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Wave 12. Every car, value and date is invented.</summary>
[TestFixture]
public sealed class VehicleTrendBuilderTests
{
    private static readonly DateTimeOffset January = new(2026, 1, 10, 9, 0, 0, TimeSpan.Zero);

    [Test]
    public void SessionsAreOrderedByTimeAndAnUnreadMetricHasNoPoint()
    {
        VehicleTrendReport report = Build(
        [
            Session("later", 60, Warm(0x0E, 0x10)),
            Session("unread", 30, new SyntheticRecording().Live(1, 0x05, 130)),
            Session("first", 0, Warm(0x0D, 0xAC)),
        ]);

        TrendSeries voltage = Series(report, TrendMetricKind.BatteryVoltageMin);
        Assert.That(voltage.Points.Select(static p => p.SessionId), Is.EqualTo(new[] { "first", "later" }));
        Assert.That(voltage.Points.Select(static p => p.Value), Is.EqualTo(new[] { 3.5m, 3.6m }));
        Assert.That(voltage.MissingSessionsCount, Is.EqualTo(1));
        Assert.That(report.SessionCount, Is.EqualTo(3));
        Assert.That(report.Series.SelectMany(static s => s.Points).Where(static p => p.SessionId == "unread"), Is.Empty);
    }

    [Test]
    public void FuelTrimIsTheMedianOfWarmIdleReadingsOnly()
    {
        var recording = new SyntheticRecording()
            .Live(0, 0x0C, 0x0C, 0x80).Live(0, 0x05, 130).Live(0.1, 0x07, 0x88)  // idle, warm: +6.25 %
            .Live(5, 0x0C, 0x0C, 0x80).Live(5, 0x05, 130).Live(5.1, 0x07, 0x90)  // idle, warm: +12.5 %
            .Live(10, 0x0C, 0x27, 0x10).Live(10, 0x05, 130).Live(10.1, 0x07, 0xFF) // 2500 rpm
            .Live(15, 0x0C, 0x0C, 0x80).Live(15, 0x05, 60).Live(15.1, 0x07, 0x00); // cold

        TrendSeries trim = Series(Build([Session("a", 0, recording)]), TrendMetricKind.FuelTrimBank1Median);

        Assert.That(trim.Points.Single().Value, Is.EqualTo(9.375m));
        Assert.That(Series(Build([Session("a", 0, recording)]), TrendMetricKind.FuelTrimBank2Median).Points, Is.Empty);
    }

    [Test]
    public void MisfiresAreCountedPerCylinderAndCatalystMarginIsTheTightest()
    {
        var recording = new SyntheticRecording()
            .Raw(1, "7E8", 0x06, 0xA2, "46A20C2400030000FFFF")
            .Raw(2, "7E8", 0x06, 0xA3, "46A30C2400000000FFFF")
            .Raw(3, "7E8", 0x06, 0x21, "46218024005000000064218124006300000064");

        VehicleTrendReport report = Build([Session("a", 0, recording)]);

        Assert.That(Series(report, TrendMetricKind.CylinderMisfirePeak).Points.Select(static p => (p.SubLabel, p.Value)),
            Is.EqualTo(new[] { ("Cyl 1", 3m), ("Cyl 2", 0m) }));
        Assert.That(Series(report, TrendMetricKind.CylinderMisfireTotal).Points.Single().Value, Is.EqualTo(3m));
        TrendPoint margin = Series(report, TrendMetricKind.CatalystMarginPercent).Points.Single();
        Assert.That((margin.SubLabel, margin.Value), Is.EqualTo(("Bank 1", 1m)));
    }

    [TestCase(EvidenceOrigin.Synthetic, "slot-1", "mine")]
    [TestCase(EvidenceOrigin.Physical, "slot-1", "real")]
    [TestCase(EvidenceOrigin.Synthetic, null, "unlabelled")]
    [TestCase(EvidenceOrigin.Unknown, "slot-1", "")]
    public void CarsLabelsAndOriginsAreNeverMixed(EvidenceOrigin origin, string? slot, string expected)
    {
        BaselineSessionSnapshot mine = Session("mine", 0, Warm(0x36, 0x4C)) with { GarageSlotId = "slot-1" };
        VehicleTrendReport report = VehicleTrendBuilder.Build(
        [
            mine,
            mine with { SessionId = "real", EvidenceOrigin = EvidenceOrigin.Physical },
            mine with { SessionId = "twin", GarageSlotId = "slot-2" },
            mine with { SessionId = "other", VehicleKey = "another-car" },
            mine with { SessionId = "unlabelled", GarageSlotId = null },
        ], [], "car", slot, origin);

        Assert.That(string.Join(',', Series(report, TrendMetricKind.BatteryVoltageMin).Points.Select(static p => p.SessionId)), Is.EqualTo(expected));
        Assert.That(report.ExcludedSessionsNote, Is.Not.Empty);
    }

    [Test]
    public void DiaryRepairsOfThisCarAreMarkedOnTheirDay()
    {
        VehicleTrendReport report = Build([Session("a", 0, Warm(0x36, 0x4C))],
        [
            Entry("Coil replaced", VehicleHistoryEntryKind.RepairEvent, "2026-02-03"),
            Entry("Oil", VehicleHistoryEntryKind.MaintenanceEvent, "2026-01-20"),
            Entry("Note", VehicleHistoryEntryKind.UserNote, "2026-01-21"),
            Entry("Undated", VehicleHistoryEntryKind.RepairEvent, null),
            Entry("Twin", VehicleHistoryEntryKind.RepairEvent, "2026-01-22") with { GarageSlotId = "slot-2" },
            Entry("Other car", VehicleHistoryEntryKind.RepairEvent, "2026-01-23") with { VehicleProfileId = "another-car" },
        ]);

        Assert.That(report.RepairMarkers.Select(static m => m.Label), Is.EqualTo(new[] { "Oil", "Coil replaced" }));
        Assert.That(report.RepairMarkers[0].DateUtc, Is.EqualTo(new DateTimeOffset(2026, 1, 20, 0, 0, 0, TimeSpan.Zero)));
        Assert.That(report.ExcludedSessionsNote, Does.Contain("1 repair or maintenance without a readable date"));
    }

    private static SyntheticRecording Warm(byte voltageHigh, byte voltageLow) =>
        new SyntheticRecording().Live(1, 0x42, voltageHigh, voltageLow);

    private static BaselineSessionSnapshot Session(string id, int daysLater, SyntheticRecording recording) => new(
        id, January.AddDays(daysLater), EvidenceOrigin.Synthetic, "car", false, "esp32", [], recording.Report(EvidenceOrigin.Synthetic));

    private static VehicleTrendReport Build(ImmutableArray<BaselineSessionSnapshot> sessions, ImmutableArray<VehicleHistoryEntry> history = default) =>
        VehicleTrendBuilder.Build(sessions, history, "car", null, EvidenceOrigin.Synthetic);

    private static TrendSeries Series(VehicleTrendReport report, TrendMetricKind kind) => report.Series.Single(s => s.Metric == kind);

    private static VehicleHistoryEntry Entry(string title, VehicleHistoryEntryKind kind, string? day) => new(
        title, VehicleHistoryEntry.SupportedFormatVersion, "car", "Car", kind, "test", null, day, title, "", null, null, null,
        ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], "2026-03-01 00:00:00 UTC");
}
