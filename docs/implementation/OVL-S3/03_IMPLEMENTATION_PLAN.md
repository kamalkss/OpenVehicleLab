# OVL-S3 — Implementation Plan

- **Task ID:** `OVL-S3`

---

## 1. Implementation Steps Executed

1. **Storage Error & Configuration Contracts (`OpenVehicleLab.Core.Diagnostics`):**
   - `LocalContextStorageErrorKind.cs`: define `LockTimeout`, `Cancelled`, `PermissionDenied`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `IoFailure`.
   - `LocalContextStorageException.cs`: typed exception storing validated `ErrorKind`, `FilePath`, message, and inner exception.
   - `LocalJsonStoreOptions.cs`: validated `LockTimeout` (`5 s`), `LockPollInterval` (`15 ms`), `MaxReadBytes` (`4 MiB`).
2. **Atomic Cross-Process JSON File Engine (`AtomicLockedJsonFile.cs`):**
   - Exclusive `.lock` acquisition with sharing-violation vs. permission/IO distinction and `ManualResetEventSlim` bounded wait.
   - Bounded stream reader (`MaxReadBytes + 1`), UTF-8 BOM handling, empty/whitespace detection, `JsonException` → `MalformedJson`, null/validator rejection → `InvalidContent`.
   - Unique `<targetPath>.<guid:N>.tmp` staging with `Flush(flushToDisk: true)`, `File.Move(..., overwrite: true)`, own-temp-only cleanup in `finally`, and `internal` `WriteStageHook` for deterministic fault injection (exposed to `OpenVehicleLab.Core.Tests` via `[assembly: InternalsVisibleTo("OpenVehicleLab.Core.Tests")]`).
3. **Store Refactoring (`LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, `LocalResearchNoteStore`):**
   - Route `LoadAll`, `Upsert`/`Delete`, `Save`, `SaveNote`/`DeleteNote` through `AtomicLockedJsonFile`.
   - Add per-record semantic validators preserving backward compatibility for valid existing JSON files.
   - Preserve retention caps (`500` / `200` / `500`) and all existing public signatures alongside `LocalJsonStoreOptions` and `CancellationToken` support.
4. **Verification & Documentation:**
   - Implement `LocalJsonStorageConcurrencyTests.cs` (thread barriers, real child `dotnet` processes, killed lock holder, Desktop `LocalResearchNoteStore` worker, negative & fault-injection suite) and `LocalJsonStorageBenchmarkTests.cs` (`[Explicit]`).
   - Run `CoreDependencyGuardTests`, `OpenVehicleLab.Core.Tests`, `OpenVehicleLab.Storage.Tests`, and `[Explicit]` benchmarks.
   - Document results in `docs/implementation/OVL-S3/00..11`.
