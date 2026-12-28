using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Illustrative deterministic anomaly rules operating on decoded measurements.
/// Enforces single-ECU, single-clock-segment, and live-vs-freeze-frame separation, and returns explicit
/// inconclusive/NotAssessed notes when context is insufficient. Explicitly labeled as synthetic demonstration rules.
/// </summary>
public static class SyntheticSensorAnomalyRules
{
    public static DiagnosticRuleEvaluationResult EvaluateWithContext(
        IReadOnlyList<DecodedDiagnosticMeasurement> measurements,
        IReadOnlyList<ParsedDiagnosticTroubleCode> dtcs)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(dtcs);

        var findings = new List<DiagnosticAnomalyFinding>();
        var inconclusive = new List<string>();

        // Rule 1: Extreme coolant temperature plausibility check (synthetic demo bounds: <-35 or >125 degC).
        foreach (DecodedDiagnosticMeasurement ect in measurements.Where(m =>
                     m.SignalId == "obd.coolant_temp"
                     && m.Validity == SampleValidity.Valid
                     && m.Value is { IsInitialized: true }))
        {
            long scaledC = ScaleToTargetExponent(ect.Value!.Value, 0);
            if (scaledC < -35 || scaledC > 125)
            {
                string modeLabel = ect.ServiceId == 0x02 ? $"freeze-frame {ect.FrameNumber ?? 0}" : "live Service 01";
                ImmutableArray<DiagnosticEvidenceReference> refs = ect.EvidenceReference is not null
                    ? [ect.EvidenceReference]
                    : [];
                findings.Add(new DiagnosticAnomalyFinding(
                    "ovl.rule.demo.ect_out_of_range",
                    "1.1.0",
                    IsSyntheticDemonstration: true,
                    "Coolant temperature reading outside synthetic plausibility bounds",
                    $"Observed {modeLabel} obd.coolant_temp={scaledC} degC (raw {ect.RawResponseHex}), outside synthetic demo range [-35, 125] degC.",
                    [
                        $"Valid {modeLabel} obd.coolant_temp={scaledC} degC from ECU '{ect.SourceEcu ?? "unspecified"}' (raw {ect.RawResponseHex})",
                    ],
                    [
                        "Extreme sub-zero arctic ambient cold soak if corroborated by IAT and ambient thermometer",
                        "Open-circuit sensor/harness (-40 degC floor) or short-to-ground (>125 degC ceiling)",
                    ],
                    [
                        "Independent ambient / IR thermometer check",
                        "ECT sensor connector resistance and 5V reference voltage measurement",
                    ],
                    "Synthetic demonstration rule only; not an OEM-validated fault threshold or component replacement criterion.",
                    refs));
                break;
            }
        }

