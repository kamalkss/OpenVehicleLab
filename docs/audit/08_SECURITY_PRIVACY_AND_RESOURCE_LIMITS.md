# 08 · Security, Privacy, Resource Limits, and Cancellation

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Paths use `C = src/OpenVehicleLab.Core/`, `S = src/OpenVehicleLab.Storage.Sqlite/`, `CLI = src/OpenVehicleLab.Cli/`, `D = src/OpenVehicleLab.Desktop/`, `P = src/OpenVehicleLab.Protocol/`. Compare [SAFETY.md](../SAFETY.md), [PUBLICATION.md](../PUBLICATION.md), and [EVIDENCE.md](../contracts/EVIDENCE.md).

## Trust boundaries and enforced resource bounds

| Surface / untrusted input | Enforced limits & validation at `ea73ebd` | Residual gap / note |
|---|---|---|
| Workspace & session paths (`S/WorkspacePaths.cs:21-68`) | `sessionId` restricted to `[A-Za-z0-9_-]` (`1..64` chars); `Path.GetFullPath` prefix check prevents `..` traversal | Lexical checks do not detect filesystem symlinks/junctions inside user workspaces |
| SQLite evidence DB (`S/SqliteSessionIntegrityValidator.cs`, `SqliteCommittedEvidenceReader.cs`, `DedicatedSqliteSessionWriter.cs`) | `STRICT` schema, `Mode=ReadOnly` for inspect/open/recover-preflight, `completeness_reasons <= 64 KiB`, `DefaultMaxClockSegments = 1,024`, `MaxRawPayloadBytes = 64 KiB`, logical quota `256 MiB`, exclusive `SessionLock` (`FileShare.None`) | `InspectAsync` skips `kind=1` (`SyntheticSample`) and `kind=2` (`RawBytes`) payload column checks (`F-S4` below); `CheckLogicalStorageQuota` ignores `-shm` and index page overhead (`F-R2`) |
| CSV import (`C/Diagnostics/CsvImportLimits.cs:4-11`, `CsvStreamReader.cs:18-153`, `CsvPreviewResult.cs`) | `MaxFileBytes = 32 MiB`, `MaxDataRows = 100,000`, `MaxColumns = 128`, `MaxFieldChars = 1,024`, `MaxPreviewRows = 25`; `FileImport` locked to `ProvenanceVerification.Unverified` | `CsvPreviewResult.DetectDelimiter` (`line 181`) calls `StreamReader.ReadLine()` unbounded up to `MaxFileBytes` (`32 MiB`) before `CsvStreamReader` (`F-SEC1`) |
| CSV & SQLite export (`C/Export/CsvEvidenceExporter.cs:52-72`, `CsvFormatting.cs:66-155`, `S/SqliteSnapshotExporter.cs:40-177`) | Refuses alias and overwrite; same-filesystem hidden staging + atomic move; RFC-4180 quoting; spreadsheet formula neutralization (`=,+,-,@,\t,\r`, including leading whitespace bypass); SQLite online backup + `DELETE` journal + digest parity check | Same-filesystem `Directory.Move` / `File.Move` requires destination parent to allow creation; formula neutralization is consumer-oriented (`limitations` text) |
| Vehicle definition packs (`C/Diagnostics/VehicleDefinitionLoader.cs:15-24`) | `MaxJsonBytes = 256 KiB`, `MaxDepth = 16`, disallowed comments & trailing commas, `MaxSignals = 128`, `MaxExamplesPerSignal = 16`, linear overflow check | None significant |
| Diagnostic fixtures (`CLI/Commands/DiagnosticFixtureLoader.cs:11-50`) | `MaxFixtureBytes = 1 MiB`, `MaxJsonDepth = 16`, `MaxHexLength = 8,192`, `MaxTextLength = 512`, `MaxManualDtcs = 64`, `MaxResponseEnvelopes = 512` | None significant |
| External research links (`C/Diagnostics/DiagnosticResearchLinkBuilder.cs:131-151`, `D/MainWindow.xaml.cs:1150-1172`) | `TryValidateLaunchUrl` restricts launch to `UriKind.Absolute` + `https://` (`Uri.UriSchemeHttps`); strips `C:\...`, `\\...`, POSIX prefixes, and 17-char VINs | Misses `C:/...` forward-slash paths and punctuation-wrapped VINs (`F-DG3`) |
| Local JSON sidecars (`C/Diagnostics/LocalVehicleHistoryStore.cs`, `LocalGuidedInvestigationStore.cs`, `D/LocalResearchNoteStore.cs`) | Retain caps `500` / `200` / `500` on write | Unbounded `File.ReadAllText` on read + unlocked read-modify-write (`F-S3`) |
| `OVL-WIRE-1` / `OVL-SYNTHETIC-CONTROL-1` (`P`, `FW`) | Static `551`-byte COBS buffer, `MaxPayloadBytes = 512`, CRC-32C integrity, `256`-byte host read buffer, strict 10-byte `OVLC` control frame | CRC-32C is non-cryptographic accidental error detection only (`WIRE.md:13`) |

