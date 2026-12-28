# 06 · Desktop and user experience

This is a static review of 418c8d2. See [verification](10_TESTING_AND_VERIFICATION_REPORT.md) for what actually ran. Paths below are relative to `src/OpenVehicleLab.Desktop/` unless rooted at `src/` or `tests/`. Reproduction recipes are proposed synthetic checks. Confirmed means a control or data flow establishes the error, without a claim of interactive reproduction.

## What the operator can do

App.xaml.cs:8–36 parses flags and shows MainWindow. Its constructor builds an offline report even with no session, populates vehicle fields and local notes, and wires control callbacks. Loaded gives the enhanced demo precedence over the OBD demo and then a workspace/session pair (MainWindow.xaml.cs:52–113). The demos write synthetic sessions. Opening an existing session calls DesktopSessionService.cs:55–81, inspects it, obtains a terminal snapshot reader in batches of 256, passes it through diagnostic replay, and disposes that reader in finally. The window retains the report and snapshot. Seeking does not read SQLite again.

```mermaid
sequenceDiagram
    participant W as Window / UI dispatcher
    participant S as DesktopSessionService
    participant R as SQLite reader and Core replay
    participant M as ReplayMonitor
    W->>S: Open(workspace, id, context, token)
    S->>R: Inspect and open terminal snapshot
    R-->>S: Investigation report
    S->>R: Dispose reader
    S-->>W: LoadedDiagnosticSession
    alt Current generation
        W->>M: LoadReport with sensor rows
        M->>M: Filter, select segment, draw
        loop Sample timer while visible and playing
            M->>M: Advance slider and marker
        end
        M->>W: Inspect(channel, indexed sample)
    else Superseded
        W->>W: Ignore returned report
    end
```

| Surface | Implementation and operating limit |
|---|---|
| Workspace, file, CSV and pasted codes | MainWindow.xaml.cs:116–227 accepts the conventional session layout, imports into a new workspace session or adds unverified code context. ImportCsvWindow.xaml:80–102 exposes header, raw unit, editable normalized unit, target and preview. Its code-behind:99–172 previews synchronously and :200–280 validates then awaits import. MultiDtcEntryWindow.xaml.cs:18–63 returns parsed entries. The window indexes pasted context by code, so repeated reports of one code cannot be treated as independent ECU evidence. Keep user-supplied context visibly separate on a switch (D4). |
| Vehicle and faults | MainWindow.xaml.cs:506–545,1351–1600 binds the active definition validation, DTC list, calculated findings, related signals and hypothesis rows. MainWindow.xaml:204–218 offers original response navigation and a freeze-frame label. A label and related data are insufficient to establish frame association or causation. Keep unknown ECU snapshots distinct and source identifiers visible. Guided evaluations and saved user judgments are interpretations. |
| Sensors and evidence | MainWindow.xaml.cs:798–917,1016–1066,1253–1311 links chart selection, history and original evidence using append index. The evidence tab gives acquisition summary, digest, completion reasons, partial coverage, query and loss counts, capability conflict notes and raw rows. Imported measurements need not have an original response. An unavailable jump must explain that distinction. |
| Research | MainWindow.xaml.cs:1067–1251 builds research context and validates HTTPS before a user-triggered shell launch. The external query leaves the local boundary. Use synthetic context in tests and never open links during automated smoke. LocalResearchNoteStore.cs writes JSON outside evidence. Selecting a note fills the form, while Save creates a fresh ID. Clarify copy semantics and protect failures (D5). |
| History and compare | MainWindow.xaml.cs:1619–1969 associates entries with profiles, reference conditions and session metadata, reopens reports for recurrence, and compares selected signals. RenderSessionComparisonResult clears incompatible data and distinguishes valid count, invalid count, unweighted mean, median, spread, duration and irregular timing. Different sampling densities can change a sample mean for the same trajectory. Show the actual pair and skipped sessions (D4). |

### Monitor behavior and data ownership

ReplayMonitor.xaml.cs:32–171 filters out service 02 and anonymous ECUs, searches name, ECU or signal ID, orders indexed samples by append index and takes the last 500 per selected clock segment (src/OpenVehicleLab.Core/Diagnostics/SignalChartProjection.cs:33). The window is within the loaded analysis. Older samples can fail TrySelectSample. No match shows a clear-search action. Empty history disables inspection. Seek, hide, disable and unload pause the dispatcher timer. SpeedChanged selects 1, 2 or 5 samples/s. Late ticks delay presentation and cannot recover original timing. Draw and UpdateReading (:175–223) use a shared projection, a no-time import explanation and marker lookup by append index, including invalid markers. SignalChartRenderer.cs:16–286 lays out Canvas elements, runs and labels. Position changes move the cursor without rebuilding the full chart. Resize redraws.

