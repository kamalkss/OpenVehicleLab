using System.Xml.Linq;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests;

[TestFixture]
public sealed class HardeningAndArchitectureTests
{
    private static Provenance CreateTestProvenance() =>
        new(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            "clean-warmup",
            "1.0",
            null,
            42UL
        );

    [Test]
    public async Task DeterministicScenarioSourceStreamsIncrementallyWithoutFullMaterialization()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmup5MinId,
            42UL
        );
        int consumed = 0;
        await foreach (SourceEvent _ in source.ReadAsync())
        {
            consumed++;
            if (consumed == 3)
            {
                break;
            }
        }

        Assert.That(consumed, Is.EqualTo(3));
        Assert.That(
            source.EmittedEventCount,
            Is.EqualTo(3),
            "Source must stream lazily via yield return without pre-materializing all 451 events."
        );
    }

    [Test]
    public void DeterministicScenarioSourceRejectsUnknownScenarioId()
    {
        var unknown = new ScenarioDefinition(
            "not-a-real-scenario",
            "1.0",
            42UL,
            10_000,
            1_000,
            1_000,
            2_000,
            1_000
        );
        Assert.Throws<ArgumentException>(() => _ = new DeterministicScenarioSource(unknown));
    }

    [Test]
    public void QualityEventEnforcesKnownGapAndUnknownGapInvariants()
    {
        var ts = new ClockTimestamp(1, 100);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new QualityEvent(
                ts,
                QualityKind.KnownGap,
                "ingress",
                knownCount: null,
                sequenceStart: 1,
                sequenceEnd: 3
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new QualityEvent(
                ts,
                QualityKind.KnownGap,
                "ingress",
                knownCount: 0,
                sequenceStart: 1,
                sequenceEnd: 1
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new QualityEvent(
                ts,
                QualityKind.KnownGap,
                "ingress",
                knownCount: 5,
                sequenceStart: 1,
                sequenceEnd: 3
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new QualityEvent(ts, QualityKind.UnknownGap, "ingress", knownCount: 2)
        );
        var validKnown = new QualityEvent(
            ts,
            QualityKind.KnownGap,
            "ingress",
            knownCount: 3,
            sequenceStart: 10,
            sequenceEnd: 12
        );
        Assert.That(validKnown.KnownCount, Is.EqualTo(3));
        var validUnknown = new QualityEvent(
            ts,
            QualityKind.UnknownGap,
            "ingress",
            knownCount: null
        );
        Assert.That(validUnknown.KnownCount, Is.Null);
    }

    [Test]
    public void CanonicalEncoderRejectsContradictoryCompletenessAndDuplicateReasons()
    {
        Provenance prov = CreateTestProvenance();
        var seg = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 0
        );
        var dupReasons = new AssembledEvidenceSession(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            "1.0",
            prov,
            [seg],
            [],
            0,
            OperationalOutcome.Cancelled,
            CompletenessStatus.Incomplete,
            ["dup", "dup"]
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(dupReasons)
        );
        var completeCancelled = new AssembledEvidenceSession(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            "1.0",
            prov,
            [seg],
            [],
            0,
            OperationalOutcome.Cancelled,
            CompletenessStatus.Complete,
            []
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(completeCancelled)
        );
        var lossEvent = new QualityEvent(
            new ClockTimestamp(1, 100),
            QualityKind.UnknownGap,
            "ingress"
        );
        var lossRecord = new AssembledRecord(
            1,
            RecordKind.QualityEvent,
            lossEvent.Timestamp,
            null,
            null,
            null,
            null,
            lossEvent
        );
        var completeWithLoss = new AssembledEvidenceSession(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            "1.0",
            prov,
            [seg],
            [lossRecord],
            1,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            []
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(completeWithLoss)
        );
        var lateSeg = new RegisteredClockSegment(
            new ClockSegment(2, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 5
        );
        var earlyRecord = new AssembledRecord(
            1,
            RecordKind.RawBytes,
            new ClockTimestamp(2, 10),
            "sim/test",
            1,
            null,
            OwnedBytes.CopyFrom("raw-v1", [0x01]),
            null
        );
        var prematureRef = new AssembledEvidenceSession(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            "1.0",
            prov,
            [seg, lateSeg],
            [earlyRecord],
            1,
            OperationalOutcome.StoppedNormally,
            CompletenessStatus.Complete,
            []
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(prematureRef)
        );
    }

    [Test]
    public void ProjectDependencyGraphPreservesInwardArchitectureBoundaries()
    {
        string repoRoot = TestPaths.FindRepositoryRoot();
        string storageCsproj = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Storage.Sqlite",
            "OpenVehicleLab.Storage.Sqlite.csproj"
        );
        string cliCsproj = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Cli",
            "OpenVehicleLab.Cli.csproj"
        );
        XDocument storageDoc = XDocument.Load(storageCsproj);
        string[] storageProjectRefs = storageDoc
            .Descendants("ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToArray();
        string[] storagePackageRefs = storageDoc
            .Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToArray();
        Assert.That(
            storageProjectRefs,
            Is.EquivalentTo([@"..\OpenVehicleLab.Core\OpenVehicleLab.Core.csproj"])
        );
        Assert.That(storagePackageRefs, Is.EquivalentTo(["Microsoft.Data.Sqlite"]));
        XDocument cliDoc = XDocument.Load(cliCsproj);
        string[] cliProjectRefs = cliDoc
            .Descendants("ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToArray();
        Assert.That(
            cliProjectRefs,
            Is.EquivalentTo([
                @"..\OpenVehicleLab.Core\OpenVehicleLab.Core.csproj",
                @"..\OpenVehicleLab.Storage.Sqlite\OpenVehicleLab.Storage.Sqlite.csproj",
                @"..\OpenVehicleLab.Adapters.Wire\OpenVehicleLab.Adapters.Wire.csproj",
            ])
        );
    }
}
