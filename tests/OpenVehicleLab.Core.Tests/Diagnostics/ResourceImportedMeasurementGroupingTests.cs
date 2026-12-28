using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>F-DG2: imported/sample measurements sharing a SignalId must not be merged across Channel or Unit.</summary>
[TestFixture]
public sealed class ResourceImportedMeasurementGroupingTests
{
    private static readonly string[] Celsius = ["20", "30"];
    private static readonly string[] Fahrenheit = ["68", "185"];
    private static readonly string[] ChanA = ["100", "110"];

    private static ImportedMeasurementObservation Csv(long idx, string signal, string? unit, long value, string? channel = "import/csv") =>
        new(signal, unit, CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(value, 0), idx, 1, idx, idx, channel);

    private static ImportedMeasurementObservation Synth(long idx, string signal, string? unit, long value, string channel) =>
        new(signal, unit, CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(value, 0), idx, 1, idx, idx, channel,
            EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared);

    private static DiagnosticInvestigationReport ReportOf(params ImportedMeasurementObservation[] samples) =>
        OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses: null,
            sessionId: "dg2",
            evidenceDigest: null,
            clockSegments: [new ClockSegment(1, "src", "monotonic", 1_000)],
            lossGapAppendIndices: [],
            importedMeasurements: [.. samples],
            totalPersistedSampleCount: samples.Length,
            acquisitionSummary: "test");

    [Test]
    public void SameSignalWithDifferentUnitsProducesSeparateRowsWithSeparateMinMax()
    {
        // Interleaved on purpose: degC 20,30 and degF 68,185 (hand-chosen so a merged range would be 20..185).
        DiagnosticInvestigationReport report = ReportOf(
            Csv(1, "obd.coolant_temp", "degC", 20),
            Csv(2, "obd.coolant_temp", "degF", 68),
            Csv(3, "obd.coolant_temp", "degC", 30),
            Csv(4, "obd.coolant_temp", "degF", 185));

        var rows = DiagnosticSensorCatalogBuilder.Build(report).Where(r => r.SignalId == "obd.coolant_temp").ToArray();

        Assert.That(rows, Has.Length.EqualTo(2));
        DiagnosticSensorCatalogRow c = rows.Single(r => r.Unit == "degC");
        DiagnosticSensorCatalogRow f = rows.Single(r => r.Unit == "degF");
        Assert.That((c.ObservationCount, c.MinValueDisplay, c.MaxValueDisplay, c.ValueDisplay), Is.EqualTo((2, "20", "30", "30")));
        Assert.That((f.ObservationCount, f.MinValueDisplay, f.MaxValueDisplay, f.ValueDisplay), Is.EqualTo((2, "68", "185", "185")));

        // History of each row contains only that row's observations.
        Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, c).Select(h => h.ValueDisplay), Is.EqualTo(Celsius));
        Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, f).Select(h => h.ValueDisplay), Is.EqualTo(Fahrenheit));
    }

    [Test]
    public void SameSignalAndUnitOnDifferentChannelsProducesSeparateRows()
    {
        DiagnosticInvestigationReport report = ReportOf(
            Synth(1, "sim.pressure", "kPa", 100, "chan/a"),
            Synth(2, "sim.pressure", "kPa", 900, "chan/b"),
            Synth(3, "sim.pressure", "kPa", 110, "chan/a"),
            Synth(4, "sim.pressure", "kPa", 910, "chan/b"));

        var rows = DiagnosticSensorCatalogBuilder.Build(report).Where(r => r.SignalId == "sim.pressure").ToArray();

        Assert.That(rows, Has.Length.EqualTo(2));
        DiagnosticSensorCatalogRow a = rows.Single(r => r.ParameterDisplay == "chan/a");
        DiagnosticSensorCatalogRow b = rows.Single(r => r.ParameterDisplay == "chan/b");
        Assert.That((a.MinValueDisplay, a.MaxValueDisplay), Is.EqualTo(("100", "110")));
        Assert.That((b.MinValueDisplay, b.MaxValueDisplay), Is.EqualTo(("900", "910")));
        Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, a).Select(h => h.ValueDisplay), Is.EqualTo(ChanA));
    }

    [Test]
    public void SameSignalUnitAndChannelStillMergesIntoOneRow()
    {
        DiagnosticInvestigationReport report = ReportOf(
            Csv(1, "obd.engine_speed", "rpm", 800),
            Csv(2, "obd.engine_speed", "rpm", 900));

        var rows = DiagnosticSensorCatalogBuilder.Build(report).Where(r => r.SignalId == "obd.engine_speed").ToArray();

        Assert.That(rows, Has.Length.EqualTo(1));
        Assert.That((rows[0].ObservationCount, rows[0].MinValueDisplay, rows[0].MaxValueDisplay), Is.EqualTo((2, "800", "900")));
    }

    [Test]
    public void NullUnitAndNamedUnitAreDistinctGroups()
    {
        DiagnosticInvestigationReport report = ReportOf(
            Csv(1, "obd.x", null, 1),
            Csv(2, "obd.x", "count", 2));

        Assert.That(DiagnosticSensorCatalogBuilder.Build(report).Count(r => r.SignalId == "obd.x"), Is.EqualTo(2));
    }
}
