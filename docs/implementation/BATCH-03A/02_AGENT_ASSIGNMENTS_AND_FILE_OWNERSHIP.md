# 02 · Agent Assignments and File Ownership

Execution reality (no invented agents): the lead (Agent 0, this session) created the worktrees and contracts and dispatched **six** implementation/research subagents concurrently, each in its own git worktree/branch. Agent 7 (adversarial review) is a **separate subagent of the same model family** run after implementation — this is an *independent-agent review by the same model*, not an external human review, and is labelled that way throughout.

Worktrees live outside the repository (`<repo>-b03a/<name>`), branches from `e5af2ae`.

| Agent | Branch | Findings | Owned production files | Owned tests | Owned docs |
|---|---|---|---|---|---|
| 0 Lead | `codex/batch-03a-integration` | reconciliation | none (integration only) | none | 00,01,02,03,14,15,16,17,19,20, findings/, evidence/ |
| 1 SQLite | `codex/batch-03a-sqlite-integrity` | F-S4 | `Storage.Sqlite/SqliteSessionIntegrityValidator.cs`, `SqliteCommittedEvidenceReader.cs`, `SqliteSessionStore.cs` | new `Storage.Tests/SqliteInspectionParity*` | 04 |
| 2 Import | `codex/batch-03a-import-time-semantics` | F-DG1 | `Core/Diagnostics/CsvImportObservationSource.cs` + import-only time files | new `Core.Tests/CsvTimeSemantics*` | 05 |
| 3 Repro | `codex/batch-03a-test-reproducibility` | F-T1 | new `tools/**`, `Core.Tests/Testing/**`, the 2 native-interop test files, `tests/README.md` | those | 06, LOCAL_VERIFICATION_GUIDE |
| 4 Resource | `codex/batch-03a-resource-correctness` | F-C1, F-DG2, F-DG3, F-R1, F-R2, F-FW2 | `Core/Quality/SampleMeasurement.cs`, `Core/Diagnostics/{ObdPidCatalog,DiagnosticSensorCatalogBuilder,DiagnosticResearchLinkBuilder,ElmObservationSource}.cs`, `Storage.Sqlite/DedicatedSqliteSessionWriter.cs`, `Cli/Commands/AcquireCommand.cs` | new `Resource*/Redaction*/Unit*` | 07 |
| 5 Security | `codex/batch-03a-security-readiness` | F-SEC1, F-P1 | `Core/Diagnostics/CsvPreviewResult.cs`; stale-status docs (`ARCHITECTURE.md`, `ROADMAP.md`, `README.md`, `PUBLICATION.md`, `SECURITY.md`) | new `CsvPreview*/Security*` | 08 |
| 6 RT1 | `codex/batch-03a-rt1-readiness` | R01–R09 reconciliation | **none** (research only) + `fixtures/synthetic/an1-reference/` | none | 09,10,11,12 |
| 7 Reviewer | read-only | all | none | none | 13, findings/ |

## Shared contracts (owned/coordinated by Agent 0; no agent may change)
`ClockSegment`, evidence/record contracts, OVL-CANON-1 / OVL-INTERP-1, `MeasurementChannelKey`, `SqliteSchema.cs`, `Directory.Packages.props`, `packages.lock.json`, `global.json`, firmware sources. Agents file *coordination requests* in their report instead of editing.

## Overlap risks identified up front and how they are controlled
- **`pct` vs `%` (F-C1, Agent 4) vs CSV unit handling (F-DG1, Agent 2):** Agent 4 owns `SampleMeasurement`/`ObdPidCatalog`; Agent 2 must not edit them.
- **ElmObservationSource (F-R1, Agent 4) vs RT1 timing redesign (Agent 6):** Agent 4 fixes only the confirmed defect; Agent 6 specifies the redesign.
- **DedicatedSqliteSessionWriter (F-R2, Agent 4) vs validator (F-S4, Agent 1):** disjoint files; Agent 1 does not touch the writer.
- **CsvPreviewResult (F-SEC1, Agent 5) vs import path (Agent 2):** disjoint files; integration order below.
- **Docs:** each agent writes unique numbered files, so no document merge conflicts.

## Integration order
1. Agent 3 (tooling, so integrated verification is reproducible)
2. Agent 1 (storage) and Agent 4 (resource; includes writer) — storage first
3. Agent 2 (import) then Agent 5 (security/publication)
4. Agent 6 (docs/fixtures only)
5. Agent 0 reconciliation docs, then full verification, then Agent 7 re-review of the integrated result.
