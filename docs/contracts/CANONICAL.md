# Canonical Serialization, Replay & Digest Contract — Accepted for Product v0.1

- **Status:** Accepted by owner for Product v0.1 offline scope (2026-12-08)
- **Related:** [ADR 0002](../adr/0002-offline-engine.md) · [Evidence Contract](EVIDENCE.md)

This document specifies the exact byte-level `OVL-CANON-1` format, `SplitMix64` deterministic PRNG, `ovl.synthetic.raw.v1` binary payload, digest separation, and independent golden-oracle verification rules for `OVL-003` and `OVL-005`.

---

## 1. Three distinct hashes

Never conflate these three hashes or hash raw SQLite file bytes as a substitute for semantic replay:

1. **Evidence digest (`ovl-evid-1:sha256:<lowercase-64-hex>`):** SHA-256 over `OVL-CANON-1` canonical original evidence plus semantic header/clock/terminal metadata. Correcting a decoder **must not** change the evidence digest.
2. **Interpretation digest (`ovl-interp-1:sha256:<lowercase-64-hex>`):** *(OVL-005)* SHA-256 over canonical derived samples plus decoder identity, decoder version, and definition version/hash.
3. **Artifact checksum (`sha256:<lowercase-64-hex>`):** SHA-256 of the actual bytes of an exported file or release package.

### Explicit security non-claims
SHA-256 detects accidental corruption and enables reproducible comparison against a **trusted expected digest**. It does **not** establish physical vehicle authenticity, sensor accuracy, tamper resistance against an adversary who can replace both data and digest, or legal chain of custody.

---

## 2. Canonical primitive encodings (`OVL-CANON-1`)

All canonical header, structural, and numeric fields use **big-endian** two's-complement integers and **strict UTF-8 without BOM** (invalid Unicode sequences are rejected, not replaced; no implicit Unicode normalization). Raw observation payloads (`RAW_BYTES`) retain their exact original byte order (e.g., little-endian for `ovl.synthetic.raw.v1`).

| Primitive | Encoding |
|---|---|
| `u8` / `i8` | 1 byte unsigned / signed two's-complement |
| `i32` / `u32` | 4 bytes big-endian signed / unsigned |
| `i64` / `u64` | 8 bytes big-endian signed / unsigned |
| `lp_utf8` | `[u32 byte_length][strict UTF-8 bytes]` (no BOM) |
| `lp_bytes` | `[u32 byte_length][raw bytes]` |
| `opt<T>` | `0x00` = absent (`null`); `0x01` followed by `<T>` = present (unknown tag rejected; `null` ≠ empty `0x01 00000000`) |
| `fixed_point` | `mantissa` (`i64` BE) followed by `scale_exponent` (`i8`, range `-18..18`; semantic value = `mantissa × 10^scale_exponent`, precision preserved verbatim) |

### Explicit enum numeric tags (`u8`)
- `EvidenceOrigin`: `1 = Synthetic`, `2 = Physical`, `3 = Unknown`
- `AcquisitionMethod`: `1 = Generator`, `2 = LiveAdapter`, `3 = FileImport`
- `ProvenanceVerification`: `0 = Unverified`, `1 = SyntheticDeclared`, `2 = Verified`
- `RecordKind`: `1 = SyntheticSample`, `2 = RawBytes`, `3 = QualityEvent`
- `CapabilityAvailability`: `1 = Supported`, `2 = Unsupported`, `3 = Unknown`, `4 = NotApplicable`
- `SampleValidity`: `1 = Valid`, `2 = Missing`, `3 = Invalid`, `4 = Error`, `5 = Timeout`
- `QualityKind`: `1 = KnownGap`, `2 = UnknownGap`, `3 = ClockReset`, `4 = DuplicateSequence`, `5 = QueueOverflow`
- `OperationalOutcome`: `1 = StoppedNormally`, `2 = Cancelled`, `3 = Faulted`, `4 = Interrupted`, `5 = Crashed`
- `CompletenessStatus`: `1 = Complete`, `2 = Incomplete`

---

## 3. Field-by-field `OVL-CANON-1` layout

