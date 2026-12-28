using System.Reflection;
using System.Threading.Channels;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class UsbSyntheticAcquisitionWorkflowTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-usb-workflow-" + Guid.NewGuid().ToString("N"));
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
    public async Task RecorderStartsBeforeOneTriggerAndPersistentTerminalCaptureKeepsBorrowedTransportOpen()
    {
        string fixturePath = Path.Combine(FindRepositoryRoot(), "fixtures", "synthetic", "wire-v1", "esp32s3_capture_seed1.json");
        using JsonDocument fixture = JsonDocument.Parse(await File.ReadAllTextAsync(fixturePath));
        JsonElement expectedClock = fixture.RootElement.GetProperty("clock");
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(
            store.Started,
            Convert.FromHexString(fixture.RootElement.GetProperty("wire_hex").GetString()!),
            completeAfterWrite: false);
        int closeCount = 0;

        UsbCaptureWorkflowResult result = await UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-success",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: CancellationToken.None);

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, 2), Is.True);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.ReadStartedBeforeWrite, Is.True);
        Assert.That(stream.RecordingStartedBeforeWrite, Is.True);
        Assert.That(stream.WrittenBytes, Is.EqualTo(new byte[] { 0x4F, 0x56, 0x4C, 0x43, 0x01, 0x01, 0x6A, 0xFF, 0x37, 0x7D }));
        Assert.That(stream.IsDisposed, Is.False);
        Assert.That(closeCount, Is.Zero);

        AssembledEvidenceSession persisted = await innerStore.ReadCommittedSessionAsync("usb-workflow-success");
        Assert.That(persisted.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
        Assert.That(persisted.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
        Assert.That(persisted.Provenance.SourceId, Is.EqualTo(fixture.RootElement.GetProperty("source_id").GetString()));
        Assert.That(persisted.Provenance.SourceVersion, Is.EqualTo(fixture.RootElement.GetProperty("source_version").GetString()));
        Assert.That(persisted.Provenance.GeneratorId, Is.EqualTo(fixture.RootElement.GetProperty("generator_id").GetString()));
        Assert.That(persisted.Provenance.GeneratorVersion, Is.EqualTo(fixture.RootElement.GetProperty("generator_version").GetString()));
        Assert.That(persisted.Provenance.ScenarioId, Is.EqualTo(fixture.RootElement.GetProperty("scenario_id").GetString()));
        Assert.That(persisted.Provenance.ScenarioVersion, Is.EqualTo(fixture.RootElement.GetProperty("scenario_version").GetString()));
        Assert.That(persisted.Provenance.Seed, Is.EqualTo((ulong)fixture.RootElement.GetProperty("seed").GetInt64()));
        Assert.That(persisted.ClockSegments.Length, Is.EqualTo(1));
        Assert.That(persisted.ClockSegments[0].Segment.ClockKind, Is.EqualTo("device-monotonic"));
        Assert.That(persisted.ClockSegments[0].Segment.BootId, Is.EqualTo(expectedClock.GetProperty("boot_id_hex").GetString()));
        Assert.That(persisted.ClockSegments[0].Segment.TickFrequencyHz, Is.EqualTo(expectedClock.GetProperty("tick_frequency_hz").GetInt64()));
        Assert.That(persisted.ClockSegments[0].Segment.ResolutionTicks, Is.EqualTo(expectedClock.GetProperty("resolution_ticks").GetInt64()));
        AssembledRecord[] records = persisted.Records.Where(record => record.Kind == RecordKind.RawBytes).ToArray();
        JsonElement observations = fixture.RootElement.GetProperty("observations");
        Assert.That(records.Length, Is.EqualTo(observations.GetArrayLength()));
        for (int index = 0; index < records.Length; index++)
        {
            JsonElement expected = observations[index];
            Assert.That(records[index].SourceSequence, Is.EqualTo(expected.GetProperty("sequence").GetInt64()));
            Assert.That(records[index].Channel, Is.EqualTo($"wire/ch/{expected.GetProperty("channel_id").GetInt32()}"));
            Assert.That(records[index].Timestamp.Ticks, Is.EqualTo(expectedClock.GetProperty("observation_ticks")[index].GetInt64()));
            Assert.That(records[index].RawPayload!.FormatId, Is.EqualTo(fixture.RootElement.GetProperty("format_id").GetString()));
            Assert.That(Convert.ToHexString(records[index].RawPayload!.Bytes.AsSpan()).ToLowerInvariant(), Is.EqualTo(expected.GetProperty("raw_hex").GetString()));

            InterpretedRecord decoded = SyntheticDecoderRegistry.V1.Interpret(records[index]);
            Assert.That(decoded.SignalId, Is.EqualTo(expected.GetProperty("signal_id").GetString()));
            Assert.That(decoded.Unit, Is.EqualTo(expected.GetProperty("unit").GetString()));
            Assert.That(decoded.Validity, Is.EqualTo(SampleValidity.Valid));
            Assert.That(decoded.Value, Is.EqualTo(new FixedPointValue(
                expected.GetProperty("mantissa").GetInt64(),
                expected.GetProperty("scale_exponent").GetSByte())));
        }
    }

    [Test]
    public async Task RecorderStartupFailurePreventsTriggerAndClosesBorrowedTransport()
    {
        var stream = new ControlledDuplexStream(Task.CompletedTask, BuildCompletedCapture(), completeAfterWrite: false);
        int closeCount = 0;

        IOException exception = Assert.ThrowsAsync<IOException>(async () =>
            await UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                new FailingSessionStore(),
                "usb-workflow-start-failure",
                closeTransport: () => { closeCount++; stream.Dispose(); },
                cancellationToken: CancellationToken.None))!;

        Assert.That(exception.Message, Does.Contain("simulated recorder startup failure"));
        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task MissingTerminalCannotBeAcceptedAndClosesBorrowedTransport()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(store.Started, BuildCaptureWithoutTerminal(), completeAfterWrite: true);
        int closeCount = 0;

        UsbCaptureWorkflowResult result = await UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-missing-terminal",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: CancellationToken.None);

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, 2), Is.False);
        Assert.That(result.Recording.HasUnknownLoss, Is.True);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task StorageFailureCannotBeAcceptedAndClosesBorrowedTransport()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var failingStore = new FaultingSessionStore(innerStore, failOnBatchNumber: 1);
        var store = new RecordingStartedStore(failingStore);
        var stream = new ControlledDuplexStream(store.Started, BuildCompletedCapture(), completeAfterWrite: true);
        int closeCount = 0;

        UsbCaptureWorkflowResult result = await UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-storage-failure",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: CancellationToken.None);

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, 2), Is.False);
        Assert.That(result.Recording.FailureDetail, Is.Not.Null);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationDuringPendingReadClosesTransportAndRemainsCancelled()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(store.Started, response: null, completeAfterWrite: false);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;
        Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-cancelled",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: cancellation.Token);

        await stream.WriteCompleted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await acquisition);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TriggerWriteFailureClosesTransportAndPreservesPrimaryException()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(store.Started, response: null, completeAfterWrite: false, failWrite: true);
        int closeCount = 0;

        IOException exception = Assert.ThrowsAsync<IOException>(async () =>
            await UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                store,
                "usb-workflow-trigger-failure",
                closeTransport: () => { closeCount++; stream.Dispose(); },
                cancellationToken: CancellationToken.None))!;

        Assert.That(exception.Message, Does.Contain("simulated trigger write failure"));
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task TriggerWriteAndTransportCloseFailuresPreserveBothExceptions()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(store.Started, response: null, completeAfterWrite: false, failWrite: true);
        int closeCount = 0;

        AggregateException exception = Assert.ThrowsAsync<AggregateException>(async () =>
            await UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                store,
                "usb-workflow-trigger-and-close-failure",
                closeTransport: () =>
                {
                    closeCount++;
                    stream.Dispose();
                    throw new UnauthorizedAccessException("simulated transport close failure");
                },
                cancellationToken: CancellationToken.None))!;

        Assert.That(exception.InnerExceptions, Has.Count.EqualTo(2));
        Assert.That(exception.InnerExceptions[0], Is.TypeOf<IOException>());
        Assert.That(exception.InnerExceptions[0].Message, Does.Contain("simulated trigger write failure"));
        Assert.That(exception.InnerExceptions[1].InnerException, Is.TypeOf<UnauthorizedAccessException>());
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ImmediateReadFaultDoesNotSignalReadinessOrSendTrigger()
    {
        var store = new SqliteSessionStore(_workspace);
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false, failReadImmediately: true);
        int closeCount = 0;

        UsbCaptureWorkflowResult result = await UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-immediate-read-fault",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: CancellationToken.None);

        Assert.That(result.TriggerSent, Is.False);
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, 2), Is.False);
        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task RecorderCompletingAtReadinessPreventsTriggerAndClosesTransport()
    {
        var store = new SqliteSessionStore(_workspace);
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false, immediateEofOnRead: true);
        int closeCount = 0;

        UsbCaptureWorkflowResult result = await UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-immediate-eof",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: CancellationToken.None);

        Assert.That(result.TriggerSent, Is.False);
        Assert.That(AcquisitionRecordingAcceptance.IsSuccessful(result.Recording, 2), Is.False);
        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public void CancellationImmediatelyAfterReadinessPreventsTriggerAndClosesTransport()
    {
        var store = new SqliteSessionStore(_workspace);
        using var cancellation = new CancellationTokenSource();
        var stream = new ControlledDuplexStream(
            Task.CompletedTask,
            response: null,
            completeAfterWrite: false,
            onFirstReadStart: cancellation.Cancel);
        int closeCount = 0;

        Assert.CatchAsync<OperationCanceledException>(async () =>
            await UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                store,
                "usb-workflow-cancel-at-readiness",
                closeTransport: () => { closeCount++; stream.Dispose(); },
                cancellationToken: cancellation.Token));

        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationWhileCreateSessionIsPendingCancelsPromptlyWithoutSendingTrigger()
    {
        var store = new PendingCreateSessionStore(honorCancellation: true);
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;

        Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-cancel-create-session",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: cancellation.Token);

        await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await acquisition);
        Assert.That(stream.ReadStarted.Task.IsCompleted, Is.False);
        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationWhileMarkRecordingIsPendingCancelsPromptlyWithoutSendingTrigger()
    {
        var store = new PendingMarkRecordingStore(new SqliteSessionStore(_workspace));
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;

        Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-cancel-mark-recording",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: cancellation.Token);

        await store.MarkEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await acquisition);
        Assert.That(stream.ReadStarted.Task.IsCompleted, Is.False);
        Assert.That(stream.WriteCount, Is.Zero);
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationWhileTriggerWriteIsPendingClosesTransportAndCancels()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var writeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = new ControlledDuplexStream(
            store.Started,
            response: null,
            completeAfterWrite: false,
            writeGate: writeGate.Task);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;

        Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-cancel-trigger-write",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: cancellation.Token);

        await stream.WriteStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await acquisition);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CancellationWhileTerminalCompletionIsPendingClosesTransportAndLeavesIncomplete()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new RecordingStartedStore(innerStore);
        var stream = new ControlledDuplexStream(store.Started, BuildCaptureWithoutTerminal(), completeAfterWrite: false);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;

        Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
            stream,
            store,
            "usb-workflow-cancel-pending-terminal",
            closeTransport: () => { closeCount++; stream.Dispose(); },
            cancellationToken: cancellation.Token);

        await stream.WriteCompleted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await acquisition);
        Assert.That(stream.WriteCount, Is.EqualTo(1));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
        SessionInspectionSnapshot snapshot = await innerStore.InspectAsync("usb-workflow-cancel-pending-terminal");
        Assert.That(snapshot.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
    }

    [Test]
    public void CancellationCallbackFailureStillClosesTransportAndPreservesExceptions()
    {
        var innerStore = new SqliteSessionStore(_workspace);
        var store = new CallbackRegisteringStore(
            innerStore,
            () => throw new InvalidOperationException("simulated cancellation callback failure"));
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false, failWrite: true);
        int closeCount = 0;

        AggregateException exception = Assert.ThrowsAsync<AggregateException>(async () =>
            await UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                store,
                "usb-workflow-cancel-callback-failure",
                closeTransport: () => { closeCount++; stream.Dispose(); },
                cancellationToken: CancellationToken.None))!;

        Assert.That(exception.InnerExceptions, Has.Count.EqualTo(2));
        Assert.That(exception.InnerExceptions[0], Is.TypeOf<IOException>());
        Assert.That(exception.InnerExceptions[1].Message, Does.Contain("Cancelling the acquisition operation failed."));
        Assert.That(stream.IsDisposed, Is.True);
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    [NonParallelizable] // listens for unobserved exceptions of the whole process
    public async Task DelayedRecordingTerminationExceedingCleanupDeadlinePreservesPrimaryAndObservesLateFault()
    {
        var store = new PendingCreateSessionStore(honorCancellation: false);
        var stream = new ControlledDuplexStream(Task.CompletedTask, response: null, completeAfterWrite: false);
        using var cancellation = new CancellationTokenSource();
        int closeCount = 0;
        var unobservedExceptions = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> unobservedHandler = (_, args) =>
        {
            lock (unobservedExceptions)
            {
                unobservedExceptions.Add(args.Exception);
            }
            args.SetObserved();
        };

        // Let what earlier tests left behind be finalized before listening, so only this test's faults count.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        TaskScheduler.UnobservedTaskException += unobservedHandler;
        try
        {
            Task<UsbCaptureWorkflowResult> acquisition = UsbSyntheticAcquisitionWorkflow.RunAsync(
                stream,
                store,
                "usb-workflow-delayed-recording-fault",
                closeTransport: () => { closeCount++; stream.Dispose(); },
                cancellationToken: cancellation.Token,
                cleanupDeadline: TimeSpan.FromMilliseconds(150));

            await store.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancellation.Cancel();

            AggregateException exception = Assert.ThrowsAsync<AggregateException>(async () => await acquisition)!;
            Assert.That(exception.InnerExceptions, Has.Count.EqualTo(2));
            Assert.That(exception.InnerExceptions[0], Is.InstanceOf<OperationCanceledException>());
            Assert.That(exception.InnerExceptions[1].Message, Does.Contain("cleanup deadline"));
            Assert.That(stream.IsDisposed, Is.True);
            Assert.That(closeCount, Is.EqualTo(1));

            store.ReleaseFault(new IOException("late background store fault"));
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= unobservedHandler;
        }

        Assert.That(unobservedExceptions, Is.Empty);
    }

    [Test]
    public void IdempotentTransportCloserInvokesCloseAtMostOnceAndPreservesFirstFailure()
    {
        int calls = 0;
        var closer = new IdempotentTransportCloser(() =>
        {
            calls++;
            throw new UnauthorizedAccessException("simulated port close error");
        });

        Assert.DoesNotThrow(closer.CloseSuppressingExceptions);
        Assert.That(calls, Is.EqualTo(1));
        Assert.That(closer.RecordedException, Is.TypeOf<UnauthorizedAccessException>());

        UnauthorizedAccessException rethrown = Assert.Throws<UnauthorizedAccessException>(closer.Close)!;
        Assert.That(rethrown.Message, Is.EqualTo("simulated port close error"));
        Assert.That(calls, Is.EqualTo(1));
        closer.CloseSuppressingExceptions();
        Assert.That(calls, Is.EqualTo(1));
    }

    private static byte[] BuildCompletedCapture() => new WireTestStreamBuilder()
        .AddHello(bootId: 0x0102030405060708UL, transportSeq: 1, deviceTicks: 100)
        .AddObservation(1, 1, [0x01, 0x00, 0x31, 0x0B, 0, 0, 0, 0], transportSeq: 2, deviceTicks: 200)
        .AddObservation(2, 2, [0x02, 0x00, 0xC3, 0x04, 0, 0, 0, 0], transportSeq: 3, deviceTicks: 300)
        .AddDeviceStatus(2, 0, 1, WireDeviceState.TerminalComplete, transportSeq: 4, deviceTicks: 400)
        .ToArray();

    private static byte[] BuildCaptureWithoutTerminal() => new WireTestStreamBuilder()
        .AddHello(bootId: 0x0102030405060708UL, transportSeq: 1, deviceTicks: 100)
        .AddObservation(1, 1, [0x01, 0x00, 0x31, 0x0B, 0, 0, 0, 0], transportSeq: 2, deviceTicks: 200)
        .AddObservation(2, 2, [0x02, 0x00, 0xC3, 0x04, 0, 0, 0, 0], transportSeq: 3, deviceTicks: 300)
        .ToArray();

    private static string FindRepositoryRoot()
    {
        AssemblyMetadataAttribute? metadata = typeof(UsbSyntheticAcquisitionWorkflowTests).Assembly
            .GetCustomAttributes(typeof(AssemblyMetadataAttribute), inherit: false)
            .Cast<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "OpenVehicleLab.RepositoryRoot");
        return Path.GetFullPath(metadata?.Value ?? throw new InvalidOperationException("Missing repository root metadata."));
    }

    private sealed class RecordingStartedStore(ISessionStore inner) : ISessionStore
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Started => _started.Task;

        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            ISessionWriter writer = await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
            _started.TrySetResult();
            return writer;
        }
    }

    private sealed class FailingSessionStore : ISessionStore
    {
        public ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromException<ISessionWriter>(new IOException("simulated recorder startup failure"));
    }

    private sealed class PendingCreateSessionStore(bool honorCancellation) : ISessionStore
    {
        private readonly TaskCompletionSource<ISessionWriter> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            return honorCancellation
                ? await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false)
                : await _release.Task.ConfigureAwait(false);
        }

        public void ReleaseFault(Exception exception) => _release.TrySetException(exception);
    }

    private sealed class PendingMarkRecordingStore(ISessionStore inner) : ISessionStore
    {
        private readonly TaskCompletionSource _releaseMark = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource MarkEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            ISessionWriter writer = await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
            return new PendingMarkRecordingWriter(writer, MarkEntered, _releaseMark);
        }

        private sealed class PendingMarkRecordingWriter(
            ISessionWriter inner,
            TaskCompletionSource entered,
            TaskCompletionSource release) : ISessionWriter
        {
            public string SessionId => inner.SessionId;
            public long CommittedCursor => inner.CommittedCursor;
            public async ValueTask MarkRecordingAsync(CancellationToken cancellationToken)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            public ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken) =>
                inner.AppendBatchAsync(batch, cancellationToken);
            public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken) =>
                inner.FinalizeAsync(finalization, cancellationToken);
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    private sealed class CallbackRegisteringStore(ISessionStore inner, Action onCancel) : ISessionStore
    {
        private CancellationTokenRegistration _registration;

        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            _registration = cancellationToken.Register(onCancel);
            return await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ControlledDuplexStream : Stream
    {
        private readonly Task _recordingStarted;
        private readonly byte[]? _response;
        private readonly bool _completeAfterWrite;
        private readonly bool _failWrite;
        private readonly bool _failReadImmediately;
        private readonly bool _immediateEofOnRead;
        private readonly Action? _onFirstReadStart;
        private readonly Task? _writeGate;
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
        private byte[]? _currentChunk;
        private int _chunkOffset;
        private int _writeCount;
        private int _readInvoked;
        private byte[]? _writtenBytes;
        private int _disposed;

        public ControlledDuplexStream(
            Task recordingStarted,
            byte[]? response,
            bool completeAfterWrite,
            bool failWrite = false,
            bool failReadImmediately = false,
            bool immediateEofOnRead = false,
            Action? onFirstReadStart = null,
            Task? writeGate = null)
        {
            _recordingStarted = recordingStarted;
            _response = response;
            _completeAfterWrite = completeAfterWrite;
            _failWrite = failWrite;
            _failReadImmediately = failReadImmediately;
            _immediateEofOnRead = immediateEofOnRead;
            _onFirstReadStart = onFirstReadStart;
            _writeGate = writeGate;
        }

        public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WriteCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WriteCount => Volatile.Read(ref _writeCount);
        public byte[] WrittenBytes => Volatile.Read(ref _writtenBytes) ?? [];
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public bool ReadStartedBeforeWrite { get; private set; }
        public bool RecordingStartedBeforeWrite { get; private set; }

        public override bool CanRead => !IsDisposed;
        public override bool CanSeek => false;
        public override bool CanWrite => !IsDisposed;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_failReadImmediately)
            {
                return ValueTask.FromException<int>(new IOException("simulated immediate read failure"));
            }

            if (Interlocked.Exchange(ref _readInvoked, 1) == 0)
            {
                _onFirstReadStart?.Invoke();
            }

            ReadStarted.TrySetResult();
            if (_immediateEofOnRead)
            {
                return ValueTask.FromResult(0);
            }

            return ReadBufferedAsync(buffer, cancellationToken);
        }

        private async ValueTask<int> ReadBufferedAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (_currentChunk is null || _chunkOffset == _currentChunk.Length)
            {
                _chunkOffset = 0;
                _currentChunk = null;
                try
                {
                    _currentChunk = await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelClosedException)
                {
                    return 0;
                }
            }

            int copied = Math.Min(buffer.Length, _currentChunk.Length - _chunkOffset);
            _currentChunk.AsMemory(_chunkOffset, copied).CopyTo(buffer);
            _chunkOffset += copied;
            return copied;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _writeCount);
            ReadStartedBeforeWrite = ReadStarted.Task.IsCompleted;
            RecordingStartedBeforeWrite = _recordingStarted.IsCompletedSuccessfully;
            Volatile.Write(ref _writtenBytes, buffer.ToArray());
            WriteStarted.TrySetResult();
            if (_writeGate is not null)
            {
                await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            WriteCompleted.TrySetResult();
            if (_failWrite)
            {
                throw new IOException("simulated trigger write failure");
            }

            if (_response is not null)
            {
                _incoming.Writer.TryWrite(_response);
            }

            if (_completeAfterWrite)
            {
                _incoming.Writer.TryComplete();
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _incoming.Writer.TryComplete();
            }

            base.Dispose(disposing);
        }
    }
}
