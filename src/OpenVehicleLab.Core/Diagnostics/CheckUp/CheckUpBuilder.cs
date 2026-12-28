using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Diagnostics.FreezeFrames;
using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.CheckUp;

/// <summary>
/// Turns a finished analysis into one page for a car owner. It only repeats what the car, the car files and the rules
/// already said, and it never gives a verdict. Like <see cref="ShareSafeSummary"/>, it holds no raw replies or IDs.
/// </summary>
public static partial class CheckUpBuilder
{
    private const string NoStoredCodes = "The engine reports no stored codes. Other systems were not checked.";
    private const string Voltage = DerivedSignalCatalog.ModuleVoltage;
    private const byte VoltageItem = 0x42;
    private const byte LampItem = 0x01;
    private const int MaxNextSteps = 3;
    private const int MaxNames = 12;

    /// <summary>Engine speed this close in time says whether the engine ran when the voltage was read.</summary>
    private const double NearSeconds = 10;

    private static readonly DtcStatusCategory[] States = [DtcStatusCategory.Stored, DtcStatusCategory.Pending, DtcStatusCategory.Permanent];

    public static CheckUpPage Build(SessionReport session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Build(session.Report, session.Source, session.Completeness, session.AppliedThresholds, session.Baseline, session.GuidedTest);
    }

    /// <param name="source">Words from <see cref="ShareSafeSummary.DescribeSource"/>.</param>
    public static CheckUpPage Build(
        DiagnosticInvestigationReport report,
        string source,
        string completeness,
        RuleThresholdPack? thresholds = null,
        BaselineComparisonResult? baseline = null,
        GuidedTestResult? guidedTest = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        RecordedAnswers answers = report.Answers ?? new RecordedAnswers();
        var cautions = ImmutableArray.CreateBuilder<string>();
        if (report.IsPartialAnalysis)
        {
            cautions.Add("Only part of this recording could be analysed. Codes or readings may be missing here.");
        }

        if (report.DamagedRepliesNote is { } damaged)
        {
            cautions.Add(damaged);
        }

        if (VehicleCarMatcher.Note(VehicleFingerprinter.Build(report), report.VehicleProfile) is { } car)
        {
            cautions.Add(car);
        }

        if (completeness != nameof(CompletenessStatus.Complete))
        {
            cautions.Add("Not complete: the app had to end the reading, by Stop or its time limit, or some readings are missing.");
        }

        return new CheckUpPage(source, cautions.ToImmutable(),
        [
            .. new[] { SystemHealth(report, baseline) }.OfType<CheckUpSection>(),
            Faults(report, answers),
            WarningLight(report, answers),
            FreezeFrames(report, answers),
            SelfTests(report, answers),
            Battery(report, answers),
            Findings(report),
            .. new[] { Limits(thresholds), Bookmarks(report), Baseline(report, baseline), GuidedTest(guidedTest) }.OfType<CheckUpSection>(),
            NotChecked(report, answers),
        ]);
    }

    private static CheckUpSection Faults(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        CarKnowledge car = CarKnowledge.For(report.VehicleProfile);
        CheckUpItem[] items =
        [
            .. report.ReportedDtcs
                .GroupBy(static c => (c.DisplayCode, c.Namespace, IsTyped: c.StatusCategory == DtcStatusCategory.ManualEntry, Module: PlainWords.Module(c.ReportingEcu)))
                .OrderBy(static g => g.Key.IsTyped)
                .Select(g => Fault(car, g.Key.DisplayCode, g.Key.Namespace, g.Key.IsTyped ? null : g.Key.Module, [.. g.Select(static c => c.StatusCategory)])
                    with { Rows = FaultRows(report, g.First(), g.Key.Module) }),
        ];
        int reported = items.Count(static i => i.Module is not null);
        ReadAnswer stored = answers.Of(0x03);
        string unread = $"Stored codes: {PlainWords.Of(stored)}.";
        string summary = (reported, stored) switch
        {
            (0, ReadAnswer.Answered) => NoStoredCodes,
            (0, _) => $"{unread} This recording cannot tell if there are any.",
            (_, ReadAnswer.Answered) => Reports(reported),
            _ => $"{Reports(reported)} {unread} There may be more codes.",
        };
        return new CheckUpSection(CheckUpTopic.Faults, "Faults", summary, [.. items]);
    }

