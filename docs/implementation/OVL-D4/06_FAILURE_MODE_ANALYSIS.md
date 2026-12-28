# OVL-D4 — Failure Mode Analysis (Wave 2A)

- **Task ID:** `OVL-D4` (Wave 2A)

---

## 1. Failure Modes & Mitigations

| # | Failure Mode | Baseline (`F-A1` / `F-D4`) | Wave 2A Mitigation |
|---|---|---|---|
| FM-1 | Wrong database filename (`session.sqlite` vs `session.ovl.sqlite`) | `DesktopSessionService.ListSessionIds` returned empty list on real/demo workspaces; `TryResolveFromDatabaseFile` accepted any filename | Both methods validate `WorkspacePaths.DatabaseFileName` (`session.ovl.sqlite`) and `WorkspacePaths.ValidateSessionId` |
| FM-2 | Duplicate `SessionId` (`run1`) across two workspaces | History `EntryId = "sess-run1"` overwrote the other workspace; recurrence & selectors collapsed `run1` | `CreateHistoryAssociationEntryId` hashes canonical `(WorkspaceRoot, SessionId)` (`sess-{16hex}-{sessionId}`); `IdentityComparer` and `RecurrenceBatchRunner` key on `(NormalizedWorkspaceRoot, SessionId)` |
| FM-3 | Identical `EvidenceDigest` across two workspaces | Digest equality could mislead callers into treating two runs as identical | `SessionReference.EvidenceDigest` is documented and treated as non-identifying provenance metadata only |
| FM-4 | Legacy history entry missing `WorkspaceRoot` | Silent fallback to `_activeWorkspace` or first matching entry | `SessionReference.FromHistoryEntry` sets `IsLegacyAmbiguous = true`; `SessionWorkspaceResolver` refuses silent fallback and returns `Ambiguous` with all `Candidates` (or `WorkspaceMissing` if none) |
| FM-5 | Missing or deleted workspace directory | Silent fallback to another workspace having the same `SessionId` | `SessionWorkspaceResolver.ResolveInWorkspace` checks `Directory.Exists(normalizedRoot)` and returns `WorkspaceMissing` without scanning other workspaces |
| FM-6 | Failed or superseded async session open | Stale UI / partial state mutation or late completion overwriting newer selection | `SessionSwitchCoordinator` uses monotonic `_latestGeneration`, cancels prior `CancellationTokenSource`, and commits `_activeSession` / `_activeReference` only inside `_gate` when generation and cancellation checks pass |
| FM-7 | Stale signal comparison after selector change or delayed completion | `CompareSessionSelector_Changed` left old chart/stats visible | `SessionComparisonSelectionState` clears `CachedResult` immediately on any change and `TryCommitResult` rejects stale completions |
| FM-8 | Partial recurrence batch overwrites prior errors | Single `FooterStatusText` assignment overwrote earlier skip errors | `RecurrenceBatchRunner` collects all legacy/missing/failed session errors in `RecurrenceBatchResult.SkippedWarnings` |

---

## 2. Known Remaining Limitations (Deferred Outside Wave 2A)

1. **`MainWindow.xaml.cs` UI Wiring (Wave 2B):** `MainWindow.OpenDatabaseButton_Click` (`MainWindow.xaml.cs:147-159`) still specifies `session.sqlite` in its `OpenFileDialog` filter/warning, and `MainWindow` selectors/handlers are not yet wired to the `OpenVehicleLab.Desktop.Sessions` components (explicitly deferred until `OVL-D3` Wave 2 merges into `MainWindow.xaml.cs`).
2. **`Core/FaultRecurrenceAnalyzer` Session Count:** Within `OpenVehicleLab.Core`, `FaultRecurrenceAnalyzer` still computes `FaultRecurrenceSummary.DistinctSessionCount` from `Report.SessionId` rather than a workspace-qualified key (`Core/` is frozen in Wave 2A). `RecurrenceBatchResult.AnalyzedSessions` and `LoadedSessionCount` track the exact distinct `(NormalizedWorkspaceRoot, SessionId)` count.
