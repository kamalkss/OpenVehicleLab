using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Dbc;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>DBC-01: a <c>.dbc</c> file is untrusted. It gives checked definitions or a clear refusal. All files here are invented.</summary>
[TestFixture]
public sealed class DbcParserTests
{
    private const string Head = "BO_ 256 TEST: 8 XXX\n";
    private const string Good = Head + " SG_ A : 7|8@0+ (1,0) [0|0] \"\" XXX\n";

    /// <summary>The parts an ordinary exported file has around the definitions, with traps in the comments.</summary>
    private const string Ordinary = """
        VERSION "1.0"


        NS_ :
        	NS_DESC_
        	CM_
        	BA_DEF_
        	VAL_
        	SG_MUL_VAL_

        BS_:

        BU_: ECU1 ECU2

        BO_ 581 GAS_PEDAL: 5 ECU1
         SG_ GAS_PEDAL : 23|8@0+ (0.005,0) [0|1] "" ECU2,XXX
         SG_ TEMP : 0|8@1- (0.5,-40) [-40|87.5] "degC"  ECU2

        BO_ 2564485392 REPLY: 8 XXX
         SG_ COUNTER: 7|16@0+ (1,0)[0|65535] "" XXX

        CM_ "file comment";
        CM_ SG_ 581 GAS_PEDAL "first line
        BO_ 1 FAKE: 8 XXX
         SG_ FAKE : 0|8@1+ (1,0) [0|0] \"quoted\" XXX
        last line";
        BA_DEF_ BO_ "GenMsgCycleTime" INT 0 65535;
        BA_ "GenMsgCycleTime" BO_ 581 10;
        VAL_TABLE_ Onoff 1 "On" 0 "Off" ;
        VAL_ 2564485392 COUNTER 0 "Zero" 255 "Not; available" ;
        """;

    [Test]
    public void AnOrdinaryFileIsRead()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(Ordinary);
        DbcParseResult result = DbcParser.Parse(bytes, "ordinary.dbc", "MIT");
        Assert.That(result.IsSuccess, Is.True, string.Join('\n', result.Diagnostics));
        DbcDatabase db = result.Database!;

