# Wave 1 fix plan: SB05, SB06, SB07, SB14

- Status: **Plan only.** No branch has been changed. Date 2026-12-17.
- Verdict from the owner's reviews: **changes requested on all four branches.** Nothing is pushed, so fixes are new commits on the existing branches (no amend, no rebase).
- Branches, all from `753181c`: `task/sb05-open-denial` (`5ca2701`), `task/sb06-artifact-checks` (`67ce27e`), `task/sb07-can-replay` (`3ce6b18`), `task/sb14-diagnostic-model` (`a6288c9`). No file is changed by more than one branch.

Evidence labels: **[reproduced]** run with synthetic input; **[code]** read in the branch source; **[confirm]** inferred, a test must prove it first.

## Owner decisions (binding for implementers)

| Topic | Decision |
|---|---|
| SB05 grant lifetime | 24 hours maximum, 1 hour default |
| SB05 build binding | Exact build binding. A changed build needs a new grant |
| SB06 approval JSON | Concept accepted. Strict schema and type validation before any approval check |
| SB06 `backup_sha256` | Mandatory for firmware write approval |
| SB14 non-target ECU | A valid reply counts as evidence for that ECU only |
| SB14 quiet period | Configurable. No fixed duration is assumed to guarantee correlation |

Every fix starts with a failing test that reproduces the finding.

## SB05: open denial

| # | Finding | Fix | Tests |
|---|---|---|---|
| 5.1 | **[code]** Identity is read from the `Enum\USB` registry tree, which also holds entries for devices that are not plugged in. A stale entry can name the wrong device on a reused COM number | Enumerate only **present** devices (Windows SetupAPI or CfgMgr32, no new package). Require a real USB serial number; a location-derived instance ID gives `IdentityUnavailable` | Stale entry, two entries per port, no serial number |
| 5.2 | **[code]** `ArrivalStamp` is always empty, so a replug onto the same port and identity is not detected | Stamp from the device's last-arrival time. Missing stamp means deny | Same port and identity, new arrival time |
| 5.3 | **[code]** `Open()` runs well after the last revalidation | Revalidate immediately before `Open()` and again right after it; close and fail if anything changed | Fake catalog changes between each step |
| 5.4 | **[code]** Conflicting grants resolve to "allow" if any one says capture bridge | Two grants with the same scope, device and build make the whole file invalid. Reject duplicate and unknown JSON properties | Capture plus log-only for one device; duplicate key |
| 5.5 | **[code]** Expiry is checked before open only; `acquire-can` can then run up to 300 s past it | Deny when the requested duration exceeds the grant's remaining time. Recheck the clock before `Open()` | Grant expiring mid-run; expiry between steps |
| 5.6 | Decision: default lifetime | `expiresUtc` optional, defaulting to issue time + 1 h; over 24 h stays invalid | Omitted, 1 h boundary, 24 h boundary |
| 5.7 | **[confirm]** The build ID is the CLI module's ID only. A change inside `Core` (where the authorizer lives) may not change it | Derive the ID from all OpenVehicleLab assemblies in the process | Prove that a Core-only change alters the ID |

Done when: fake factory counts stay zero for every new denial, and `SerialPort` is still constructed in one place.

## SB06: flash tooling

| # | Finding | Fix | Tests |
|---|---|---|---|
| 6.1 | **[reproduced]** One record with `"action": [...]` and `"board": [...]` arrays approves `write` on board B | Validate exact JSON types before reading any field: strings are strings, one value each | This exact record must be refused |
| 6.2 | **[reproduced]** `"schema": "1"`, a numeric `approver`, and `approvals` as an object are all accepted | Strict schema: exact property set, no unknown or duplicate keys, integer `schema`, array `approvals`. Same rules for the manifest | One case per violation |
| 6.3 | **[reproduced]** An approval expiring in year 9999 is accepted | Require `issued_utc` and `expires_utc` in UTC with `Z`, read as raw strings, lifetime at most 24 h | Over-long, offset form, missing issue time |
| 6.4 | Decision: `backup_sha256` | Required, 64 hex, for `write`. An empty array or null is a schema error | Missing, null, `[]`, wrong |
| 6.5 | **[code]** Containment is a text-prefix check; only the last file is checked for being a link | Reject a reparse point at **every** path component for manifest, artifacts, backup and approval file. Re-hash right before execution | Junction inside `build/` pointing outside |
| 6.6 | **[code]** Approvals are not bound to a device, so one approval works on any unit on any port | Each record names a USB device identity, compared with a read-only PnP lookup of `-Port`. `backup` and `write` also bind the chip ID and flash size from the identification evidence | Other port, other unit, capacity mismatch |
| 6.7 | **[code]** Only the manifest's own claim about the `app` partition is checked; `partition-table.bin` is never read | Parse the binary table: entry magic, MD5 row, alignment, no overlaps, within flash, `app` entry equal to the manifest | Overlap, bad MD5, beyond flash, mismatch |