    /// <summary>The failure type of the code, and the detail code and counters its extended records give.</summary>
    private static ImmutableArray<CheckUpRow> FaultRows(DiagnosticInvestigationReport report, ParsedDiagnosticTroubleCode code, string? module)
    {
        var rows = ImmutableArray.CreateBuilder<CheckUpRow>();
        if (code.DisplayCode != code.BaseCode)
        {
            rows.Add(new("Failure type", code.FailureTypeDescription
                ?? string.Create(CultureInfo.InvariantCulture, $"{code.FailureTypeByte:X2}, a number this app cannot explain")));
        }

        UdsDtcRecord[] own = [.. report.DtcRecords.Where(r => r.DisplayCode == code.DisplayCode && PlainWords.Module(r.SourceEcu) == module)];
        Add("Detail code (INF)", own.Select(r => r.InfCode is { } inf && UdsInfCodeCatalog.Describe(code.BaseCode, inf) is { } words
            ? $"{inf} — {words}"
            : r.InfCode));
        Add("Times it happened", own.Select(static r => r.OccurrenceCounter?.ToString(CultureInfo.InvariantCulture)));
        Add("Drives since it last happened", own.Select(static r => r.AgingCounter?.ToString(CultureInfo.InvariantCulture)));
        return rows.ToImmutable();

        void Add(string name, IEnumerable<string?> values)
        {
            string[] found = [.. values.OfType<string>().Distinct(StringComparer.Ordinal)];
            if (found.Length > 0)
            {
                rows.Add(new(name, string.Join(", ", found)));
            }
        }
    }

    /// <summary>One block for each snapshot record a module saved with a code (UDS 0x19 0x04).</summary>
    private static IEnumerable<CheckUpItem> Snapshots(DiagnosticInvestigationReport report) =>
        report.DtcRecords.Where(static r => r.SubFunction == 0x04).Select(record =>
        {
            CheckUpRow[] rows =
            [
                .. record.Values.SelectMany(static v => v.Decoded).Where(IsNumber).Select(static m => new CheckUpRow(
                    DiagnosticSensorCatalogBuilder.FormatSignalName(m.SignalId), Range([m], m.Unit))),
            ];
            return new CheckUpItem(
                string.Create(CultureInfo.InvariantCulture, $"Saved with {record.DisplayCode}, record {record.RecordNumber}"),
                rows.Length > 0
                    ? "The module saved these values with the code."
                    : "The module saved values that no definition in the app explains.")
            {
                Module = PlainWords.Module(record.SourceEcu),
                Rows = [.. rows],
                Place = CheckUpPlace.Fault,
                Subject = record.DisplayCode,
            };
        });

    /// <summary>What moved between the saved records of a code, where there is more than one.</summary>
    private static IEnumerable<CheckUpItem> Changes(DiagnosticInvestigationReport report) =>
        MultiFreezeFrameBuilder.Build(report).Select(static timeline => new CheckUpItem(
            string.Create(CultureInfo.InvariantCulture,
                $"Change across records {timeline.Frames[0].RecordNumber} to {timeline.Frames[^1].RecordNumber} of {timeline.DisplayCode}"),
            "From the lowest record number to the highest. The app does not know which was saved first, or how far apart in time.")
        {
            Module = PlainWords.Module(timeline.SourceEcu),
            Rows = [.. timeline.Signals.Select(static s => new CheckUpRow(DiagnosticSensorCatalogBuilder.FormatSignalName(s.SignalId), Change(s)))],
            Place = CheckUpPlace.Fault,
            Subject = timeline.DisplayCode,
        });

