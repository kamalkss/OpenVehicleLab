using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Import;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Import;

/// <summary>CAR-29. Every command, module answer and reading is invented.</summary>
[TestFixture]
public sealed class ObdbImportTests
{
    private const string Fmt = """{"bix":0,"len":16,"mul":0.25,"max":16000,"unit":"rpm"}""";
    private const string Vin = "1HGCM82633A004352"; // Invented.
    private static readonly ImmutableDictionary<int, long> Rates = ImmutableDictionary<int, long>.Empty.Add(1, 1000).Add(2, 1000);

    private static string Command(string hdr = "7E0", string cmd = """{"22":"1234"}""", string fmt = Fmt, string more = "", string id = "CAR_RPM") =>
        "{\"hdr\":\"" + hdr + "\",\"cmd\":" + cmd + ",\"freq\":1," + more +
        "\"signals\":[{\"id\":\"" + id + "\",\"name\":\"Speed of the engine\",\"fmt\":" + fmt + "}]}";

    private static ObdbImportResult Import(params string[] commands) =>
        ObdbSignalsetImporter.Import("{\"commands\":[" + string.Join(',', commands) + "]}", new ObdbImportOptions("Synthetic", "Car"));

    [Test]
    public void AReadBecomesALevelZeroCandidateThatKeepsItsModuleLengthAndAttribution()
    {
        ObdbImportResult result = Import(Command(more: "\"rax\":\"7E8\","));
        VehicleSignalDefinition signal = result.Pack!.Signals.Single();

        Assert.That((result.Pack.FormatVersion, signal.ServiceId, signal.DataIdentifier), Is.EqualTo(("ovl.vehicle-def.v2", (byte)0x22, (ushort)0x1234)));
        Assert.That((signal.TxCanId, signal.RxCanId, signal.ExpectedMinPayloadBytes, signal.ByteOffset, signal.ByteLength), Is.EqualTo(("7E0", "7E8", 2, 0, 2)));
        Assert.That((signal.Level, signal.VerificationState, signal.Scale, signal.Unit), Is.EqualTo(((int?)0, SignalVerificationState.Candidate, 0.25m, "rpm")));
        Assert.That(result.Pack.LicenseNotice, Does.Contain("OBDb").And.Contain("CC BY-SA 4.0"));
        Assert.That(EnhancedReadGuard.MayBeAsked(signal), Is.False);
        Assert.That(result.Skipped, Is.Empty);
    }

    [Test]
    public void TheGatewayAndTwentyNineBitAddressesAreKept()
    {
        VehicleSignalDefinition gateway = Import(Command(hdr: "750", more: "\"eax\":\"2A\",\"rax\":\"758\",")).Pack!.Signals.Single();
        VehicleSignalDefinition extended = Import(Command(hdr: "DA10")).Pack!.Signals.Single();

        Assert.That((gateway.RxCanId, gateway.ExtendedAddress), Is.EqualTo(("758", (byte?)0x2A)));
        Assert.That((extended.TxCanId, extended.RxCanId), Is.EqualTo(("18DA10F1", "18DAF110")));
    }

    [TestCase("""{"04":""}""", "7E0", "read")]
    [TestCase("""{"2E":"1234"}""", "7E0", "read")]
    [TestCase("""{"22":"F190"}""", "7E0", "vehicle number")]
    [TestCase("""{"22":"f802"}""", "7E0", "vehicle number")]
    [TestCase("""{"01":"0C"}""", "7E0", "standard")]
    [TestCase("""{"22":"1234"}""", "780", "may be asked")]
    [TestCase("""{"22":"1234"}""", "7DF", "may be asked")]
    [TestCase("""{"22":"1234"}""", "DA53", "may be asked")]
    [TestCase("""{"22":"1234"}""", "DAB0", "may be asked")]
    public void WhatMustNeverBeAskedIsNotImported(string cmd, string hdr, string why)
    {
        ObdbImportResult result = Import(Command(hdr, cmd));

        Assert.That(result.Pack, Is.Null);
        Assert.That(result.Skipped.Single().Reason, Does.Contain(why));
    }