        Assert.That(result.Diagnostics, Is.Empty);
        Assert.That(db.SourceName, Is.EqualTo("ordinary.dbc"));
        Assert.That(db.LicenseNotice, Is.EqualTo("MIT"));
        Assert.That(db.Sha256Hex, Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(bytes))));
        Assert.That(db.Messages.Select(m => m.Name), Is.EqualTo(Names("GAS_PEDAL", "REPLY")), "Nothing inside a comment is a definition.");

        DbcMessage pedal = db.Find(0x245, false)!;
        Assert.That((pedal.Dlc, pedal.Sender, pedal.IsExtended), Is.EqualTo((5, "ECU1", false)));
        DbcSignal gas = pedal.Signals[0];
        Assert.That((gas.Name, gas.StartBit, gas.BitLength, gas.ByteOrder, gas.IsSigned), Is.EqualTo(("GAS_PEDAL", 23, 8, VehicleSignalByteOrder.BigEndian, false)));
        Assert.That((gas.Scale, gas.Offset, gas.Minimum, gas.Maximum, gas.Unit), Is.EqualTo((0.005m, 0m, 0m, 1m, "")));
        DbcSignal temp = pedal.Signals[1];
        Assert.That((temp.ByteOrder, temp.IsSigned, temp.Offset, temp.Minimum, temp.Unit), Is.EqualTo((VehicleSignalByteOrder.LittleEndian, true, -40m, -40m, "degC")));
        Assert.That(db.Messages.SelectMany(m => m.Signals).Select(s => s.EvidenceLevel), Is.All.EqualTo(1), "Reviewed, unconfirmed.");
    }

    [Test]
    public void BitThirtyOneMarksAnExtendedIdentifier()
    {
        // 0x80000000 | 0x18DAF110 = 2564485392.
        DbcDatabase db = Accept(Ordinary).Database!;

        DbcMessage reply = db.Find(0x18DAF110, true)!;
        Assert.That(reply.Name, Is.EqualTo("REPLY"));
        Assert.That(db.Find(0x18DAF110, false), Is.Null);
        Assert.That(db.Find(0x245, true), Is.Null);
        Assert.That(reply.Signals[0].ValueLabels[255], Is.EqualTo("Not; available"));
    }

    [Test]
    public void TheSameNumberMayBeBothAnElevenBitAndATwentyNineBitIdentifier()
    {
        DbcDatabase db = Accept("BO_ 256 SHORT: 8 XXX\nBO_ 2147483904 LONG: 8 XXX\n").Database!;

        Assert.That(db.Find(0x100, false)!.Name, Is.EqualTo("SHORT"));
        Assert.That(db.Find(0x100, true)!.Name, Is.EqualTo("LONG"));
    }

    [TestCase("\n")]
    [TestCase("\r\n")]
    public void LineEndingsAndAByteOrderMarkDoNotMatter(string newLine)
    {
        Accept("\uFEFF" + Ordinary.ReplaceLineEndings(newLine));
    }

    [Test]
    public void OldWindowsTextIsReadAndSaidSo()
    {
        DbcParseResult result = DbcParser.Parse(Encoding.Latin1.GetBytes(Head + " SG_ T : 7|8@0+ (1,0) [0|0] \"\u00B0C\" XXX\n"), "old.dbc");

        Assert.That(result.Database!.Messages[0].Signals[0].Unit, Is.EqualTo("\u00B0C"));
        Assert.That(result.Diagnostics.Single().Message, Does.Contain("UTF-8"));
    }

    [Test]
    public void NestedMultiplexingIsLeftOutAndNamed()
    {
        DbcParseResult result = Accept(Head
            + " SG_ PAGE M : 7|8@0+ (1,0) [0|0] \"\" XXX\n"
            + " SG_ ONE m0 : 15|8@0+ (1,0) [0|0] \"\" XXX\n"
            + " SG_ TWO m1M : 15|8@0+ (1,0) [0|0] \"\" XXX\n"
            + " SG_ PLAIN : 23|8@0+ (1,0) [0|0] \"\" XXX\n"
            + "VAL_ 256 ONE 0 \"zero\" ;\n");

        Assert.That(result.Database!.Messages[0].Signals.Select(s => s.Name), Is.EqualTo(Names("PAGE", "ONE", "PLAIN")));
        Assert.That(result.Diagnostics.Select(d => (d.Severity, d.LineNumber)), Is.EqualTo(new[] { (DbcDiagnosticSeverity.Warning, 4) }));
        Assert.That(result.Diagnostics[0].Message, Does.Contain("TWO").And.Contain("multiplexed"));
    }

    [Test]
    public void AFloatingPointSignalIsLeftOutAndNamed()
    {
        // Read as an integer, 1.0f would become 1,065,353,216.
        DbcParseResult result = Accept(Head
            + " SG_ F : 0|32@1- (1,0) [0|0] \"\" XXX\n SG_ I : 32|32@1- (1,0) [0|0] \"\" XXX\n"
            + "SIG_VALTYPE_ 256 F : 1;\nSIG_VALTYPE_ 256 I 0;\n");

        Assert.That(result.Database!.Messages[0].Signals.Select(s => s.Name), Is.EqualTo(Names("I")));
        Assert.That(result.Diagnostics.Single().Message, Does.Contain("F").And.Contain("floating-point"));
    }

    [Test]
    public void ThePlaceholderMessageForUnusedSignalsIsNotAMessage()
    {
        DbcParseResult result = Accept("BO_ 3221225472 VECTOR__INDEPENDENT_SIG_MSG: 0 Vector__XXX\n SG_ LOOSE : 0|8@1+ (1,0) [0|0] \"\" XXX\n\n" + Good);

        Assert.That(result.Database!.Messages.Select(m => m.Name), Is.EqualTo(Names("TEST")));
        Assert.That(result.Diagnostics.Single().Message, Does.Contain("VECTOR__INDEPENDENT_SIG_MSG"));
    }

    [Test]
    public void LabelsForSomethingUnknownAreLeftOutAndSaidSo()
    {
        DbcParseResult result = Accept(Good + "VAL_ 257 A 0 \"x\" ;\nVAL_ 256 B 0 \"x\" ;\nVAL_ EnvironmentThing 0 \"x\" ;\n");

        Assert.That(result.Diagnostics.Select(d => d.LineNumber), Is.EqualTo(Enumerable.Range(3, 3)));
        Assert.That(result.Database!.Messages[0].Signals[0].ValueLabels, Is.Empty);
    }

    [Test]
    public void ALimitTooLargeForAnyValueStillMeansNoLimit()
    {
        DbcSignal signal = Accept(Head + " SG_ A : 7|8@0+ (1,0) [-1.7E+308|1.7E+308] \"\" XXX\n").Database!.Messages[0].Signals[0];

        Assert.That((signal.Minimum, signal.Maximum), Is.EqualTo((decimal.MinValue, decimal.MaxValue)));
    }

    [TestCase("BO_ 256 TEST: 65 XXX\n", 1, "65")]
    [TestCase("BO_ 256 TEST: 512 XXX\n", 1, "512")]
    [TestCase("BO_ 256 TEST: -1 XXX\n", 1, "length")]
    [TestCase("BO_ 256 TEST 8 XXX\n", 1, "':'")]
    [TestCase("BO_ 256 TEST: 8\n", 1, "name")]
    [TestCase("BO_ 256 TEST: 8 XXX extra\n", 1, "extra")]
    [TestCase("BO_ TEST: 8 XXX\n", 1, "number")]
    [TestCase("BO_ 2048 TEST: 8 XXX\n", 1, "11-bit")]
    [TestCase("BO_ 2684354560 TEST: 8 XXX\n", 1, "29-bit")]
    [TestCase("BO_ 4294967296 TEST: 8 XXX\n", 1, "32-bit")]
    [TestCase(Head + Head, 2, "twice")]
    [TestCase(" SG_ A : 7|8@0+ (1,0) [0|0] \"\" XXX\n", 1, "BO_")]
    [TestCase("hello\n", 1, "hello")]
    [TestCase("<html>\n", 1, "not recognised")]
    [TestCase("VERSION \"open\n" + Good, 1, "quotation")]
    [TestCase(Good + "CM_ \"never closed\nBO_ 1 X: 8 XXX\n", 3, "quotation")]
    [TestCase(Good + "VAL_ 256 A 0 \"x\" 1 ;\n", 3, "label")]
    [TestCase(Good + "VAL_ 256 A 0 \"x\"\n", 3, "';'")]
    [TestCase(Good + "VAL_ 256 A 0 \"x\" 0 \"y\" ;\n", 3, "twice")]
    [TestCase(Good + "VAL_ 256 A 0 \"x\" ;\nVAL_ 256 A 1 \"y\" ;\n", 4, "twice")]
    [TestCase(Good + "VAL_ 256 A 1.5 \"x\" ;\n", 3, "")]
    [TestCase(Good + "SIG_VALTYPE_ 256 A : 1\n", 3, "';'")]
    [TestCase(Good + "CM_ \"no end\nBO_ 1 X: 8 XXX\n SG_ B : 7|8@0+ (1,0) [0|0] \"\" XXX\nCM_ \"x\n", 3, "';'")]
    [TestCase(Good + "SIG_VALTYPE_ 256 A : 7;\n", 3, "7")]
    public void AMalformedFileIsRefusedWithItsLine(string text, int line, string reason) => Refuse(text, line, reason);

    [TestCase("A : 7|0@0+ (1,0) [0|0] \"\" XXX", "length")]
    [TestCase("A : 7|65@0+ (1,0) [0|0] \"\" XXX", "length")]
    [TestCase("A : 512|1@1+ (1,0) [0|0] \"\" XXX", "start")]
    [TestCase("A : 57|8@1+ (1,0) [0|0] \"\" XXX", "past the end")]
    [TestCase("A : 56|2@0+ (1,0) [0|0] \"\" XXX", "past the end")]
    [TestCase("A : 6|64@0+ (1,0) [0|0] \"\" XXX", "past the end")]
    [TestCase("A : 4294967303|8@0+ (1,0) [0|0] \"\" XXX", "start")]
    [TestCase("A : -1|8@0+ (1,0) [0|0] \"\" XXX", "start")]
    [TestCase("A : 7|8@2+ (1,0) [0|0] \"\" XXX", "byte order")]
    [TestCase("A : 7|8@0 (1,0) [0|0] \"\" XXX", "sign")]
    [TestCase("A : 7|8@0+ (NaN,0) [0|0] \"\" XXX", "")]
    [TestCase("A : 7|8@0+ (1,Infinity) [0|0] \"\" XXX", "")]
    [TestCase("A : 7|8@0+ (1e999,0) [0|0] \"\" XXX", "scale")]
    [TestCase("A : 7|8@0+ (1e300,0) [0|0] \"\" XXX", "scale")]
    [TestCase("A : 7|8@0+ (1e-300,0) [0|0] \"\" XXX", "scale")]
    [TestCase("A : 7|8@0+ (0,0) [0|0] \"\" XXX", "scale")]
    [TestCase("A : 7|8@0+ (1,1e999) [0|0] \"\" XXX", "offset")]
    [TestCase("A : 7|8@0+ (1,0) [0|1e999] \"\" XXX", "maximum")]
    [TestCase("A : 7|8@0+ (1,0) [2|1] \"\" XXX", "minimum")]
    [TestCase("A : 7|8@0+ (1;0) [0|0] \"\" XXX", "','")]
    [TestCase("A : 7|8@0+ (1,0) [0|0 \"\" XXX", "']'")]
    [TestCase("A : 7|8@0+ (1,0) [0|0] XXX", "quotation")]
    [TestCase("A : 7|8@0+ (1,0) [0|0] \"deg XXX", "quotation")]
    [TestCase("A : 7|8@0+ (1,0) [0|0] \"\" XXX;=", "receiver")]
    [TestCase("A x : 7|8@0+ (1,0) [0|0] \"\" XXX", "'x'")]
    [TestCase("A m : 7|8@0+ (1,0) [0|0] \"\" XXX", "'m'")]
    [TestCase("1A : 7|8@0+ (1,0) [0|0] \"\" XXX", "name")]
    [TestCase("", "name")]
    public void AWrongSignalIsRefused(string signal, string reason) => Refuse(Head + " SG_ " + signal + "\n", 2, reason);

    [Test]
    public void TheBitSpanIsCheckedAgainstTheMessageLengthAndNotAgainstEightBytes()
    {
        Accept("BO_ 256 T: 2 XXX\n SG_ A : 8|8@1+ (1,0) [0|0] \"\" XXX\n");
        Accept("BO_ 256 T: 2 XXX\n SG_ A : 7|16@0+ (1,0) [0|0] \"\" XXX\n");
        Refuse("BO_ 256 T: 2 XXX\n SG_ A : 9|8@1+ (1,0) [0|0] \"\" XXX\n", 2, "past the end");
        Refuse("BO_ 256 T: 2 XXX\n SG_ A : 6|16@0+ (1,0) [0|0] \"\" XXX\n", 2, "past the end");
        Refuse("BO_ 256 T: 0 XXX\n SG_ A : 0|1@1+ (1,0) [0|0] \"\" XXX\n", 2, "past the end");
    }

    [Test]
    public void TwoSignalsMayNotShareANameOrABit()
    {
        Refuse(Good + " SG_ A : 15|8@0+ (1,0) [0|0] \"\" XXX\n", 3, "twice");
        Refuse(Good + " SG_ B : 0|1@1+ (1,0) [0|0] \"\" XXX\n", 3, "overlap");
        Refuse(Good + " SG_ B : 7|1@1+ (1,0) [0|0] \"\" XXX\n", 3, "overlap");
        Accept(Good + " SG_ B : 8|1@1+ (1,0) [0|0] \"\" XXX\n");
        Accept(Good + "BO_ 257 OTHER: 8 XXX\n SG_ A : 7|8@0+ (1,0) [0|0] \"\" XXX\n");
    }

    [Test]
    public void ControlCharactersAndLongNamesAreRefused()
    {
        Refuse(Head + " SG_ A : 7|8@0+ (1,0) [0|0] \"a\0b\" XXX\n", 2, "control");
        Refuse($"BO_ 256 {new string('A', 129)}: 8 XXX\n", 1, "128");
        Refuse(Head + $" SG_ A : 7|8@0+ (1,0) [0|0] \"{new string('u', 1025)}\" XXX\n", 2, "1024");
    }

    [Test]
    public void ARefusalNeverRepeatsALongPieceOfTheFile()
    {
        DbcParseResult result = DbcParser.Parse(Encoding.UTF8.GetBytes(new string('Z', 100_000)), "x.dbc");

        Assert.That(result.Diagnostics.Single().Message, Has.Length.LessThan(300));
    }

    [Test]
    public void AnEmptyFileOrOneWithoutMessagesIsRefused()
    {
        Refuse("", 0, "message");
        Refuse("VERSION \"\"\n", 0, "message");
    }

    [Test]
    public void SizeLimitsHoldExactly()
    {
        byte[] padded = Encoding.UTF8.GetBytes(Good + new string('\n', DbcParser.MaxFileBytes - Good.Length));
        Assert.That(DbcParser.Parse(padded, "x.dbc").IsSuccess, Is.True);
        DbcParseResult tooLarge = DbcParser.Parse([.. padded, (byte)'\n'], "x.dbc");
        Assert.That(tooLarge.Database, Is.Null);
        Assert.That(tooLarge.Diagnostics.Single().Message, Does.Contain("2097152"));

        string Messages(int count) => string.Concat(Enumerable.Range(0, count).Select(i => Line($"BO_ {0x80000000u + i} M{i}: 8 XXX")));
        Accept(Messages(DbcParser.MaxMessages));
        Refuse(Messages(DbcParser.MaxMessages + 1), 2049, "2048");

        string Signals(int count) => string.Concat(Enumerable.Range(0, count).Select(i =>
            (i % 64 == 0 ? Line($"BO_ {i / 64} M{i}: 8 XXX") : "") + Line($" SG_ S{i} : {i % 64}|1@1+ (1,0) [0|0] \"\" XXX")));
        Accept(Signals(DbcParser.MaxSignals));
        Refuse(Signals(DbcParser.MaxSignals) + " SG_ ONE_MORE : 0|1@1+ (1,0) [0|0] \"\" XXX\n", 16384 + 256 + 1, "16384");

        string signals = Signals(DbcParser.MaxValueTables + 1);
        string Tables(int count) => string.Concat(Enumerable.Range(0, count).Select(i => Line($"VAL_ {i / 64} S{i} 0 \"x\" ;")));
        Accept(signals + Tables(DbcParser.MaxValueTables));
        Refuse(signals + Tables(DbcParser.MaxValueTables + 1), 4097 + 65 + 4097, "4096");
    }

    [Test]
    public void AFileFromDiskKeepsItsNameButNotItsFolder()
    {
        string folder = Directory.CreateTempSubdirectory("ovl-dbc").FullName;
        try
        {
            string path = Path.Combine(folder, "my car.dbc");
            File.WriteAllText(path, Good);
            DbcParseResult result = DbcParser.LoadFromFile(path, "CC0");
            Assert.That(result.Database!.SourceName, Is.EqualTo("my car.dbc"));
            Assert.That(result.Database.LicenseNotice, Is.EqualTo("CC0"));

            File.WriteAllBytes(path, new byte[DbcParser.MaxFileBytes + 1]);
            result = DbcParser.LoadFromFile(path);
            Assert.That(result.Database, Is.Null);
            Assert.That(result.Diagnostics.Single().Message, Does.Contain("2097152"));

            result = DbcParser.LoadFromFile(Path.Combine(folder, "missing.dbc"));
            Assert.That(result.Database, Is.Null);
            Assert.That(result.Diagnostics.Single().Message, Does.Contain("missing.dbc").And.Not.Contain(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public void EveryCutOffOrDamagedCopyIsReadOrRefusedAndNeverThrows()
    {
        byte[] whole = Encoding.UTF8.GetBytes(Ordinary);
        var random = new Random(7);
        for (int length = 0; length < whole.Length; length++)
        {
            Check(whole.AsSpan(0, length));
            byte[] damaged = [.. whole];
            damaged[length] = (byte)random.Next(256);
            Check(damaged);
        }

        static void Check(ReadOnlySpan<byte> bytes)
        {
            DbcParseResult result = DbcParser.Parse(bytes, "x.dbc");
            bool hasError = result.Diagnostics.Any(d => d.Severity == DbcDiagnosticSeverity.Error);
            if (hasError == result.IsSuccess)
            {
                Assert.Fail("A refusal must have an error and no definitions; a success must have definitions and no error.");
            }
        }
    }

    [Test]
    public void NumbersDoNotDependOnTheComputersLanguage()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.That(Accept(Ordinary).Database!.Messages[0].Signals[0].Scale, Is.EqualTo(0.005m));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static string Line(FormattableString text) => FormattableString.Invariant(text) + "\n";

    private static string[] Names(params string[] names) => names;

    private static DbcParseResult Accept(string text)
    {
        DbcParseResult result = DbcParser.Parse(Encoding.UTF8.GetBytes(text), "test.dbc");
        Assert.That(result.IsSuccess, Is.True, string.Join('\n', result.Diagnostics));
        return result;
    }

    private static void Refuse(string text, int line, string reason)
    {
        DbcParseResult result = DbcParser.Parse(Encoding.UTF8.GetBytes(text), "test.dbc");
        Assert.That(result.Database, Is.Null, "Nothing may be returned from a refused file.");
        DbcDiagnostic error = result.Diagnostics.Single(d => d.Severity == DbcDiagnosticSeverity.Error);
        Assert.That(error.Message, Does.Contain(reason).IgnoreCase);
        Assert.That(error.LineNumber, Is.EqualTo(line), error.Message);
    }
}
