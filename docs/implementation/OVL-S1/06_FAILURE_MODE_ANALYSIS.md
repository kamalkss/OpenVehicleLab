# OVL-S1 — Failure Mode Analysis

- **Task ID:** `OVL-S1`

---

## 1. Failure Modes Covered by `SqliteSessionIntegrityValidator` & `SessionIntegrityRules`

| Failure Mode | Mechanism | Detection Point | Resulting Behaviour | Verified By |
|---|---|---|---|---|
| **Missing record inside `[1..commit_cursor]` (`F-S1`)** | Deleted row (`append_index = 1`, `2`, or `commit_cursor`) | `GROUP BY` row sum != `commit_cursor` & `COUNT(*)` != `commit_cursor` | `InvalidDataException` (`InspectAsync` / `OpenTerminalSnapshot`); `CorruptOrUnsupported` (`RecoverAsync`); CLI exit `6` | `AuditFs1ExactReproductionDeletedRecordInObdDemoFailsInspectAndReplay`, `TerminalCorruptAndContradictoryDatabasesAreRejectedWithoutMutation` |
| **Excess / uncommitted tail records** | Lowered `commit_cursor` or extra rows with `append_index > @c` | `SUM(CASE WHEN append_index > @c ...)` > 0 | `InvalidDataException`; zero mutation | `excess-records-past-cursor` |
| **Non-positive / NULL / non-integer `append_index`** | Altered table without `CHECK` containing `0` or `NULL` | `SUM(CASE WHEN append_index IS NULL OR typeof(append_index) != 'integer' OR append_index <= 0 ...)` > 0 | `InvalidDataException`; zero mutation | `non-positive-append-index` |
| **Unsupported or missing `metadata` versions (`F-S2`)** | Missing/unsupported `schema_version` or `canonical_version` | `ValidateSupportedMetadata` | `InvalidDataException`; `RecoverAsync` returns `CorruptOrUnsupported` with 0 bytes changed | `unsupported-schema-version`, `missing-canonical-version`, `unsupported-canonical-version`, `abandoned-unsupported-canonical` |
| **Cross-table schema mismatch** | `session.schema_version != metadata.schema_version` | `ReadAndValidateSessionRow` | `InvalidDataException`; `RecoverAsync` returns `CorruptOrUnsupported` with 0 bytes changed | `session-schema-mismatch`, `abandoned-session-schema-mismatch` |
| **Missing `session` row** | Empty `session` table or mismatched ID | `ReadAndValidateSessionRow` | `InvalidDataException` (previously threw `InvalidOperationException`) | `missing-session-row` |
| **Corrupt JSON / undefined enums / bad provenance** | Malformed or `"null"` `completeness_reasons`, invalid identifier, duplicate reason, enum `99`, negative `commit_cursor` | `ReadAndValidateSessionRow` + `SessionIntegrityRules` | `InvalidDataException`; never leaks `JsonException` or `ArgumentException` | 8 dedicated test cases in `TerminalCorruptAndContradictoryDatabasesAreRejectedWithoutMutation` |
| **Orphaned / out-of-order clock segments** | `records.segment_id` missing from `clock_segments`, `append_index <= started_at_append`, or `started_at_append > commit_cursor` | `ReadAndValidateClockSegments` + `ValidateAndSummarizeCommittedRecords` Query 1 | `InvalidDataException`; zero mutation | `unregistered-segment-ref`, `record-before-segment-boundary`, `segment-started-past-cursor` |
| **Invalid `records.kind` or `QualityEvent` fields** | `kind = 99`, `KnownGap` with `known_count <= 0` or `NULL`, `UnknownGap` with non-null count, `seq_end < seq_start`, `quality_stage IS NULL` | Query 2 + `QualityEvent` constructor scan | `InvalidDataException`; zero mutation | `invalid-record-kind`, `knowngap-null-count`, `unknowngap-with-count`, `quality-invalid-seq-range`, `quality-null-stage` |
| **Contradictory `Complete` flag** | `Complete` paired with `KnownGap`/`UnknownGap`/`QueueOverflow`, `Outcome != StoppedNormally`, `State != Finalized`, or non-empty reasons | `SessionIntegrityRules.TryValidateLifecycleAndCompleteness` | `InvalidDataException`; `ovl inspect --require-complete` exits `6`, not `0` | 7 `complete-with-*` cases in `InspectionIntegrityAndParityTests` |
| **Duplicate `segment_id` on altered `clock_segments`** | Non-PK `clock_segments` with repeated `segment_id` | `segmentStartById.TryAdd` guard | `InvalidDataException` (no `ArgumentException` leak) | Code review fix in `SqliteSessionIntegrityValidator` |
| **Active writer concurrent WAL reads** | `InspectAsync` called concurrently with `DedicatedSqliteSessionWriter` batch commits | `Mode=ReadOnly` + `DEFERRED` read transaction snapshot pinning | Sees consistent committed prefix at every poll; never throws false corruption | `ConcurrentInspectPollingDuringActiveWalRecordingRemainsConsistent` |

---

## 2. Explicit Residual Scope Limits (Non-Defects by Design)

1. **`InspectAsync` does not decode `RawBytes` BLOBs or `SyntheticSample` column constraints:** Reading and validating every `64 KiB` `raw_bytes` BLOB or `FixedPointValue` scale exponent on every `InspectAsync` poll would turn `InspectAsync` from a ~15 KB metadata/envelope check into a full streaming replay. Those payload-level checks remain enforced by `SqliteCommittedEvidenceReader.ReadRecordsAsync` and `CanonicalEvidenceStreamHasher`.
2. **External tampering with consistent cryptographic replacement:** As stated in `docs/contracts/CANONICAL.md` §1, structural validation and SHA-256 digests detect accidental corruption and inconsistent edits, not an adversary who replaces both raw rows and a trusted expected digest.
3. **Standalone JSON sidecar stores (`F-S3`):** `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, and `LocalResearchNoteStore` are outside `OVL-S1` scope and deferred to `OVL-S3`.
