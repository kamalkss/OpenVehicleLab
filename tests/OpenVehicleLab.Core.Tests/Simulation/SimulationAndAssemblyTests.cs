using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Simulation;

[TestFixture]
public sealed class SimulationAndAssemblyTests
{
    private static readonly string[] ExpectedDisruptionReasons =
    [
        "KnownSourceLoss",
        "UnknownSourceLoss",
    ];

    [Test]
    public void SplitMix64MatchesIndependentPythonKnownAnswerVectors()
    {
        string path = Path.Combine(
            TestPaths.FindRepositoryRoot(),
            "fixtures",
            "synthetic",
            "canonical-v1",
            "golden_vectors.json"
        );
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement vectors = doc.RootElement.GetProperty("splitMix64Vectors");
        foreach (JsonProperty entry in vectors.EnumerateObject())
        {
            ulong seed = ulong.Parse(entry.Name, System.Globalization.CultureInfo.InvariantCulture);
            var rng = new SplitMix64(seed);
            foreach (JsonElement expectedElement in entry.Value.EnumerateArray())
            {
                ulong expected = ulong.Parse(
                    expectedElement.GetString()!,
                    System.Globalization.CultureInfo.InvariantCulture
                );
                Assert.That(rng.NextUInt64(), Is.EqualTo(expected), $"Mismatch for seed {seed}.");
            }
        }
    }

    [Test]
    public void SyntheticRawPayloadV1MatchesGoldenVectorAndRejectsInvalidInputs()
    {
        var payload = new SyntheticRawPayloadV1(
            SyntheticRawPayloadV1.SignalTagEngineSpeed,
            2968,
            SyntheticRawPayloadV1.FlagNone
        );
        OwnedBytes encoded = payload.Encode();
        Assert.That(Convert.ToHexStringLower(encoded.AsSpan()), Is.EqualTo("0100980b00000000"));
        SyntheticRawPayloadV1 decoded = SyntheticRawPayloadV1.Decode(encoded);
        Assert.That(decoded, Is.EqualTo(payload));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SyntheticRawPayloadV1(99, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new SyntheticRawPayloadV1(1, 100, flags: 0x02)
        );
        OwnedBytes badReserved = OwnedBytes.CopyFrom(
            SyntheticRawPayloadV1.FormatId,
            [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x01]
        );
        Assert.Throws<ArgumentException>(() => SyntheticRawPayloadV1.Decode(badReserved));
    }

    [Test]
    public async Task CustomScenarioConfigurationChangesProvenanceWithoutChangingCatalogIdentity()
    {
        await using var catalog = ScenarioCatalog.CreateSource(ScenarioCatalog.CleanWarmupId, 42UL);
        await using var custom = new DeterministicScenarioSource(
            new ScenarioDefinition(ScenarioCatalog.CleanWarmupId, "1.0", 42UL, 11_000, 1_000, 1_000, 2_000, 1_000));
        await using var different = new DeterministicScenarioSource(
            new ScenarioDefinition(ScenarioCatalog.CleanWarmupId, "1.0", 42UL, 12_000, 1_000, 1_000, 2_000, 1_000));
        Assert.That(catalog.Descriptor.Provenance.ScenarioContentHash, Is.Null);
        Assert.That(custom.Descriptor.Provenance.ScenarioContentHash, Has.Length.EqualTo(64));
        Assert.That(custom.Descriptor.Provenance.ScenarioContentHash, Is.Not.EqualTo(different.Descriptor.Provenance.ScenarioContentHash));
    }

    [Test]
    public async Task CleanWarmupScenarioMatchesIndependentCountOracle()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(source);
        Assert.That(session.ClockSegments, Has.Length.EqualTo(1));
        Assert.That(session.ObservationCount, Is.EqualTo(15)); // 10 engine_speed + 5 coolant_temp
        Assert.That(session.QualityEventCount, Is.EqualTo(0));
        Assert.That(session.TerminalAppendIndex, Is.EqualTo(15));
        Assert.That(session.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(session.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(session.CompletenessReasons, Is.Empty);
    }

    [Test]
    public async Task QualityAndAbsenceScenarioPreservesAllStatesWithoutFalseLoss()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.QualityAndAbsenceId,
            42
        );
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(source);
        Assert.That(session.ClockSegments, Has.Length.EqualTo(1));
        Assert.That(session.ObservationCount, Is.EqualTo(7)); // 6 samples + 1 raw
        Assert.That(session.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        AssembledRecord validZero = session.Records[0];
        Assert.That(validZero.Sample!.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(validZero.Sample.Value, Is.EqualTo(new FixedPointValue(0, -1)));
        AssembledRecord unsupported = session.Records[4];
        Assert.That(
            unsupported.Sample!.Availability,
            Is.EqualTo(CapabilityAvailability.Unsupported)
        );
        Assert.That(unsupported.Sample.Value, Is.Null);
    }

    [Test]
    public async Task DisruptionAndResetScenarioMarksIncompleteWithKnownAndUnknownLoss()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.DisruptionAndResetId,
            42
        );
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(source);
        Assert.That(session.ClockSegments, Has.Length.EqualTo(2));
        Assert.That(session.ObservationCount, Is.EqualTo(4));
        Assert.That(session.QualityEventCount, Is.EqualTo(4));
        Assert.That(session.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(session.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(session.CompletenessReasons, Is.EqualTo(ExpectedDisruptionReasons));
    }

    [Test]
    public async Task AssemblerEnforcesRecordLimitsAndMarksCancelledSessionIncomplete()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await InMemoryEvidenceAssembler.AssembleAsync(source, new AssemblyLimits(MaxRecords: 5))
        );
        await using DeterministicScenarioSource source2 = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        AssembledEvidenceSession cancelled = await InMemoryEvidenceAssembler.AssembleAsync(
            source2,
            cancellationToken: cts.Token
        );
        Assert.That(cancelled.OperationalOutcome, Is.EqualTo(OperationalOutcome.Cancelled));
        Assert.That(cancelled.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(cancelled.CompletenessReasons, Contains.Item("CancelledBeforeEnd"));
    }
}
