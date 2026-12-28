# OVL-D4 — Performance & Resource Report (Wave 2A)

- **Task ID:** `OVL-D4` (Wave 2A)

---

## 1. Algorithmic Complexity & Allocations

- **`SessionReference.CreateHistoryAssociationEntryId`:** Single stack-friendly `SHA256.HashData` over UTF-8 `(canonicalWorkspace + "\n" + sessionId)` (`O(pathLength)`), producing a fixed 22-char prefix + `sessionId` (`<= 86` chars total).
- **`DesktopSessionService.ListSessionIds` / `ListSessionReferences`:** Single pass over `<workspace>/sessions/*` checking `File.Exists` on `session.ovl.sqlite` without opening SQLite connections during discovery (`O(S)` stat checks for `S` session directories).
- **`SessionSwitchCoordinator`:** Cancellation of superseded requests is `O(1)` (`CancelAsync`), lock hold time covers only integer generation increment, CTS swap, and reference assignment; all SQLite I/O runs outside `_gate`.
- **`RecurrenceBatchRunner`:** `HashSet<SessionReference>` with `SessionReference.IdentityComparer` deduplicates in `O(1)` average per entry, avoiding redundant SQLite opens for duplicate history entries pointing to the same `(WorkspaceRoot, SessionId)`.

## 2. Observed Test Execution Timings

- `OpenVehicleLab.Desktop.Tests` (`39` tests including real SQLite synthetic recordings and replays): `5.9383 Seconds` (`dotnet test`, Release, `-m:1`).
- `DesktopReplaySmoke.cs`: `27s` total wall time including `dotnet run` build check and off-screen WPF rendering (`Exit 0`).