MainWindow.xaml:74–76 disables physical mode. MainWindow.xaml.cs:950–1014 switches visibility and guards replay mode during recording. AcquisitionMonitor.xaml.cs:59–165 constructs a scripted transport, discovers supported bits, takes checked approved operations, and launches the coordinator on Task.Run. Defaults are 25 cycles and a 250 ms delay between cycles, plus actual query work. The button call returns after launch. ElmMonitorChannelItem notifies bindings for selection, discovery and latest summaries. AcquisitionMonitor.xaml:51–58,81–109 separates those from the selected value, age, status and navigation. This is a finite simulator exercise with no physical readiness implication.

```mermaid
flowchart LR
    UI[Dispatcher start] --> Worker[RecordingCoordinator worker]
    Worker --> Source[ElmObservationSource]
    Source -->|Observation callback| Post[Dispatcher.BeginInvoke]
    Source -->|Yield events| Store[Recording pipeline and SQLite]
    Store -->|RecordingResult| Done[Dispatcher.InvokeAsync]
    Post --> History[Per-operation list and redraw]
    Timer[500 ms age timer] --> Age[Age text]
    Done --> Status[Finalization text]
    Status --> Refresh[Selected channel refresh]
    Refresh -->|Replaces text| Quality[AcqQualityText]
    Close[Window closed] --> Cancel[Cancel without joining worker]
```

The plot retains 120 callbacks per operation, converts source microseconds to seconds and splits valid runs on invalid observations. Invalid marker coordinates use a placeholder, excluded from valid extrema (AcquisitionMonitor.xaml.cs:407–489). One or zero valid samples yield an explanation. Per-operation storage does not distinguish replying ECUs. With two responders a continuous trace would imply a single instrument. Validate using D2 before extending the simulator.

**Responsiveness assessment.** Workbench.xaml:77–87 enables row virtualization. Recycling visible controls cannot bound arrays already constructed by BuildHistory, ItemsSource lists, string formatting, JSON reads or directory enumeration. Replay materializes and sorts history before taking the tail, then searches up to the displayed window per tick. The simulator queues one callback per observation and rebuilds the selected plot on each matching response. The list cap cannot limit pending dispatcher work. No measured latency, allocation rate, memory leak or dropped frame is inferred. D2 should count posts, draws, outstanding work and first-input latency under burst and resize. D4 should measure discovery, preview and report projection separately. Bind only the winning immutable result on the dispatcher. Preserve style resources, text state, keyboard focus, layout and automation names. Check minimum and normal sizes, keyboard-only tab order and scaling with long units and failure messages.

| Meaning | Current distinction and residual uncertainty |
|---|---|
| Origin versus execution | Simulator labels SyntheticDeclared. Replay labels execution, index, relative time and ECU verification. Session banner (:551–582) includes completeness and digest but omits acquisition summary. Imported and synthetic replay need a visible origin alongside execution (D4). |
| Missing, invalid, unsupported | Replay displays validity, outcome and failure text. Sensors expose availability separately. An unchecked or unreported simulator PID is not proof of no support. Do not convert an absent value to zero. A valid zero must remain numeric. |
| Fresh versus stale | Stop marks stale, but the timer stops and age is shared across operations (D2). |
| Durability versus analysis | Evidence and banner separate partial analysis from snapshot completeness. Simulator quality collapses finalization and individual persistence (D1). An unverified interpretation remains unverified even in a complete snapshot. |

## Authoritative findings

### F-D1 · Simulator replaces finalization evidence with a sample claim

**High · confirmed by source · high confidence · medium complexity.** AcquisitionMonitor.xaml.cs:304–391,491–515, OnRecordingCompleted writes outcome or error, enables links even for nonempty path strings on failure, then calls UpdateSelectedChannelDisplay. With any selected sample the latter writes “Durably confirmed” from one finalization flag or “recording to SQLite” after failure. The empty branch writes discovery instead. src/OpenVehicleLab.Core/Diagnostics/ElmObservationSource.cs:153–159,205–286 invokes callbacks while constructing events before yield. A callback has no receipt linking it to a committed record.

Reproduce by providing one preview then completing with unconfirmed failure, or confirmed incomplete with a shorter committed prefix. Read quality after completion and selection change. Expected persistent terminal reason and no per-reading assurance. Actual text loses the reason. Users can mistake preview data for durable evidence. Stored bytes are unchanged, but downstream trust is compromised. [D1](tasks/D1.md) separates status fields and tests both branches. A full receipt map would require additional contracts. No prerequisite.

