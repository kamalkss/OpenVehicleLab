# OVL-D1 — Technical Design

- **Task ID:** `OVL-D1`
- **Target Assembly:** `OpenVehicleLab.Desktop` (with tests in `OpenVehicleLab.Desktop.Tests`)

---

## 1. Architecture & Separation of Concerns

```mermaid
flowchart LR
    Session["ElmAcquisitionSession\n(Connecting / Ready / Recording / Faulted)"] --> Monitor["AcquisitionMonitor.xaml.cs"]
    Source["ElmObservationSource\n(live preview callback)"] -->|RecordLivePreview| Tracker["AcquisitionTruthfulnessTracker"]
    Coord["RecordingCoordinator\n(RecordingResult / Exception)"] -->|CompleteRecording| Tracker
    Disk["WorkspacePaths.GetDatabasePath\n+ File.Exists"] --> Tracker
    Tracker --> Snapshot["AcquisitionStatusSnapshot\n(Immutable multi-dimension state)"]
    Snapshot --> Banners["AcqStateText / AcqFinalizationText\nAcqPersistenceText / AcqProvenanceText"]
    Snapshot --> Nav["OpenSessionButton\nInspectCapturedEvidenceButton\nViewCapturedFaultsButton"]
    Selection["SimChannelsList selection"] --> ChannelUi["UpdateSelectedChannelDisplay\n(AcqChannelName / AcqReading / AcqQualityText / AcqPlot)"]
```

### Design Alternatives Considered

| Option | Pros | Cons | Decision |
|---|---|---|---|
| **A: Add per-observation SQLite commit receipt maps into `Core` / `ElmObservationSource`** | Per-sample durability tracking | Violates OVL-D1 scope (`Core` untouched) and adds cross-batch callback coupling to `RecordingCoordinator` | **Rejected** (out of scope) |
| **B: Keep all state inside `AcquisitionMonitor.xaml.cs` string fields** | Fewer files | Tightly couples state logic to WPF UI threads; hard to unit test all 11 scenarios deterministically | **Rejected** |
| **C (Selected): Pure `AcquisitionTruthfulnessTracker` + immutable `AcquisitionStatusSnapshot` + dedicated XAML banners** | Fast unit testing + STA WPF integration testing; strict separation between finalization/persistence and channel selection; clean contract for `OVL-D2` | Slightly more types under `Acquisition/` | **Selected** |

---

## 2. State Model & Persistence Classification

`AcquisitionTruthfulnessTracker` maintains a lock-guarded state machine and emits `AcquisitionStatusSnapshot`:

| `RecordingResult` / Runtime Condition | `PersistenceState` | `FinalizationBannerText` | `Navigation.CanOpenSession` |
|---|---|---|---|
| Before first recording | `NotStarted` | `Finalization: Not started...` | `false` |
| Active or stopping recording | `PreviewOnlyPending` | `Finalization: Recording/Stopping... (not finalized yet)` | `false` |
| `FinalizationConfirmed == true` && `Completeness == Complete` && `File.Exists(dbPath)` | `SessionConfirmedComplete` | `Finalization: Confirmed Complete · Session '...'` | `true` |
| `FinalizationConfirmed == true` && `Completeness == Incomplete` && `File.Exists(dbPath)` | `SessionConfirmedIncomplete` | `Finalization: Confirmed Incomplete · Session '...' (reasons...)` | `true` (with conservative incomplete tooltip) |
| `FinalizationConfirmed == true` && `!File.Exists(dbPath)` | `SessionConfirmedComplete` / `Incomplete` | Shows result + `"No SQLite session file found on disk"` | `false` |
| `FinalizationConfirmed == false` OR `result == null` | `UnconfirmedOrFaulted` | `Finalization: UNCONFIRMED / FAULTED · Session '...' — ...` | `false` (even if an unfinalized `.sqlite` file exists on disk) |

---

## 3. Preview-vs-Commit Discrepancy Detection

`ElmObservationSource` fires live observation callbacks *before* `RecordingCoordinator` queues, batches, and commits records to SQLite (and does not invoke live preview callbacks for initial discovery bitmaps). Consequently:
- `AcquisitionTruthfulnessTracker` tracks `LivePreviewObservationCount` for the active run (guarded against late callbacks after `_isTerminal` becomes `true`).
- Upon terminal completion with a `RecordingResult`, `HasPreviewVsCommitDiscrepancy` is `true` whenever `CommittedObservationCount.HasValue && LivePreviewObservationCount > CommittedObservationCount.Value` (covering both `0` committed observations after live previews and shorter committed prefixes).
- `PersistenceBannerText` explicitly highlights the preview-vs-commit gap and always notes session-level confirmation without claiming per-observation durability receipts.