## Privacy & Git hygiene assessment

* Tracked files (`git ls-files` at `ea73ebd`) contain only synthetic scenarios (`fixtures/synthetic/*`) and zero `.sqlite`, `.csv` real captures, VINs, registration plates, or secrets.
* `.gitignore` excludes local workspaces/artifacts, though `docs/PUBLICATION.md:3` correctly notes `.gitignore` is not a security boundary and full Git history auditing is required before `OVL-017`.

## Cancellation & error-handling review

* **Bounded cancellation:** `RecordingCoordinator` (`C/Recording/RecordingCoordinator.cs:48, 421-505`) separates `intakeCts` from `CleanupDeadline` (`10 s`) so cancellation drains and finalizes cleanly without using an already-cancelled token. `UsbSyntheticAcquisitionWorkflow` (`CLI/Commands/UsbSyntheticAcquisitionWorkflow.cs:109-190`) observes `recording` faults on timeout (`ContinueWith` `OnlyOnFaulted`) so no `UnobservedTaskException` leaks.
* **Exception handling:** Catch blocks across `Core`, `Storage.Sqlite`, `Adapters.Wire`, and `Cli` are typed and scoped (never empty broad `catch (Exception)` swallowing). The sole silent cleanup catches are narrow `IOException`/`UnauthorizedAccessException` best-effort staging temp-file/directory deletions (`CsvEvidenceExporter.cs:377-387`, `SqliteSnapshotExporter.cs:179-190`) and connection close during worker failure (`DedicatedSqliteSessionWriter.cs:201-204`). In `Desktop`, `MainWindow.xaml.cs` and `AcquisitionMonitor.xaml.cs` still have `F-D3` / `F-D5` gaps documented in [06_DESKTOP_AND_USER_EXPERIENCE.md](06_DESKTOP_AND_USER_EXPERIENCE.md).

## Findings

### F-S4 · `InspectAsync` does not validate `SyntheticSample` (`kind=1`) or `RawBytes` (`kind=2`) payload columns, leaving a residual parity gap with `OpenTerminalSnapshot` / `ReadRecordsAsync`

* **Severity:** Medium · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `S/SqliteSessionIntegrityValidator.cs` (`ValidateAndSummarizeCommittedRecords`, lines `324-603`), `S/SqliteCommittedEvidenceReader.cs` (`ReadRecordsCoreAsync`, lines `250-350`).
* **Source evidence:**
  * `SqliteSessionIntegrityValidator.ValidateAndSummarizeCommittedRecords` (`lines 345-569`) verifies `append_index` contiguity `[1..commit_cursor]`, `segment_id` registration + `started_at_append`, `ticks` storage type, `kind IN (1, 2, 3)`, and full `QualityEvent` (`kind = 3`) payload invariants.
  * It does **not** inspect `kind = 1` (`SyntheticSample`) columns (`signal_id`, `availability`, `validity`, `mantissa`, `scale_exponent`, or the `SampleMeasurement` quality truth table) or `kind = 2` (`RawBytes`) columns (`format_id`, `raw_bytes`, `LENGTH(raw_bytes) <= 65536`).
  * `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` (`SqliteCommittedEvidenceReader.cs:113-118`) only runs `ValidateAndSummarizeCommittedRecords`; payload-column checks for `kind = 1` and `kind = 2` happen later during `ReadRecordsAsync()` (`lines 252-340`).
