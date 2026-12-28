using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class DurableDiagnosticReplayTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-diag-replay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_workspace))
        {
            Directory.Delete(_workspace, recursive: true);
        }
    }

    [Test]
    public async Task SyntheticObdDiagnosticSessionPersistsVerbatimsAndReplaysReproduciblyWithEvidenceLinks()
    {
        const string sessionId = "obd-demo-durable-01";
        var store = new SqliteSessionStore(_workspace);
        await using var source = new SyntheticObdDiagnosticSource(seed: 42UL);

        RecordingResult recording = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            sessionId);

        Assert.That(recording.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
        Assert.That(recording.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(recording.CommittedObservationCount, Is.EqualTo(15));

        // Verify raw bytes (including malformed 43 01 01) survive verbatim in SQLite.
        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync(sessionId);
        Assert.That(committed.Records.Count(r => r.Kind == RecordKind.RawBytes), Is.EqualTo(15));
        AssembledRecord malformedRec = committed.Records.Single(r => r.SourceSequence == 14);
        Assert.That(ObdRawEnvelopeV1.TryDecode(malformedRec.RawPayload!, out ObdRawEnvelopeV1? malformedEnv, out _), Is.True);
        Assert.That(malformedEnv!.ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x43, 0x01, 0x01 }));

        // Verify canonical EvidenceDigest matches ReplayEngine exactly.
        string expectedDigest;
        await using (ICommittedEvidenceReader baselineReader = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            expectedDigest = (await ReplayEngine.ReplayAsync(baselineReader)).EvidenceDigest;
        }

        DiagnosticInvestigationReport report1;
        await using (ICommittedEvidenceReader reader1 = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            report1 = await DiagnosticSessionReplay.InvestigateSessionAsync(reader1);
        }

        DiagnosticInvestigationReport report2;
        await using (ICommittedEvidenceReader reader2 = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            report2 = await DiagnosticSessionReplay.InvestigateSessionAsync(reader2, manualDtcs: ["P0171"]);
        }

        Assert.That(report1.SessionId, Is.EqualTo(sessionId));
        Assert.That(report1.EvidenceDigest, Is.EqualTo(expectedDigest));
        // Adding manual DTC input during replay never mutates persisted EvidenceDigest.
        Assert.That(report2.EvidenceDigest, Is.EqualTo(expectedDigest));

        // Multi-ECU DTCs with real persisted AppendIndex references.
        Assert.That(report1.ReportedDtcs, Has.Length.EqualTo(2));
        Assert.That(report1.ReportedDtcs[0].DisplayCode, Is.EqualTo("P0118"));
        Assert.That(report1.ReportedDtcs[0].ReportingEcu, Is.EqualTo("7E8"));
        Assert.That(report1.ReportedDtcs[0].EvidenceReference!.IsPersisted, Is.True);
        Assert.That(report1.ReportedDtcs[0].EvidenceReference!.AppendIndex, Is.EqualTo(4L));
        Assert.That(report1.ReportedDtcs[1].DisplayCode, Is.EqualTo("P0700"));
        Assert.That(report1.ReportedDtcs[1].ReportingEcu, Is.EqualTo("7E9"));
        Assert.That(report1.ReportedDtcs[1].EvidenceReference!.AppendIndex, Is.EqualTo(5L));

        // Explicit Freeze-frame association via Service 02 PID 02.
        Assert.That(report1.FreezeFrameAssociations, Has.Length.EqualTo(1));
        Assert.That(report1.FreezeFrameAssociations[0].TriggeringDtc?.DisplayCode, Is.EqualTo("P0118"));
        Assert.That(report1.FreezeFrameAssociations[0].Measurements, Has.Length.EqualTo(2));

        // Multi-range capability discovery + Service 01/06 + malformed response + evidence-linked findings.
        Assert.That(report1.CapabilitySummaries.Single(s => s.SourceEcu == "7E8" && s.ServiceId == 0x01).DiscoveredBitmapRanges.ToArray(), Is.EqualTo(new byte[] { 0x00, 0x20 }));
        Assert.That(report1.CapabilitySummaries.Single(s => s.SourceEcu == "7E8" && s.ServiceId == 0x02).DiscoveryStatus, Is.EqualTo("NoDiscoveryBitmapRecorded"));
        Assert.That(report1.MonitorStatuses, Has.Length.EqualTo(1));
        Assert.That(report1.MonitorTestResults, Has.Length.EqualTo(1));
        Assert.That(report1.MalformedResponses, Has.Some.Contains("430101").Or.Contains("does not match declared DTC count"));
        Assert.That(report1.CalculatedFindings.Select(f => f.RuleId), Does.Contain("ovl.rule.demo.ect_out_of_range"));
        Assert.That(report1.CalculatedFindings.Select(f => f.RuleId), Does.Contain("ovl.rule.demo.ect_iat_disagreement"));
        Assert.That(report1.CalculatedFindings[0].EvidenceReferences, Has.Length.GreaterThanOrEqualTo(1));
        Assert.That(report1.CalculatedFindings[0].EvidenceReferences[0].IsPersisted, Is.True);
    }

    [Test]
    public void CliSimulateAndDiagnoseWorkspaceEndToEndPreservesEvidenceDigest()
    {
        var simOut = new StringWriter();
        var simErr = new StringWriter();
        int simExit = SimulateCommand.Run(
            ["--scenario", "obd-diagnostic-demo", "--workspace", _workspace, "--session", "cli-diag-01"],
            simOut,
            simErr);
        Assert.That(simExit, Is.EqualTo(0), simErr.ToString());
        Assert.That(simOut.ToString(), Does.Contain("Evidence digest: ovl-evid-1:sha256:"));

        var diagOut = new StringWriter();
        var diagErr = new StringWriter();
        int diagExit = DiagnoseCommand.Run(
            ["--workspace", _workspace, "--session", "cli-diag-01"],
            diagOut,
            diagErr);
        Assert.That(diagExit, Is.EqualTo(0), diagErr.ToString());
        string text = diagOut.ToString();
        Assert.That(text, Does.Contain("Session: cli-diag-01"));
        Assert.That(text, Does.Contain("Evidence digest: ovl-evid-1:sha256:"));
        Assert.That(text, Does.Contain("P0118"));
        Assert.That(text, Does.Contain("P0700"));
        Assert.That(text, Does.Contain("append="));
        Assert.That(text, Does.Contain("Physical hardware access: None"));
    }

    [Test]
    public async Task ReplayBoundsPreserveFullCanonicalDigestWhileMarkingPartialAnalysis()
    {
        const string sessionId = "obd-bounded-replay-01";
        var store = new SqliteSessionStore(_workspace);
        int totalEnvelopes = OfflineDiagnosticInvestigator.MaxResponseEnvelopes + 5;
        var source = new ManyObdEnvelopeSource(totalEnvelopes);

        RecordingResult rec = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            sessionId);
        Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));

        string expectedFullDigest;
        await using (ICommittedEvidenceReader baseline = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            expectedFullDigest = (await ReplayEngine.ReplayAsync(baseline)).EvidenceDigest;
        }

        DiagnosticInvestigationReport report;
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }

        Assert.That(report.EvidenceDigest, Is.EqualTo(expectedFullDigest));
        Assert.That(report.IsPartialAnalysis, Is.True);
        Assert.That(report.PartialAnalysisReason, Does.Contain("5 envelope(s)"));
        Assert.That(report.ObservedRawResponses, Has.Length.EqualTo(OfflineDiagnosticInvestigator.MaxResponseEnvelopes));
    }

    [Test]
    public async Task TimeSeriesDemoPreservesEcuVerificationClockSegmentsAndLossGapsAcrossReplay()
    {
        const string sessionId = "obd-timeseries-replay-01";
        var store = new SqliteSessionStore(_workspace);
        await using var source = new SyntheticObdTimeSeriesSource(seed: 101UL);

        RecordingResult rec = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            sessionId);
        Assert.That(rec.FinalizationConfirmed, Is.True);
        Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));

        string expectedDigest;
        await using (ICommittedEvidenceReader baseline = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            expectedDigest = (await ReplayEngine.ReplayAsync(baseline)).EvidenceDigest;
        }

        DiagnosticInvestigationReport report;
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId))
        {
            report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }

        Assert.That(report.EvidenceDigest, Is.EqualTo(expectedDigest));
        Assert.That(report.ClockSegments, Has.Length.EqualTo(2));
        Assert.That(report.LossGapAppendIndices, Has.Length.EqualTo(1));
        Assert.That(report.FuelSystemStatuses, Has.Length.EqualTo(1));
        Assert.That(report.OxygenSensorReadings, Has.Length.EqualTo(1));
        Assert.That(report.ObservedRawResponses.All(r => r.EcuVerification == ProvenanceVerification.SyntheticDeclared), Is.True);
        Assert.That(report.CalculatedFindings.Select(f => f.RuleId), Does.Contain("ovl.rule.demo.fuel_trim_bank_imbalance"));
    }

    [Test]
    public async Task CarScannerAndWideCsvFixturesPersistInSqliteAndReplayWithoutFabricatedRawBytes()
    {
        string repoRoot = FindRepositoryRoot();
        string carScannerPath = Path.Combine(repoRoot, "fixtures", "synthetic", "diagnostics-v1", "sample_carscanner_long.csv");
        string beforeText = await File.ReadAllTextAsync(carScannerPath);

        CsvPreviewResult preview = CsvPreviewResult.InspectFile(carScannerPath);
        Assert.That(preview.DetectedFormat, Is.EqualTo(CsvFormatKind.CarScannerLong));
        Assert.That(preview.Delimiter, Is.EqualTo(';'));

        var store = new SqliteSessionStore(_workspace);
        var options = new CsvImportOptions(
            carScannerPath,
            preview.DetectedFormat,
            preview.Delimiter,
            preview.DecimalSeparator,
            preview.SuggestedTimestampColumnIndex,
            preview.SuggestedTimestampKind,
            preview.SuggestedMappings,
            DeclaredOrigin: EvidenceOrigin.Physical,
            SourceId: "ovl.import.csv.carscanner");

        await using var source = new CsvImportObservationSource(options);
        RecordingResult rec = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "csv-carscanner-01");

        Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(rec.FinalizationConfirmed, Is.True);

        // Original CSV file must remain completely untouched.
        Assert.That(await File.ReadAllTextAsync(carScannerPath), Is.EqualTo(beforeText));

        AssembledEvidenceSession session = await store.ReadCommittedSessionAsync("csv-carscanner-01");
        Assert.That(session.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.FileImport));
        Assert.That(session.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
        Assert.That(session.Provenance.ScenarioContentHash, Is.EqualTo($"sha256:{preview.Sha256Hex}"));
        Assert.That(session.Records.Count(static r => r.Kind == RecordKind.RawBytes), Is.Zero);
        Assert.That(session.Records.Count(static r => r.Kind == RecordKind.SyntheticSample), Is.EqualTo(9));

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("csv-carscanner-01");
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

        Assert.That(report.ImportedMeasurements, Has.Length.EqualTo(9));
        Assert.That(report.AcquisitionSummary, Does.Contain("FileImport").And.Contain("Unverified").And.Contain(preview.Sha256Hex));

        var overview = DiagnosticSensorCatalogBuilder.Build(report);
        DiagnosticSensorCatalogRow rpm = overview.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE);
        Assert.That(rpm.ObservationCount, Is.EqualTo(3));
        Assert.That(rpm.ValueDisplay, Is.EqualTo("2200"));
        Assert.That(rpm.MinValueDisplay, Is.EqualTo("825"));
        Assert.That(rpm.MaxValueDisplay, Is.EqualTo("2200"));
    }

    [Test]
    public async Task EnhancedUdsSourcePersistsInSqliteReplaysDeterministicallyAndPreservesOriginalBytes()
    {
        var store = new SqliteSessionStore(_workspace);
        await using var source = new SyntheticEnhancedDiagnosticSource(seed: 202UL);
        RecordingResult rec = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "uds-enhanced-01");
        Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(rec.FinalizationConfirmed, Is.True);

        string expectedDigest;
        await using (ICommittedEvidenceReader baseline = await store.OpenTerminalSnapshotAsync("uds-enhanced-01"))
        {
            expectedDigest = (await ReplayEngine.ReplayAsync(baseline)).EvidenceDigest;
        }

        // First replay WITH incompatible profile (blocks UDS 0x22 decode without altering digest)
        DiagnosticInvestigationReport blockedReport;
        await using (ICommittedEvidenceReader reader1 = await store.OpenTerminalSnapshotAsync("uds-enhanced-01"))
        {
            blockedReport = await DiagnosticSessionReplay.InvestigateSessionAsync(
                reader1,
                VehicleApplicabilityProfile.Unknown,
                manualDtcs: null,
                SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack(),
                CancellationToken.None);
        }

        Assert.That(blockedReport.EvidenceDigest, Is.EqualTo(expectedDigest));
        Assert.That(blockedReport.VehicleDefinitionValidation?.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.InsufficientVehicleInfo));
        Assert.That(blockedReport.DecodedMeasurements.Any(m => m.SignalId == "uds.vvt_intake_cam_actual" && m.Validity == SampleValidity.Valid), Is.False);

        // Second replay WITH matching synthetic profile (decodes 0x22 + 0x19; EvidenceDigest stays identical)
        DiagnosticInvestigationReport decodedReport;
        await using (ICommittedEvidenceReader reader2 = await store.OpenTerminalSnapshotAsync("uds-enhanced-01"))
        {
            decodedReport = await DiagnosticSessionReplay.InvestigateSessionAsync(
                reader2,
                SyntheticEnhancedDiagnosticSource.CreateSyntheticVehicleProfile(),
                manualDtcs: null,
                SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack(),
                CancellationToken.None);
        }

        Assert.That(decodedReport.EvidenceDigest, Is.EqualTo(expectedDigest));
        Assert.That(decodedReport.ReportedDtcs.Select(d => d.DisplayCode), Does.Contain("P0171").And.Contain("P1234-56"));
        Assert.That(decodedReport.DecodedMeasurements.Any(m => m.SignalId == "uds.vvt_intake_cam_actual" && m.Validity == SampleValidity.Valid), Is.True);
        Assert.That(decodedReport.DecodedMeasurements.Any(m => m.SignalId == "uds.hp_fuel_rail_target" && m.Validity == SampleValidity.Valid), Is.True);
    }

    [Test]
    public async Task SelectableReplayWindowInspectsLaterSamplesWhilePreservingDigestAndCompletenessFacts()
    {
        string csvPath = Path.Combine(_workspace, "many_samples.csv");
        var lines = new List<string> { "SECONDS,Engine RPM (rpm)" };
        for (int i = 0; i < 12; i++)
        {
            lines.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{i}.0,{800 + (i * 100)}"));
        }

        await File.WriteAllLinesAsync(csvPath, lines);
        CsvPreviewResult preview = CsvPreviewResult.InspectFile(csvPath);
        var options = new CsvImportOptions(
            csvPath,
            preview.DetectedFormat,
            preview.Delimiter,
            preview.DecimalSeparator,
            preview.SuggestedTimestampColumnIndex,
            preview.SuggestedTimestampKind,
            preview.SuggestedMappings);

        var store = new SqliteSessionStore(_workspace);
        await using var source = new CsvImportObservationSource(options);
        RecordingResult rec = await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, "csv-window-01");
        Assert.That(rec.FinalizationConfirmed, Is.True);

        DiagnosticInvestigationReport fullReport;
        await using (ICommittedEvidenceReader rFull = await store.OpenTerminalSnapshotAsync("csv-window-01"))
        {
            fullReport = await DiagnosticSessionReplay.InvestigateSessionAsync(rFull);
        }

        DiagnosticInvestigationReport slicedReport;
        await using (ICommittedEvidenceReader rSlice = await store.OpenTerminalSnapshotAsync("csv-window-01"))
        {
            slicedReport = await DiagnosticSessionReplay.InvestigateSessionAsync(
                rSlice,
                VehicleApplicabilityProfile.Unknown,
                manualDtcs: null,
                vehicleDefinition: null,
                new DiagnosticReplayWindow(sampleOffset: 5, maxSamples: 4),
                cancellationToken: CancellationToken.None);
        }

        Assert.That(fullReport.TotalPersistedSampleCount, Is.EqualTo(12));
        Assert.That(slicedReport.TotalPersistedSampleCount, Is.EqualTo(12));
        Assert.That(slicedReport.EvidenceDigest, Is.EqualTo(fullReport.EvidenceDigest));
        Assert.That(slicedReport.ImportedMeasurements, Has.Length.EqualTo(4));
        Assert.That(slicedReport.ImportedMeasurements[0].Value?.Mantissa, Is.EqualTo(1300));
        Assert.That(slicedReport.IsPartialAnalysis, Is.True);
        Assert.That(slicedReport.AnalysisWindowStart, Is.EqualTo(5));
        Assert.That(slicedReport.PartialAnalysisReason, Does.Contain("[5..9)"));
    }

    [Test]
    public async Task ScriptedElmAcquisitionPersistsInSqliteReplaysFaultsAndPreservesIncompleteOnCancel()
    {
        var store = new SqliteSessionStore(_workspace);
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator);
        await using ScriptedElmTransport transport = SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 4);
        await session.ConnectAsync(transport);

        ElmApprovedOperation[] ops =
        [
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0105"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0106"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0142"),
        ];

        var liveObs = new List<ElmAcquisitionObservation>();
        RecordingResult completeRec;
        await using (ElmObservationSource completeSrc = session.CreateRecordingSource(
            ops,
            TimeSpan.Zero,
            maxCycles: 3,
            obs => liveObs.Add(obs)))
        {
            completeRec = await RecordingCoordinator.RecordAsync(completeSrc, store, RecordingOptions.Default, "elm-sim-complete");
        }
        Assert.That(completeRec.FinalizationConfirmed, Is.True);
        Assert.That(completeRec.Completeness, Is.EqualTo(CompletenessStatus.Complete));

        DiagnosticInvestigationReport report;
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-sim-complete"))
        {
            report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }

        Assert.That(report.AcquisitionSummary, Does.Contain("Synthetic").And.Contain("SyntheticDeclared"));
        Assert.That(report.ReportedDtcs.Select(static d => d.DisplayCode), Does.Contain("P0171").And.Contain("P0700"));
        Assert.That(report.MalformedResponses, Is.Not.Empty, "Intentional malformed trim reply must be surfaced.");
        Assert.That(report.DecodedMeasurements.Any(static m => m.SignalId == "obd.engine_speed" && m.Value?.Mantissa == 0), Is.True);
        Assert.That(report.QueryOutcomes, Does.Contain(DiagnosticQueryOutcome.NoResponse));

        // Interrupted recording must persist honestly without claiming full completion if cancelled early
        using var cancelCts = new CancellationTokenSource();
        int seen = 0;
        RecordingResult cancelledRec;
        await using (ElmObservationSource cancelledSrc = session.CreateRecordingSource(
            ops,
            TimeSpan.FromMilliseconds(20),
            maxCycles: 20,
            _ =>
            {
                if (Interlocked.Increment(ref seen) >= 2)
                {
                    cancelCts.Cancel();
                }
            },
            cancelCts.Token))
        {
            cancelledRec = await RecordingCoordinator.RecordAsync(cancelledSrc, store, RecordingOptions.Default, "elm-sim-cancelled");
        }
        Assert.That(cancelledRec.FinalizationConfirmed, Is.True);
        Assert.That(cancelledRec.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
    }

    private sealed class ManyObdEnvelopeSource(int count) : OpenVehicleLab.Core.Acquisition.IObservationSource
    {
        public OpenVehicleLab.Core.Acquisition.SourceDescriptor Descriptor { get; } = new(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "ovl.test.many",
                "1.0.0",
                "ovl.test.many",
                "1.0.0",
                "many-obd-envelopes",
                "1.0",
                null,
                1UL),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: count);

        public async IAsyncEnumerable<OpenVehicleLab.Core.Acquisition.SourceEvent> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var seg = new OpenVehicleLab.Core.Time.ClockSegment(1, "boot", "synthetic-monotonic", 1_000_000);
            yield return new OpenVehicleLab.Core.Acquisition.ClockSegmentAnnouncement(seg);

            var envelope = new ObdRawEnvelopeV1(
                ObdRawPayloadKind.CompleteApplicationPayload,
                ProvenanceVerification.SyntheticDeclared,
                "7E8",
                0x01,
                0x05,
                null,
                "test",
                [0x41, 0x05, 0x5A]);
            var payload = envelope.Encode();

            for (int i = 1; i <= count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new OpenVehicleLab.Core.Acquisition.RawObservationEvent(
                    new OpenVehicleLab.Core.Time.ClockTimestamp(1, i * 1_000L),
                    payload,
                    "obd/raw/test",
                    i);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenVehicleLab.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate OpenVehicleLab.slnx from test base directory.");
    }
}
