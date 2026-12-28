using System.Threading.Channels;
using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Integrity;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class PassiveCanWireSessionTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-can-wire-" + Guid.NewGuid().ToString("N"));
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
    public async Task PassiveCanStreamPersistsPhysicalOriginCanRawEnvelopesToSqlite()
    {
        byte[] wire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x7DF, CanFrameOptions.None, 8, [0x02, 0x01, 0x0C, 0, 0, 0, 0, 0]), 2, 2000),
            (new CanFrameObservationMessage(2, 1, 0x18DAF110, CanFrameOptions.ExtendedId, 4, [0x03, 0x41, 0x0C, 0x1A]), 3, 3500),
            (new ClockHeartbeatMessage(2, 0, 0, 0, 0, 2), 4, 1_000_100),
            (new DeviceStatusMessage(2, 0, 2, WireDeviceState.TerminalComplete), 5, 1_000_200));

        await using var source = new WireObservationSource(new MemoryStream(wire, writable: false), new WireSessionOptions
        {
            MaxProtocolMinor = WireConstants.ProtocolMinorV11,
            ExpectedOrigin = EvidenceOrigin.Physical,
            ProvenanceVerification = ProvenanceVerification.Unverified,
            AcquisitionMethod = AcquisitionMethod.LiveAdapter,
            SourceId = "ovl.adapter.wire.can-test",
        });

        var store = new SqliteSessionStore(_workspace);
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "passive-can-ok",
            CancellationToken.None);

        Assert.That(result.FinalizationConfirmed, Is.True);
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(2));

        AssembledEvidenceSession session = await store.ReadCommittedSessionAsync("passive-can-ok");
        Assert.That(session.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
        Assert.That(session.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
        Assert.That(session.Records.Length, Is.EqualTo(2));
        Assert.That(session.Records[0].Channel, Is.EqualTo("can/bus/1/std/7DF"));
        Assert.That(session.Records[1].Channel, Is.EqualTo("can/bus/1/ext/18DAF110"));

        CanRawEnvelopeV1 env1 = CanRawEnvelopeV1.Decode(session.Records[0].RawPayload!);
        Assert.That(env1.CanId, Is.EqualTo(0x7DFU));
        Assert.That(env1.IsExtended, Is.False);
        Assert.That(env1.Data.ToArray(), Is.EqualTo(new byte[] { 0x02, 0x01, 0x0C, 0, 0, 0, 0, 0 }));

        CanRawEnvelopeV1 env2 = CanRawEnvelopeV1.Decode(session.Records[1].RawPayload!);
        Assert.That(env2.CanId, Is.EqualTo(0x18DAF110U));
        Assert.That(env2.IsExtended, Is.True);
        Assert.That(env2.Data.ToArray(), Is.EqualTo(new byte[] { 0x03, 0x41, 0x0C, 0x1A }));
    }

    [Test]
    public async Task RejectsSyntheticHelloWhenPhysicalOriginExpectedAndPreservesHeartbeatDropDeltas()
    {
        byte[] mismatchWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilitySynthetic, WireConstants.OriginSynthetic), 1, 100),
            (new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), 2, 200));

        await using var mismatchSource = new WireObservationSource(new MemoryStream(mismatchWire), new WireSessionOptions
        {
            MaxProtocolMinor = WireConstants.ProtocolMinorV11,
            ExpectedOrigin = EvidenceOrigin.Physical,
            ProvenanceVerification = ProvenanceVerification.Unverified,
            AcquisitionMethod = AcquisitionMethod.LiveAdapter,
        });

        var store = new SqliteSessionStore(_workspace);
        RecordingResult mismatchResult = await RecordingCoordinator.RecordAsync(
            mismatchSource,
            store,
            RecordingOptions.Default,
            "origin-mismatch",
            CancellationToken.None);

        Assert.That(mismatchResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));

        // Session with live heartbeat ring + TWAI drops: QualityEvents must be persisted without losing count or falsely claiming Complete.
        byte[] dropWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0xAA, 0xBB]), 2, 500),
            (new ClockHeartbeatMessage(1, 2, 3, 1, 0, 16), 3, 1_000_100),
            (new DeviceStatusMessage(1, 6, 16, WireDeviceState.TerminalComplete), 4, 1_000_500));

        await using var dropSource = new WireObservationSource(new MemoryStream(dropWire), new WireSessionOptions
        {
            MaxProtocolMinor = WireConstants.ProtocolMinorV11,
            ExpectedOrigin = EvidenceOrigin.Physical,
            ProvenanceVerification = ProvenanceVerification.Unverified,
            AcquisitionMethod = AcquisitionMethod.LiveAdapter,
        });

        RecordingResult dropResult = await RecordingCoordinator.RecordAsync(
            dropSource,
            store,
            RecordingOptions.Default,
            "can-heartbeat-drops",
            CancellationToken.None);

        Assert.That(dropResult.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        AssembledEvidenceSession session = await store.ReadCommittedSessionAsync("can-heartbeat-drops");
        var qualityEvents = session.Records
            .Where(static r => r.Kind == RecordKind.QualityEvent && r.Quality is not null)
            .Select(static r => r.Quality!)
            .ToArray();
        Assert.That(qualityEvents.Length, Is.EqualTo(2));
        Assert.That(qualityEvents.Sum(static q => q.KnownCount ?? 0), Is.EqualTo(6));
    }

    [Test]
    public async Task CanBenchWorkflowSendsV2StartAndGracefulStopAndPersistsCompleteSession()
    {
        byte[] startBytes = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x200, CanFrameOptions.None, 3, [1, 2, 3]), 2, 200));
        byte[] terminalBytes = BuildV11Stream(
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 1), 3, 1000),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 1100));

        var duplex = new CommandRespondingDuplexStream(startBytes, terminalBytes);
        var store = new SqliteSessionStore(_workspace);
        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task<UsbCaptureWorkflowResult> runTask = CanBenchAcquisitionWorkflow.RunAsync(
            duplex,
            store,
            "can-workflow-graceful",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token);

        await duplex.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        stopCts.Cancel();
        UsbCaptureWorkflowResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(result.Recording.FinalizationConfirmed, Is.True);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(1));
        Assert.That(duplex.WrittenFrames.Count, Is.EqualTo(2));
        Assert.That(duplex.WrittenFrames[0], Is.EqualTo(CaptureControlV2Request.CreateStartPassiveCan(500_000, 1)));
        Assert.That(duplex.WrittenFrames[1], Is.EqualTo(CaptureControlV2Request.CreateStopCapture()));
    }

    [Test]
    public async Task AcquireCanCommandValidatesArgumentsAndControlV2Crc()
    {
        byte[] start = CaptureControlV2Request.CreateStartPassiveCan(500_000, 1);
        Assert.That(start.Length, Is.EqualTo(CaptureControlV2Request.FrameBytes));
        uint expectedCrc = Crc32C.Compute(start.AsSpan(0, 8));
        Assert.That(BitConverter.ToUInt32(start, 8), Is.EqualTo(expectedCrc));

        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Assert.That(await AcquireCanCommand.RunAsync(["--help"], outWriter, errWriter), Is.EqualTo(ExitCodes.Success));
        Assert.That(outWriter.ToString(), Does.Contain("acquire-can"));

        Assert.That(
            await AcquireCanCommand.RunAsync(["--port", "COM5", "--bitrate", "99999", "--workspace", _workspace], outWriter, errWriter),
            Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(errWriter.ToString(), Does.Contain("Unsupported CAN bitrate"));

        // F-FW2: AggregateException formatting must flatten nested primary + cleanup inner messages cleanly.
        var nested = new AggregateException(
            "Acquisition failed and one or more cleanup operations also failed.",
            new IOException("USB serial transport closed unexpectedly"),
            new AggregateException("Nested cleanup", new TimeoutException("Recorder drain timed out")));
        string formatted = AcquireCommand.FormatAcquisitionFailure(nested);
        Assert.That(formatted, Does.Contain("USB serial transport closed unexpectedly"));
        Assert.That(formatted, Does.Contain("Recorder drain timed out"));
    }

    [Test]
    public async Task Bus2FrameUnderBus1RequestFailsStrictAcceptance()
    {
        byte[] wire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 2, 0x200, CanFrameOptions.None, 3, [1, 2, 3]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 1), 3, 1000),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 1100));

        await using var source = new WireObservationSource(new MemoryStream(wire, writable: false), CreateStrictPassiveOptions(busId: 1));
        var store = new SqliteSessionStore(_workspace);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "sb04-bus-mismatch",
            CancellationToken.None);

        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.FailureDetail, Does.Contain("bus_id 2"));
        Assert.That(source.BenchVerdict.Passed, Is.False);
        Assert.That(source.BenchVerdict.HasExperimentVeto, Is.True);

        // Also verify CanBenchAcquisitionWorkflow binds its busId argument into validator options.
        byte[] startBytes = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 2, 0x200, CanFrameOptions.None, 3, [1, 2, 3]), 2, 200));
        byte[] terminalBytes = BuildV11Stream(
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 1), 3, 1000),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 1100));

        var duplex = new CommandRespondingDuplexStream(startBytes, terminalBytes);
        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        UsbCaptureWorkflowResult workflowResult = await CanBenchAcquisitionWorkflow.RunAsync(
            duplex,
            store,
            "sb04-workflow-bus-mismatch",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token);

        Assert.That(workflowResult.Recording.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(workflowResult.Recording.FailureDetail, Does.Contain("bus_id 2"));
    }

    [Test]
    public async Task HeartbeatTwaiCounterResetFourZeroToZeroFourFailsStrictAcceptance()
    {
        byte[] wire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x11, 0x22]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 4, 0, 0, 4), 3, 500),
            (new ClockHeartbeatMessage(1, 0, 0, 4, 0, 4), 4, 900),
            (new DeviceStatusMessage(1, 4, 4, WireDeviceState.TerminalComplete), 5, 1000));

        await using var source = new WireObservationSource(new MemoryStream(wire, writable: false), CreateStrictPassiveOptions());
        var store = new SqliteSessionStore(_workspace);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "sb04-counter-reset",
            CancellationToken.None);

        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.FailureDetail, Does.Contain("twai_rx_missed_count"));
        Assert.That(source.BenchVerdict.Passed, Is.False);
    }

    [Test]
    [Category("Slow")]
    public async Task MissingClosingHeartbeatFailsStrictAcceptance()
    {
        byte[] noHeartbeatWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x11, 0x22]), 2, 200),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 3, 300));

        var store = new SqliteSessionStore(_workspace);
        await using var noHbSource = new WireObservationSource(new MemoryStream(noHeartbeatWire, writable: false), CreateStrictPassiveOptions());
        RecordingResult noHbResult = await RecordingCoordinator.RecordAsync(
            noHbSource,
            store,
            RecordingOptions.Default,
            "sb04-missing-hb",
            CancellationToken.None);

        Assert.That(noHbResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(noHbResult.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(noHbResult.FailureDetail, Does.Contain("closing ClockHeartbeat"));

        // Stale heartbeat followed by another observation before TerminalComplete must also fail.
        byte[] staleHeartbeatWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x11, 0x22]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 1), 3, 300),
            (new CanFrameObservationMessage(2, 1, 0x101, CanFrameOptions.None, 2, [0x33, 0x44]), 4, 400),
            (new DeviceStatusMessage(2, 0, 1, WireDeviceState.TerminalComplete), 5, 500));

        await using var staleHbSource = new WireObservationSource(new MemoryStream(staleHeartbeatWire, writable: false), CreateStrictPassiveOptions());
        RecordingResult staleHbResult = await RecordingCoordinator.RecordAsync(
            staleHbSource,
            store,
            RecordingOptions.Default,
            "sb04-stale-hb",
            CancellationToken.None);

        Assert.That(staleHbResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(staleHbResult.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(staleHbResult.FailureDetail, Does.Contain("emitted_observations"));
    }

    [Test]
    [Category("Slow")]
    public async Task MixedOriginBootResetTrailingBytesAndTerminalMismatchFailStrictAcceptance()
    {
        var store = new SqliteSessionStore(_workspace);

        // 1. Mixed payload origin (Synthetic Hello when Physical/strict expected)
        byte[] mixedOriginWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilitySynthetic | WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginSynthetic), 1, 100),
            (new ClockHeartbeatMessage(0, 0, 0, 0, 0, 0), 2, 200),
            (new DeviceStatusMessage(0, 0, 0, WireDeviceState.TerminalComplete), 3, 300));
        await using var mixedSource = new WireObservationSource(new MemoryStream(mixedOriginWire, writable: false), CreateStrictPassiveOptions());
        RecordingResult mixedResult = await RecordingCoordinator.RecordAsync(mixedSource, store, RecordingOptions.Default, "sb04-mixed-origin", CancellationToken.None);
        Assert.That(mixedResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));

        // 2. Boot-ID reset mid-session
        byte[] bootResetWire = BuildV11StreamWithBoots(
            (0x1111111111111111UL, new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (0x2222222222222222UL, new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x01, 0x02]), 2, 200));
        await using var bootResetSource = new WireObservationSource(new MemoryStream(bootResetWire, writable: false), CreateStrictPassiveOptions());
        RecordingResult bootResetResult = await RecordingCoordinator.RecordAsync(bootResetSource, store, RecordingOptions.Default, "sb04-boot-reset", CancellationToken.None);
        Assert.That(bootResetResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(bootResetResult.FailureDetail, Does.Contain("boot identity change"));

        // 3. Trailing bytes after TerminalComplete under TerminalMessage completion policy
        byte[] validWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x01, 0x02]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 1), 3, 300),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 400));
        byte[] trailingWire = [.. validWire, 0xDE, 0xAD, 0xBE];
        WireSessionOptions terminalOptions = CreateStrictPassiveOptions() with { CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage };
        await using var trailingSource = new WireObservationSource(new MemoryStream(trailingWire, writable: false), terminalOptions);
        RecordingResult trailingResult = await RecordingCoordinator.RecordAsync(trailingSource, store, RecordingOptions.Default, "sb04-trailing", CancellationToken.None);
        Assert.That(trailingResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(trailingResult.FailureDetail, Does.Contain("after DeviceStatus(TerminalComplete)"));

        // 4. Terminal count mismatch (heartbeat HWM=2 vs DeviceStatus HWM=1)
        byte[] mismatchWire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x01, 0x02]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 0, 0, 0, 2), 3, 300),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 400));
        await using var mismatchSource = new WireObservationSource(new MemoryStream(mismatchWire, writable: false), CreateStrictPassiveOptions());
        RecordingResult mismatchResult = await RecordingCoordinator.RecordAsync(mismatchSource, store, RecordingOptions.Default, "sb04-terminal-mismatch", CancellationToken.None);
        Assert.That(mismatchResult.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(mismatchResult.FailureDetail, Does.Contain("queue_high_watermark"));
    }

    [Test]
    public async Task RepeatedCumulativeRingDropIsCountedOnceAcrossHeartbeats()
    {
        byte[] wire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0xAA, 0xBB]), 2, 200),
            (new ClockHeartbeatMessage(1, 3, 0, 0, 0, 8), 3, 400),
            (new ClockHeartbeatMessage(1, 3, 0, 0, 0, 8), 4, 800),
            (new DeviceStatusMessage(1, 3, 8, WireDeviceState.TerminalComplete), 5, 1000));

        await using var source = new WireObservationSource(new MemoryStream(wire, writable: false), CreateStrictPassiveOptions());
        var store = new SqliteSessionStore(_workspace);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "sb04-ring-dedup",
            CancellationToken.None);

        Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.KnownLostCount, Is.EqualTo(3));

        AssembledEvidenceSession session = await store.ReadCommittedSessionAsync("sb04-ring-dedup");
        var qualityEvents = session.Records
            .Where(static r => r.Kind == RecordKind.QualityEvent && r.Quality is not null)
            .Select(static r => r.Quality!)
            .ToArray();
        Assert.That(qualityEvents.Length, Is.EqualTo(1));
        Assert.That(qualityEvents[0].KnownCount, Is.EqualTo(3));
        Assert.That(source.BenchVerdict.DroppedRingFrames, Is.EqualTo(3UL));
        Assert.That(source.BenchVerdict.Passed, Is.False);
    }

    [Test]
    public async Task BusErrorCountPositiveWithIntactBytesSurfacesExperimentVeto()
    {
        byte[] payload = [0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00];
        byte[] wire = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x7DF, CanFrameOptions.None, 8, [.. payload]), 2, 200),
            (new ClockHeartbeatMessage(1, 0, 0, 0, 2, 1), 3, 500),
            (new DeviceStatusMessage(1, 0, 1, WireDeviceState.TerminalComplete), 4, 600));

        await using var source = new WireObservationSource(new MemoryStream(wire, writable: false), CreateStrictPassiveOptions());
        var store = new SqliteSessionStore(_workspace);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "sb04-bus-error-veto",
            CancellationToken.None);

        // Experiment must be vetoed even though the captured CAN frame bytes are valid and persisted in SQLite.
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.FailureDetail, Does.Contain("bus_error_count"));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(1));

        AssembledEvidenceSession session = await store.ReadCommittedSessionAsync("sb04-bus-error-veto");
        var observations = session.Records.Where(static r => r.Kind == RecordKind.RawBytes).ToArray();
        Assert.That(observations.Length, Is.EqualTo(1));
        CanRawEnvelopeV1 env = CanRawEnvelopeV1.Decode(observations[0].RawPayload!);
        Assert.That(env.CanId, Is.EqualTo(0x7DFU));
        Assert.That(env.Data.ToArray(), Is.EqualTo(payload));

        Assert.That(source.BenchVerdict.Passed, Is.False);
        Assert.That(source.BenchVerdict.HasExperimentVeto, Is.True);
        Assert.That(source.BenchVerdict.HasBusErrors, Is.True);
        Assert.That(source.BenchVerdict.BusErrorCount, Is.EqualTo(2UL));
    }

    private static WireSessionOptions CreateStrictPassiveOptions(ushort busId = 1) => new()
    {
        MaxProtocolMinor = WireConstants.ProtocolMinorV11,
        ExpectedOrigin = EvidenceOrigin.Physical,
        ExpectedBusId = busId,
        StrictPassiveCanProfile = true,
        ProvenanceVerification = ProvenanceVerification.Unverified,
        AcquisitionMethod = AcquisitionMethod.LiveAdapter,
        SourceId = "ovl.adapter.wire.can-test",
    };

    private static byte[] BuildV11StreamWithBoots(params (ulong BootId, WireMessage Msg, ulong Seq, ulong Ticks)[] items)
    {
        using var ms = new MemoryStream();
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        foreach ((ulong bootId, WireMessage msg, ulong seq, ulong ticks) in items)
        {
            WireParseStatus status = WireFrameCodec.EncodeMessage(
                msg,
                bootId,
                seq,
                ticks,
                buf,
                out int written,
                WireConstants.ProtocolMinorV11);
            Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
            ms.Write(buf, 0, written);
        }

        return ms.ToArray();
    }

    private static byte[] BuildV11Stream(params (WireMessage Msg, ulong Seq, ulong Ticks)[] items)
    {
        const ulong bootId = 0xAABBCCDDEEFF0011UL;
        using var ms = new MemoryStream();
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        foreach ((WireMessage msg, ulong seq, ulong ticks) in items)
        {
            WireParseStatus status = WireFrameCodec.EncodeMessage(
                msg,
                bootId,
                seq,
                ticks,
                buf,
                out int written,
                WireConstants.ProtocolMinorV11);
            Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
            ms.Write(buf, 0, written);
        }

        return ms.ToArray();
    }

    private sealed class CommandRespondingDuplexStream : Stream
    {
        private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
        private readonly byte[] _startResponse;
        private readonly byte[] _stopResponse;
        private readonly TaskCompletionSource _startReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private byte[] _currentChunk = [];
        private int _currentOffset;
        private int _writeIndex;

        public CommandRespondingDuplexStream(byte[] startResponse, byte[] stopResponse)
        {
            _startResponse = startResponse;
            _stopResponse = stopResponse;
        }

        public Task StartReceived => _startReceived.Task;
        public List<byte[]> WrittenFrames { get; } = [];

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_currentOffset >= _currentChunk.Length)
            {
                if (!_incoming.Reader.TryRead(out byte[]? next))
                {
                    if (!await _incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return 0;
                    }
                    continue;
                }

                _currentChunk = next;
                _currentOffset = 0;
            }

            int copy = Math.Min(buffer.Length, _currentChunk.Length - _currentOffset);
            _currentChunk.AsSpan(_currentOffset, copy).CopyTo(buffer.Span);
            _currentOffset += copy;
            return copy;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WrittenFrames.Add(buffer.ToArray());
            if (_writeIndex == 0)
            {
                _incoming.Writer.TryWrite(_startResponse);
                _startReceived.TrySetResult();
            }
            else if (_writeIndex == 1)
            {
                _incoming.Writer.TryWrite(_stopResponse);
            }

            _writeIndex++;
            return ValueTask.CompletedTask;
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