    private static string Change(FreezeFrameSignalDelta signal)
    {
        string unit = signal.Unit is { Length: > 0 } u ? " " + u : string.Empty;
        if (signal.ValuesByRecord.Count < 2)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{signal.FirstValue:0.############}{unit} in one record only");
        }

        if (!signal.Changed)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{signal.FirstValue:0.############}{unit} in every record");
        }

        string difference = signal.SignedDelta == 0
            ? "the same at both ends, different between"
            : signal.SignedDelta.ToString("+0.############;-0.############", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture,
            $"{signal.FirstValue:0.############} → {signal.LastValue:0.############}{unit} ({difference})");
    }

    /// <summary>The module table, when more than one module was heard or any reported a code.</summary>
    private static CheckUpSection? SystemHealth(DiagnosticInvestigationReport report, BaselineComparisonResult? baseline)
    {
        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(report, baseline);
        if (matrix.Rows.Length == 0 || (matrix.Rows.Length < 2 && matrix.Rows.All(static r => r.Codes.IsEmpty)))
        {
            return null;
        }

        return new CheckUpSection(CheckUpTopic.SystemHealth, "All modules heard", matrix.Notice,
        [
            .. matrix.Rows.Select(static row => new CheckUpItem(
                $"{PlainWords.Module(row.ModuleId) ?? "module not named"} ({row.Role})",
                row.Summary,
                row.Status switch
                {
                    SystemHealthStatus.NoFaultsObserved => CheckUpTone.Plain,
                    SystemHealthStatus.NotAsked => CheckUpTone.NotChecked,
                    _ => CheckUpTone.Attention,
                })),
            .. matrix.Links.Select(static link => new CheckUpItem(
                $"Possible link: {link.Code} in {PlainWords.Module(link.ModuleId) ?? "a module"}", link.Hint)),
        ]);
    }

    private static string Reports(int count) => $"The car reports {Count(count, "fault code")}.";

    private static CheckUpItem Fault(CarKnowledge car, string code, DtcNamespace space, string? module, DtcStatusCategory[] states)
    {
        DiagnosticKnowledgeEntry? known = car.Lookup(code, space);
        string state = module is null
            ? "Typed in by you, not reported by the car"
            : Sentence(States.Where(states.Contains).Select(static s => s.ToString().ToLowerInvariant()));
        return new CheckUpItem(known is null ? code : $"{code}: {known.Title}", known?.Summary ?? car.Explain(code, space).Title, CheckUpTone.Attention)
        {
            State = state,
            Module = module,
            Warning = known?.SafetyImplications.FirstOrDefault(),
            LookAtNext = known is null
                ? ["Write the code down and ask a garage for this make what it means."]
                : [.. known.RecommendedInvestigations.Take(MaxNextSteps)],
            Place = CheckUpPlace.Fault,
            Subject = code,
        };
    }

    private static CheckUpSection WarningLight(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        CheckUpItem[] items =
        [
            .. Each(report.MonitorStatuses)
                .Where(static s => s.RawStatusBytes is { IsDefault: false, Length: 4 })
                .GroupBy(static s => s.SourceEcu)
                .Select(static g => Lamp([.. g])),
        ];
        return new CheckUpSection(CheckUpTopic.WarningLight, "Warning light and the car's own tests",
            items.Length > 0 ? string.Empty : $"The warning light: {PlainWords.Of(answers.LiveAnswer(LampItem))}.", [.. items]);
    }

