# OVL-S3 — Technical Design

- **Task ID:** `OVL-S3`
- **Target Assemblies:** `OpenVehicleLab.Core`, `OpenVehicleLab.Desktop`

---

## 1. Design Decisions & Alternatives

| Decision Area | Considered Alternative | Selected Approach & Rationale |
|---|---|---|
| **Locking Primitive** | Named OS `Mutex` or `FileShare.None` directly on `<targetPath>` | Dedicated sibling `<targetPath>.lock` opened with `FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None`. Named mutexes require platform-specific name escaping and cross-session ACL care; locking `<targetPath>` directly fails atomic `File.Move` replacement on Windows. |
| **Wait Mechanism** | `Thread.Sleep` polling | `ManualResetEventSlim(initialState: false, spinCount: 0)` allocated lazily only on contention. Avoids tight CPU spin, wakes immediately on `CancellationToken` cancel, and keeps `OpenVehicleLab.Core` free of `System.Threading.Thread` (`CoreDependencyGuardTests`). |
| **Stream Size Bound** | Checking `FileInfo.Length` only | Streaming `MemoryStream` + `ArrayPool<byte>` reading up to `maxBytes + 1` bytes directly from the opened `FileStream` (`FileShare.ReadWrite \| FileShare.Delete`). Prevents TOCTOU races and unbounded reads on unseekable or growing streams. |
| **Cancellation & Error Surface** | Raw `IOException` / `JsonException` / `OperationCanceledException` | Unified `LocalContextStorageException` carrying `LocalContextStorageErrorKind` (`LockTimeout`, `Cancelled`, `PermissionDenied`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `IoFailure`) and `FilePath`, with inner exceptions preserved. |
| **Public API Compatibility** | Modifying existing method signatures with optional `CancellationToken = default` | Preserved exact parameterless/existing signatures as forwarding methods alongside `CancellationToken` overloads, preserving source, binary, and method-group compatibility. |

---

## 2. Transaction Sequence

```mermaid
sequenceDiagram
    participant Caller as Store Caller
    participant File as AtomicLockedJsonFile
    participant Lock as "<target>.lock"
    participant Target as "<target>"
    participant Temp as "<target>.<guid>.tmp"

    Caller->>File: Update(defaultFactory, mutate, validate, ct)
    File->>Lock: OpenOrCreate(ReadWrite, Share.None) [bounded wait]
    Lock-->>File: Exclusive OS handle held
    File->>Target: Open(Read, Share.ReadWrite | Share.Delete)
    File->>File: Read <= MaxReadBytes + 1, strip UTF-8 BOM, deserialize & validate
    File->>Caller: mutate(currentState) -> (nextState, shouldWrite)
    alt shouldWrite == true
        File->>File: Validate nextState & serialize UTF-8 bytes
        File->>Temp: CreateNew, Write, Flush(flushToDisk: true)
        File->>Target: File.Move(Temp, Target, overwrite: true)
    end
    File-->>Lock: Dispose handle (never unlink .lock)
```

---

## 3. Windows / NTFS & Cooperative-Locking Assumptions

1. **Cooperative Protocol:** Serialization holds across all writers and readers coordinating via `<targetPath>.lock`. External tools writing directly to `<targetPath>` bypass the lock, though `File.Move(tempPath, targetPath, overwrite: true)` still ensures whole-file replacement rather than torn writes.
2. **Path Canonicalization & Aliases:** `AtomicLockedJsonFile` normalizes `TargetPath` via `Path.GetFullPath`. On Windows/NTFS, distinct path aliases pointing to the same file (hard links, junctions, mapped drives vs. UNC paths, 8.3 short names, or mixed casing in per-directory case-sensitive mode) can resolve to distinct `<targetPath>.lock` filenames; callers are expected to pass canonical paths consistently.
3. **Symbolic Links / Reparse Points:** `<targetPath>.lock` is created beside `<targetPath>` (not the symlink target), and `File.Move(..., overwrite: true)` replaces the link entry at `<targetPath>` rather than writing through to a remote target.