Done when: `flash-bench.ps1 -SelfTest` covers every row with zero esptool calls, `-Execute` was never passed, and no sign-off changed.

## SB07: raw CAN view

The owner launched Raw CAN and tested the synthetic demo, so basic rendering is verified.

| # | Finding | Fix | Tests |
|---|---|---|---|
| 7.1 | **[code]** Changing the session selector leaves the CAN view on the old session | `MainWindow` notifies the view from `CommitActiveSessionToUi`. The view clears at once, cancels pending work and loads if visible, keyed by workspace **and** session | Switch while loading; switch while hidden; same ID in two workspaces |
| 7.2 | **[code]** Double-click only writes the append index to the footer. The Evidence tab lists OBD rows only | Add a read-only detail panel in the CAN view: session, segment, append index, ticks, source sequence, format, raw envelope hex and validity. Add "go to append index" | Invalid envelope and the row after an evidence record |
| 7.3 | **[code]** Microsoft.Data.Sqlite runs synchronously, so loading and demo recording run on the UI thread | Run both on a worker thread, apply results on the UI thread, keep cancellation and stale-result discard | Opener that blocks synchronously must not block the caller |

Out of scope, to log separately: the existing OBD session open may have the same threading problem.

## SB14: offline diagnostic reader

| # | Finding | Fix | Tests |
|---|---|---|---|
| 14.1 | **[code]** Another ECU's or an unknown ECU's "positive" is counted after checking two bytes only, so `41 0C` with no data is evidence | Fully decode (service, PID, exact length, bitmap) before any ledger write; record for that ECU only | Short, long and garbage replies per responder kind |
| 14.2 | **[code]** A malformed negative (`7F 01`) is reported as `NegativeResponse` | Take the status from the decoder's outcome | 2-byte and 4-byte negatives |
| 14.3 | **[code]** `7F 01 78` (response pending) ends the request as a failure | Keep waiting under a bounded extended deadline; no failure recorded | Pending then positive; pending forever |
| 14.4 | **[code]** Exchanges, replies, refusals, responder outbox and ledger sources grow without limit | Fixed capacities. When full, refuse new requests and count dropped replies; mark the run incomplete. No silent loss | Each bound and its counter |
| 14.5 | **[code]** After the quiet period, a late reply for the same PID completes the next request | After a timeout, that (ECU, service, PID) is **poisoned** until an explicit resynchronise starts a new epoch. A match before then is recorded as ambiguous and gives no value or evidence | Late reply at any delay, including very long |
| 14.6 | **[code]** A second reply from the target is only logged, though it shows the first may have been stale | Mark the exchange ambiguous and withdraw its value and evidence | Duplicate inside the window |

The quiet period stays configurable as an extra filter only. It is never the proof of correlation.

## Choices I made that the owner can overrule

1. **14.5:** poisoned until resynchronise. It is safe but stops polling that PID after one timeout. The alternative is to keep polling and flag later values as ambiguous.
2. **7.2:** detail panel inside the CAN view rather than adding CAN rows to the Evidence tab.
3. **5.5:** deny a too-long duration rather than shorten it.
4. **5.1:** devices without a USB serial number are refused. Whether your CH343 bridge reports one is unverified.
5. **6.6:** `identify` binds the USB identity only, because the chip ID is unknown until it has run.

## Execution

1. One fix agent per branch, in its existing worktree, given only its table and the decisions. At most 3 at once: SB05, SB06, SB14 first, then SB07.
2. Each commits on its branch. No push, PR or merge.
3. A fresh read-only reviewer per branch checks every row against the diff. Blocker or Major goes back for one more round.
4. Then verification, one branch at a time: Release build with warnings as errors, the **whole** solution test run (the earlier full reruns did not finish), `check-no-tx.ps1` with `-SelfTest`, and `flash-bench.ps1 -SelfTest`. Report counts per project.
5. Stop at an owner packet. Push and PRs only when asked.

Stop rules are unchanged: no port open, flash, CAN traffic, gate or sign-off change, or storage or wire-contract change.
