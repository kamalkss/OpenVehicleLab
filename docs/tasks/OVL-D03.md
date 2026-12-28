# OVL-D03 — Software · WPF diagnostic monitor

Owner-requested offline work on `codex/ovl-d03-desktop-monitor` from main `4c14252`. G0 only. No acquisition, hardware control, diagnostic assertions, new definitions or storage changes.

## Workflow and delivery plan

1. Give technicians a clear starting point for opening local evidence or running a synthetic example. Keep session coverage visible. Group file, demo and manual code actions so they fit at minimum window width. Use named navigation so adding tabs cannot redirect evidence links.
2. Put the selected reading and its quality first. Use a dark slate instrument strip, light analysis surfaces, teal actions, aligned numeric type, visible keyboard focus and text status. Keep Windows controls and existing chart semantics. Avoid decorative gauges with invented limits.
3. Filter recorded channels by name, identifier or ECU. Play in append order within one selected clock segment, with explicit pacing in samples per second, pause, step and seek. Keep invalid samples, loss markers and provenance visible. Exclude freeze frames. Use the existing bounded chart projection and disclose the displayed window. Never derive timestamps from playback speed.
4. Connect the cursor to the exact history row. Let users inspect faults and original evidence, including unavailable raw records. Stop playback on navigation and data changes.
5. Verify locked restore, Release build and tests. Exercise native WPF with synthetic data at minimum and normal sizes, including empty search, boundaries, pause and navigation. Review privacy and push the scoped branch for review only.

## Acceptance

The monitor must work without a device. A blank recording has no numeric default. A user can move from a recorded reading to its evidence without losing the source identity. Unverified data stays labelled. Physical live readings remain gated separately.

## Implementation and verification

The Desktop changes cover App resources, Workbench styles, the main window, the CSV and multi-code dialogs, ReplayMonitor and SignalChartRenderer. README documents operation. The Windows check lives in tests/DesktopReplaySmoke.cs. The existing projection supplies the chart and loss markers without a new chart dependency. Sample pacing keeps row-only imports usable. The monitor shows one channel at a time. Existing dual-signal analysis remains in Sensors.

| Windows command | Exit | Result |
| --- | --- | --- |
| `dotnet restore OpenVehicleLab.slnx --locked-mode` | 0 | Locked restore |
| `dotnet build OpenVehicleLab.slnx -c Release --no-restore` | 0 | No warnings or errors after an initial sandbox exit 1 without diagnostics |
| `dotnet test OpenVehicleLab.slnx -c Release --no-build` | 0 | Core 113, Storage 88, Protocol 19, Wire 57. All 277 passed. Three explicit throughput benchmarks excluded. |
| `dotnet run --file tests/DesktopReplaySmoke.cs -c Release` | 0 | Synthetic WPF window at 1020×680 and 1360×860. Checked empty state, timed playback, segment reset, invalid sample, end boundary, unmatched search, clearing search, history round trip and raw navigation. |

The smoke check caught stale controls after clearing search. Resetting segment selection before replacing its source fixed the failure. Incomplete sessions now have a warning banner. Previews and synthetic SQLite files stay outside Git. No new third-party packages or physical access.

Outstanding checks include Narrator, Windows high contrast, mixed DPI, a full CSV dialog walkthrough and independent review. The next proposed task is a keyboard and accessibility review of the remaining investigation and comparison views. No merge or gate change is included.
