using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class CsvImportAndComparisonTests
{
    private static readonly string[] ExpectedQuotedHeader = ["Seconds", "Note, \"Quoted\"", "RPM"];
    private static readonly string[] ExpectedQuotedRow = ["0.0", "hello, \"world\"", "850"];
    private static readonly string[] ExpectedDedupHeaders = ["SECONDS", "Engine RPM (rpm)", "Coolant Temp (°C)", "Coolant Temp (°C) (#2)", "Custom Signal"];

    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ovl-csv-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void CsvStreamReaderHandlesUtf8BomQuotedCommasEscapedQuotesAndBounds()
    {
        const string csv = "\uFEFF\"Seconds\",\"Note, \"\"Quoted\"\"\",\"RPM\"\r\n0.0,\"hello, \"\"world\"\"\",850\r\n";
        using var sr = new StringReader(csv);
        var reader = new CsvStreamReader(sr, ',');

        List<string>? header = reader.ReadNextRow();
        List<string>? row1 = reader.ReadNextRow();
        List<string>? eof = reader.ReadNextRow();

        Assert.That(header, Is.EqualTo(ExpectedQuotedHeader));
        Assert.That(row1, Is.EqualTo(ExpectedQuotedRow));
        Assert.That(eof, Is.Null);

        using var oversizedSr = new StringReader("a," + new string('x', CsvImportLimits.MaxFieldChars + 5));
        var bounded = new CsvStreamReader(oversizedSr);
        Assert.Throws<InvalidDataException>(() => bounded.ReadNextRow());
    }

    [Test]
    public void SignalMapperPreservesDistinctPhysicalMeaningsAndValidZeroVsMissing()
    {
        Assert.That(CsvSignalMapper.SuggestMapping("Engine RPM (rpm)", "rpm").SignalId, Is.EqualTo("obd.engine_speed"));
        Assert.That(CsvSignalMapper.SuggestMapping("Fuel Rail Pressure", "kPa").SignalId, Is.EqualTo("obd.fuel_rail_gauge_pressure"));
        Assert.That(CsvSignalMapper.SuggestMapping("Fuel Pressure", "kPa").SignalId, Is.EqualTo("obd.fuel_pressure"));
        Assert.That(CsvSignalMapper.SuggestMapping("Battery Voltage", "V").SignalId, Does.StartWith("imported."));
        Assert.That(CsvSignalMapper.SuggestMapping("Control Module Voltage", "V").SignalId, Is.EqualTo("obd.control_module_voltage"));
        Assert.That(CsvSignalMapper.SuggestMapping("Boost Pressure", "psi").SignalId, Does.StartWith("imported."));
        Assert.That(CsvSignalMapper.SuggestMapping("Intake Manifold Pressure", "kPa").SignalId, Is.EqualTo("obd.intake_manifold_abs_pressure"));
        Assert.That(CsvSignalMapper.SuggestMapping("O2 Bank 1 Sensor 1 Voltage", "V").SignalId, Does.StartWith("imported."));
        Assert.That(CsvSignalMapper.SuggestMapping("Mystery Custom Channel", "degF").SignalId, Is.EqualTo("imported.mystery_custom_channel"));

        Assert.That(CsvSignalMapper.NormalizeUnit("°C"), Is.EqualTo("degC"));
        Assert.That(CsvSignalMapper.NormalizeUnit("%"), Is.EqualTo("pct"));

        Assert.That(CsvSignalMapper.TryParseDecimalFixedPoint("0.00", '.', out FixedPointValue? zero, out bool zMissing), Is.True);
        Assert.That(zMissing, Is.False);
        Assert.That(zero, Is.EqualTo(new FixedPointValue(0, -2)));

        Assert.That(CsvSignalMapper.TryParseDecimalFixedPoint("-", '.', out FixedPointValue? dash, out bool dMissing), Is.False);
        Assert.That(dMissing, Is.True);
        Assert.That(dash, Is.Null);

        Assert.That(CsvSignalMapper.TryParseDecimalFixedPoint("abc", '.', out FixedPointValue? bad, out bool bMissing), Is.False);
        Assert.That(bMissing, Is.False);
        Assert.That(bad, Is.Null);
    }

    [Test]
    public async Task GenericWideCsvHandlesDiscontinuitiesRepeatedHeadersDuplicateColumnsAndNoRawBytes()
    {
        string path = Path.Combine(_tempDir, "wide.csv");
        const string content =
            "\uFEFFSECONDS,\"Engine RPM (rpm)\",\"Coolant Temp (°C)\",\"Coolant Temp (°C)\",\"Custom Signal\"\r\n" +
            "0.0,850,82,82,12.5\r\n" +
            "1.0,0,-,invalid,0\r\n" +
            "SECONDS,\"Engine RPM (rpm)\",\"Coolant Temp (°C)\",\"Coolant Temp (°C)\",\"Custom Signal\"\r\n" +
            "0.2,1500,85,85,15.0\r\n";
        await File.WriteAllTextAsync(path, content);

        CsvPreviewResult preview = CsvPreviewResult.InspectFile(path);
        Assert.That(preview.DetectedFormat, Is.EqualTo(CsvFormatKind.GenericWide));
        Assert.That(preview.Headers.ToArray(), Is.EqualTo(ExpectedDedupHeaders));

        var options = new CsvImportOptions(
            path,
            preview.DetectedFormat,
            preview.Delimiter,
            preview.DecimalSeparator,
            preview.SuggestedTimestampColumnIndex,
            preview.SuggestedTimestampKind,
            preview.SuggestedMappings,
            DeclaredOrigin: EvidenceOrigin.Physical);

        await using var source = new CsvImportObservationSource(options);
        Assert.That(source.Descriptor.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.FileImport));
        Assert.That(source.Descriptor.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
        Assert.That(source.Descriptor.Provenance.ScenarioContentHash, Does.StartWith("sha256:"));

        var events = new List<SourceEvent>();
        await foreach (SourceEvent ev in source.ReadAsync())
        {
            events.Add(ev);
        }

        Assert.That(events.OfType<RawObservationEvent>(), Is.Empty, "CSV import must never fabricate raw ECU bytes.");
        Assert.That(source.RepeatedHeadersSkipped, Is.EqualTo(1));
        Assert.That(source.ImportedRowCount, Is.EqualTo(3));
        Assert.That(source.ClockSegmentCount, Is.EqualTo(2), "Backwards timestamp must open a new ClockSegment instead of sorting.");
    }

    [Test]
    public async Task MissingTimeCsvBuildsOverviewAndHistoryWithoutFakeTimeSeriesChart()
    {
        string path = Path.Combine(_tempDir, "notime.csv");
        await File.WriteAllTextAsync(path, "Engine RPM,Coolant Temp (°C)\n800,85\n900,86\n");

        CsvPreviewResult preview = CsvPreviewResult.InspectFile(path);
        Assert.That(preview.SuggestedTimestampKind, Is.EqualTo(CsvTimestampKind.MissingTime));

        ImmutableArray<ImportedMeasurementObservation>.Builder imported = ImmutableArray.CreateBuilder<ImportedMeasurementObservation>();
        imported.Add(new ImportedMeasurementObservation("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(800, 0), 1, 1, 1, 1, "import/csv"));
        imported.Add(new ImportedMeasurementObservation("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(900, 0), 2, 1, 2, 2, "import/csv"));
        imported.Add(new ImportedMeasurementObservation("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(85, 0), 3, 1, 1, 3, "import/csv"));
        imported.Add(new ImportedMeasurementObservation("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(86, 0), 4, 1, 2, 4, "import/csv"));

        var noTimeSeg = new ClockSegment(1, "ovl.import.csv", "import-no-time", 1);
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses: null,
            sessionId: "csv-notime",
            evidenceDigest: null,
            clockSegments: [noTimeSeg],
            lossGapAppendIndices: [],
            importedMeasurements: imported.ToImmutable(),
            totalPersistedSampleCount: 4,
            acquisitionSummary: "Origin: Unknown | Method: FileImport | Verification: Unverified");

        var rows = DiagnosticSensorCatalogBuilder.Build(report);
        DiagnosticSensorCatalogRow rpmRow = rows.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE);
        Assert.That(rpmRow.ObservationCount, Is.EqualTo(2));
        Assert.That(rpmRow.LatestTimestampDisplay, Does.Contain("no timestamps"));

        SignalChartProjection chart = SignalChartProjection.Build(report, rpmRow);
        Assert.That(chart.EmptyReason, Does.Contain("MissingTime"));
    }

    [Test]
    public async Task CancellationAbortsCsvImportWithoutSilentCompletion()
    {
        string path = Path.Combine(_tempDir, "cancel.csv");
        await File.WriteAllTextAsync(path, "SECONDS,RPM\n0.0,800\n0.1,900\n");
        CsvPreviewResult preview = CsvPreviewResult.InspectFile(path);

        var options = new CsvImportOptions(
            path,
            preview.DetectedFormat,
            preview.Delimiter,
            preview.DecimalSeparator,
            preview.SuggestedTimestampColumnIndex,
            preview.SuggestedTimestampKind,
            preview.SuggestedMappings);

        await using var source = new CsvImportObservationSource(options);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () =>
        {
            await foreach (SourceEvent _ in source.ReadAsync(cts.Token))
            {
            }
        });
    }

    [Test]
    public void DualSignalChartProjectionKeepsSeparateUnitsAndSharedClockSegment()
    {
        var seg1 = new ClockSegment(1, "ovl.import.csv", "import-relative-seconds", 1_000_000);
        ImmutableArray<ImportedMeasurementObservation> samples =
        [
            new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(850, 0), 1, 1, 0, 1, "import/csv"),
            new("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(70, 0), 2, 1, 0, 2, "import/csv"),
            new("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(1800, 0), 3, 1, 2_000_000, 3, "import/csv"),
            new("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(85, 0), 4, 1, 2_000_000, 4, "import/csv"),
        ];

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            null,
            null,
            "dual-01",
            null,
            [seg1],
            [],
            samples,
            4,
            "FileImport");

        var rows = DiagnosticSensorCatalogBuilder.Build(report);
        DiagnosticSensorCatalogRow rpm = rows.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE);
        DiagnosticSensorCatalogRow ect = rows.Single(r => r.SignalId == "obd.coolant_temp" && r.ServiceId == 0xFE);

        DualSignalChartProjection comp = DualSignalChartProjection.Build(report, rpm, ect);
        Assert.That(comp.UnavailableReason, Is.Null);
        Assert.That(comp.Primary.ValueUnit, Is.EqualTo("rpm"));
        Assert.That(comp.Secondary.ValueUnit, Is.EqualTo("degC"));
        Assert.That(comp.ClockSegmentId, Is.EqualTo(1));
        Assert.That(comp.SharedMaxTime, Is.EqualTo(2.0).Within(1e-6));
    }
}
