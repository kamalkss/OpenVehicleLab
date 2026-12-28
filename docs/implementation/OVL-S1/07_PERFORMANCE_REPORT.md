# OVL-S1 — Performance Report

- **Task ID:** `OVL-S1`
- **Merged Commit:** `ea73ebd` (PR #34, implementation `e171fdc`) · **Verification Branch:** `fix/ovl-s1-verification`
- **Benchmark Harness:** `tests/OpenVehicleLab.Storage.Tests/InspectionThroughputBenchmarkTests.cs` (`[Explicit]`, 5 warm-up + 50 measured iterations per workload, Release configuration)
- **Test Environment:** Windows 10.0.26300 (`X64`), `.NET 10.0.16` runtime (`.NET 10.0.405` SDK), 8 logical CPUs, local `TempWorkspace`

---

## 1. PR #34 Historical Measurements vs. Independent Verification Runs (`InspectAsync`)

### 1A. PR #34 Recorded Baseline vs. Final Covering-Index (`e171fdc`)

| Workload (`cursor`, `qual`, `completeness`) | Stage | P50 (ms) | P95 (ms) | P99 (ms) | Mean (ms) | Mean Alloc (B) | DB / WAL (B) |
|---|---|---:|---:|---:|---:|---:|---:|
| `bench-warmup` (`15`, `0`, `Complete`) | Baseline (`418c8d2`) | 5.292 | 6.347 | 6.744 | 5.491 | 15,328 | 32,768 / 0 |
| `bench-warmup` (`15`, `0`, `Complete`) | Intermediate (`LEFT JOIN`) | 8.220 | 14.441 | 15.342 | 9.057 | 18,672 | 32,768 / 0 |
| `bench-warmup` (`15`, `0`, `Complete`) | PR #34 Final (Covering Index) | 5.287 | 6.875 | 7.354 | 5.491 | 17,374 | 32,768 / 0 |
| `bench-warmup-5m` (`450`, `0`, `Complete`) | Baseline (`418c8d2`) | 6.553 | 8.393 | 30.893 | 7.181 | 15,368 | 73,728 / 0 |
| `bench-warmup-5m` (`450`, `0`, `Complete`) | Intermediate (`LEFT JOIN`) | 7.530 | 9.619 | 10.764 | 7.694 | 18,712 | 73,728 / 0 |
| `bench-warmup-5m` (`450`, `0`, `Complete`) | PR #34 Final (Covering Index) | 6.485 | 7.842 | 8.549 | 6.498 | 17,296 | 73,728 / 0 |
| `bench-5k-noq` (`5,000`, `0`, `Complete`) | Baseline (`418c8d2`) | 7.156 | 8.763 | 9.604 | 7.341 | 15,309 | 405,504 / 0 |
| `bench-5k-noq` (`5,000`, `0`, `Complete`) | Intermediate (`LEFT JOIN`) | 10.268 | 14.788 | 36.364 | 11.488 | 18,591 | 405,504 / 0 |
| `bench-5k-noq` (`5,000`, `0`, `Complete`) | PR #34 Final (Covering Index) | 9.741 | 11.767 | 13.854 | 9.971 | 17,159 | 405,504 / 0 |
| `bench-5k-qual` (`5,000`, `100`, `Incomplete`) | Baseline (`418c8d2`) | 10.495 | 20.994 | 54.016 | 12.657 | 15,640 | 405,504 / 0 |
| `bench-5k-qual` (`5,000`, `100`, `Incomplete`) | Intermediate (`LEFT JOIN`) | 14.997 | 31.430 | 97.997 | 17.188 | 44,542 | 405,504 / 0 |
| `bench-5k-qual` (`5,000`, `100`, `Incomplete`) | PR #34 Final (Covering Index) | 10.916 | 13.802 | 15.850 | 11.299 | 43,147 | 405,504 / 0 |
| `bench-25k-noq` (`25,000`, `0`, `Complete`) | Baseline (`418c8d2`) | 14.933 | 22.651 | 50.259 | 16.846 | 15,280 | 1,892,352 / 0 |
| `bench-25k-noq` (`25,000`, `0`, `Complete`) | Intermediate (`LEFT JOIN`) | 40.134 | 53.826 | 90.794 | 40.052 | 18,608 | 1,892,352 / 0 |
| `bench-25k-noq` (`25,000`, `0`, `Complete`) | PR #34 Final (Covering Index) | 29.681 | 43.151 | 55.522 | 31.506 | 17,144 | 1,892,352 / 0 |

### 1B. Independent Post-Merge Verification Runs on `ea73ebd` (`fix/ovl-s1-verification`)

Two independent `InspectionThroughputBenchmarkTests` runs were executed on the merged `ea73ebd` code in Release configuration (`dotnet test ... --filter FullyQualifiedName~InspectionThroughputBenchmarkTests`):

| Workload (`cursor`, `qual`, `completeness`) | Verification Run | P50 (ms) | P95 (ms) | P99 (ms) | Mean (ms) | Mean Alloc (B) | DB / WAL (B) |
|---|---|---:|---:|---:|---:|---:|---:|
| `bench-warmup` (`15`, `0`, `Complete`) | Run 1 (concurrent host test activity) | 10.417 | 16.496 | 49.915 | 11.625 | 17,256 | 32,768 / 0 |
| `bench-warmup` (`15`, `0`, `Complete`) | Run 2 (isolated command) | 24.029 | 73.398 | 75.397 | 28.876 | 17,231 | 32,768 / 0 |
| `bench-warmup-5m` (`450`, `0`, `Complete`) | Run 1 (concurrent host test activity) | 10.130 | 25.438 | 54.752 | 13.225 | 17,269 | 73,728 / 0 |
| `bench-warmup-5m` (`450`, `0`, `Complete`) | Run 2 (isolated command) | 29.238 | 83.290 | 128.816 | 34.030 | 17,259 | 73,728 / 0 |
| `bench-5k-noq` (`5,000`, `0`, `Complete`) | Run 1 (concurrent host test activity) | 16.416 | 19.241 | 32.704 | 17.061 | 17,145 | 405,504 / 0 |
| `bench-5k-noq` (`5,000`, `0`, `Complete`) | Run 2 (isolated command) | 39.770 | 104.788 | 126.587 | 47.477 | 17,152 | 405,504 / 0 |
| `bench-5k-qual` (`5,000`, `100`, `Incomplete`) | Run 1 (concurrent host test activity) | 17.159 | 21.793 | 33.980 | 17.844 | 43,128 | 405,504 / 0 |
| `bench-5k-qual` (`5,000`, `100`, `Incomplete`) | Run 2 (isolated command) | 46.937 | 89.283 | 104.513 | 49.228 | 43,171 | 405,504 / 0 |
| `bench-25k-noq` (`25,000`, `0`, `Complete`) | Run 1 (concurrent host test activity) | 52.464 | 87.331 | 157.179 | 59.404 | 17,168 | 1,892,352 / 0 |
| `bench-25k-noq` (`25,000`, `0`, `Complete`) | Run 2 (isolated command) | 79.394 | 199.682 | 206.775 | 91.702 | 17,168 | 1,892,352 / 0 |

---

## 2. Engineering Analysis & Limitations

1. **Managed Allocation Bound Verified:** Across both independent runs and PR #34, `bench-25k-noq` mean managed allocation stayed constant at **17,144–17,168 B** (`+1,864–1,888 B` over the `418c8d2` baseline of `15,280 B`), confirming zero per-row `RawBytes`/`SyntheticSample` materialization in .NET memory.
2. **Razor-Thin 25k Latency Margin & Host I/O Sensitivity:**
   - Even in the PR #34 measurement (`29.681 ms` P50 vs `14.933 ms` baseline = `1.988×`), headroom below the `NFR-2` `2×` ceiling (`29.866 ms`) was only **`0.185 ms` (`0.6%`)**; P95 was `43.151 ms` vs `22.651 ms` (`1.905×`).
   - In the independent verification runs on `ea73ebd`, unpooled `SqliteConnection.Open()` + filesystem/OS scheduling variance shifted even the 15-record `bench-warmup` P50 from `5.287 ms` to `10.417–24.029 ms` and `bench-25k-noq` P50 to `52.464–79.394 ms` (`87.331–199.682 ms` P95). Because `418c8d2` was not re-benchmarked side-by-side under the same host load, exact same-moment `OVL-S1 / 418c8d2` ratio under those conditions is unmeasured, while the PR #34 `1.988×` figure clearly offers minimal safety margin against OS I/O jitter.
3. **Why Query 1 + Query 2 Scales Better Than `LEFT JOIN`:** Splitting `ValidateAndSummarizeCommittedRecords` into a covering-index `GROUP BY segment_id` scan over `ix_records_segment_ticks(segment_id, ticks)` plus an unjoined `[1..commit_cursor]` aggregate scan avoids 25,000 per-row `clock_segments` lookups (`40.134 ms` intermediate `LEFT JOIN` P50 in PR #34). Note that `02_TECHNICAL_DESIGN.md` §5 still depicts the superseded `LEFT JOIN` query and is flagged in `08_INDEPENDENT_REVIEW.md`.
4. **Environment Limitations:** Measured on a single Windows workstation (`TempWorkspace`, `Pooling = false`, per-call file open); cold-cache I/O, HDD seek latencies, and Linux timings are not represented.
