# 17 · Remaining Risks

Status vocabulary per `01_BASELINE_AND_SCOPE.md`. Severity uses the audit's High/Medium/Low.

| ID | Sev | Risk | Impact | Blocker / proposed resolution |
|---|---|---|---|---|
| R-003 | Low (was Medium) | Fixed between callers in one process on 2026-12-22 ([R-003](findings/R-003.md)); still open between processes: `AtomicLockedJsonFile` polling lock is unfair: a releasing process can re-acquire and starve waiters (4/8 timed out with 8 contenders; all 16 with 16 under load) | Desktop notes/history saves can time out under multi-process contention; the Batch 02 "0 lost updates" result holds only for the tested contention levels | Design change (queued/ticketed lock acquisition or longer jittered backoff); separate small task |
| R-004b | Medium | Other SignalId-only consumers (`DualSignalChartProjection`, `SessionSignalComparer`) not audited after F-DG2 | Possible unit mixing in overlays/comparisons | Audit task; add per-consumer regression tests |
| R-005 | Low | Inspection ~1.9× slower at 4 KiB payloads; cold/peak-memory unmeasured | Slower open of very large sessions | Measure; optionally move payload checks to an explicit deep-verify mode |
| R-006 | Low | Offset-timestamp fix unverified on a non-UTC host | Possible host-dependent time on CSVs with offsets | Run tests with `TZ` override on a non-UTC machine |
| R-007 | Low | Redaction residuals (path with spaces' first word; unprefixed relative forward-slash paths) | Minor privacy leakage into research links | Documented in report 07; consider allow-list redaction |
| R-008 | Low | `verify-all.ps1` treats a test project with 0 tests as PASS; AN1 oracles not wired | False assurance if a project silently stops discovering tests | Small script fix |
| R-009 | Low | Doc 09 lists F-R1/F-R2 as open for the integrated tree; F-S4 recovery-preflight behaviour change not pinned by a test | Documentation drift; unpinned behaviour | Doc sync; add a corrupt-prefix recovery test |
| D-1 | Medium | Unknown-time marker: `import-no-time` conflates "no clock" with "row order only" | Analytics must treat both as untimed; GUI cannot distinguish | **Owner/contract decision** (new clock kind or `QualityKind.UnknownTime`) |
| D-2 | Low | CSV `MM/dd` vs `dd/MM`: US order silently wins | Wrong date for day-first sources | Explicit import option (Desktop + Core) |
| D-3 | Medium | `ImportCsvWindow` does not show how many rows were imported without time | User may not know timing is unknown | Desktop owner task |
| N1–N13 | not individually graded (Agent 6 rates F-R1 High for RT1/AN1) | Newly reproduced acquisition defects (bytes after first `>` dropped; late reply attributed to next command; lone ISO-TP first frame accepted as OK; error+data dropped; discovery stamped at fabricated tick 0; PIDs unioned across ECUs, …) — see 09 §3.3 | Wrong evidence under real adapters | Scheduled for RT1; reproduced only against synthetic transports |
| F-R1 | residual | Fixed for the stale-tick defect only; tick 0 on discovery events, write time excluded | See N6 | RT1 |
| P-1 | High (for publication) | Git history contains local host paths and a personal author e-mail on all commits; other refs/PRs/issues unchecked | Not safe to publish the repository as-is | **Owner decision** (history sanitization or fresh repo) — report 08 |
| P-2 | Medium | No LICENSE / THIRD-PARTY-NOTICES; license intentionally unselected | Cannot be released | **Owner decision** |
| P-3 | Low | `ovl acquire --port COMn` can open a real serial port on explicit user request; README safety wording covers only the Desktop UI | Safety documentation gap | Doc fix, owner review of CLI policy |
| P-4 | Low | `tests/DesktopReplaySmoke.cs` leaks one `%TEMP%\ovl-monitor-*` directory per run | Temp clutter | try/finally cleanup |
| H-1 | — | `F-FW1` and gates G1–G5 unpassed; ESP32 N16R8 identity unverified | No physical claim is made | Owner-authorized hardware track |
| E-1 | — | Verification limits: Linux/macOS untested; Desktop GUI not visually inspected; Defender influence on R-002 inferred | See 15 | — |
