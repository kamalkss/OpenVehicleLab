# G1 staged approvals: Proposal, not authorization

> **Proposal, not authorization.** This document changes no sign-off, gate status or ADR. Checkpoint item 16 in `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md` stays NOT GIVEN and every signature stays blank. Nothing here permits powering, identifying, backing up or flashing hardware. It is derived from the section "Split the circular checkpoint before any work" of the single-bus `SAFETY_CASE.md` and is submitted for owner review. The owner may accept, change or reject any part.

## Why split

The present checkpoint requires every item confirmed before power, yet identification, backup and bench observation all need powered hardware. A matching checksum also does not show the right target or a complete image set. The proposal replaces one circular decision with separate, scoped, expiring decisions. A blank, stale, expired or conflicting entry always blocks.

## Common rules for every stage

- Each decision names: scope (board, action, image), expiry (UTC), an approver and a different, independent reviewer, and the evidence it relies on.
- Approval records are held by the owner **outside the repository** (private evidence location). Serial numbers, MAC addresses, photos, backups and real captures are never committed.
- A script that accepts a record cannot grant permission. Tools only check that a record is present, unexpired, bound to the right commit, manifest hash and device, and consistent. The decision stays with the owner.
- A decision for one action never covers another action, another board or another build.
- Missing, inconsistent, expired or unreviewed evidence is blocked, with the failed prerequisite named.

## Stages

| Stage | Decision | Scope | Needs | Does not allow |
|---|---|---|---|---|
| S0 | **G0 dossier** | Paper and offline software only | Exact board and transceiver revisions, schematic, unpowered review, SDK and artifact manifests, fixture and observer plan, stop criteria, no-TX guard (`tools/check-no-tx.ps1`) and software results. Owner resolves the earlier OVL-006H-B scope explicitly; nothing is implied by a previous synthetic task | Any power, any port, any flash |
| S1 | **G1 identification only** | The specified disconnected bench devices; the closed action `identify` (esptool `flash_id`, read-only) | S0 complete; one approval entry per board with action `identify`; record actual target, flash size, recovery feasibility. Any mismatch with the manifest invalidates the manifest | Backup, write, erase, eFuse, any image |
| S2a | **G1 backup** | Non-destructive read of the full flash at the **identified** capacity | S1 evidence; approval entry with action `backup` bound to the manifest hash; backup stored outside the repository and never overwritten | Write |
| S2b | **G1 image decision** | One approval per image/target pair: action `write` | Complete artifact set (bootloader, partition table, app) verified; build commit, IDF revision, sdkconfig hash, partition layout and binary hashes recorded; approval bound to commit, manifest hash and the backup hash; item 16 reads GIVEN (owner act only) | Erase, `--erase-all`, eFuse, unknown offsets or roles |
| S2c | **G1 bench session** | The isolated two-node exercise, separate owner approval | Independent test setup, calibrated instrument, stop criteria | Vehicle connection of any kind |
| S3 | **G1 exit review** | Review of evidence | Independent trace distinguishing listener from other participants; no ACK, error or data contribution including reset and power transitions; known standard and extended patterns matched; counters reconciled; digest preserved on reopen; interrupted session with unknown tail; zero unexplained losses. A logic-level trace alone cannot establish bus loading or isolation | Self-certification by software |

G2 to G5 are untouched by this proposal and need their own cases.

## What the offline tools now enforce (SB06)

`tools/flash-bench.ps1` and `tools/hw-preflight.ps1` (policy in `tools/artifact-policy.ps1`) refuse unless the following all hold. These are preconditions; none grants permission.