    [TestCase("""{"bix":4,"len":8,"max":1,"unit":"volts"}""", "byte")]
    [TestCase("""{"bix":0,"len":24,"max":1,"unit":"volts"}""", "byte")]
    [TestCase("""{"bix":-8,"len":8,"max":1,"unit":"volts"}""", "place")]
    [TestCase("""{"bix":0,"len":0,"max":1,"unit":"volts"}""", "place")]
    [TestCase("""{"bix":0,"len":8,"max":1,"unit":"gravity"}""", "unit")]
    [TestCase("""{"bix":0,"len":8,"map":{"0":"off"}}""", "list")]
    [TestCase("""{"bix":0,"len":8,"div":0,"max":1,"unit":"volts"}""", "scale")]
    public void WhatCannotBeDecodedExactlyIsSkippedWithAReason(string fmt, string why)
    {
        ObdbImportResult result = Import(Command(fmt: fmt));

        Assert.That(result.Pack, Is.Null);
        Assert.That(result.Skipped.Single().Reason, Does.Contain(why));
    }

    [TestCase("""{"commands":[],"commands":[]}""")]
    [TestCase("""{"commands":[""")]
    [TestCase("""[]""")]
    public void ABrokenFileIsRefused(string json) =>
        Assert.That(ObdbSignalsetImporter.Import(json, new ObdbImportOptions("Synthetic", "Car")).Errors, Is.Not.Empty);

    [Test]
    public void AnOversizedFileIsRefused() =>
        Assert.That(ObdbSignalsetImporter.Import("{\"notice\":\"" + new string('a', 300_000) + "\",\"commands\":[]}",
            new ObdbImportOptions("Synthetic", "Car")).Errors.Single(), Does.Contain("size"));

    [Test]
    public void AVehicleNumberShapedTextNeverSurvives()
    {
        ObdbImportResult result = ObdbSignalsetImporter.Import(
            "{\"notice\":\"my car " + Vin + "\",\"commands\":[" + Command() + "]}", new ObdbImportOptions("Synthetic", "Car"));
        ObdbImportResult named = Import(Command(id: Vin));

        Assert.That(result.Pack!.LicenseNotice, Does.Not.Contain(Vin));
        Assert.That(named.Pack, Is.Null);
        Assert.That(named.Skipped.Single().ToString(), Does.Not.Contain(Vin));
    }

    // ---- ovl.vehicle-def.v2 ----

    private static string Definition(string format, string extra, int level) =>
        "{\"formatVersion\":\"" + format + "\",\"definitionId\":\"synthetic.v2\",\"definitionVersion\":\"1\",\"manufacturer\":\"Synthetic\"," +
        "\"model\":\"Car\",\"licenseNotice\":\"invented\",\"signals\":[{\"signalId\":\"test.speed\",\"displayName\":\"d\",\"vehicleSystem\":\"Test\"," +
        "\"serviceId\":34,\"dataIdentifier\":4660,\"expectedMinPayloadBytes\":2,\"byteOffset\":0,\"byteLength\":2,\"isSigned\":false," +
        "\"byteOrder\":\"BigEndian\",\"scale\":1,\"offset\":0,\"unit\":\"rpm\",\"sourceReference\":\"invented\",\"level\":" +
        level.ToString(System.Globalization.CultureInfo.InvariantCulture) + extra + "}]}";

    [TestCase("ovl.vehicle-def.v1")]
    [TestCase("ovl.vehicle-def.v2")]
    public void BothFormatsLoad(string format) =>
        Assert.That(VehicleDefinitionLoader.LoadFromJson(Definition(format, "", 3)).IsValid, Is.True);

    [Test]
    public void TheNewFieldsAreRead()
    {
        VehicleSignalDefinition signal = VehicleDefinitionLoader.LoadFromJson(Definition("ovl.vehicle-def.v2",
            ",\"verificationState\":\"ReproducibleCapture\",\"sourceTier\":4,\"licenseNotice\":\"x\",\"dualAnchorReferenceSignal\":\"obd.engine_speed\"", 2))
            .Pack!.Signals.Single();

        Assert.That((signal.VerificationState, signal.SourceTier, signal.LicenseNotice, signal.DualAnchorReferenceSignal),
            Is.EqualTo(((SignalVerificationState?)SignalVerificationState.ReproducibleCapture, (int?)4, "x", "obd.engine_speed")));
    }

