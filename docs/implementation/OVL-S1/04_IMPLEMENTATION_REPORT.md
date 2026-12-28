# OVL-S1 — Implementation Report

- **Task ID:** `OVL-S1`
- **Branch:** `fix/OVL-S1-strict-inspection-integrity`
- **Base Commit:** `418c8d2`

---

## 1. Summary of Changes

### `src/OpenVehicleLab.Core`
1. **[`DomainValidation.cs`](../../../src/OpenVehicleLab.Core/Evidence/DomainValidation.cs):**
   - Extracted `TryFindDisallowedIdentifierChar` and added `TryValidateIdentifier(string? value, out string? error)` so identifier validation (`[A-Za-z0-9._:/-]`, 1–128 UTF-8 bytes, invalid UTF-16 surrogate check) can be reused without exception-driven control flow.
2. **[`SessionIntegrityRules.cs`](../../../src/OpenVehicleLab.Core/Recording/SessionIntegrityRules.cs)** *(new)*:
   - Centralized pure domain invariants with zero external dependencies:
     - `IsLossQualityKind(QualityKind)` (`KnownGap`, `UnknownGap`, `QueueOverflow`).
     - `AccumulateQualityLoss(QualityEvent, ref long, ref bool, ref bool)` using overflow-safe `LossAccumulator.AddKnown`.
     - `TryValidateCompletenessReasons(IReadOnlyList<string>, out string?)` enforcing non-null list, count ≤ `EvidenceLimits.MaxCompletenessReasons` (64), identifier syntax/length, and ordinal uniqueness.
     - `TryValidateLifecycleAndCompleteness(...)` enforcing the full truth table across `RuntimeSessionState`, `OperationalOutcome?`, `CompletenessStatus`, `CompletenessReasons`, and `hasPersistedLossEvent`.
3. **[`CanonicalEvidenceStreamHasher.cs`](../../../src/OpenVehicleLab.Core/Canonical/CanonicalEvidenceStreamHasher.cs):**
   - Replaced duplicated `Complete` state/outcome/reasons checks in `ValidateHeader` with `SessionIntegrityRules.TryValidateLifecycleAndCompleteness(...)` and replaced inline loss-kind matching in `ValidateRecord` with `SessionIntegrityRules.IsLossQualityKind(...)`, preserving exact `InvalidOperationException` semantics.
4. **[`ReplayEngine.cs`](../../../src/OpenVehicleLab.Core/Replay/ReplayEngine.cs):**
   - Replaced inline `QualityKind` loss accumulation switch with `SessionIntegrityRules.AccumulateQualityLoss(...)`.

### `src/OpenVehicleLab.Storage.Sqlite`
5. **[`CommittedEvidenceSummary.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/CommittedEvidenceSummary.cs)** *(new)* & **[`ValidatedMetadataVersions.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/ValidatedMetadataVersions.cs)** *(new)*:
   - Immutable internal result records (one primary type per file per `docs/engineering/CODE_STYLE.md`).
6. **[`SqliteSessionIntegrityValidator.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSessionIntegrityValidator.cs)** *(new)*:
   - Shared read-only SQLite validator exposing `ValidateSupportedMetadata`, `ReadAndValidateSessionRow`, `ReadAndValidateClockSegments`, and `ValidateAndSummarizeCommittedRecords`.
   - Uses a covering-index `GROUP BY segment_id` scan over `ix_records_segment_ticks` plus an unjoined `[1..commit_cursor]` aggregate scan and conditional `kind = 3` `QualityEvent` validation to verify structural contiguity, segment boundaries, storage types, quality invariants, and completeness consistency without loading `RawBytes` or `SyntheticSample` payloads into managed memory.
   - Translates `ArgumentException`, `FormatException`, `OverflowException`, `JsonException`, and `InvalidCastException` from corrupted SQLite rows into `InvalidDataException`.
7. **[`SqliteSessionStore.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSessionStore.cs):**
   - Updated `InspectAsync` to run the full shared validation pipeline inside its `Mode=ReadOnly` transaction.
   - Updated `RecoverAsync` Phase 1 (`Mode=ReadOnly` under exclusive `SessionLock`) to run full metadata, session row, clock-segment, and committed-record validation before touching `ReadWrite` mode or checking terminal state (`F-S2` preflight protection). Updated Phase 2 to re-validate metadata and session row via the shared validator.
   - Removed duplicated `VerifySupportedSchema`, `ExecuteCount`, and `ReadSessionRow` methods.
8. **[`SqliteCommittedEvidenceReader.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteCommittedEvidenceReader.cs):**
   - Updated `OpenTerminalSnapshot` to delegate metadata, session row, clock-segment, and committed-record validation to `SqliteSessionIntegrityValidator`, preserving `InvalidOperationException` exclusively for valid non-terminal sessions (`Created`, `Recording`, `Draining`, or `Faulted` with `OperationalOutcome == null`) while rejecting corrupt/contradictory terminal databases upfront with `InvalidDataException`.
   - Removed duplicated `ReadRequiredMetadata` and `ExecuteCount64` methods.
9. **[`DedicatedSqliteSessionWriter.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/DedicatedSqliteSessionWriter.cs):**
   - Reused `SessionIntegrityRules.IsLossQualityKind`, `TryValidateCompletenessReasons`, and `TryValidateLifecycleAndCompleteness` in `AppendBatchCore` and `ValidateFinalization`, preserving exact `ArgumentException` / `ArgumentOutOfRangeException` / `InvalidOperationException` contracts.

### `tests/`
10. **[`SessionIntegrityRulesTests.cs`](../../../tests/OpenVehicleLab.Core.Tests/Recording/SessionIntegrityRulesTests.cs)** *(new)*: Unit tests for `SessionIntegrityRules`.
11. **[`OracleIntegrityReport.cs`](../../../tests/OpenVehicleLab.Storage.Tests/Testing/OracleIntegrityReport.cs)** & **[`IndependentStorageIntegrityOracle.cs`](../../../tests/OpenVehicleLab.Storage.Tests/Testing/IndependentStorageIntegrityOracle.cs)** *(new)*: Independent raw-SQLite sequential verification oracle.
12. **[`InspectionIntegrityAndParityTests.cs`](../../../tests/OpenVehicleLab.Storage.Tests/InspectionIntegrityAndParityTests.cs)** *(new)*: Valid scenario parity, empty valid terminal sessions, valid non-terminal replay exit code `7`, exact audit `F-S1` reproduction (`obd-diagnostic-demo` with `append_index = 2` deleted), 34 terminal corruption/contradiction cases, 4 abandoned `F-S2` cases, concurrent WAL polling, and pre-cancelled `InspectAsync`.
13. **[`BenchmarkQualitySource.cs`](../../../tests/OpenVehicleLab.Storage.Tests/Testing/BenchmarkQualitySource.cs)** & **[`InspectionThroughputBenchmarkTests.cs`](../../../tests/OpenVehicleLab.Storage.Tests/InspectionThroughputBenchmarkTests.cs)** *(new, `[Explicit]`)*: Reproducible latency and allocation benchmark across 5 synthetic workloads.
