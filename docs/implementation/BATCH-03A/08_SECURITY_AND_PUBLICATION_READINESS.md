# Batch 03A / Agent 5: security, dependencies and publication readiness

Baseline `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`. Branch `codex/batch-03a-security-readiness`. Date 2026-12-17. Software-only; nothing here selects a license, changes visibility, or authorises publication. Those are owner decisions (AGENTS.md "Owner authority").
The F-SEC1 write-up is in [workstreams/agent5-csv-delimiter-bound.md](workstreams/agent5-csv-delimiter-bound.md).

## 1. Finding reconciliation
| Finding | Original claim | Reproduced? | Root cause / fix | Test | Status |
|---|---|---|---|---|---|
| F-SEC1 Low | `DetectDelimiter` unbounded `ReadLine()` | Yes: 184,050,000 bytes allocated for a 24 MiB one-line file | In-place capped scan (131,200 chars); after fix 24,376 bytes | `CsvPreviewDelimiterBoundTests` x3 | Fixed |
| F-P1 Medium | No LICENSE/THIRD-PARTY-NOTICES; stale text in ARCHITECTURE:5, ROADMAP:3-4 ("Product v0.1 is unimplemented", pre-merge OVL-S1) | Partly. The quoted "Product v0.1 is unimplemented" / pre-merge OVL-S1 wording is NOT present at baseline (grep for unimplemented / not implemented / awaiting found nothing of that kind). The real stale text was the Batch 02 status ("on `integration/ovl-batch-02-reliability` awaiting owner acceptance") in README.md:5, ARCHITECTURE.md:3, ROADMAP.md:3, although PR #35 merged as `e5af2ae` | Status lines corrected to "merged via PR #35 (`e5af2ae`)", and "Batch 03A in progress, not merged". "Owner accepted" is deliberately not asserted. LICENSE / notices: owner decision, not created | n/a (docs) | Docs fixed; LICENSE and notices OPEN (owner) |

Other docs checked for consistency (SECURITY.md, CONTRIBUTING.md, docs/PUBLICATION.md): consistent with each other ("license not selected", private channel, owner-controlled visibility). Gaps listed in section 8.

## 2. Dependency inventory
Commands: `dotnet list OpenVehicleLab.slnx package --vulnerable --include-transitive` -> exit 0, all 11 projects "no vulnerable packages given the current sources" (source `https://api.nuget.org/v3/index.json`, reachable; only package ids/versions leave the machine). `--deprecated` ran, reported none in the visible output (first projects checked; I did not capture all 11, treat as likely-clean not proven). The restore did not alter any tracked file (`git status` clean afterwards). Caveat: NuGet's advisory feed (GitHub Advisory DB) is not a guarantee of absence of vulnerabilities, and it says nothing about the .NET SDK/runtime or the ESP-IDF toolchain.

Central versions (`Directory.Packages.props`), lock files present in all 11 projects:
| Package | Version | Scope | License (nuspec in local NuGet cache, SPDX expression) |
|---|---|---|---|
| Microsoft.Data.Sqlite (+ .Core) | 10.0.15 | Storage.Sqlite (runtime) | MIT |
| System.IO.Ports (+ runtime.*.native.System.IO.Ports, 17 RID packages) | 10.0.15 | Adapters/Cli serial (runtime) | MIT (base and `runtime.native` checked; per-RID packages not individually opened: unverified) |
| SQLitePCLRaw.bundle_e_sqlite3 / core / provider.e_sqlite3 / lib.e_sqlite3 | 2.1.13 | transitive runtime (native SQLite bundled) | Apache-2.0 for the wrapper packages. The embedded native SQLite is public domain upstream, but that is NOT stated in the nuspec: unverified |
| Microsoft.NET.Test.Sdk, Microsoft.CodeCoverage, Microsoft.TestPlatform.* , Microsoft.Testing.Platform (+ extensions), Microsoft.ApplicationInsights 2.23.0, Microsoft.Extensions.DependencyModel 8.0.2 | 18.12.0 / 2.5.3 / 2.23.0 / 8.0.2 | tests only | MIT (those opened); other Microsoft.Testing.Extensions.* not individually opened: unverified |
| NUnit 4.6.1, NUnit3TestAdapter 6.4.0 | | tests only | MIT |
Notes: test-only packages are not shipped. Microsoft.Testing.Extensions.Telemetry (2.5.3) and ApplicationInsights are transitive test-infrastructure items; telemetry opt-out behaviour for test runs was not investigated (owner may want `DOTNET_CLI_TELEMETRY_OPTOUT`/`TESTINGPLATFORM_TELEMETRY_OPTOUT` guidance in CONTRIBUTING). License text itself was read from nuspec metadata only, not from package license files; shipping binaries would need the full license texts in THIRD-PARTY-NOTICES.
Other ecosystems: no Python requirements/pyproject (stdlib-only oracle scripts under `fixtures/synthetic`); no package.json. Firmware: ESP-IDF (CMake, `firmware/esp32s3_synthetic`, `sdkconfig.defaults`) with no managed components (no `idf_component.yml` tracked); ESP-IDF itself (Apache-2.0 upstream, unverified here: toolchain not inspected) and its version pin are not recorded in the repo. SDK: `global.json` 10.0.404 / latestPatch. No GitHub Actions workflows are tracked (`.github` has only issue/PR templates), so there is no CI dependency pinning to audit, and PUBLICATION.md's Actions guidance is currently inapplicable. Dependabot/secret scanning: none configured in-tree.

