using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>The report files a person makes from one saved recording.</summary>
[TestFixture]
public sealed partial class SessionReportTests
{
    private const string Vin = "PLANTEDVIN1234567";
    private const string PrivatePath = @"C:\Users\planted-person\secret";
    private const string Address = "0A1B2C3D4E5F";
    private static readonly DateTimeOffset Recorded = new(2026, 12, 23, 13, 20, 37, TimeSpan.Zero);

    private static readonly string[] EngineSpeedCells = ["850", "670", "rpm", "3"];
    private static readonly string[] FolderNames = ["OpenVehicleLab-report-20261223-132037", "OpenVehicleLab-report-20261223-132037-2"];

    private string _directory = string.Empty;

    [SetUp]
    public void CreateDirectory()
    {
        _directory = Path.Combine(Path.GetTempPath(), "ovl-report-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void DeleteDirectory()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void PlantedPrivateTextNeverAppearsInAnyFile()
    {
        DiagnosticInvestigationReport report = Report([Speed(0, 800), Speed(1, 810)]) with
        {
            ReportedDtcs =
            [
                new ParsedDiagnosticTroubleCode([], "SAE", DtcNamespace.SaeJ2012Standard, "P0171", PrivatePath,
                    DtcStatusCategory.Stored, null, null, false, Vin, "test", "1.0"),
            ],
            MalformedResponses = [Address],
            MissingInformation = [PrivatePath],
            ExplicitLimitations = [Vin],
            SessionId = Address,
            IsPartialAnalysis = true,
            PartialAnalysisReason = PrivatePath,
            CalibrationIds = [new ObdCalibrationId("7E8", Vin)],
        };

        string all = string.Concat(AllFiles(Session(report)));

        Assert.That(all, Does.Contain("P0171").And.Contain("unlabelled"));
        Assert.That(all, Does.Not.Contain(Vin).And.Not.Contain("planted-person").And.Not.Contain(Address));
    }

    [Test]
    public void TheOverviewNamesTheCodesAndSaysWhichKindsWereNotRead()
    {
        DiagnosticInvestigationReport report = Report([Speed(0, 800), Speed(1, 810)]) with
        {
            ReportedDtcs =
            [
                new ParsedDiagnosticTroubleCode([], "SAE", DtcNamespace.SaeJ2012Standard, "P0171", PrivatePath,
                    DtcStatusCategory.Stored, null, null, false, Vin, "test", "1.0"),
            ],
        };

        SessionOverview overview = (Session(report) with { FaultReads = new Dictionary<byte, bool> { [0x03] = true, [0x07] = false } }).Overview();

        Assert.Multiple(() =>
        {
            Assert.That(overview.Faults, Has.Count.EqualTo(1));
            Assert.That(overview.Faults[0], Does.Contain("P0171").And.Contain("Stored").And.Not.Contain(Vin).And.Not.Contain(PrivatePath));
            Assert.That(overview.FaultsNotRead, Has.Count.EqualTo(2), "pending failed, permanent was not asked");
            Assert.That(overview.FaultsNotRead[0], Does.StartWith("Pending"));
            Assert.That(overview.FaultsNotRead[1], Does.StartWith("Permanent"));
            Assert.That(overview.SensorsWithValue, Is.EqualTo(1));
        });
    }

    [Test]
    public void AModuleNameThatIsNotAnAddressIsNeverWritten()
    {
        DiagnosticInvestigationReport report = Report([Speed(0, 800) with { SourceEcu = Vin }, Speed(1, 810) with { SourceEcu = Vin }]);

        string all = string.Concat(AllFiles(Session(report)));

        Assert.That(all, Does.Contain("Engine speed").And.Contain("unlabelled").And.Not.Contain(Vin));
    }

    [Test]
    public void TextFromTheRecordingCannotBecomeMarkupOrAFormula()
    {
        DiagnosticInvestigationReport report = Report([]) with
        {
            ImportedMeasurements =
            [
                Imported("=cmd|' /C calc'!A0", "<img src=x onerror=alert(1)>", 0, 1),
                Imported("=cmd|' /C calc'!A0", "<img src=x onerror=alert(1)>", 1, 2),
                Imported("\"><script>alert(1)</script>", "u", 2, 3),
            ],
        };

        string html = Html(Session(report));
        string csv = Csv(Session(report));

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<script").And.Not.Contain("<img"));
            Assert.That(html, Does.Contain("&lt;script&gt;"));
            Assert.That(csv.Split('\n').Skip(1), Has.None.Matches(",=|^="));
        });
    }