    private static CheckUpItem Lamp(ObdMonitorStatus[] readings)
    {
        ObdMonitorStatus last = readings[^1];
        (List<string> finished, List<string> unfinished) = ObdStatusText.ReadinessTests(last.RawStatusBytes.AsSpan());
        string changed = readings.Any(r => r.MilOn != last.MilOn) ? " The light changed during this recording; this is the last reading." : string.Empty;
        var next = ImmutableArray.CreateBuilder<string>();
        if (last.MilOn)
        {
            next.Add("Read the meaning of each fault code on this page.");
        }

        if (unfinished.Count > 0)
        {
            next.Add("The car finishes its own tests during a normal drive. Read the car again after one.");
        }

        return new CheckUpItem($"Engine warning light: {(last.MilOn ? "ON" : "off")}",
            $"With it, the car counts {Count(last.ConfirmedDtcCount, "stored code")}.{changed}", last.MilOn ? CheckUpTone.Attention : CheckUpTone.Plain)
        {
            Module = PlainWords.Module(last.SourceEcu),
            Rows = [new("Finished", Names(finished)), new("Not finished", Names(unfinished))],
            LookAtNext = next.ToImmutable(),
            Place = CheckUpPlace.Sensor,
            Subject = ProductionRuleCatalog.LampStatus,
        };
    }

    private static CheckUpSection FreezeFrames(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        var live = report.DecodedMeasurements
            .Where(static m => m.ServiceId == 0x01 && IsNumber(m))
            .ToLookup(static m => (m.SourceEcu, m.SignalId));
        CheckUpItem[] items =
        [
            .. Each(report.FreezeFrameAssociations)
                .Select(frame => (Frame: frame, Rows: frame.Measurements.Where(IsNumber).Select(m => new CheckUpRow(
                    DiagnosticSensorCatalogBuilder.FormatSignalName(m.SignalId),
                    Range([m], m.Unit),
                    live[(m.SourceEcu, m.SignalId)].ToArray() is { Length: > 0 } now ? Range(now, m.Unit) : "not in this recording")).Distinct().ToImmutableArray()))
                .Where(static f => f.Rows.Length > 0)
                .Select(static f => new CheckUpItem(
                    f.Frame.TriggeringDtc is { } code ? $"Stored with {code.DisplayCode}" : "Stored values, without the name of the code",
                    "The car saved these values at the moment it stored the code.")
                {
                    Module = PlainWords.Module(f.Frame.SourceEcu),
                    Rows = f.Rows,
                    LookAtNext = ["Compare the two columns. A large difference can mean that the fault shows only in the conditions of that moment."],
                    Place = f.Frame.TriggeringDtc is null ? CheckUpPlace.None : CheckUpPlace.Fault,
                    Subject = f.Frame.TriggeringDtc?.DisplayCode,
                }),
            .. Snapshots(report),
            .. Changes(report),
        ];
        ReadAnswer answer = answers.Of(0x02);
        string summary = items.Length > 0 ? string.Empty
            : answer == ReadAnswer.NotAsked && answers.Of(0x03) == ReadAnswer.Answered
                && !report.ReportedDtcs.Any(static c => c.StatusCategory == DtcStatusCategory.Stored)
                ? "Values saved with a fault: not asked, because the car gave no stored code."
            : answer == ReadAnswer.Answered ? "The car answered, but without values that can be shown."
            : $"Values saved with a fault: {PlainWords.Of(answer)}.";
        return new CheckUpSection(CheckUpTopic.FreezeFrame, "When the fault was stored", summary, [.. items])
        {
            ValueHeading = "When stored",
            ComparedHeading = "In this recording",
        };
    }

