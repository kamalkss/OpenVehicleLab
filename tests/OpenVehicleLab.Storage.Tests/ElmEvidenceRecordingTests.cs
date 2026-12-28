using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// ADR 0003 (owner decision): failed-exchange transcripts are persisted as evidence and never counted as committed
/// observations. Runs the real ELM source through the real recording coordinator and reads the result back from SQLite.
/// </summary>
[TestFixture]
public sealed class ElmEvidenceRecordingTests
{
    [Test]
    public async Task FailedExchangeTranscriptIsPersistedAsEvidenceAndNotCountedAsObservation()
    {
        using var workspace = new TempWorkspace("ovl-elm-evidence");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "CAN ERROR\r>" : "OK\r>",
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, store, RecordingOptions.Default, "elm-evidence-01");

        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync("elm-evidence-01");

        // The transcript of the failed 010C exchange is persisted as evidence.
        Assert.That(committed.Records.Count(static r => r.Kind == RecordKind.EvidenceRecord), Is.GreaterThanOrEqualTo(1));
        // No measurement was produced, so no observation is counted.
        Assert.That(result.CommittedObservationCount, Is.Zero);
        Assert.That(committed.Records.Count(static r => r.Kind is RecordKind.SyntheticSample or RecordKind.RawBytes), Is.Zero);
    }

    [Test]
    public async Task ARecordingThatOnlyLostDamagedRepliesSaysSo()
    {
        using var workspace = new TempWorkspace("ovl-elm-damaged");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "7E8 ZZ\r>" : cmd.StartsWith("AT", StringComparison.Ordinal) ? "OK\r>" : "NO DATA\r>",
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);
        await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, "elm-damaged-01");

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-damaged-01");
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

        Assert.Multiple(() =>
        {
            Assert.That(report.IsPartialAnalysis, Is.False);
            Assert.That(report.ExcludedMalformedAdapterReplyCount, Is.EqualTo(1));
            Assert.That(report.MalformedResponses, Has.Length.EqualTo(1));
            Assert.That(report.Answers!.Of(0x01, 0x0C), Is.EqualTo(ReadAnswer.Damaged));
        });

        SessionReport saved = await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync("elm-damaged-01", cancellationToken: token));
        string folder = await SessionReportFolder.WriteAsync(saved, workspace.RootPath);
        const string Note = "1 damaged adapter reply was kept as raw evidence and excluded from values.";
        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(Path.Combine(folder, "readings.csv")));
            Assert.That(File.Exists(Path.Combine(folder, "readings-partial.csv")), Is.False);
            Assert.That(File.ReadAllText(Path.Combine(folder, "report.html")), Does.Contain(Note).And.Not.Contain("Only part of this recording"));
            Assert.That(File.ReadAllText(Path.Combine(folder, "summary.txt")), Does.Contain(Note).And.Not.Contain("only partly analysed"));
        });
    }

    [Test]
    public async Task PartialAdapterErrorDataIsExcludedFromReplayByDefaultAndIncludedOnlyByOptIn()
    {
        // ADR 0003 amendment 2: valid data from a reply that also carried an adapter error stays as raw evidence,
        // but analysis excludes it unless the caller opts in.
        using var workspace = new TempWorkspace("ovl-elm-partial");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "7E8 04 41 0C 1A F8\rCAN ERROR\r>" : "OK\r>",
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);
        await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, "elm-partial-01");

        int defaultCount;
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-partial-01"))
        {
            defaultCount = (await DiagnosticSessionReplay.InvestigateSessionAsync(reader)).ObservedRawResponses.Length;
        }

        int optInCount;
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-partial-01"))
        {
            optInCount = (await DiagnosticSessionReplay.InvestigateSessionAsync(
                reader, vehicleProfile: null, manualDtcs: null, vehicleDefinition: null, sampleWindow: null,
                includePartialAdapterErrors: true)).ObservedRawResponses.Length;
        }

        Assert.That(defaultCount, Is.Zero, "partial-error data must not enter analysis by default");
        Assert.That(optInCount, Is.GreaterThanOrEqualTo(1), "explicit opt-in includes partial-error data");
    }

    [Test]
    public async Task DiscoveryAndAdapterErrorsPersistAsEvidenceRecordsWithoutInflatingObservationCount()
    {
        using var workspace = new TempWorkspace("ovl-elm-disc-err");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd switch
            {
                "0100" or "0120" or "0140" => "CAN ERROR\r>",
                "010C" => "CAN ERROR\r>",
                _ => "OK\r>",
            },
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, store, RecordingOptions.Default, "elm-disc-err-01");

        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync("elm-disc-err-01");

        // 3 discovery errors + 3 initial DTC scans (OK -> 0 bytes, no data) or CAN ERROR -> EvidenceRecord
        Assert.That(committed.Records.Count(static r => r.Kind == RecordKind.EvidenceRecord), Is.GreaterThanOrEqualTo(4));
        Assert.That(result.CommittedObservationCount, Is.Zero);
        Assert.That(committed.Records.Count(static r => r.Kind is RecordKind.SyntheticSample or RecordKind.RawBytes), Is.Zero);
    }

    [Test]
    public async Task AnonymousDuplicateHeaderlessLinesPersistSeparatelyWithoutMerging()
    {
        using var workspace = new TempWorkspace("ovl-elm-anon-dup");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd == "010C" ? "41 0C 1A F8\r41 0C 1A F8\r>" : "OK\r>",
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        // Before persistence, the exchange projection must not fabricate any append reference.
        await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, "elm-anon-dup-01");
        Assert.That(session.LastExchangeResult, Is.Not.Null);
        Assert.That(session.LastExchangeResult!.Responders, Has.Length.EqualTo(2));
        Assert.That(session.LastExchangeResult.Responders.All(static r => r.CommittedReference is null), Is.True);

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-anon-dup-01");
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

        DiagnosticResponseEnvelope[] anonResponses = report.ObservedRawResponses
            .Where(static r => r.ExpectedParameterId == 0x0C && r.SourceEcu is null)
            .ToArray();
        Assert.That(anonResponses, Has.Length.EqualTo(2));
        Assert.That(anonResponses[0].EvidenceReference!.AppendIndex, Is.Not.EqualTo(anonResponses[1].EvidenceReference!.AppendIndex));
    }

    [Test]
    public async Task SuccessfulDiscoveryPersistsAsEvidenceWithoutInflatingObservationCountAndReplaysCapabilities()
    {
        using var workspace = new TempWorkspace("ovl-elm-disc-ok");
        var store = new SqliteSessionStore(workspace.RootPath);

        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5));
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd switch
            {
                "0100" => "7E8 06 41 00 BE 3E B8 11\r>",
                "0120" or "0140" => "NO DATA\r>",
                "010C" => "CAN ERROR\r>",
                _ => "OK\r>",
            },
            chunkSize: 1000);
        await session.ConnectAsync(transport);

        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, store, RecordingOptions.Default, "elm-disc-ok-01");

        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync("elm-disc-ok-01");

        Assert.That(result.CommittedObservationCount, Is.Zero, "Discovery and failed exchanges must not inflate CommittedObservationCount.");
        Assert.That(committed.Records.Count(static r => r.Kind is RecordKind.SyntheticSample or RecordKind.RawBytes), Is.Zero);
        Assert.That(committed.Records.Count(static r => r.Kind == RecordKind.EvidenceRecord), Is.GreaterThanOrEqualTo(4));

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("elm-disc-ok-01");
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

        Assert.That(report.ObservedRawResponses.Any(static r => r.ServiceId == 0x01 && r.ExpectedParameterId == 0x00 && r.SourceEcu == "7E8"), Is.True);
        Assert.That(report.CapabilitySummaries, Is.Not.Empty);
    }
}

