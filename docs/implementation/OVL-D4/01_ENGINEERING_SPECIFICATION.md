# OVL-D4 — Engineering Specification: Session Identity, Resolution & Switching

- **Task ID:** `OVL-D4` (Wave 2A)
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [CANONICAL.md](../../contracts/CANONICAL.md) · [SAFETY.md](../../SAFETY.md) · [CODE_STYLE.md](../../engineering/CODE_STYLE.md)

---

## 1. Functional Requirements

- **FR-1 (`F-A1` Database Filename & Layout Validation):**
  - `DesktopSessionService.ListSessionIds(string workspaceRoot)` MUST inspect `<workspaceRoot>/sessions/<sessionId>/session.ovl.sqlite` (`WorkspacePaths.DatabaseFileName`), ignoring legacy/wrong filenames such as `session.sqlite` and invalid session directory names.
  - `DesktopSessionService.ListSessionReferences(string workspaceRoot)` MUST return ordered `SessionReference` records with normalized `WorkspaceRoot`.
  - `DesktopSessionService.TryResolveFromDatabaseFile` MUST validate `Path.GetFileName(fullPath) == WorkspacePaths.DatabaseFileName` (`OrdinalIgnoreCase`), parent directory `"sessions"`, and `WorkspacePaths.ValidateSessionId(sessionDirName)`.
- **FR-2 (Unambiguous Workspace-Qualified Session Identity):**
  - `SessionReference` MUST normalize `WorkspaceRoot` via `Path.GetFullPath` + `Path.TrimEndingDirectorySeparator`, validate `SessionId` via `WorkspacePaths.ValidateSessionId` (when concrete), and compare identity strictly by `(NormalizedWorkspaceRoot, SessionId, IsLegacyAmbiguous)`.
  - Optional `EvidenceDigest` MUST NOT be treated as unique session identity, because two distinct recordings or workspaces can yield identical digests.
  - `SessionReference.CreateHistoryAssociationEntryId(workspaceRoot, sessionId)` MUST produce a deterministic workspace-qualified identifier (`sess-{16-hex-sha256(canonicalWorkspace + "\n" + sessionId)}-{sessionId}`) so two workspaces sharing `run1` never collide in `LocalVehicleHistoryStore` and never collide with legacy `sess-{sessionId}` entries.
- **FR-3 (Explicit Workspace Resolution Without Silent Fallback):**
  - `SessionWorkspaceResolver` MUST return `SessionResolutionResult` (`Resolved`, `Ambiguous`, `WorkspaceMissing`, `NotFound`).
  - Concrete references with a missing workspace directory MUST return `WorkspaceMissing` (never falling back to another workspace).
  - Concrete references whose workspace exists but whose `session.ovl.sqlite` is absent MUST return `NotFound`.
  - Legacy references (`WorkspaceRoot == null` / `IsLegacyAmbiguous == true`) MUST refuse silent fallback even if only one candidate workspace contains `SessionId`, returning `Ambiguous` with all matching `Candidates` (or `WorkspaceMissing` if none exist).
  - Unqualified cross-workspace lookups finding multiple workspaces with the same `SessionId` MUST return `Ambiguous` with all conflicting candidates.
- **FR-4 (Atomic Generation-Guarded Session Switching):**
  - `SessionSwitchCoordinator` MUST maintain a monotonic `_latestGeneration` counter and cancel any prior in-flight `CancellationTokenSource` when a newer `SwitchAsync` begins.
  - If opening a target session fails, is cancelled, or is superseded (even if a delayed request completes late), the previously committed `ActiveSession` and `ActiveReference` MUST remain intact.
- **FR-5 (Immediate Comparison Cache Invalidation & Delayed-Result Guard):**
  - `SessionComparisonSelectionState` MUST track `(SessionA, SessionB, SignalId)`, expose a workspace-qualified `ComparisonDisplayLabel`, immediately clear `CachedResult` when any endpoint or signal changes, and refuse delayed commits (`TryCommitResult`) whose endpoints/signal no longer match current selection.
- **FR-6 (Workspace-Qualified Recurrence & Non-Overwriting Warnings):**
  - `RecurrenceBatchRunner.RunAsync` MUST deduplicate history sessions strictly by `(NormalizedWorkspaceRoot, SessionId)` and preserve every skipped/unavailable/legacy warning in `RecurrenceBatchResult.SkippedWarnings`.

---

## 2. Non-Functional Requirements

- **NFR-1 (Offline Gate G0):** All discovery, SQLite replay, comparison, and recurrence verification runs exclusively against temporary offline workspaces and synthetic/scripted fixtures; zero physical serial or CAN hardware access.
- **NFR-2 (Core Purity & Wave 2A Boundary):** Zero edits to `OpenVehicleLab.Core`, `MainWindow.xaml*`, `AcquisitionMonitor*`, `.csproj`, `.slnx`, or `docs/audit/`.
- **NFR-3 (Analyzer & Style Hygiene):** One primary type per file, namespace matching folder (`OpenVehicleLab.Desktop.Sessions`), zero warnings under `TreatWarningsAsErrors=true` and `AnalysisLevel=latest-recommended`.
- **NFR-4 (Deterministic Concurrency Tests):** Zero `Thread.Sleep` or arbitrary timers in `SessionIdentityAndSwitchingTests.cs`; all async ordering tests synchronize via `TaskCompletionSource` and `CancellationTokenRegistration`.
