using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class RecordingCoordinatorTests
{
    [Test]
    public async Task FiveMinuteWarmupFixtureRecords450ObservationsDeterministicallyAcrossBatchSizes()
    {
        using var workspace = new TempWorkspace("ovl-5m");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using DeterministicScenarioSource source1 = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmup5MinId,
            42UL
        );
        RecordingResult result1 = await RecordingCoordinator.RecordAsync(
            source1,
            store,
            new RecordingOptions { BatchRecordLimit = 17 },
            "warmup-5m-b17"
        );
        await using DeterministicScenarioSource source2 = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmup5MinId,
            42UL
        );
        RecordingResult result2 = await RecordingCoordinator.RecordAsync(
            source2,
            store,
            new RecordingOptions { BatchRecordLimit = 256 },
            "warmup-5m-b256"
        );
        Assert.That(result1.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result1.CommittedObservationCount, Is.EqualTo(450));
        Assert.That(result1.CommittedQualityEventCount, Is.EqualTo(0));
        Assert.That(result1.CommittedCursor, Is.EqualTo(450L));
        Assert.That(result1.ClockSegmentCount, Is.EqualTo(1));
        Assert.That(result2.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result2.CommittedObservationCount, Is.EqualTo(450));
        AssembledEvidenceSession s1 = await store.ReadCommittedSessionAsync("warmup-5m-b17");
        AssembledEvidenceSession s2 = await store.ReadCommittedSessionAsync("warmup-5m-b256");
        string digest1 = CanonicalEvidenceEncoder.EncodeAndHash(s1);
        string digest2 = CanonicalEvidenceEncoder.EncodeAndHash(s2);
        Assert.That(
            digest1,
            Is.EqualTo(digest2),
            "Batch size must never alter canonical evidence digest."
        );
    }

    [Test]
    public async Task DisruptionAndResetRecordsIncompleteWithExactLossAndClockSegments()
    {
        using var workspace = new TempWorkspace("ovl-disruption");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.DisruptionAndResetId,
            42UL
        );
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "disruption-01"
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.ClockSegmentCount, Is.EqualTo(2));
        Assert.That(result.KnownLostCount, Is.GreaterThan(0));
        Assert.That(result.HasUnknownLoss, Is.True);
        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync("disruption-01");
        await using DeterministicScenarioSource memSource = ScenarioCatalog.CreateSource(
            ScenarioCatalog.DisruptionAndResetId,
            42UL
        );
        AssembledEvidenceSession inMemory = await InMemoryEvidenceAssembler.AssembleAsync(
            memSource
        );
        Assert.That(
            CanonicalEvidenceEncoder.EncodeAndHash(committed),
            Is.EqualTo(CanonicalEvidenceEncoder.EncodeAndHash(inMemory))
        );
    }

    [Test]
    public async Task QualityAndAbsencePreservesValidZeroMissingAndUnsupportedOutcomes()
    {
        using var workspace = new TempWorkspace("ovl-absence");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.QualityAndAbsenceId,
            42UL
        );
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "absence-01"
        );
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync("absence-01");
        SampleValidity[] validities = committed
            .Records.Where(r => r.Kind == RecordKind.SyntheticSample && r.Sample is not null)
            .Select(r => r.Sample!.Validity)
            .Distinct()
            .ToArray();
        CapabilityAvailability[] availabilities = committed
            .Records.Where(r => r.Kind == RecordKind.SyntheticSample && r.Sample is not null)
            .Select(r => r.Sample!.Availability)
            .Distinct()
            .ToArray();
        Assert.That(validities, Does.Contain(SampleValidity.Valid));
        Assert.That(validities, Does.Contain(SampleValidity.Missing));
        Assert.That(validities, Does.Contain(SampleValidity.Invalid));
        Assert.That(availabilities, Does.Contain(CapabilityAvailability.Unsupported));
        await using DeterministicScenarioSource memSource = ScenarioCatalog.CreateSource(
            ScenarioCatalog.QualityAndAbsenceId,
            42UL
        );
        AssembledEvidenceSession inMemory = await InMemoryEvidenceAssembler.AssembleAsync(
            memSource
        );
        Assert.That(
            CanonicalEvidenceEncoder.EncodeAndHash(committed),
            Is.EqualTo(CanonicalEvidenceEncoder.EncodeAndHash(inMemory))
        );
    }

    [Test]
    public async Task WriterFaultUnblocksProducerUnderTightBackpressureWithoutDeadlock()
    {
        await using var source = new InfiniteSyntheticSource(payloadBytes: 512);
        var failingStore = new FailingAfterFirstBatchStore();
        var options = new RecordingOptions
        {
            QueueCapacity = 4,
            MaxQueuedAndInFlightBytes = 4 * 1024,
            MaxIndividualPayloadBytes = 1024,
            BatchRecordLimit = 2,
            BatchByteLimit = 2 * 1024,
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
            CleanupDeadline = TimeSpan.FromSeconds(2),
        };
        using var guardCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            failingStore,
            options,
            "backpressure-fault",
            guardCts.Token
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CommittedCursor, Is.GreaterThanOrEqualTo(1L));
        Assert.That(result.FailureDetail, Does.Contain("Simulated disk full"));
    }

    [Test]
    [Category("Slow")]
    public async Task CancellationDuringAcquisitionDrainsAdmittedPrefixAndFinalizesAsIncomplete()
    {
        using var workspace = new TempWorkspace("ovl-cancel");
        var store = new SqliteSessionStore(workspace.RootPath);
        using var cts = new CancellationTokenSource();
        await using var source = new CancellableSlowSource(onEmitted: count =>
        {
            if (count >= 15)
            {
                cts.Cancel();
            }
        });
        var options = new RecordingOptions
        {
            QueueCapacity = 64,
            BatchRecordLimit = 5,
            MaxBatchAge = TimeSpan.FromMilliseconds(10),
            CleanupDeadline = TimeSpan.FromSeconds(5),
        };
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            options,
            "cancel-mid-stream",
            cts.Token
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Cancelled));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CommittedCursor, Is.GreaterThanOrEqualTo(15L));
        SessionInspectionSnapshot snapshot = await store.InspectAsync("cancel-mid-stream");
        Assert.That(snapshot.RuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
        Assert.That(snapshot.OperationalOutcome, Is.EqualTo(OperationalOutcome.Cancelled));
        Assert.That(snapshot.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snapshot.CommitCursor, Is.EqualTo(result.CommittedCursor));
    }

    [Test]
    public async Task OversizePayloadExceedingOptionsLimitFaultsSessionCleanly()
    {
        using var workspace = new TempWorkspace("ovl-oversize");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var source = new SinglePayloadSource(payloadBytes: 2048);
        var options = new RecordingOptions
        {
            MaxIndividualPayloadBytes = 512,
            MaxQueuedAndInFlightBytes = 4096,
            BatchByteLimit = 4096,
        };
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            options,
            "oversize-01"
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CommittedCursor, Is.EqualTo(0L));
    }
}
