using System.Collections.Frozen;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Curated, versioned offline guided-investigation templates for high-value automotive fault families.</summary>
public static class GuidedInvestigationCatalog
{
    public const string CatalogVersion = "1.0.0";

    private static readonly GuidedInvestigationTemplate MisfireTemplate = new(
        "ovl.guide.misfire.v1",
        "Engine Misfire Investigation (P0300 / P0301-P0306)",
        ["P0300", "P0301", "P0302", "P0303", "P0304", "P0305", "P0306"],
        "ECU crank-speed acceleration monitor detected combustion torque variation exceeding calibration threshold on one or all cylinders.",
        CatalogVersion,
        ["obd.engine_speed", "obd.calculated_engine_load", "obd.coolant_temp", "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2", "obd.maf_air_flow", "obd.fuel_rail_gauge_pressure", "obd.control_module_voltage"],
        [
            "Oscilloscope secondary ignition / primary coil ramp waveform ('front door' check)",
            "Injector current clamp & pintle-hump waveform check",
            "Mechanical cylinder compression & leak-down gauge test",
            "Intake smoke leak check (if idle lean trim accompanies misfire)",
        ],
        [
            MakeHypothesis("misfire.ignition", "Secondary/Primary Ignition Breakdown", "Weak spark plug, carbon-tracked boot, COP driver fault, or low coil supply under load.",
                ["obd.engine_speed", "obd.calculated_engine_load", "obd.control_module_voltage"],
                ["Misfire worsens under high cylinder pressure / high load with normal fuel trims", "Ignition coil power/ground voltage drop exceeds specification"],
                ["Fuel rail pressure severely below target or bank fuel trims strongly lean at idle"],
                ["Oscilloscope primary current ramp and secondary kV burn-line test", "Swap suspected coil/plug to known-good cylinder only for verification (record result)"]),
            MakeHypothesis("misfire.fuel_delivery", "Fuel Injector / Rail Pressure Imbalance", "Clogged, leaking, or electrically weak injector or unstable high-pressure/port rail supply.",
                ["obd.fuel_rail_gauge_pressure", "obd.fuel_pressure", "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2"],
                ["Single-bank or all-bank positive/negative fuel trims outside normal tolerance", "Fuel rail pressure deviates from requested/expected range under load"],
                ["Fuel pressure stable and trims within +-5% while single-cylinder ignition waveform shows breakdown"],
                ["Manual fuel pressure gauge verification and injector balance/drop test", "Injector coil resistance & scope drive pulse check"]),
            MakeHypothesis("misfire.air_or_mechanical", "Unmetered Vacuum Leak or Mechanical Compression Loss", "Intake runner gasket leak at idle or low cylinder sealing (valve, ring, head gasket).",
                ["obd.intake_manifold_abs_pressure", "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.maf_air_flow"],
                ["High positive fuel trims at idle improving under higher RPM/load", "Elevated intake manifold absolute pressure at warm idle"],
                ["Idle and cruise fuel trims balanced with normal MAP vacuum"],
                ["Engine-off smoke leak test", "Relative compression scope test & wet/dry compression gauge test"]),
        ],
        [
            MakeRef("SAE International", "SAE J2012 / ISO 15031-6 Standardized Misfire DTC Allocation", "SAE J2012", "2024", "Generic SAE J2012", "Defines P0300-P0306 framework; misfire thresholds remain OEM calibration specific."),
            MakeRef("Pico Technology Automotive", "PicoScope Guided Tests: Ignition, Fuel & Relative Compression Principles", "https://www.picoauto.com/library/automotive-guided-tests", "2024", "Multi-make Front-Door Diagnostics", "Recommended oscilloscope checks distinguishing ignition, injector, and compression faults."),
        ]);