    private static CheckUpSection SelfTests(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        var items = ImmutableArray.CreateBuilder<CheckUpItem>();
        foreach (var module in Each(report.MonitorTestResults).GroupBy(static r => r.SourceEcu))
        {
            ObdMonitorTestResult[] last = [.. module.GroupBy(static r => (r.MonitorId, r.TestId)).Select(static g => g.Last())];
            ILookup<bool?, ObdMonitorTestResult> judged = last.Where(static r => !ObdSelfTestText.HasNoLimit(r))
                .ToLookup(static r => ObdSelfTestText.HasNotRun(r) ? null : ObdSelfTestText.IsInside(r));
            void Add(string title, string text, IEnumerable<ObdMonitorTestResult> results, CheckUpTone tone, params ImmutableArray<string> next)
            {
                CheckUpRow[] rows = [.. results.Select(static r => new CheckUpRow(ObdSelfTestText.Name(r), PlainWords.From(ObdSelfTestText.Describe(r))))];
                if (rows.Length > 0)
                {
                    items.Add(new CheckUpItem(title, text, tone)
                    {
                        Module = PlainWords.Module(module.Key),
                        Rows = [.. rows],
                        LookAtNext = next,
                        Place = CheckUpPlace.Sensor,
                        Subject = SignalOf(results.First()),
                    });
                }
            }

            Add("Outside the car's own limit", "The limit comes from the car. The result can be from before a repair.", judged[false], CheckUpTone.Attention,
                "Read the self-tests again after a normal drive.", "Look up the number of the test in the repair manual of this car.");
            Add("Inside, but close to a limit", "Less than 5 % is left to the limit. It is still inside it. Compare with a later reading.",
                judged[true].Where(ObdSelfTestText.IsClose), CheckUpTone.Plain);
            Add("Inside the car's own limits", "The limits come from the car. After each result you see how far it is from them.",
                judged[true].Where(static r => !ObdSelfTestText.IsClose(r)), CheckUpTone.Plain);
            Add("Counted, with no limit", "The car gives these numbers without a limit, so they are neither inside nor outside one.",
                last.Where(ObdSelfTestText.HasNoLimit), CheckUpTone.Plain);
            Add("Not run, or without a result", "These say nothing about the car yet.", judged[null], CheckUpTone.NotChecked,
                "Read the self-tests again after a normal drive.");
        }

        return new CheckUpSection(CheckUpTopic.SelfTests, "Self-tests and misfires",
            items.Count > 0 ? string.Empty
                : answers.Of(0x06) == ReadAnswer.Answered ? "The car answered, but without a result."
                : $"Self-test results: {PlainWords.Of(answers.Of(0x06))}.",
            [.. items.OrderBy(static i => i.Tone == CheckUpTone.Attention ? 0 : 1)]);
    }

    private static string SignalOf(ObdMonitorTestResult result) =>
        $"obd.{(ObdSelfTestText.MisfireName(result) is null ? "selftest" : "misfire")}_{result.MonitorId:X2}_{result.TestId:X2}";

    private static CheckUpSection Battery(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        Dictionary<int, long> clocks = Each(report.ClockSegments).Where(static s => s.TickFrequencyHz > 0)
            .ToDictionary(static s => s.SegmentId, static s => s.TickFrequencyHz);
        CheckUpItem[] items =
        [
            .. report.DecodedMeasurements
                .Where(static m => m is { ServiceId: 0x01, SignalId: Voltage } && IsNumber(m))
                .GroupBy(static m => m.SourceEcu)
                .Select(module =>
                {
                    (int, long, double)[] speeds =
                    [
                        .. report.DecodedMeasurements
                            .Where(m => m is { ServiceId: 0x01, SignalId: DerivedSignalCatalog.EngineSpeed, EvidenceReference: { ClockSegmentId: not null, TimestampTicks: not null } }
                                && m.SourceEcu == module.Key && IsNumber(m))
                            .Select(static m => (m.EvidenceReference!.ClockSegmentId!.Value, m.EvidenceReference.TimestampTicks!.Value, DiagnosticSensorCatalogBuilder.ToDouble(m.Value!.Value)))
                            .Order(),
                    ];
                    ILookup<bool?, DecodedDiagnosticMeasurement> byState = module.ToLookup(v => EngineRan(v, speeds, clocks));
                    CheckUpRow[] rows =
                    [
                        .. new (bool? Ran, string Name)[] { (false, "Engine off"), (true, "Engine running"), (null, "Engine state not known") }
                            .Where(kind => byState[kind.Ran].Any())
                            .Select(kind => new CheckUpRow(kind.Name, Range(byState[kind.Ran], "V"))),
                    ];
                    return new CheckUpItem(VoltageTitle(module.Key),
                        "The app has no cited limit for this car, so it does not judge these numbers. " + AdapterWords(report))
                    {
                        Module = PlainWords.Module(module.Key),
                        Rows = [.. rows, .. AdapterRows(report, module.Key)],
                        LookAtNext =
                        [
                            .. byState[true].Any() ? Array.Empty<string>() : ["Record once with the engine running, parked in the open air, to see the charging voltage."],
                            "Measure at the battery with a multimeter and compare.",
                        ],
                        Place = CheckUpPlace.Sensor,
                        Subject = Voltage,
                    };
                }),
        ];
        string adapter = AdapterRange(report) is { } range ? $"Voltage at the adapter: {range}." : AdapterWords(report);
        return new CheckUpSection(CheckUpTopic.Battery, "Battery and charging",
            items.Length > 0 ? string.Empty
                : $"Voltage at the engine computer: {PlainWords.Of(answers.LiveAnswer(VoltageItem))}. {adapter}",
            [.. items]);
    }

