# 16 · Performance Comparison

**Method.** Same machine (Windows 11 10.0.26300, X64, 8 logical CPUs, .NET 10.0.16, Release), baseline tree (`e5af2ae`, clean detached worktree) versus integrated tree, **alternating** baseline/integration for 3 rounds, run sequentially after all agents had finished (no other workload except the OS). Command (per tree, per class): `dotnet test tests/OpenVehicleLab.Storage.Tests -c Release --no-restore --filter "FullyQualifiedName~<Class>" --logger "console;verbosity=detailed"`. Raw output: `evidence/bench-ab.log`. These are **isolated microbenchmarks of synthetic data**, not WPF rendering performance, not physical acquisition performance, and not production throughput.

## 1. Inspection (F-S4) — `InspectionThroughputBenchmarkTests`

Median of the three rounds' p50/p95 (ms); allocation = mean bytes per `InspectAsync`. Payload: the benchmark's default synthetic records (small, no 4 KiB blobs).

| Session | Records | p50 base | p50 integ | Ratio | p95 base | p95 integ | Alloc base | Alloc integ |
|---|---|---|---|---|---|---|---|---|
| warmup | 15 | 8.91 | 6.23 | 0.70 | 16.2 | 7.0 | 17,256 B | 22,976 B |
| warmup-5m | 450 | 10.58 | 7.79 | 0.74 | 28.2 | 9.2 | 17,284 B | 22,941 B |
| 5k, no quality | 5,000 | 19.19 | 20.09 | 1.05 | 33.5 | 24.3 | 17,136 B | 22,536 B |
| 5k, quality | 5,000 | 19.79 | 21.91 | 1.11 | 29.2 | 36.4 | 43,171 B | 48,555 B |
| 25k, no quality | 25,000 | 54.20 | 78.68 | **1.45** | 72.5 | 102.7 | 17,168 B | 22,552 B |

Reading: small sessions are dominated by fixed cost and noise (ratios below 1.0 are noise, not speed-ups). The cost of the added per-row validation shows at scale: about **+45 % at 25k records** and about +5.4 KB allocation per call (constant). Agent 1's own interleaved run measured 1.36× (5k) and 1.55× (25k). Honest uncertainty: three rounds, p95 on ≤ a few dozen samples is weak evidence.

**Large-payload case (not re-measured here).** The independent reviewer measured whole-`InspectAsync` at about **1.9×** (1.4–2.2× per round) with 4 KiB payloads (finding R-005). So the claim "under 2× in every workload" is **not established**; it holds for small payloads only. Cold-cache behaviour and peak working set were not measured. Integrity was not relaxed to obtain these numbers.

## 2. Sustained recording throughput (previously deferred) — `RecorderThroughputBenchmarkTests`

Achieved observations/second, three rounds each, then median. All runs: `completeness=Complete`, `lost=0`, `unknownLoss=False`; database size identical between trees.

| Target obs/s | Baseline (rounds) | Integrated (rounds) | Median base → integ |
|---|---|---|---|
| 100 | 555, 540, 610 | 620, 940, 879 | 555 → 879 |
| 1,000 | 8,875, 7,665, 9,402 | 8,898, 10,032, 17,348 | 8,875 → 10,032 |
| 5,000 | 7,817, 9,723, 12,996 | 9,725, 12,196, 17,055 | 9,723 → 12,196 |

Reading: **no regression, and no claimed improvement.** Both trees' numbers rise across rounds (JIT/disk-cache warm-up and run order), which is larger than any inter-tree difference; per Agent 4's report no write hot path was intentionally changed (the F-R2 change alters quota accounting); I did not independently diff the writer's hot path for this report. The achieved rate exceeding the target means the benchmark measures a closed-loop burst, not a paced real-time source. Synthetic data, one disk, no antivirus control.

## 3. Other measured resource effects (from workstream reports; single runs unless stated)

| Change | Measurement | Source |
|---|---|---|
| F-SEC1 delimiter detection | 24 MiB single-line CSV: 184,050,000 B → 24,376 B allocated (deterministic, `GC.GetAllocatedBytesForCurrentThread`) | report 08 |
| F-DG1 import | 99,000-row file, 50 % bad timestamps: 1.89/1.93/2.83 s vs 1.95/1.97/2.80 s (whole process, noisy) — no measurable difference | report 05 |
| F-R2 quota accounting | Overshoot bounded by a constant (~4.2 MiB WAL plateau + 32 KiB shm + one batch), independent of session length; measured table in report 07 | report 07 |
| F-S4 rejected alternative | Per-row `GLOB` identifier check in SQL ≈ 4× slower than distinct-value check via Core constructors | report 04 |
| R-002 retry | Adds ≤ ~450 ms only on transient rename failure; zero cost on the success path | this report |

## 4. What was not measured
Peak memory for inspection; cold-cache inspection; WPF rendering and UI coalescing under real rendering; any physical or adapter-timing performance; embedded (ESP32) inference (no measurements exist — report 11 makes no performance claim).
