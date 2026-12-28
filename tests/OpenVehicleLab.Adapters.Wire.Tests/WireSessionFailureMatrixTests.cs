using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class WireSessionFailureMatrixTests
{
    private string _workspaceRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _workspaceRoot = Path.Combine(
            Path.GetTempPath(),
            "ovl-wire-matrix-" + Guid.NewGuid().ToString("N"));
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
    public async Task SingleUseOwnershipAbandonmentAndChunkedReadsEnforceContracts()
    {
        byte[] valid = BuildValidTwoObsStream();

        // 1. Calling ReadAsync without enumerating leaves state AwaitingHello
        await using (var unenumerated = new WireObservationSource(new ChunkedMemoryStream(valid), WireTestOptions.Synthetic))
        {
            IAsyncEnumerable<SourceEvent> enumerable = unenumerated.ReadAsync();
            Assert.That(unenumerated.State, Is.EqualTo(WireSessionState.AwaitingHello));

            // Enumerating once completes cleanly
            var events = new List<SourceEvent>();
            await foreach (SourceEvent ev in enumerable)
            {
                events.Add(ev);
            }

            Assert.That(events.Count, Is.EqualTo(3));
            Assert.That(unenumerated.State, Is.EqualTo(WireSessionState.Completed));

            // Repeated enumeration of the SAME returned enumerable is rejected
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await foreach (SourceEvent _ in enumerable)
                {
                }
            });
        }

        // 2. Short 1-byte reads with LeaveStreamOpen = false -> stream disposed automatically
        var ownedStream = new ChunkedMemoryStream(valid, maxBytesPerRead: 1);
        await using (var source = new WireObservationSource(ownedStream, new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, LeaveStreamOpen = false }))
        {
            await foreach (SourceEvent _ in source.ReadAsync())
            {
            }

            Assert.That(source.State, Is.EqualTo(WireSessionState.Completed));
            Assert.That(ownedStream.ReadCallCount, Is.GreaterThan(valid.Length));
        }

        Assert.That(ownedStream.IsDisposed, Is.True);

        // 3. LeaveStreamOpen = true -> caller retains ownership
        var borrowedStream = new ChunkedMemoryStream(valid, maxBytesPerRead: 4096);
        await using (var source = new WireObservationSource(borrowedStream, new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, LeaveStreamOpen = true }))
        {
            await foreach (SourceEvent _ in source.ReadAsync())
            {
            }

            Assert.That(source.State, Is.EqualTo(WireSessionState.Completed));
        }

        Assert.That(borrowedStream.IsDisposed, Is.False);
        await borrowedStream.DisposeAsync();

        // 4. Early abandonment transitions cleanly to Abandoned (never stuck in Receiving)
        await using (var abandonAfterHello = new WireObservationSource(new ChunkedMemoryStream(valid, maxBytesPerRead: 64), WireTestOptions.Synthetic))
        {
            await foreach (SourceEvent _ in abandonAfterHello.ReadAsync())
            {
                break; // abandon right after Hello ClockSegmentAnnouncement
            }

            Assert.That(abandonAfterHello.State, Is.EqualTo(WireSessionState.Abandoned));
        }

        await using (var abandonAfterObs = new WireObservationSource(new ChunkedMemoryStream(valid, maxBytesPerRead: 64), WireTestOptions.Synthetic))
        {
            int count = 0;
            await foreach (SourceEvent _ in abandonAfterObs.ReadAsync())
            {
                if (++count == 2)
                {
                    break; // abandon after 1st observation
                }
            }

            Assert.That(abandonAfterObs.State, Is.EqualTo(WireSessionState.Abandoned));
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task MissingTerminalStatusPersistsUnknownTailAndPreservesCommittedPrefix(int observationCount)
    {
        var builder = new WireTestStreamBuilder().AddHello(transportSeq: 1, deviceTicks: 100);
        for (ulong i = 1; i <= (ulong)observationCount; i++)
        {
            builder.AddObservation(
                observationSeq: i,
                channelId: 1,
                rawPayload: WireTestStreamBuilder.SampleRpmRaw,
                transportSeq: i + 1,
                deviceTicks: 100 + (i * 1000));
        }

        var store = new SqliteSessionStore(_workspaceRoot);
        string sessionId = $"missing-term-{observationCount}";
        await using var source = new WireObservationSource(new ChunkedMemoryStream(builder.ToArray(), maxBytesPerRead: 11), WireTestOptions.Synthetic);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, sessionId: sessionId);

        Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CompletenessReasons, Does.Contain("UnknownTail"));
        Assert.That(result.CompletenessReasons, Does.Contain("SourceFault"));
        Assert.That(result.HasUnknownLoss, Is.True);
        Assert.That(result.CommittedObservationCount, Is.EqualTo(observationCount));
        Assert.That(result.FinalizationConfirmed, Is.True);
        Assert.That(result.ConfirmedPersistedState, Is.EqualTo(RuntimeSessionState.Faulted));

        // Reopen fresh SQLite snapshot and verify replay preserves UnknownTail and exact observation prefix
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId);
        ReplaySummary summary = await ReplayEngine.ReplayAsync(reader);
        Assert.That(summary.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(summary.HasUnknownTail, Is.True);
        Assert.That(summary.ObservationCount, Is.EqualTo(observationCount));
    }

    [Test]
    public async Task DeviceReportedDropsArePersistedAsQualityEventsForRepresentableAndUnrepresentableCounts()
    {
        var store = new SqliteSessionStore(_workspaceRoot);

        // 1. Positive representable drop count (5) -> persisted QualityEvent(QueueOverflow, "device-wire", 5)
        byte[] drops5 = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(1, droppedObservations: 5, 4, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 2000)
            .ToArray();

        await using (var src5 = new WireObservationSource(new ChunkedMemoryStream(drops5, maxBytesPerRead: 16), WireTestOptions.Synthetic))
        {
            RecordingResult r5 = await RecordingCoordinator.RecordAsync(src5, store, sessionId: "drops-5");
            Assert.That(r5.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(r5.CommittedObservationCount, Is.EqualTo(1));
            Assert.That(r5.CommittedQualityEventCount, Is.EqualTo(1));
            Assert.That(r5.KnownLostCount, Is.EqualTo(5L));
            Assert.That(r5.CompletenessReasons, Does.Contain("QueueOverflow"));
        }

        // 2. Maximum representable Int64 drop count
        byte[] dropsMax = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddDeviceStatus(0, droppedObservations: (ulong)long.MaxValue, 4, WireDeviceState.TerminalComplete, transportSeq: 2, deviceTicks: 2000)
            .ToArray();

        await using (var srcMax = new WireObservationSource(new ChunkedMemoryStream(dropsMax, maxBytesPerRead: 16), WireTestOptions.Synthetic))
        {
            RecordingResult rMax = await RecordingCoordinator.RecordAsync(srcMax, store, sessionId: "drops-max");
            Assert.That(rMax.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(rMax.CommittedQualityEventCount, Is.EqualTo(1));
            Assert.That(rMax.KnownLostCount, Is.EqualTo(long.MaxValue));
        }

        // 3. Unrepresentable (> Int64.MaxValue) drop count -> QualityEvent with null KnownCount & HasUnknownLoss == true
        byte[] dropsOverflow = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddDeviceStatus(0, droppedObservations: (ulong)long.MaxValue + 1UL, 4, WireDeviceState.TerminalComplete, transportSeq: 2, deviceTicks: 2000)
            .ToArray();

        await using (var srcOver = new WireObservationSource(new ChunkedMemoryStream(dropsOverflow, maxBytesPerRead: 16), WireTestOptions.Synthetic))
        {
            RecordingResult rOver = await RecordingCoordinator.RecordAsync(srcOver, store, sessionId: "drops-overflow");
            Assert.That(rOver.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(rOver.CommittedQualityEventCount, Is.EqualTo(1));
            Assert.That(rOver.KnownLostCount, Is.EqualTo(0L));
            Assert.That(rOver.HasUnknownLoss, Is.True);
        }
    }

    [Test]
    public async Task CumulativeDeviceStatusTransitionsAndCountersAreValidated()
    {
        var store = new SqliteSessionStore(_workspaceRoot);

        // Valid progression: Running(1) -> Stopping(1) -> TerminalComplete(1)
        byte[] validProgression = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(1, 0, 2, WireDeviceState.Running, transportSeq: 3, deviceTicks: 1500)
            .AddDeviceStatus(1, 0, 3, WireDeviceState.Stopping, transportSeq: 4, deviceTicks: 1800)
            .AddDeviceStatus(1, 0, 3, WireDeviceState.TerminalComplete, transportSeq: 5, deviceTicks: 2000)
            .ToArray();

        await using (var validSrc = new WireObservationSource(new ChunkedMemoryStream(validProgression), WireTestOptions.Synthetic))
        {
            RecordingResult ok = await RecordingCoordinator.RecordAsync(validSrc, store, sessionId: "status-valid");
            Assert.That(ok.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(validSrc.State, Is.EqualTo(WireSessionState.Completed));
        }

        // Invalid cumulative status cases
        var invalidStatusCases = new (string Id, byte[] Data)[]
        {
            ("emitted-decreased", new WireTestStreamBuilder()
                .AddHello(transportSeq: 1, deviceTicks: 100)
                .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
                .AddDeviceStatus(1, 0, 2, WireDeviceState.Running, transportSeq: 3, deviceTicks: 1500)
                .AddDeviceStatus(0, 0, 2, WireDeviceState.Running, transportSeq: 4, deviceTicks: 1800)
                .ToArray()),
            ("watermark-decreased", new WireTestStreamBuilder()
                .AddHello(transportSeq: 1, deviceTicks: 100)
                .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
                .AddDeviceStatus(1, 0, 4, WireDeviceState.Running, transportSeq: 3, deviceTicks: 1500)
                .AddDeviceStatus(1, 0, 2, WireDeviceState.Running, transportSeq: 4, deviceTicks: 1800)
                .ToArray()),
            ("stopping-to-running", new WireTestStreamBuilder()
                .AddHello(transportSeq: 1, deviceTicks: 100)
                .AddDeviceStatus(0, 0, 1, WireDeviceState.Stopping, transportSeq: 2, deviceTicks: 1500)
                .AddDeviceStatus(0, 0, 1, WireDeviceState.Running, transportSeq: 3, deviceTicks: 1800)
                .ToArray()),
            ("obs-after-stopping", new WireTestStreamBuilder()
                .AddHello(transportSeq: 1, deviceTicks: 100)
                .AddDeviceStatus(0, 0, 1, WireDeviceState.Stopping, transportSeq: 2, deviceTicks: 1500)
                .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 3, deviceTicks: 1800)
                .ToArray()),
            ("duplicate-terminal", new WireTestStreamBuilder()
                .AddHello(transportSeq: 1, deviceTicks: 100)
                .AddDeviceStatus(0, 0, 0, WireDeviceState.TerminalComplete, transportSeq: 2, deviceTicks: 1500)
                .AddDeviceStatus(0, 0, 0, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 1800)
                .ToArray())
        };

        foreach ((string id, byte[] data) in invalidStatusCases)
        {
            await using var src = new WireObservationSource(new ChunkedMemoryStream(data), WireTestOptions.Synthetic);
            RecordingResult r = await RecordingCoordinator.RecordAsync(src, store, sessionId: $"b09-{id}");
            Assert.That(src.State, Is.EqualTo(WireSessionState.Faulted), $"Case '{id}'");
            Assert.That(r.Completeness, Is.EqualTo(CompletenessStatus.Incomplete), $"Case '{id}'");
        }
    }

    [TestCase(1L, CompletenessStatus.Incomplete)]
    [TestCase(2L, CompletenessStatus.Complete)]
    [TestCase(3L, CompletenessStatus.Incomplete)]
    public async Task ProtocolCompletionRemainsDistinctFromCoreExpectedObservationCount(
        long expectedCount,
        CompletenessStatus expectedCompleteness)
    {
        byte[] validTwo = BuildValidTwoObsStream();
        var store = new SqliteSessionStore(_workspaceRoot);
        await using var src = new WireObservationSource(
            new ChunkedMemoryStream(validTwo),
            new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ExpectedObservationCount = expectedCount });

        RecordingResult result = await RecordingCoordinator.RecordAsync(src, store, sessionId: $"b10-{expectedCount}");
        Assert.That(src.State, Is.EqualTo(WireSessionState.Completed));
        Assert.That(result.Completeness, Is.EqualTo(expectedCompleteness));
        if (expectedCompleteness == CompletenessStatus.Incomplete)
        {
            Assert.That(result.CompletenessReasons, Does.Contain("IncompleteCaptureScope"));
        }
    }

    [TestCase("empty-stream", 0, true)]
    [TestCase("obs-before-hello", 0, false)]
    [TestCase("status-before-hello", 0, false)]
    [TestCase("initial-transport-seq-mismatch", 0, true)]
    [TestCase("duplicate-hello", 0, false)]
    [TestCase("conflicting-hello", 0, false)]
    [TestCase("transport-seq-gap", 1, true)]
    [TestCase("duplicate-obs-seq", 1, true)]
    [TestCase("missing-obs-seq", 1, true)]
    [TestCase("backward-obs-seq", 2, true)]
    [TestCase("ticks-overflow-int64", 0, false)]
    [TestCase("backward-ticks", 0, false)]
    [TestCase("unexpected-boot-change", 1, true)]
    [TestCase("corrupted-crc-mid-stream", 1, true)]
    [TestCase("partial-final-frame", 1, true)]
    [TestCase("incorrect-terminal-emitted-count-over", 1, true)]
    [TestCase("incorrect-terminal-emitted-count-under", 1, true)]
    [TestCase("faulted-device-status", 1, true)]
    [TestCase("error-message", 1, true)]
    [TestCase("message-after-terminal", 1, false)]
    public async Task ProtocolAndSessionFailureCasePreservesPrefixAndRecordsAccurateSemantics(
        string caseName,
        int expectedCommittedObs,
        bool expectUnknownLoss)
    {
        byte[] data = BuildFailureCaseBytes(caseName);
        var store = new SqliteSessionStore(_workspaceRoot);

        await using var source = new WireObservationSource(new ChunkedMemoryStream(data, maxBytesPerRead: 7), WireTestOptions.Synthetic);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, sessionId: $"case-{caseName}");

        Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CompletenessReasons, Does.Contain("SourceFault"));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(expectedCommittedObs));
        Assert.That(result.HasUnknownLoss, Is.EqualTo(expectUnknownLoss));
    }

    [Test]
    public async Task CancellationBeforeEofMidStreamReadFailureDisposalFailureAndOptionGuardsAreHandledHonestly()
    {
        var store = new SqliteSessionStore(_workspaceRoot);
        byte[] valid = BuildValidTwoObsStream();

        // 1. Deterministic cancellation on read #2
        using (var cts = new CancellationTokenSource())
        {
            var cancelStream = new ChunkedMemoryStream(
                valid,
                maxBytesPerRead: 16,
                onReadCall: call =>
                {
                    if (call == 2)
                    {
                        cts.Cancel();
                    }
                });
            await using var source = new WireObservationSource(cancelStream, WireTestOptions.Synthetic);
            RecordingResult cancelled = await RecordingCoordinator.RecordAsync(
                source, store, sessionId: "cancel-mid", cancellationToken: cts.Token);

            Assert.That(cancelled.OperationalOutcome, Is.EqualTo(OperationalOutcome.Cancelled));
            Assert.That(cancelled.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(cancelled.CompletenessReasons, Does.Contain("CancelledBeforeEnd"));
            Assert.That(cancelled.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        }

        // 2. Cancellation arriving right on the EOF read call must NOT mark Completed
        using (var cts = new CancellationTokenSource())
        {
            var cancelAtEofStream = new ChunkedMemoryStream(
                valid,
                maxBytesPerRead: valid.Length,
                onReadCall: call =>
                {
                    if (call == 2)
                    {
                        cts.Cancel();
                    }
                });
            await using var source = new WireObservationSource(cancelAtEofStream, WireTestOptions.Synthetic);
            RecordingResult cancelledAtEof = await RecordingCoordinator.RecordAsync(
                source, store, sessionId: "cancel-eof", cancellationToken: cts.Token);

            Assert.That(cancelledAtEof.OperationalOutcome, Is.EqualTo(OperationalOutcome.Cancelled));
            Assert.That(cancelledAtEof.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(cancelledAtEof.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        }

        // 3. Mid-stream IOException preserves committed prefix and records UnknownTail
        byte[] helloPlusFirstObs = new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .ToArray();
        var failingReadStream = new ChunkedMemoryStream(
            valid,
            maxBytesPerRead: helloPlusFirstObs.Length,
            failAtOffset: helloPlusFirstObs.Length);
        await using (var source = new WireObservationSource(failingReadStream, WireTestOptions.Synthetic))
        {
            RecordingResult ioResult = await RecordingCoordinator.RecordAsync(source, store, sessionId: "io-fail");
            Assert.That(ioResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(ioResult.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(ioResult.CompletenessReasons, Does.Contain("SourceFault"));
            Assert.That(ioResult.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(ioResult.HasUnknownLoss, Is.True);
            Assert.That(ioResult.CommittedObservationCount, Is.EqualTo(1));
            Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        }

        // 4. Stream disposal failure propagates clearly on DisposeAsync
        var badDisposeStream = new ChunkedMemoryStream(valid, maxBytesPerRead: 4096, throwOnDispose: true);
        var disposeSource = new WireObservationSource(badDisposeStream, new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, LeaveStreamOpen = false });
        RecordingResult recordedBeforeDispose = await RecordingCoordinator.RecordAsync(disposeSource, store, sessionId: "dispose-fail");
        Assert.That(recordedBeforeDispose.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.ThrowsAsync<IOException>(async () => await disposeSource.DisposeAsync());

        // 5. Constructor / options guards, default Seed == null (B11), and post-disposal rejection
        Assert.That(WireTestOptions.Synthetic.Seed, Is.Null);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = new WireObservationSource(new MemoryStream(valid), new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ReadBufferBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = new WireObservationSource(new MemoryStream(valid), new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ReadBufferBytes = 100_000 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            _ = new WireObservationSource(new MemoryStream(valid), new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, ExpectedObservationCount = -1 }));

        var closedStream = new MemoryStream(valid);
        closedStream.Dispose();
        Assert.Throws<ArgumentException>(() => _ = new WireObservationSource(closedStream, WireTestOptions.Synthetic));

        var disposedSource = new WireObservationSource(new MemoryStream(valid), WireTestOptions.Synthetic);
        await disposedSource.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => _ = disposedSource.ReadAsync());
    }

    private static byte[] BuildFailureCaseBytes(string caseName) => caseName switch
    {
        "empty-stream" => [],
        "obs-before-hello" => new WireTestStreamBuilder()
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 1).ToArray(),
        "status-before-hello" => new WireTestStreamBuilder()
            .AddDeviceStatus(0, 0, 0, WireDeviceState.Running, transportSeq: 1).ToArray(),
        "initial-transport-seq-mismatch" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 2).ToArray(),
        "duplicate-hello" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1).AddHello(transportSeq: 2, deviceTicks: 200).ToArray(),
        "conflicting-hello" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1).AddHello(transportSeq: 2, deviceTicks: 200, tickFrequencyHz: 2_000_000).ToArray(),
        "transport-seq-gap" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 4, deviceTicks: 2000).ToArray(),
        "duplicate-obs-seq" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(1, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "missing-obs-seq" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(3, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "backward-obs-seq" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 4, deviceTicks: 3000).ToArray(),
        "ticks-overflow-int64" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: (ulong)long.MaxValue + 1UL).ToArray(),
        "backward-ticks" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 500)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 400).ToArray(),
        "unexpected-boot-change" => new WireTestStreamBuilder()
            .AddHello(bootId: 1, transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, bootId: 1, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, bootId: 2, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "corrupted-crc-mid-stream" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddCorruptedCrcFrame(transportSeq: 3, deviceTicks: 2000)
            .AddDeviceStatus(1, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 3000).ToArray(),
        "partial-final-frame" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(1, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 2000)
            .AddRawBytes([0x02, 0x01, 0x02, 0x03]).ToArray(),
        "incorrect-terminal-emitted-count-over" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "incorrect-terminal-emitted-count-under" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(0, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "faulted-device-status" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(1, 0, 1, WireDeviceState.Faulted, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "error-message" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddError(7, 42, transportSeq: 3, deviceTicks: 2000).ToArray(),
        "message-after-terminal" => new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddDeviceStatus(1, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 3, deviceTicks: 2000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 4, deviceTicks: 3000).ToArray(),
        _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown failure case.")
    };

    private static byte[] BuildValidTwoObsStream() =>
        new WireTestStreamBuilder()
            .AddHello(transportSeq: 1, deviceTicks: 100)
            .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 1000)
            .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 2000)
            .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 3000)
            .ToArray();
}
