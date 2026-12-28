using System.IO;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>SB07 view-model checks over a real temporary SQLite workspace. WPF rendering is not exercised here.</summary>
[TestFixture]
public sealed class CanFrameViewModelTests
{
    private string _root = string.Empty;
    private string _sessionId = string.Empty;

    [SetUp]
    public async Task RecordSyntheticSession()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ovl-sb07-vm-{Guid.NewGuid():N}");
        _sessionId = await DesktopSessionService.RecordSyntheticCanSessionAsync(_root);
    }

    [TearDown]
    public void RemoveWorkspace()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Test]
    public async Task LoadShowsDistinctRowsWithBytesFlagsCountRateAndQuality()
    {
        using var model = new CanFrameViewModel();
        Assert.That(await model.LoadAsync(_root, _sessionId), Is.True);

        CanFrameDisplayRow standard = model.Page.First(r => r.Id == "0x100" && r.Bytes == "FE FF");
        CanFrameDisplayRow extended = model.Page.First(r => r.Id == "0x00000100");
        Assert.That(standard.Flags, Is.EqualTo("STD"));
        Assert.That(extended.Flags, Is.EqualTo("EXT"));
        Assert.That(extended.Bytes, Is.EqualTo("03 41 0C 7F"));
        Assert.That(standard.Dlc, Is.EqualTo("2"));
        Assert.That(standard.Count, Is.EqualTo("3"));
        Assert.That(standard.Rate, Is.EqualTo("100 Hz"));
        Assert.That(standard.Quality, Is.EqualTo("Valid"));

        CanFrameDisplayRow rtr = model.Page.Single(r => r.Flags == "STD RTR");
        Assert.That(rtr.Dlc, Is.EqualTo("8"));
        Assert.That(rtr.Bytes, Is.Empty);

        CanFrameDisplayRow zeroDlc = model.Page.First(r => r.Id == "0x300");
        Assert.That(zeroDlc.Dlc, Is.EqualTo("0"));
        Assert.That(zeroDlc.Bytes, Is.Empty);
        Assert.That(zeroDlc.Rate, Does.StartWith("unknown"));

        Assert.That(model.Page.Any(r => r.Quality.StartsWith("Unsupported format", StringComparison.Ordinal)), Is.True);
        Assert.That(model.Page.Any(r => r.Quality.StartsWith("Invalid envelope", StringComparison.Ordinal)), Is.True);
        Assert.That(CanFrameViewModel.PhysicalModeLocked, Is.True);
    }

    [Test]
    public async Task EvidenceRecordIsSkippedAndTheNextFrameLinksToItsRealAppendIndex()
    {
        using var model = new CanFrameViewModel();
        await model.LoadAsync(_root, _sessionId);
        CanFrameProjection projection = await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId);
        long evidenceIndex = projection.Summary.EvidenceRecordAppendIndices.Single();
        CanFrameRow after = projection.Rows.First(r => r.AppendIndex > evidenceIndex);

        Assert.That(model.Page.Any(r => r.AppendIndex == evidenceIndex), Is.False);
        Assert.That(model.GoToAppendIndex(after.AppendIndex), Is.True);
        CanFrameDisplayRow shown = model.Page.Single(r => r.AppendIndex == after.AppendIndex);
        Assert.That(shown.Bytes, Is.EqualTo("00 00"));
        Assert.That(shown.AppendIndex, Is.EqualTo(evidenceIndex + 1), "append index is the real position, not a renumbered row");
        Assert.That(model.GoToAppendIndex(evidenceIndex), Is.False, "the evidence record is not a frame row");
        Assert.That(model.GoToAppendIndex(long.MaxValue), Is.False);
    }

    [Test]
    public async Task ObsoleteLoadIsDiscardedAndItsTokenIsCancelled()
    {
        var firstGate = new TaskCompletionSource<CanFrameProjection>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstToken = default;
        int calls = 0;
        using var firstEntered = new ManualResetEventSlim();
        CanFrameProjection real = await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId);
        using var model = new CanFrameViewModel((_, _, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstToken = ct;
                firstEntered.Set();
                return firstGate.Task;
            }

            return Task.FromResult(real);
        });

        Task<bool> first = model.LoadAsync(_root, "first-session");
        Assert.That(firstEntered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the opener now runs on a worker thread");
        Task<bool> second = model.LoadAsync(_root, _sessionId);
        Assert.That(await second, Is.True);
        Assert.That(firstToken.IsCancellationRequested, Is.True);

        firstGate.SetResult(real);
        Assert.That(await first, Is.False);
        Assert.That(model.LoadedSessionId, Is.EqualTo(_sessionId));
    }

    [Test]
    public async Task FailedLoadKeepsPreviouslyCommittedData()
    {
        CanFrameProjection real = await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId);
        bool fail = false;
        using var model = new CanFrameViewModel((_, _, _) =>
            fail ? Task.FromException<CanFrameProjection>(new IOException("simulated read failure")) : Task.FromResult(real));

        Assert.That(await model.LoadAsync(_root, _sessionId), Is.True);
        int rows = model.Page.Count;
        fail = true;

        Assert.That(await model.LoadAsync(_root, _sessionId), Is.False);
        Assert.That(model.Page, Has.Count.EqualTo(rows));
        Assert.That(model.Status, Does.Contain("simulated read failure"));
    }

    [Test]
    public async Task DisposeCancelsPendingLoadAndRejectsNewOnes()
    {
        var gate = new TaskCompletionSource<CanFrameProjection>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        using var entered = new ManualResetEventSlim();
        var model = new CanFrameViewModel((_, _, ct) =>
        {
            token = ct;
            entered.Set();
            return gate.Task;
        });

        Task<bool> pending = model.LoadAsync(_root, _sessionId);
        Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True, "the opener now runs on a worker thread");
        model.Dispose();
        Assert.That(token.IsCancellationRequested, Is.True);
        gate.SetResult(await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId));
        Assert.That(await pending, Is.False);
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await model.LoadAsync(_root, _sessionId));
    }

    [Test]
    public async Task ObdReplayOfTheSameSessionIsUnchangedByRawCanProjection()
    {
        LoadedDiagnosticSession before = await DesktopSessionService.OpenSessionReadOnlyAsync(_root, _sessionId, null, null);
        await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId);
        LoadedDiagnosticSession after = await DesktopSessionService.OpenSessionReadOnlyAsync(_root, _sessionId, null, null);

        Assert.That(after.Report.ObservedRawResponses, Is.Empty);
        Assert.That(after.Report.EvidenceDigest, Is.EqualTo(before.Report.EvidenceDigest));
        Assert.That(after.Report.EvidenceDigest, Is.EqualTo((await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId)).Summary.EvidenceDigest));
    }

    [Test]
    public async Task BenchSequenceColumnAndDetailAreShownOnlyForMatchingEightByteSyntheticFrames()
    {
        using var sb07Model = new CanFrameViewModel();
        Assert.That(await sb07Model.LoadAsync(_root, _sessionId), Is.True);
        Assert.That(sb07Model.Page.All(r => r.Sequence == "-"), Is.True);

        CanFrameRow sb07Standard = (await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId)).Rows.First(r => r.Key is { IsExtended: false, CanId: 0x100u });
        Assert.That(sb07Model.SelectAppendIndex(sb07Standard.AppendIndex), Is.True);
        Assert.That(sb07Model.DetailSequence, Is.Null);

        var store = new SqliteSessionStore(_root);
        await using var benchSource = new SyntheticBenchSequenceSource();
        RecordingResult recorded = await RecordingCoordinator.RecordAsync(benchSource, store, RecordingOptions.Default, "bench-vm-01");
        Assert.That(recorded.FinalizationConfirmed, Is.True, recorded.FailureDetail);

        using var benchModel = new CanFrameViewModel();
        Assert.That(await benchModel.LoadAsync(_root, "bench-vm-01"), Is.True);

        Assert.That(benchModel.SummaryText, Does.Contain("4 seq (1 discontinuities)"));
        Assert.That(benchModel.Page[0].Sequence, Is.EqualTo("65534 count (ovl.bench.seq.v1)"));
        Assert.That(benchModel.Page[1].Sequence, Is.EqualTo("65535 count (ovl.bench.seq.v1)"));
        Assert.That(benchModel.Page[2].Sequence, Is.EqualTo("-")); // extended 0x100
        Assert.That(benchModel.Page[3].Sequence, Is.EqualTo("0 count (ovl.bench.seq.v1)"));
        Assert.That(benchModel.Page[4].Sequence, Is.EqualTo("2 count (discontinuity; ovl.bench.seq.v1)"));

        Assert.That(benchModel.SelectAppendIndex(benchModel.Page[4].AppendIndex), Is.True);
        Assert.That(benchModel.DetailSequence, Does.Contain("2 count (mod 65536)"));
        Assert.That(benchModel.DetailSequence, Does.Contain("ovl.bench.seq.v1"));
        Assert.That(benchModel.DetailSequence, Does.Contain($"source append {benchModel.Page[4].AppendIndex}"));
        Assert.That(benchModel.DetailSequence, Does.Contain("discontinuity").IgnoreCase);
    }

    private sealed class SyntheticBenchSequenceSource : IObservationSource
    {
        private readonly SingleUseSourceGuard _guard = new();

        public SourceDescriptor Descriptor { get; } = new(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "ovl.simulation.bench-seq",
                "1.0.0",
                generatorId: "ovl.simulation.bench-seq",
                generatorVersion: "1.0.0",
                scenarioId: "bench-vm",
                scenarioVersion: "1.0",
                scenarioContentHash: null,
                seed: 9UL),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: 5);

        public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
        {
            _guard.ThrowIfDisposed();
            return ReadCoreAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            _guard.MarkDisposed();
            return ValueTask.CompletedTask;
        }

        private async IAsyncEnumerable<SourceEvent> ReadCoreAsync([EnumeratorCancellation] CancellationToken ct)
        {
            _guard.AcquireForEnumeration();
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.simulation.bench-seq", "device-monotonic", 1_000_000, bootId: "boot-9", resolutionTicks: 1));

            static OwnedBytes Bench(byte b0, byte b1) =>
                new CanRawEnvelopeV1(1, 0x100u, false, false, false, 8, [b0, b1, 0x0B, 0x31, 0x11, 0x22, 0x33, 0x44]).Encode();

            (long Ticks, OwnedBytes Payload)[] frames =
            [
                (0, Bench(0xFE, 0xFF)),
                (10_000, Bench(0xFF, 0xFF)),
                (15_000, new CanRawEnvelopeV1(1, 0x100u, true, false, false, 8, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]).Encode()),
                (20_000, Bench(0x00, 0x00)),
                (30_000, Bench(0x02, 0x00)),
            ];

            long seq = 0;
            foreach ((long ticks, OwnedBytes payload) in frames)
            {
                ct.ThrowIfCancellationRequested();
                seq++;
                yield return new RawObservationEvent(new ClockTimestamp(1, ticks), payload, "can/synthetic/bus1", seq);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }
}
