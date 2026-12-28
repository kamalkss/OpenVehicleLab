# Gate G0 (Offline Software) — Owner Review Evidence Package (`OVL-005-R`)

- **Gate status:** **PASSED (Owner Accepted, 2026-12-08)** — offline software gate `G0` accepted by repository owner on verified `main` baseline `2575f14` (CI `48071004545`, 116/116 tests green on Windows and Ubuntu).
- **Physical safety gates (`G1`–`G5`):** **ALL UNPASSED.** Offline software tests do not establish electrical safety, vehicle compatibility, or roadworthiness.

## Evidence Matrix

| G0 Requirement ([SAFETY.md](SAFETY.md)) | Verification Evidence | Verification Status |
|---|---|---|
| Hardware-free application composition | `OpenVehicleLab.Core` has 0 project and 0 NuGet dependencies; `CoreDependencyGuard` enforces portable BCL allowlist; CLI supports only `preview`, `simulate`, `inspect`, `replay`, `export` | Verified (`Core.Tests` + CI) |
| No serial or physical-device access | Zero `System.IO.Ports`, CAN, OBD-II, USB, or ESP32 references; `ProductInfo.Current.SupportsPhysicalHardware == false`; no `Send(byte[])` API | Verified (`Core.Tests` + CI) |
| Deterministic recorded-data replay | `ReplayEngine` + `SqliteCommittedEvidenceReader` stream committed records in `AppendIndex` order; identical `OVL-CANON-1` & `OVL-INTERP-1` digests across Windows and Ubuntu, session IDs, batch sizes, and cultures | Verified (`Storage.Tests` + CI) |
| Explicit known and unknown gaps | `disruption-and-reset` preserves `KnownGap`, `UnknownGap`, `ClockReset`, multiple `ClockSegment`s, and `Incomplete` status; crashed sessions preserve `UnknownTail`; early normal termination marks `IncompleteCaptureScope` | Verified (`Core.Tests` + `Storage.Tests`) |
| Original evidence preservation & versioned interpretation | Reinterpretation proof (`v1` vs `v2`) leaves original SQLite bytes and `OVL-CANON-1` evidence digest unchanged while producing distinct `OVL-INTERP-1` digests matching independent Python stdlib oracles | Verified (`Core.Tests` + `Storage.Tests` + Python oracles) |
| Read-only snapshot & incomplete-session handling | `inspect`, `replay`, and `export` report `Incomplete` truthfully and exit `0` unless `--require-complete` is explicitly passed; non-terminal sessions are rejected for replay/export until finalized or explicitly recovered | Verified (`Storage.Tests` + CLI characterization) |
| Recording lifecycle & ownership reliability | Regression-tested: enumerator disposal failure prevents `Complete` while preserving prior error; drain timeout skips finalization while active; delayed worker holds OS lock until exit then releases cleanly; bounded writer submission queue rejects unbounded concurrent calls | Verified (`LifecycleReliabilityRegressionTests`) |
| Safe export & consistent SQLite snapshots | Formula-safe RFC-4180 LF CSV + `manifest.json` published atomically without overwriting existing targets; SQLite snapshot export uses online backup + `DELETE` journal mode + digest verification before atomic publish | Verified (`Storage.Tests` + CI) |
| Software-only execution, privacy & maintainability | Zero real captures, VINs, secrets, or `.sqlite` files committed; one-type-per-file layout preserved; permanent [CODE_STYLE.md](engineering/CODE_STYLE.md) committed | Verified (`git ls-files` + CI) |

## Remaining Risks & Non-Claims
- Physical power-loss durability (storage controller write cache) is not tested by OS process-kill tests.
- Cross-filesystem atomic directory rename is not guaranteed by OSes; staging directories are created in the destination's parent directory.
- `CANONICAL.md` and `EVIDENCE.md` were synced and accepted by the owner for Product v0.1 offline scope (2026-12-08).
- No vehicle profiles, CAN/OBD-II adapters, ESP32 firmware, or physical hardware gates (`G1`–`G5`) are covered by `G0`.
