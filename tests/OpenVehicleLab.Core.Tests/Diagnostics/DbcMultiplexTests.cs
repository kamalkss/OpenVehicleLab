using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Dbc;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Multiplexed and CAN FD definitions. Every definition and frame is invented.</summary>
[TestFixture]
public sealed class DbcMultiplexTests
{
    private const string Head = "BO_ 256 TEST: 8 XXX\n";
    private const string Switch = " SG_ PAGE M : 7|8@0+ (1,0) [0|0] \"\" XXX\n";
    private const string Paged = Head + Switch
        + " SG_ ONE m1 : 15|8@0+ (1,0) [0|0] \"\" XXX\n"
        + " SG_ TWO m2 : 15|8@0+ (1,0) [0|0] \"\" XXX\n"
        + " SG_ PLAIN : 23|8@0+ (1,0) [0|0] \"\" XXX\n";

    private static readonly string[] OnlyPageOne = ["PAGE", "ONE", "PLAIN"];

    private static readonly string[] ThreeFrames =
    [
        "PAGE=1", "ONE=10", "PLAIN=20",
        "PAGE=2", "TWO=11", "PLAIN=21",
        "PAGE=7", "PLAIN=22",
    ];

    private static string[] Expected(string[] names) => names;

    private static DbcParseResult Parse(string text) => DbcParser.Parse(Encoding.UTF8.GetBytes(text), "test.dbc");

    private static void Refuse(string text, int line, string reason)
    {
        DbcParseResult result = Parse(text);
        Assert.That(result.Database, Is.Null);
        DbcDiagnostic error = result.Diagnostics.Single(static d => d.Severity == DbcDiagnosticSeverity.Error);
        Assert.That(error.Message, Does.Contain(reason).IgnoreCase);
        Assert.That(error.LineNumber, Is.EqualTo(line), error.Message);
    }

    [Test]
    public void TheSwitchAndItsPagesAreImported()
    {
        DbcParseResult result = Parse(Paged);

        Assert.That(result.Database, Is.Not.Null, string.Join('\n', result.Diagnostics));
        ImmutableArray<DbcSignal> signals = result.Database!.Messages[0].Signals;
        Assert.That(signals.Select(static s => (s.Name, s.IsMultiplexor, s.MultiplexValue)), Is.EqualTo(new[]
        {
            ("PAGE", true, (uint?)null), ("ONE", false, 1u), ("TWO", false, 2u), ("PLAIN", false, null),
        }));
    }

