using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ObdDtcParserTests
{
    [TestCase("p0118", "P0118", DtcNamespace.SaeJ2012Standard, (byte)0x01, (byte)0x18)]
    [TestCase("P1400", "P1400", DtcNamespace.ManufacturerSpecific, (byte)0x14, (byte)0x00)]
    [TestCase("P2000", "P2000", DtcNamespace.SaeJ2012Standard, (byte)0x20, (byte)0x00)]
    [TestCase("P3000", "P3000", DtcNamespace.ManufacturerSpecific, (byte)0x30, (byte)0x00)]
    [TestCase("P3400", "P3400", DtcNamespace.SaeJ2012Standard, (byte)0x34, (byte)0x00)]
    [TestCase("P3A00", "P3A00", DtcNamespace.Reserved, (byte)0x3A, (byte)0x00)]
    [TestCase("C0035", "C0035", DtcNamespace.SaeJ2012Standard, (byte)0x40, (byte)0x35)]
    [TestCase("C2000", "C2000", DtcNamespace.ManufacturerSpecific, (byte)0x60, (byte)0x00)]
    [TestCase("C3000", "C3000", DtcNamespace.Reserved, (byte)0x70, (byte)0x00)]
    [TestCase("B1200", "B1200", DtcNamespace.ManufacturerSpecific, (byte)0x92, (byte)0x00)]
    [TestCase("B2000", "B2000", DtcNamespace.ManufacturerSpecific, (byte)0xA0, (byte)0x00)]
    [TestCase("B3000", "B3000", DtcNamespace.Reserved, (byte)0xB0, (byte)0x00)]
    [TestCase("U0100", "U0100", DtcNamespace.SaeJ2012Standard, (byte)0xC1, (byte)0x00)]
    [TestCase("U2000", "U2000", DtcNamespace.ManufacturerSpecific, (byte)0xE0, (byte)0x00)]
    [TestCase("U3000", "U3000", DtcNamespace.Reserved, (byte)0xF0, (byte)0x00)]
    public void TryParseManualNormalizesValidSaeJ2012CodesAndClassifiesNamespacesAccurately(
        string input,
        string expectedDisplay,
        DtcNamespace expectedNamespace,
        byte b0,
        byte b1)
    {
        bool ok = ObdDtcParser.TryParseManual(input, out ParsedDiagnosticTroubleCode? parsed, out string? error);

        Assert.That(ok, Is.True, error);
        Assert.That(error, Is.Null);
        Assert.That(parsed, Is.Not.Null);
        Assert.That(parsed!.DisplayCode, Is.EqualTo(expectedDisplay));
        Assert.That(parsed.Namespace, Is.EqualTo(expectedNamespace));
        Assert.That(parsed.StatusCategory, Is.EqualTo(DtcStatusCategory.ManualEntry));
        Assert.That(parsed.HasFreezeFrameReference, Is.False);
        Assert.That(parsed.RawBytes.ToArray(), Is.EqualTo(new[] { b0, b1 }));
    }

    [TestCase("")]
    [TestCase("P011")]
    [TestCase("Z0118")]
    [TestCase("P4118")]
    [TestCase("P011G")]
    public void TryParseManualRejectsInvalidSyntax(string input)
    {
        bool ok = ObdDtcParser.TryParseManual(input, out ParsedDiagnosticTroubleCode? parsed, out string? error);

        Assert.That(ok, Is.False);
        Assert.That(parsed, Is.Null);
        Assert.That(error, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void ParseObdResponseDecodesStoredPendingAndPermanentWithoutImplyingFreezeFrame()
    {
        ObdDtcParseResult stored = ObdDtcParser.ParseObdResponse([0x43, 0x02, 0x01, 0x18, 0x01, 0x18], "7E8", expectedService: 0x03);
        ObdDtcParseResult pending = ObdDtcParser.ParseObdResponse([0x47, 0x01, 0x07, 0x00], "7E9", expectedService: 0x07);
        ObdDtcParseResult permanent = ObdDtcParser.ParseObdResponse([0x4A, 0x01, 0x14, 0x00], "7E8", expectedService: 0x0A);

        Assert.That(stored.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(stored.IsMalformed, Is.False);
        // Repeated codes in raw response are preserved, never silently deduplicated.
        Assert.That(stored.Codes, Has.Length.EqualTo(2));
        Assert.That(stored.Codes[0].DisplayCode, Is.EqualTo("P0118"));
        Assert.That(stored.Codes[0].StatusCategory, Is.EqualTo(DtcStatusCategory.Stored));
        Assert.That(stored.Codes[0].ReportingEcu, Is.EqualTo("7E8"));
        Assert.That(stored.Codes[0].HasFreezeFrameReference, Is.False);

        Assert.That(pending.Codes[0].DisplayCode, Is.EqualTo("P0700"));
        Assert.That(pending.Codes[0].StatusCategory, Is.EqualTo(DtcStatusCategory.Pending));
        Assert.That(pending.Codes[0].ReportingEcu, Is.EqualTo("7E9"));

        Assert.That(permanent.Codes[0].DisplayCode, Is.EqualTo("P1400"));
        Assert.That(permanent.Codes[0].Namespace, Is.EqualTo(DtcNamespace.ManufacturerSpecific));
        Assert.That(permanent.Codes[0].StatusCategory, Is.EqualTo(DtcStatusCategory.Permanent));
    }

    [Test]
    public void ParseObdResponseDistinguishesUnrelatedResponseNegativePendingUnsupportedAndMalformed()
    {
        ObdDtcParseResult unrelatedPos = ObdDtcParser.ParseObdResponse([0x47, 0x01, 0x07, 0x00], "7E8", expectedService: 0x03);
        ObdDtcParseResult unrelatedNeg = ObdDtcParser.ParseObdResponse([0x7F, 0x01, 0x12], "7E8", expectedService: 0x03);
        ObdDtcParseResult unsupported = ObdDtcParser.ParseObdResponse([0x7F, 0x0A, 0x11], "7E8", expectedService: 0x0A);
        ObdDtcParseResult pendingNrc = ObdDtcParser.ParseObdResponse([0x7F, 0x03, 0x78], "7E8", expectedService: 0x03);
        ObdDtcParseResult generalNeg = ObdDtcParser.ParseObdResponse([0x7F, 0x03, 0x22], "7E8", expectedService: 0x03);
        ObdDtcParseResult truncated = ObdDtcParser.ParseObdResponse([0x43, 0x01, 0x01], "7E8", expectedService: 0x03);

        Assert.That(unrelatedPos.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(unrelatedPos.Codes, Is.Empty);
        Assert.That(unrelatedPos.RawResponseHex, Is.EqualTo("47010700"));

        Assert.That(unrelatedNeg.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(unsupported.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnsupportedOperation));
        Assert.That(pendingNrc.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.ResponsePending));
        Assert.That(generalNeg.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.NegativeResponse));
        Assert.That(truncated.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
        Assert.That(truncated.IsMalformed, Is.True);
    }
}
