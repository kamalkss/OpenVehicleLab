using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class PersistentCaptureCompletionTests
{
    [Test]
    public async Task TerminalFrameCompletesLogicalCaptureWithoutReadingForPhysicalEof()
    {
        byte[] bytes = BuildCompletedCapture();
        var stream = new OneReadThenFailStream(bytes);
        var options = new WireSessionOptions
        {
            ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator,
            CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage,
            ReadBufferBytes = bytes.Length,
        };

        await using var source = new WireObservationSource(stream, options);
        var events = new List<SourceEvent>();
        await foreach (SourceEvent item in source.ReadAsync())
        {
            events.Add(item);
        }

        Assert.That(events.Count(item => item is RawObservationEvent), Is.EqualTo(2));
        Assert.That(source.State, Is.EqualTo(WireSessionState.Completed));
        Assert.That(stream.ReadCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TerminalFrameRejectsBytesAlreadyBufferedAfterCaptureBoundary()
    {
        byte[] completed = BuildCompletedCapture();
        byte[] withTrailingByte = [.. completed, 0x7f];
        var options = new WireSessionOptions
        {
            ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator,
            CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage,
            ReadBufferBytes = withTrailingByte.Length,
        };

        await using var source = new WireObservationSource(new MemoryStream(withTrailingByte), options);

        SourceAcquisitionException exception = Assert.ThrowsAsync<SourceAcquisitionException>(async () =>
        {
            await foreach (SourceEvent _ in source.ReadAsync())
            {
            }
        })!;
        Assert.That(exception.HasUnknownTail, Is.True);
        Assert.That(exception.Message, Does.Contain("trailing data is not discarded"));
        Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
    }

    [Test]
    public async Task DisposingPendingPersistentReadForCancellationUnblocksAndRemainsCancelled()
    {
        var stream = new CloseUnblocksPendingReadStream();
        using var cancellation = new CancellationTokenSource();
        var source = new WireObservationSource(stream, new WireSessionOptions { ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared, AcquisitionMethod = AcquisitionMethod.Generator, LeaveStreamOpen = true });
        using CancellationTokenRegistration closeOnCancellation = cancellation.Token.Register(stream.Dispose);
        await using var enumerator = source.ReadAsync(cancellation.Token).GetAsyncEnumerator();

        Task<bool> pendingRead = enumerator.MoveNextAsync().AsTask();
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () => await pendingRead);
        Assert.That(source.State, Is.EqualTo(WireSessionState.Faulted));
        await source.DisposeAsync();
    }

    [Test]
    public async Task DeviceDisconnectObjectDisposedIsReportedAsUnknownTransportTail()
    {
        var source = new WireObservationSource(new DisconnectedReadStream(), WireTestOptions.Synthetic);
        SourceAcquisitionException exception = Assert.ThrowsAsync<SourceAcquisitionException>(async () =>
        {
            await foreach (SourceEvent _ in source.ReadAsync())
            {
            }
        })!;

        Assert.That(exception.FailureKind, Is.EqualTo(SourceFailureKind.TransportInterruption));
        Assert.That(exception.HasUnknownTail, Is.True);
        Assert.That(exception.HasUnknownLoss, Is.True);
    }

    [Test]
    public async Task LiveSyntheticWireSessionPersistsAndReopensRawEvidenceWithProvenance()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ovl-usb-pipeline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            const string sessionId = "usb-pipeline-test";
            var store = new SqliteSessionStore(workspace);
            var options = new WireSessionOptions
            {
                ExpectedOrigin = EvidenceOrigin.Synthetic, ProvenanceVerification = ProvenanceVerification.SyntheticDeclared,
                CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage,
                AcquisitionMethod = AcquisitionMethod.LiveAdapter,
                ExpectedObservationCount = 2,
                SourceId = "ovl.adapter.wire.usb-serial",
                GeneratorId = "ovl.firmware.synthetic-producer",
                ScenarioId = "usb-synthetic-two-observation-capture",
            };
            await using var source = new WireObservationSource(new MemoryStream(BuildCompletedCapture()), options);

            RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, sessionId: sessionId);
            Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(result.CommittedObservationCount, Is.EqualTo(2));

            SessionInspectionSnapshot inspection = await store.InspectAsync(sessionId);
            Assert.That(inspection.ObservationCount, Is.EqualTo(2));
            Assert.That(inspection.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
            Assert.That(inspection.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
            Assert.That(inspection.Provenance.SourceId, Is.EqualTo("ovl.adapter.wire.usb-serial"));
            Assert.That(inspection.Provenance.GeneratorId, Is.EqualTo("ovl.firmware.synthetic-producer"));

            AssembledEvidenceSession reopened = await store.ReadCommittedSessionAsync(sessionId);
            AssembledRecord[] observations = reopened.Records
                .Where(record => record.Kind == OpenVehicleLab.Core.Assembly.RecordKind.RawBytes)
                .ToArray();
            Assert.That(observations.Length, Is.EqualTo(2));
            Assert.That(observations.Select(record => record.SourceSequence), Is.EqualTo(new ulong[] { 1, 2 }));
            Assert.That(observations.Select(record => record.Timestamp.Ticks), Is.EqualTo(new long[] { 200, 300 }));
            Assert.That(observations[0].RawPayload!.Bytes, Is.EqualTo(WireTestStreamBuilder.SampleRpmRaw));
            Assert.That(observations[1].RawPayload!.Bytes, Is.EqualTo(WireTestStreamBuilder.SampleCoolantRaw));

            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId);
            ReplaySummary replay = await ReplayEngine.ReplayAsync(reader, SyntheticDecoderRegistry.V1);
            Assert.That(replay.ObservationCount, Is.EqualTo(2));
            Assert.That(replay.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
            Assert.That(replay.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
            Assert.That(replay.InterpretedRecordCount, Is.EqualTo(2));
            Assert.That(replay.FailedInterpretationCount, Is.Zero);
            Assert.That(replay.EvidenceDigest, Does.StartWith("ovl-evid-1:sha256:"));
        }
        finally
        {
            Directory.Delete(workspace, recursive: true);
        }
    }

    private static byte[] BuildCompletedCapture() => new WireTestStreamBuilder()
        .AddHello(transportSeq: 1, deviceTicks: 100)
        .AddObservation(1, 1, WireTestStreamBuilder.SampleRpmRaw, transportSeq: 2, deviceTicks: 200)
        .AddObservation(2, 2, WireTestStreamBuilder.SampleCoolantRaw, transportSeq: 3, deviceTicks: 300)
        .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 400)
        .ToArray();

    private sealed class OneReadThenFailStream : MemoryStream
    {
        public OneReadThenFailStream(byte[] bytes)
            : base(bytes, writable: false)
        {
        }

        public int ReadCallCount { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCallCount++;
            if (ReadCallCount > 1)
            {
                throw new IOException("The persistent transport was read after the logical terminal frame.");
            }

            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class CloseUnblocksPendingReadStream : Stream
    {
        private readonly TaskCompletionSource<int> _pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            return new ValueTask<int>(_pending.Task);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            _pending.TrySetException(new ObjectDisposedException(nameof(CloseUnblocksPendingReadStream)));
            base.Dispose(disposing);
        }
    }

    private sealed class DisconnectedReadStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new ObjectDisposedException(nameof(DisconnectedReadStream)));
    }
}
