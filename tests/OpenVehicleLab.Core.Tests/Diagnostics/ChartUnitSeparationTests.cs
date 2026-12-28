using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Review finding R-004: a chart must plot only the observations of the selected catalog row (same SignalId, different unit).</summary>
[TestFixture]
public sealed class ChartUnitSeparationTests
{
    private static ImportedMeasurementObservation Csv(long idx, string unit, long value) =>
        new("obd.coolant_temp", unit, CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(value, 0), idx, 1, idx * 1000, idx, "import/csv");

    [Test]
    public void EachUnitRowChartContainsOnlyItsOwnSamples()
    {
        // Hand-chosen: degC 20,30 vs degF 68,185. A merged chart would span 20..185.
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: null, sessionId: "r004", evidenceDigest: null,
            clockSegments: [new ClockSegment(1, "src", "monotonic", 1_000_000)], lossGapAppendIndices: [],
            importedMeasurements: [Csv(1, "degC", 20), Csv(2, "degF", 68), Csv(3, "degC", 30), Csv(4, "degF", 185)],
            totalPersistedSampleCount: 4, acquisitionSummary: "test");

        var rows = DiagnosticSensorCatalogBuilder.Build(report).Where(r => r.SignalId == "obd.coolant_temp").ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));

        SignalChartProjection c = SignalChartProjection.Build(report, rows.Single(r => r.Unit == "degC"));
        SignalChartProjection f = SignalChartProjection.Build(report, rows.Single(r => r.Unit == "degF"));

        Assert.That((c.TotalValidPoints, c.MinValue, c.MaxValue), Is.EqualTo((2, 20.0, 30.0)));
        Assert.That((f.TotalValidPoints, f.MinValue, f.MaxValue), Is.EqualTo((2, 68.0, 185.0)));
    }
}