    private static readonly GuidedInvestigationTemplate LeanMixtureTemplate = new(
        "ovl.guide.mixture.v1",
        "Fuel Trim / Air-Fuel Mixture Investigation (P0171 / P0174 / P0172 / P0175)",
        ["P0171", "P0174", "P0172", "P0175"],
        "ECU closed-loop fuel control reached positive (lean) or negative (rich) adaptive fuel-trim threshold.",
        CatalogVersion,
        ["obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2", "obd.maf_air_flow", "obd.intake_manifold_abs_pressure", "obd.engine_speed", "obd.coolant_temp", "obd.fuel_pressure", "obd.fuel_rail_gauge_pressure", "obd.commanded_air_fuel_equiv_ratio"],
        [
            "Intake & EVAP smoke leak test from MAF housing to intake ports",
            "External calibrated fuel-pressure / volume flow gauge",
            "Exhaust back-pressure / pre-catalyst exhaust leak smoke or ultrasonic check",
        ],
        [
            MakeHypothesis("mixture.unmetered_air", "Post-MAF Unmetered Air / Vacuum Leak", "Crack in intake duct, PCV hose, brake booster, or intake gasket drawing unmeasured air.",
                ["obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2", "obd.maf_air_flow", "obd.engine_speed"],
                ["Positive trims elevated at idle and drop markedly toward 0% at steady 2500+ RPM"],
                ["Positive trims worsen under higher engine load / higher RPM"],
                ["Intake smoke test and PCV diaphragm seal inspection"]),
            MakeHypothesis("mixture.fuel_delivery", "Insufficient Fuel Pressure or Restricted Delivery", "Weak in-tank pump, clogged filter, failing pressure regulator, or biased rail sensor.",
                ["obd.fuel_pressure", "obd.fuel_rail_gauge_pressure", "obd.short_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.calculated_engine_load"],
                ["Both Bank 1 and Bank 2 skew similarly and trims worsen under higher load/demand", "Measured fuel rail pressure lags target"],
                ["Trims improve immediately as RPM/load rise (classic vacuum leak pattern)"],
                ["Mechanical fuel-pressure & residual-pressure leak-down test", "Current-clamp fuel-pump waveform inspection"]),
            MakeHypothesis("mixture.maf_or_o2_bias", "Skewed MAF Airflow or Upstream O2/A-F Reporting", "Contaminated hot-wire MAF under-reporting airflow, or upstream exhaust leak biasing lambda sensor.",
                ["obd.maf_air_flow", "obd.commanded_air_fuel_equiv_ratio", "obd.intake_air_temp"],
                ["Bank 1 vs Bank 2 imbalance (single-bank P0171 or P0174 points toward bank-specific air/exhaust/injector issue)", "Plausible airflow disagreement relative to engine displacement and RPM at WOT"],
                ["Single-bank leak confirmed physically"],
                ["Inspect MAF element contamination & clean-air ducting", "Pre-sensor exhaust leak check (false air draws lambda lean)"]),
        ],
        [
            MakeRef("SAE International", "SAE J1979 Closed-Loop Fuel System & Trim Definitions (Service 01 PIDs 03/06-09)", "SAE J1979", "2024", "OBD-II Standardized", "Standardizes fuel-system state and bank trim formulas; adaptive lean/rich thresholds are OEM specific."),
            MakeRef("ISO", "ISO 15031-6 Mixture Adaptation DTC Classification", "ISO 15031-6", "2024", "OBD-II Standardized", "Standardizes P0171/P0174 (Bank 1/2 Lean) and P0172/P0175 (Bank 1/2 Rich)."),
        ]);

    private static readonly GuidedInvestigationTemplate CoolingTemplate = new(
        "ovl.guide.cooling.v1",
        "Cooling System Warm-Up Investigation (P0128)",
        ["P0128"],
        "Measured Engine Coolant Temperature (ECT) failed to reach calibration warm-up threshold within expected run time/distance.",
        CatalogVersion,
        ["obd.coolant_temp", "obd.intake_air_temp", "obd.ambient_air_temp", "obd.engine_run_time", "obd.vehicle_speed"],
        [
            "Non-contact IR pyrometer comparison on upper radiator hose, thermostat housing, and cylinder head",
            "ECT sensor NTC resistance vs temperature measurement (disconnected thermistor check)",
        ],
        [
            MakeHypothesis("cooling.thermostat_open", "Thermostat Stuck Open or Opening Early", "Mechanical thermostat valve allows continuous radiator circulation during warm-up.",
                ["obd.coolant_temp", "obd.engine_run_time", "obd.vehicle_speed"],
                ["ECT rises slowly and drops/stagnates below ~75-85 degC at highway speed while upper radiator hose warms gradually alongside engine"],
                ["Upper radiator hose stays cold while cylinder head reaches normal operating temperature (>85 degC), pointing to ECT electrical bias"],
                ["Physical upper vs lower radiator hose temperature tracking with IR thermometer during cold start"]),
            MakeHypothesis("cooling.ect_bias", "ECT Sensor Negative Bias / High Circuit Resistance", "Corroded connector, weak ground reference, or shifted NTC thermistor under-reporting actual coolant temperature.",
                ["obd.coolant_temp", "obd.intake_air_temp", "obd.ambient_air_temp"],
                ["Cold-soak ECT disagrees sharply with IAT/Ambient before start", "Actual physical hose temperature measured warm while ECU reports low degC"],
                ["Cold-soak ECT matches IAT/Ambient within a few degrees and both hoses remain cool"],
                ["Measure 5V sensor reference, sensor ground offset, and NTC resistance at known temperature"]),
        ],
        [
            MakeRef("SAE International", "SAE J1979 Coolant Temperature & Run-Time PIDs (PID 05 / PID 1F)", "SAE J1979", "2024", "OBD-II Standardized", "Provides standardized ECT and engine run-time telemetry; P0128 warm-up model is OEM specific."),
        ]);

