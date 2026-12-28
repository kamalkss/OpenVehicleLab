using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests;

[TestFixture]
public sealed class InterpretationAndCsvTests
{
    // Independent golden digests verified by fixtures/synthetic/canonical-v1/interpretation_oracle.py (Python stdlib only)
    private const string PythonOracleV1Digest =
        "ovl-interp-1:sha256:aca4f91641a3a96777486f49e0720864296c5ffadd524a269520ac6c20e0beee";
    private const string PythonOracleV2Digest =
        "ovl-interp-1:sha256:44fab9ee4e96a4d4ff0146ff8ca53e5e5b324a1f8b4c4d04e2b194f211c22906";

    [Test]
    public void SyntheticDecodersV1AndV2MatchIndependentPythonOracleBitForBit()
    {
        // Golden vector: 01 00 98 0B 00 00 00 00 => tag=1, raw=2968
        byte[] rawRpmBytes = [0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00];
        OwnedBytes rawRpm = OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, rawRpmBytes);
        OwnedBytes rawCoolant = new SyntheticRawPayloadV1(
            SyntheticRawPayloadV1.SignalTagCoolant,
            1250
        ).Encode();
        // Contradictory valid-zero flag on nonzero raw value
        byte[] badZeroBytes = [0x01, 0x00, 0x0A, 0x00, 0x01, 0x00, 0x00, 0x00];
        OwnedBytes rawBadZero = OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, badZeroBytes);
        AssembledRecord rec1 = new(
            1,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 1000),
            null,
            null,
            null,
            rawRpm,
            null
        );
        AssembledRecord rec2 = new(
            2,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 2000),
            null,
            null,
            null,
            rawCoolant,
            null
        );
        AssembledRecord rec3 = new(
            3,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 3000),
            null,
            null,
            null,
            rawBadZero,
            null
        );
        InterpretedRecord v1Rpm = SyntheticDecoderRegistry.V1.Interpret(rec1);
        InterpretedRecord v2Rpm = SyntheticDecoderRegistry.V2.Interpret(rec1);
        InterpretedRecord v1Cool = SyntheticDecoderRegistry.V1.Interpret(rec2);
        InterpretedRecord v2Cool = SyntheticDecoderRegistry.V2.Interpret(rec2);
        InterpretedRecord v1Bad = SyntheticDecoderRegistry.V1.Interpret(rec3);
        InterpretedRecord v2Bad = SyntheticDecoderRegistry.V2.Interpret(rec3);
        // Verify exact fixed-point decoded values
        Assert.That(CsvFormatting.FormatFixedPoint(v1Rpm.Value!.Value), Is.EqualTo("1484.0"));
        Assert.That(CsvFormatting.FormatFixedPoint(v2Rpm.Value!.Value), Is.EqualTo("742.00"));
        Assert.That(CsvFormatting.FormatFixedPoint(v1Cool.Value!.Value), Is.EqualTo("85.0"));
        Assert.That(v1Bad.EntryTag, Is.EqualTo(InterpretationEntryTag.DecoderFailure));
        Assert.That(v1Bad.FailureReason, Is.EqualTo("ContradictoryValidZeroFlag"));
        // Verify original OwnedBytes were not mutated
        Assert.That(rawRpm.AsSpan().ToArray(), Is.EqualTo(rawRpmBytes));
        string sampleEvidDigest = "ovl-evid-1:sha256:" + new string('a', 64);
        string csharpV1Digest;
        using (var h1 = new CanonicalInterpretationStreamHasher(SyntheticDecoderRegistry.V1, 3))
        {
            h1.WriteEntry(v1Rpm);
            h1.WriteEntry(v1Cool);
            h1.WriteEntry(v1Bad);
            csharpV1Digest = h1.Complete(sampleEvidDigest);
        }

        string csharpV2Digest;
        using (var h2 = new CanonicalInterpretationStreamHasher(SyntheticDecoderRegistry.V2, 3))
        {
            h2.WriteEntry(v2Rpm);
            h2.WriteEntry(v2Cool);
            h2.WriteEntry(v2Bad);
            csharpV2Digest = h2.Complete(sampleEvidDigest);
        }

        Assert.That(csharpV1Digest, Is.EqualTo(PythonOracleV1Digest));
        Assert.That(csharpV2Digest, Is.EqualTo(PythonOracleV2Digest));
        Assert.That(csharpV1Digest, Is.Not.EqualTo(csharpV2Digest));
    }

    [Test]
    public void SyntheticDecoderHandlesAllMalformedInputsWithoutMutatingEvidence()
    {
        var ts = new ClockTimestamp(1, 500);
        ISyntheticDecoder v1 = SyntheticDecoderRegistry.V1;
        var badFormat = new AssembledRecord(
            1,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom("other.fmt", [1, 2, 3, 4, 5, 6, 7, 8]),
            null
        );
        Assert.That(v1.Interpret(badFormat).FailureReason, Is.EqualTo("UnsupportedFormatId"));
        var badLen = new AssembledRecord(
            2,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, [1, 2, 3]),
            null
        );
        Assert.That(v1.Interpret(badLen).FailureReason, Is.EqualTo("InvalidPayloadLength"));
        var badReserved = new AssembledRecord(
            3,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, [1, 0, 0, 0, 0, 0, 0, 1]),
            null
        );
        Assert.That(v1.Interpret(badReserved).FailureReason, Is.EqualTo("NonZeroReservedBytes"));
        var badFlagBits = new AssembledRecord(
            4,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, [1, 0, 0, 0, 0x02, 0, 0, 0]),
            null
        );
        Assert.That(v1.Interpret(badFlagBits).FailureReason, Is.EqualTo("ReservedFlagBitsSet"));
        var badTag = new AssembledRecord(
            5,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, [99, 0, 0, 0, 0, 0, 0, 0]),
            null
        );
        Assert.That(v1.Interpret(badTag).FailureReason, Is.EqualTo("UnknownSignalTag"));
        // Valid zero with FlagValidZero set must succeed as 0.0
        var validZero = new AssembledRecord(
            6,
            RecordKind.RawBytes,
            ts,
            null,
            null,
            null,
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, [1, 0, 0, 0, 0x01, 0, 0, 0]),
            null
        );
        InterpretedRecord z = v1.Interpret(validZero);
        Assert.That(z.EntryTag, Is.EqualTo(InterpretationEntryTag.DecodedRaw));
        Assert.That(z.Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(CsvFormatting.FormatFixedPoint(z.Value!.Value), Is.EqualTo("0.0"));
    }

    [Test]
    public void FixedPointFormattingHandlesFullInt64AndScaleRangeWithoutOverflow()
    {
        Assert.That(CsvFormatting.FormatFixedPoint(new FixedPointValue(0, 0)), Is.EqualTo("0"));
        Assert.That(CsvFormatting.FormatFixedPoint(new FixedPointValue(0, -2)), Is.EqualTo("0.00"));
        Assert.That(
            CsvFormatting.FormatFixedPoint(new FixedPointValue(-50, -1)),
            Is.EqualTo("-5.0")
        );
        Assert.That(
            CsvFormatting.FormatFixedPoint(new FixedPointValue(-5, -3)),
            Is.EqualTo("-0.005")
        );
        Assert.That(
            CsvFormatting.FormatFixedPoint(new FixedPointValue(long.MaxValue, 18)),
            Is.EqualTo("9223372036854775807000000000000000000")
        );
        Assert.That(
            CsvFormatting.FormatFixedPoint(new FixedPointValue(long.MinValue, -18)),
            Is.EqualTo("-9.223372036854775808")
        );
        Assert.That(
            CsvFormatting.FormatFixedPoint(new FixedPointValue(long.MinValue, 18)),
            Is.EqualTo("-9223372036854775808000000000000000000")
        );
    }

    [Test]
    public void CsvFormulaNeutralizationAndRfc4180QuotingProtectUntrustedText()
    {
        Assert.That(CsvFormatting.NeutralizeUntrustedText("=CMD()"), Is.EqualTo("'=CMD()"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("+1+2"), Is.EqualTo("'+1+2"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("-1+2"), Is.EqualTo("'-1+2"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("@SUM(A1)"), Is.EqualTo("'@SUM(A1)"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("\t=1"), Is.EqualTo("'\t=1"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("\r=1"), Is.EqualTo("'\r=1"));
        Assert.That(CsvFormatting.NeutralizeUntrustedText("  =1+1"), Is.EqualTo("'  =1+1"));
        Assert.That(
            CsvFormatting.NeutralizeUntrustedText("normal_signal"),
            Is.EqualTo("normal_signal")
        );
        // Trusted numeric negative values are NOT neutralized
        Assert.That(CsvFormatting.FormatTrustedCell("-5.0"), Is.EqualTo("-5.0"));
        // RFC-4180 quoting
        Assert.That(CsvFormatting.EscapeCsvCell("a,b"), Is.EqualTo("\"a,b\""));
        Assert.That(CsvFormatting.EscapeCsvCell("a\"b"), Is.EqualTo("\"a\"\"b\""));
        Assert.That(CsvFormatting.EscapeCsvCell("line1\nline2"), Is.EqualTo("\"line1\nline2\""));
    }
}
