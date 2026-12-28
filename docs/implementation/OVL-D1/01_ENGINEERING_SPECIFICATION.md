# OVL-D1 — Engineering Specification: Acquisition Truthfulness & Status Contracts

- **Task ID:** `OVL-D1`
- **Status:** Implemented and verified on `fix/ovl-d1-acquisition-truthfulness`
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [CANONICAL.md](../../contracts/CANONICAL.md) · [SAFETY.md](../../SAFETY.md) · [06_DESKTOP_AND_USER_EXPERIENCE.md](../../audit/06_DESKTOP_AND_USER_EXPERIENCE.md)

---

## 1. Problem Statement (`F-D1`)

Prior to `OVL-D1`, `AcquisitionMonitor.xaml.cs` collapsed session finalization, live UI preview observations, SQLite persistence status, and channel measurement quality into a single `TextBlock` (`AcqQualityText`) and one boolean (`_lastSessionConfirmed`):
1. `OnRecordingCompleted` wrote the terminal outcome or error into `AcqQualityText` and immediately called `UpdateSelectedChannelDisplay()`, which overwrote `AcqQualityText` with either `ch.DiscoveryLabel` or `"Durably confirmed in SQLite session '...'"` / `"Unconfirmed live sample (recording to SQLite)"`.
2. Selecting another channel via `SimChannelsList_SelectionChanged` overwrote `AcqQualityText` again, erasing terminal errors, incomplete finalization reasons, and unconfirmed status.
3. Live UI preview callbacks emitted by `ElmObservationSource` prior to `RecordingCoordinator` batch commit (`IsDurablyConfirmed: false`) were labeled `"Durably confirmed"` whenever `_lastSessionConfirmed` was true—even when the session finalized as `Incomplete` with a shorter committed prefix or 0 committed observations for that preview tail.
4. `OpenSessionButton`, `InspectCapturedEvidenceButton`, and `ViewCapturedFaultsButton` were enabled on failure whenever `_lastWorkspaceRoot` and `_lastSessionId` were non-empty strings, even if startup failed before SQLite creation or finalization was unconfirmed.

---

## 2. Functional Requirements

- **FR-1 (Distinct Dimensions):** `AcquisitionStatusSnapshot` MUST maintain separate fields and banner text for:
  1. `AcquisitionSourceKind` (`SyntheticSimulator`, `FileImport`, `OfflineReplay`, `FuturePhysicalLocked`) and `SourceBannerText`.
  2. `ElmAcquisitionState` and `LifecycleBannerText` (`AcqStateText`).
  3. Session finalization (`FinalizationConfirmed`, `Completeness`, `FinalRuntimeState`, `OperationalOutcome`, `CompletenessReasons`, `FailureDetail`, `FinalizationBannerText` -> `AcqFinalizationText`).
  4. Session-level persistence (`AcquisitionPersistenceState`, `LivePreviewObservationCount`, `CommittedObservationCount`, `HasPreviewVsCommitDiscrepancy`, `PersistenceBannerText` -> `AcqPersistenceText`).
  5. Selected measurement quality (`AcqQualityText` updated independently by `UpdateSelectedChannelDisplay()`).
  6. Navigation eligibility (`AcquisitionNavigationEligibility`).
- **FR-2 (Conservative Session-Level Persistence Wording):**
  - Active/stopping recording (`PreviewOnlyPending`): `"Persistence: Preview only (unconfirmed; session-level confirmation pending)..."`
  - Confirmed complete (`FinalizationConfirmed && Completeness == Complete`): `"Persistence: Session confirmed complete (N obs; session-level confirmation, no per-observation receipt)..."`
  - Confirmed incomplete (`FinalizationConfirmed && Completeness != Complete`): `"Persistence: Confirmed incomplete prefix (N obs; reasons: ...)..."` plus explicit discrepancy note when `LivePreviewObservationCount > CommittedObservationCount`.
  - Unconfirmed/faulted (`!FinalizationConfirmed` or missing `RecordingResult`): `"Persistence: Unconfirmed / faulted; SQLite state unknown until inspected..."`.
  - Individual sample quality (`AcqQualityText`) MUST never assert `"Durably confirmed"` for a single callback observation.
- **FR-3 (Channel Selection Isolation):** Changing `SimChannelsList.SelectedItem` MUST update only selected-channel measurement/quality/chart controls and MUST preserve `AcqFinalizationText`, `AcqPersistenceText`, and navigation button states across terminal completion, incomplete capture, and failure.
- **FR-4 (Strict Navigation Eligibility):**
  - `OpenSessionButton`, `InspectCapturedEvidenceButton`, and `ViewCapturedFaultsButton` MUST be disabled during active recording/stopping and whenever `File.Exists(WorkspacePaths.GetDatabasePath(workspace, sessionId))` is `false`.
  - On terminal confirmed complete (`SessionConfirmedComplete`) or confirmed incomplete (`SessionConfirmedIncomplete`) WITH an existing on-disk SQLite DB file, navigation is enabled with explicit `Navigation.Reason` tooltips explaining complete vs incomplete status.
  - On unconfirmed/faulted (`UnconfirmedOrFaulted`), navigation MUST remain disabled even if an unfinalized `.sqlite` file exists on disk, because `DesktopSessionService.OpenSessionReadOnlyAsync` requires a terminal session (`Finalized` or `Faulted`) and unconfirmed sessions require explicit inspection/recovery first.
- **FR-5 (Smoke & Compatibility):** Preserve all existing `x:Name` WPF controls and `"STALE:"` post-stop prefix on `AcqReading` required by `tests/DesktopReplaySmoke.cs`.

---

## 3. Published Status Contracts for `OVL-D2` (Wave 2)

Agent 6 (`OVL-D2`, sensor identity & per-channel freshness) can rely on the following stable contracts in `OpenVehicleLab.Desktop`:
1. `AcquisitionMonitor.CurrentStatus` (`AcquisitionStatusSnapshot`) — current immutable snapshot of source, lifecycle, finalization, persistence, and navigation state.
2. `AcquisitionMonitor.StatusChanged` (`internal event Action<AcquisitionStatusSnapshot>?`) — raised on the WPF dispatcher whenever `ApplyTruthfulnessSnapshot` updates UI status.
3. **Display Ownership Split:**
   - `OVL-D1` owns `AcqStateText`, `AcqFinalizationText`, `AcqPersistenceText`, `OpenSessionButton`, `InspectCapturedEvidenceButton`, `ViewCapturedFaultsButton`, and the source-kind posture in `AcqProvenanceText`.
   - `OVL-D2` may freely evolve `UpdateSelectedChannelDisplay`, `UpdateAgeDisplay`, `AcqChannelName`, `AcqReading`, `AcqAgeText`, `AcqQualityText`, `AcqPlot`, and ECU/channel freshness routing without modifying `AcqFinalizationText`, `AcqPersistenceText`, or navigation button `IsEnabled` states.
