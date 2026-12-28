# 02 · Core Domain and Protocols

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Paths use `C = src/OpenVehicleLab.Core/`, `P = src/OpenVehicleLab.Protocol/`, `W = src/OpenVehicleLab.Adapters.Wire/`, `CT = tests/OpenVehicleLab.Core.Tests/`, `PT = tests/OpenVehicleLab.Protocol.Tests/`. Compare [EVIDENCE.md](../contracts/EVIDENCE.md), [CANONICAL.md](../contracts/CANONICAL.md), [WIRE.md](../contracts/WIRE.md), and [SYNTHETIC_CONTROL.md](../contracts/SYNTHETIC_CONTROL.md).

## Core evidence, quality, and time model (`OpenVehicleLab.Core`)

* **Evidence & provenance dimensions (`C/Evidence/`):** `Provenance.cs:9-80` keeps `EvidenceOrigin` (`Synthetic | Physical | Unknown`), `AcquisitionMethod` (`Generator | LiveAdapter | FileImport`), and `ProvenanceVerification` (`Unverified | SyntheticDeclared | Verified`) independent, enforcing in constructor invariants (`lines 31-48`) that `FileImport` can never assert `Verified` and `Unknown` origin can never be `Verified`. `DomainValidation.cs:8-137` enforces strict UTF-8 without BOM (`throwOnInvalidBytes: true`), identifier regex `[A-Za-z0-9._:/-]` (`1..128` UTF-8 bytes), and text cap (`1,024` UTF-8 bytes).
* **Immutable raw ownership (`C/Evidence/OwnedBytes.cs:10-99`):** `CopyFrom` validates `formatId` and `source.Length <= maxBytes` (default `EvidenceLimits.MaxRawPayloadBytes = 65,536`) **before** allocating/copying into a private `byte[]` wrapped via `ImmutableCollectionsMarshal.AsImmutableArray`. `FromImmutable` rejects `default(ImmutableArray<byte>)` (`lines 63-69`) and defensively copies.
* **Fixed-point & quality truth table (`C/Quality/`):** `FixedPointValue.cs:10-37` stores `long Mantissa` + `sbyte ScaleExponent` in `[-18, 18]` with `IsInitialized = true` so `default(FixedPointValue)` is distinguishable. `SampleMeasurement.cs:10-69` enforces: `Valid` requires initialized `FixedPointValue`; `Missing`/`Invalid`/`Error`/`Timeout` forbid any value; `Unsupported`/`NotApplicable` cannot carry `Valid`. `Valid(0)` is distinct from `Missing`.
* **Clock segments & discontinuities (`C/Time/`):** `ClockSegment.cs:9-73` validates `segmentId > 0`, `tickFrequencyHz > 0`, optional `resolutionTicks > 0`, and optional `mappingUncertaintyNs >= 0`. `ClockArithmetic.cs:12-32` refuses cross-segment tick subtraction (`InvalidOperationException`) and uses `checked(later.Ticks - earlier.Ticks)`. `FreshnessEvaluator.cs:12-45` computes view-time freshness (`Fresh | Stale | Indeterminate`) without mutating historical records.
* **Single-use source ownership (`C/Acquisition/SingleUseSourceGuard.cs`):** Enforces at most one enumeration (`AcquireForEnumeration`) and idempotent disposal (`MarkDisposed`), checked by `CT/Acquisition/ObservationSourceTests.cs` across `DeterministicScenarioSource`, `CsvImportObservationSource`, `ElmObservationSource`, and `WireObservationSource`.

## Canonical encoding & replay digests (`OVL-CANON-1` / `OVL-INTERP-1`)

```mermaid
flowchart LR
    R["ICommittedEvidenceReader (streaming)"] --> CE["CanonicalEvidenceStreamHasher"]
    CE --> ED["ovl-evid-1:sha256:..."]
    R --> DEC["ISyntheticDecoder (v1 / v2)"]
    DEC --> CI["CanonicalInterpretationStreamHasher"]
    ED --> CI
    CI --> ID["ovl-interp-1:sha256:..."]
```

