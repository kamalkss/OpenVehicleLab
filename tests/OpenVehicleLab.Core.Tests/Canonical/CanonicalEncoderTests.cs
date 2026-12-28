using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Canonical;

[TestFixture]
public sealed class CanonicalEncoderTests
{
    [Test]
    public void AllTenIndependentPythonGoldenVectorsMatchBitForBit()
    {
        string path = Path.Combine(
            TestPaths.FindRepositoryRoot(),
            "fixtures",
            "synthetic",
            "canonical-v1",
            "golden_vectors.json"
        );
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement vectors = doc.RootElement.GetProperty("vectors");
        int count = 0;
        foreach (JsonElement vector in vectors.EnumerateArray())
        {
            count++;
            string name = vector.GetProperty("name").GetString()!;
            string expectedHex = vector.GetProperty("expectedCanonicalHex").GetString()!;
            string expectedDigest = vector.GetProperty("expectedDigest").GetString()!;
            AssembledEvidenceSession session = ParseFixtureSession(vector.GetProperty("session"));
            byte[] actualBytes = CanonicalEvidenceEncoder.EncodeToBytes(
                session,
                out string actualDigest
            );
            string actualHex = Convert.ToHexStringLower(actualBytes);
            Assert.That(
                actualHex,
                Is.EqualTo(expectedHex),
                $"Canonical bytes mismatch for golden vector '{name}'."
            );
            Assert.That(
                actualDigest,
                Is.EqualTo(expectedDigest),
                $"Canonical digest mismatch for golden vector '{name}'."
            );
        }

        Assert.That(count, Is.EqualTo(10));
    }

