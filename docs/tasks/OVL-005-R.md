# OVL-005-R — Clean-Code Consolidation and Offline Release Acceptance

- **Status:** In review on `refactor/OVL-005-R-offline-foundation` (authorized by owner, 2026-12-08)
- **Base commit:** `0677315dfc4c34dd838d171bdae1fb6cd5497e14` (`OVL-005` PR #13 + `OVL-005-CODE-LAYOUT` PR #14 merged; main CI `48054717927` green)
- **Objective:** Consolidate the offline Product v0.1 foundation for long-term human maintainability before embedded development begins: establish permanent coding conventions, decompose the monolithic CLI dispatcher into dedicated command files, deduplicate SQLite row-mapping/materialization, reproduce and fix demonstrated recording/writer lifecycle defects, verify capture-scope completeness, and prepare the final Gate `G0` owner-review evidence package.
- **Allowed paths:** `src/OpenVehicleLab.Core/**`, `src/OpenVehicleLab.Storage.Sqlite/**`, `src/OpenVehicleLab.Cli/**`, `tests/**`, `docs/engineering/CODE_STYLE.md`, `docs/tasks/OVL-005-R.md`, `docs/G0_EVIDENCE_CHECKLIST.md`, `AGENTS.md`, `README.md`, `docs/ROADMAP.md`, `docs/agents/START_HERE.md`.
- **Non-goals:** No firmware, no physical hardware/CAN/OBD/ESP32 access, no new product features, no desktop UI, no new NuGet dependencies, no silent changes to `OVL-CANON-1`/`OVL-INTERP-1` bytes, no license selection, no public release, no auto-merge, no marking `G0`–`G5` passed, no `OVL-006`.
- **Acceptance criteria:**
  - Owner's one-type-per-file layout preserved across all new and edited files.
  - Permanent `docs/engineering/CODE_STYLE.md` committed and linked from `AGENTS.md`.
  - `CommandDispatcher` delegates to dedicated `Commands/*.cs` classes with CLI characterization tests preserving commands, stdout/stderr, and exit codes.
  - SQLite reader duplication reduced without introducing a repository framework or breaking public contracts.
  - Reproduced defects fixed with regression tests: enumerator disposal failure, writer drain timeout vs terminal finalization boundary, writer lock ownership release after delayed worker exit, bounded writer submission, and finite capture-scope completeness.
  - Behaviour-preserving refactors and behavioural fixes separated into distinct commits.
  - Both Python oracles, all ordinary .NET tests, Windows CI, and Ubuntu CI pass with 0 warnings/errors.
  - Updated Gate `G0` evidence checklist prepared for owner review (with explicit GO / CONDITIONAL GO / NO-GO recommendation, without marking `G0` passed).
- **Stop condition:** Stop after `OVL-005-R` draft PR and handover; do not start `OVL-006`.