## 3. Code-level security review (read-only, local)
| Area | Result |
|---|---|
| Path traversal | `WorkspacePaths.ValidateSessionId` allows `[A-Za-z0-9_-]`, 1..64 chars, plus a post-`GetFullPath` prefix check: sound. Not re-fuzzed. |
| Untrusted CSV | Hard limits 32 MiB file, 100k rows, 128 cols, 1,024 chars/field, streaming reader; the only unbounded step was F-SEC1 (fixed). Import hashes the file, never writes to the original. |
| Untrusted definition JSON | File size checked (256 KiB) before `ReadAllText`; signal/example counts bounded. Residual: size check and read are separate calls (TOCTOU on a file being grown concurrently; local-attacker only, Low, not changed). Error text echoes the full local path to the UI (local operator only). |
| Research text / links | `DiagnosticResearchLinkBuilder.SanitizeText` strips paths/VIN-like tokens (audit file 03 records its own gaps; Agent owning that file handles them). External launch only via `TryValidateLaunchUrl` (HTTPS validated) with `UseShellExecute`; link query text is sent to the user's browser by user action, which is a privacy disclosure the UI should keep visible. |
| Temp files | Exports stage under a GUID dir next to the output; snapshots use GUID `.tmp`; JSON stores use lock plus atomic temp. Desktop demo/import/simulator write to `%TEMP%\ovl-*` fixed names (predictable path in a shared temp dir; synthetic data only; Low). No explicit ACLs anywhere: files inherit the user profile/temp ACLs. Sidecar JSON (`vehicle-history.json`, `guided-investigations.json`, notes) lives in `%LOCALAPPDATA%\OpenVehicleLab` and is plaintext. |
| Secrets | Tracked-file scan for key/token/private-key patterns found only policy text (AGENTS/SECURITY/PUBLICATION wording), no secret values. No network client code in `src` (no HttpClient/Socket). |
| Logs/transcripts | No logging framework; diagnostic transcripts live in SQLite sessions (`*.db` ignored by `.gitignore`). Real sessions could contain VIN (UDS `0x22 F190`) and GPS-bearing CSV columns: local-only, but export/snapshot features copy them, so exports must be treated as sensitive. |
| Physical operation | `ovl acquire --port COMn` can open a real serial port when the user names it explicitly (read of 2 firmware synthetic observations, DTR off, 30 s deadline, never at startup). This is an existing path, not exercised by me. It conflicts with the README statement "Physical live remains locked" only for the Desktop UI; the CLI path should be named in SAFETY/README non-claims (coordination request). |
| Future MCP/AI | Out of scope and deferred. Trust-boundary requirements before any MCP server: treat all imported text, DTC descriptions and CSV cells as untrusted prompt content; tools must be read-only over evidence, no tool may reach `acquire`/serial/flash/clear; path arguments confined to the workspace by `WorkspacePaths`; no secrets/VINs in tool output by default. |

