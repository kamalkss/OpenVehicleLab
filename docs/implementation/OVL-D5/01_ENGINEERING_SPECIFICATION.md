# OVL-D5 — Engineering Specification: Recoverable Local Context Storage Errors

- **Task ID:** `OVL-D5`
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [SAFETY.md](../../SAFETY.md) · [CODE_STYLE.md](../../engineering/CODE_STYLE.md)

---

## 1. Functional Requirements

- **FR-1 (Operational Error Classification):** `DesktopContextStorageCoordinator` MUST classify `LocalContextStorageException` across all 7 `LocalContextStorageErrorKind` values (`LockTimeout`, `Cancelled`, `PermissionDenied`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `IoFailure`) as well as direct `IOException`, `UnauthorizedAccessException`, `JsonException`, and `OperationCanceledException` into `ContextStorageOperationResult<T>` with explicit `ErrorTitle` and actionable `UserMessage`.
- **FR-2 (Programming Defect Separation):** `DesktopContextStorageCoordinator` MUST NOT catch or mask programming defects (`ArgumentException`, `ArgumentNullException`, `InvalidOperationException`, `InvalidCastException`, `IndexOutOfRangeException`, `NullReferenceException`, `OutOfMemoryException`).
- **FR-3 (Non-Destructive File Preservation):** `MainWindow` and `DesktopContextStorageCoordinator` MUST NEVER delete, quarantine, reset, or overwrite malformed, invalid, oversized, or locked user JSON sidecar files.
- **FR-4 (Resilient Startup & Non-Hidden Load Errors):**
  - `new MainWindow(...)` and `Show()` MUST succeed cleanly when `research-notes.json`, `vehicle-history.json`, or `guided-investigations.json` is malformed, oversized, or locked.
  - Load failures MUST surface visibly (`NotesPathText`, `GuidedSaveStatusText`, `FooterStatusText`) rather than appearing as an empty/healthy store.
- **FR-5 (User Form Edit & Selection Preservation + Immediate Retry):**
  - Failed save operations MUST retain all user-typed form inputs (`NoteTitleBox`, `NoteUrlBox`, `NoteFindingBox`, `NoteBodyBox`, `HistoryEventTitleBox`, `HistoryEventDateBox`, `HistoryEventDtcsBox`, `GuidedConclusionBox`, `GuidedRelatedSessionsBox`, hypothesis table edits) and report via `ErrorNotifier` (defaulting to `ShowError`).
  - Failed delete operations MUST retain grid selection and items.
  - Clearing the lock or fixing the file condition MUST allow immediate retry without re-typing.
- **FR-6 (SQLite Replay Isolation):** Damaged local JSON sidecars MUST NOT prevent opening, inspecting, or replaying committed SQLite sessions (`FaultCodesGrid`, `SensorsGrid`, `RawEvidenceGrid`, `GuidedHypothesesGrid`).

---

## 2. Non-Functional Requirements

- **NFR-1 (Offline Gate G0):** All verification runs offline against temporary JSON/SQLite fixtures; zero hardware or physical serial/CAN access.
- **NFR-2 (Wave 2C Boundary):** Zero edits to `OpenVehicleLab.Core`, `Local*Store.cs`, `AtomicLockedJsonFile.cs`, `DesktopSessionService.cs`, `AcquisitionMonitor*`, `.csproj`, `.slnx`, or `docs/audit/`.
- **NFR-3 (Code Style & Analyzer Hygiene):** Strictly one primary type per file (`OpenVehicleLab.Desktop.Context`), zero warnings under `TreatWarningsAsErrors=true` and `AnalysisLevel=latest-recommended`.
