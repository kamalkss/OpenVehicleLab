#pragma warning disable CA1861 // Expected-value literals are intentionally inline for readability.
using System.Collections.Immutable;
using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// F-DG1 and surrounding temporal semantics of CSV import. Expected values are hand-derived from the raw
/// CSV text below, not computed with production parsing code.
/// </summary>
[TestFixture]
public sealed class CsvTimeSemanticsTests
{
    private const string NoTime = "import-no-time";
    private const string Relative = "import-relative-seconds";
    private const string WallClock = "import-wall-clock-unspecified-tz";

    private string _dir = null!;
    private CultureInfo _savedCulture = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-csvtime-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _savedCulture = CultureInfo.CurrentCulture;
    }

    [TearDown]
    public void TearDown()
    {
        CultureInfo.CurrentCulture = _savedCulture;
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private sealed record Imported(
        List<ClockSegment> Segments,
        List<SampleObservationEvent> Samples,
        CsvImportObservationSource Source)
    {
        public ClockSegment SegmentOf(SampleObservationEvent s) => Segments.Single(x => x.SegmentId == s.Timestamp.SegmentId);
    }

    private async Task<Imported> ImportWideAsync(
        string csv,
        CsvTimestampKind kind,
        int? timestampColumn = 0,
        char decimalSeparator = '.',
        char delimiter = ',')
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".csv");
        await File.WriteAllTextAsync(path, csv);
        var mapping = new CsvColumnMapping(1, "RPM", "RPM", "rpm", "rpm", "obd.engine_speed", true, "test");
        var options = new CsvImportOptions(
            path, CsvFormatKind.GenericWide, delimiter, decimalSeparator, timestampColumn, kind, [mapping]);
        var source = new CsvImportObservationSource(options);
        var segments = new List<ClockSegment>();
        var samples = new List<SampleObservationEvent>();
        await foreach (SourceEvent ev in source.ReadAsync())
        {
            if (ev is ClockSegmentAnnouncement a)
            {
                segments.Add(a.Segment);
            }
            else if (ev is SampleObservationEvent s)
            {
                samples.Add(s);
            }
        }

        return new Imported(segments, samples, source);
    }

    private static decimal? Mantissa(SampleObservationEvent s) => s.Measurement.Value?.Mantissa;

    // ---------------------------------------------------------------- F-DG1

    [Test]
    public async Task UnparseableTimestampDoesNotReceiveInventedTickInTimedSegment()
    {
        // Audit reproduction: 0.000, 1.000, BAD_TS, 2.000 (1 MHz relative seconds).
        Imported r = await ImportWideAsync("Seconds,RPM\n0.000,800\n1.000,900\nBAD_TS,950\n2.000,1000\n", CsvTimestampKind.RelativeSeconds);

        Assert.That(r.Samples, Has.Count.EqualTo(4));
        SampleObservationEvent bad = r.Samples[2];
        Assert.That(Mantissa(bad), Is.EqualTo(950m));
        Assert.That(r.SegmentOf(bad).ClockKind, Is.EqualTo(NoTime), "A row without a time must not live in a timed clock segment.");
        Assert.That(bad.Timestamp.Ticks, Is.Not.EqualTo(1_000_001), "Must not synthesize prev+1 tick.");

        // The genuinely timed rows keep their real ticks in the timed segment.
        Assert.That(r.Samples.Where(s => r.SegmentOf(s).ClockKind == Relative).Select(static s => s.Timestamp.Ticks),
            Is.EqualTo(new long[] { 0, 1_000_000, 2_000_000 }));
    }

    [Test]
    public async Task BlankTimestampCellIsUntimedAndPreservesRowOrderViaSequence()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.5,100\n,200\n  ,300\n1.5,400\n", CsvTimestampKind.RelativeSeconds);

        Assert.That(r.Samples.Select(Mantissa), Is.EqualTo(new decimal?[] { 100, 200, 300, 400 }));
        Assert.That(r.Samples.Select(static s => s.SourceSequence), Is.EqualTo(new long?[] { 1, 2, 3, 4 }));
        Assert.That(r.Samples.Select(s => r.SegmentOf(s).ClockKind), Is.EqualTo(new[] { Relative, NoTime, NoTime, Relative }));
        // Untimed rows keep strictly increasing row ordinals (order only, no claimed elapsed time).
        long[] untimed = r.Samples.Where(s => r.SegmentOf(s).ClockKind == NoTime).Select(static s => s.Timestamp.Ticks).ToArray();
        Assert.That(untimed[0], Is.LessThan(untimed[1]));
        // Two valid timestamps surrounding the gap remain the real source times.
        Assert.That(r.Samples[0].Timestamp.Ticks, Is.EqualTo(500_000));
        Assert.That(r.Samples[3].Timestamp.Ticks, Is.EqualTo(1_500_000));
    }

    [Test]
    public async Task MissingTimestampColumnWithTimedKindIsFullyUntimed()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,100\n1.0,200\n", CsvTimestampKind.RelativeSeconds, timestampColumn: null);

        Assert.That(r.Samples, Has.Count.EqualTo(2));
        Assert.That(r.Samples.Select(s => r.SegmentOf(s).ClockKind), Is.All.EqualTo(NoTime));
        Assert.That(r.Segments.Any(static s => s.ClockKind == Relative), Is.False, "No timed clock may be claimed without a timestamp column.");
    }

    [Test]
    public async Task TimestampColumnBeyondShortRowIsUntimed()
    {
        Imported r = await ImportWideAsync("RPM,Seconds\n100\n200,3.0\n", CsvTimestampKind.RelativeSeconds, timestampColumn: 1);
        // Row 1 has no column index 1 at all; the mapping for RPM is column 1 as well so its value is missing.
        Assert.That(r.Samples, Has.Count.EqualTo(2));
        Assert.That(r.SegmentOf(r.Samples[0]).ClockKind, Is.EqualTo(NoTime));
    }

    [Test]
    public async Task MissingTimeKindIsRowOrderOnlyAndLabelledNoTime()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,100\n1.0,200\n", CsvTimestampKind.MissingTime);

        Assert.That(r.Segments, Has.Count.EqualTo(1));
        Assert.That(r.Segments[0].ClockKind, Is.EqualTo(NoTime));
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 1, 2 }), "Ticks are row ordinals, never the CSV timestamp text.");
    }

    [Test]
    public async Task AllTimestampsInvalidNeverYieldsTimedSamples()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\nx,1\ny,2\nz,3\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples.Select(s => r.SegmentOf(s).ClockKind), Is.All.EqualTo(NoTime));
    }

    [Test]
    public async Task WallClockUnparseableRowIsUntimedAndOthersKeepMilliseconds()
    {
        Imported r = await ImportWideAsync(
            "Time,RPM\n2024-01-01 00:00:00.000,1\nnot a time,2\n2024-01-01 00:00:02.000,3\n",
            CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone);

        Assert.That(r.SegmentOf(r.Samples[1]).ClockKind, Is.EqualTo(NoTime));
        Assert.That(r.Samples[0].Timestamp.Ticks, Is.EqualTo(1_704_067_200_000L));
        Assert.That(r.Samples[2].Timestamp.Ticks, Is.EqualTo(1_704_067_202_000L));
        Assert.That(r.SegmentOf(r.Samples[0]).ClockKind, Is.EqualTo(WallClock));
    }

    // ------------------------------------------------- consumers (rate / window / correlation)

    private static DiagnosticInvestigationReport ReportFrom(Imported r)
    {
        ImmutableArray<ImportedMeasurementObservation> obs =
        [
            .. r.Samples.Select((s, i) => new ImportedMeasurementObservation(
                s.Measurement.SignalId,
                s.Measurement.Unit,
                s.Measurement.Availability,
                s.Measurement.Validity,
                s.Measurement.Value,
                i + 1,
                s.Timestamp.SegmentId,
                s.Timestamp.Ticks,
                s.SourceSequence,
                s.Channel)),
        ];
        return OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, null, "t", null, [.. r.Segments], [], obs, obs.Length, "FileImport");
    }

    [Test]
    public async Task RateOfChangeIsUnaffectedByAnUntimedRowInsideTheTimedSeries()
    {
        // Valid timed rows: (0 s, 0), (1 s, 100), (2 s, 200) -> exactly 100 per second. The untimed row (value 5000)
        // must not enter the time-based statistics.
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,0\n1.0,100\nBAD,5000\n2.0,200\n", CsvTimestampKind.RelativeSeconds);
        DiagnosticInvestigationReport report = ReportFrom(r);
        DiagnosticSensorCatalogRow row = DiagnosticSensorCatalogBuilder.Build(report).Single(x => x.SignalId == "obd.engine_speed" && x.ServiceId == 0xFE);

        var stats = SignalSummaryStatistics.Compute(report, row);
        Assert.That(stats.AverageRateOfChangePerSecond, Is.EqualTo(100.0).Within(1e-9));
        Assert.That(stats.Max, Is.EqualTo(200.0), "Untimed value must not be mixed into the timed segment statistics.");
    }

    [Test]
    public async Task UntimedSegmentRefusesRateOfChangeAndChart()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\nx,0\ny,100\n", CsvTimestampKind.RelativeSeconds);
        DiagnosticInvestigationReport report = ReportFrom(r);
        DiagnosticSensorCatalogRow row = DiagnosticSensorCatalogBuilder.Build(report).Single(x => x.SignalId == "obd.engine_speed" && x.ServiceId == 0xFE);

        var stats = SignalSummaryStatistics.Compute(report, row, requestedClockSegmentId: 2);
        Assert.That(stats.AverageRateOfChangePerSecond, Is.Null);
        Assert.That(SignalChartProjection.Build(report, row, 2).EmptyReason, Does.Contain("MissingTime"));
    }

    [Test]
    public async Task CorrelationDoesNotAlignAcrossTimedAndUntimedSegments()
    {
        string path = Path.Combine(_dir, "two.csv");
        await File.WriteAllTextAsync(path, "Seconds,RPM,Temp\n0.0,100,70\nBAD,200,71\n2.0,300,72\n");
        var maps = ImmutableArray.Create(
            new CsvColumnMapping(1, "RPM", "RPM", "rpm", "rpm", "obd.engine_speed", true, ""),
            new CsvColumnMapping(2, "Temp", "Temp", "degC", "degC", "obd.coolant_temp", true, ""));
        var src = new CsvImportObservationSource(new CsvImportOptions(path, CsvFormatKind.GenericWide, ',', '.', 0, CsvTimestampKind.RelativeSeconds, maps));
        var segs = new List<ClockSegment>();
        var samples = new List<SampleObservationEvent>();
        await foreach (SourceEvent ev in src.ReadAsync())
        {
            if (ev is ClockSegmentAnnouncement a) { segs.Add(a.Segment); }
            else if (ev is SampleObservationEvent s) { samples.Add(s); }
        }

        var report = ReportFrom(new Imported(segs, samples, src));
        var rows = DiagnosticSensorCatalogBuilder.Build(report);
        var rpm = rows.Single(x => x.SignalId == "obd.engine_speed" && x.ServiceId == 0xFE);
        var temp = rows.Single(x => x.SignalId == "obd.coolant_temp" && x.ServiceId == 0xFE);

        DualSignalChartProjection dual = DualSignalChartProjection.Build(report, rpm, temp);
        Assert.That(dual.ClockSegmentId, Is.EqualTo(1), "Overlay may only use the single timed segment.");
        Assert.That(dual.SharedMaxTime, Is.EqualTo(2.0).Within(1e-9));
    }

    // ------------------------------------------------------ parsing and culture

    [TestCase("de-DE")]
    [TestCase("tr-TR")]
    [TestCase("ar-SA")]
    [TestCase("fa-IR")]
    public async Task ImportIsIdenticalUnderNonInvariantCurrentCulture(string cultureName)
    {
        const string csv = "Seconds,RPM\n0.5,1200.5\n1.25,0\n";
        Imported baseline = await ImportWideAsync(csv, CsvTimestampKind.RelativeSeconds);

        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
        Imported r = await ImportWideAsync(csv, CsvTimestampKind.RelativeSeconds);

        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(baseline.Samples.Select(static s => s.Timestamp.Ticks)));
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 500_000, 1_250_000 }));
        Assert.That(r.Samples[0].Measurement.Value, Is.EqualTo(new FixedPointValue(12005, -1)));
    }

    [TestCase("de-DE")]
    [TestCase("tr-TR")]
    [TestCase("ar-SA")]
    public async Task DecimalCommaImportIsCultureIndependent(string cultureName)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
        Imported r = await ImportWideAsync("Seconds;RPM\n0,5;1200,5\n1,5;3\n", CsvTimestampKind.RelativeSeconds, decimalSeparator: ',', delimiter: ';');
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 500_000, 1_500_000 }));
        Assert.That(r.Samples[0].Measurement.Value, Is.EqualTo(new FixedPointValue(12005, -1)));
    }

    [TestCase("de-DE")]
    [TestCase("tr-TR")]
    [TestCase("ar-SA")]
    public async Task WallClockImportIsCultureIndependent(string cultureName)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
        Imported r = await ImportWideAsync(
            "Time,RPM\n2024-01-01 00:00:00.000,1\n2024-01-01 00:00:01.500,2\n",
            CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone);
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 1_704_067_200_000L, 1_704_067_201_500L }));
    }

    [Test]
    public async Task OffsetBearingWallClockTimestampDoesNotDependOnMachineTimeZone()
    {
        // 2024-01-01T00:00:00Z == 1704067200000 ms regardless of where the test host sits.
        Imported r = await ImportWideAsync("Time,RPM\n2024-01-01T00:00:00Z,1\n2024-01-01T02:00:00+02:00,2\n", CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone);
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 1_704_067_200_000L, 1_704_067_200_000L }));
    }

    [Test]
    public async Task TimeOfDayOnlyWallClockIsDeterministicNotAnchoredToToday()
    {
        Imported r = await ImportWideAsync("Time,RPM\n10:30:00,1\n10:30:01.500,2\n", CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone);
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 37_800_000L, 37_801_500L }));
    }

    [Test]
    public async Task DstAmbiguousAndNonexistentLocalTimesAreNotShiftedByTimeZoneRules()
    {
        // Unspecified-timezone labels are mapped as plain wall-clock readings: the 01:30 repeated hour in autumn and
        // the nonexistent 02:30 in spring are NOT silently disambiguated; two equal readings stay equal.
        Imported r = await ImportWideAsync(
            "Time,RPM\n2024-03-31 02:30:00,1\n2024-10-27 02:30:00,2\n2024-10-27 02:30:00,3\n",
            CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone);
        Assert.That(r.Samples[0].Timestamp.Ticks, Is.EqualTo(1_711_852_200_000L));
        Assert.That(r.Samples[1].Timestamp.Ticks, Is.EqualTo(1_729_996_200_000L));
        Assert.That(r.Samples[2].Timestamp.Ticks, Is.EqualTo(r.Samples[1].Timestamp.Ticks));
        Assert.That(r.Segments.Single().ClockKind, Is.EqualTo(WallClock), "Segment label keeps disclosing the unspecified timezone.");
    }

    [Test]
    public async Task OverflowingRelativeSecondsAreRejectedNotWrapped()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n1e300,1\n9223372036855,2\n-1e300,3\n5.0,4\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples.Select(s => r.SegmentOf(s).ClockKind), Is.EqualTo(new[] { NoTime, NoTime, NoTime, Relative }));
        Assert.That(r.Samples[3].Timestamp.Ticks, Is.EqualTo(5_000_000));
    }

    [Test]
    public async Task LargeButRepresentableRelativeSecondsKeepExactTicks()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n86400.000001,1\n9000000000000,2\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples[0].Timestamp.Ticks, Is.EqualTo(86_400_000_001L));
        Assert.That(r.Samples[1].Timestamp.Ticks, Is.EqualTo(9_000_000_000_000_000_000L));
    }

    [Test]
    public async Task NegativeRelativeTimeIsSourceProvidedAndPreserved()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n-2.0,1\n-1.0,2\n0.0,3\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { -2_000_000, -1_000_000, 0 }));
        Assert.That(r.Segments, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task DuplicateTimestampsStayInOneSegmentInRowOrder()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n1.0,10\n1.0,20\n1.0,30\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Segments, Has.Count.EqualTo(1));
        Assert.That(r.Samples.Select(Mantissa), Is.EqualTo(new decimal?[] { 10, 20, 30 }));
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.All.EqualTo(1_000_000));
    }

    [Test]
    public async Task OutOfOrderTimestampsOpenNewSegmentAndAreNeverSorted()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,1\n5.0,2\n3.0,3\n4.0,4\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Segments, Has.Count.EqualTo(2));
        Assert.That(r.Samples.Select(Mantissa), Is.EqualTo(new decimal?[] { 1, 2, 3, 4 }));
        Assert.That(r.Samples.Select(static s => s.Timestamp.SegmentId), Is.EqualTo(new[] { 1, 1, 2, 2 }));
    }

    [Test]
    public async Task IrregularSamplingKeepsExactSourceTimes()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,1\n0.1,2\n0.35,3\n2.0,4\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 0, 100_000, 350_000, 2_000_000 }));
    }

    [Test]
    public async Task ValidZeroAndMissingMeasurementsStayDistinctAndKeepTheirTimes()
    {
        Imported r = await ImportWideAsync("Seconds,RPM\n0.0,0\n1.0,\n2.0,-\n3.0,abc\n", CsvTimestampKind.RelativeSeconds);
        Assert.That(r.Samples.Select(static s => s.Measurement.Validity),
            Is.EqualTo(new[] { SampleValidity.Valid, SampleValidity.Missing, SampleValidity.Missing, SampleValidity.Invalid }));
        Assert.That(r.Samples[0].Measurement.Value, Is.EqualTo(new FixedPointValue(0, 0)));
        Assert.That(r.Samples.Select(static s => s.Timestamp.Ticks), Is.EqualTo(new long[] { 0, 1_000_000, 2_000_000, 3_000_000 }));
    }

    [Test]
    public async Task ValidTimedFileImportsDeterministicallyAcrossRuns()
    {
        const string csv = "Seconds,RPM\n0.0,850\n0.5,900\n1.0,950\n";
        Imported a = await ImportWideAsync(csv, CsvTimestampKind.RelativeSeconds);
        Imported b = await ImportWideAsync(csv, CsvTimestampKind.RelativeSeconds);
        Assert.That(a.Samples.Select(static s => (s.Timestamp.SegmentId, s.Timestamp.Ticks, s.SourceSequence, s.Measurement.Value)),
            Is.EqualTo(b.Samples.Select(static s => (s.Timestamp.SegmentId, s.Timestamp.Ticks, s.SourceSequence, s.Measurement.Value))));
        Assert.That(a.Segments, Has.Count.EqualTo(1));
        Assert.That(a.Segments[0].ClockKind, Is.EqualTo(Relative));
        Assert.That(a.Segments[0].TickFrequencyHz, Is.EqualTo(1_000_000));
        Assert.That(a.Source.ClockSegmentCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CarScannerLongFormatUnparseableTimestampIsUntimed()
    {
        string path = Path.Combine(_dir, "cs.csv");
        await File.WriteAllTextAsync(path, "SECONDS,PID,VALUE,UNITS\n0.0,Engine RPM,800,rpm\nBAD,Engine RPM,900,rpm\n2.0,Engine RPM,1000,rpm\n");
        var map = new CsvColumnMapping(0, "Engine RPM", "Engine RPM", "rpm", "rpm", "obd.engine_speed", true, "");
        var src = new CsvImportObservationSource(new CsvImportOptions(path, CsvFormatKind.CarScannerLong, ',', '.', 0, CsvTimestampKind.RelativeSeconds, [map]));
        var segs = new List<ClockSegment>();
        var samples = new List<SampleObservationEvent>();
        await foreach (SourceEvent ev in src.ReadAsync())
        {
            if (ev is ClockSegmentAnnouncement a) { segs.Add(a.Segment); }
            else if (ev is SampleObservationEvent s) { samples.Add(s); }
        }

        Assert.That(samples, Has.Count.EqualTo(3));
        Assert.That(segs.Single(x => x.SegmentId == samples[1].Timestamp.SegmentId).ClockKind, Is.EqualTo(NoTime));
        Assert.That(samples[2].Timestamp.Ticks, Is.EqualTo(2_000_000));
    }
}
