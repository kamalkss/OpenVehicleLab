using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Addresses of other modules, the guard on what may be asked, and replies with an extra address byte.</summary>
[TestFixture]
public sealed class EnhancedReadTests
{
    private static readonly VehicleApplicabilityProfile Car =
        new("synthetic-car", "1.0", manufacturer: "Synthetic", model: "Demo");

    private static VehicleDefinitionValidationResult Load(params string[] signals) => VehicleDefinitionLoader.LoadFromJson(
        $$"""
        {"formatVersion":"ovl.vehicle-def.v1","definitionId":"test-pack","definitionVersion":"1",
         "manufacturer":"Synthetic","model":"Demo","licenseNotice":"test","signals":[{{string.Join(",", signals)}}]}
        """,
        Car);

    private static string Signal(
        string id, string did, int offset = 0, int bytes = 1, int length = 1, string extra = "", string service = "22",
        int level = 3, string unit = "count") => $$"""
        {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":"{{service}}","dataIdentifier":"{{did}}",
         "expectedMinPayloadBytes":{{length}},"byteOffset":{{offset}},"byteLength":{{bytes}},"isSigned":false,
         "byteOrder":"BigEndian","scale":1,"offset":0,"unit":"{{unit}}","sourceReference":"test","level":{{level}}{{extra}}}
        """;

    private static string At(string tx, string rx, string more = "") => $$""","txCanId":"{{tx}}","rxCanId":"{{rx}}"{{more}}""";

