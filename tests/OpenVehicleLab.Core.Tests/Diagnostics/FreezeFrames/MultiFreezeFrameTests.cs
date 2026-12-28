using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.FreezeFrames;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Diagnostics.FreezeFrames;

/// <summary>Several snapshot records of one code. Layouts and bytes are invented.</summary>
[TestFixture]
public sealed class MultiFreezeFrameTests
{
    private static readonly VehicleApplicabilityProfile Car = new("synthetic-car", "1.0", manufacturer: "Synthetic", model: "Demo");

    // Record number, then identifier 1001 (rpm, two bytes) and 1002 (temperature, one byte). Sent out of order.
    private static string Record(byte number, ushort rpm, byte temp) => $"{number:X2}02" + $"1001{rpm:X4}" + $"1002{temp:X2}";

    private static DiagnosticInvestigationReport Report(params string[] records) => OfflineDiagnosticInvestigator.Investigate(
        Car,
        null,
        [new DiagnosticResponseEnvelope("7E8", 0x19, "59040AA61309" + string.Concat(records), ExpectedSubFunction: 0x04)],
        vehicleDefinition: UdsRecordTests.Definition().Pack);

    private static readonly decimal[] Speeds = [800m, 1500m, 2600m, 3100m, 700m];

    private static DiagnosticInvestigationReport FiveRecords() => Report(
        Record(3, 3100, 90), Record(0, 800, 90), Record(1, 1500, 90), Record(4, 700, 90), Record(2, 2600, 90));

    [Test]
    public void FiveRecordsGiveEachSignalInRecordOrderWithItsChange()
    {
        MultiFreezeFrameTimeline timeline = MultiFreezeFrameBuilder.Build(FiveRecords()).Single();

        Assert.That((timeline.SourceEcu, timeline.DisplayCode), Is.EqualTo(("7E8", "P0AA6-13")));
        Assert.That(timeline.Frames.Select(static f => f.RecordNumber), Is.EqualTo(Enumerable.Range(0, 5).Select(static n => (byte)n)));
        FreezeFrameSignalDelta rpm = timeline.Signals.Single(static s => s.SignalId == "test.rpm");
        Assert.That(rpm.ValuesByRecord.Values, Is.EqualTo(Speeds));
        Assert.That((rpm.FirstValue, rpm.LastValue, rpm.SignedDelta, rpm.Changed), Is.EqualTo((800m, 700m, -100m, true)));
        FreezeFrameSignalDelta temp = timeline.Signals.Single(static s => s.SignalId == "test.temp");
        Assert.That((temp.SignedDelta, temp.Changed), Is.EqualTo((0m, false)));
    }

    [Test]
    public void OneRecordIsNotATimeline()
    {
        Assert.That(MultiFreezeFrameBuilder.Build(Report(Record(0, 800, 90))), Is.Empty);
    }

    [Test]
    public void TheCheckUpAndTheReportShowTheChangeWithoutClaimingAnOrderInTime()
    {
        DiagnosticInvestigationReport report = FiveRecords();
        CheckUpItem item = CheckUpBuilder.Build(report, "test", "Complete").Sections
            .Single(static s => s.Topic == CheckUpTopic.FreezeFrame).Items
            .Single(static i => i.Title.StartsWith("Change across", StringComparison.Ordinal));
        using var html = new StringWriter();
        HtmlReportWriter.Write(new SessionReport(report, new Dictionary<byte, bool>(), "synthetic", "Complete"), html);

        Assert.That(item.Title, Is.EqualTo("Change across records 0 to 4 of P0AA6-13"));
        Assert.That(item.Text, Does.Contain("does not know which was saved first"));
        Assert.That(item.Rows.Select(static r => r.Value), Has.Some.EqualTo("800 → 700 rpm (-100)"));
        Assert.That(item.Rows.Select(static r => r.Value), Has.Some.EqualTo("90 degC in every record"));
        Assert.That(html.ToString(), Does.Contain("Record 4").And.Contain("3100"));
    }
}
