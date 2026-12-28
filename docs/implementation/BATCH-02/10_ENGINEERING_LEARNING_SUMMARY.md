# Batch 02 — Engineering Learning Summary

This document synthesizes the core systems-engineering principles applied across Batch 02 directly from the verified production implementations and defects caught during integration.

---

## 1. Cross-Process Mutual Exclusion & Atomic Filesystem Replacement (`OVL-S3`)

- **Why naive `Read -> Modify -> WriteAllText("file.tmp") -> File.Move` fails:** Even if `File.Move(overwrite: true)` atomically swaps the directory entry at the end, two concurrent processes still read the **same stale snapshot `V0`** at the beginning, add keys `A` and `B` independently, and the second `File.Move` silently erases `A` (**lost update anomaly**). A fixed `.tmp` name also collides across concurrent writers.
- **Why never `File.Delete(lockPath)` on unlock:** If Process P1 holds `.lock`, P2 waits, P1 closes AND deletes `.lock`, and P2 wakes up, creates a *new* `.lock` inode/file-object while P3 sees P1's deleted path or P2's new path, two writers can hold distinct lock objects simultaneously. Keeping `.lock` permanent and locking via OS exclusive share (`FileMode.OpenOrCreate, FileShare.None`) binds mutual exclusion to a single persistent file identity, and the OS kernel automatically releases the lock handle if the holder crashes (`Process.Kill`).
- **Real-world equivalents:** Distributed state metadata locking, financial ledger sidecar staging, browser profile locks, and package manager cache coordination.

## 2. Bounded Untrusted Parsing Before Materialization (`OVL-S3` & `OVL-S1`)

- **Trap:** Checking `new FileInfo(path).Length` before `File.ReadAllText(path)` exhibits a classic **TOCTOU** (Time-of-Check to Time-of-Use) gap and still loads the entire string before validation. Reading directly from an opened `Stream` up to `MaxReadBytes + 1` bytes in `AtomicLockedJsonFile` bounds peak memory *while* deserializing, just as `OVL-S1` validates `records` count against `commit_cursor` via covering index aggregation (`ix_records_segment_ticks`) without pulling 64 KiB payloads into managed memory.
- **Real-world parity:** Streaming HTTP body size caps, gRPC/Kafka frame parsers, and telemetry ingestion gateways.

## 3. Window-Owned Async State Machines vs Visual Lifecycle Events (`OVL-D3`)

- **Why WPF `Unloaded` is a dangerous ownership boundary:** `TabControl` swaps visual trees dynamically on tab switches (`Unloaded` fires while the window and user workflow are still alive!). Binding cancellation or worker disposal to `Unloaded` turns UI virtualization/navigation into accidental termination of background data acquisition.
- **Correct split:** `AcquisitionLifecycleController` owns the worker `Task`, single active `CancellationTokenSource`, and monotonic `_generation` at **window lifetime** (`Closing` / `Dispose`), while `Unloaded`/`Loaded` only toggle view attachment (`DetachUi`/`AttachUi`) and pause/restart UI-only timers.
- **Subtle concurrency lesson from `F-W4-1` and `F-W4-5`:** Whenever teardown (`OnUnloaded`) resets UI scheduling state (`_uiCoalescer.Reset()`), detaching the notification source (`_controller.DetachUi()`) **must happen first** under lock so a worker thread never passes the `IsUiAttached` check before `DetachUi()` and writes into a post-reset coalescer. Similarly, `DisconnectAsync` must be tracked alongside active recording workers so `ShutdownAsync` never disposes transport locks concurrently with an in-flight disconnect.

## 4. Event Coalescing, Monotonic Time & Out-of-Order Resync (`OVL-D2` & `F-W4-2`)

- **Wall clock vs monotonic time:** `DateTimeOffset.UtcNow` can jump backward on NTP adjustments or sleep/wake, producing negative or frozen sensor ages. Host age calculations should subtract monotonic `Stopwatch.GetTimestamp()` deltas (`Elapsed`), keeping UTC strictly for audit display.
- **Why UI coalescing must stay strictly downstream of durable capture:** `BoundedUiUpdateCoalescer` dropped UI frame work from `20,000` redraws (`585 MB`) down to `5` redraws (`37 KB`) without dropping a single record from SQLite because SQLite ingestion runs directly on `RecordingCoordinator`'s bounded channel independently of UI throttling.
- **Why `!=` caused false discontinuities (`F-W4-2`):** Resynchronizing buffered samples against live samples using `obs.RelativeTimestampTicks != existing.LastSourceTicks` assumes strict causality; whenever two rapid samples shared a `DateTimeOffset.UtcNow` tick, equality held and an older sample replayed backward (`< LastSourceTicks`), tricking the discontinuity detector. Causality checks across buffers must always test strict monotonicity (`>`), never inequality (`!=`).

## 5. Identity Disambiguation & Honest Semantic Separation (`OVL-D1`, `OVL-D4`, `OVL-D5`)

- **Composite keys prevent false merging:** Both ECU channels (`(Service, PID, ResponderEcu)` — distinguishing `7E8` from `7E9` and `(unknown ECU)`) and Diagnostic Sessions (`(NormalizedWorkspaceRoot, SessionId)`) fail catastrophically when flattened to a single string (`"010C"` or `"run1"`). Even cryptographic `EvidenceDigest` cannot replace `(Workspace, SessionId)` because two distinct acquisitions of the same deterministic fixture share an identical digest!
- **Operational vs programming errors (`OVL-D5`):** Catching `Exception` broadly hides bugs (`NullReferenceException`); catching explicit domain/storage categories (`LocalContextStorageException`, `IOException`, `JsonException`) lets software surface clear recovery instructions, preserve form inputs and damaged user files, and still surface real code defects immediately.