    private static string? AdapterRange(DiagnosticInvestigationReport report)
    {
        FixedPointValue[] values = [.. Each(report.AdapterVoltages).Select(static v => v.Volts).OrderBy(DiagnosticSensorCatalogBuilder.ToDouble)];
        if (values.Length == 0)
        {
            return null;
        }

        string lowest = DiagnosticSensorCatalogBuilder.FormatFixedPoint(values[0]);
        string highest = DiagnosticSensorCatalogBuilder.FormatFixedPoint(values[^1]);
        return $"{(lowest == highest ? lowest : $"{lowest} to {highest}")} V";
    }

    private static string AdapterWords(DiagnosticInvestigationReport report) => Each(report.AdapterVoltages).Any()
        ? "The voltage at the adapter is measured by the adapter itself, not by a computer in the car."
        : report.InvalidAdapterVoltageCount > 0
            ? "The adapter gave no usable voltage."
            : "The voltage at the adapter is not in this recording.";

    /// <summary>The adapter's own range, and how far it is from this module's reading taken at nearly the same time.</summary>
    private static IEnumerable<CheckUpRow> AdapterRows(DiagnosticInvestigationReport report, string? module)
    {
        if (AdapterRange(report) is not { } range)
        {
            yield break;
        }

        yield return new CheckUpRow("At the adapter", range);
        decimal[] differences = report.DerivedSignals is { } derived
            ? [.. derived.Samples.Where(s => s.SignalId == DerivedSignalCatalog.SupplyVoltageDrop && s.IsAssessed && s.SourceEcu == module)
                .Select(static s => s.Value!.Value).Order()]
            : [];
        if (differences.Length > 0)
        {
            string lowest = differences[0].ToString("0.0#", CultureInfo.InvariantCulture);
            string highest = differences[^1].ToString("0.0#", CultureInfo.InvariantCulture);
            yield return new CheckUpRow("Adapter minus this module", $"{(lowest == highest ? lowest : $"{lowest} to {highest}")} V");
        }
    }

    private static string VoltageTitle(string? ecu) => ecu switch
    {
        "7E8" or "18DAF110" => "Voltage at the engine computer",
        "7E9" or "18DAF11E" => "Voltage at the gearbox computer",
        _ => $"Voltage at {PlainWords.Module(ecu)}",
    };

    /// <summary>Null when engine speed was not read close enough, or changed between the readings before and after.</summary>
    /// <param name="speeds">Sorted by clock and time, because a long recording has many.</param>
    private static bool? EngineRan(DecodedDiagnosticMeasurement voltage, (int Segment, long Ticks, double Rpm)[] speeds, Dictionary<int, long> clocks)
    {
        if (voltage.EvidenceReference is not { ClockSegmentId: { } segment, TimestampTicks: { } ticks } || !clocks.TryGetValue(segment, out long rate))
        {
            return null;
        }

        int found = Array.BinarySearch(speeds, (segment, ticks, double.PositiveInfinity));
        int after = found < 0 ? ~found : found;
        bool?[] states =
        [
            .. new[] { after - 1, after }
                .Where(i => i >= 0 && i < speeds.Length && speeds[i].Segment == segment && Math.Abs(speeds[i].Ticks - ticks) / (double)rate <= NearSeconds)
                .Select(i => speeds[i].Rpm)
                .Select(static rpm => rpm >= (double)DerivedSignalCatalog.RunningRpm ? true : rpm == 0 ? false : (bool?)null)
                .Distinct(),
        ];
        return states is [var agreed] ? agreed : null;
    }

