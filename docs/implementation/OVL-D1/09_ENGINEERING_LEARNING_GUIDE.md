# OVL-D1 — Engineering Learning Guide

- **Task ID:** `OVL-D1`
- **Topic:** Truthful UI State Machines in Asynchronous Acquisition Pipelines

---

## 1. Why Live Callbacks Cannot Claim Durability

In an event-sourced / flight-recorder pipeline (`ElmObservationSource` -> `RecordingCoordinator` -> `BoundedEvidenceIngress` -> `DedicatedSqliteSessionWriter`), the UI callback fires at **observation time**, while SQLite persistence happens asynchronously in **batches** on a dedicated writer task.

Collapsing those two timelines into one boolean (`_lastSessionConfirmed`) creates two classic truthfulness bugs:
1. **Retroactive Over-Claiming:** After a session confirms `N` committed observations (an incomplete prefix), marking every in-memory preview as `"Durably confirmed"` misleads the operator into trusting unpersisted tail previews (`LivePreviewCount > CommittedObservationCount`).
2. **Banner Clobbering on Selection Change:** Mixing session-level lifecycle/finalization messages into the same `TextBlock` as per-channel measurement quality causes channel selection (`SelectionChanged`) to erase terminal error and incomplete-session warnings.

---

## 2. Key Patterns Applied in `OVL-D1`

1. **Multi-Dimensional Immutable Snapshots (`AcquisitionStatusSnapshot`):** Separating `SourceKind`, `LifecycleState`, `PersistenceState`, `FinalizationBannerText`, `PersistenceBannerText`, and `Navigation` makes each dimension independently inspectable and impossible to conflate in XAML.
2. **Verify Real Disk Evidence Before Enabling Navigation:** Never enable `"Open captured session"` / `"Evidence"` / `"Faults"` from non-empty path strings alone. Check `File.Exists(WorkspacePaths.GetDatabasePath(...))` AND verify that SQLite finalization actually confirmed a terminal state (`SessionConfirmedComplete` or `SessionConfirmedIncomplete`).
3. **Deterministic STA WPF Testing Without Sleeps:** Pumping a dedicated STA `Dispatcher` thread via `SynchronizationContext` + `TaskCompletionSource` + `Dispatcher.Yield` lets NUnit verify real WPF `UserControl` bindings and button states deterministically in ~1 second per scenario.