    [Test]
    public void BadMultiplexingRefusesTheFile()
    {
        Refuse(Head + " SG_ A mx : 7|8@0+ (1,0) [0|0] \"\" XXX\n", 2, "expected ':'");
        Refuse(Head + " SG_ A m : 7|8@0+ (1,0) [0|0] \"\" XXX\n", 2, "expected ':'");
        Refuse(Head + " SG_ A m99999999999 : 7|8@0+ (1,0) [0|0] \"\" XXX\n", 2, "multiplex");
        Refuse(Head + Switch + " SG_ OTHER M : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 3, "switch");
        Refuse(Head + " SG_ ONE m1 : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 2, "switch");
        Refuse(Head + " SG_ PAGE M : 7|8@0- (1,0) [0|0] \"\" XXX\n", 2, "switch");
    }

    [Test]
    public void SignalsThatCanBePresentTogetherMayNotShareBits()
    {
        Refuse(Head + Switch + " SG_ ONE m1 : 7|8@0+ (1,0) [0|0] \"\" XXX\n", 3, "overlap");
        Refuse(Paged + " SG_ ALSO m1 : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 6, "overlap");
        Refuse(Paged + " SG_ FLAT : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 6, "overlap");
        Refuse(Head + Switch + " SG_ FLAT : 15|8@0+ (1,0) [0|0] \"\" XXX\n SG_ ONE m1 : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 4, "overlap");
    }

    [Test]
    public void ExtendedMultiplexingIsLeftOutAndNamed()
    {
        DbcParseResult result = Parse(Paged + " SG_ NESTED m3M : 31|8@0+ (1,0) [0|0] \"\" XXX\n"
            + "SG_MUL_VAL_ 256 TWO PAGE 2-5;\nSG_MUL_VAL_ 256 ONE PAGE 1-1;\n");

        Assert.That(result.Database!.Messages[0].Signals.Select(static s => s.Name), Is.EqualTo(Expected(OnlyPageOne)).AsCollection);
        Assert.That(result.Diagnostics.Select(static d => d.Message), Has.Some.Contains("NESTED").And.Some.Contains("TWO"));
    }

    [Test]
    public void AMessageMayHoldSixtyFourBytesButNoMore()
    {
        DbcParseResult result = Parse("BO_ 256 T: 64 XXX\n SG_ LAST : 504|8@1+ (1,0) [0|0] \"\" XXX\n SG_ WIDE : 263|16@0+ (1,0) [0|0] \"\" XXX\n");
        Assert.That(result.Database, Is.Not.Null, string.Join('\n', result.Diagnostics));
        DbcMessage message = result.Database!.Messages[0];
        byte[] data = new byte[64];
        data[32] = 0xAB;
        data[33] = 0xCD;
        data[63] = 0x5A;

        Assert.That(DbcBitExtractor.ExtractRaw(data, message.Signals[0]), Is.EqualTo((Int128)0x5A));
        Assert.That(DbcBitExtractor.ExtractRaw(data, message.Signals[1]), Is.EqualTo((Int128)0xABCD));
        Refuse("BO_ 256 T: 65 XXX\n", 1, "64");
        Refuse("BO_ 256 T: 64 XXX\n SG_ A : 505|8@1+ (1,0) [0|0] \"\" XXX\n", 2, "past the end");
    }

    [Test]
    public async Task OnlyTheSignalsOfTheCurrentPageAreDecoded()
    {
        DbcDatabase database = Parse(Paged).Database!;
        OwnedBytes Classic(params byte[] data) => new CanRawEnvelopeV1(1, 256, false, false, false, (byte)data.Length, [.. data]).Encode();

        List<DecodedBroadcastSample> samples = await Decode(database,
            Classic(1, 10, 20, 0, 0, 0, 0, 0), Classic(2, 11, 21, 0, 0, 0, 0, 0), Classic(7, 12, 22, 0, 0, 0, 0, 0));

        Assert.That(samples.Select(static s => $"{s.SignalName}={s.PhysicalValue}"), Is.EqualTo(Expected(ThreeFrames)).AsCollection);
    }

    [Test]
    public async Task AShortFrameGivesNoPagedSignalAtAll()
    {
        DbcDatabase database = Parse(Paged).Database!;
        List<DecodedBroadcastSample> samples = await Decode(database, new CanRawEnvelopeV1(1, 256, false, false, false, 1, [1]).Encode());

        Assert.That(samples.Select(static s => (s.SignalName, s.Validity)), Is.EqualTo(new[]
        {
            ("PAGE", SampleValidity.Invalid), ("PLAIN", SampleValidity.Invalid),
        }));
    }

    [Test]
    public async Task ACanFdFrameIsDecodedAndADamagedOneIsCounted()
    {
        DbcDatabase database = Parse("BO_ 256 T: 12 XXX\n SG_ FAR : 88|8@1+ (1,0) [0|0] \"\" XXX\n").Database!;
        var tally = new BroadcastDecodeTally();
        byte[] data = new byte[12];
        data[11] = 42;

        List<DecodedBroadcastSample> samples = await Decode(database, tally,
            new CanFdRawEnvelopeV1(2, 256, false, true, true, false, false, [.. data]).Encode(),
            new CanFdRawEnvelopeV1(2, 256, false, true, false, false, true, []).Encode(),
            OwnedBytes.CopyFrom(CanFdRawEnvelopeV1.FormatId, [1, 2, 3]));

        Assert.That(samples.Select(static s => (s.SignalName, s.PhysicalValue, s.BusId)), Is.EqualTo(Enumerable.Repeat(("FAR", (decimal?)42m, 2), 1)));
        Assert.That((tally.DecodedFrames, tally.FramesWithoutData, tally.UnreadableRecords), Is.EqualTo((1L, 1L, 1L)));
    }

    private static Task<List<DecodedBroadcastSample>> Decode(DbcDatabase database, params OwnedBytes[] payloads) =>
        Decode(database, new BroadcastDecodeTally(), payloads);

    private static async Task<List<DecodedBroadcastSample>> Decode(DbcDatabase database, BroadcastDecodeTally tally, params OwnedBytes[] payloads)
    {
        List<DecodedBroadcastSample> samples = [];
        await using var reader = new Recording(payloads);
        await foreach (DecodedBroadcastSample sample in DbcBroadcastDecoder.DecodeAsync(reader, database, tally))
        {
            samples.Add(sample);
        }

        return samples;
    }

    private sealed class Recording(OwnedBytes[] payloads) : ICommittedEvidenceReader
    {
        public EvidenceSnapshotHeader Header => throw new NotSupportedException();

        public async IAsyncEnumerable<AssembledRecord> ReadRecordsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (int i = 0; i < payloads.Length; i++)
            {
                await Task.Yield();
                yield return new AssembledRecord(i, RecordKind.RawBytes, new ClockTimestamp(1, i), null, null, null, payloads[i], null);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
