using System.Collections.Immutable;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Dbc;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>DBC-01: bit order, sign and scaling. The expected values were worked out by hand from the published bit numbering.</summary>
[TestFixture]
public sealed class DbcBitExtractorTests
{
    // Motorola: the start bit is the highest bit, and bits run 7..0, 15..8, 23..16.
    [TestCase("23|8@0+ (0.005,0) [0|1]", "0000C80000000000", 200, "1", TestName = "Motorola aligned 8-bit")]
    [TestCase("3|12@0- (1.5,0) [0|0]", "F801FFFFFFFFFFFF", -2047, "-3070.5", TestName = "Motorola 12-bit signed across bytes from bit 3")]
    [TestCase("5|12@0- (1,0) [0|0]", "ECBB000000000000", -1234, "-1234", TestName = "Motorola 12-bit signed across bytes from bit 5")]
    [TestCase("5|12@0- (1,0) [0|0]", "1FFF000000000000", 2047, "2047", TestName = "Motorola 12-bit signed highest positive")]
    [TestCase("7|16@0+ (0.01,0) [0|0]", "1234000000000000", 0x1234, "46.6", TestName = "Motorola 16-bit across bytes")]
    [TestCase("3|16@0+ (1,-10) [0|0]", "A1234B0000000000", 0x1234, "4650", TestName = "Motorola 16-bit over three bytes")]
    [TestCase("5|1@0+ (1,0) [0|1]", "2000000000000000", 1, "1", TestName = "Motorola flag set")]
    [TestCase("5|1@0+ (1,0) [0|1]", "DFFFFFFFFFFFFFFF", 0, "0", TestName = "Motorola flag clear")]
    // Intel: the start bit is the lowest bit, and bits run upwards.
    [TestCase("8|16@1+ (0.25,0) [0|0]", "0034120000000000", 0x1234, "1165", TestName = "Intel aligned 16-bit")]
    [TestCase("4|12@1+ (1,0) [0|0]", "4F12000000000000", 0x124, "292", TestName = "Intel 12-bit across bytes")]
    [TestCase("6|10@1- (0.1,5) [0|0]", "3FB5000000000000", -300, "-25", TestName = "Intel 10-bit signed across bytes")]
    [TestCase("13|1@1+ (1,0) [0|1]", "0020000000000000", 1, "1", TestName = "Intel flag set")]
    [TestCase("13|1@1- (1,0) [0|0]", "0020000000000000", -1, "-1", TestName = "One signed bit is 0 or -1")]
    [TestCase("7|64@0- (1,0) [0|0]", "8000000000000000", long.MinValue, "-9223372036854775808", TestName = "Motorola 64-bit signed")]
    [TestCase("0|64@1- (1,0) [0|0]", "FEFFFFFFFFFFFFFF", -2, "-2", TestName = "Intel 64-bit signed")]
    public void GoldenVector(string layout, string data, long raw, string physical)
    {
        DbcSignalReading reading = Read(layout, data);

        Assert.That(reading.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(reading.RawInteger, Is.EqualTo((Int128)raw));
        Assert.That(reading.PhysicalValue, Is.EqualTo(decimal.Parse(physical, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(reading.OutOfDeclaredRange, Is.False);
    }

    [TestCase("7|64@0+")]
    [TestCase("0|64@1+")]
    public void TheLargestUnsignedNumberIsKeptExactly(string layout)
    {
        DbcSignalReading reading = Read(layout + " (1,0) [0|0]", "FFFFFFFFFFFFFFFF");

        Assert.That(reading.RawInteger, Is.EqualTo((Int128)ulong.MaxValue));
        Assert.That(reading.PhysicalValue, Is.EqualTo((decimal)ulong.MaxValue));
    }

    [Test]
    public void EveryPossibleLayoutMatchesABitByBitWalk()
    {
        byte[][] payloads =
        [
            Convert.FromHexString("0123456789ABCDEF"),
            Convert.FromHexString("F0E1D2C3B4A59687"),
            Convert.FromHexString("8001400220041008"),
        ];
        int layouts = 0;
        foreach (VehicleSignalByteOrder order in Enum.GetValues<VehicleSignalByteOrder>())
        {
            for (int start = 0; start < 64; start++)
            {
                for (int length = 1; length <= 64; length++)
                {
                    if (!TryWalk(order, start, length, out List<int> highToLow))
                    {
                        continue;
                    }

                    layouts++;
                    foreach (bool signed in new[] { false, true })
                    {
                        DbcSignal signal = Signal(order, start, length, signed);
                        foreach (byte[] payload in payloads)
                        {
                            Int128 expected = 0;
                            foreach (int bit in highToLow)
                            {
                                expected = (expected * 2) + ((payload[bit / 8] >> (bit % 8)) & 1);
                            }

                            if (signed && ((payload[highToLow[0] / 8] >> (highToLow[0] % 8)) & 1) == 1)
                            {
                                expected -= Int128.One << length;
                            }

                            if (DbcBitExtractor.ExtractRaw(payload, signal) != expected)
                            {
                                Assert.Fail($"{order} {start}|{length} signed={signed} {Convert.ToHexString(payload)}");
                            }
                        }
                    }
                }
            }
        }

        // 64 + 63 + ... + 1 layouts fit for each byte order.
        Assert.That(layouts, Is.EqualTo(2 * 64 * 65 / 2));
    }

    [Test]
    public void AShortFrameGivesNoValueAndNeverZero()
    {
        AssertNoValue(Read("7|8@0+ (1,0) [0|0]", "11223344556677"), "one byte short, although this signal's own byte arrived");
        AssertNoValue(Read("7|8@0+ (1,0) [0|0]", ""), "empty");
    }

    [Test]
    public void TheWrongIdentifierTypeOrIdentifierGivesNoValue()
    {
        DbcMessage message = Message("7|8@0+ (1,0) [0|0]");
        ImmutableArray<byte> data = [1, 2, 3, 4, 5, 6, 7, 8];

        AssertNoValue(DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x100, true, false, false, 8, data), message, message.Signals[0]), "extended");
        AssertNoValue(DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x101, false, false, false, 8, data), message, message.Signals[0]), "other id");
    }

