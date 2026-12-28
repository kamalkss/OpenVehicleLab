# 01 · Architecture and Boundaries

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`PR #34`, `OVL-S1` merged onto `418c8d2`). Note that [05 · Evidence storage and replay](05_EVIDENCE_STORAGE_AND_REPLAY.md) and [06 · Desktop and user experience](06_DESKTOP_AND_USER_EXPERIENCE.md) remain preserved verbatim against `418c8d2`.

Paths below use `C = src/OpenVehicleLab.Core/`, `P = src/OpenVehicleLab.Protocol/`, `W = src/OpenVehicleLab.Adapters.Wire/`, `S = src/OpenVehicleLab.Storage.Sqlite/`, `CLI = src/OpenVehicleLab.Cli/`, `D = src/OpenVehicleLab.Desktop/`, `CT = tests/OpenVehicleLab.Core.Tests/`. Compare [ARCHITECTURE.md](../ARCHITECTURE.md), [ADR 0002](../adr/0002-offline-engine.md), and [CODE_STYLE.md](../engineering/CODE_STYLE.md).

## Solution topology and compile-time dependency graph

```mermaid
flowchart BT
    P["OpenVehicleLab.Protocol (net10.0, 0 deps)"]
    C["OpenVehicleLab.Core (net10.0, 0 external deps)"]
    W["OpenVehicleLab.Adapters.Wire (net10.0)"] --> C
    W --> P
    S["OpenVehicleLab.Storage.Sqlite (net10.0, Microsoft.Data.Sqlite 10.0.15)"] --> C
    CLI["OpenVehicleLab.Cli (net10.0, System.IO.Ports 10.0.15)"] --> C
    CLI --> S
    CLI --> W
    DESK["OpenVehicleLab.Desktop (net10.0-windows, WPF)"] --> C
    DESK --> S
```

* `Directory.Build.props:1-19` sets `TargetFramework=net10.0`, `Nullable=enable`, `ImplicitUsings=enable`, `Deterministic=true`, `EnableNETAnalyzers=true`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `TreatWarningsAsErrors=true` (exempting only `NU1900;NU1901;NU1902`), and `RestorePackagesWithLockFile=true`.
* `Directory.Packages.props:1-17` centralizes and pins exact versions: `Microsoft.Data.Sqlite 10.0.15` (used only by `S`), `System.IO.Ports 10.0.15` (used only by `CLI`), and NUnit/Test SDK packages in `tests/*`.
* **Portable core isolation:** `C/OpenVehicleLab.Core.csproj:1-6` has zero `<ProjectReference>` and zero `<PackageReference>` items. `P/OpenVehicleLab.Protocol.csproj:1-6` likewise has zero references. `CT/Architecture/CoreDependencyGuard.cs:11-179` and `CoreDependencyGuardTests.cs:8-199` enforce an explicit BCL allowlist (`System.Runtime`, `System.Collections`, `System.Collections.Immutable`, `System.Linq`, `System.Memory`, `System.Buffers`, `System.Text.Encoding`, `System.Text.Encoding.Extensions`, `System.Text.Json`, `System.Security.Cryptography`, `System.Threading`, `System.Threading.Channels`, `System.Threading.Tasks`, `System.Numerics.Vectors`, `netstandard`), inspect the empty `C/packages.lock.json`, and run `dotnet msbuild -getItem:...` against `Core.csproj` (plus negative tests against inherited `Directory.Build.props` / `ProjectReference` / `FrameworkReference` / `Reference`).
* **Inward dependency direction:** `CT/HardeningAndArchitectureTests.cs:227-269` asserts `S` references only `Core` + `Microsoft.Data.Sqlite` and `CLI` references only `Core`, `Storage.Sqlite`, and `Adapters.Wire`. `D/OpenVehicleLab.Desktop.csproj:1-15` targets `net10.0-windows` (`UseWPF=true`, `EnableWindowsTargeting=true`) and references only `Core` and `Storage.Sqlite` (no `Adapters.Wire`, no `System.IO.Ports`, no CLI subprocesses).
* **Composition & `InternalsVisibleTo` boundaries:** `S/OpenVehicleLab.Storage.Sqlite.csproj:16` grants `InternalsVisibleTo` only to `OpenVehicleLab.Storage.Tests`. `CLI/OpenVehicleLab.Cli.csproj:16-17` grants `InternalsVisibleTo` to `OpenVehicleLab.Storage.Tests` and `OpenVehicleLab.Adapters.Wire.Tests`. No speculative `Infrastructure`, plugin loader, DI container, MediatR, or reflection-wiring layer exists.