* **Reproduction procedure:** Take a valid `Complete` SQLite session containing a `SyntheticSample` (`kind=1`) or `RawBytes` (`kind=2`) row, set `mantissa = NULL` on a `Valid` sample (or set `format_id = NULL` / insert a `70 KiB` `raw_bytes` blob on `kind=2`), and run `ovl inspect --require-complete` vs `ovl replay --digest`.
* **Expected vs Actual behaviour:**
  * *Expected:* `ovl inspect` and `ovl replay` reject identical corrupt `records` payloads.
  * *Actual:* `ovl inspect --require-complete` exits `0` (`Complete`), whereas `ovl replay --digest` fails mid-stream (`InvalidDataException`, exit `6`).
* **Consequences:** Residual `Inspect` vs `Replay` parity gap for corrupt/contradictory sample or raw-blob columns (a narrower subset of `F-S1` that survives `OVL-S1`).
* **Recommendation:** Add a single SQL aggregate check in `ValidateAndSummarizeCommittedRecords` over `[1..@c]` verifying `kind=1` non-null/valid enums + paired `mantissa`/`scale_exponent` truth-table parity and `kind=2` non-null `format_id`/`raw_bytes` with `LENGTH(raw_bytes) <= 65536` (without materializing blobs in C#). Benchmark on `bench-25k-noq` before/after to verify `< 2×` latency budget holds.
* **Dependencies:** None (`OVL-S1` already merged at `ea73ebd`).
* **Acceptance criteria:** `ovl inspect` rejects corrupt `kind=1` truth-table violations and `kind=2` null/oversize blobs with `InvalidDataException` (exit `6`) matching `ovl replay` and `IndependentStorageIntegrityOracle`.

### F-SEC1 · `CsvPreviewResult.DetectDelimiter` performs an unbounded `ReadLine()` up to `32 MiB` before `CsvStreamReader` bounds are applied

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Diagnostics/CsvPreviewResult.cs` (`DetectDelimiter`, lines `176-201`).
* **Source evidence:**
  * `CsvPreviewResult.InspectFile` (`line 27`) caps total file size at `32 MiB` (`CsvSignalMapper.ComputeFileSha256Hex`), then (`line 30`) calls `DetectDelimiter` when `forcedDelimiter` is null.
  * `DetectDelimiter` (`line 181`) calls `reader.ReadLine()` with no character cap (`CsvImportLimits.MaxColumns * CsvImportLimits.MaxFieldChars` = `131,072` chars), whereas `CsvStreamReader` enforces `MaxFieldChars = 1,024` and `MaxColumns = 128`.
* **Reproduction procedure:** Pass a `32 MiB` single-line file containing zero `\r`/`\n` bytes to `CsvPreviewResult.InspectFile`.
* **Expected vs Actual behaviour:**
  * *Expected:* First-line delimiter sniffing stops reading after a bounded header window (e.g., `16 KiB` / `131,072` chars).
  * *Actual:* `StreamReader.ReadLine()` reads and allocates the entire `32 MiB` string before `CsvStreamReader` rejects the oversized field.
* **Consequences:** Unnecessary transient `32 MiB` string allocation on crafted/malformed single-line files in Desktop CSV preview.
* **Recommendation:** Read at most `CsvImportLimits.MaxColumns * (CsvImportLimits.MaxFieldChars + 1)` characters into a fixed `char[]` buffer in `DetectDelimiter`.
* **Dependencies:** None.
* **Acceptance criteria:** `DetectDelimiter` reads at most a bounded buffer and never allocates proportional to `MaxFileBytes` on newline-less files.