[TestFixture]
public sealed class DamagedStoredBytesTests
{
    [Test]
    public async Task CorruptedPersistedBytesStillMakeTheRecordingPartial()
    {
        using var workspace = new TempWorkspace("ovl-corrupt-envelope");
        var store = new SqliteSessionStore(workspace.RootPath);
        await RecordingCoordinator.RecordAsync(new CorruptSource(), store, RecordingOptions.Default, "corrupt-01");

        SessionReport session = await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync("corrupt-01", cancellationToken: token));
        string folder = await SessionReportFolder.WriteAsync(session, workspace.RootPath);

        Assert.Multiple(() =>
        {
            Assert.That(session.Report.IsPartialAnalysis, Is.True);
            Assert.That(session.Report.ExcludedMalformedAdapterReplyCount, Is.Zero);
            Assert.That(File.Exists(Path.Combine(folder, "readings-partial.csv")));
        });
    }

    private sealed class CorruptSource : IObservationSource
    {
        private readonly ScriptedObdSource _inner = new(EvidenceOrigin.Synthetic, []);

        public SourceDescriptor Descriptor => _inner.Descriptor;

        public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (SourceEvent announcement in _inner.ReadAsync(cancellationToken))
            {
                yield return announcement;
            }

            OwnedBytes corrupt = OwnedBytes.CopyFrom(ObdRawEnvelopeV1.FormatId, [0x01, 0x02, 0x03]);
            yield return new RawObservationEvent(new ClockTimestamp(1, 1), corrupt, "obd/raw/test", 1);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