    [Test]
    public async Task IncidentalMetadataAndCultureDoNotChangeDigestWhileSemanticChangesDo()
    {
        await using DeterministicScenarioSource s1 = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        AssembledEvidenceSession a = await InMemoryEvidenceAssembler.AssembleAsync(s1);
        // Same semantic evidence with different RuntimeSessionId and backward CreatedUtc
        AssembledEvidenceSession b = a with
        {
            RuntimeSessionId = Guid.NewGuid(),
            CreatedUtc = a.CreatedUtc.AddHours(-5),
        };
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        string digestA;
        string digestB;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            digestA = CanonicalEvidenceEncoder.EncodeAndHash(a);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            digestB = CanonicalEvidenceEncoder.EncodeAndHash(b);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        Assert.That(digestB, Is.EqualTo(digestA));
        // Different seed changes digest
        await using DeterministicScenarioSource s2 = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            43
        );
        AssembledEvidenceSession c = await InMemoryEvidenceAssembler.AssembleAsync(s2);
        string digestC = CanonicalEvidenceEncoder.EncodeAndHash(c);
        Assert.That(digestC, Is.Not.EqualTo(digestA));
        // Different completeness changes digest even with identical records
        AssembledEvidenceSession d = a with
        {
            Completeness = CompletenessStatus.Incomplete,
            CompletenessReasons = ["CancelledBeforeEnd"],
        };
        Assert.That(CanonicalEvidenceEncoder.EncodeAndHash(d), Is.Not.EqualTo(digestA));
    }

    [Test]
    public async Task EncoderDoesNotDisposeCallerOwnedStream()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        AssembledEvidenceSession session = await InMemoryEvidenceAssembler.AssembleAsync(source);
        using var ms = new MemoryStream();
        string digest = CanonicalEvidenceEncoder.EncodeAndHash(session, ms);
        Assert.That(digest, Does.StartWith(CanonicalEvidenceEncoder.DigestPrefix));
        Assert.That(ms.CanRead, Is.True);
        Assert.That(ms.Length, Is.GreaterThan(0));
    }

    [Test]
    public async Task EncoderRejectsUnsupportedSchemaDuplicateSegmentsAndUnregisteredSegmentRefs()
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42
        );
        AssembledEvidenceSession valid = await InMemoryEvidenceAssembler.AssembleAsync(source);
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(valid with { SchemaVersion = "2.0" })
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(
                valid with
                {
                    ClockSegments = [valid.ClockSegments[0], valid.ClockSegments[0]],
                }
            )
        );
        Assert.Throws<InvalidOperationException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(
                valid with
                {
                    ClockSegments = ImmutableArray<RegisteredClockSegment>.Empty,
                }
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CanonicalEvidenceEncoder.EncodeAndHash(
                valid with
                {
                    Records =
                    [
                        valid.Records[0] with
                        {
                            Kind = (RecordKind)99,
                        },
                        .. valid.Records.Skip(1),
                    ],
                }
            )
        );
    }

    private static AssembledEvidenceSession ParseFixtureSession(JsonElement el)
    {
        JsonElement p = el.GetProperty("provenance");
        var provenance = new Provenance(
            Enum.Parse<EvidenceOrigin>(p.GetProperty("origin").GetString()!),
            Enum.Parse<AcquisitionMethod>(p.GetProperty("acquisitionMethod").GetString()!),
            Enum.Parse<ProvenanceVerification>(p.GetProperty("verification").GetString()!),
            p.GetProperty("sourceId").GetString()!,
            p.GetProperty("sourceVersion").GetString()!,
            GetOptionalString(p, "generatorId"),
            GetOptionalString(p, "generatorVersion"),
            GetOptionalString(p, "scenarioId"),
            GetOptionalString(p, "scenarioVersion"),
            GetOptionalString(p, "scenarioContentHash"),
            GetOptionalUInt64(p, "seed")
        );
        var segments = ImmutableArray.CreateBuilder<RegisteredClockSegment>();
        foreach (JsonElement s in el.GetProperty("clockSegments").EnumerateArray())
        {
            var seg = new ClockSegment(
                s.GetProperty("segmentId").GetInt32(),
                s.GetProperty("sourceId").GetString()!,
                s.GetProperty("clockKind").GetString()!,
                s.GetProperty("tickFrequencyHz").GetInt64(),
                GetOptionalString(s, "bootId"),
                GetOptionalInt64(s, "resolutionTicks"),
                GetOptionalInt64(s, "mappingUncertaintyNs")
            );
            segments.Add(
                new RegisteredClockSegment(seg, s.GetProperty("startedAtAppend").GetInt64())
            );
        }

        var records = ImmutableArray.CreateBuilder<AssembledRecord>();
        foreach (JsonElement r in el.GetProperty("records").EnumerateArray())
        {
            RecordKind kind = Enum.Parse<RecordKind>(r.GetProperty("kind").GetString()!);
            var ts = new ClockTimestamp(
                r.GetProperty("segmentId").GetInt32(),
                r.GetProperty("ticks").GetInt64()
            );
            string? channel = GetOptionalString(r, "channel");
            long? seq = GetOptionalInt64(r, "sourceSequence");
            SampleMeasurement? sample = null;
            OwnedBytes? raw = null;
            QualityEvent? quality = null;
            if (kind == RecordKind.SyntheticSample)
            {
                JsonElement s = r.GetProperty("sample");
                FixedPointValue? val = null;
                if (
                    s.TryGetProperty("value", out JsonElement v)
                    && v.ValueKind == JsonValueKind.Object
                )
                {
                    val = new FixedPointValue(
                        v.GetProperty("mantissa").GetInt64(),
                        v.GetProperty("scaleExponent").GetSByte()
                    );
                }

                sample = new SampleMeasurement(
                    s.GetProperty("signalId").GetString()!,
                    Enum.Parse<CapabilityAvailability>(s.GetProperty("availability").GetString()!),
                    Enum.Parse<SampleValidity>(s.GetProperty("validity").GetString()!),
                    GetOptionalString(s, "unit"),
                    val
                );
            }
            else if (kind == RecordKind.RawBytes)
            {
                JsonElement rawEl = r.GetProperty("rawPayload");
                byte[] bytes = Convert.FromHexString(rawEl.GetProperty("hex").GetString()!);
                raw = OwnedBytes.CopyFrom(rawEl.GetProperty("formatId").GetString()!, bytes);
            }
            else if (kind == RecordKind.QualityEvent)
            {
                JsonElement q = r.GetProperty("quality");
                quality = new QualityEvent(
                    ts,
                    Enum.Parse<QualityKind>(q.GetProperty("kind").GetString()!),
                    q.GetProperty("stage").GetString()!,
                    GetOptionalInt64(q, "knownCount"),
                    channel,
                    seq,
                    GetOptionalInt64(q, "sequenceStart"),
                    GetOptionalInt64(q, "sequenceEnd")
                );
            }

            records.Add(
                new AssembledRecord(
                    r.GetProperty("appendIndex").GetInt64(),
                    kind,
                    ts,
                    channel,
                    seq,
                    sample,
                    raw,
                    quality
                )
            );
        }

        var reasons = ImmutableArray.CreateBuilder<string>();
        foreach (JsonElement reason in el.GetProperty("completenessReasons").EnumerateArray())
        {
            reasons.Add(reason.GetString()!);
        }

        return new AssembledEvidenceSession(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            el.GetProperty("schemaVersion").GetString()!,
            provenance,
            segments.ToImmutable(),
            records.ToImmutable(),
            el.GetProperty("terminalAppendIndex").GetInt64(),
            Enum.Parse<OperationalOutcome>(el.GetProperty("operationalOutcome").GetString()!),
            Enum.Parse<CompletenessStatus>(el.GetProperty("completeness").GetString()!),
            reasons.ToImmutable()
        );
    }

    private static string? GetOptionalString(JsonElement el, string name) =>
        el.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()
            : null;

    private static long? GetOptionalInt64(JsonElement el, string name) =>
        el.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.Number
            ? p.GetInt64()
            : null;

    private static ulong? GetOptionalUInt64(JsonElement el, string name) =>
        el.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.Number
            ? p.GetUInt64()
            : null;
}
