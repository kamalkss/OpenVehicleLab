# OVL-D5 — Technical Design: Desktop Context Storage Boundary

- **Task ID:** `OVL-D5`
- **Target Assembly:** `OpenVehicleLab.Desktop` (`OpenVehicleLab.Desktop.Context` & `MainWindow.xaml.cs`)

---

## 1. Boundary Architecture

```mermaid
flowchart LR
    UI["MainWindow UI Commands<br/>(Notes / History / Guided)"] --> COORD["DesktopContextStorageCoordinator<br/>(Operational Error Classifier)"]
    COORD --> STORES["OVL-S3 Stores<br/>LocalResearchNoteStore<br/>LocalVehicleHistoryStore<br/>LocalGuidedInvestigationStore"]
    COORD -- "Success(T)" --> APPLY["Update Grid + Clear Form + Clear Warning"]
    COORD -- "Failure(ErrorKind, Title, Message)" --> RETAIN["Retain Form Inputs + Preserve File + Surface ErrorNotifier / Status"]
    COORD -. "ArgumentException / Bug" .-> PROPAGATE["Unhandled Programming Defect"]
```

---

## 2. Error Surface & Non-Masking Rules

1. **Startup & Refresh Loads:**
   - `_notesLoadWarning`, `_historyLoadWarning`, and `_guidedLoadWarning` track active load failures independently.
   - `MainWindow` constructor sets `FooterStatusText` via `TryGetActiveContextWarningSummary()` after `ReloadResearchNotesGrid()` and `RenderReport(...)` so a succeeding history load never masks a failing notes load (and `CommitActiveSessionToUi` appends active context warnings to the session-opened banner status).
   - `RefreshHistoryAndCompareUi` still populates `CompareSessionASelector` and `CompareSessionBSelector` from `_activeWorkspace` / `_activeSessionReference` even when `vehicle-history.json` fails to load.
   - `RefreshGuidedInvestigationUi` still renders offline evaluated hypotheses from `GuidedInvestigationEvaluator` even when `guided-investigations.json` fails to load.
2. **Save & Delete Mutations:**
   - `SaveResearchNoteButton_Click` and `DeleteResearchNoteButton_Click` consume the `IReadOnlyList<LocalResearchNote>` returned directly by `_noteStore.SaveNote` / `DeleteNote`, avoiding redundant second reads and clearing form boxes only on `Succeeded == true`.
   - `AddHistoryEventButton_Click`, `AssociateSessionHistoryButton_Click`, `DeleteHistoryEntryButton_Click`, and `SaveGuidedInvestigationButton_Click` gate all UI clearing/refreshing behind `Succeeded == true`.
3. **Testability Seams:**
   - `internal MainWindow(..., LocalVehicleHistoryStore? historyStore, LocalResearchNoteStore? noteStore = null, LocalGuidedInvestigationStore? guidedStore = null)` injects temporary JSON paths/options without touching `%LOCALAPPDATA%`.
   - `internal Action<string, string>? ErrorNotifier` intercepts modal `MessageBox.Show` in STA tests while `ShowError` still updates `FooterStatusText`.