* **`OVL-CANON-1` (`C/Canonical/CanonicalEvidenceEncoder.cs:16-131`, `CanonicalEvidenceStreamHasher.cs:11-433`, `CanonicalSink.cs`):**
  * Streams header (`OVL-CANON-1\n`, provenance, ordered clock segments, declared `CommitCursor`), append-ordered records `[1..CommitCursor]`, and terminal trailer (`END-OVL-CANON-1\n`, `CommitCursor`, `OperationalOutcome`, `Completeness`, sorted `CompletenessReasons`) in `O(1)` memory.
  * Excludes runtime `SessionId`, `CreatedUtc`, paths, and SQLite layout.
  * Calls `SessionIntegrityRules.TryValidateLifecycleAndCompleteness` (`CanonicalEvidenceStreamHasher.cs:292-304`) and validates per-record invariants (`lines 335-432`), rejecting unregistered segments, records at or before `StartedAtAppend`, contradictory `Complete` + loss `QualityEvent`, and mismatched `QualityEvent` envelopes.
  * Big-endian two's-complement primitives (`CanonicalSink`) and strict UTF-8 without BOM; `RawBytes` payloads retain exact raw byte order.
* **`OVL-INTERP-1` (`C/Interpretation/CanonicalInterpretationStreamHasher.cs:13-170`, `SyntheticRawDecoder.cs:10-187`):**
  * Binds `decoder_id`, `decoder_version`, `definition_id`, `definition_version`, contiguous `InterpretedRecord`s, and the terminal `evidence_digest` into a single-pass SHA-256 `ovl-interp-1:sha256:...`.
  * `SyntheticRawDecoder` implements `v1` (`raw / 2` = `raw * 5 * 10^-1`) and `v2` (`raw / 4` = `raw * 25 * 10^-2`) over `ovl.synthetic.raw.v1`, mapping `FlagValidZero (0x01)` + `raw != 0` to `DecoderFailure("ContradictoryValidZeroFlag")` without altering original bytes.
  * Verified against standalone Python 3 stdlib oracles (`fixtures/synthetic/canonical-v1/reference_oracle.py`, `interpretation_oracle.py`) via `CT/Canonical/CanonicalEncoderTests.cs` and `CT/InterpretationAndCsvTests.cs`.
* **Session integrity rules (`C/Recording/SessionIntegrityRules.cs:12-217`, added in `OVL-S1`):** Centralizes `IsLossQualityKind`, `AccumulateQualityLoss` (using overflow-safe `LossAccumulator.AddKnown`), `TryValidateCompletenessReasons`, and `TryValidateLifecycleAndCompleteness`, shared across `CanonicalEvidenceStreamHasher`, `DedicatedSqliteSessionWriter`, `SqliteSessionIntegrityValidator`, and `ReplayEngine`.

## `OVL-WIRE-1` protocol & adapter (`OpenVehicleLab.Protocol` & `Adapters.Wire`)

* **Framing & CRC (`P/Framing/CobsCodec.cs`, `WireFrameCodec.cs:13-324`, `P/Integrity/Crc32C.cs`, `P/Parsing/WireStreamParser.cs:10-116`):**
  * Standard Cheshire-Baker COBS + `0x00` delimiter + CRC-32C (`0x82F63B78`, KAT `"123456789"` -> `0xE3069283`).
  * `WireFrameCodec.DecodeCobsFrame` (`lines 140-225`) enforces the exact 8-step validation order in `WIRE.md` §5: encoded cap (`551B`) -> COBS decode (`<= 548B` into `stackalloc`) -> min length (`36B`) -> payload length (`<= 512B`, exact match `32 + N + 4`) -> CRC-32C -> version (`1.0`) -> header reserved/flags/`boot_id != 0`/`transport_seq >= 1` -> message-specific payload validation + defensive copy.
  * `WireStreamParser` holds one fixed `551`-byte `_cobsBuffer` (`line 12`), skips empty `0x00` sync bytes (`lines 51-54`), enters `_discardingOversize` above `551` bytes without allocating (`lines 72-82`), and surfaces `TruncatedFrame` or `FrameTooLarge` on `CompleteStream` (`lines 94-115`).
