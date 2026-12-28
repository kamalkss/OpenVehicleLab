# OVL-D1 — Failure Mode Analysis

- **Task ID:** `OVL-D1`
- **Scope:** Failure modes of acquisition status reporting, persistence claims, and evidence navigation in `AcquisitionMonitor`

---

## 1. Failure Modes Addressed

| ID | Failure Mode | Previous Behavior | Remediated Behavior |
|---|---|---|---|
| **FM-1** | **Startup fails before SQLite DB creation** | `_lastWorkspaceRoot` and `_lastSessionId` were already set before `Task.Run`, so `hasSessionDir` evaluated `true` and enabled all 3 navigation buttons for a nonexistent DB. | `EvaluateNavigationLocked` checks `File.Exists(WorkspacePaths.GetDatabasePath(_workspaceRoot, _sessionId))` AND confirmed terminal status; buttons remain disabled with explicit reason. |
| **FM-2** | **Finalization fails (`FinalizationConfirmed == false`)** | `OnRecordingCompleted` wrote the error to `AcqQualityText`, then `UpdateSelectedChannelDisplay()` replaced it with `"Unconfirmed live sample (recording to SQLite)"` or `ch.DiscoveryLabel`, and enabled navigation buttons. | `PersistenceState` becomes `UnconfirmedOrFaulted`; `AcqFinalizationText` shows `"UNCONFIRMED / FAULTED"` with the exact failure detail; `AcqPersistenceText` shows `"Unconfirmed / faulted; SQLite state unknown until inspected"`; navigation remains disabled even if an unfinalized DB file exists on disk. |
| **FM-3** | **Live previews exceed committed SQLite prefix** | `_lastSessionConfirmed` caused `UpdateSelectedChannelDisplay()` to label any preview sample `"Durably confirmed in SQLite session"`, even when `Completeness == Incomplete` and later previews were never committed. | `HasPreviewVsCommitDiscrepancy` flags `LivePreviewObservationCount > CommittedObservationCount`, `AcqPersistenceText` surfaces `"Confirmed incomplete prefix (N obs...)"` + `"unpersisted preview tail"`, and `AcqQualityText` never claims per-observation durability. |
| **FM-4** | **Channel selection after terminal failure/completion** | Clicking another PID in `SimChannelsList` overwrote `AcqQualityText` and hid terminal failure/finalization status. | `UpdateSelectedChannelDisplay()` updates only selected-channel reading/quality/provenance/chart; `AcqFinalizationText`, `AcqPersistenceText`, and navigation controls stay intact. |
| **FM-5** | **Late `Dispatcher.BeginInvoke` callbacks after completion** | A late `OnSessionStateChanged(Recording)` or `HandleLiveObservation` queued before stop could misrepresent terminal status. | `RecordLivePreview()` ignores updates once `_isTerminal` is `true`, and `OnSessionStateChanged` reads `_session?.State ?? state` without resetting `_isTerminal` or `_persistenceState`. |
| **FM-6** | **Empty acquisition (`0` committed observations)** | `UpdateSelectedChannelDisplay()` showed `ch.DiscoveryLabel` in `AcqQualityText`, losing the finalization summary (`0 obs`). | `AcqFinalizationText` and `AcqPersistenceText` retain `"0 obs"` finalization/completeness status while selected-channel display shows `"Not sampled"`. |

---

## 2. Residual Failure Modes (Out of `OVL-D1` Scope)

- **Per-observation commit receipts:** `ElmObservationSource` emits callbacks before `RecordingCoordinator` commits batches. Until a future task adds per-record receipt correlation if ever needed, `OVL-D1` truthfully reports session-level confirmation only.
- **Cross-channel age sharing (`F-D2`):** Tracked separately for `OVL-D2` (Agent 6).
- **Window close / visual unload lifecycle race (`F-D3`):** Tracked separately for `OVL-D3` (Agent 4).