1. **Stream header (fixed order):**
   - Magic bytes (12 bytes ASCII): `OVL-CANON-1\n` (`4F 56 4C 2D 43 41 4E 4F 4E 2D 31 0A`)
   - `schema_version`: `lp_utf8` (e.g., `"1.0"`)
   - `evidence_origin`: `u8` (`EvidenceOrigin`)
   - `acquisition_method`: `u8` (`AcquisitionMethod`)
   - `provenance_verification`: `u8` (`ProvenanceVerification`)
   - `source_id`: `lp_utf8`
   - `source_version`: `lp_utf8`
   - `generator_id`: `opt<lp_utf8>`
   - `generator_version`: `opt<lp_utf8>`
   - `scenario_id`: `opt<lp_utf8>`
   - `scenario_version`: `opt<lp_utf8>`
   - `scenario_content_hash`: `opt<lp_utf8>`
   - `seed`: `opt<u64>`
2. **Clock segments section (ordered strictly by ascending `segment_id`):**
   - `segment_count`: `u32`
   - For each segment: `segment_id` (`i32`), `source_id` (`lp_utf8`), `clock_kind` (`lp_utf8`), `tick_frequency_hz` (`i64`, `> 0`), `boot_id` (`opt<lp_utf8>`), `resolution_ticks` (`opt<i64>`), `mapping_uncertainty_ns` (`opt<i64>`), `started_at_append` (`i64`, `>= 0`).
3. **Records section (ordered strictly by ascending `append_index` `1..N`):**
   - `record_count`: `u64`
   - For each record:
     - `append_index` (`i64`), `record_kind` (`u8`), `segment_id` (`i32`), `ticks` (`i64`), `channel` (`opt<lp_utf8>`), `source_seq` (`opt<i64>`)
     - If `SyntheticSample (1)`: `signal_id` (`lp_utf8`), `availability` (`u8`), `validity` (`u8`), `unit` (`opt<lp_utf8>`), `value` (`opt<fixed_point>`).
     - If `RawBytes (2)`: `format_id` (`lp_utf8`), `payload` (`lp_bytes`).
     - If `QualityEvent (3)`: `quality_kind` (`u8`), `stage` (`lp_utf8`), `known_count` (`opt<i64>`), `sequence_start` (`opt<i64>`), `sequence_end` (`opt<i64>`).
4. **Terminal scope marker (mandatory):**
   - Terminal magic bytes (16 bytes ASCII): `END-OVL-CANON-1\n` (`45 4E 44 2D 4F 56 4C 2D 43 41 4E 4F 4E 2D 31 0A`)
   - `terminal_append_index`: `i64` (must equal `record_count`)
   - `operational_outcome`: `u8` (`OperationalOutcome`)
   - `completeness`: `u8` (`CompletenessStatus`)
   - `reason_count`: `u32`
   - `completeness_reasons`: `reason_count` × `lp_utf8`, sorted in ordinal ascending order (`StringComparer.Ordinal`).

### Included vs. excluded fields
- **Included:** All semantic header, provenance, clock segment, append-ordered record, quality, and terminal completeness fields above.
- **Explicitly excluded (incidental runtime metadata):** Opaque runtime `SessionId`, `created_utc` / host wall-clock timestamps, local filesystem paths, UI playback speed, process IDs, and physical SQLite database layout.

---

## 4. Deterministic PRNG (`splitmix64-v1`)

```text
state = state + 0x9E3779B97F4A7C15
z = state
z = (z XOR (z >> 30)) * 0xBF58476D1CE4E5B9
z = (z XOR (z >> 27)) * 0x94D049BB133111EB
result = z XOR (z >> 31)
```

All additions and multiplications use explicit unsigned 64-bit (`unchecked`) wraparound semantics. Initial state equals the `u64` seed. Bounded values use rejection sampling over `u64` (no floating-point modulo bias or `System.Random`).

---

## 5. Minimal synthetic raw binary format (`ovl.synthetic.raw.v1`)

Fixed **8-byte little-endian** synthetic payload (internal synthetic format, **not** an OBD-II PID or OEM protocol):

