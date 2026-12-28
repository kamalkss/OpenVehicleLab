# 03 · Diagnostics, OBD, UDS, and Applicability

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Paths use `C = src/OpenVehicleLab.Core/`, `CLI = src/OpenVehicleLab.Cli/`, `CT = tests/OpenVehicleLab.Core.Tests/`, `ST = tests/OpenVehicleLab.Storage.Tests/`. Compare [DIAGNOSTICS.md](../architecture/DIAGNOSTICS.md), [SUPPORTED_PIDS.md](../reference/SUPPORTED_PIDS.md), and [VEHICLE_DEFINITIONS_AND_GUIDED_DIAGNOSTICS.md](../research/VEHICLE_DEFINITIONS_AND_GUIDED_DIAGNOSTICS.md).

## Diagnostic decoding and applicability pipeline

```mermaid
flowchart TD
    ENV["Raw envelopes (ovl.obd.raw.v1 / ovl.uds.raw.v1)"] --> P1["Pass 1: Correlated capability bitmaps (ObdCapabilityTracker)"]
    P1 --> P2["Pass 2: Decode per (NamedECU, Service, Param, Frame)"]
    P2 --> PID["ObdPidDecoder + ObdPidCatalog (v2.1, 35 PIDs)"]
    P2 --> SPEC["Specialized: PID 01 / 02 / 03 / 24-3B / S06"]
    P2 --> DTC["ObdDtcParser (S03/07/0A) & UdsEnhancedDecoder (0x19/0x22)"]
    VDEF["VehicleDefinitionPack (ovl.vehicle-def.v1)"] --> EVAL["VehicleDefinitionEvaluator (blocks decoding if Incompatible/Insufficient)"]
    EVAL --> DTC
    IMP["Imported CSV samples (ReportedSample)"] --> INV["OfflineDiagnosticInvestigator"]
    PID --> INV
    SPEC --> INV
    DTC --> INV
    INV --> RULES["SyntheticSensorAnomalyRules (isolated by ECU + ClockSegment)"]
    INV --> GUIDE["GuidedInvestigationEvaluator (templates, no numeric confidence)"]
```

* **SAE J1979 Services 01/02/06 & PIDs (`C/Diagnostics/ObdPidCatalog.cs:10-162`, `ObdPidDecoder.cs:11-419`):**
  * `ObdPidCatalog` (`DefinitionVersion = "2.1"`) covers 35 single-value PIDs (`0x04`–`0x5C`) using exact `FixedPointValue` math where decimal-exact (e.g. `100/128 = 78125 * 10^-5`, `0.079 = 79 * 10^-3`, `((A*256)+B)*25*10^-2`) and explicitly documents rounding (`IsExactFixedPoint: false`) on `/255` and `/65536` formulas.
  * `ObdPidDecoder.DecodeResponse` (`lines 72-330`) enforces request-response correlation (`expectedService`, `expectedPid`, `expectedFrame`), separates `0x7F` negative responses (`0x78` -> `ResponsePending`, `0x11/0x12` -> `Unsupported`), distinguishes `Unsupported` from `Supported` without an offline decoder (`lines 271-294`), and preserves `Valid(0)` without sentinel fallback.
  * Specialized decoders cover `0x01` (`ObdMonitorStatus.cs:15-46`), `0x02` freeze-frame trigger (`ObdPidDecoder.cs:332-380`), `0x03` dual fuel-system status (`ObdFuelSystemStatus.cs:21-108` rejecting reserved/multi-bit codes), wideband O2/AFR `0x24`–`0x2B` / `0x34`–`0x3B` (`ObdOxygenSensorReading.cs:35-202`), and Service `06` raw MID/TID/UASID preservation (`ObdMonitorTestResult.cs:21-60`). Narrowband O2 (`0x14`–`0x1B`) is unit-tested in `ObdOxygenSensorReading` while `OfflineDiagnosticInvestigator.cs:284` leaves it `Supported (Undecoded)` for v1 fixture compatibility (`SUPPORTED_PIDS.md:53`).
