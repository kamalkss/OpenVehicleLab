using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics.CheckUp;

/// <summary>The check-up says what the car reported and what was not checked, and never that a car is fine.</summary>
[TestFixture]
public sealed partial class CheckUpBuilderTests
{
    private const string NoStoredCodes = "The engine reports no stored codes. Other systems were not checked.";

    private static readonly string[] EngineAndGearbox = ["7E8, usually the engine", "7E9, usually the gearbox"];
    private static readonly string[] FinishedOrNot = ["Finished", "Not finished"];

    [GeneratedRegex(@"\b(healthy|pass(ed)?|perfect|score|good|all clear|no problems?|no faults?|fine|OK)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Verdict();

    [GeneratedRegex(@"\b(obd|calc)\.[a-z]|\bPID\b|\bDTC\b|\bECU\b|0x")]
    private static partial Regex Jargon();

    [Test]
    public void AFaultSaysItsStateMeaningAndNextSteps()
    {
        CheckUpItem fault = new Car()
            .Reply("7E8", 3, null, "4301" + "0301").Reply("7E8", 7, null, "4701" + "0301").Reply("7E9", 0x0A, null, "4A01" + "0700")
            .Section(CheckUpTopic.Faults).Items[0];
        DiagnosticKnowledgeEntry known = CarKnowledge.General.Lookup("P0301", DtcNamespace.SaeJ2012Standard)!;

        Assert.Multiple(() =>
        {
            Assert.That(fault.Title, Is.EqualTo("P0301: " + known.Title));
            Assert.That(fault.State, Is.EqualTo("Stored and pending"));
            Assert.That(fault.Text, Is.EqualTo(known.Summary));
            Assert.That(fault.Module, Is.EqualTo("7E8, usually the engine"));
            Assert.That(fault.LookAtNext, Is.Not.Empty.And.SubsetOf(known.RecommendedInvestigations));
            Assert.That(fault.Warning, Is.EqualTo(known.SafetyImplications[0]));
            Assert.That(fault.Tone, Is.EqualTo(CheckUpTone.Attention));
            Assert.That((fault.Place, fault.Subject), Is.EqualTo((CheckUpPlace.Fault, "P0301")));
        });
    }

    [Test]
    public void TheSameCodeFromTwoModulesStaysApart()
    {
        CheckUpSection faults = new Car().Reply("7E8", 3, null, "43010301").Reply("7E9", 3, null, "43010301").Section(CheckUpTopic.Faults);

        Assert.That(faults.Items.Select(static i => i.Module), Is.EqualTo(EngineAndGearbox));
        Assert.That(faults.Summary, Is.EqualTo("The car reports 2 fault codes."));
    }

    [Test]
    public void ACodeTypedByHandIsNotCalledAReportOfTheCar()
    {
        CheckUpSection faults = new Car().Typed("P0171").Reply("7E8", 3, null, "4300").Section(CheckUpTopic.Faults);

        Assert.That(faults.Summary, Is.EqualTo(NoStoredCodes));
        Assert.That(faults.Items.Single().State, Is.EqualTo("Typed in by you, not reported by the car"));
    }

    [Test]
    public void NoCodesIsSaidOnlyWhenTheStoredCodesWereReallyRead()
    {
        string all = new Car().Reply("7E8", 3, null, "4300").Section(CheckUpTopic.Faults).Summary;
        string none = new Car().Section(CheckUpTopic.Faults).Summary;
        string silent = new Car().Silent(3).Section(CheckUpTopic.Faults).Summary;
        string damaged = new Car().Reply("7E8", 3, null, "430101").Section(CheckUpTopic.Faults).Summary;
        string partly = new Car().Reply("7E8", 3, null, "4300").Reply("7E9", 3, null, "430101").Section(CheckUpTopic.Faults).Summary;

        Assert.Multiple(() =>
        {
            Assert.That(all, Is.EqualTo(NoStoredCodes));
            Assert.That(none, Does.Contain("not asked"));
            Assert.That(silent, Does.Contain("no answer"));
            Assert.That(damaged, Does.Contain("damaged"));
            Assert.That(partly, Does.Contain("damaged"));
            Assert.That(new[] { none, silent, damaged, partly }, Has.None.Contains(NoStoredCodes));
        });
    }

    [Test]
    public void TheWarningLampAndTheCarsOwnTestsAreInWords()
    {
        CheckUpItem on = new Car().Reply("7E8", 1, 0x01, "410181076504").Section(CheckUpTopic.WarningLight).Items.Single();
        CheckUpItem off = new Car().Reply("7E8", 1, 0x01, "410100076500").Section(CheckUpTopic.WarningLight).Items.Single();

        Assert.Multiple(() =>
        {
            Assert.That(on.Title, Is.EqualTo("Engine warning light: ON"));
            Assert.That(on.Tone, Is.EqualTo(CheckUpTone.Attention));
            Assert.That(on.Text, Does.Contain("1 stored code"));
            Assert.That(on.Rows.Select(static r => r.Name), Is.EqualTo(FinishedOrNot));
            Assert.That(on.Rows[1].Value, Is.EqualTo("Evaporative system"));
            Assert.That(on.LookAtNext, Has.Some.Contains("drive"));
            Assert.That(off.Title, Is.EqualTo("Engine warning light: off"));
            Assert.That(off.Tone, Is.EqualTo(CheckUpTone.Plain));
            Assert.That(off.Rows[1].Value, Is.EqualTo("none"));
        });
    }

    [Test]
    public void AFreezeFrameStandsBesideTheLiveValues()
    {
        CheckUpItem frame = new Car()
            .Reply("7E8", 3, null, "43010301").Reply("7E8", 2, 0x02, "4202000301", 0).Reply("7E8", 2, 0x05, "42050050", 0).Reply("7E8", 2, 0x0C, "420C000C80", 0)
            .Reply("7E8", 1, 0x05, "41055A").Reply("7E8", 1, 0x05, "41055C").Reply("7E9", 1, 0x0C, "410C1000")
            .Section(CheckUpTopic.FreezeFrame).Items.Single();

        Assert.Multiple(() =>
        {
            Assert.That(frame.Title, Is.EqualTo("Stored with P0301"));
            Assert.That(frame.Rows[0], Is.EqualTo(new CheckUpRow("Coolant temperature", "40 degC", "50 to 52 degC")));
            Assert.That(frame.Rows[1], Is.EqualTo(new CheckUpRow("Engine speed", "800 rpm", "not in this recording")), "another module's speed is not compared");
        });
    }

    [Test]
    public void WithoutAFreezeFrameTheReasonIsGiven()
    {
        string noCode = new Car().Reply("7E8", 3, null, "4300").Section(CheckUpTopic.FreezeFrame).Summary;
        string silent = new Car().Reply("7E8", 3, null, "43010301").Silent(2, 0x02).Section(CheckUpTopic.FreezeFrame).Summary;

        Assert.That(noCode, Does.Contain("not asked").And.Contain("no stored code"));
        Assert.That(silent, Does.Contain("no answer"));
    }

    [Test]
    public void SelfTestsShowTheCarsLimitAndThoseOutsideComeFirst()
    {
        CheckUpSection tests = new Car()
            .Reply("7E8", 6, 0x01, "46" + "01810A" + "0064" + "0000" + "00C8" + "01820A" + "012C" + "0000" + "00C8")
            .Reply("7E8", 6, 0xA2, "46" + "A20B24" + "0005" + "0000" + "FFFF")
            .Section(CheckUpTopic.SelfTests);

        Assert.Multiple(() =>
        {
            Assert.That(tests.Items[0].Title, Does.StartWith("Outside the car's own limit"));
            Assert.That(tests.Items[0].Rows[0].Value, Does.Contain("36.6 mV").And.Contain("above the highest by 12.2 mV"));
            Assert.That(tests.Items[0].Tone, Is.EqualTo(CheckUpTone.Attention));
            CheckUpItem counted = tests.Items.Single(static i => i.Title == "Counted, with no limit");
            Assert.That(counted.Rows.Single().Name, Is.EqualTo("Misfires, cylinder 1 (10-drive average)"));
            Assert.That(counted.Rows.Single().Value, Is.EqualTo("5 count: the car gives no limit"));
            Assert.That(tests.Items.Single(static i => i.Title == "Inside the car's own limits").Rows.Select(static r => r.Name),
                Has.None.Contains("Misfires"));
        });
    }

    [Test]
    public void ASelfTestCloseToItsLimitStandsOutWithItsName()
    {
        CheckUpSection tests = new Car()
            .Reply("7E8", 6, 0x21, "46" + "21A905" + "1B3A" + "1AFE" + "FFFF")
            .Reply("7E8", 6, 0x22, "46" + "22A905" + "2000" + "1AFE" + "FFFF")
            .Section(CheckUpTopic.SelfTests);

        Assert.Multiple(() =>
        {
            CheckUpItem close = tests.Items.Single(static i => i.Title == "Inside, but close to a limit");
            Assert.That(close.Rows.Single().Name, Is.EqualTo("Catalyst monitor bank 1: test A9 (manufacturer test)"));
            Assert.That(close.Rows.Single().Value, Does.Contain("close to the limit"));
            Assert.That(tests.Items.Single(static i => i.Title == "Inside the car's own limits").Rows.Single().Name, Does.StartWith("Catalyst monitor bank 2"));
        });
    }

    // Only an EOBD car (PID 1C = 6) may leave out permanent codes; silence from any other car stays "no answer".
    [TestCase("411C06", null, "Not supported by this car (EOBD)")]
    [TestCase("411C06", "7F0A11", "Not supported by this car (EOBD)")]
    [TestCase("411C01", null, "asked, but no answer")]
    [TestCase("411C07", null, "asked, but no answer")]
    [TestCase("411C01", "7F0A11", "the car says it does not offer this")]
    public void PermanentCodesAreReportedHonestlyForAnEobdCar(string standard, string? permanent, string expected)
    {
        Car car = new Car().Reply("7E8", 1, 0x1C, standard).Reply("7E8", 3, null, "4300").Reply("7E8", 7, null, "4700");
        car = permanent is null ? car.Silent(0x0A) : car.Reply("7E8", 0x0A, null, permanent);

        CheckUpItem codes = car.Section(CheckUpTopic.NotChecked).Items.Single(static i => i.Title == "Fault codes");

        Assert.That(codes.Rows.Single(), Is.EqualTo(new CheckUpRow("Permanent codes", expected)));
        Assert.That(codes.LookAtNext.IsDefaultOrEmpty, Is.EqualTo(expected.EndsWith("(EOBD)", StringComparison.Ordinal)));
    }

    [TestCase("7E8", "Voltage at the engine computer")]
    [TestCase("7E9", "Voltage at the gearbox computer")]
    [TestCase("18DAF11E", "Voltage at the gearbox computer")]
    [TestCase("7EA", "Voltage at module 7EA")]
    public void VoltageNamesTheModuleThatReportedIt(string ecu, string title) =>
        Assert.That(new Car().Reply(ecu, 1, 0x42, "414230D4").Section(CheckUpTopic.Battery).Items.Single().Title, Is.EqualTo(title));

    [Test]
    public void OnlyValuesTheAppCannotExplainAreCountedAndTheyAreNumbered()
    {
        CheckUpSection section = new Car()
            .Reply("7E8", 1, 0x00, "410000000810").Reply("7E8", 1, 0x60, "416008000000")
            .Reply("7E8", 1, 0x15, "411564FF").Reply("7E8", 1, 0x1C, "411C06")
            .Section(CheckUpTopic.NotChecked);

        CheckUpRow row = section.Items.Single(static i => i.Title == "Sensors").Rows.Single(static r => r.Name == "Sensors: this app cannot explain them");
        Assert.That(row.Value, Is.EqualTo("1 value (number 65)"));
    }

    [Test]
    public void ASelfTestThatDidNotRunIsNotAResult()
    {
        CheckUpSection tests = new Car().Reply("7E8", 6, 0x01, "46" + "01810A" + "0000" + "0000" + "0000").Section(CheckUpTopic.SelfTests);

        Assert.That(tests.Items.Single().Title, Is.EqualTo("Not run, or without a result"));
        Assert.That(tests.Items.Single().Tone, Is.EqualTo(CheckUpTone.NotChecked));
    }

    [Test]
    public void VoltageIsSplitByWhetherTheEngineTurned()
    {
        CheckUpSection battery = new Car()
            .At(0).Reply("7E8", 1, 0x0C, "410C0000").At(1).Reply("7E8", 1, 0x42, "414230D4")
            .At(15).Reply("7E8", 1, 0x42, "41423138")
            .At(35).Reply("7E8", 1, 0x0C, "410C0C80").At(36).Reply("7E8", 1, 0x42, "4142372D").At(37).Reply("7E8", 1, 0x42, "41423791")
            .Section(CheckUpTopic.Battery);

        Assert.Multiple(() =>
        {
            Assert.That(battery.Items.Single().Rows, Is.EqualTo(new[]
            {
                new CheckUpRow("Engine off", "12.5 V"),
                new CheckUpRow("Engine running", "14.125 to 14.225 V"),
                new CheckUpRow("Engine state not known", "12.6 V"),
            }));
            Assert.That(battery.Items.Single().Text, Does.Contain("no cited limit"));
            Assert.That((battery.Items.Single().Place, battery.Items.Single().Subject), Is.EqualTo((CheckUpPlace.Sensor, "obd.control_module_voltage")));
        });
    }

    [Test]
    public void WhatWasNotCheckedIsGroupedByReason()
    {
        CheckUpSection missing = new Car()
            .Reply("7E8", 1, 0x00, "410018180000") // offers 04, 05, 0C and 0D only
            .Reply("7E8", 1, 0x05, "41055A").Silent(1, 0x0C).Reply("7E8", 1, 0x04, "4104")
            .Reply("7E8", 3, null, "4300").Reply("7E8", 7, null, "7F0711")
            .Section(CheckUpTopic.NotChecked);
        CheckUpRow[] rows = [.. missing.Items.SelectMany(static i => i.Rows)];
        string Row(string name) => rows.Single(r => r.Name == name).Value;

        Assert.Multiple(() =>
        {
            Assert.That(Row("Pending codes"), Is.EqualTo("the car says it does not offer this"));
            Assert.That(Row("Permanent codes"), Is.EqualTo("not asked"));
            Assert.That(rows.Select(static r => r.Name), Has.None.EqualTo("Stored codes"));
            Assert.That(Row("Sensors: asked, but no answer"), Is.EqualTo("Engine speed"));
            Assert.That(Row("Sensors: the answer was damaged"), Is.EqualTo("Engine load"));
            Assert.That(Row("Sensors: not asked"), Is.EqualTo("Vehicle speed"));
            Assert.That(Row("Sensors: the car does not offer this"), Does.Contain("Ignition timing"));
            Assert.That(Row("Other modules"), Does.Contain("ABS").And.Contain("airbag").And.Contain("not asked"));
            Assert.That(Row("Checks that need a limit"), Does.Contain("off"));
        });
    }

    [Test]
    public void FindingsUsePlainNamesAndKeepOtherExplanations()
    {
        CheckUpItem finding = new Car().Reply("7E8", 1, 0x05, "410500").Section(CheckUpTopic.Findings).Items
            .First(static i => i.Title == "Sensor value at the end of its scale");

        Assert.Multiple(() =>
        {
            Assert.That(finding.Text, Does.StartWith("Coolant temperature was -40 degC"));
            Assert.That(finding.OtherExplanations, Is.Not.Empty);
            Assert.That(finding.LookAtNext, Is.Not.Empty);
            Assert.That(finding.State, Is.EqualTo("Certainty: low"));
            Assert.That(finding.Place, Is.EqualTo(CheckUpPlace.Findings));
        });
    }

    [TestCase("The oxygen sensor on PID 15 was 1.275 V in 4 of 4 readings.", "The oxygen sensor at bank 1, position 2 was 1.275 V in 4 of 4 readings.")]
    [TestCase("The car answered PID 05, 0C, but its own list", "The car answered Coolant temperature, Engine speed, but its own list")]
    [TestCase("PID 4F and PID 50 is not zero", "Largest Values The Car Reports and Largest Air Flow The Car Reports is not zero")]
    [TestCase("obd.engine_speed 800 rpm then, unit 0x82 not known", "Engine speed 800 rpm then, unit 82 not known")]
    [TestCase("PID", "PID")]
    [TestCase("PID ZZ", "PID ZZ")]
    public void InternalNamesBecomeWords(string text, string expected) => Assert.That(PlainWords.From(text), Is.EqualTo(expected));

    [Test]
    public void AnIncompleteOrPartlyAnalysedRecordingSaysSoFirst()
    {
        DiagnosticInvestigationReport report = new Car().Reply("7E8", 3, null, "4300").Report();

        Assert.That(CheckUpBuilder.Build(report, "x", "Complete").Cautions, Is.Empty);
        Assert.That(CheckUpBuilder.Build(report, "x", "Incomplete").Cautions.Single(), Does.StartWith("Not complete"));
        Assert.That(CheckUpBuilder.Build(report with { IsPartialAnalysis = true }, "x", "Complete").Cautions.Single(), Does.StartWith("Only part"));
        Assert.That(
            CheckUpBuilder.Build(report with { ExcludedMalformedAdapterReplyCount = 2 }, "x", "Complete").Cautions.Single(),
            Is.EqualTo("2 damaged adapter replies were kept as raw evidence and excluded from values."));
        Assert.That(CheckUpBuilder.Build(report, "x", "Incomplete").Cautions.Single(), Does.Contain("time limit"));
    }

    [Test]
    public void NoCheckUpGivesAVerdictOrSpeaksInCodes()
    {
        Car[] cars =
        [
            new Car(),
            new Car().Reply("7E8", 3, null, "4300").Reply("7E8", 7, null, "4700").Reply("7E8", 0x0A, null, "4A00").Reply("7E8", 1, 0x01, "410100076500"),
            new Car().Silent(3).Silent(7).Silent(0x0A).Silent(1, 0x01).Silent(1, 0x0C),
            new Car().Reply("7E8", 3, null, "430101").Reply("7E8", 1, 0x01, "4101"),
            new Car().Reply("7E8", 3, null, "4302" + "0301" + "0420").Reply("7E9", 7, null, "4701" + "0700").Reply("7E8", 1, 0x01, "410182076504")
                .Reply("7E8", 1, 0x00, "4100FFFFFFFF").Reply("7E8", 1, 0x05, "410500").Reply("7E8", 1, 0x14, "411450FF")
                .Reply("7E8", 6, 0x01, "46" + "01810A" + "012C" + "0000" + "00C8" + "018282" + "012C" + "0000" + "80C8"),
        ];
        foreach (CheckUpPage page in cars.Select(static c => c.Page()))
        {
            string[] texts = [.. Texts(page)];
            Assert.That(texts.Where(static t => Verdict().IsMatch(t)), Is.Empty);
            Assert.That(texts.Where(static t => Jargon().IsMatch(t)), Is.Empty);
            Assert.That(page.Sections.Select(static s => s.Topic).Where(static t => t != CheckUpTopic.SystemHealth),
                Is.EqualTo(Enum.GetValues<CheckUpTopic>().Where(static t => t is not
                (CheckUpTopic.SystemHealth or CheckUpTopic.LimitsApplied or CheckUpTopic.Bookmarks or CheckUpTopic.Baseline or CheckUpTopic.GuidedTest))),
                "every block is always there, except those that need something handed in");
            Assert.That(page.Sections.Where(static s => s.Items.IsEmpty && s.Summary.Length == 0), Is.Empty, "an empty block says why");
        }
    }

    [Test]
    public void AModuleNameThatIsNotAnAddressIsNeverShown()
    {
        CheckUpPage page = new Car().Reply("PLANTEDVIN1234567", 3, null, "43010301").Page();

        Assert.That(Texts(page), Has.None.Contains("PLANTED").And.Some.Contains("module not named"));
    }

    [Test]
    public async Task ARecordingKeepsWhichReadsWereAnswered()
    {
        await using var source = new SyntheticObdDiagnosticSource();
        var answers = new RecordedAnswers();
        await foreach (Core.Acquisition.SourceEvent item in source.ReadAsync())
        {
            if (item is Core.Acquisition.RawObservationEvent raw && ObdRawEnvelopeV1.TryDecode(raw.Payload, out ObdRawEnvelopeV1? envelope, out _))
            {
                answers.Add(envelope!, RecordKind.RawBytes);
            }
        }

        Assert.Multiple(() =>
        {
            Assert.That(answers.Of(0x01, 0x0C), Is.EqualTo(ReadAnswer.Answered));
            Assert.That(answers.Of(0x03), Is.EqualTo(ReadAnswer.Answered | ReadAnswer.Damaged));
            Assert.That(answers.Of(0x01, 0x33), Is.EqualTo(ReadAnswer.NotOffered));
            Assert.That(answers.Of(0x0A), Is.EqualTo(ReadAnswer.NotAsked));
        });
    }

    private static IEnumerable<string> Texts(CheckUpPage page) => page.Cautions.Concat(page.Sections.SelectMany(static s =>
        s.Items.SelectMany(static i => (IEnumerable<string?>)[i.Title, i.State, i.Text, i.Module, i.Warning, .. i.LookAtNext, .. i.OtherExplanations,
            .. i.Rows.SelectMany(static r => new[] { r.Name, r.Value, r.Compared })]).Prepend(s.Summary).Prepend(s.Title))).OfType<string>();

    /// <summary>An invented car, answer by answer.</summary>
    private sealed class Car
    {
        private readonly List<DiagnosticResponseEnvelope> _replies = [];
        private readonly List<string> _typed = [];
        private readonly RecordedAnswers _answers = new();
        private double _second;

        public Car At(double second)
        {
            _second = second;
            return this;
        }

        public Car Typed(string code)
        {
            _typed.Add(code);
            return this;
        }

        public Car Reply(string ecu, byte service, byte? parameter, string hex, byte? frame = null) =>
            Add(ecu, service, parameter, hex, frame, ObdRawPayloadKind.CompleteApplicationPayload);

        public Car Silent(byte service, byte? parameter = null) => Add(null, service, parameter, string.Empty, null, ObdRawPayloadKind.QueryNoResponse);

        public DiagnosticInvestigationReport Report() => OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, _typed, _replies, sessionId: "s",
            clockSegments: [new ClockSegment(1, "synthetic", "device-monotonic", 1_000_000)]) with { Answers = _answers };

        public CheckUpPage Page() => CheckUpBuilder.Build(Report(), "synthetic", "Complete");

        public CheckUpSection Section(CheckUpTopic topic) => Page().Sections.Single(s => s.Topic == topic);

        private Car Add(string? ecu, byte service, byte? parameter, string hex, byte? frame, ObdRawPayloadKind kind)
        {
            int index = _replies.Count + 1;
            var evidence = new DiagnosticEvidenceReference("s", index, 1, (long)(_second * 1_000_000), index, ecu, hex, false);
            _replies.Add(new DiagnosticResponseEnvelope(ecu, service, hex, parameter, ExpectedFrame: frame, PayloadKind: kind, EvidenceReference: evidence));
            _answers.Add(
                new ObdRawEnvelopeV1(kind, ProvenanceVerification.Unverified, ecu, service, parameter, frame, null, [.. Convert.FromHexString(hex)]),
                RecordKind.RawBytes);
            return this;
        }
    }
}
