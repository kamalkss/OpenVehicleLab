# OVL-S1 — Engineering Learning Guide

This guide explains the engineering principles behind `OVL-S1` using the exact code and failure modes in OpenVehicleLab, rather than abstract textbook summaries.

---

## 1. The Core Problem: Write-Path Guarantees vs. Read-Path Trust

A common mistake in storage-backed systems is assuming that because the **writer** enforces strict invariants (`STRICT` SQLite tables, `FOREIGN KEY` constraints, single-writer transactions, and `ValidateFinalization`), any database read later by a **reader** still satisfies those invariants.

In OpenVehicleLab (`418c8d2`), the write path (`DedicatedSqliteSessionWriter.cs`) carefully guaranteed:
- Atomic insertion of `clock_segments` + `records` + `session.commit_cursor` in one SQLite transaction.
- `ValidateFinalization(...)` refusing to mark a session `Complete` if `_hasPersistedLossEvent` was true or `OperationalOutcome != StoppedNormally`.

Yet the read path had **two divergent verification models**:
- `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` checked `schema_version`, `canonical_version`, `session.schema_version`, and `COUNT(*) == commit_cursor` for `[1..commit_cursor]`, and `CanonicalEvidenceStreamHasher` checked `Complete` vs loss events during replay.
- `SqliteSessionStore.InspectAsync` checked **only** `metadata.schema_version == '1.0'`, counted `kind IN (1, 2)` and `kind = 3` at `append_index <= @c`, scanned `kind = 3` for loss counts, and **trusted `session.completeness` blindly**.

**Why this matters in professional systems:** Whenever a tool has a fast summary/status gate (`ovl inspect --require-complete`) and a slower deep consumer (`ovl replay --digest`), any validation gap between them creates a **TOCTOU / validation-asymmetry hazard**: automation or operators trust the fast gate (`Exit 0: Complete`), even when a row was deleted (`append_index = 2` missing), a file was truncated, or metadata was edited externally.

---

## 2. Fundamental 1: Proving Prefix Contiguity with the Pigeonhole Principle

In an append-only event log backed by an `INTEGER PRIMARY KEY` (`records.append_index`), how do you prove in SQL that the committed prefix contains **every** integer `1, 2, ..., C` with no gaps, no negative keys, and no uncommitted tail rows, without loading `N` rows into C#?

Because `INTEGER PRIMARY KEY` guarantees uniqueness and integer type (on an intact table), the set of row keys `K` satisfies `K == {1, 2, ..., C}` **if and only if**:
1. There are no keys `<= 0` (nor `NULL` or non-integer keys if the table schema was altered).
2. There are no keys `> C`.
3. `|K ∩ [1, C]| == C`.

By the **pigeonhole principle**, `C` distinct integers in `[1, C]` must cover every integer `1..C` with zero gaps! Notice how `ValidateAndSummarizeCommittedRecords` in [`SqliteSessionIntegrityValidator.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSessionIntegrityValidator.cs) checks these three conditions in SQL without allocating a single row object in .NET.

---

## 3. Fundamental 2: SQLite Query Planning, Joins, and Covering Indexes

During `OVL-S1`, our first implementation of `ValidateAndSummarizeCommittedRecords` wrote a single SQL query joining `records` to `clock_segments`:
```sql
SELECT ... FROM records r LEFT JOIN clock_segments cs ON cs.segment_id = r.segment_id ...
```
On 25,000 rows, P50 latency jumped from **14.9 ms** (baseline) to **40.1 ms** (2.69× slower)!

**Why?**
1. Even though `clock_segments` had only 1 row, SQLite's nested-loop `LEFT JOIN` performed a B-tree lookup on `clock_segments` and evaluated multiple per-row expressions (`cs.segment_id IS NULL OR cs.started_at_append < 0 OR ...`) **25,000 times**.
2. Notice the algebraic equivalence: for all records sharing a `segment_id`, `r.append_index > cs.started_at_append` holds for **every** record in that segment if and only if it holds for `MIN(r.append_index)`!
3. Look at [`SqliteSchema.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSchema.cs) line 71:
   `CREATE INDEX ix_records_segment_ticks ON records(segment_id, ticks);`
   In SQLite rowid tables, every secondary index stores the indexed columns **plus** the rowid (`append_index`) in its B-tree leaf pages! That makes `ix_records_segment_ticks` a **covering index** for `(segment_id, ticks, append_index)`:
   ```sql
   SELECT segment_id, MIN(append_index), COUNT(*), ...
   FROM records
   GROUP BY segment_id;
   ```
   SQLite walks `ix_records_segment_ticks` in `segment_id` order with **no temp B-tree for `GROUP BY`**, **no table lookup into `records`**, and **no join into `clock_segments`**, returning typically 1–2 summary rows to C# where `segmentStartById.TryGetValue(...)` checks registration and `minAppendIndex > startedAt` once per segment!

