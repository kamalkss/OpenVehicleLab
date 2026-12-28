# OVL-S3 — Implementation Report

- **Task ID:** `OVL-S3`
- **Branch:** `fix/ovl-s3-concurrent-context-storage`
- **Base Commit:** `ea73ebda2619c42f1eabd5a881637a70e71206fd`

---

## 1. Summary of Created & Modified Files

### `src/OpenVehicleLab.Core/Diagnostics/`
1. **[`LocalContextStorageErrorKind.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/LocalContextStorageErrorKind.cs)** *(new)*: Public enum classifying `LockTimeout`, `Cancelled`, `PermissionDenied`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, and `IoFailure`.
2. **[`LocalContextStorageException.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/LocalContextStorageException.cs)** *(new)*: Public sealed exception carrying `ErrorKind` (validated via `DomainValidation.ValidateDefinedEnum`) and `FilePath`.
3. **[`LocalJsonStoreOptions.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/LocalJsonStoreOptions.cs)** *(new)*: Public sealed options class defaulting to `DefaultLockTimeout` (`5 s`), `DefaultLockPollInterval` (`15 ms`), and `DefaultMaxReadBytes` (`4 MiB`).
4. **[`AtomicLockedJsonFile.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/AtomicLockedJsonFile.cs)** *(new)*: Public sealed transactional JSON file engine implementing:
   - Persistent sibling `<targetPath>.lock` (`FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None`) never deleted during locking.
   - Contention vs. permission/IO classification (`ERROR_SHARING_VIOLATION` `0x80070020`, `ERROR_LOCK_VIOLATION` `0x80070021`, `EAGAIN` `11`/`35` vs. `UnauthorizedAccessException` and structural `IOException` subclasses).
   - `ManualResetEventSlim(false, spinCount: 0)` wait loop supporting immediate cancellation wakeup without pulling `System.Threading.Thread` into `OpenVehicleLab.Core`.
   - `ArrayPool<byte>` + `MemoryStream` bounded stream reader enforcing `MaxReadBytes` by reading up to `maxBytes + 1` bytes directly from the opened stream.
   - UTF-8 BOM stripping, whitespace-only/missing-file empty handling, `JsonException` → `MalformedJson`, and validator-driven `InvalidContent` without altering damaged files.
   - Unique `<targetPath>.<guid:N>.tmp` staging (`FileMode.CreateNew`), `Flush(flushToDisk: true)`, `File.Move(tempPath, TargetPath, overwrite: true)`, own-temp-only `finally` cleanup, and `internal` `WriteStageHook` exposed via `InternalsVisibleTo("OpenVehicleLab.Core.Tests")`.
5. **[`LocalVehicleHistoryStore.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/LocalVehicleHistoryStore.cs)** *(modified)*: Migrated `LoadAll`, `LoadForVehicle`, `Upsert`, and `Delete` to `AtomicLockedJsonFile` with entry validation, `MaxEntries = 500`, optional `LocalJsonStoreOptions`, and `CancellationToken` overloads.
6. **[`LocalGuidedInvestigationStore.cs`](../../../src/OpenVehicleLab.Core/Diagnostics/LocalGuidedInvestigationStore.cs)** *(modified)*: Migrated `LoadAll`, `FindMatch`, and `Save` to `AtomicLockedJsonFile` with serialized revision increments inside the lock, `MaxRecords = 200`, record/hypothesis validation, optional `LocalJsonStoreOptions`, and `CancellationToken` overloads.

### `src/OpenVehicleLab.Desktop/`
7. **[`LocalResearchNoteStore.cs`](../../../src/OpenVehicleLab.Desktop/LocalResearchNoteStore.cs)** *(modified)*: Migrated `LoadAll`, `SaveNote`, and `DeleteNote` to `AtomicLockedJsonFile` (replacing the fixed `.tmp` path and unlocked read-modify-write), preserving `MaxNotes = 500`, adding note validation, optional `LocalJsonStoreOptions`, and `CancellationToken` overloads.

### `tests/OpenVehicleLab.Core.Tests/Diagnostics/`
8. **[`LocalJsonStorageConcurrencyTests.cs`](../../../tests/OpenVehicleLab.Core.Tests/Diagnostics/LocalJsonStorageConcurrencyTests.cs)** *(new)*: 21 deterministic tests covering multi-thread barriers, real child `dotnet` processes across all 3 stores, killed lock-holder OS handle recovery, timeout, cancellation, bounded stream boundary, malformed JSON / invalid UTF-8, semantic validation, read-only permission failures, fault-injected staging cleanup, backward compatibility, and retention caps.
9. **[`LocalJsonStorageBenchmarkTests.cs`](../../../tests/OpenVehicleLab.Core.Tests/Diagnostics/LocalJsonStorageBenchmarkTests.cs)** *(new, `[Explicit]`)*: Measures read/write/lock latency, managed allocations, file-size scaling (`N = 10, 100, 500`), and 1-thread vs. 4-thread contention throughput.