* **Session semantics (`W/WireSessionValidator.cs:19-434`, `WireObservationSource.cs:15-217`):**
  * Enforces `Hello` first, `origin_tag == Synthetic (1)`, single non-zero `boot_id` per session (change throws `SourceFailureKind.UnexpectedReset`), strictly contiguous `transport_seq` and `observation_seq` starting at `1`, non-decreasing `device_ticks <= Int64.MaxValue`, monotonic `DeviceStatus` counters (`emitted_observations`, `queue_high_watermark`), `Running -> Stopping -> TerminalComplete` state progression, and device-reported drop conversion to `QualityEvent(KnownGap)`.
  * Supports `RequireEndOfStream` (finite streams) and `TerminalMessage` (persistent USB streams, rejecting already-buffered trailing bytes at `WireObservationSource.cs:185-188` while documenting at `WIRE.md:129` / `OVL-006H-B.md:11` that later-arriving post-terminal bytes cannot be detected without another read).

## Findings

### F-C1 · `SampleMeasurement` unit identifier rule diverges from OBD/UDS `Unit` strings (silent CSV normalization vs raw `%`)

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Quality/SampleMeasurement.cs:23`, `C/Evidence/DomainValidation.cs:28-57`, `C/Diagnostics/CsvSignalMapper.cs:95-172`, `C/Diagnostics/ObdPidCatalog.cs:17,25,69,89,121,129,133,137,141`, `C/Diagnostics/VehicleDefinitionLoader.cs:28`, `C/Diagnostics/SessionSignalComparer.cs:132-148`.
* **Source evidence:**
  * `SampleMeasurement` (`C/Quality/SampleMeasurement.cs:23`) validates `Unit` via `DomainValidation.ValidateOptionalIdentifier(unit, nameof(unit))`, restricting `Unit` to `[A-Za-z0-9._:/-]` (rejecting `"%"`).
  * `ObdPidCatalog` (`lines 17, 25, 69, ...`) and `VehicleDefinitionLoader.SupportedUnits` (`line 28`) emit `"%"` on `DecodedDiagnosticMeasurement` (which bypasses `DomainValidation`).
  * `CsvSignalMapper.NormalizeUnit` (`lines 113-116, 155-158`) maps `"%"` to `"pct"` so `CsvImportObservationSource` can construct `SampleMeasurement`. `SessionSignalComparer.NormalizeUnitToken` (`lines 144-148`) bridges `"%"` and `"pct"`, while `CsvEvidenceExporter` writes `"%"` for OBD and `"pct"` for CSV imports.
* **Reproduction procedure:** Attempt `new SampleMeasurement("obd.calculated_engine_load", CapabilityAvailability.Supported, SampleValidity.Valid, "%", new FixedPointValue(50, 0))`.
* **Expected vs Actual behaviour:**
  * *Expected:* Consistent canonical unit vocabulary across `SampleMeasurement`, `ObdPidCatalog`, `VehicleDefinitionLoader`, and `CsvImportObservationSource` (or explicit unit-normalization contract).
  * *Actual:* `SampleMeasurement` throws `ArgumentException` for `"%"`, forcing CSV imports to emit `"pct"` while OBD/UDS emit `"%"`.
* **Consequences:** Low functional impact today (compensated in `SessionSignalComparer`), but future reinterpretation or unified export tooling must normalize `"%"` vs `"pct"` across `SyntheticSample` and `DecodedDiagnosticMeasurement`.
* **Recommendation:** Document the unit vocabulary split in `EVIDENCE.md` / `SUPPORTED_PIDS.md` or standardize `"%"` vs `"pct"` in a future `OVL-CANON-2` / diagnostic contract revision; do not alter existing `OVL-CANON-1` golden bytes.
* **Dependencies:** None.
* **Acceptance criteria:** Documented unit contract across `SampleMeasurement`, `ObdPidCatalog`, and `CsvSignalMapper` with parity tests in `CsvImportAndComparisonTests`.