    [Test]
    public void TheHtmlPageIsWellFormedAndLoadsNothing()
    {
        string html = Html(Session(Report([Speed(0, 800), Speed(1, 810), Speed(2, 805)])));

        XDocument page = XDocument.Parse(html);
        Assert.Multiple(() =>
        {
            Assert.That(html, Does.StartWith("<!DOCTYPE html>").And.Contain("default-src 'none'"));
            Assert.That(page.Descendants().Attributes().Select(static a => a.Name.LocalName), Has.None.AnyOf("src", "href", "onclick", "onload"));
            Assert.That(Regex.Matches(html, "https?://"), Is.Empty);
        });
    }

    [Test]
    public void AReadingIsTheSameInTheTableTheCsvAndTheGraph()
    {
        SessionReport session = Session(Report([Speed(0, 800), Speed(1, 670), Speed(2, 850)]));

        string[] csv = Csv(session).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        XElement row = XDocument.Parse(Html(session)).Descendants("tr").Single(static r => r.Value.Contains("Engine speed", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            Assert.That(csv[0].Trim('\r', '\uFEFF'), Is.EqualTo("time_s,clock_segment,kind,sensor,module,value,unit,state"));
            Assert.That(csv[2].Trim('\r'), Is.EqualTo("1.000,1,live,Engine speed,7E8,670,rpm,valid"));
            Assert.That(csv, Has.Length.EqualTo(4));
            Assert.That(row.Elements("td").Select(static c => c.Value), Is.SupersetOf(EngineSpeedCells));
            Assert.That(Points(Html(session)), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void AFlatLineShowsOnlyTheValueThatWasRead()
    {
        XElement graph = XDocument.Parse(Html(Session(Report([Speed(0, 0), Speed(1, 0)])))).Descendants("svg").Single();

        Assert.That(graph.Elements("text").Select(static t => t.Value), Does.Contain("0").And.None.Contains("-1"));
    }

    [Test]
    public void ALineIsBrokenWhereReadingsWereLostOrDamaged()
    {
        DiagnosticInvestigationReport lost = Report([Speed(0, 800), Speed(1, 810), Speed(3, 820), Speed(4, 830)]) with { LossGapAppendIndices = [2] };
        DiagnosticInvestigationReport damaged = Report(
            [Speed(0, 800), Speed(1, 810), Speed(2, 0) with { Value = null, Validity = SampleValidity.Invalid }, Speed(3, 820), Speed(4, 830)]);

        Assert.Multiple(() =>
        {
            Assert.That(Points(Html(Session(lost))), Has.Count.EqualTo(2));
            Assert.That(Points(Html(Session(damaged))), Has.Count.EqualTo(2));
            Assert.That(Csv(Session(damaged)), Does.Contain("2.000,1,live,Engine speed,7E8,,rpm,invalid"));
        });
    }

    [Test]
    public void ALongRecordingKeepsItsHighestAndLowestPointAndSaysItWasReduced()
    {
        DecodedDiagnosticMeasurement[] readings = [.. Enumerable.Range(0, 20_000).Select(static i => Speed(i, i == 7_777 ? 6_500 : i == 12_345 ? 100 : 800 + (i % 7)))];
        SessionReport session = Session(Report(readings));

        string html = Html(session);
        (double X, double Y)[] points = [.. Points(html).SelectMany(static p => p)];

        Assert.Multiple(() =>
        {
            Assert.That(points, Has.Length.LessThan(1_000));
            Assert.That(points.Count(p => Math.Abs(p.Y - points.Min(static q => q.Y)) < 0.05), Is.EqualTo(1), "the single peak");
            Assert.That(points.Count(p => Math.Abs(p.Y - points.Max(static q => q.Y)) < 0.05), Is.EqualTo(1), "the single dip");
            Assert.That(points.Zip(points.Skip(1)), Has.All.Matches<((double X, double Y) A, (double X, double Y) B)>(static p => p.B.X >= p.A.X));
            Assert.That(html, Does.Contain("20,000 readings").And.Contain("lowest and highest"));
            Assert.That(Csv(session).Split('\n', StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(20_001));
        });
    }

    private static readonly string[] OxygenNames = ["Narrowband O2 (B1S2)", "Wideband A/F (λ / V) (B1S1)", "Wideband A/F (λ / mA) (B1S1)"];
    private static readonly (string, string)[] OxygenRanges = [("0.45 / 0", "0.5 / 12.5"), ("1 / 2.5", "1.0313 / 3"), ("1 / 0", "1.0313 / 1")];

    [Test]
    public void OxygenSensorKindsAreNamedApartAndHaveLowestAndHighest()
    {
        // One narrowband sensor and one wide-range position answering both as voltage and as current.
        DiagnosticResponseEnvelope[] replies =
        [
            new("7E8", 0x01, "41156480", 0x15), new("7E8", 0x01, "41155A90", 0x15),
            new("7E8", 0x01, "412480006000", 0x24), new("7E8", 0x01, "412484005000", 0x24),
            new("7E8", 0x01, "413480008000", 0x34), new("7E8", 0x01, "413484008100", 0x34),
        ];
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(VehicleApplicabilityProfile.Unknown, null, replies);

        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(report).Where(static r => r.ParameterId is 0x15 or 0x24 or 0x34 && r.ObservationCount > 0)];
        string csv = Csv(Session(report));

        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(static r => r.DisplayName), Is.EqualTo(OxygenNames));
            Assert.That(rows.Select(static r => (r.MinValueDisplay, r.MaxValueDisplay)), Is.EqualTo(OxygenRanges));
            Assert.That(csv, Does.Contain("Wideband A/F bank 1 sensor 1 (λ / V), lambda").And.Contain("Wideband A/F bank 1 sensor 1 (λ / mA), lambda")
                .And.Contain("Oxygen sensor bank 1 sensor 2, voltage"));
        });
    }

    [Test]
    public void ValuesAModuleDoesNotOfferTakeOneLinePerModule()
    {
        DiagnosticResponseEnvelope[] replies = [new("7E8", 0x01, "4100BE3EB811", 0x00), new("7E9", 0x01, "410080000000", 0x00)];
        SessionReport session = Session(OfflineDiagnosticInvestigator.Investigate(VehicleApplicabilityProfile.Unknown, null, replies));

        string html = Html(session);
        string summary = session.WriteSummary();

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(summary, "the car says it does not have"), Is.EqualTo(2));
            Assert.That(Regex.Count(html, "the car says it does not have"), Is.EqualTo(2));
            Assert.That(summary, Does.Not.Contain("| Unsupported"));
        });
    }

    [Test]
    public void OxygenSensorsGetOneGraphPerQuantity()
    {
        DiagnosticInvestigationReport report = Report([]) with
        {
            OxygenSensorReadings =
            [
                .. Enumerable.Range(0, 3).Select(static i => new ObdOxygenSensorReading("7E8", 1, 0x14, null, 1, 1, 1,
                    ObdOxygenSensorKind.NarrowbandVoltageAndTrim, new FixedPointValue(450 + i, -3), new FixedPointValue(-156_250, -5), true, null, null, "4114", Reference(i))),
            ],
        };

        string html = Html(Session(report));

        Assert.That(XDocument.Parse(html).Descendants("figcaption").Select(static f => f.Value),
            Has.Some.Contains("voltage").And.Some.Contains("fuel trim"));
        Assert.That(Csv(Session(report)), Does.Contain("0.451,V,valid"));
    }

    [Test]
    public void AnEmptyRecordingNeverLooksHealthy()
    {
        string html = Html(Session(Report([])));

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Contain("Stored codes: not asked. This recording cannot tell if there are any."));
            Assert.That(html, Does.Not.Contain("healthy"));
            Assert.That(html, Does.Contain("NOT asked"));
            Assert.That(html, Does.Not.Contain("No faults"));
        });
    }

    [Test]
    public async Task ThePageStartsWithTheCheckUpOfTheApp()
    {
        await using var source = new SyntheticObdDiagnosticSource();
        var store = new SqliteSessionStore(_directory);
        await RecordingCoordinator.RecordAsync(source, store, sessionId: "check-up-test");
        SessionReport session = await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync("check-up-test", cancellationToken: token));
        CheckUpPage checkUp = CheckUpBuilder.Build(session);

        XDocument page = XDocument.Parse(Html(session));
        XElement[] headings = [.. page.Descendants("h2")];

        Assert.Multiple(() =>
        {
            Assert.That(headings[0].Value, Is.EqualTo("Check-up"));
            Assert.That(page.Descendants("h3").Select(static h => h.Value).ToArray(), Is.EqualTo(checkUp.Sections.Select(static s => s.Title).ToArray()));
            Assert.That(page.Descendants("h4").Select(static h => h.Value).ToArray(), Is.EqualTo(checkUp.Sections.SelectMany(static s => s.Items).Select(static i => i.Title).ToArray()));
            Assert.That(headings.Select(static h => h.Value), Is.Unique.And.None.EqualTo("Fault codes"), "the codes are said once");
            Assert.That(session.FaultReads[0x03], Is.False, "one stored-code reply was damaged");
        });
    }

    [Test]
    public async Task APartlyAnalysedRecordingSaysSoInEveryFile()
    {
        SessionReport session = Session(Report([Speed(0, 800)]) with { IsPartialAnalysis = true });

        string folder = await SessionReportFolder.WriteAsync(session, _directory);

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(folder, "readings-partial.csv")));
            Assert.That(File.Exists(Path.Combine(folder, "readings.csv")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(folder, "report.html")), Does.Contain("Only part of this recording was analysed"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "summary.txt")), Does.Contain("only partly analysed"));
        });
    }

    [Test]
    public async Task ExportingTwiceNeverOverwritesAndTheNameHoldsNoSessionId()
    {
        SessionReport session = Session(Report([Speed(0, 800)]) with { SessionId = Address });

        string first = await SessionReportFolder.WriteAsync(session, _directory);
        string second = await SessionReportFolder.WriteAsync(session, _directory);

        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(Directory.GetFileSystemEntries(_directory).Select(Path.GetFileName),
            Is.EquivalentTo(FolderNames));
    }

    [Test]
    public async Task TheAppsOwnReportFilesCanBeArchivedAsACase()
    {
        SessionReport session = Session(Report([Speed(0, 800), Speed(1, 670), Speed(2, 850)]));
        string folder = await SessionReportFolder.WriteAsync(session, _directory);
        using var output = new MemoryStream();

        CaseArchiveWriter.Write(output, new CaseArchive("case-1", "1.0.0", Recorded,
            [.. Directory.GetFiles(folder).Select(static f => new CaseEntry(Path.GetFileName(f), File.ReadAllBytes(f)))]));

        output.Position = 0;
        Assert.That(CaseArchiveVerifier.Verify(output).IsValid, Is.True);
    }

    [Test]
    public void ACancelledExportLeavesNothingBehind()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.That(async () => await SessionReportFolder.WriteAsync(Session(Report([])), _directory, cancellationToken: cancelled.Token), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(Directory.GetFileSystemEntries(_directory), Is.Empty);
    }

    [Test]
    public async Task TheTextFileIsExactlyWhatTheSummaryCommandPrints()
    {
        var store = new SqliteSessionStore(_directory);
        await using (var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator))
        {
            await using IElmTextTransport transport = SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9);
            await session.ConnectAsync(transport);
            var source = session.CreateRecordingSource(ElmOperationPolicy.PolledMeasurementOperations, TimeSpan.Zero, maxCycles: 3, onObservation: null);
            await RecordingCoordinator.RecordAsync(source, store, sessionId: "sim-report-test");
        }

        using var output = new StringWriter();
        int code = CommandDispatcher.Run(["summary", "--workspace", _directory, "--session", "sim-report-test"], output, TextWriter.Null);
        SessionReport report = await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync("sim-report-test", cancellationToken: token));
        string folder = await SessionReportFolder.WriteAsync(report, _directory);

        Assert.That(code, Is.EqualTo(ExitCodes.Success));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(folder, "summary.txt")), Is.EqualTo(output.ToString()));
        Assert.That(await File.ReadAllTextAsync(Path.Combine(folder, "report.html")), Does.Contain("invented values, not a vehicle").And.Contain("<polyline"));
    }

    /// <summary>The table for a spreadsheet must not lack a sensor that the page shows.</summary>
    [Test]
    public void StatusRepliesAreInTheTableToo()
    {
        Assert.That(ObdMonitorStatus.TryParse([0x41, 0x01, 0x81, 0x07, 0x65, 0x00], "7E8", out ObdMonitorStatus? monitor, out _, Reference(0)));
        Assert.That(ObdFuelSystemStatus.TryParse([0x41, 0x03, 0x02, 0x00], "7E8", out ObdFuelSystemStatus? fuel, out _, out _, Reference(1)));
        DecodedDiagnosticMeasurement standard = Speed(2, 0) with { SignalId = "obd.pid_1c", ParameterId = 0x1C, Value = null, Validity = SampleValidity.Missing, Unit = null, RawResponseHex = "411C06" };
        SessionReport session = Session(Report([standard]) with { MonitorStatuses = [monitor!], FuelSystemStatuses = [fuel!] });

        string csv = Csv(session);
        DiagnosticSensorCatalogRow[] shown = [.. DiagnosticSensorCatalogBuilder.Build(session.Report).Where(static r => r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded)];

        Assert.That(shown, Has.Length.EqualTo(3));
        Assert.That(shown.Where(r => !csv.Contains($",{r.DisplayName},7E8,", StringComparison.Ordinal)).Select(static r => r.DisplayName), Is.Empty);
        Assert.That(csv, Does.Contain("Warning lamp ON, 1 codes"));
        Assert.That(csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1), Has.All.EndsWith(",state,valid"));
    }

    private static string Html(SessionReport session)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        HtmlReportWriter.Write(session, writer);
        return writer.ToString();
    }

    private static string Csv(SessionReport session)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        ReadingsCsvWriter.Write(session, writer);
        return writer.ToString();
    }

    private static string[] AllFiles(SessionReport session) => [Html(session), Csv(session), session.WriteSummary()];

    private static List<(double X, double Y)[]> Points(string html) =>
    [
        .. XDocument.Parse(html).Descendants("polyline").Select(static line => line.Attribute("points")!.Value
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(static p => p.Split(','))
            .Select(static p => (double.Parse(p[0], CultureInfo.InvariantCulture), double.Parse(p[1], CultureInfo.InvariantCulture)))
            .ToArray()),
    ];

    private static SessionReport Session(DiagnosticInvestigationReport report) =>
        new(report, new Dictionary<byte, bool>(), "real car (unverified)", "Complete", Recorded);

    private static DiagnosticEvidenceReference Reference(int index) => new("s", index, 1, index * 1_000_000L, index, "7E8", "410C0000", false);

    private static DecodedDiagnosticMeasurement Speed(int index, long rpm) => new(
        "obd.engine_speed", DiagnosticEntityKind.PhysicalSensor, "7E8", 1, 0x0C, null, CapabilityAvailability.Supported, SampleValidity.Valid,
        "rpm", new FixedPointValue(rpm, 0), "410C0000", "test", "1", "1", null, EvidenceReference: Reference(index));

    private static ImportedMeasurementObservation Imported(string signal, string unit, int index, long value) => new(
        signal, unit, CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(value, 0), index, 1, index * 1_000_000L, index, "csv");

    private static DiagnosticInvestigationReport Report(IEnumerable<DecodedDiagnosticMeasurement> readings) => new(
        VehicleApplicabilityProfile.Unknown, [], [], [], [.. readings], [], [], [], [], [],
        MonitorStatuses: [], MonitorTestResults: [], FreezeFrameAssociations: [], FuelSystemStatuses: [], OxygenSensorReadings: [],
        ClockSegments: [new ClockSegment(1, "source", "monotonic", 1_000_000)], ImportedMeasurements: [], CalibrationIds: [], CapabilitySummaries: []);
}
