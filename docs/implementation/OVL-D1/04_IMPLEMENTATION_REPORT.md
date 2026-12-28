# OVL-D1 — Implementation Report

- **Task ID:** `OVL-D1`
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`
- **Worktree:** `<repo>\.wt\d1`
- **Base Commit:** `1fe8a88`

---

## 1. Files Created & Modified

### Production Code (`src/OpenVehicleLab.Desktop/`)
- `src/OpenVehicleLab.Desktop/Acquisition/AcquisitionSourceKind.cs` — `AcquisitionSourceKind` enum (`SyntheticSimulator`, `FileImport`, `OfflineReplay`, `FuturePhysicalLocked`).
- `src/OpenVehicleLab.Desktop/Acquisition/AcquisitionPersistenceState.cs` — `AcquisitionPersistenceState` enum (`NotStarted`, `PreviewOnlyPending`, `SessionConfirmedComplete`, `SessionConfirmedIncomplete`, `UnconfirmedOrFaulted`).
- `src/OpenVehicleLab.Desktop/Acquisition/AcquisitionNavigationEligibility.cs` — `AcquisitionNavigationEligibility` record holding `CanOpenSession`, `CanInspectEvidence`, `CanViewFaults`, `DatabaseFileExists`, `DatabasePath`, and `Reason`.
- `src/OpenVehicleLab.Desktop/Acquisition/AcquisitionStatusSnapshot.cs` — Immutable multi-dimensional snapshot combining source kind, adapter lifecycle, finalization status, persistence state, preview-vs-commit discrepancy flag, banner strings, and navigation eligibility.
- `src/OpenVehicleLab.Desktop/Acquisition/AcquisitionTruthfulnessTracker.cs` — Thread-safe state tracker enforcing strict separation of live previews, session-level SQLite finalization/persistence, and on-disk `WorkspacePaths.GetDatabasePath` navigation eligibility.
- `src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml` — Added `AcqFinalizationText` and `AcqPersistenceText` `TextBlock`s inside the top Slate card while preserving all existing `x:Name` elements.
- `src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml.cs` — Replaced `_lastSessionConfirmed` with `_truthfulnessTracker`, wired `ApplyTruthfulnessSnapshot` across connection/recording/preview/stop/completion/disconnect transitions, isolated `UpdateSelectedChannelDisplay()` from finalization/persistence/navigation controls, preserved `"STALE:"` post-stop prefix on `AcqReading`, and exposed `CurrentStatus` plus internal test seams (`StatusChanged`, `TransportFactory`, `SessionStoreFactory`, `ActiveRecordingTask`) without refactoring D3 background task/cancellation/disposal ownership.

### Tests (`tests/OpenVehicleLab.Desktop.Tests/`)
- `tests/OpenVehicleLab.Desktop.Tests/Acquisition/AcquisitionTruthfulnessTests.cs` — 11 NUnit tests (6 unit tests on `AcquisitionTruthfulnessTracker` + 5 STA WPF integration tests on `AcquisitionMonitor`) covering all 11 required failure/completion/preview/cancellation/navigation scenarios.

### Documentation (`docs/implementation/OVL-D1/`)
- `00_TASK_OVERVIEW.md` through `11_NEXT_TASK_PROPOSAL.md`.