    [TestCase(",\"verificationState\":\"Candidate\"", 2)]
    [TestCase(",\"verificationState\":\"Conflicting\"", 3)]
    [TestCase(",\"verificationState\":\"Unknown\"", 2)]
    [TestCase(",\"verificationState\":\"DemonstratedUnsupported\"", 2)]
    [TestCase(",\"verificationState\":\"Proven\"", 0)]
    [TestCase(",\"verificationState\":\"3\"", 0)]
    [TestCase(",\"sourceTier\":10", 0)]
    public void AnUnprovenSignalCannotClaimALevelThatIsAsked(string extra, int level) =>
        Assert.That(VehicleDefinitionLoader.LoadFromJson(Definition("ovl.vehicle-def.v2", extra, level)).IsValid, Is.False);

    // ---- the two anchors ----

    private static ImmutableArray<ReferenceSample> Readings(Func<int, decimal> value, string module = "7E8", int segment = 1) =>
        [.. Enumerable.Range(0, 20).Select(i => new ReferenceSample("x", module, segment, i * 500, value(i)))];

    private static decimal Rpm(int i) => 800 + (i * 100);

    [TestCase("1", true)]
    [TestCase("1.009", true)]
    [TestCase("1.02", false)]
    public void OnlyAMatchWithinOnePercentPasses(string factor, bool passes)
    {
        decimal by = decimal.Parse(factor, System.Globalization.CultureInfo.InvariantCulture);
        DualAnchorResult result = DualAnchorVerifier.Verify(Readings(i => Rpm(i) * by), Readings(Rpm), Rates);

        Assert.That(result.Passed, Is.EqualTo(passes), result.Reason);
    }

    [Test]
    public void AnotherModuleAnotherClockOrAStillValueNeverPasses()
    {
        Assert.That(DualAnchorVerifier.Verify(Readings(Rpm, "7E9"), Readings(Rpm), Rates).Passed, Is.False);
        Assert.That(DualAnchorVerifier.Verify(Readings(Rpm, segment: 2), Readings(Rpm), Rates).Passed, Is.False);
        Assert.That(DualAnchorVerifier.Verify(Readings(static _ => 800), Readings(static _ => 800), Rates).Passed, Is.False);
    }

    [Test]
    public void OnlyAPassedSignalOfTheSameModuleIsPromotedAndBoundToTheCalibration()
    {
        VehicleDefinitionPack pack = Import(Command()).Pack!;
        string id = pack.Signals.Single().SignalId;
        DualAnchorResult good = DualAnchorVerifier.Verify(Readings(Rpm), Readings(Rpm), Rates);
        DualAnchorResult bad = DualAnchorVerifier.Verify(Readings(i => Rpm(i) * 2), Readings(Rpm), Rates);

        VehicleDefinitionPack promoted = DualAnchorVerifier.Promote(pack, id, "obd.engine_speed", good, "SYNTH-CAL")!;

        VehicleSignalDefinition signal = promoted.Signals.Single();
        Assert.That((signal.Level, signal.VerificationState, signal.DualAnchorReferenceSignal, promoted.CalibrationRestriction),
            Is.EqualTo(((int?)2, (SignalVerificationState?)SignalVerificationState.IndependentlyExperimentallyVerified, "obd.engine_speed", "SYNTH-CAL")));
        Assert.That(DualAnchorVerifier.Promote(pack, id, "obd.engine_speed", bad, "SYNTH-CAL"), Is.Null);
        Assert.That(DualAnchorVerifier.Promote(pack, id, "obd.engine_speed", good, " "), Is.Null);
        Assert.That(DualAnchorVerifier.Promote(promoted, id, "obd.engine_speed", good, "OTHER-CAL"), Is.Null);
    }
}
