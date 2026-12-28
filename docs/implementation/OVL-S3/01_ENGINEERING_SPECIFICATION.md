# OVL-S3 — Engineering Specification

- **Task ID:** `OVL-S3`
- **Status:** Implemented & verified on `fix/ovl-s3-concurrent-context-storage`
- **Authoritative Contracts:** [SAFETY.md](../../SAFETY.md) · [CODE_STYLE.md](../../engineering/CODE_STYLE.md)

---

## 1. Functional Requirements

- **FR-1 (Cross-Process Exclusive Serialization):** Reads and read-modify-write updates on a local JSON sidecar MUST acquire an exclusive OS handle on a dedicated sibling lock file `<targetPath>.lock` (`FileMode.OpenOrCreate`, `FileAccess.ReadWrite`, `FileShare.None`). The `.lock` file MUST NEVER be deleted or recreated during lock release so all contenders synchronize on the same OS file identity and crashed/killed holders release locks automatically.
- **FR-2 (Bounded Lock Wait & Cancellation):** Lock acquisition MUST enforce `LockTimeout` (default `5 s`) and `LockPollInterval` (default `15 ms`) without tight CPU spin, support `CancellationToken` before, during wait, and during staging, and classify lock contention (`LockTimeout`), ACL/read-only failures (`PermissionDenied`), cancellation (`Cancelled`), and structural I/O failures (`IoFailure`) cleanly via `LocalContextStorageException`.
- **FR-3 (Bounded Stream Reading):** Stream reading MUST enforce `MaxReadBytes` (default `4 MiB`) by counting bytes actually read from the opened stream (reading at most `maxBytes + 1` bytes), never relying solely on `FileInfo.Length`. Exceeding `MaxReadBytes` MUST throw `LocalContextStorageException(FileTooLarge)` without modifying the file.
- **FR-4 (JSON vs. Semantic Validation):** Missing files, 0-byte files, and whitespace-only files (including optional UTF-8 BOM) MUST yield an empty collection. Invalid JSON syntax or invalid UTF-8 MUST throw `MalformedJson` without modifying or deleting the file. Valid JSON violating domain invariants (e.g., root `"null"`, `[null]`, wrong `FormatVersion`, blank required ID, undefined enum, `Revision < 1`) MUST throw `InvalidContent` without modifying or deleting the file.
- **FR-5 (Atomic Staging & Cleanup):** Mutations MUST serialize inside the held `.lock`, write to a unique sibling temp file `<targetPath>.<guid:N>.tmp` (`FileMode.CreateNew`), call `Flush(flushToDisk: true)`, and atomically replace via `File.Move(tempPath, targetPath, overwrite: true)`. On any failure, ONLY the store's own `tempPath` is deleted; pre-existing target files and unrelated `.tmp` files remain untouched.
- **FR-6 (API Compatibility & Retention Caps):** Preserve existing public signatures on `LocalVehicleHistoryStore` (`MaxEntries = 500`), `LocalGuidedInvestigationStore` (`MaxRecords = 200`), and `LocalResearchNoteStore` (`MaxNotes = 500`), adding optional `LocalJsonStoreOptions? options = null` constructor parameters and `CancellationToken` overloads.

---

## 2. Non-Functional Requirements

- **NFR-1 (Core Portability):** `OpenVehicleLab.Core` MUST retain zero external dependencies and only reference `CoreDependencyGuard.AllowedCompiledAssemblies` (`CoreDependencyGuardTests` 7/7 pass).
- **NFR-2 (Code Style & Warnings):** `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, one primary type per file, namespace matching folder.
- **NFR-3 (Deterministic Testing):** Concurrency tests MUST coordinate via barriers, stdin/stdout process handshakes, OS process termination, and explicit fault-injection hooks rather than arbitrary sleeps.
