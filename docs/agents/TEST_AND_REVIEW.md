# Testing, Build & PR Review Standard

## Build & SDK verification (starting at OVL-002)
Verify the actual installed supported `.NET 10` SDK before configuring `global.json` (do not assume a prior environment's patch version applies everywhere). Proposed commands once the solution exists:
- `dotnet --list-sdks` (and `dotnet --info` where permitted)
- `dotnet restore` (use `--locked-mode` once approved lockfiles exist)
- `dotnet build -c Release --no-restore`
- `dotnet test -c Release --no-build`

`OVL-002` established the minimal `.NET 10` solution (`Core`, `Cli`, `Core.Tests`) and offline CI (merged in PR #8, `3bee02c`, with `OVL-002-R` remediating the CI smoke step, process harness, and architecture guard). Detailed `OVL-003`–`005` contracts remain subject to review before implementation.

## Two-tier verification
| Tier | Command | When |
|---|---|---|
| Fast | `pwsh -File tools/verify-all.ps1 -Fast`, plus `dotnet test` for the modules you changed | Everyday iteration |
| Full | `pwsh -File tools/verify-all.ps1` | PR sign-off and releases |

The fast tier leaves out every test marked `[Category("Slow")]`, the Python oracles, the tool self-tests and the desktop smoke, and reports them as `SKIP`, so it ends `PASSED WITH SKIPS`.

Both tiers run the test projects side by side, run only the car tests of the car build, and reuse restored packages and native fixtures that are newer than their sources (`REUSED`). `-ForceNative` rebuilds the fixtures and `-Strict` rebuilds both. Add `-FullCarMatrix` to run every Desktop test a second time in the car build, after a change to what `OvlCar` compiles.

Mark a test `Slow` only when it is a soak, a sizing or a real-time run against a pretend device. A refusal, permission, read-only, no-transmit, privacy, dependency or determinism test stays in the fast tier; when it is a slow table, keep at least one row there.

Adapters.Wire, Core and Storage run their fixtures side by side (`Parallel.cs`). Mark a fixture `[NonParallelizable]` when it asserts on real time. The WPF tests run one at a time.

## Required test coverage by layer

- **Core tests (`OVL-002`–`003`):** Valid zero vs absent value, invalid IDs/enums, `default(struct)` behavior, null handling, immutable payload copy-on-ingest (source buffer mutation cannot alter admitted evidence), single-use/concurrent source enumeration rejection, cancellation, deterministic scenario generation, stable tie-break ordering, clock-segment registration, duplicate/reset/backward-UTC handling, `OVL-CANON-1` golden vectors, and evidence vs interpretation digest separation.
- **Storage tests (`OVL-004`):** Session creation (`Incomplete` before intake), atomic batch insert + cursor advancement, rollback leaves cursor unchanged, count and byte ingress limits, oversize payload rejection, writer-fault propagation without deadlock, database lock/active-writer exclusivity, cancellation during startup/capture/drain, normal stop with gaps remains `Incomplete`, child-process termination (before commit, after commit, before finalization), recovery without misclassifying an active writer, and consistent snapshot backup.
- **CLI tests (`OVL-002`, `OVL-004`–`005`):** `--help`, input validation, documented exit codes (successful inspection of an incomplete session exits `0` unless strict completeness is requested), deterministic `simulate`/`inspect`/`replay --digest`/`export --format csv`, unknown mandatory schema rejection, clear failure messages, and no physical adapter composition.
- **Security & robustness tests:** Oversized inputs, malformed payloads, unknown versions, unsafe/traversal paths, CSV formula-injection neutralization, untrusted imported strings, HTML escaping (when reporting is added), and bounded parser fuzzing (when wire/import parsers exist).
- **Architecture tests (`OVL-002+`):** Automated verification that `Core` does not reference SQLite, UI frameworks, serial/USB libraries, or executable hosts, and that offline replay hosts do not compose physical adapters.

Do not equate high code coverage with correctness. Never run physical hardware tests in ordinary CI.

## Performance benchmarks (proposals until measured)
Candidate synthetic workloads (`OVL-004+`): `100`, `1,000`, and `5,000` observations/s, short bursts, sustained runs, slow consumers, oversize rejection, queue saturation, and controlled storage faults. Report actual environment (OS, CPU, RAM, storage, SDK/runtime, commit, batch/durability pragmas, seed) and metrics (throughput, p50/p95/p99 latency, queue depth, payload bytes in flight, allocations/heap growth, commit latency, disk/WAL growth, known/unknown loss). Do not reduce durability settings merely to improve benchmark numbers.

## CI requirements (`OVL-002+`)
- Clean checkout, verified SDK setup, locked restore, Release build, automated tests, architecture checks, synthetic smoke tests, and cross-platform digest equality (Windows + Ubuntu from `OVL-005`).
- Least-privilege workflow permissions (`contents: read`), reviewed/SHA-pinned actions, no secrets in PR jobs, no real vehicle data, no physical hardware access, no fake green badges.

## PR review & definition of done
Review scope, dependency direction, ownership/lifecycle, bounded resources, failure/negative tests, privacy, pinned package rationale, docs, exact command outputs, and residual risks. Severity levels: **Blocker** (safety/privacy/data integrity), **Major** (correctness/contract), **Minor** (maintainability/docs), **Question**. Cite file/line, reproduction, and proposed correction. Do not merge or claim independent review without actual evidence.