## Physical safety and replay isolation boundaries

| Boundary | Enforcement mechanism | Observed state at `ea73ebd` |
|---|---|---|
| No arbitrary `Send(byte[])` in Core | `IObservationSource` (`C/Acquisition/IObservationSource.cs`) is read-only pull (`ReadAsync`); `ElmOperationPolicy` (`C/Diagnostics/ElmOperationPolicy.cs:10-114`) closes AT/OBD commands to an explicit frozen allowlist | Enforced in code; Mode `04`, `08`, `09`, arbitrary `AT`/`ST`, and active UDS writes excluded |
| Replay never instantiates physical adapters | `ReplayEngine` (`C/Replay/ReplayEngine.cs:15-113`), `DiagnosticSessionReplay` (`C/Diagnostics/DiagnosticSessionReplay.cs:16-294`), and `D` only take `ICommittedEvidenceReader`; `D` has no reference to `Adapters.Wire` or `System.IO.Ports` | Enforced at compile time |
| Serial port isolation | `System.IO.Ports` appears only in `CLI/Commands/AcquireCommand.cs:2,91-125`; `ProductInfo.Current.SupportsPhysicalHardware == false` (`C/ProductInfo.cs:35-41`); Desktop Physical mode button disabled (`D/MainWindow.xaml:74-76`, checked by `tests/DesktopReplaySmoke.cs:107`) | Enforced in code; `ovl acquire` exists in CLI and refuses non-Windows / non-explicit COM ports without auto-selection |
| Code style (`CODE_STYLE.md`) | Automated AST/regex scan across all `src/**/*.cs` found 0 files with multiple public/internal top-level types; only `C/Diagnostics/SignalChartProjection.cs:35` (1 private nested record) and `C/Diagnostics/ObdCapabilityTracker.cs:236-244` (2 private nested helper types) have >1 type declaration | Compliant with `CODE_STYLE.md` §1 |

## Findings

### F-A1 · Desktop workspace and file-open helpers look for `session.sqlite` instead of `session.ovl.sqlite`

* **Severity:** High · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `D/DesktopSessionService.cs` (`ListSessionIds`), `D/MainWindow.xaml.cs` (`OpenWorkspaceButton_Click`, `OpenDatabaseButton_Click`, `PopulateWorkspaceSessions`, `RefreshHistoryAndCompareUi`), vs `S/WorkspacePaths.cs` (`DatabaseFileName`).
* **Source evidence:**
  * `S/WorkspacePaths.cs:5` defines `public const string DatabaseFileName = "session.ovl.sqlite";`.
  * `D/DesktopSessionService.cs:27` checks `string dbPath = Path.Combine(dir, "session.sqlite");`.
  * `D/MainWindow.xaml.cs:147-159` sets the file dialog filter to `"SQLite Session Database (session.sqlite)|session.sqlite|SQLite Databases (*.sqlite)|*.sqlite"` and displays `<workspace>\sessions\<sessionId>\session.sqlite` on layout errors.
* **Reproduction procedure:**
  1. Generate any valid session in a temporary workspace via `ovl simulate --scenario clean-warmup --workspace <ws>` or `DesktopSessionService.CreateAndOpenSyntheticDemoAsync(<ws>, ...)`. Verify `<ws>/sessions/<id>/session.ovl.sqlite` exists.
  2. Call `DesktopSessionService.ListSessionIds(<ws>)` or trigger `OpenWorkspaceButton_Click` / `PopulateWorkspaceSessions` in `OpenVehicleLab.Desktop`.
