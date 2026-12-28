# OVL-S3 — Failure Mode Analysis

- **Task ID:** `OVL-S3`

---

## 1. Mitigated Failure Modes

| Failure Mode | Mechanism | Guard / Detection | Resulting Behaviour | Verified By |
|---|---|---|---|---|
| **Lost updates across threads/processes (`F-S3`)** | Two writers load stale JSON simultaneously and overwrite each other | Sibling `<targetPath>.lock` (`FileShare.None`) held across read-mutate-stage-move | All writers serialize strictly; 0 lost distinct-key edits; sequential guided revisions | `ConcurrentThreads*`, `RealChildProcesses*` (4 tests) |
| **Fixed temp-file collision** | Concurrent writers use identical `<target>.tmp` path | Unique `<target>.<guid:N>.tmp` with `FileMode.CreateNew` inside held `.lock` | Zero temp collisions; unique staging per transaction | `ConcurrentThreads*`, `FaultInjectionDuringStagingAndReplaceCleansOnlyOwnTempFileAndPreservesTarget` |
| **Crashed/killed lock holder leaves stale lock** | Holder process terminates abruptly via `SIGKILL`/`Process.Kill` | Never delete `.lock`; rely on OS handle closure on process exit | OS immediately releases handle; waiting writer acquires lock and succeeds | `KilledChildProcessHoldingLockReleasesOsHandleForWaitingWriter` |
| **Unbounded memory allocation on giant JSON** | Malicious/corrupted multi-MB sidecar loaded via `File.ReadAllText` | Stream read loop stops at `MaxReadBytes + 1` bytes | Throws `LocalContextStorageException(FileTooLarge)` immediately; file untouched | `BoundedReadEnforcesExactMaxReadBytesBoundaryWithoutReadingEntireOversizedFile` |
| **Corrupted JSON or invalid UTF-8** | Truncated write, non-JSON text, wrong root token, invalid UTF-8 | `JsonSerializer.Deserialize<T>` `JsonException` handler | Throws `MalformedJson`; damaged file is NOT deleted or overwritten | `MalformedJsonThrowsMalformedJsonAndPreserveDamagedFile`, `InvalidUtf8BytesThrowMalformedJsonAndPreserveFile` |
| **Semantically invalid JSON (`"null"`, bad version/enum)** | Valid JSON syntax that violates store schema | Explicit `validate` delegate + null check (`"null"` rejected) | Throws `InvalidContent`; existing file preserved untouched | `SemanticValidationDistinguishesInvalidContentFromEmptyAndWhitespace`, `DesktopLocalResearchNoteStoreEnforcesBoundsValidationAndErrorHandling` |
| **Read-only target or lock ACL failure** | `FileAttributes.ReadOnly` on target or `.lock`, or denied directory | `UnauthorizedAccessException` caught immediately without waiting for `LockTimeout` | Throws `PermissionDenied` immediately; original target preserved; own temp deleted | `ReadOnlyTargetOrLockFileThrowsPermissionDeniedImmediatelyAndPreservesOriginal` |
| **Staging / `File.Move` I/O failure or cancellation** | Disk/move error or cancel before replace | `finally` deletes ONLY our unique `tempPath` if `!movedToTarget` | Target file preserved; unrelated `.tmp` files preserved; throws `IoFailure` / `Cancelled` | `FaultInjectionDuringStagingAndReplaceCleansOnlyOwnTempFileAndPreservesTarget`, `CancellationWorksPreCancelledWhileWaitingOnLockAndDuringStaging` |
| **Structural path failure** | Parent path component is a regular file | Non-sharing `IOException` (`DirectoryNotFoundException` / `IOException`) | Throws `IoFailure` immediately | `ParentPathOccupiedByRegularFileThrowsIoFailure` |

---

## 2. Residual Assumptions & Boundaries

1. **Cooperative Locking:** Processes outside OpenVehicleLab that overwrite `<targetPath>` without acquiring `<targetPath>.lock` are not serialized against `AtomicLockedJsonFile` reads, though atomic rename prevents half-written files.
2. **NTFS Aliases & Symlinks:** Hard links, junctions, UNC vs. mapped drives, or differing case under case-sensitive directories can produce distinct lock filenames; callers must supply consistent canonical paths.
3. **Host UI Handling (`F-D5`):** `MainWindow.xaml.cs` was explicitly out of scope for `OVL-S3` and still needs `F-D5` error-boundary handling to surface `LocalContextStorageException` cleanly to the WPF user.