* **Capability tracking & conflict detection (`C/Diagnostics/ObdCapabilityTracker.cs:11-245`):** Keys support bitmaps (`0x00, 0x20, ..., 0xC0`) by `(NamedECU, ServiceId)`, keeps anonymous bitmaps unmerged (`lines 46-60`), flags `PartialDiscovery(ContinuationPending)` when continuation bit `0x20`/`0x40` is set without the next bitmap (`lines 179-191`), and records `ObdCapabilityConflict` whenever a positive response contradicts a bitmap (`lines 72-84, 134-144`).
* **DTCs, UDS `0x19`/`0x22`, and vehicle applicability (`ObdDtcParser.cs`, `UdsEnhancedDecoder.cs`, `VehicleDefinitionLoader.cs`, `VehicleDefinitionEvaluator.cs`):**
  * `ObdDtcParser` (`lines 16-361`) parses 5-char manual J2012 codes and Services `03/07/0A` raw bytes (`P0/P2/P34-P39/C0/B0/U0` standard vs `ManufacturerSpecific` vs `Reserved`), never fabricating freeze-frame links or descriptions for `P1xxx`.
  * `UdsEnhancedDecoder.ParseReadDtcInformation` (`lines 19-194`) handles `0x19` sub-functions `0x02` and `0x0A`, masks status bytes by `statusAvailabilityMask` (`line 148`), records unsupported status bits (`lines 149-152`), isolates inactive `0x0A` capability DTCs into `SupportedNotDetectedCodes` (`lines 174-181`), and formats unfamiliar 3-byte DTCs verbatim as `UDS-0xXXXXXX` (`line 403`).
  * `VehicleDefinitionLoader` (`lines 13-777`) caps packs at `256 KiB`, `MaxDepth = 16`, `MaxSignals = 128`, `MaxExamplesPerSignal = 16`, rejects overlapping bit/byte ranges (`lines 374-381`), and validates decimal-to-`FixedPointValue` bounds across the full raw integer range (`lines 470-512`). `VehicleDefinitionEvaluator` (`lines 21-138`) caps self-attested packs below `VerifiedApplicable` unless `independentlyVerified == true` and blocks `0x22` decoding for `Incompatible` or `InsufficientVehicleInfo`.
* **CSV import, guided investigation, history & comparison (`Csv*`, `Guided*`, `SessionSignalComparer`, `FaultRecurrenceAnalyzer`):**
  * `CsvImportObservationSource.cs:36-52` locks `AcquisitionMethod.FileImport` to `ProvenanceVerification.Unverified` and never fabricates raw bus bytes.
  * `OfflineDiagnosticInvestigator.cs:451-486` isolates freeze-frame associations by `(NamedECU, Frame)` and refuses to merge anonymous freeze-frames.
  * `SyntheticSensorAnomalyRules.cs:13-326` groups live rules strictly by `(NamedECU, ClockSegmentId)`, marks synthetic rules `IsSyntheticDemonstration: true`, and emits `InconclusiveAssessments` when ECUs are anonymous or multiple segments exist.
  * `SessionSignalComparer.cs:13-206` refuses mismatched `SignalId` or incompatible units, computes descriptive statistics per `ClockSegment`, and discloses relative elapsed-time alignment without claiming simultaneous capture.
  * `FaultRecurrenceAnalyzer.cs:11-131` keys recurrence by `(DisplayCode, Namespace, ReportingEcu)` and refuses to declare a fault repaired if the latest session is incomplete or lacked a clean DTC scan (`lines 119-130`).

## Findings

### F-DG1 · `CsvImportObservationSource` fabricates monotonic 1-tick steps inside an active timed `ClockSegment` when a timestamp cell is invalid or blank