## 4. Repository and history privacy scan (locations only; no values reproduced)
- HEAD: no tracked e-mail addresses; no private key/token patterns; no VIN-like 17-char identifiers except non-VIN numeric `boot_id` values in wire fixtures and an audit-doc description of the VIN sanitizer; no coordinates or plate text. Host-path-like strings at HEAD are only deliberate synthetic examples in `tests/.../DesktopAndCorrelationRegressionTests.cs` and the audit file 03 describing the sanitizer. `docs/implementation/BATCH-03A/` (mine) uses placeholders.
- History (153 commits on this branch, bounded look: `git log -G` for host-path and e-mail patterns): earlier revisions of `docs/audit/09_TESTING_AND_VERIFICATION_REPORT.md`, `docs/implementation/BATCH-02/06_FULL_VERIFICATION_REPORT.md` and `docs/implementation/OVL-S3/05_TEST_AND_VERIFICATION_REPORT.md` contained local host paths including a user-profile name; commit 529cff0 replaced them at HEAD but they remain in history. Only matched `git log -G` patterns; not a full scan of every blob.
- Commit metadata: author/committer identity on all 153 commits includes a personal e-mail address (3 identity variants plus the GitHub web-flow committer). This is public on any publication of this history.
- Not examined: other branches/tags/remote refs, PRs, issues, Actions logs, wiki (PUBLICATION.md requires these before release), because no remote access was used.
Privacy conclusion: HEAD is clean of detected private data; history is NOT publication-clean (host paths, personal e-mail in metadata). A sanitised-history or fresh-repo decision is the owner's.

## 5. License decision matrix (no selection made)
| Option | Effect | Consequences for this project |
|---|---|---|
| MIT | Permissive, short; no express patent grant | Max adoption; anyone can close-source derivatives; deps are MIT/Apache so compatible |
| Apache-2.0 | Permissive + explicit patent grant + NOTICE obligations; contributor patent termination | Better fit for safety-adjacent code with a contributor base; requires keeping NOTICE; compatible with SQLitePCLRaw (Apache-2.0) |
| MIT OR Apache-2.0 (dual) | Recipient chooses | Common in Rust; slight complexity; headers/notices for both |
| GPL-3.0 / AGPL-3.0 | Strong copyleft | Protects openness; deters commercial/embedded adoption; AGPL only matters if network service; firmware distribution triggers source obligations; reduces corporate/OEM contribution |
| MPL-2.0 | File-level copyleft | Middle ground; modifications to files stay open |
| Source-available / no license (all rights reserved) | No redistribution right granted (current de facto state) | Visibility without rights; contributors' rights unclear; many people will not contribute or reuse |
Separate decisions: firmware vs host license; documentation/fixtures license (e.g. CC BY 4.0 vs same as code); contributor terms (DCO vs CLA); whether the vehicle-definition format is licensed separately from the definition data. Not legal advice: owner should consult counsel if redistributing in commercial context.

## 6. Data and definition provenance/rights inventory
| Item | Location | Provenance / rights status |
|---|---|---|
| Synthetic fixtures (canonical, diagnostics, wire; Python oracles) | `fixtures/synthetic/` | Project-authored synthetic; states no real vehicle data; rights follow the future license |
| Standard PID/DTC/UDS tables | `docs/reference/SUPPORTED_PIDS.md`, Core decoders | Formulas follow SAE J1979 / ISO 15031-5 and J2012 as public knowledge; whether any text/tables are copied from the (paid, copyrighted) standards is NOT verified by me; PUBLICATION.md forbids copying standards tables. Owner/reviewer must confirm descriptions are original. |
| Enhanced vehicle definitions | `vehicle-profiles/`, `ovl.vehicle-def.v1` demos | Synthetic only per README; OBDb (CC BY-SA 4.0) and OEM manuals explicitly not bundled; keep it so (BY-SA share-alike would affect the license) |
| Research notes with external URLs | `docs/research/*`, `PUBLICATION.md` links | Links only; a third-party site link (lexus-tech.eu) in PUBLICATION.md should be reviewed as a reference |
| Third-party NuGet packages | section 2 | Licenses MIT/Apache-2.0 (nuspec-verified); notice file missing |
| Firmware/ESP-IDF | `firmware/` | Toolchain license and version not recorded |
| Real vehicle references | docs mention a UK 2011 Lexus IS250 as a target | Vehicle model/year is a description, not an identifier; no VIN/plate; keep it so |

## 7. Privacy review
Local-first, no network code, no telemetry in product code. Sensitive classes: VIN (UDS F190), GPS columns in imported CSV, trip timestamps, maintenance history JSON, research notes, file names/paths (stored as `FileName`, and `Sha256Hex` of imports). Mitigations present: sanitiser for research links, `.gitignore` for `*.db`, `/private/`, `/captures/`. Gaps: no encryption/ACL on sidecar JSON and SQLite sessions; exports copy sensitive data without a warning label; the history findings in section 4. Recommendation for owner: document a data-handling notice ("treat sessions/exports as personal data").

