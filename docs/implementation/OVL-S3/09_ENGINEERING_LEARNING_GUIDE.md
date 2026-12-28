# OVL-S3 — Engineering Learning Guide

- **Task ID:** `OVL-S3`

---

## 1. Key Engineering Takeaways

1. **Unique Temp Files Alone Do Not Fix Read-Modify-Write Races:**
   Atomic rename (`File.Move(..., overwrite: true)`) prevents torn half-written JSON files, but if two processes both read version `V0`, add distinct items `A` and `B`, and write `V0 + A` then `V0 + B`, item `A` is silently lost. Both readers/writers must execute the entire `read -> validate -> mutate -> stage -> move` sequence inside an exclusive lock.
2. **Never Delete a Cross-Process `.lock` File:**
   Deleting `<target>.lock` when releasing a lock introduces a subtle race: Process B can open the soon-to-be-unlinked `.lock` file while Process C opens a newly created `.lock` file at the same path, giving two processes exclusive handles on two different inodes/file identities simultaneously. Leaving `<target>.lock` in place keeps all contenders on the exact same OS file identity, and the OS kernel automatically frees the handle if a holder crashes or is killed.
3. **Bounded Stream Reads Beat `FileInfo.Length`:**
   Checking `FileInfo.Length` before `File.ReadAllText` is vulnerable to TOCTOU races and unseekable streams. Reading chunks up to `maxBytes + 1` directly from the opened `FileStream` guarantees bounded memory regardless of stream behavior.
4. **Distinguish Sharing Violations from Permission & Path Errors:**
   Retrying `UnauthorizedAccessException` or `DirectoryNotFoundException` until `LockTimeout` turns an immediate configuration/permission error into a confusing 5-second timeout. Inspecting exception types and `IOException.HResult` (`ERROR_SHARING_VIOLATION`, `ERROR_LOCK_VIOLATION`, `EAGAIN`) limits retry strictly to transient lock contention.