    private static readonly GuidedInvestigationTemplate TimingCorrelationTemplate = new(
        "ovl.guide.timing.v1",
        "Crankshaft / Camshaft Timing Correlation Investigation (P0016 / P0018)",
        ["P0016", "P0018"],
        "ECU measured excessive phase deviation between crankshaft position (CKP) and Bank 1 / Bank 2 intake camshaft position (CMP).",
        CatalogVersion,
        ["obd.engine_speed", "obd.coolant_temp", "obd.timing_advance", "obd.control_module_voltage"],
        [
            "Dual/multi-channel oscilloscope capture of CKP + CMP sensors overlaid against known-good reference teeth",
            "Mechanical engine oil pressure gauge verification at hot idle and 2000 RPM",
            "VVT Oil Control Valve (OCV) current-ramp & mechanical spool freedom inspection",
        ],
        [
            MakeHypothesis("timing.vvt_ocv_oil", "VVT Oil Control Valve / Low Oil Pressure Bias", "Contaminated oil screen, sticky OCV spool, or low oil supply holding phaser off-target.",
                ["obd.engine_speed", "obd.coolant_temp"],
                ["VVT actual cam angle diverges from target mainly when oil is hot or during active VVT command"],
                ["Constant phase offset present immediately from cold start/crank (typically mechanical timing jump)"],
                ["Compare OEM UDS cam target vs actual DID if supported, verify oil pressure and OCV screen cleanliness"]),
            MakeHypothesis("timing.chain_mechanical", "Timing Chain Elongation or Jumped Tooth / Locking Pin Failure", "Worn chain/tensioner or unlatched phaser lock pin shifts mechanical cam-to-crank phase.",
                ["obd.engine_speed", "obd.timing_advance"],
                ["Fixed angular offset visible across all RPM/oil temperatures", "Unpaired CKP/CMP correlation on one bank (P0016 Bank 1 vs P0018 Bank 2)"],
                ["Cam phase tracks target accurately once warm and only intermittent OCV lag occurs"],
                ["Scope CKP + CMP simultaneously and compare tooth alignment against OEM mechanical timing marks"]),
        ],
        [
            MakeRef("Pico Technology Automotive", "PicoScope Guided Tests: Crank & Cam Correlation Waveform Analysis", "https://www.picoauto.com/library/automotive-guided-tests", "2024", "Multi-make Front-Door Diagnostics", "Non-invasive CKP+CMP waveform alignment check before mechanical timing teardown."),
        ]);

    private static readonly GuidedInvestigationTemplate ElectricalCommTemplate = new(
        "ovl.guide.electrical_comm.v1",
        "ECU Supply Voltage / Bus Communication Investigation (P0562 / U0100)",
        ["P0562", "U0100"],
        "Control module detected low supply voltage or loss of periodic CAN communication from ECM/PCM.",
        CatalogVersion,
        ["obd.control_module_voltage", "obd.engine_speed", "obd.engine_run_time"],
        [
            "Multimeter / scope voltage-drop test across alternator B+, battery posts, and ECU ground straps under load",
            "Key-off CAN-H to CAN-L resistance check (expected ~60 ohms with two 120-ohm terminators)",
            "Dual-channel CAN-H / CAN-L oscilloscope differential integrity inspection",
        ],
        [
            MakeHypothesis("elec.low_supply", "Charging System, Weak Battery, or High-Resistance Feed/Ground", "Low terminal voltage causing ECM brownout or secondary U-code communication dropouts.",
                ["obd.control_module_voltage", "obd.engine_speed"],
                ["ECU reported Control Module Voltage drops below ~11.5-12.0V engine running or <10V cranking", "Multiple modules report correlated low-voltage / U-codes simultaneously"],
                ["ECU voltage steady ~13.5-14.4V while U0100 persists on isolated branch"],
                ["Measure actual battery post voltage vs ECU pin voltage under headlight/blower load"]),
            MakeHypothesis("comm.can_bus_wiring", "CAN Bus Wiring Fault / Termination / Module Wake Failure", "Corroded connector, open/shorted CAN pair, or blown ECM main relay fuse.",
                ["obd.control_module_voltage"],
                ["No response from target ECU while battery voltage at DLC/gateway is normal"],
                ["All ECUs reply normally on CAN with stable bus waveform; U0100 was transient history from battery disconnect"],
                ["Inspect CAN-H/CAN-L resistance key-off and scope differential bus signals"]),
        ],
        [
            MakeRef("ISO", "ISO 11898-2 High-Speed CAN Physical Layer & Termination Basics", "ISO 11898-2", "2024", "Standardized High-Speed CAN", "60-ohm nominal parallel termination and supply voltage-drop checks before condemning an ECU."),
        ]);

