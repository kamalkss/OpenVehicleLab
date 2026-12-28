using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Tests.Testing;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class VehicleDefinitionAndEnhancedUdsTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ovl-vehdef-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    public void SyntheticFixtureFileValidatesCleanlyAndEvaluatesApplicabilityExplicitly()
    {
        string repoRoot = TestPaths.FindRepositoryRoot();
        string defPath = Path.Combine(repoRoot, "fixtures", "synthetic", "diagnostics-v1", "synthetic_demo_vehicle_def.v1.json");
        VehicleApplicabilityProfile matchingProfile = SyntheticEnhancedDiagnosticSource.CreateSyntheticVehicleProfile();

        VehicleDefinitionValidationResult match = VehicleDefinitionLoader.LoadFromFile(defPath, matchingProfile);
        Assert.That(match.IsValid, Is.True, string.Join("; ", match.Errors));
        Assert.That(match.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.CandidateApplicable));
        Assert.That(VehicleDefinitionEvaluator.AllowsDecoding(match.ApplicabilityStatus), Is.True);
        Assert.That(match.Pack!.Signals, Has.Length.EqualTo(2));

        // Unknown vehicle profile -> InsufficientVehicleInfo (must NOT allow decoding)
        VehicleDefinitionValidationResult unknownVeh = VehicleDefinitionLoader.LoadFromFile(defPath, VehicleApplicabilityProfile.Unknown);
        Assert.That(unknownVeh.IsValid, Is.True);
        Assert.That(unknownVeh.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.InsufficientVehicleInfo));
        Assert.That(VehicleDefinitionEvaluator.AllowsDecoding(unknownVeh.ApplicabilityStatus), Is.False);

        // Incompatible vehicle (Lexus IS250 vs Synthetic pack) -> Incompatible (must NOT allow decoding)
        var lexus = new VehicleApplicabilityProfile(
            "uk-2011-lexus-is250",
            "1.0",
            manufacturer: "Lexus",
            model: "IS250",
            modelYear: 2011,
            market: "UK",
            engine: "4GR-FSE");
        VehicleDefinitionValidationResult mismatch = VehicleDefinitionLoader.LoadFromFile(defPath, lexus);
        Assert.That(mismatch.IsValid, Is.True);
        Assert.That(mismatch.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.Incompatible));
        Assert.That(VehicleDefinitionEvaluator.AllowsDecoding(mismatch.ApplicabilityStatus), Is.False);

        // Self-attested "Verified" pack + checked profile MUST NOT become VerifiedApplicable without independent verification
        VehicleDefinitionPack verifiedPack = match.Pack with
        {
            VerificationStatus = VehicleDefinitionVerificationStatus.Verified,
        };
        var verifiedProfile = new VehicleApplicabilityProfile(
            matchingProfile.ProfileId,
            matchingProfile.ProfileVersion,
            matchingProfile.Manufacturer,
            matchingProfile.Model,
            matchingProfile.ModelYear,
            matchingProfile.Market,
            matchingProfile.Engine,
            matchingProfile.Transmission,
            matchingProfile.EcuIdentity,
            matchingProfile.Calibration,
            matchingProfile.DiagnosticProtocol,
            isVerified: true);
        VehicleDefinitionValidationResult selfAttested = VehicleDefinitionEvaluator.Evaluate(verifiedPack, verifiedProfile);
        Assert.That(selfAttested.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.CandidateApplicable));

        VehicleDefinitionValidationResult verified = VehicleDefinitionEvaluator.Evaluate(verifiedPack, verifiedProfile, independentlyVerified: true);
        Assert.That(verified.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.VerifiedApplicable));
    }

    [Test]
    public void InvalidDefinitionsAreRejectedForBadVersionDuplicateIdsBoundsOverflowUnitAndExampleMismatch()
    {
        // Bad version + wrong expectedExample value
        VehicleDefinitionPack badPack = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack() with
        {
            FormatVersion = "ovl.vehicle-def.v99",
        };
        VehicleDefinitionValidationResult badVersion = VehicleDefinitionLoader.ValidatePack(badPack);
        Assert.That(badVersion.IsValid, Is.False);
        Assert.That(badVersion.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.InvalidDefinition));

        // Duplicate signal ID & overlapping layout
        VehicleSignalDefinition first = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack().Signals[0];
        VehicleDefinitionPack dupPack = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack() with
        {
            Signals = [first, first],
        };
        VehicleDefinitionValidationResult dupResult = VehicleDefinitionLoader.ValidatePack(dupPack);
        Assert.That(dupResult.IsValid, Is.False);
        Assert.That(dupResult.Errors, Has.Some.Contains("Duplicate signalId"));

        // Invalid unit, byte length, overflow, and wrong example expectation
        VehicleSignalDefinition brokenSig = first with
        {
            ByteOffset = 2, // overflows ExpectedMinPayloadBytes=2
            ByteLength = 3, // unsupported byteLength
            Unit = "bananas",
            ExpectedExamples = [new("621001007D", 999.0m)],
        };
        VehicleDefinitionPack brokenPack = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack() with
        {
            Signals = [brokenSig],
        };
        VehicleDefinitionValidationResult brokenResult = VehicleDefinitionLoader.ValidatePack(brokenPack);
        Assert.That(brokenResult.IsValid, Is.False);
        Assert.That(brokenResult.Errors, Has.Some.Contains("byteLength"));
        Assert.That(brokenResult.Errors, Has.Some.Contains("unit"));

        // Linear scaling overflow
        VehicleSignalDefinition overflowSig = first with
        {
            Scale = 1_000_000_000_000_000_000_000m,
            ExpectedExamples = [],
        };
        VehicleDefinitionValidationResult overflowRes = VehicleDefinitionLoader.ValidatePack(
            SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack() with { Signals = [overflowSig] });
        Assert.That(overflowRes.IsValid, Is.False);
        Assert.That(overflowRes.Errors, Has.Some.Contains("overflow").IgnoreCase);

        // Wrong expectedExample
        VehicleSignalDefinition wrongExampleSig = first with
        {
            ExpectedExamples = [new("621001007D", 99.9m)],
        };
        VehicleDefinitionValidationResult exampleRes = VehicleDefinitionLoader.ValidatePack(
            SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack() with { Signals = [wrongExampleSig] });
        Assert.That(exampleRes.IsValid, Is.False);
        Assert.That(exampleRes.Errors, Has.Some.Contains("expected 99.9"));
    }

    [Test]
    public void UdsReadDataByIdentifierDecodesByteOrderScalingSignBlocksIncompatibleAndDetectsMismatch()
    {
        // Pack with LittleEndian unsigned bitfield & offset + BigEndian signed
        var lePack = new VehicleDefinitionPack(
            VehicleDefinitionPack.SupportedFormatVersion,
            "ovl.test.endian-bitfield",
            "1.0",
            "OpenVehicleLab Synthetic",
            "TestCar",
            null,
            2020,
            2022,
            "UK",
            "TEST-20",
            "7E0",
            null,
            "UDS",
            VehicleDefinitionVerificationStatus.Verified,
            "Invented for this test",
            [
                new VehicleSignalDefinition(
                    "uds.le_pressure",
                    "LE Pressure",
                    "Fuel Delivery & Injection",
                    0x22,
                    0x2001,
                    ExpectedMinPayloadBytes: 2,
                    ByteOffset: 0,
                    ByteLength: 2,
                    BitOffset: null,
                    BitLength: null,
                    IsSigned: false,
                    VehicleSignalByteOrder.LittleEndian,
                    Scale: 0.5m,
                    Offset: -10m,
                    Unit: "kPa",
                    SourceReference: "Synthetic LE spec",
                    VehicleDefinitionVerificationStatus.Verified,
                    [new("6220016400", 40m)]) { Level = 3 }, // raw LE 0x0064 = 100 -> 100*0.5 - 10 = 40.0
                new VehicleSignalDefinition(
                    "uds.bit_status_val",
                    "Masked Nib",
                    "Engine & Combustion",
                    0x22,
                    0x2002,
                    ExpectedMinPayloadBytes: 1,
                    ByteOffset: 0,
                    ByteLength: 1,
                    BitOffset: 2,
                    BitLength: 4,
                    IsSigned: true,
                    VehicleSignalByteOrder.BigEndian,
                    Scale: 1m,
                    Offset: 0m,
                    Unit: "count",
                    SourceReference: "Synthetic bitfield spec",
                    VehicleDefinitionVerificationStatus.Verified,
                    [new("622002BC", -1m)]) { Level = 3 }, // 0xBC >> 2 = 0x2F & 0xF = 0xF (-1 signed 4-bit)
            ]);

        var prof = new VehicleApplicabilityProfile(
            "test-car",
            "1.0",
            "OpenVehicleLab Synthetic",
            "TestCar",
            2021,
            "UK",
            "TEST-20",
            null,
            "7E0",
            null,
            "UDS",
            isVerified: true);

        VehicleDefinitionValidationResult valRes = VehicleDefinitionEvaluator.Evaluate(lePack, prof, independentlyVerified: true);
        Assert.That(valRes.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.VerifiedApplicable));

        // 1. Valid LittleEndian decode
        ImmutableArray<DecodedDiagnosticMeasurement> okLe = UdsEnhancedDecoder.DecodeReadDataByIdentifier(
            [0x62, 0x20, 0x01, 0x64, 0x00],
            "7E0",
            expectedIdentifier16: 0x2001,
            valRes);
        Assert.That(okLe, Has.Length.EqualTo(1));
        Assert.That(okLe[0].Validity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(okLe[0].Value, Is.EqualTo(new FixedPointValue(400, -1)));

        // 2. DID mismatch -> UnrelatedResponse
        ImmutableArray<DecodedDiagnosticMeasurement> didMismatch = UdsEnhancedDecoder.DecodeReadDataByIdentifier(
            [0x62, 0x20, 0x02, 0xBC],
            "7E0",
            expectedIdentifier16: 0x2001,
            valRes);
        Assert.That(didMismatch[0].QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(didMismatch[0].Value, Is.Null);

        // 3. Incompatible pack refuses authoritative decode
        var wrongModelProfile = new VehicleApplicabilityProfile(
            prof.ProfileId,
            prof.ProfileVersion,
            prof.Manufacturer,
            "WrongModel",
            prof.ModelYear,
            prof.Market,
            prof.Engine,
            prof.Transmission,
            prof.EcuIdentity,
            prof.Calibration,
            prof.DiagnosticProtocol,
            isVerified: true);
        VehicleDefinitionValidationResult incompatible = VehicleDefinitionEvaluator.Evaluate(lePack, wrongModelProfile);
        ImmutableArray<DecodedDiagnosticMeasurement> blocked = UdsEnhancedDecoder.DecodeReadDataByIdentifier(
            [0x62, 0x20, 0x01, 0x64, 0x00],
            "7E0",
            expectedIdentifier16: 0x2001,
            incompatible);
        Assert.That(blocked[0].Value, Is.Null);
        Assert.That(blocked[0].FailureReason, Does.Contain("Incompatible"));

        // 4. Negative response 0x7F 0x22 0x31
        ImmutableArray<DecodedDiagnosticMeasurement> neg = UdsEnhancedDecoder.DecodeReadDataByIdentifier(
            [0x7F, 0x22, 0x31],
            "7E0",
            expectedIdentifier16: 0x2001,
            valRes);
        Assert.That(neg[0].QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnsupportedOperation));
        Assert.That(neg[0].Value, Is.Null);
    }

    [Test]
    public void UdsReadDtcInformationHandlesEmptyNegativeMalformedUnsupportedBitsAndUnfamiliarThreeByteCodes()
    {
        // Positive 0x19 02 response with P0171 (01 71 00 09) + unfamiliar 3-byte OEM code (12 34 56 88) under mask 0x0F
        byte[] payload = [0x59, 0x02, 0x0F, 0x01, 0x71, 0x00, 0x09, 0x12, 0x34, 0x56, 0x88];
        ObdDtcParseResult parsed = UdsEnhancedDecoder.ParseReadDtcInformation(payload, "7E8", expectedSubFunction: 0x02);
        Assert.That(parsed.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(parsed.Codes, Has.Length.EqualTo(2));

        Assert.That(parsed.Codes[0].DisplayCode, Is.EqualTo("P0171"));
        Assert.That(parsed.Codes[0].Namespace, Is.EqualTo(DtcNamespace.SaeJ2012Standard));
        Assert.That(parsed.Codes[0].StatusAvailabilityMask, Is.EqualTo(0x0F));
        Assert.That(parsed.Codes[0].UnsupportedStatusBitsNote, Is.Null);

        // A maker's code with a failure type byte is written in full and stays the maker's own, never a generic code
        Assert.That(parsed.Codes[1].DisplayCode, Is.EqualTo("P1234-56"));
        Assert.That(parsed.Codes[1].Namespace, Is.EqualTo(DtcNamespace.ManufacturerSpecific));
        Assert.That(parsed.Codes[1].StatusCategory, Is.EqualTo(DtcStatusCategory.Stored));
        Assert.That(parsed.Codes[1].UnsupportedStatusBitsNote, Does.Contain("0x80"));

        // Zero DTCs vs negative vs malformed
        ObdDtcParseResult zeroDtcs = UdsEnhancedDecoder.ParseReadDtcInformation([0x59, 0x02, 0xFF], "7E8", 0x02);
        Assert.That(zeroDtcs.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(zeroDtcs.Codes, Is.Empty);

        ObdDtcParseResult negative = UdsEnhancedDecoder.ParseReadDtcInformation([0x7F, 0x19, 0x22], "7E8", 0x02);
        Assert.That(negative.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.NegativeResponse));

        ObdDtcParseResult malformedLen = UdsEnhancedDecoder.ParseReadDtcInformation([0x59, 0x02, 0xFF, 0x01, 0x71], "7E8", 0x02);
        Assert.That(malformedLen.IsMalformed, Is.True);
        Assert.That(malformedLen.QueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
    }

    [Test]
    public void GuidedInvestigationLinksSignalsAcrossObdUdsAndPersistsStrictlyByKey()
    {
        VehicleDefinitionPack synthPack = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack();
        VehicleApplicabilityProfile synthProfile = SyntheticEnhancedDiagnosticSource.CreateSyntheticVehicleProfile();

        var responses = new[]
        {
            new DiagnosticResponseEnvelope("7E8", 0x19, "5902FF0171000912345608", ExpectedSubFunction: 0x02, EcuVerification: ProvenanceVerification.SyntheticDeclared),
            new DiagnosticResponseEnvelope("7E8", 0x01, "410C0C80", ExpectedParameterId: 0x0C, EcuVerification: ProvenanceVerification.SyntheticDeclared),
            new DiagnosticResponseEnvelope("7E8", 0x01, "410698", ExpectedParameterId: 0x06, EcuVerification: ProvenanceVerification.SyntheticDeclared),
            new DiagnosticResponseEnvelope("7E8", 0x22, "621001007D", ExpectedIdentifier16: 0x1001, EcuVerification: ProvenanceVerification.SyntheticDeclared),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            synthProfile,
            manualDtcs: null,
            responses,
            sessionId: "sess-uds-01",
            evidenceDigest: null,
            vehicleDefinition: synthPack);

        ParsedDiagnosticTroubleCode p0171 = report.ReportedDtcs.Single(static d => d.DisplayCode == "P0171");
        GuidedInvestigationEvaluation eval = GuidedInvestigationEvaluator.Evaluate(p0171, report);

        Assert.That(eval.AvailableMeasurements, Has.Some.Contains("Engine speed"));
        Assert.That(eval.AvailableMeasurements, Has.Some.Contains("Vvt Intake Cam Actual"));
        Assert.That(eval.MissingMeasurements, Has.Some.Contains("obd.maf_air_flow"));
        Assert.That(eval.ExternalChecksRequired, Has.Some.Contains("smoke"));
        Assert.That(eval.ExplicitLimitations, Has.Some.Contains("NOT confirmation"));

        // Check RecordKind.SyntheticSample provenance differentiation (Generator vs FileImport)
        DiagnosticInvestigationReport sampleReport = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses: null,
            importedMeasurements:
            [
                new ImportedMeasurementObservation("obd.engine_speed", "rpm", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(800, 0), 1, 1, 0, 1, "generator/sample", EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared),
                new ImportedMeasurementObservation("obd.coolant_temp", "degC", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(85, 0), 2, 1, 0, 2, "import/csv", EvidenceOrigin.Physical, AcquisitionMethod.FileImport, ProvenanceVerification.Unverified),
            ]);
        var catalog = DiagnosticSensorCatalogBuilder.Build(sampleReport);
        Assert.That(catalog.Single(r => r.SignalId == "obd.engine_speed" && r.ServiceId == 0xFE).EcuVerificationDisplay, Is.EqualTo("SyntheticDeclared (Generator)"));
        Assert.That(catalog.Single(r => r.SignalId == "obd.coolant_temp" && r.ServiceId == 0xFE).EcuVerificationDisplay, Is.EqualTo("Unverified (FileImport)"));

        // LocalGuidedInvestigationStore save, reload, and strict cross-fault/vehicle isolation
        string storePath = Path.Combine(_tempDir, "guided.json");
        var store = new LocalGuidedInvestigationStore(storePath);
        GuidedInvestigationRecord saved = store.Save(new GuidedInvestigationRecord(
            GuidedInvestigationRecord.SupportedFormatVersion,
            "P0171",
            "7E8",
            "sess-uds-01",
            synthProfile.ProfileId,
            "2012 OpenVehicleLab Synthetic Demo Sedan",
            "v1",
            "ovl.synthetic.demo-sedan-syn2500@1.0.0",
            [2, 5],
            [new("mixture.unmetered_air", "Unmetered Air", InvestigationHypothesisStatus.Supported, "Smoke leak observed at intake boot")],
            "Inspect intake boot clamp",
            1,
            string.Empty));

        Assert.That(saved.Revision, Is.EqualTo(1));
        Assert.That(store.FindMatch("P0171", "7E8", "sess-uds-01", synthProfile.ProfileId)?.ConclusionNote, Is.EqualTo("Inspect intake boot clamp"));
        Assert.That(store.FindMatch("P0174", "7E8", "sess-uds-01", synthProfile.ProfileId), Is.Null);
        Assert.That(store.FindMatch("P0171", "7E8", "sess-uds-01", "other-vehicle"), Is.Null);
    }
}