| Offset | Width | Field | Allowed values |
|---|---:|---|---|
| `0` | 2 bytes | `signal_tag` (`u16` LE) | `1` = synthetic engine-speed, `2` = synthetic coolant |
| `2` | 2 bytes | `raw_value` (`u16` LE) | `0..65535` |
| `4` | 1 byte | `flags` (`u8`) | Bit `0` = valid-zero marker; bits `1..7` reserved (`0`) |
| `5` | 3 bytes | `reserved` | Must be `0x00 0x00 0x00` |

Golden vector: `01 00 98 0B 00 00 00 00` → `signal_tag = 1`, `raw_value = 2968`, `flags = 0`, `reserved = 00 00 00`.

---

## 6. Canonical interpretation format (`OVL-INTERP-1`)

Reuses the exact `OVL-CANON-1` primitive encodings (big-endian integers, strict UTF-8 without BOM, `lp_utf8`, `opt<T>`, `fixed_point`).

1. **Stream header (fixed order):**
   - Magic bytes (13 bytes ASCII): `OVL-INTERP-1\n`
   - `decoder_id`: `lp_utf8` (e.g., `"ovl.synthetic.decoder"`)
   - `decoder_version`: `lp_utf8` (e.g., `"1.0.0"` or `"2.0.0"`)
   - `definition_id`: `lp_utf8` (e.g., `"ovl.synthetic.raw.v1"`)
   - `definition_version`: `lp_utf8` (e.g., `"1.0"` or `"2.0"`)
   - `source_record_count`: `u64`
2. **Interpreted entries (strictly ascending `append_index` `1..source_record_count`):**
   - `entry_tag`: `u8` (`1 = DecodedRaw`, `2 = PassthroughSample`, `3 = QualityEventRef`, `4 = DecoderFailure`)
   - `append_index` (`i64`), `segment_id` (`i32`), `ticks` (`i64`)
   - `signal_id` (`opt<lp_utf8>`), `availability` (`u8`), `validity` (`u8`), `unit` (`opt<lp_utf8>`), `value` (`opt<fixed_point>`), `failure_reason` (`opt<lp_utf8>`)
3. **Terminal trailer (mandatory, enabling single-pass streaming with `OVL-CANON-1`):**
   - Terminal magic bytes (17 bytes ASCII): `END-OVL-INTERP-1\n`
   - `evidence_digest`: `lp_utf8` (validated `ovl-evid-1:sha256:<lowercase-64-hex>`)
   - `entry_count`: `u64` (must equal `source_record_count`)

Interpretation digest prefix: `ovl-interp-1:sha256:<lowercase-64-hex>`.

### Reviewed synthetic decoders (`v1` vs `v2`)
Internal synthetic rules over `ovl.synthetic.raw.v1` (not OBD-II PIDs or OEM protocols):
- `v1` (`1.0.0`): tag `1` (`synthetic.engine_speed`) = `raw_value / 2` exact (`(raw_value * 5) × 10^-1`, `"rpm"`); tag `2` (`synthetic.coolant_temp`) = `(raw_value - 400) / 10` exact (`(raw_value - 400) × 10^-1`, `"degC"`).
- `v2` (`2.0.0`): tag `1` (`synthetic.engine_speed`) = `raw_value / 4` exact (`(raw_value * 25) × 10^-2`, `"rpm"`); tag `2` (`synthetic.coolant_temp`) = `(raw_value - 400) / 10` exact (`(raw_value - 400) × 10^-1`, `"degC"`).
- Valid-zero rule: if `FlagValidZero (0x01)` is set and `raw_value != 0`, the decoder emits `DecoderFailure (ContradictoryValidZeroFlag)` without mutating original bytes.

---

## 7. Independent verification

Golden test vectors (`fixtures/synthetic/canonical-v1/`) are verified by standalone Python 3 standard-library reference implementations (`reference_oracle.py` for `OVL-CANON-1` / `SplitMix64` / `ovl.synthetic.raw.v1`, and `interpretation_oracle.py` for `OVL-INTERP-1` / `v1` vs `v2`) without invoking `.NET`.