    private static readonly FrozenDictionary<string, GuidedInvestigationTemplate> TemplatesByCode = BuildCodeMap();

    public static GuidedInvestigationTemplate ResolveTemplate(ParsedDiagnosticTroubleCode dtc)
    {
        ArgumentNullException.ThrowIfNull(dtc);
        if (TemplatesByCode.TryGetValue(dtc.DisplayCode, out GuidedInvestigationTemplate? matched))
        {
            return matched;
        }

        return new GuidedInvestigationTemplate(
            "ovl.guide.unmapped.v1",
            $"General Evidence Investigation ({dtc.DisplayCode})",
            [dtc.DisplayCode],
            $"Code '{dtc.DisplayCode}' ({dtc.CodeFormat}, namespace={dtc.Namespace}) has no curated fault-family template in local knowledge; manual OEM documentation verification is required.",
            CatalogVersion,
            ["obd.control_module_voltage", "obd.coolant_temp", "obd.engine_speed", "obd.calculated_engine_load", "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1"],
            [
                "Verify exact OEM definition, setting conditions, and wiring schematic for exact model/year/market/ECU",
                "Check module supply voltage, grounds, and physical connector pins at the reporting ECU",
            ],
            [
                MakeHypothesis("unmapped.circuit_or_power", "Supply Voltage, Ground, or Harness Connector Issue", "Check electrical fundamentals before suspecting ECU/actuator replacement.",
                    ["obd.control_module_voltage"],
                    ["Abnormal control module voltage or intermittent loss events during capture"],
                    ["Supply and ground verified within OEM voltage-drop limits"],
                    ["Loaded voltage-drop check on sensor/actuator power and ground"]),
                MakeHypothesis("unmapped.oem_specific", "Unmapped OEM-Specific Mechanical or Subsystem Condition", "Exact meaning requires OEM workshop manual for the reporting module.",
                    ["obd.engine_speed", "obd.coolant_temp"],
                    ["Supporting freeze-frame or imported/enhanced DID observations aligned with code setting time"],
                    ["None locally — awaiting OEM diagnostic procedure"],
                    ["Inspect OEM TSBs and test-plan measurements using verified manufacturer documentation"]),
            ],
            [
                MakeRef("OpenVehicleLab Engineering Policy", "SAE J2012 / ISO 14229-1 Unmapped & Manufacturer Code Preservation Rule", "https://github.com/kamalkss/OpenVehicleLab", "2026", "Generic Policy", "Unknown/manufacturer codes remain preserved verbatim and require exact OEM manual verification before repair."),
            ]);
    }

    private static DiagnosticSourceReference MakeRef(
        string publisher,
        string title,
        string documentOrUrl,
        string revisionDate,
        string applicability,
        string supportedClaim) =>
        new(
            publisher,
            title,
            documentOrUrl,
            revisionDate,
            RetrievalDate: "2026-12-14",
            Market: "Global",
            applicability,
            AccessAndRedistribution: "Standards / vendor summary reference only (no OEM manual copied)",
            ClaimType: "Guided Investigation Reference",
            supportedClaim);

    private static FrozenDictionary<string, GuidedInvestigationTemplate> BuildCodeMap()
    {
        var dict = new Dictionary<string, GuidedInvestigationTemplate>(StringComparer.OrdinalIgnoreCase);
        GuidedInvestigationTemplate[] curated =
        [
            MisfireTemplate,
            LeanMixtureTemplate,
            CoolingTemplate,
            TimingCorrelationTemplate,
            ElectricalCommTemplate,
        ];

        foreach (GuidedInvestigationTemplate tpl in curated)
        {
            foreach (string code in tpl.ApplicableCodes)
            {
                dict[code] = tpl;
            }
        }

        return dict.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static GuidedInvestigationHypothesis MakeHypothesis(
        string id,
        string title,
        string mechanism,
        ImmutableArray<string> signals,
        ImmutableArray<string> supportingCriteria,
        ImmutableArray<string> contradictingCriteria,
        ImmutableArray<string> externalTests) =>
        new(
            id,
            title,
            mechanism,
            signals,
            supportingCriteria,
            contradictingCriteria,
            externalTests,
            InvestigationHypothesisStatus.NotAssessed,
            ObservedSupportingEvidence: [],
            ObservedContradictingEvidence: [],
            MissingEvidence: [],
            EvidenceReferences: []);
}