        // Group live Service 01 valid measurements strictly by (named SourceEcu, ClockSegmentId).
        List<DecodedDiagnosticMeasurement> liveValid = measurements
            .Where(m => m.ServiceId == 0x01 && m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true })
            .ToList();

        List<DecodedDiagnosticMeasurement> anonymousLive = liveValid
            .Where(m => string.IsNullOrWhiteSpace(m.SourceEcu))
            .ToList();
        if (anonymousLive.Count > 0)
        {
            inconclusive.Add("NotAssessed (cross-observation rules): one or more live measurements lack a named SourceEcu and cannot be correlated safely.");
        }

        var groups = liveValid
            .Where(m => !string.IsNullOrWhiteSpace(m.SourceEcu))
            .GroupBy(m => (Ecu: m.SourceEcu!.Trim(), SegmentId: m.EvidenceReference?.ClockSegmentId ?? 0))
            .ToList();

        if (groups.Count > 1)
        {
            inconclusive.Add($"NotAssessed (cross-ECU/clock isolation): {groups.Count} separate (SourceEcu, ClockSegment) contexts were observed and kept isolated.");
        }

        bool evaluatedStuckRule = false;
        bool evaluatedDisagreementRule = false;
        bool evaluatedTrimBalanceRule = false;
        bool evaluatedVoltageRule = false;

        foreach (var group in groups)
        {
            List<DecodedDiagnosticMeasurement> ects = group.Where(m => m.SignalId == "obd.coolant_temp").ToList();
            List<DecodedDiagnosticMeasurement> rpms = group.Where(m => m.SignalId == "obd.engine_speed").ToList();
            List<DecodedDiagnosticMeasurement> iats = group.Where(m => m.SignalId == "obd.intake_air_temp").ToList();

            if (ects.Count >= 4 && rpms.Count >= 4)
            {
                evaluatedStuckRule = true;
                long minEct = ects.Min(m => ScaleToTargetExponent(m.Value!.Value, 0));
                long maxEct = ects.Max(m => ScaleToTargetExponent(m.Value!.Value, 0));
                long minRunningRpm = rpms.Min(m => ScaleToTargetExponent(m.Value!.Value, -2));

                if (minEct == maxEct && minRunningRpm >= 60_000)
                {
                    List<ParsedDiagnosticTroubleCode> ecuDtcs = dtcs
                        .Where(d => string.Equals(d.ReportingEcu, group.Key.Ecu, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    bool hasEcuDtc = ecuDtcs.Count > 0;
                    ImmutableArray<DiagnosticEvidenceReference> refs = ects.Concat(rpms)
                        .Select(static m => m.EvidenceReference)
                        .Where(static r => r is not null)
                        .Cast<DiagnosticEvidenceReference>()
                        .ToImmutableArray();

                    findings.Add(new DiagnosticAnomalyFinding(
                        "ovl.rule.demo.stuck_ect_during_run",
                        "1.1.0",
                        IsSyntheticDemonstration: true,
                        hasEcuDtc
                            ? "Constant coolant temperature observed during running samples"
                            : "Sensor anomaly without DTC: constant coolant temperature across running samples",
                        $"On ECU '{group.Key.Ecu}' (clockSegment={group.Key.SegmentId}), across {ects.Count} valid live ECT readings and {rpms.Count} running RPM readings (>= 600 rpm), " +
                        $"obd.coolant_temp remained constant at {minEct} degC while ECU DTC count was {ecuDtcs.Count}.",
                        [
                            $"{ects.Count} valid live obd.coolant_temp readings on ECU '{group.Key.Ecu}' all equal {minEct} degC",
                            $"{rpms.Count} valid live obd.engine_speed readings on ECU '{group.Key.Ecu}' >= 600.00 rpm",
                            hasEcuDtc
                                ? $"Associated ECU DTCs: {string.Join(", ", ecuDtcs.Select(d => d.DisplayCode))}"
                                : "Zero DTCs reported for this ECU in session (demonstrates anomaly without DTC)",
                        ],
                        [
                            "Capture duration may be too short for coolant temperature to rise by 1 degC (especially if already warmed up at thermostat regulation temperature)",
                            "Stuck-open thermostat preventing normal warm-up from cold start",
                            "Drifted/flat-lined ECT sensor whose output remains inside rational OBD bounds so no rationality DTC has set yet",
                        ],
                        [
                            "Elapsed capture duration across the clock segment",
                            "Cold-start soak temperature comparison (ECT vs IAT vs ambient) and thermostat outlet temperature",
                        ],
                        "Synthetic demonstration rule without elapsed-time duration threshold; flat temperature on an already-hot engine is normal.",
                        refs));
                }
            }

            if (ects.Count >= 1 && iats.Count >= 1)
            {
                evaluatedDisagreementRule = true;
                DecodedDiagnosticMeasurement latestEct = ects[^1];
                DecodedDiagnosticMeasurement latestIat = iats[^1];
                long ectC = ScaleToTargetExponent(latestEct.Value!.Value, 0);
                long iatC = ScaleToTargetExponent(latestIat.Value!.Value, 0);

                if (ectC <= -35 && iatC >= 0)
                {
                    ImmutableArray<DiagnosticEvidenceReference> refs = new[] { latestEct.EvidenceReference, latestIat.EvidenceReference }
                        .Where(static r => r is not null)
                        .Cast<DiagnosticEvidenceReference>()
                        .ToImmutableArray();
                    findings.Add(new DiagnosticAnomalyFinding(
                        "ovl.rule.demo.ect_iat_disagreement",
                        "1.0.0",
                        IsSyntheticDemonstration: true,
                        "Cross-sensor thermal disagreement between ECT and IAT",
                        $"On ECU '{group.Key.Ecu}' (clockSegment={group.Key.SegmentId}), live obd.coolant_temp={ectC} degC diverges sharply from obd.intake_air_temp={iatC} degC.",
                        [
                            $"obd.coolant_temp={ectC} degC vs obd.intake_air_temp={iatC} degC on same ECU '{group.Key.Ecu}'",
                        ],
                        [
                            "Open-circuit ECT thermistor or unplugged ECT harness connector (-40 degC rail)",
                            "Sub-zero cold-soaked engine bay with heat-soaked intake duct (unlikely >35 degC delta)",
                        ],
                        [
                            "Verify cold-soak temperatures with external IR thermometer and inspect ECT connector",
                        ],
                        "Synthetic demonstration cross-sensor rule; real soak diagnostics require confirmed engine-off soak time.",
                        refs));
                }
            }

            // Rule 4: Bank 1 vs Bank 2 fuel-trim imbalance (synthetic demo delta >= 15%).
            List<DecodedDiagnosticMeasurement> ltft1 = group.Where(m => m.SignalId == "obd.long_term_fuel_trim_bank1").ToList();
            List<DecodedDiagnosticMeasurement> ltft2 = group.Where(m => m.SignalId == "obd.long_term_fuel_trim_bank2").ToList();
            List<DecodedDiagnosticMeasurement> stft1 = group.Where(m => m.SignalId == "obd.short_term_fuel_trim_bank1").ToList();
            List<DecodedDiagnosticMeasurement> stft2 = group.Where(m => m.SignalId == "obd.short_term_fuel_trim_bank2").ToList();

            if (ltft1.Count >= 1 && ltft2.Count >= 1)
            {
                evaluatedTrimBalanceRule = true;
                DecodedDiagnosticMeasurement b1Ltft = ltft1[^1];
                DecodedDiagnosticMeasurement b2Ltft = ltft2[^1];
                long b1Scaled = ScaleToTargetExponent(b1Ltft.Value!.Value, -5);
                long b2Scaled = ScaleToTargetExponent(b2Ltft.Value!.Value, -5);

                DecodedDiagnosticMeasurement? b1Stft = stft1.Count > 0 ? stft1[^1] : null;
                DecodedDiagnosticMeasurement? b2Stft = stft2.Count > 0 ? stft2[^1] : null;
                if (b1Stft is not null && b2Stft is not null)
                {
                    b1Scaled += ScaleToTargetExponent(b1Stft.Value!.Value, -5);
                    b2Scaled += ScaleToTargetExponent(b2Stft.Value!.Value, -5);
                }

                long diffScaled = Math.Abs(b1Scaled - b2Scaled);
                if (diffScaled >= 1_500_000L) // >= 15.00000 % synthetic delta
                {
                    string b1Pct = (b1Scaled / 100_000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    string b2Pct = (b2Scaled / 100_000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    ImmutableArray<DiagnosticEvidenceReference> refs = new[] { b1Ltft.EvidenceReference, b2Ltft.EvidenceReference, b1Stft?.EvidenceReference, b2Stft?.EvidenceReference }
                        .Where(static r => r is not null)
                        .Cast<DiagnosticEvidenceReference>()
                        .ToImmutableArray();
                    findings.Add(new DiagnosticAnomalyFinding(
                        "ovl.rule.demo.fuel_trim_bank_imbalance",
                        "1.0.0",
                        IsSyntheticDemonstration: true,
                        "Bank 1 vs Bank 2 fuel-trim divergence outside synthetic balance band",
                        $"On ECU '{group.Key.Ecu}' (clockSegment={group.Key.SegmentId}), total fuel trim differed between Bank 1 ({b1Pct}%) and Bank 2 ({b2Pct}%).",
                        [
                            $"Same-ECU same-segment comparison: Bank 1={b1Pct}%, Bank 2={b2Pct}% (absolute delta >= 15% synthetic demo threshold)",
                        ],
                        [
                            "Single-bank intake runner vacuum leak or exhaust manifold leak upstream of primary O2/AFR sensor",
                            "Bank-specific injector restriction/leak or biased upstream O2/AFR sensor",
                            "Transient split closed/open-loop bank condition if operating state was not verified warm steady idle",
                        ],
                        [
                            "Verify closed-loop fuel-system status (PID 0x03) and steady warm operating condition",
                            "Intake/exhaust smoke leak test and Bank 1 vs Bank 2 O2/AFR sensor comparison",
                        ],
                        "Synthetic demonstration threshold (>=15% bank delta); dual-bank rules do not apply to inline single-bank engines.",
                        refs));
                }
            }

            // Rule 5: Running control-module voltage outside synthetic demo band (<11.5 V or >15.5 V).
            List<DecodedDiagnosticMeasurement> volts = group.Where(m => m.SignalId == "obd.control_module_voltage").ToList();
            if (volts.Count >= 1 && rpms.Count >= 1)
            {
                long maxRpm = rpms.Max(m => ScaleToTargetExponent(m.Value!.Value, -2));
                if (maxRpm >= 60_000)
                {
                    evaluatedVoltageRule = true;
                    DecodedDiagnosticMeasurement latestV = volts[^1];
                    long mv = ScaleToTargetExponent(latestV.Value!.Value, -3);
                    if (mv < 11_500 || mv > 15_500)
                    {
                        string voltsText = (mv / 1_000.0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
                        string kindText = mv < 11_500 ? "under-voltage" : "over-voltage";
                        ImmutableArray<DiagnosticEvidenceReference> refs = new[] { latestV.EvidenceReference, rpms[^1].EvidenceReference }
                            .Where(static r => r is not null)
                            .Cast<DiagnosticEvidenceReference>()
                            .ToImmutableArray();
                        findings.Add(new DiagnosticAnomalyFinding(
                            "ovl.rule.demo.voltage_out_of_demo_band",
                            "1.0.0",
                            IsSyntheticDemonstration: true,
                            $"Control-module supply {kindText} while engine running",
                            $"On ECU '{group.Key.Ecu}' (clockSegment={group.Key.SegmentId}), live obd.control_module_voltage={voltsText} V during running RPM (>= 600 rpm), outside synthetic demo band [11.5, 15.5] V.",
                            [
                                $"Valid live obd.control_module_voltage={voltsText} V paired with running RPM on ECU '{group.Key.Ecu}'",
                            ],
                            [
                                "High resistance / voltage drop in ECM power feed, ground strap, or ignition switch vs actual alternator fault",
                                "Temporary smart-charging / BMS regenerative regulation state (confirm at battery posts under load)",
                            ],
                            [
                                "Calibrated multimeter voltage measurement directly across 12V battery posts and alternator B+",
                                "Positive and ground cable voltage-drop test under electrical load",
                            ],
                            "Synthetic demonstration voltage band only; smart-charging vehicles adjust charging voltage by battery state and temperature.",
                            refs));
                    }
                }
            }
        }

        if (!evaluatedStuckRule && (measurements.Any(m => m.SignalId == "obd.coolant_temp") || measurements.Any(m => m.SignalId == "obd.engine_speed")))
        {
            inconclusive.Add("NotAssessed (ovl.rule.demo.stuck_ect_during_run): requires >= 4 valid live Service 01 ECT and RPM readings sharing the same named ECU and clock segment.");
        }

        if (!evaluatedDisagreementRule && (measurements.Any(m => m.SignalId == "obd.coolant_temp") || measurements.Any(m => m.SignalId == "obd.intake_air_temp")))
        {
            inconclusive.Add("NotAssessed (ovl.rule.demo.ect_iat_disagreement): requires live Service 01 ECT and IAT readings sharing the same named ECU and clock segment.");
        }

        if (!evaluatedTrimBalanceRule && (measurements.Any(m => m.SignalId == "obd.long_term_fuel_trim_bank1") || measurements.Any(m => m.SignalId == "obd.long_term_fuel_trim_bank2")))
        {
            inconclusive.Add("NotAssessed (ovl.rule.demo.fuel_trim_bank_imbalance): requires live Service 01 Bank 1 and Bank 2 LTFT readings sharing the same named ECU and clock segment.");
        }

        if (!evaluatedVoltageRule && measurements.Any(m => m.SignalId == "obd.control_module_voltage"))
        {
            inconclusive.Add("NotAssessed (ovl.rule.demo.voltage_out_of_demo_band): requires live Service 01 control-module voltage paired with running RPM (>= 600 rpm) in the same named ECU and clock segment.");
        }

        return new DiagnosticRuleEvaluationResult([.. findings], [.. inconclusive]);
    }

    public static IReadOnlyList<DiagnosticAnomalyFinding> Evaluate(
        IReadOnlyList<DecodedDiagnosticMeasurement> measurements,
        IReadOnlyList<ParsedDiagnosticTroubleCode> dtcs) =>
        EvaluateWithContext(measurements, dtcs).Findings;

    private static long ScaleToTargetExponent(FixedPointValue value, sbyte targetExponent)
    {
        if (value.ScaleExponent == targetExponent)
        {
            return value.Mantissa;
        }

        long scaled = value.Mantissa;
        if (value.ScaleExponent > targetExponent)
        {
            for (int i = targetExponent; i < value.ScaleExponent; i++)
            {
                scaled = checked(scaled * 10L);
            }
        }
        else
        {
            for (int i = value.ScaleExponent; i < targetExponent; i++)
            {
                scaled /= 10L;
            }
        }

        return scaled;
    }
}