    private static CheckUpSection Findings(DiagnosticInvestigationReport report)
    {
        CheckUpItem[] items =
        [
            .. Each(report.ProductionRules?.Findings ?? []).Select(static f => new CheckUpItem(
                PlainWords.From(f.Title),
                $"{PlainWords.From(f.Summary)} {PlainWords.From(f.Limitations)}".TrimEnd(),
                f.Confidence == DiagnosticFindingConfidence.Low ? CheckUpTone.Plain : CheckUpTone.Attention)
            {
                State = $"Certainty: {f.Confidence.ToString().ToLowerInvariant()}",
                Module = PlainWords.Module(f.SourceEcu),
                LookAtNext = [.. f.NextCheapestChecks.Take(MaxNextSteps).Select(PlainWords.From)],
                OtherExplanations = [.. f.CompetingHypotheses.Select(PlainWords.From)],
                Place = CheckUpPlace.Findings,
                Subject = f.RuleId,
            }),
        ];
        string summary = report.ProductionRules is null ? "The checks of the app did not run on this recording."
            : items.Length == 0 ? "The checks of the app reported nothing. That says little when much was not checked: see the last block."
            : string.Empty;
        return new CheckUpSection(CheckUpTopic.Findings, "What the app noticed", summary, [.. items]);
    }

    private static CheckUpSection NotChecked(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        var items = ImmutableArray.CreateBuilder<CheckUpItem>();
        void Add(string title, string text, IEnumerable<CheckUpRow> rows, params ImmutableArray<string> next)
        {
            ImmutableArray<CheckUpRow> all = [.. rows];
            if (all.Length > 0)
            {
                items.Add(new CheckUpItem(title, text, CheckUpTone.NotChecked) { Rows = all, LookAtNext = next });
            }
        }

        (byte Service, string Name)[] unread = [.. ShareSafeSummary.FaultReads.Where(kind => answers.Of(kind.Service) != ReadAnswer.Answered)];
        Add("Fault codes", "An unread list can hold codes.",
            unread.Select(kind => new CheckUpRow($"{kind.Name} codes",
                answers.IsNotSupportedByEobd(kind.Service) ? PlainWords.NotSupportedByEobd : PlainWords.Of(answers.Of(kind.Service)))),
            unread.All(kind => answers.IsNotSupportedByEobd(kind.Service)) ? [] : ["Read the car again with the ignition on."]);
        Add("Sensors", "These have no value in this recording.", MissingSensors(report, answers));
        Add("Other systems", "This app asks standard questions about engine and gearbox only.",
            [new("Other modules", "ABS, airbag, body and other modules were not asked")]);
        if (report.ProductionRules is { } rules)
        {
            int off = rules.DisabledUnsourcedRules.Length;
            int unsure = rules.NotAssessed.Select(static r => r.RuleId).Distinct().Count(id => !rules.DisabledUnsourcedRules.Contains(id));
            var rows = new List<CheckUpRow>();
            if (off > 0)
            {
                rows.Add(new("Checks that need a limit", $"{Count(off, "check")} off, because no limit with a source is loaded"));
            }

            if (unsure > 0)
            {
                rows.Add(new("Checks without enough readings", $"{Count(unsure, "check")} could not decide everything"));
            }

            Add("Checks of the app", "The app does not guess a limit.", rows);
        }

        return new CheckUpSection(CheckUpTopic.NotChecked, "Not checked", "The app cannot tell you anything about these.", items.ToImmutable());
    }

