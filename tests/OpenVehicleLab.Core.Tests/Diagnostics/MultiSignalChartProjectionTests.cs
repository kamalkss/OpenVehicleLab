using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Up to four traces on one clock. Every value is invented.</summary>
[TestFixture]
public sealed class MultiSignalChartProjectionTests
{
    private static ImportedMeasurementObservation Csv(long idx, string signal, string unit, long value, int segment = 1) =>
        new(signal, unit, CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(value, 0), idx, segment, idx * 1_000_000, idx, "import/csv");

    private static DiagnosticInvestigationReport Report() => OfflineDiagnosticInvestigator.Investigate(
        VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: null, sessionId: "multi", evidenceDigest: null,
        clockSegments: [new ClockSegment(1, "src", "monotonic", 1_000_000), new ClockSegment(2, "src", "monotonic", 1_000_000)], lossGapAppendIndices: [],
        importedMeasurements:
        [
            Csv(1, "a", "degC", 20), Csv(2, "b", "rpm", 800), Csv(3, "c", "degC", 50), Csv(4, "d", "V", 12),
            Csv(5, "a", "degC", 30), Csv(6, "b", "rpm", 900), Csv(7, "c", "degC", 60), Csv(8, "d", "V", 14),
            Csv(9, "other", "V", 1, segment: 2), Csv(10, "other", "V", 2, segment: 2),
        ],
        totalPersistedSampleCount: 10, acquisitionSummary: "test");

    private static DiagnosticSensorCatalogRow[] Rows(DiagnosticInvestigationReport report, params string[] ids) =>
        [.. ids.Select(id => DiagnosticSensorCatalogBuilder.Build(report).Single(r => r.SignalId == id))];

    [Test]
    public void FourTracesShareOneClockAndTimeWindowAndKeepTheirOwnScales()
    {
        DiagnosticInvestigationReport report = Report();

        MultiSignalChartProjection chart = MultiSignalChartProjection.Build(
            report, Rows(report, "a", "b", "c", "d"), markers: [new ChartMarker(2, "inside"), new ChartMarker(100, "outside")]);

        Assert.Multiple(() =>
        {
            Assert.That(chart.UnavailableReason, Is.Null);
            Assert.That(chart.ClockSegmentId, Is.EqualTo(1));
            Assert.That((chart.SharedMinTime, chart.SharedMaxTime), Is.EqualTo((1.0, 8.0)));
            Assert.That(chart.Traces.Select(static t => (t.SignalId, t.MinValue, t.MaxValue)), Is.EqualTo(new[]
            {
                ("a", 20.0, 30.0), ("b", 800.0, 900.0), ("c", 50.0, 60.0), ("d", 12.0, 14.0),
            }));
            Assert.That(chart.Markers.Select(static m => m.Label), Is.EqualTo(Enumerable.Repeat("inside", 1)));
        });
    }

    [Test]
    public void TracesOfOneUnitMayShareAScale()
    {
        DiagnosticInvestigationReport report = Report();

        MultiSignalChartProjection chart = MultiSignalChartProjection.Build(report, Rows(report, "a", "b", "c"), shareAxisByUnit: true);

        Assert.That(chart.Traces.Select(static t => (t.MinValue, t.MaxValue)), Is.EqualTo(new[] { (20.0, 60.0), (800.0, 900.0), (20.0, 60.0) }));
    }

    [Test]
    public void SignalsOfDifferentClocksAreNeverDrawnTogether()
    {
        DiagnosticInvestigationReport report = Report();

        MultiSignalChartProjection chart = MultiSignalChartProjection.Build(report, Rows(report, "a", "other"));

        Assert.That(chart.UnavailableReason, Does.Contain("clock"));
    }

    [Test]
    public void ALongRecordingCanBeCentredOnAMarkedMoment()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: null, sessionId: "long", evidenceDigest: null,
            clockSegments: [new ClockSegment(1, "src", "monotonic", 1_000_000)], lossGapAppendIndices: [],
            importedMeasurements: [.. Enumerable.Range(1, SignalChartProjection.MaxDisplayPoints * 3).Select(static i => Csv(i, "a", "degC", i))],
            totalPersistedSampleCount: SignalChartProjection.MaxDisplayPoints * 3, acquisitionSummary: "test");

        MultiSignalChartProjection chart = MultiSignalChartProjection.Build(report, Rows(report, "a"), aroundTicks: 1_000_000);

        Assert.That(chart.SharedMinTime, Is.EqualTo(1.0));
    }

    [Test]
    public void NoRowsIsExplainedAndFiveAreRefused()
    {
        DiagnosticInvestigationReport report = Report();

        Assert.That(MultiSignalChartProjection.Build(report, []).UnavailableReason, Is.Not.Null);
        Assert.That(() => MultiSignalChartProjection.Build(report, Rows(report, "a", "b", "c", "d", "a")), Throws.InstanceOf<ArgumentException>());
    }
}
