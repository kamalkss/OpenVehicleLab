# OVL-D4 — Engineering Learning Guide

This guide explains the session identity, resolution, and async switching invariants introduced in `OVL-D4` (Wave 2A).

---

## 1. Why Bare `SessionId` Strings Break Multi-Workspace Engineering Workflows

A session ID like `run1` is only unique *within* a single workspace directory (`<workspace>/sessions/run1/session.ovl.sqlite`). Treating `run1` as a global identifier creates four distinct bugs:
1. **History Collision:** Storing `EntryId = "sess-run1"` in a single JSON file (`LocalVehicleHistoryStore`) causes Workspace B's `run1` to overwrite Workspace A's `run1`.
2. **Silent Cross-Workspace Fallback:** Looking up `"run1"` across history or `_activeWorkspace` can silently open Workspace A's evidence when the user selected Workspace B's `run1`.
3. **False Deduplication in Recurrence:** A `HashSet<string>` on `SessionId` silently drops Workspace B's `run1` during fault recurrence analysis.
4. **Digest Non-Uniqueness Trap:** Even an `EvidenceDigest` (SHA-256 of raw evidence) is *not* a primary key, because two different diagnostic runs (or synthetic fixtures) can record identical bytes in separate workspaces.

**Solution:** Model every session by `(NormalizedWorkspaceRoot, SessionId)` in `SessionReference`, hash the canonical `(WorkspaceRoot, SessionId)` pair into history entry IDs (`sess-{16hex}-{sessionId}`), and represent legacy workspace-less records explicitly (`IsLegacyAmbiguous = true`).

---

## 2. Atomic Publication & Generation Guards in Async UI Switching

When switching from Session A to Session B asynchronously (`OpenSessionReadOnlyAsync`):
- **Failure Isolation:** Never clear or replace `_activeSession` / `_activeReference` before the new session finishes loading and passes validation. If Session B fails to open, Session A stays intact.
- **Monotonic Generations + Linked Cancellation:** Each request captures `requestGeneration = ++_latestGeneration` and cancels the previous `CancellationTokenSource`. Even if a slow/non-cooperative opener ignores cancellation and returns Session A after Session C already committed, checking `requestGeneration == _latestGeneration` under `_gate` discards the stale result cleanly.

---

## 3. Keeping Comparison State & Delayed Results Honest

Changing either endpoint (`SessionA`, `SessionB`) or `SignalId` invalidates any prior `SessionComparisonResult` immediately. In addition, `SessionComparisonSelectionState.TryCommitResult` verifies that the current `(SessionA, SessionB, SignalId)` still matches the tuple captured before an async comparison started—preventing slow comparisons from overwriting newer selections.