    private static IEnumerable<CheckUpRow> MissingSensors(DiagnosticInvestigationReport report, RecordedAnswers answers)
    {
        ObdCapabilitySummary[] lists = [.. Each(report.CapabilitySummaries).Where(static c => c.ServiceId == 0x01)];
        HashSet<byte> offered = [.. lists.SelectMany(static c => c.SupportedParameters)];
        HashSet<byte> refused = [.. lists.SelectMany(static c => c.UnsupportedParameters)];
        // Oxygen sensors and the items shown in words are explained too, though the list of numeric items lacks them.
        static bool IsInWords(byte id) => ObdStatusText.Name(id) is not null || ObdOxygenSensorReading.IsOxygenSensorPid(id);
        ILookup<string, string> byReason = ObdPidCatalog.All.Select(static item => item.ParameterId)
            .Union(offered.Where(IsInWords))
            .Order()
            .Select(id => (Name: PlainWords.Item(id), Reason: Reason(id)))
            .Where(static item => item.Reason is not null)
            .ToLookup(static item => item.Reason!, static item => item.Name);
        foreach (var reason in byReason)
        {
            yield return new CheckUpRow($"Sensors: {reason.Key}", Shorten([.. reason]));
        }

        byte[] unknown = [.. lists.SelectMany(static c => c.SupportedUndecodedParameters).Distinct().Where(static id => !IsInWords(id)).Order()];
        if (unknown.Length > 0)
        {
            string numbers = string.Join(", ", unknown.Select(static id => id.ToString("X2", CultureInfo.InvariantCulture)));
            yield return new CheckUpRow("Sensors: this app cannot explain them",
                $"{Count(unknown.Length, "value")} ({(unknown.Length == 1 ? "number" : "numbers")} {numbers})");
        }

        if (lists.Length == 0)
        {
            yield return new CheckUpRow("Sensors: which ones the car has", "the car's own list was not read, so sensors may be missing here without a word");
        }

        string? Reason(byte id)
        {
            ReadAnswer answer = answers.LiveAnswer(id);
            return answer.HasFlag(ReadAnswer.Answered) ? null
                : answer != ReadAnswer.NotAsked ? (answer == ReadAnswer.NotOffered ? "the car does not offer this" : PlainWords.Of(answer))
                : offered.Contains(id) ? "not asked"
                : refused.Contains(id) ? "the car does not offer this"
                : null;
        }
    }

    private static bool IsNumber(DecodedDiagnosticMeasurement m) => m is { Validity: SampleValidity.Valid, Value.IsInitialized: true };

    private static string Range(IEnumerable<DecodedDiagnosticMeasurement> readings, string? unit)
    {
        FixedPointValue[] values = [.. readings.Select(static r => r.Value!.Value).OrderBy(DiagnosticSensorCatalogBuilder.ToDouble)];
        string lowest = DiagnosticSensorCatalogBuilder.FormatFixedPoint(values[0]);
        string highest = DiagnosticSensorCatalogBuilder.FormatFixedPoint(values[^1]);
        return $"{(lowest == highest ? lowest : $"{lowest} to {highest}")} {unit}".TrimEnd();
    }

    private static string Names(List<string> names) => names.Count == 0 ? "none" : string.Join(", ", names);

    private static string Shorten(string[] names) => names.Length <= MaxNames
        ? string.Join("; ", names)
        : string.Create(CultureInfo.InvariantCulture, $"{string.Join("; ", names.Take(MaxNames))}; and {names.Length - MaxNames} more");

    private static string Sentence(IEnumerable<string> words)
    {
        string[] all = [.. words];
        string text = all.Length switch
        {
            0 => "state not known",
            1 => all[0],
            _ => $"{string.Join(", ", all[..^1])} and {all[^1]}",
        };
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string Count(int count, string what) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {what}{(count == 1 ? string.Empty : "s")}");

    private static ImmutableArray<T> Each<T>(ImmutableArray<T> items) => items.IsDefault ? [] : items;
}