* **Expected vs Actual behaviour:**
  * *Expected:* Workspace enumeration discovers every `<ws>/sessions/<id>/session.ovl.sqlite` directory and populates `SessionSelector` and `CompareSession*Selector`.
  * *Actual:* `ListSessionIds` returns `[]`; `OpenWorkspaceButton_Click` displays `"No committed SQLite sessions found under '<ws>\sessions'."`; `PopulateWorkspaceSessions` leaves the session dropdown empty even immediately after creating a demo or importing a CSV; `RefreshHistoryAndCompareUi` (`MainWindow.xaml.cs:1641`) discovers zero unassociated workspace sessions. (`OpenSessionReadOnlyAsync` succeeds only because it delegates to `SqliteSessionStore`, which uses `WorkspacePaths.GetDatabasePath`.)
* **Consequences:** Desktop users cannot open workspaces produced by CLI or Desktop itself via `Open Workspace`, and the toolbar session switcher remains empty unless sessions were separately recorded in `vehicle-history.json`.
* **Recommendation:** Replace hardcoded `"session.sqlite"` in `DesktopSessionService.ListSessionIds` and `MainWindow.OpenDatabaseButton_Click` with `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`), and add a Desktop service test creating a session via `SqliteSessionStore` and verifying `DesktopSessionService.ListSessionIds` finds it.
* **Dependencies:** None.
* **Acceptance criteria:** `ListSessionIds` returns all valid `session.ovl.sqlite` directories; `OpenWorkspaceButton_Click` and `PopulateWorkspaceSessions` populate `SessionSelector`; `OpenDatabaseButton_Click` filters for `session.ovl.sqlite`.

### F-P1 · Packaging, licensing, and architecture/roadmap status-sync drift

* **Severity:** Medium · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** Repo root (missing `LICENSE` / `THIRD-PARTY-NOTICES`), `docs/ARCHITECTURE.md:5`, `docs/ROADMAP.md:3-4`, `D/OpenVehicleLab.Desktop.csproj`.
* **Source evidence:**
  * `git ls-files` at `ea73ebd` confirms no `LICENSE` or third-party notice inventory exists (`docs/PUBLICATION.md:3` leaves MIT vs Apache-2.0 unselected).
  * `docs/ARCHITECTURE.md:5` and `docs/ROADMAP.md:4` still state `"Product v0.1 is unimplemented"`, contradicting `docs/ARCHITECTURE.md:3`, `docs/ROADMAP.md:3`, and `docs/G0_EVIDENCE_CHECKLIST.md:3` (`OVL-001`–`OVL-006H-B` merged and Gate `G0` accepted 2026-12-08).
  * `docs/ROADMAP.md:3` on `ea73ebd` (post-PR #34 merge commit) still describes `OVL-S1` as residing on branch `fix/OVL-S1-strict-inspection-integrity` pending merge.
  * `D/OpenVehicleLab.Desktop.csproj:1-15` defines no application version, publisher, or self-contained Windows packaging profile.
* **Reproduction procedure:** Inspect tracked files with `git ls-files`, `docs/ARCHITECTURE.md:3-5`, and `docs/ROADMAP.md:3-4` at `ea73ebd`.
* **Expected vs Actual behaviour:**
  * *Expected:* Documentation status headers reflect merged baseline `ea73ebd` consistently; before any public release (`OVL-017`), license and third-party dependency notices are explicitly authored.
  * *Actual:* Contradictory `"Product v0.1 is unimplemented"` phrasing remains in `ARCHITECTURE.md:5` / `ROADMAP.md:4`; `ROADMAP.md:3` was written prior to PR #34 merge; license/notices remain deferred.
* **Consequences:** External reviewers or contributors reading top-level docs receive conflicting claims about Product v0.1 completion; distribution/packaging remains undefined.
* **Recommendation:** Reconcile `ARCHITECTURE.md:5` and `ROADMAP.md:3-4` status lines during the next documentation sync; keep `LICENSE` / `THIRD-PARTY-NOTICES` gated on explicit owner decision (`OVL-017` / `docs/PUBLICATION.md`).
* **Dependencies:** Owner authorization for license selection and public release (`OVL-017`).
* **Acceptance criteria:** Zero contradictory status statements in `ARCHITECTURE.md` and `ROADMAP.md`; third-party dependency notice inventory verified against `packages.lock.json` files prior to `OVL-017`.
