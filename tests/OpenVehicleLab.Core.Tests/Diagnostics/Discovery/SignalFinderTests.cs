using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Discovery;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Discovery;

/// <summary>CAR-28. Every frame and value is invented. One tick is one millisecond.</summary>
[TestFixture]
public sealed class SignalFinderTests
{
    private const string Rpm = "obd.engine_speed";
    private static readonly ImmutableDictionary<int, long> Rates = ImmutableDictionary<int, long>.Empty.Add(1, 1000).Add(2, 1000);
    private static readonly string[] Cultures = ["en-US", "fr-FR", "fa-IR"];

    /// <summary>A raw engine speed that moves far enough that its low byte jumps around from frame to frame.</summary>
    private static int Raw(int i) => 3200 + (i * 548 % 12000);

    private static int Random(int i) => (int)((uint)((i * 1103515245) + 12345) >> 16) & 0xFF;

    private static CanSignalFrame Frame(int i, Func<int, byte[]> data, int segment = 1) =>
        new(0x1A0, false, segment, i * 10, [.. data(i)]);

    private static byte[] Engine(int i) =>
        [(byte)(0x50 | (i % 16)), (byte)Random(i), (byte)(Raw(i) >> 8), (byte)Raw(i), 0x11, (byte)i];

    private static ImmutableArray<ReferenceSample> References(Func<int, decimal> value, int segment = 1, long shift = 0) =>
        [.. Enumerable.Range(0, 30).Select(k => new ReferenceSample(Rpm, "7E8", segment, (k * 100) + shift, value(k * 10)))];

    private static CanSignalSearchResult Find(ImmutableArray<ReferenceSample> references, Func<int, byte[]>? data = null) =>
        CanBroadcastSignalFinder.Find(Enumerable.Range(0, 300).Select(i => Frame(i, data ?? Engine)), references, Rates);

    [Test]
    public void AScaledSixteenBitSignalIsFoundAndStaysACandidate()
    {
        CanSignalCandidate best = Find(References(static i => Raw(i) / 4m)).Candidates[0];

        Assert.That((best.CanId, best.ByteOffset, best.BitLength, best.IsLittleEndian, best.IsSigned), Is.EqualTo((0x1A0u, 2, 16, false, false)));
        Assert.That((best.ReferenceSignal, best.RSquared, best.Scale, best.Offset, best.PairedSamples), Is.EqualTo((Rpm, 1m, 0.25m, 0m, 30)));
        Assert.That(best.Status, Is.EqualTo("candidate_unverified"));
    }

    [Test]
    public void ASignedLittleEndianValueIsFound()
    {
        static int Degrees(int i) => -600 + (i * 7 % 1200);
        CanSignalCandidate best = CanBroadcastSignalFinder.Find(
            Enumerable.Range(0, 300).Select(i => Frame(i, k => [(byte)Degrees(k), (byte)(Degrees(k) >> 8)])),
            References(static i => Degrees(i) / 10m), Rates).Candidates[0];

        Assert.That((best.ByteOffset, best.BitLength, best.IsLittleEndian, best.IsSigned, best.Scale), Is.EqualTo((0, 16, true, true, 0.1m)));
    }

    // Byte 0 carries a 4-bit counter, byte 1 a checksum-like value, byte 5 an 8-bit counter.
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(5)]
    public void CountersAndChecksumsAreRejectedEvenWhenTheyCorrelate(int offset)
    {
        ImmutableArray<ReferenceSample> itself = References(i => Engine(i)[offset]);

        Assert.That(Find(itself).Candidates.Where(c => c.ByteOffset <= offset && offset < c.ByteOffset + (c.BitLength / 8)), Is.Empty);
    }

    [Test]
    public void AChecksumBesideARealValueDoesNotMakeAWiderSignal()
    {
        static int Slow(int i) => 20 + (i / 2);
        CanSignalSearchResult result = CanBroadcastSignalFinder.Find(
            Enumerable.Range(0, 300).Select(i => Frame(i, k => [(byte)Slow(k), (byte)Random(k)])), References(static i => Slow(i)), Rates);

        Assert.That(result.Candidates.Select(static c => (c.ByteOffset, c.BitLength)), Is.EqualTo(new[] { (0, 8) }));
    }

    [Test]
    public void TwoClocksAreNeverJoined() => Assert.That(Find(References(static i => Raw(i), segment: 2)).Candidates, Is.Empty);

    [Test]
    public void ReadingsFurtherThanTheToleranceArePairedWithNothing() =>
        Assert.That(Find(References(static i => Raw(i), shift: 100_000)).Candidates, Is.Empty);

    [Test]
    public void AConstantReferenceExplainsNothing() => Assert.That(Find(References(static _ => 800m)).Candidates, Is.Empty);

    [Test]
    public void TheAnswerIsBounded()
    {
        CanSignalSearchResult result = CanBroadcastSignalFinder.Find(
            Enumerable.Range(0, 300).Select(i => Frame(i, Engine)), References(static i => Raw(i)), Rates,
            new CanSignalSearchOptions { MaxCandidatesReturned = 1 });

        Assert.That(result.Candidates, Has.Length.EqualTo(1));
    }

    [Test]
    public void TheResultIsTheSameInEveryCulture()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        var texts = new List<string>();
        try
        {
            foreach (string name in Cultures)
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                texts.Add(JsonSerializer.Serialize(Find(References(static i => (Raw(i) / 3m) + 0.5m))));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        Assert.That(texts.Distinct().Count(), Is.EqualTo(1));
    }

    [Test]
    public void AnExactValueInAReplyIsMarkedStrongAndANoisyOneIsNot()
    {
        static int Speed(int i) => 10 + (i * 3 % 100);
        static ObservedResponse Reply(int i, int noise) =>
            new("7E8", 0x21, 0x01, 1, i * 10, [0x00, 0x00, 0x00, (byte)(Speed(i) + noise)]);

        IsoTpCandidate exact = IsoTpCaptureCorrelator.Correlate(Enumerable.Range(0, 300).Select(i => Reply(i, 0)), References(static i => Speed(i)), Rates)[0];
        IsoTpCandidate noisy = IsoTpCaptureCorrelator.Correlate(Enumerable.Range(0, 300).Select(i => Reply(i, i / 10 % 7)), References(static i => Speed(i)), Rates)[0];

        Assert.That((exact.Module, exact.Service, exact.Identifier, exact.ByteOffset, exact.Scale), Is.EqualTo(("7E8", (byte)0x21, (ushort)1, 3, 1m)));
        Assert.That((exact.IsStrongLinear, noisy.IsStrongLinear, noisy.Status), Is.EqualTo((true, false, "candidate_unverified")));
    }
}