1. A separate approval entry exists for the exact action: `identify`, `backup` and `write` each need their own.
2. The manifest is schema 2, built from the current repository commit (full 40-hex revision, stale commits blocked), and has exactly the properties and types in `docs/hardware/FIRMWARE_MANIFEST.md`.
3. The artifact set is complete for the board: exactly one bootloader, one partition table, one app. Partial or duplicate sets and unknown roles are blocked.
4. Offsets are known for the chip (bootloader `0x0` on ESP32-S3, `0x1000` on ESP32; partition table `0x8000`), not duplicated, not overlapping, and inside the app partition and the declared flash capacity.
5. The binary `partition-table.bin` is parsed: entry magic, MD5 row, alignment, no overlaps, every entry inside the flash capacity, and its `app` entry equals the manifest's.
6. Flash capacity comes from the manifest board entry (to be filled from the S1 identification evidence), not an assumed 16 MiB. The backup reads exactly that capacity; write needs an existing backup of that size whose hash the approval names.
7. Every path (manifest, artifacts, approval file, backup file) is canonical and has no link (junction, symbolic link or other reparse point) at any component. Artifact paths are relative, contained under the manifest directory, which must be under the repository `build` directory, and match their recorded size and SHA-256. The checks run again, with every file re-read and re-hashed, immediately before a process would start.
8. Board and chip must agree. Both bench boards are ESP32-S3, so the USB serial number in each approval tells them apart. One device approved as both boards is blocked.
9. Approval files must be outside the repository. They are read with a strict JSON parser: exact property sets, exact types, no unknown or duplicate property names, an integer `schema`, `approvals` an array. One malformed record blocks every action. Two records for the same action and board block.
10. The selected record is `APPROVED`, unexpired, has a named approver and a different reviewer, is bound to the commit and (for backup and write) the manifest hash, and has a lifetime of at most 24 hours between `issued_utc` and `expires_utc`.
11. The record names the USB device it applies to. `flash-bench.ps1` compares it with a read-only PnP lookup of `-Port` and blocks another port, another unit, or a device that reports no USB serial number. `backup` and `write` records also name the chip ID and flash size from the identification evidence; the flash size must equal the manifest capacity.

## Approval record shape (schema 1, owner-held, illustrative)

```json
{ "schema": 1,
  "approvals": [
    { "action": "identify", "board": "A", "status": "APPROVED",
      "approver": "<name>", "reviewer": "<different name>",
      "issued_utc": "<UTC time, e.g. 2030-01-01T00:00:00Z>", "expires_utc": "<UTC time, at most 24 h after issued_utc>",
      "commit": "<40-hex>",
      "device": { "usb_vid": "<4 hex>", "usb_pid": "<4 hex>", "usb_serial": "<USB serial number of the unit>" } } ] }
```

Each action has an exact property set; any other property is an error.

| Action | Properties |
|---|---|
| `identify` | `action`, `board`, `status`, `approver`, `reviewer`, `issued_utc`, `expires_utc`, `commit`, `device` |
| `backup` | the `identify` set plus `manifest_sha256`, `chip_id`, `flash_size_bytes` |
| `write` | the `backup` set plus `backup_sha256` (mandatory: 64 hex digits; null, an empty array or a missing property is a schema error) |

Types: `action`, `board` (`A` or `B`), `status` and every other text field are JSON strings. Times are strings in the exact form `YYYY-MM-DDTHH:MM:SSZ` (UTC, no offset, no fractions) and are never converted by a date parser. `flash_size_bytes` is a JSON integer (2, 4, 8, 16, 32 MiB). `chip_id` is the unique chip identifier printed by the identification evidence, written as 6 to 8 colon-separated hex bytes. `identify` binds the USB identity only, because the chip ID is unknown until identification has run. The USB serial number must be a real one: a device whose Windows instance ID is location-derived (contains `&`) is refused.

The tools cannot verify `chip_id` offline; it is the owner's transcription of the evidence and is checked for form only. Real values (serial numbers, chip IDs, hashes of real backups) belong in the owner-held file, never in the repository.

## Open decisions for the owner

- Whether S2a and S2b may share one review sitting while keeping separate records.
- Whether the 24 hour maximum approval lifetime (enforced by the tools) is the right ceiling, and whether a shorter default is wanted.
- Who is the independent reviewer.
- Where the private evidence location is.
- How the manifest producer (see `docs/hardware/FIRMWARE_MANIFEST.md`) is reviewed before its first use.

The manifest producer script referred to in older text as `tools/build-firmware.ps1` is not tracked and is not created by this task. Until the owner approves a producer, `hw-preflight.ps1` fails closed at the missing manifest.