    [Test]
    public void ARemoteRequestOrErrorFrameGivesNoValue()
    {
        DbcMessage message = Message("7|8@0+ (1,0) [0|0]");

        // A remote request may announce 8 bytes but never carries them.
        AssertNoValue(DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x100, false, true, false, 8, []), message, message.Signals[0]), "remote");
        AssertNoValue(DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x100, false, false, true, 8, [0, 0, 0, 0, 0, 0, 0, 0]), message, message.Signals[0]), "error");
    }

    [TestCase("[0|100]", 200, true)]
    [TestCase("[0|100]", 100, false)]
    [TestCase("[0|100]", 0, false)]
    [TestCase("[10|100]", 9, true)]
    [TestCase("[0|0]", 200, false)]
    public void AValueOutsideTheDeclaredRangeIsMarkedAndNeverClipped(string range, int raw, bool outside)
    {
        DbcSignalReading reading = Read("7|8@0+ (1,0) " + range, raw.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + "00000000000000");

        Assert.That(reading.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(reading.PhysicalValue, Is.EqualTo((decimal)raw));
        Assert.That(reading.OutOfDeclaredRange, Is.EqualTo(outside));
    }

    [Test]
    public void AScaledValueThatDoesNotFitKeepsTheRawNumberAndShowsNoValue()
    {
        DbcSignalReading reading = Read("0|64@1+ (1E+20,0) [0|0]", "FFFFFFFFFFFFFFFF");

        Assert.That(reading.Validity, Is.EqualTo(SampleValidity.Error));
        Assert.That(reading.RawInteger, Is.EqualTo((Int128)ulong.MaxValue));
        Assert.That(reading.PhysicalValue, Is.Null);
    }

    [Test]
    public void LabelsAreShownForKnownValuesAndUnknownValuesAreKept()
    {
        DbcMessage message = Parse("BO_ 256 GEAR: 8 XXX\n SG_ POS : 3|4@0- (1,0) [0|0] \"\" XXX\nVAL_ 256 POS 0 \"P\" 1 \"R, slow\" -1 \"SNA\" ;\n").Messages[0];
        DbcSignalReading At(byte b) => DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x100, false, false, false, 8, [b, 0, 0, 0, 0, 0, 0, 0]), message, message.Signals[0]);

        Assert.That(At(0x00).EnumLabel, Is.EqualTo("P"));
        Assert.That(At(0x01).EnumLabel, Is.EqualTo("R, slow"));
        Assert.That(At(0x0F).EnumLabel, Is.EqualTo("SNA"));
        Assert.That(At(0x05).EnumLabel, Is.Null);
        Assert.That(At(0x05).RawInteger, Is.EqualTo((Int128)5));
        Assert.That(At(0x05).PhysicalValue, Is.EqualTo(5m));
        Assert.That(At(0x05).Validity, Is.EqualTo(SampleValidity.Valid));
    }

    private static bool TryWalk(VehicleSignalByteOrder order, int start, int length, out List<int> highToLow)
    {
        highToLow = [];
        int bit = start;
        for (int i = 0; i < length; i++)
        {
            if (bit > 63)
            {
                return false;
            }

            highToLow.Add(bit);
            bit = order == VehicleSignalByteOrder.LittleEndian ? bit + 1 : bit % 8 == 0 ? bit + 15 : bit - 1;
        }

        if (order == VehicleSignalByteOrder.LittleEndian)
        {
            highToLow.Reverse();
        }

        return true;
    }

    private static DbcSignal Signal(VehicleSignalByteOrder order, int start, int length, bool signed) =>
        new("S", start, length, order, signed, 1m, 0m, 0m, 0m, "", ImmutableDictionary<Int128, string>.Empty);

    private static DbcDatabase Parse(string text)
    {
        DbcParseResult result = DbcParser.Parse(Encoding.UTF8.GetBytes(text), "test.dbc");
        Assert.That(result.IsSuccess, Is.True, string.Join('\n', result.Diagnostics));
        return result.Database!;
    }

    private static DbcMessage Message(string layout) => Parse($"BO_ 256 TEST: 8 XXX\n SG_ S : {layout} \"\" XXX\n").Messages[0];

    private static DbcSignalReading Read(string layout, string data)
    {
        DbcMessage message = Message(layout);
        byte[] bytes = Convert.FromHexString(data);
        return DbcBitExtractor.Read(new CanRawEnvelopeV1(1, 0x100, false, false, false, (byte)bytes.Length, [.. bytes]), message, message.Signals[0]);
    }

    private static void AssertNoValue(DbcSignalReading reading, string why)
    {
        Assert.That(reading.Validity, Is.EqualTo(SampleValidity.Invalid), why);
        Assert.That(reading.RawInteger, Is.Null, why);
        Assert.That(reading.PhysicalValue, Is.Null, why);
        Assert.That(reading.EnumLabel, Is.Null, why);
        Assert.That(reading.OutOfDeclaredRange, Is.False, why);
    }
}