    [TestCase("7E0", "7E8", "", "7E8")]
    [TestCase("750", "758", ",\"extendedAddress\":\"2A\"", "758:2A")]
    [TestCase("18DA10F1", "18DAF110", "", "18DAF110")]
    [TestCase("18DA62E0", "18DAE062", ",\"testerAddress\":\"E0\"", "18DAE062")]
    public void ASignalCanSayWhichModuleItBelongsTo(string tx, string rx, string more, string module)
    {
        VehicleDefinitionValidationResult result = Load(Signal("test.a", "1000", extra: At(tx, rx, more)));

        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Errors));
        Assert.That(result.Pack!.Signals[0].Module, Is.EqualTo(module));
    }

    [TestCase("780", "788", "")]
    [TestCase("18DA53F1", "18DAF153", "")]
    [TestCase("18DAB0F1", "18DAF1B0", "")]
    [TestCase("7DF", "7E8", "")]
    [TestCase("7E0", "7E9", "")]
    [TestCase("7E0", "", "")]
    [TestCase("xyz", "7E8", "")]
    [TestCase("7E0", "7E8", ",\"extendedAddress\":\"2A\"")]
    [TestCase("18DA10F1", "18DAF111", "")]
    [TestCase("18DA10E5", "18DAE510", ",\"testerAddress\":\"E5\"")]
    [TestCase("18DA10E0", "18DAE010", "")]
    public void AnAddressThatIsExcludedOrWrongMakesTheDefinitionInvalid(string tx, string rx, string more) =>
        Assert.That(Load(Signal("test.a", "1000", extra: At(tx, rx, more))).IsValid, Is.False);

    [TestCase("22", "F190")]
    [TestCase("22", "F802")]
    [TestCase("2E", "1000")]
    public void ADefinitionCannotNameTheVehicleNumberOrAWrite(string service, string did) =>
        Assert.That(Load(Signal("test.a", did, service: service)).IsValid, Is.False);

    private static string? Refusal(string tx, string rx, string payload, byte? extended = null) =>
        EnhancedReadGuard.Refusal(new EnhancedTarget(tx, rx, extended), Convert.FromHexString(payload));

    [TestCase("7E0", "7E8", "1901FF")]
    [TestCase("7E0", "7E8", "1902FF")]
    [TestCase("7E0", "7E8", "1904010013FF")]
    [TestCase("7E0", "7E8", "1906010013FF")]
    [TestCase("7E0", "7E8", "190A")]
    [TestCase("7E0", "7E8", "1942330800")]
    [TestCase("7E0", "7E8", "195533")]
    [TestCase("7E0", "7E8", "2101")]
    [TestCase("7E0", "7E8", "221000")]
    public void OnlyTheseReadsAreAllowed(string tx, string rx, string payload) =>
        Assert.That(Refusal(tx, rx, payload), Is.Null);

    [TestCase("780", "788", "221000")]
    [TestCase("18DA53F1", "18DAF153", "221000")]
    [TestCase("18DAB0F1", "18DAF1B0", "221000")]
    [TestCase("7E0", "7E8", "22F190")]
    [TestCase("7E0", "7E8", "22F802")]
    [TestCase("7E0", "7E8", "22100010")]
    [TestCase("7E0", "7E8", "1902")]
    [TestCase("7E0", "7E8", "1982FF")]
    [TestCase("7E0", "7E8", "1903")]
    [TestCase("7E0", "7E8", "04")]
    [TestCase("7E0", "7E8", "1002")]
    [TestCase("7E0", "7E8", "1101")]
    [TestCase("7E0", "7E8", "14FFFFFF")]
    [TestCase("7E0", "7E8", "2701")]
    [TestCase("7E0", "7E8", "2801")]
    [TestCase("7E0", "7E8", "2E100000")]
    [TestCase("7E0", "7E8", "2F100003")]
    [TestCase("7E0", "7E8", "31010000")]
    [TestCase("7E0", "7E8", "3400")]
    [TestCase("7E0", "7E8", "3601")]
    [TestCase("7E0", "7E8", "3701")]
    [TestCase("7E0", "7E8", "3B9000")]
    [TestCase("7E0", "7E8", "3D00")]
    [TestCase("7E0", "7E8", "8502")]
    public void EverythingElseIsRefused(string tx, string rx, string payload) =>
        Assert.That(Refusal(tx, rx, payload), Is.Not.Null);

    [Test]
    public void ADefinitionNeedsLevelTwoBeforeItIsAsked()
    {
        VehicleDefinitionPack pack = Load(Signal("test.a", "1000", level: 1), Signal("test.b", "1001", level: 2)).Pack!;

        Assert.That(EnhancedReadGuard.MayBeAsked(pack.Signals[0]), Is.False);
        Assert.That(EnhancedReadGuard.MayBeAsked(pack.Signals[1]), Is.True);
        Assert.That(EnhancedReadGuard.MayBeAsked(pack.Signals[1] with { Level = 0 }), Is.False);
    }

    [Test]
    public void TwoTimeoutsInARowStopOneModuleOnly()
    {
        var quarantine = new EnhancedEcuQuarantine();
        quarantine.TimedOut("7E8");
        quarantine.Answered("7E8");
        quarantine.TimedOut("7E8");
        Assert.That(quarantine.Allows("7E8", [0x22, 0x10, 0x00]), Is.True);

        quarantine.TimedOut("7E8");
        quarantine.Answered("7E8");

        Assert.That(quarantine.Allows("7E8", [0x22, 0x10, 0x00]), Is.False);
        Assert.That(quarantine.Allows("758:2A", [0x22, 0x10, 0x00]), Is.True);
    }

    [TestCase(0x11, false, false)]
    [TestCase(0x12, false, true)]
    [TestCase(0x31, false, true)]
    [TestCase(0x33, false, true)]
    [TestCase(0x34, false, true)]
    [TestCase(0x22, true, true)]
    public void ARefusedQuestionIsNotAskedAgain(int code, bool again, bool otherQuestion)
    {
        var quarantine = new EnhancedEcuQuarantine();

        quarantine.Refused("7E8", [0x22, 0x10, 0x00], (byte)code);

        Assert.That(quarantine.Allows("7E8", [0x22, 0x10, 0x00]), Is.EqualTo(again));
        Assert.That(quarantine.Allows("7E8", [0x22, 0x10, 0x01]), Is.EqualTo(otherQuestion));
    }

    [Test]
    public void ARepliesWithAnExtraAddressByteArePutTogetherForEachModule()
    {
        IReadOnlyList<ExtendedIsoTpReply> replies = IsoTpExtendedReassembler.Reassemble(
        [
            "758 2A 10 0A 61 01 11 22 33",
            "758 40 03 61 01 55",
            "758 2A 21 44 55 66 77 88",
        ]);

        Assert.That(
            string.Join("; ", replies.Select(static r => $"{r.Module}={Convert.ToHexString(r.Payload.AsSpan())}{r.Error}")),
            Is.EqualTo("758:2A=61011122334455667788; 758:40=610155"));
    }

    [Test]
    public void ACutOffReplyWithAnExtraAddressByteIsAnError()
    {
        ExtendedIsoTpReply reply = IsoTpExtendedReassembler.Reassemble(["758 2A 10 14 61 01 11 22"]).Single();

        Assert.That(reply.Error, Is.Not.Null);
        Assert.That(reply.Payload, Is.Empty);
    }

    [Test]
    public void ALongBlockGivesSeveralValuesAndOnlyForItsOwnModule()
    {
        string engine = At("18DA10F1", "18DAF110");
        VehicleDefinitionPack pack = Load(
            Signal("test.rpm", "2610", 0, 2, 54, engine, unit: "rpm"),
            Signal("test.map", "2610", 2, 1, 54, engine, unit: "kPa"),
            Signal("test.ect", "2610", 3, 1, 54, engine, unit: "degC"),
            Signal("test.iat", "2610", 4, 1, 54, engine, unit: "degC"),
            Signal("test.other", "2610", 0, 1, 1, At("18DA28F1", "18DAF128"))).Pack!;
        string block = "622610" + "0BB8" + "65" + "5A" + "19" + new string('0', 98);

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            Car, null,
            [new DiagnosticResponseEnvelope("18DAF110", 0x22, block, ExpectedIdentifier16: 0x2610)],
            vehicleDefinition: pack);

        Assert.That(
            string.Join("; ", report.DecodedMeasurements.Select(static m => $"{m.SignalId}={m.Value!.Value.Mantissa}")),
            Is.EqualTo("test.rpm=3000; test.map=101; test.ect=90; test.iat=25"));
    }

    [Test]
    public void TurbineSpeedReadFromTheEngineModuleGivesConverterSlip()
    {
        VehicleDefinitionPack pack = Load(
            Signal("transmission.turbine_speed", "1001", 0, 2, 2, At("7E0", "7E8"), unit: "rpm")).Pack!;
        static DiagnosticResponseEnvelope Reply(byte service, string hex, long ticks, ushort? did = null) => new(
            "7E8", service, hex, ExpectedIdentifier16: did,
            EvidenceReference: new DiagnosticEvidenceReference("s", ticks, 1, ticks, ticks, "7E8", hex, false));

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            Car, null,
            [Reply(0x01, "410C2EE0", 1000), Reply(0x22, "6210010AF0", 1001, 0x1001)],
            clockSegments: [new OpenVehicleLab.Core.Time.ClockSegment(1, "test", "monotonic", 1000)],
            vehicleDefinition: pack);

        DerivedSignalSample slip = report.DerivedSignals!.Samples.Single(static s => s.SignalId == DerivedSignalCatalog.TorqueConverterSlip);
        Assert.That(slip.Value, Is.EqualTo(200m), slip.NotAssessedReason);
    }
}
