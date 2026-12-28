# OVL-D4 — Technical Design: Session Identity, Resolution & Switching

- **Task ID:** `OVL-D4` (Wave 2A)
- **Target Assembly:** `OpenVehicleLab.Desktop` (`OpenVehicleLab.Desktop` & `OpenVehicleLab.Desktop.Sessions`)

---

## 1. Identity Model & Legacy Migration Compatibility

### 1.1 `SessionReference`
`SessionReference` encapsulates `(WorkspaceRoot, SessionId, EvidenceDigest?, DisplayLabel?, IsLegacyAmbiguous)`:
- **Path Normalization:** `NormalizeWorkspaceRoot` trims whitespace, resolves `Path.GetFullPath`, and trims trailing directory separators via `Path.TrimEndingDirectorySeparator` (preserving drive roots such as `C:\`).
- **Platform Path Comparison:** On Windows, `PathComparison` is `OrdinalIgnoreCase`; on Unix-like systems, `Ordinal`. `SessionId` always uses `Ordinal` (`[A-Za-z0-9_-]`, 1..64 chars per `WorkspacePaths.ValidateSessionId`).
- **Digest Non-Uniqueness:** `EvidenceDigest` is optional provenance metadata for UI display only. Identical synthetic or imported CSV evidence recorded in two separate workspaces yields the same SHA-256 `EvidenceDigest`, so `IdentityComparer` intentionally ignores `EvidenceDigest` and `DisplayLabel`.

### 1.2 History Entry ID Format & Legacy Compatibility
- **New Workspace-Qualified Entry ID:**
  `sess-{16-char-lowercase-hex-SHA256(canonicalWorkspace + "\n" + sessionId)}-{sessionId}`
  - On Windows, `canonicalWorkspace` is upper-cased before hashing so `C:\ws` and `c:\ws\` map to the same entry ID.
  - Because `16hex + "-"` adds 17 characters before `sessionId`, the resulting string is strictly longer than `sess-{sessionId}` for every valid `sessionId`, guaranteeing zero collisions with legacy IDs.
- **Legacy Entry Compatibility:**
  - Pre-D4 entries written as `sess-{sessionId}` remain distinguishable via `SessionReference.IsLegacyHistoryEntryId` vs `SessionReference.IsWorkspaceQualifiedHistoryEntryId`.
  - When a legacy `VehicleHistoryEntry` carries a populated `WorkspaceRoot`, `SessionReference.FromHistoryEntry` preserves the workspace binding; when `WorkspaceRoot` is `null` or blank, `FromHistoryEntry` returns `SessionReference.CreateLegacyAmbiguous(...)`, forcing explicit user disambiguation via `SessionWorkspaceResolver`.

---

## 2. Resolution State Machine (`SessionWorkspaceResolver`)

```mermaid
flowchart TD
    IN[Input: SessionReference or HistoryEntry] --> HAS_WS{Has WorkspaceRoot and !IsLegacyAmbiguous?}
    HAS_WS -- No --> CAND[Collect matching workspace candidates]
    CAND --> CAND_COUNT{Candidates > 0?}
    CAND_COUNT -- Yes --> AMB[Ambiguous: return all Candidates]
    CAND_COUNT -- No --> WSM[WorkspaceMissing]
    HAS_WS -- Yes --> DIR_EXISTS{Directory.Exists WorkspaceRoot?}
    DIR_EXISTS -- No --> WSM2[WorkspaceMissing: never fall back]
    DIR_EXISTS -- Yes --> DB_EXISTS{session.ovl.sqlite exists?}
    DB_EXISTS -- No --> NF[NotFound: never fall back]
    DB_EXISTS -- Yes --> RES[Resolved: exact SessionReference]
```

---

## 3. Atomic Session Switching (`SessionSwitchCoordinator`)

- Each `SwitchAsync` call acquires `_gate`, increments `_latestGeneration`, creates a linked `CancellationTokenSource`, and stores it as `_inFlightCts`, capturing `previousCts` to cancel outside `_gate`.
- Only the owning `SwitchAsync` invocation disposes its own `requestCts` in `finally` (clearing `_inFlightCts` only if `ReferenceEquals(_inFlightCts, requestCts)`), preventing `ObjectDisposedException` races when a newer request cancels `previousCts`.
- Before committing `_activeSession` and `_activeReference`, the coordinator verifies inside `_gate` that:
  1. The coordinator is not disposed (`!_disposed`).
  2. `requestGeneration == _latestGeneration`.
  3. `!requestCts.IsCancellationRequested`.
  4. The returned `LoadedDiagnosticSession` matches the requested `(WorkspaceRoot, SessionId)`.
- If the opener throws (`OperationCanceledException` or any non-OOM `Exception`), `_activeSession` and `_activeReference` remain untouched.

---

## 4. Comparison State & Recurrence Batching

- **`SessionComparisonSelectionState`:**
  - Any mutation via `SetSessionA`, `SetSessionB`, `SetSignalId`, or `UpdateSelection` immediately nulls `CachedResult`.
  - `TryCommitResult` re-checks that `(SessionA, SessionB, SignalId)` still equals the snapshot captured when the comparison began, rejecting delayed stale completions.
- **`RecurrenceBatchRunner`:**
  - Iterates chronologically ordered session history entries.
  - Emits explicit warnings for entries missing `WorkspaceRoot` or having invalid `SessionId`.
  - Deduplicates strictly via `HashSet<SessionReference>(SessionReference.IdentityComparer)`.
  - Appends every per-session resolution or replay failure to `SkippedWarnings` instead of overwriting a single status variable.
  - Note on `Core/FaultRecurrenceAnalyzer`: `Core` groups DTC hits by `(Code, Namespace, Ecu)` and computes `DistinctSessionCount` from `Report.SessionId` (unchanged in Wave 2A because `Core/` is out of scope), while `RecurrenceBatchResult.AnalyzedSessions` and `LoadedSessionCount` accurately track all distinct `(WorkspaceRoot, SessionId)` sessions passed to analysis.
