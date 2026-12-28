# Firmware manifest (schema 2) and its offline producer

`tools/new-firmware-manifest.ps1` makes the manifest from a finished ESP-IDF build. It opens no port, never runs esptool and gives no permission. The manifest consumers are `tools/flash-bench.ps1` and `tools/hw-preflight.ps1` (checks in `tools/artifact-policy.ps1`). A missing manifest makes both fail closed. The owner must review the producer before its first real use (see `docs/hardware/G1_STAGED_APPROVALS_PROPOSAL.md`).

## Location and trust

Place the manifest and every artifact it lists under `build/` of the repository (untracked), with artifact paths relative to the manifest's directory. The tools refuse absolute paths, `..`, links and anything outside `build/`.

## Schema 2

```json
{ "schema": 2,
  "commit": "<full 40-hex git revision the build came from>",
  "idf_version": "<ESP-IDF version string>",
  "sdk": "<SDK or toolchain identifier>",
  "sdkconfig_sha256": "<SHA-256 of the sdkconfig used>",
  "boards": {
    "A": { "chip": "esp32s3", "flash_size_bytes": 16777216, "flash_mode": "dio", "flash_freq": "80m",
           "partitions": [ { "name": "factory", "offset": "0x10000", "size": "0x100000" } ] } },
  "artifacts": [
    { "target": "A", "role": "bootloader",      "offset": "0x0",     "path": "<rel>", "size": 0, "sha256": "<hex>" },
    { "target": "A", "role": "partition-table", "offset": "0x8000",  "path": "<rel>", "size": 0, "sha256": "<hex>" },
    { "target": "A", "role": "app",             "offset": "0x10000", "path": "<rel>", "size": 0, "sha256": "<hex>" } ] }
```

Values above are placeholders. Rules: boards A and B are both `esp32s3`; roles are only `bootloader`, `partition-table`, `app`; each board needs exactly one of each. `flash_size_bytes` must be one of 2, 4, 8, 16, 32 MiB and should be copied from the owner-approved identification evidence for that unit, not assumed.

### Strict reading

The tools read the manifest with `System.Text.Json`, not `ConvertFrom-Json`, and refuse anything that is not exactly this schema:

- Every object has exactly the properties shown above (top level, each board, each partition entry, each artifact entry). Missing, unknown, case-variant and duplicate property names are errors, as are comments and trailing commas.
- Types are exact: `schema` and `size` and `flash_size_bytes` are JSON integers (`2.0` is not), `offset` is a string such as `"0x10000"`, `boards` is an object keyed `A` or `B`, `partitions` and `artifacts` are arrays (an object or a single value where an array belongs is an error), and every string field must really be a string, not a one-element array.
- Artifact `path` is relative and made of plain names (letters, digits, `_`, `.`, `-`; no `..`, no `:`, no device names, no trailing dot). It must stay under the manifest directory, which must be under the repository `build/` directory.
- A link (junction, symbolic link or any other reparse point) at **any** component of the path, from the drive root down to the file, is refused for the manifest and for every artifact. Each file is read once and the hash is taken from the bytes that were read. `flash-bench.ps1` repeats the whole check, including re-reading and re-hashing, immediately before it would start a process.

### Partition table binary

`partition-table.bin` is read and parsed, not just hashed. The tools require the ESP-IDF layout: 32-byte entries starting `0xAA 0x50` (type, subtype, offset and size as little-endian 32-bit values, a 16-byte name, flags), then an MD5 row starting `0xEB 0xEB` whose last 16 bytes are the MD5 of all entry bytes before it, then only `0xFF` padding. The manifest is refused when:

- the length is not a non-zero multiple of 32, exceeds the 4 KiB sector, or an entry has an unknown magic;
- there is no MD5 row, the digest does not match, or anything other than `0xFF` follows the row (a table built with MD5 disabled is therefore refused);
- an entry has size 0, starts below `0x9000`, ends beyond `flash_size_bytes`, is not 4 KiB aligned (app entries: 64 KiB aligned), has an empty or non-printable name, or a name used twice;
- two entries overlap;
- there is not exactly one entry of type app, or its name, offset and size differ from the application entry in the manifest `partitions` list. That entry is named `app` or `factory`, the name in ESP-IDF's standard layout.

Offline checks cannot show that the table is the right one for the unit; they show that it is well formed, consistent with the manifest and with the declared flash capacity.

## Make it with the script

From a clean checkout of the commit that was built:

```powershell
pwsh -NoProfile -File tools/new-firmware-manifest.ps1 -Image reader-listen-only -BuildDir <build folder>
```

| `-Image` | Board | Firmware |
|---|---|---|
| `reader-listen-only` | A | `esp32s3_vehicle_reader`, cannot transmit |
| `reader-active` | A | `esp32s3_vehicle_reader`, transmit build |
| `pretend-car` | B | `esp32s3_pretend_car`. Bench only |

- Without `-BuildDir`, name the files yourself with `-Bootloader`, `-PartitionTable`, `-App`, `-SdkConfig`, `-FlashSizeMiB`, `-FlashMode` and `-FlashFreq`.
- The result is `build/firmware/<image>-<commit>/manifest.json`, with copies of the three files next to it. Existing output is never overwritten.
- Each image gets its own manifest, because schema 2 holds one `sdkconfig` hash. Pass its path to `flash-bench.ps1` and `hw-preflight.ps1` with `-Manifest`; their default path is different.
- It refuses: an unclean checkout, a missing or changed file, a link, a wrong chip, transmit settings that do not fit `-Image`, and an app built from another commit.
- It reads the commit from the version text ESP-IDF puts in the app. **A build made outside a Git checkout says only "1" and is refused.**
- `-SelfTest` checks all of this with invented files.

## The same by hand

Run from a clean checkout of the exact commit, offline, per target. Building is a separate owner-approved activity.

1. Record `git rev-parse HEAD` and confirm `git status` is clean. This is `commit`.
2. Build with the pinned ESP-IDF release (`idf.py build` for the target in an ESP-IDF shell). Record `idf.py --version` as `idf_version` and the toolchain as `sdk`.
3. Hash the `sdkconfig` actually used: `sdkconfig_sha256`.
4. Read the ESP-IDF build outputs: `build/flasher_args.json` (chip, flash mode, frequency, size and the offset-to-file map), `build/bootloader/bootloader.bin`, `build/partition_table/partition-table.bin` and the app binary. Map files to roles and take offsets from `flasher_args.json`.
5. For each file take its byte size and SHA-256. Copy the files into the manifest directory and use relative paths.
6. Take the `app` partition offset and size from the partition table CSV used for the build.
7. Write the manifest. Review it against the checks above, then run `pwsh -NoProfile -File tools/hw-preflight.ps1`, which opens no port and never runs esptool.

Two builds of the same commit, configuration and toolchain should give identical hashes. If they do not, record that rather than hiding it, since a hash binds bytes but says nothing about whether those bytes are the right firmware for the device.
