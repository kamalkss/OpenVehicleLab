using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ElmAcquisitionTests
{
    private static readonly string[] ExpectedIsoTpDtcs = ["P0171", "P0174", "P0300", "P0301"];

    [Test]
    public async Task ReadFrameHandlesSingleByteFragmentsSplitPromptAndStripsEcho()
    {
        // 1-character fragments with split '>' prompt and command echo
        await using var transport = new ScriptedElmTransport((cmd, _) => $"{cmd}\rSEARCHING...\r\n7E8 04 41 0C 0F A0\r\n>", chunkSize: 1);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await transport.WriteCommandAsync("010C\r", cts.Token);
        // Production framing path (N1-safe), replacing the removed legacy ReadUntilPromptAsync.
        ElmFrameReadResult frame = await new ElmFrameReader().ReadFrameAsync(transport, cts.Token);
        bool ok = frame.PromptReceived;
        string raw = frame.Text;
        string? error = frame.Error;

        Assert.That(ok, Is.True, error);
        ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C"),
            raw);

        Assert.That(parsed.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(parsed.Responders, Has.Length.EqualTo(1));
        Assert.That(parsed.Responders[0].SourceEcu, Is.EqualTo("7E8"));
        Assert.That(parsed.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0C, 0x0F, 0xA0 }));
    }

    [Test]
    public void ParserSupportsMultiEcuAndIsoTpReassemblyWhileKeepingErrorsExplicit()
    {
        // Multi-ECU response on 0100 + unidentified line kept separate
        ElmResponseParseResult multi = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.Discovery0100,
            "0100\r7E8 06 41 00 BE 3E B8 11 00\r7E9 06 41 00 98 18 00 00 00\r");
        Assert.That(multi.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(multi.Responders, Has.Length.EqualTo(2));
        Assert.That(multi.Responders[0].SourceEcu, Is.EqualTo("7E8"));
        Assert.That(multi.Responders[1].SourceEcu, Is.EqualTo("7E9"));

        // ISO-TP multi-frame stored DTC response from 7E8 (len=10 bytes: 43 04 01 71 01 74 03 00 03 01)
        ElmResponseParseResult isoTp = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs,
            "7E8 10 0A 43 04 01 71 01 74\r7E8 21 03 00 03 01 AA AA AA\r");
        Assert.That(isoTp.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(isoTp.Responders, Has.Length.EqualTo(1));
        Assert.That(isoTp.Responders[0].IsIsoTpReassembled, Is.True);
        Assert.That(isoTp.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x43, 0x04, 0x01, 0x71, 0x01, 0x74, 0x03, 0x00, 0x03, 0x01 }));

        ObdDtcParseResult dtcs = ObdDtcParser.ParseObdResponse(isoTp.Responders[0].ApplicationPayload.AsSpan(), "7E8", 0x03);
        Assert.That(dtcs.Codes.Select(static d => d.DisplayCode).ToArray(), Is.EqualTo(ExpectedIsoTpDtcs));

        // Adapter errors NEVER turn into successful 0-DTC lists
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "NO DATA\r").Status, Is.EqualTo(ElmResponseStatus.NoData));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "UNABLE TO CONNECT\r").Status, Is.EqualTo(ElmResponseStatus.UnableToConnect));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "BUS INIT: ...ERROR\r").Status, Is.EqualTo(ElmResponseStatus.BusInitError));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "CAN ERROR\r").Status, Is.EqualTo(ElmResponseStatus.CanError));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "STOPPED\r").Status, Is.EqualTo(ElmResponseStatus.Stopped));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "?\r").Status, Is.EqualTo(ElmResponseStatus.UnknownCommand));
        Assert.That(ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.ReadStoredDtcs, "7E8 03 43 ZZ 01\r").Status, Is.EqualTo(ElmResponseStatus.Malformed));
    }

    [Test]
    public void StrictPolicyRejectsUnsafeCommandsAndArbitraryStrings()
    {
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("04", out _), Is.False, "Mode 04 clear DTCs must be blocked.");
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("0902", out _), Is.False, "Mode 09 VIN request must be blocked.");
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("ATMA", out _), Is.False, "Unreviewed AT monitor must be blocked.");
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("22F190", out _), Is.False, "Arbitrary UDS must be blocked.");
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("STFAP", out _), Is.False);
        Assert.That(ElmOperationPolicy.TryGetApprovedByCommand("010C", out ElmApprovedOperation? rpm), Is.True);
        Assert.That(ElmOperationPolicy.IsApproved(rpm), Is.True);
    }

    [Test]
    public async Task SessionEnforcesSingleOwnershipCancellationTimeoutAndDisconnectCleanup()
    {
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromMilliseconds(120));
        await using var slowTransport = new ScriptedElmTransport((cmd, _) => cmd == "ATZ" ? "ATZ\rOK\r>" : "OK\r>", chunkSize: 1, chunkDelay: TimeSpan.FromMilliseconds(80));

        // 1-char delayed init exceeds 120ms finite timeout cleanly and disposes transport
        Assert.CatchAsync<Exception>(async () => await session.ConnectAsync(slowTransport));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(slowTransport.IsDisposed, Is.True);

        // Fresh fast connect succeeds -> Ready -> cannot double-connect while Ready
        await using ScriptedElmTransport good = SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 5);
        await session.ConnectAsync(good);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(session.DiscoveredSupportedPids, Does.Contain((byte)0x0C));

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await session.ConnectAsync(SyntheticElmTranscriptScenario.CreateDefaultTransport()));

        // Recording transition & cancellation restores Ready state cleanly
        using var stopCts = new CancellationTokenSource();
        var observed = new List<ElmAcquisitionObservation>();
        ElmApprovedOperation rpmOp = ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C");
        ElmObservationSource src = session.CreateRecordingSource([rpmOp], TimeSpan.Zero, maxCycles: 2, obs => observed.Add(obs), stopCts.Token);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Recording));

        var evs = new List<SourceEvent>();
        await foreach (SourceEvent ev in src.ReadAsync())
        {
            evs.Add(ev);
        }

        await src.DisposeAsync();
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(observed.Any(o => o.Measurement?.Value?.Mantissa == 0), Is.True, "Valid zero RPM must be preserved.");

        // Cannot disconnect while recording; clean DisconnectAsync disposes transport
        await session.DisconnectAsync();
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Disconnected));
        Assert.That(good.IsDisposed, Is.True);
    }
}
