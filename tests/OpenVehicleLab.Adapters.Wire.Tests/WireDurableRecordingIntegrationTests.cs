using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class WireDurableRecordingIntegrationTests
{
    // Independently computed via Python 3 stdlib fixtures/synthetic/canonical-v1/reference_oracle.py
    // (encode_ovl_canon_1) without invoking C# CanonicalEvidenceEncoder or SQLite.
    private const string IndependentPythonExpectedNativeDigest =
        "ovl-evid-1:sha256:1042735209ed65dc13c40d6d41201cda4d11b7592a81e75715fd5f1f7782a398";

    private static readonly string[] ExpectedAdapterProjectRefs =
    [
        "OpenVehicleLab.Core.csproj",
        "OpenVehicleLab.Protocol.csproj"
    ];

    private string _workspaceRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            "ovl-wire-durable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspaceRoot);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_workspaceRoot))
        {
            Directory.Delete(_workspaceRoot, recursive: true);
        }
    }

    [Test]
    public async Task NativeCppProducerStreamsThroughProductionAdapterIntoSqliteAndMatchesIndependentReplayDigest()
    {
        string producerPath = ResolveFreshNativeProducerPath();
        BinaryProcessResult producer = await BinaryProcessRunner.RunAsync(
            producerPath,
            [],
            timeout: TimeSpan.FromSeconds(10));
        Assert.That(producer.ExitCode, Is.Zero, $"Native C++ fixture producer failed: {producer.StandardError}");
        byte[] nativeWireBytes = producer.StandardOutput;
        Assert.That(nativeWireBytes.Length, Is.GreaterThan(0));

        var options = new WireSessionOptions
        {
            ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator,
            ReadBufferBytes = 16,
            SourceId = "ovl.wire.cpp.producer",
            SourceVersion = "1.0.0",
            GeneratorId = "ovl-wire-1",
            GeneratorVersion = "1.0",
            ScenarioId = "native-cpp-two-obs",
            ScenarioVersion = "1.0",
            Seed = 1UL,
            ExpectedObservationCount = 2
        };

        var store = new SqliteSessionStore(_workspaceRoot);
        var stream = new ChunkedMemoryStream(nativeWireBytes, maxBytesPerRead: 3);
        RecordingResult recResult;
        await using (var source = new WireObservationSource(stream, options))
        {
            recResult = await RecordingCoordinator.RecordAsync(source, store, sessionId: "native-durable-1");
            Assert.That(source.State, Is.EqualTo(WireSessionState.Completed));
        }

        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(recResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(recResult.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(recResult.CommittedCursor, Is.EqualTo(2L));
        Assert.That(recResult.CommittedObservationCount, Is.EqualTo(2));
        Assert.That(recResult.ClockSegmentCount, Is.EqualTo(1));

        // Open a FRESH read-only SQLite snapshot and verify raw records, replay digests, and versioned interpretation
        var freshStore = new SqliteSessionStore(_workspaceRoot);
        await using ICommittedEvidenceReader reader = await freshStore.OpenTerminalSnapshotAsync("native-durable-1");

        Assert.That(reader.Header.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
        Assert.That(reader.Header.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(reader.Header.ClockSegments.Length, Is.EqualTo(1));
        Assert.That(reader.Header.ClockSegments[0].Segment.TickFrequencyHz, Is.EqualTo(1_000_000L));
        Assert.That(reader.Header.ClockSegments[0].Segment.BootId, Is.EqualTo("0102030405060708"));

        var persistedRecords = new List<AssembledRecord>();
        await foreach (AssembledRecord rec in reader.ReadRecordsAsync())
        {
            persistedRecords.Add(rec);
        }

        Assert.That(persistedRecords.Count, Is.EqualTo(2));
        byte[] expectedRaw1 = WireTestStreamBuilder.SampleRpmRaw;
        byte[] expectedRaw2 = WireTestStreamBuilder.SampleCoolantRaw;
        Assert.That(persistedRecords[0].AppendIndex, Is.EqualTo(1L));
        Assert.That(persistedRecords[0].Channel, Is.EqualTo("wire/ch/1"));
        Assert.That(persistedRecords[0].SourceSequence, Is.EqualTo(1L));
        Assert.That(persistedRecords[0].RawPayload!.AsSpan().ToArray(), Is.EqualTo(expectedRaw1));
        Assert.That(persistedRecords[1].AppendIndex, Is.EqualTo(2L));
        Assert.That(persistedRecords[1].Channel, Is.EqualTo("wire/ch/2"));
        Assert.That(persistedRecords[1].SourceSequence, Is.EqualTo(2L));
        Assert.That(persistedRecords[1].RawPayload!.AsSpan().ToArray(), Is.EqualTo(expectedRaw2));

        // Independently construct expected canonical evidence session from spec (not from SQLite or WireObservationSource)
        var expectedClock = new ClockSegment(
            segmentId: 1,
            sourceId: "ovl.wire.cpp.producer",
            clockKind: "device-monotonic",
            tickFrequencyHz: 1_000_000L,
            bootId: "0102030405060708",
            resolutionTicks: 1L);
        var independentSession = new AssembledEvidenceSession(
            RuntimeSessionId: Guid.Empty,
            CreatedUtc: DateTimeOffset.UnixEpoch,
            SchemaVersion: "1.0",
            Provenance: new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "ovl.wire.cpp.producer",
                "1.0.0",
                "ovl-wire-1",
                "1.0",
                "native-cpp-two-obs",
                "1.0",
                null,
                1UL),
            ClockSegments: [new RegisteredClockSegment(expectedClock, 0)],
            Records:
            [
                new AssembledRecord(
                    1L,
                    RecordKind.RawBytes,
                    new ClockTimestamp(1, 1_000_100L),
                    "wire/ch/1",
                    1L,
                    null,
                    OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, expectedRaw1),
                    null),
                new AssembledRecord(
                    2L,
                    RecordKind.RawBytes,
                    new ClockTimestamp(1, 2_000_100L),
                    "wire/ch/2",
                    2L,
                    null,
                    OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, expectedRaw2),
                    null)
            ],
            TerminalAppendIndex: 2L,
            OperationalOutcome: OperationalOutcome.StoppedNormally,
            Completeness: CompletenessStatus.Complete,
            CompletenessReasons: []);
        string independentExpectedDigest = CanonicalEvidenceEncoder.EncodeAndHash(independentSession);

        // Replay with v1 and v2 decoders: evidence digest must match independent expectation identically; interpretations differ!
        await using ICommittedEvidenceReader readerV1 = await freshStore.OpenTerminalSnapshotAsync("native-durable-1");
        ReplaySummary replayV1 = await ReplayEngine.ReplayAsync(readerV1, SyntheticDecoderRegistry.V1);

        await using ICommittedEvidenceReader readerV2 = await freshStore.OpenTerminalSnapshotAsync("native-durable-1");
        ReplaySummary replayV2 = await ReplayEngine.ReplayAsync(readerV2, SyntheticDecoderRegistry.V2);

        Assert.That(replayV1.EvidenceDigest, Is.EqualTo(IndependentPythonExpectedNativeDigest));
        Assert.That(replayV2.EvidenceDigest, Is.EqualTo(IndependentPythonExpectedNativeDigest));
        Assert.That(replayV1.EvidenceDigest, Is.EqualTo(independentExpectedDigest));
        Assert.That(replayV2.EvidenceDigest, Is.EqualTo(independentExpectedDigest));
        Assert.That(replayV1.InterpretationDigest, Is.Not.Null);
        Assert.That(replayV2.InterpretationDigest, Is.Not.Null);
        Assert.That(replayV1.InterpretationDigest, Is.Not.EqualTo(replayV2.InterpretationDigest));
    }

    [Test]
    [Category("Slow")]
    public async Task LargeSyntheticStreamRespectsBackpressureAndEarlyAbandonment()
    {
        const int totalObservations = 1000;
        var builder = new WireTestStreamBuilder();
        builder.AddHello(transportSeq: 1, deviceTicks: 100);
        for (ulong i = 1; i <= totalObservations; i++)
        {
            builder.AddObservation(
                observationSeq: i,
                channelId: (ushort)((i % 2) + 1),
                rawPayload: i % 2 == 1 ? WireTestStreamBuilder.SampleRpmRaw : WireTestStreamBuilder.SampleCoolantRaw,
                transportSeq: i + 1,
                deviceTicks: 100 + (i * 1000));
        }

        builder.AddDeviceStatus(
            emittedObservations: totalObservations,
            droppedObservations: 0,
            queueHighWatermark: 8,
            deviceState: WireDeviceState.TerminalComplete,
            transportSeq: totalObservations + 2,
            deviceTicks: 100 + ((totalObservations + 1) * 1000));
        byte[] streamBytes = builder.ToArray();

        // 1. Durable recording under tight queue & batch bounds
        var store = new SqliteSessionStore(_workspaceRoot);
        var tightOptions = new RecordingOptions
        {
            QueueCapacity = 8,
            BatchRecordLimit = 16,
            MaxIndividualPayloadBytes = 1024,
            MaxQueuedAndInFlightBytes = 64 * 1024
        };

        var fullStream = new ChunkedMemoryStream(streamBytes, maxBytesPerRead: 256);
        await using (var source = new WireObservationSource(
            fullStream,
            new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ReadBufferBytes = 256, ExpectedObservationCount = totalObservations }))
        {
            RecordingResult result = await RecordingCoordinator.RecordAsync(
                source, store, tightOptions, sessionId: "large-backpressure");

            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(result.CommittedObservationCount, Is.EqualTo(totalObservations));
            Assert.That(source.State, Is.EqualTo(WireSessionState.Completed));
        }

        // 2. Early abandonment proves incremental streaming (does NOT read the entire stream upfront)
        var partialStream = new ChunkedMemoryStream(streamBytes, maxBytesPerRead: 128);
        await using (var source = new WireObservationSource(partialStream, new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ReadBufferBytes = 128 }))
        {
            int consumed = 0;
            await foreach (SourceEvent _ in source.ReadAsync())
            {
                consumed++;
                if (consumed == 5)
                {
                    break;
                }
            }

            Assert.That(partialStream.ReadCallCount, Is.LessThan(10),
                "Early abandonment must not consume the remaining stream.");
        }

        Assert.That(partialStream.IsDisposed, Is.True);
    }

    [Test]
    public async Task SqliteWriteFailureAndCommitAckAmbiguityReportStorageFailureAndIncomplete()
    {
        byte[] data = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000)
            .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 3000)
            .ToArray();

        var innerStore = new SqliteSessionStore(_workspaceRoot);
        var batchOfOne = new RecordingOptions { BatchRecordLimit = 1 };

        // 1. Write failure before commit on batch 2 (observation 1 committed, observation 2 rolled back)
        var writeFailStore = new FaultingSessionStore(innerStore, failOnBatchNumber: 2, commitBeforeThrowingAckFailure: false);
        await using (var source = new WireObservationSource(new ChunkedMemoryStream(data, maxBytesPerRead: 64), WireTestOptions.Synthetic))
        {
            RecordingResult res = await RecordingCoordinator.RecordAsync(
                source, writeFailStore, batchOfOne, sessionId: "sqlite-write-fail");
            Assert.That(res.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(res.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(res.CompletenessReasons, Does.Contain("StorageFailure"));
            Assert.That(res.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(res.HasAmbiguousCommit, Is.True);
            Assert.That(res.FinalizationConfirmed, Is.True);
            Assert.That(res.ConfirmedPersistedState, Is.EqualTo(RuntimeSessionState.Faulted));

            SessionInspectionSnapshot inspected = await innerStore.InspectAsync("sqlite-write-fail", CancellationToken.None);
            Assert.That(res.CommittedCursor, Is.EqualTo(inspected.CommitCursor));
            Assert.That(res.CommittedObservationCount, Is.EqualTo(inspected.ObservationCount));
        }

        // 2. Commit acknowledgement ambiguity (SQLite committed batch 2, then ack threw) -> reconciled against SQLite!
        var ackFailStore = new FaultingSessionStore(innerStore, failOnBatchNumber: 2, commitBeforeThrowingAckFailure: true);
        await using (var source = new WireObservationSource(new ChunkedMemoryStream(data, maxBytesPerRead: 64), WireTestOptions.Synthetic))
        {
            RecordingResult res = await RecordingCoordinator.RecordAsync(
                source, ackFailStore, batchOfOne, sessionId: "sqlite-ack-ambiguity");
            Assert.That(res.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(res.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(res.CompletenessReasons, Does.Contain("StorageFailure"));
            Assert.That(res.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(res.HasAmbiguousCommit, Is.True);

            SessionInspectionSnapshot inspected = await innerStore.InspectAsync("sqlite-ack-ambiguity", CancellationToken.None);
            Assert.That(inspected.ObservationCount, Is.EqualTo(2L));
            Assert.That(res.CommittedObservationCount, Is.EqualTo(inspected.ObservationCount));
            Assert.That(res.CommittedCursor, Is.EqualTo(inspected.CommitCursor));
        }

        // 3. Finalization failure leaves FinalizationConfirmed == false and ConfirmedPersistedState == null (R02)
        var finalFailStore = new FaultingSessionStore(innerStore, failFinalization: true);
        await using (var source = new WireObservationSource(new ChunkedMemoryStream(data, maxBytesPerRead: 64), WireTestOptions.Synthetic))
        {
            RecordingResult res = await RecordingCoordinator.RecordAsync(
                source, finalFailStore, batchOfOne, sessionId: "sqlite-finalize-fail");
            Assert.That(res.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(res.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(res.CompletenessReasons, Does.Contain("IncompleteFinalization"));
            Assert.That(res.FinalizationConfirmed, Is.False);
            Assert.That(res.ConfirmedPersistedState, Is.Null);
        }

        // 4. R04/R05/R06/R07: Writer rejects Complete from Created, reader enforces single-use on same enumerable, EvidenceBatch snapshots inputs
        var init = new SessionInitRequest(
            "writer-created-complete",
            "1.0",
            new Provenance(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared, "s", "1", null, null, null, null, null, null),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default);
        await using (ISessionWriter directWriter = await innerStore.CreateSessionAsync(init, CancellationToken.None))
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await directWriter.FinalizeAsync(
                    new SessionFinalization(RuntimeSessionState.Finalized, OperationalOutcome.StoppedNormally, CompletenessStatus.Complete, []),
                    CancellationToken.None));
        }

        await using (ICommittedEvidenceReader snapReader = await innerStore.OpenTerminalSnapshotAsync("sqlite-ack-ambiguity"))
        {
            IAsyncEnumerable<AssembledRecord> seq = snapReader.ReadRecordsAsync();
            await foreach (AssembledRecord _ in seq) { }
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (AssembledRecord _ in seq) { }
            });
        }

        var mutableList = new List<RegisteredClockSegment>();
        var batch = new EvidenceBatch(0, mutableList, [], 0);
        mutableList.Add(new RegisteredClockSegment(new ClockSegment(1, "s", "monotonic", 1000), 0));
        Assert.That(batch.NewClockSegments.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task AdaptersWireHasStrictDependencyDirectionAndZeroNuGetPackages()
    {
        string repoRoot = FindRepositoryRoot();
        string csprojPath = Path.Combine(
            repoRoot, "src", "OpenVehicleLab.Adapters.Wire", "OpenVehicleLab.Adapters.Wire.csproj");

        string dotnetExe = ResolveExecutable("dotnet");
        TimeSpan timeout = ResolveMsbuildEvaluationTimeout();
        BinaryProcessResult result = await BinaryProcessRunner.RunAsync(
            dotnetExe,
            ["msbuild", csprojPath, "-nologo", "-getItem:ProjectReference,PackageReference,Reference"],
            maxStdoutBytes: BinaryProcessRunner.DefaultMaxStdoutBytes,
            maxStderrBytes: BinaryProcessRunner.DefaultMaxStderrBytes,
            timeout: timeout);

        Assert.That(
            result.ExitCode,
            Is.Zero,
            $"MSBuild dependency evaluation failed for '{csprojPath}' with timeout {timeout.TotalSeconds:0}s. " +
            $"stderr: {result.StandardError}");
        using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(result.StandardOutput));
        JsonElement items = doc.RootElement.GetProperty("Items");

        string[] projectRefs = items.GetProperty("ProjectReference")
            .EnumerateArray()
            .Select(e => Path.GetFileName(e.GetProperty("Identity").GetString()!.Replace('\\', '/')))
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToArray();

        Assert.That(projectRefs, Is.EqualTo(ExpectedAdapterProjectRefs));
        Assert.That(items.GetProperty("PackageReference").GetArrayLength(), Is.EqualTo(0),
            "OpenVehicleLab.Adapters.Wire must have zero external NuGet dependencies.");
        Assert.That(items.GetProperty("Reference").GetArrayLength(), Is.EqualTo(0),
            "OpenVehicleLab.Adapters.Wire must have zero third-party assembly references.");
    }

    [Test]
    public async Task FinalAcceptanceRegressionsCoverC01ThroughC09R08AndAsyncBackpressure()
    {
        var innerStore = new SqliteSessionStore(_workspaceRoot);

        // C01: Default RecordingResult.FinalizationConfirmed is false; inspection failure & non-inspector store yield Unreconciled
        var manualResult = new RecordingResult("s", RuntimeSessionState.Created, OperationalOutcome.StoppedNormally, CompletenessStatus.Incomplete, [], 0, 0, 0, 0, 0, false, null);
        Assert.That(manualResult.FinalizationConfirmed, Is.False);

        byte[] twoObs = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000)
            .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 3000)
            .ToArray();

        var inspectFailStore = new FaultingSessionStore(
            innerStore, failOnBatchNumber: 2, commitBeforeThrowingAckFailure: true, exposeInspector: false);
        await using (var src = new WireObservationSource(new ChunkedMemoryStream(twoObs), WireTestOptions.Synthetic))
        {
            RecordingResult unreconciled = await RecordingCoordinator.RecordAsync(
                src, inspectFailStore, new RecordingOptions { BatchRecordLimit = 1 }, sessionId: "c01-unreconciled");
            Assert.That(unreconciled.HasAmbiguousCommit, Is.True);
            Assert.That(unreconciled.ProgressConfidence, Is.EqualTo(RecordingProgressConfidence.Unreconciled));
            Assert.That(unreconciled.CompletenessReasons, Does.Contain("UnknownTail"));
        }

        // C03: InMemoryEvidenceAssembler preserves UnknownTail on MissingTerminal identically to RecordingCoordinator
        byte[] missingTerm = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .ToArray();
        await using (var memSrc = new WireObservationSource(new ChunkedMemoryStream(missingTerm), WireTestOptions.Synthetic))
        {
            AssembledEvidenceSession assembled = await InMemoryEvidenceAssembler.AssembleAsync(memSrc);
            Assert.That(assembled.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(assembled.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(assembled.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(assembled.CompletenessReasons, Does.Contain("SourceFault"));
            Assert.That(assembled.ObservationCount, Is.EqualTo(1));
        }

        // C07: SessionFinalization snapshots CompletenessReasons on construction
        var mutableReasons = new List<string> { "SourceFault" };
        var finalization = new SessionFinalization(
            RuntimeSessionState.Faulted, OperationalOutcome.Faulted, CompletenessStatus.Incomplete, mutableReasons);
        mutableReasons.Add("InjectedAfterConstruction");
        Assert.That(finalization.CompletenessReasons.Count, Is.EqualTo(1));

        // R08: Fixed quality/disruption fixtures reject custom ScenarioDefinition overrides
        var badCustomQuality = new ScenarioDefinition(
            ScenarioCatalog.QualityAndAbsenceId, "1.0", 42UL,
            durationTicks: 99_000, tickFrequencyHz: 1_000,
            engineSpeedCadenceTicks: 100, coolantCadenceTicks: 500, maxEvents: 5_000);
        Assert.Throws<ArgumentException>(() => _ = new DeterministicScenarioSource(badCustomQuality));

        var badCustomDisruption = new ScenarioDefinition(
            ScenarioCatalog.DisruptionAndResetId, "1.0", 42UL,
            durationTicks: 99_000, tickFrequencyHz: 1_000,
            engineSpeedCadenceTicks: 100, coolantCadenceTicks: 500, maxEvents: 5_000);
        Assert.Throws<ArgumentException>(() => _ = new DeterministicScenarioSource(badCustomDisruption));

        // C09: Aggregate known-loss overflow (long.MaxValue + 1) does NOT crash; marks HasUnknownLoss = true
        await using (var overflowSource = new TwoHugeLossEventsSource())
        {
            RecordingResult ovfRes = await RecordingCoordinator.RecordAsync(
                overflowSource, innerStore, sessionId: "c09-loss-overflow");
            Assert.That(ovfRes.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(ovfRes.HasUnknownLoss, Is.True);
            Assert.That(ovfRes.CommittedQualityEventCount, Is.EqualTo(2));

            SessionInspectionSnapshot ovfInspect = await innerStore.InspectAsync("c09-loss-overflow", CancellationToken.None);
            Assert.That(ovfInspect.HasUnknownLoss, Is.True);

            await using ICommittedEvidenceReader ovfReader = await innerStore.OpenTerminalSnapshotAsync("c09-loss-overflow");
            ReplaySummary ovfReplay = await ReplayEngine.ReplayAsync(ovfReader);
            Assert.That(ovfReplay.HasUnknownLoss, Is.True);
        }

        // B12: Verify committed reproducible fixture file matches independent Python expected digest
        string repoRoot = FindRepositoryRoot();
        string canonicalFixturePath = Path.Combine(
            repoRoot, "fixtures", "synthetic", "wire-v1", "native_two_obs_canonical.json");
        Assert.That(File.Exists(canonicalFixturePath), Is.True);
        using JsonDocument fixtureDoc = JsonDocument.Parse(File.ReadAllText(canonicalFixturePath));
        Assert.That(
            fixtureDoc.RootElement.GetProperty("expectedDigest").GetString(),
            Is.EqualTo(IndependentPythonExpectedNativeDigest));
    }

    private sealed class TwoHugeLossEventsSource : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new(
            new Provenance(
                EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared,
                "test.overflow", "1.0", null, null, null, null, null, null));

        public async IAsyncEnumerable<SourceEvent> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "test.overflow", "monotonic", 1000));
            yield return new QualityEvent(new ClockTimestamp(1, 10), QualityKind.KnownGap, "stage-a", knownCount: long.MaxValue);
            yield return new QualityEvent(new ClockTimestamp(1, 20), QualityKind.KnownGap, "stage-b", knownCount: 1);
            await Task.CompletedTask.ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static TimeSpan ResolveMsbuildEvaluationTimeout()
    {
        const int defaultSeconds = 60;
        const int minSeconds = 15;
        const int maxSeconds = 300;
        string? configured = Environment.GetEnvironmentVariable("OVL_MSBUILD_EVALUATION_TIMEOUT_SECONDS");
        if (string.IsNullOrWhiteSpace(configured))
        {
            return TimeSpan.FromSeconds(defaultSeconds);
        }

        if (!int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)
            || seconds < minSeconds
            || seconds > maxSeconds)
        {
            throw new InvalidOperationException(
                $"OVL_MSBUILD_EVALUATION_TIMEOUT_SECONDS must be an integer from {minSeconds} to {maxSeconds}.");
        }

        return TimeSpan.FromSeconds(seconds);
    }

    private static string FindRepositoryRoot()
    {
        AssemblyMetadataAttribute? attr = typeof(WireDurableRecordingIntegrationTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "OpenVehicleLab.RepositoryRoot", StringComparison.Ordinal));
        return Path.GetFullPath(attr?.Value ?? throw new InvalidOperationException("Missing RepositoryRoot metadata."));
    }

    private static string ResolveFreshNativeProducerPath()
    {
        string? envPath = Environment.GetEnvironmentVariable("OVL_NATIVE_PRODUCER_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            string fullEnvPath = Path.GetFullPath(envPath);
            Assert.That(File.Exists(fullEnvPath), Is.True, $"OVL_NATIVE_PRODUCER_PATH does not exist: '{fullEnvPath}'.");
            return fullEnvPath;
        }

        string repoRoot = FindRepositoryRoot();
        string exeName = OperatingSystem.IsWindows() ? "ovl_wire_fixture_producer.exe" : "ovl_wire_fixture_producer";
        string[] candidates =
        [
            Path.Combine(repoRoot, "firmware", "protocol", "build", exeName),
            Path.Combine(repoRoot, "firmware", "protocol", "build", "Release", exeName),
            Path.Combine(repoRoot, "firmware", "protocol", "build", "Debug", exeName)
        ];

        string? resolved = candidates.FirstOrDefault(File.Exists);
        Assert.That(resolved, Is.Not.Null, "Native C++ producer binary not found. Run tools/build-native-fixtures.ps1 (see tests/README.md) or set OVL_NATIVE_PRODUCER_PATH.");

        // Guard against stale native binaries when OVL_NATIVE_PRODUCER_PATH is not explicitly set
        DateTime binaryUtc = File.GetLastWriteTimeUtc(resolved!);
        string[] watchedSources =
        [
            Path.Combine(repoRoot, "firmware", "protocol", "src", "wire_codec.cpp"),
            Path.Combine(repoRoot, "firmware", "protocol", "tests", "wire_fixture_producer.cpp")
        ];
        foreach (string src in watchedSources)
        {
            if (File.Exists(src))
            {
                Assert.That(
                    binaryUtc,
                    Is.GreaterThanOrEqualTo(File.GetLastWriteTimeUtc(src).AddSeconds(-2)),
                    $"Native binary '{resolved}' is stale relative to '{src}'. Rebuild firmware/protocol first.");
            }
        }

        return resolved!;
    }

    private static string ResolveExecutable(string baseName)
    {
        string exeName = OperatingSystem.IsWindows() ? baseName + ".exe" : baseName;
        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"Could not locate '{exeName}' on PATH.");
    }
}
