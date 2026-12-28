# OVL-D5 — Engineering Learning Guide

This guide explains the recoverable sidecar error-boundary pattern implemented in `OVL-D5` (`F-D5`).

---

## 1. Separating Operational Storage Failures from Programming Defects

Local JSON sidecars (`research-notes.json`, `vehicle-history.json`, `guided-investigations.json`) live on a user-editable filesystem shared with other processes, backup tools, and text editors. Failures such as:
- **Lock contention** (`LockTimeout`)
- **Manual file corruption** (`MalformedJson`, `InvalidContent`)
- **Oversized files** (`FileTooLarge` exceeding `LocalJsonStoreOptions.MaxReadBytes`)
- **OS permissions / read-only attributes** (`PermissionDenied`)
- **Filesystem I/O errors** (`IoFailure`)

are **operational** conditions, not software crashes. Conversely, `ArgumentNullException`, `InvalidOperationException`, `InvalidCastException`, and `IndexOutOfRangeException` are **programming bugs**.

`DesktopContextStorageCoordinator` catches only the operational storage exception family (`LocalContextStorageException`, `IOException`, `UnauthorizedAccessException`, `JsonException`, `OperationCanceledException`) so operational failures become recoverable UI messages while bugs still surface loudly during testing.

---

## 2. Preserving Both User Files and Unsaved Form State

When a sidecar save fails:
1. **Never touch the damaged file automatically:** Automatic delete/reset destroys user notes or history. Leave the file byte-for-byte intact on disk so the user can inspect or repair it.
2. **Never clear form inputs before persistence is confirmed:** Only clear `NoteTitleBox`, `HistoryEventTitleBox`, etc. *after* `ContextStorageOperationResult<T>.Succeeded` is `true`, allowing immediate retry once the lock or file condition clears.
3. **Never let sidecars block SQLite evidence:** SQLite recording and replay (`session.ovl.sqlite`) are authoritative diagnostic evidence; sidecar failures must stay isolated from SQLite session loading and inspection.