### F-D2 · Another observation refreshes the selected age

**Medium · confirmed by source · high confidence · medium complexity.** AcquisitionMonitor.xaml.cs:109–127,282–310,357–417,555–563 resets history without clearing all displayed details, assigns _lastAnyReadingUtc before routing, and subtracts it from wall time. Deliver RPM at t=0 and coolant at t=4, keep RPM selected and refresh at t=5. Expected about 5 seconds, actual about 1. Filter to zero matches and the null-selection handler leaves detail behind. A previous sample can look current. This affects operator judgment and plot provenance without changing SQLite. [D2](tasks/D2.md) depends on D1. Test two channels, ECU identity, empty filter and restart. A separate global heartbeat could remain if explicitly labeled.

### F-D3 · Shutdown and tab lifetime can race cleanup

**High · suspected runtime race · medium confidence · medium complexity.** MainWindow.xaml.cs:75–91 calls Dispose after Closed. AcquisitionMonitor.xaml.cs:45–48,141–220,538–551 cancels synchronously, separately awaits cleanup on Unloaded, and relies on a live dispatcher for worker completion. There is no awaited close barrier. A visual unload is also capable of stopping an active recording. Reproduce by delaying synthetic finalization, switching tabs, returning and closing while a completion is queued. Expect one owner, one bounded drain and an explicit terminal or recovery state. Whether a particular tab switch unloads this control and whether process exit interrupts cleanup require native verification. The possible impact is an unexpected stop, incomplete session or stale controls, without evidence of SQLite corruption. [D3](tasks/D3.md) tests close during connect, stop and finalization. Prefer window lifetime ownership to blocking the dispatcher. No prerequisite.

### F-D4 · Session identity is lost across workspace and comparison changes

**High · confirmed by source · high confidence · medium complexity.** MainWindow.xaml.cs:116–179,318–360,1325–1350 publishes workspace and selector before a guarded open succeeds. Open A then choose a broken B. The old report stays while B can remain selected. Compare two sessions then change one selector. CompareSessionSelector_Changed (:1841–1845) does nothing. More seriously, RefreshHistoryAndCompareUi (:1639–1668) collapses duplicate IDs and ResolveWorkspaceForSession (:1958–1969) prefers the first history match. Give two workspaces different synthetic sessions named run1 and associate the first. The second can resolve to the first. Association uses sess- plus session ID (:1706–1721), and src/OpenVehicleLab.Core/Diagnostics/LocalVehicleHistoryStore.cs:65–75 removes the matching ID before save.

Expected exact workspace/session binding and separate history entries. Actual choices can conceal a different recording or replace its association. A wrong baseline can mislead diagnosis. Recurrence also deduplicates by ID and overwrites skip warnings (:1811–1838). [D4](tasks/D4.md) depends on D3. Test duplicate IDs, denied opens, delayed comparison and partial recurrence. If ambiguous, refuse selection until disambiguated.

### F-D5 · Local annotation failures escape UI commands

**Medium · confirmed by source · high confidence · small complexity.** MainWindow.xaml.cs:1174–1251 catches note reload errors but calls SaveNote and DeleteNote directly. LocalResearchNoteStore.cs:29–81 reads the whole file, deserializes and replaces through a fixed temporary path. A malformed synthetic JSON file followed by Save throws before the guarded reload. A denied replacement similarly escapes the click handler. MainWindow.xaml.cs:1619–1623 also reads history during initial rendering without a local recovery boundary. Expected recoverable message with retained edits. Actual uncaught errors can disrupt the shell and therefore any ongoing simulator session. No evidence database modification is implied. [D5](tasks/D5.md) tests malformed, oversized and locked sidecars. Quarantining a file automatically is unnecessary. No prerequisite.

## How much the tests establish

tests/OpenVehicleLab.Core.Tests/Diagnostics/DesktopAndCorrelationRegressionTests.cs:43–140,185–236 addresses anonymous freeze frames, availability versus zero, redaction, partial analysis and gaps. It cannot verify WPF event ordering. tests/DesktopReplaySmoke.cs:23–104 exercises empty state, render surface, playback, segment reset, invalid reading, search and navigation. Lines 107–164 check physical lock, simulator connection, a two-cycle run, P0171, stale text, plot height and replay. The confirmation assertion checks an enabled button also enabled after failures. A positive seek maximum could belong to the preceding demo. Require the exact new ID, snapshot disposition and append-linked sample from an independently opened reader. Off-screen rendering alone does not establish keyboard usability or responsiveness. Keep artifacts private, inject temporary note and history roots, and inspect UI bindings for errors during native runs.