## 8. Publication-readiness checklist
- [ ] License selected, LICENSE added, SPDX/headers policy (OWNER)
- [ ] THIRD-PARTY-NOTICES with full license texts for shipped binaries (sec. 2) (blocked on license decision for format only; can be drafted now)
- [ ] History sanitisation or fresh public repo; rewrite only with owner approval (sec. 4)
- [ ] Git author e-mail decision (noreply vs personal) before publishing history
- [ ] Audit of all branches, tags, PRs, issues, Actions logs, wiki (not done)
- [ ] Private security reporting channel (GitHub private vulnerability reporting or mailbox) (SECURITY.md says the owner must create one)
- [ ] Choose CI/secret scanning/Dependabot or document their absence (no workflows exist; ARCHITECTURE says remote CI removed)
- [ ] Standards-derived content review (sec. 6)
- [ ] Safety non-claims reviewed (sec. 10) and `ovl acquire` named in README/SAFETY
- [ ] README status current (done in this batch for Batch 02; refresh after Batch 03A merges)
- [ ] CONTRIBUTING updated for open contributions (currently "private pre-release")
- [ ] SDK/ESP-IDF version pins recorded; reproducible build instructions verified from a clean clone
- [ ] Visibility change: explicit owner approval only

## 9. Outstanding owner decisions
1. License (and docs/fixtures/firmware licensing, DCO/CLA). 2. Public vs sanitised-history publication. 3. Author e-mail exposure. 4. Disclosure channel and SLA statement. 5. Whether to keep `ovl acquire` in a first public release. 6. Telemetry/test infrastructure policy. 7. Whether Batch 02 counts as "owner accepted" (docs now say merged, not accepted). 8. Standards-content review owner.

## 10. Safety non-claims (for README/website; draft)
Not certified automotive equipment; not a safety, emissions, or roadworthiness tool; not forensic-grade or tamper-proof; no OEM affiliation; no claim of correctness of any DTC/PID interpretation for a specific vehicle; software-only verification, no hardware safety gate (G1-G5) passed; never use on a moving vehicle or to make safety-critical decisions; no ECU programming, DTC clearing, actuator tests or security access are implemented or supported; AI/MCP features are not present.

## 11. Proposed security reporting policy (DRAFT, for owner adoption; replaces nothing yet)
"Report suspected vulnerabilities, privacy leaks or safety issues privately via <owner-chosen channel: GitHub private vulnerability reporting / security mailbox>. Do not open public issues or PRs containing exploit details, VINs, plates, location/trip data, raw captures, credentials or OEM material; use synthetic data to reproduce. Scope: this repository's source, fixtures and documentation. Out of scope: vehicles, third-party hardware or services. Do not test on a live vehicle or connect to vehicle networks. We aim to acknowledge reports within <N> days; this is a best-effort personal project with no SLA or bounty. Supported versions: none until the first tagged release. Reporters acting in good faith will be credited if they wish."

## 12. Verification and resources
Commands (worktree): `dotnet test tests/OpenVehicleLab.Core.Tests -c Release` after the fix: exit 0, Passed 147, Skipped 2, Failed 0 (Total 149; this run preceded the later test-log tweak, targeted run afterwards: 3/3 pass). Pre-fix: new test fails with allocated 184,050,000 bytes; post-fix 24,376 bytes (deterministic `GC.GetAllocatedBytesForCurrentThread`, identical across two runs). Solution-wide build/test of other test projects not run by me; desktop/WPF tests not run.

## 13. Coordination requests
- Docs owner: README/SAFETY should name `ovl acquire` as the one explicit user-invoked serial path.
- Agent owning audit file 03 / `DiagnosticResearchLinkBuilder`: its sanitiser gaps remain theirs.
- Owner/lead: LICENSE and THIRD-PARTY-NOTICES creation after decision; PUBLICATION.md mentions Actions that do not exist (left unchanged: owner policy text).
- `tests/` fixed `%TEMP%\ovl-*` names in Desktop (Low) for the Desktop owner.

## 14. Not done / limits
No license chosen; no LICENSE; no history review beyond bounded `git log -G`; vulnerability audit relies on the NuGet advisory feed at run time; licenses taken from local nuspec metadata; ESP-IDF not inspected; no fuzzing; Desktop/WPF paths read only by grep.