**Principal engineer takeaway:** Always benchmark realistic row counts (`25k+`), understand B-tree covering indexes vs rowid lookups, and hoist small-dimension invariant checks (`clock_segments`, ≤1,024 entries) out of per-row SQL joins.

---

## 4. Fundamental 3: WAL Snapshot Isolation for Concurrent Readers

How can `InspectAsync` execute 4 separate `SELECT` queries (`metadata`, `session`, `clock_segments`, `records`) while `DedicatedSqliteSessionWriter` is actively committing batches in another thread/process, without observing a half-committed state?

In [`SqliteSessionStore.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSessionStore.cs), `InspectAsync` opens a `Mode=ReadOnly` connection and begins a `DEFERRED` transaction (`using SqliteTransaction tx = conn.BeginTransaction();`) **before** the first `SELECT`. In SQLite WAL mode, the first read inside a transaction acquires a snapshot mark on the WAL index (`-shm`). All subsequent `SELECT` statements in that transaction read from that exact point-in-time snapshot, completely isolated from concurrent writer commits until `tx` is disposed! That is why `ConcurrentInspectPollingDuringActiveWalRecordingRemainsConsistent` passes even under rapid concurrent batch commits.

---

## 5. Fundamental 4: Single-Source Domain Invariants & Exception Taxonomy

- **Pure Core Rules ([`SessionIntegrityRules.cs`](../../../src/OpenVehicleLab.Core/Recording/SessionIntegrityRules.cs)):** Lifecycle state machines (`Created`/`Recording`/`Draining` vs `Finalized` vs `Faulted`), completeness reason syntax, and `Complete` truth-table rules belong in `Core` (zero SQLite dependencies). Returning `(bool, out string? violation)` lets each caller translate failures into its boundary's contract:
  - `DedicatedSqliteSessionWriter.ValidateFinalization` → `ArgumentException` (invalid caller argument) or `InvalidOperationException` (illegal state transition).
  - `CanonicalEvidenceStreamHasher` → `InvalidOperationException`.
  - `SqliteSessionIntegrityValidator` → `InvalidDataException` (corrupt persisted storage → CLI exit `6`).
- **Distinguishing Corruption vs. Non-Terminal State:** In `SqliteCommittedEvidenceReader.OpenTerminalSnapshot`, structural/metadata/prefix validation runs **before** or cleanly separated from the terminal-state check:
  - Valid active `Recording` session → throws `InvalidOperationException` → `ovl replay` exits `7` (`NonTerminalSession`).
  - Corrupt or contradictory session (even if `RuntimeState == Recording`) → throws `InvalidDataException` → `ovl inspect` and `ovl replay` exit `6` (`StorageError`), and `RecoverAsync` returns `CorruptOrUnsupported` without opening `ReadWrite`.

---

## 6. How to Reproduce & Investigate Yourself

1. **Build & Run All Tests (Windows PowerShell):**
   ```powershell
   dotnet restore OpenVehicleLab.slnx --locked-mode
   dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
   dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1
   ```
2. **Reproduce Audit F-S1 from CLI:**
   ```powershell
   $ws = Join-Path $env:TEMP "ovl-fs1-repro"
   dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- simulate --scenario obd-diagnostic-demo --workspace $ws --session demo-01
   # Delete append_index = 2 in $ws\sessions\demo-01\session.ovl.sqlite using sqlite3 or Microsoft.Data.Sqlite, then:
   dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- inspect --workspace $ws --session demo-01 --require-complete
   # Expected after OVL-S1: Exit code 6 (StorageError), refusing to report Complete.
   ```
3. **Run the Explicit `InspectAsync` Benchmark:**
   ```powershell
   dotnet test tests/OpenVehicleLab.Storage.Tests/OpenVehicleLab.Storage.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~InspectionThroughputBenchmarkTests --logger "console;verbosity=detailed"
   ```
4. **Compare Queries Directly:** Inspect [`SqliteSessionIntegrityValidator.cs`](../../../src/OpenVehicleLab.Storage.Sqlite/SqliteSessionIntegrityValidator.cs) alongside [`IndependentStorageIntegrityOracle.cs`](../../../tests/OpenVehicleLab.Storage.Tests/Testing/IndependentStorageIntegrityOracle.cs) to see how SQL set/index aggregation matches row-by-row sequential verification.