* **Severity:** Medium · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Diagnostics/CsvImportObservationSource.cs` (`ReadCoreAsync`, lines `156-198`).
* **Source evidence:**
  * Lines `157-187`: when `TimestampKind != CsvTimestampKind.MissingTime` (e.g., `RelativeSeconds` at `1_000_000 Hz` or `DeviceOrWallClockUnspecifiedTimezone` at `1_000 Hz`), valid rows parse `parsedTicks` and open a new `ClockSegment` on backward jumps (`parsedTicks < prevTicks.Value`).
  * Lines `192-197`: `else` (meaning a row in a timed CSV has a blank or unparseable timestamp cell) executes `rowTicks = prevTicks.HasValue ? prevTicks.Value + 1 : rowIndex; prevTicks = rowTicks;` inside the **existing** `currentSegmentId` without opening a new `ClockSegment`, emitting a `QualityEvent`, or recording a warning.
* **Reproduction procedure:** Import a `GenericWide` CSV with `Seconds` column (`RelativeSeconds`, `1_000_000 Hz`) having rows `0.000`, `1.000`, `BAD_TS`, `2.000`.
* **Expected vs Actual behaviour:**
  * *Expected:* Unparseable/missing timestamp cells in a timed import either reject the row's time coordinate (new `import-no-time` segment or `QualityEvent`) or fault/warn explicitly, rather than inventing a 1-microsecond (`+1` tick) step in the active `1 MHz` clock segment.
  * *Actual:* Row 3 is stamped at `1_000_001` ticks (`1.000001 s`, indistinguishable from a genuine microsecond sample), skewing `SignalChartProjection` slopes and `SignalSummaryStatistics.AverageRateOfChangePerSecond`.
* **Consequences:** Distorted time-series deltas and rate-of-change statistics on CSV logs containing occasional blank or malformed timestamp rows.
* **Recommendation:** Open a distinct `ClockSegment` (or `import-no-time` segment / explicit `QualityEvent` or row-level import rejection policy) when a timed CSV row lacks a parseable timestamp rather than synthesizing `prevTicks + 1` in a `1 MHz`/`1 kHz` segment.
* **Dependencies:** None.
* **Acceptance criteria:** Malformed/blank timestamp cells in timed CSVs never silently receive `prevTicks + 1` within a timed segment; regression test added to `CsvImportAndComparisonTests`.

### F-DG2 · `DiagnosticSensorCatalogBuilder` merges CSV `ImportedMeasurements` across channels/provenance by `SignalId` alone and reports `min`/`max` via `double` ordering

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Diagnostics/DiagnosticSensorCatalogBuilder.cs:227-305`, `73-74, 248-249`.
* **Source evidence:**
  * Lines `229`: `report.ImportedMeasurements.GroupBy(static m => m.SignalId, StringComparer.Ordinal)` groups strictly by `SignalId`, ignoring `Channel` and `Unit`.
  * Lines `73-74` and `248-249`: `OrderBy(ToDouble)` converts `FixedPointValue` to IEEE-754 `double`, which can lose precision for `Int64` mantissas `> 2^53` (though typical automotive values are well within `2^53`).
* **Reproduction procedure:** Inspect a session containing `SyntheticSample` records for the same `SignalId` across two distinct `Channel`s or `Unit`s.
* **Expected vs Actual behaviour:**
  * *Expected:* Distinct channels/units remain separated (or unit mismatch flagged).
  * *Actual:* All `ImportedMeasurements` sharing a `SignalId` collapse into one catalog row taking the first/last unit.
* **Consequences:** Minor unless multi-channel `SampleObservationEvent` streams emit identical `SignalId` values with different channels or units.
* **Recommendation:** Group `ImportedMeasurements` by `(SignalId, Channel, Unit)` or flag unit mismatches explicitly in `DiagnosticSensorCatalogBuilder`.
* **Dependencies:** None.
* **Acceptance criteria:** Samples with identical `SignalId` but distinct `Channel` or `Unit` are never silently merged into one min/max range.

### F-DG3 · `DiagnosticResearchLinkBuilder` redaction misses forward-slash Windows paths and punctuation-wrapped VIN tokens

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Diagnostics/DiagnosticResearchLinkBuilder.cs` (`SanitizeText`, `IsPathToken`, `IsVinLikeToken`, lines `57-84, 153-209`).
* **Source evidence:**
  * `IsPathToken` (`lines 153-174`) checks `C:\...` (`token[2] == '\\'`), UNC `\\...`, and 7 POSIX prefixes (`/Users/`, `/home/`, `/var/`, `/etc/`, `/tmp/`, `/mnt/`, `/opt/`), omitting forward-slash Windows paths (`C:/Users/alice/log.csv`) and relative paths (`..\captures\run1`).
  * `IsVinLikeToken` (`lines 176-209`) trims only `'"'`, `'\''`, `','`, `';'` (`line 68`), so `(1HGCM82633A004352)` or `VIN:1HGCM82633A004352` is not recognized as a 17-char VIN token.
* **Reproduction procedure:** Call `DiagnosticResearchLinkBuilder.SanitizeText("C:/Users/demo/cap.csv (1HGCM82633A004352)")`.
* **Expected vs Actual behaviour:**
  * *Expected:* Both the path and the VIN are redacted before building the DuckDuckGo search URL.
  * *Actual:* Both tokens pass through unredacted into the query string.
* **Consequences:** User-edited research queries containing forward-slash paths or parenthesized/prefixed VINs are not sanitized before browser launch.
* **Recommendation:** Recognize `[A-Za-z]:/` in `IsPathToken` and scan alphanumeric 17-character substrings (or trim `()[]{}:.` delimiters) in `IsVinLikeToken`.
* **Dependencies:** None.
* **Acceptance criteria:** Positive and negative unit tests in `DesktopAndCorrelationRegressionTests` covering `C:/...`, `(VIN)`, and `VIN:...` without false-positive redaction of normal diagnostic terms.
