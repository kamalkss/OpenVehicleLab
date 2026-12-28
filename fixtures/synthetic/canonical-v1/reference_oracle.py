#!/usr/bin/env python3
"""
Independent Python standard-library reference oracle for OVL-CANON-1, SplitMix64,
and ovl.synthetic.raw.v1 golden test vectors.

Uses only Python stdlib (struct, hashlib, json, pathlib, sys).
Does NOT invoke .NET or OpenVehicleLab binaries.
"""

from __future__ import annotations

import hashlib
import json
import pathlib
import struct
import sys

HEADER_MAGIC = b"OVL-CANON-1\n"
TERMINAL_MAGIC = b"END-OVL-CANON-1\n"
DIGEST_PREFIX = "ovl-evid-1:sha256:"

ORIGIN_MAP = {"Synthetic": 1, "Physical": 2, "Unknown": 3}
ACQ_MAP = {"Generator": 1, "LiveAdapter": 2, "FileImport": 3}
VERIF_MAP = {"Unverified": 0, "SyntheticDeclared": 1, "Verified": 2}
RECORD_KIND_MAP = {"SyntheticSample": 1, "RawBytes": 2, "QualityEvent": 3}
AVAIL_MAP = {"Supported": 1, "Unsupported": 2, "Unknown": 3, "NotApplicable": 4}
VALIDITY_MAP = {"Valid": 1, "Missing": 2, "Invalid": 3, "Error": 4, "Timeout": 5}
QUALITY_KIND_MAP = {
    "KnownGap": 1,
    "UnknownGap": 2,
    "ClockReset": 3,
    "DuplicateSequence": 4,
    "QueueOverflow": 5,
}
OUTCOME_MAP = {
    "StoppedNormally": 1,
    "Cancelled": 2,
    "Faulted": 3,
    "Interrupted": 4,
    "Crashed": 5,
}
COMPLETENESS_MAP = {"Complete": 1, "Incomplete": 2}


def splitmix64_sequence(seed: int, count: int) -> list[int]:
    mask = (1 << 64) - 1
    state = seed & mask
    out = []
    for _ in range(count):
        state = (state + 0x9E3779B97F4A7C15) & mask
        z = state
        z = ((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9) & mask
        z = ((z ^ (z >> 27)) * 0x94D049BB133111EB) & mask
        z = (z ^ (z >> 31)) & mask
        out.append(z)
    return out


def encode_synthetic_raw_v1(signal_tag: int, raw_value: int, flags: int = 0) -> bytes:
    return struct.pack("<HHB3s", signal_tag, raw_value, flags, b"\x00\x00\x00")


def _lp_utf8(s: str) -> bytes:
    b = s.encode("utf-8", errors="strict")
    return struct.pack(">I", len(b)) + b


def _opt_lp_utf8(s: str | None) -> bytes:
    if s is None:
        return b"\x00"
    return b"\x01" + _lp_utf8(s)


def _opt_i64(v: int | None) -> bytes:
    if v is None:
        return b"\x00"
    return b"\x01" + struct.pack(">q", v)


def _opt_u64(v: int | None) -> bytes:
    if v is None:
        return b"\x00"
    return b"\x01" + struct.pack(">Q", v)


def _lp_bytes(raw: bytes) -> bytes:
    return struct.pack(">I", len(raw)) + raw


def encode_ovl_canon_1(session: dict) -> tuple[bytes, str]:
    buf = bytearray()
    buf += HEADER_MAGIC
    buf += _lp_utf8(session["schemaVersion"])

    prov = session["provenance"]
    buf += struct.pack(">BBB", ORIGIN_MAP[prov["origin"]], ACQ_MAP[prov["acquisitionMethod"]], VERIF_MAP[prov["verification"]])
    buf += _lp_utf8(prov["sourceId"])
    buf += _lp_utf8(prov["sourceVersion"])
    buf += _opt_lp_utf8(prov.get("generatorId"))
    buf += _opt_lp_utf8(prov.get("generatorVersion"))
    buf += _opt_lp_utf8(prov.get("scenarioId"))
    buf += _opt_lp_utf8(prov.get("scenarioVersion"))
    buf += _opt_lp_utf8(prov.get("scenarioContentHash"))
    buf += _opt_u64(prov.get("seed"))

    segments = sorted(session["clockSegments"], key=lambda s: s["segmentId"])
    buf += struct.pack(">I", len(segments))
    for seg in segments:
        buf += struct.pack(">i", seg["segmentId"])
        buf += _lp_utf8(seg["sourceId"])
        buf += _lp_utf8(seg["clockKind"])
        buf += struct.pack(">q", seg["tickFrequencyHz"])
        buf += _opt_lp_utf8(seg.get("bootId"))
        buf += _opt_i64(seg.get("resolutionTicks"))
        buf += _opt_i64(seg.get("mappingUncertaintyNs"))
        buf += struct.pack(">q", seg["startedAtAppend"])

    records = session["records"]
    buf += struct.pack(">Q", len(records))
    for rec in records:
        buf += struct.pack(">q", rec["appendIndex"])
        buf += struct.pack(">B", RECORD_KIND_MAP[rec["kind"]])
        buf += struct.pack(">i", rec["segmentId"])
        buf += struct.pack(">q", rec["ticks"])
        buf += _opt_lp_utf8(rec.get("channel"))
        buf += _opt_i64(rec.get("sourceSequence"))

        kind = rec["kind"]
        if kind == "SyntheticSample":
            s = rec["sample"]
            buf += _lp_utf8(s["signalId"])
            buf += struct.pack(">BB", AVAIL_MAP[s["availability"]], VALIDITY_MAP[s["validity"]])
            buf += _opt_lp_utf8(s.get("unit"))
            val = s.get("value")
            if val is None:
                buf += b"\x00"
            else:
                buf += b"\x01" + struct.pack(">qb", val["mantissa"], val["scaleExponent"])
        elif kind == "RawBytes":
            r = rec["rawPayload"]
            buf += _lp_utf8(r["formatId"])
            buf += _lp_bytes(bytes.fromhex(r["hex"]))
        elif kind == "QualityEvent":
            q = rec["quality"]
            buf += struct.pack(">B", QUALITY_KIND_MAP[q["kind"]])
            buf += _lp_utf8(q["stage"])
            buf += _opt_i64(q.get("knownCount"))
            buf += _opt_i64(q.get("sequenceStart"))
            buf += _opt_i64(q.get("sequenceEnd"))
        else:
            raise ValueError(f"Unknown record kind: {kind}")

    buf += TERMINAL_MAGIC
    buf += struct.pack(">q", session["terminalAppendIndex"])
    buf += struct.pack(">BB", OUTCOME_MAP[session["operationalOutcome"]], COMPLETENESS_MAP[session["completeness"]])

    reasons = sorted(session["completenessReasons"])
    buf += struct.pack(">I", len(reasons))
    for reason in reasons:
        buf += _lp_utf8(reason)

    raw_bytes = bytes(buf)
    digest = DIGEST_PREFIX + hashlib.sha256(raw_bytes).hexdigest()
    return raw_bytes, digest


def _base_prov(scenario_id: str, seed: int = 42) -> dict:
    return {
        "origin": "Synthetic",
        "acquisitionMethod": "Generator",
        "verification": "SyntheticDeclared",
        "sourceId": "synthetic.oracle",
        "sourceVersion": "1.0.0",
        "generatorId": "ovl-sim",
        "generatorVersion": "1.0.0",
        "scenarioId": scenario_id,
        "scenarioVersion": "1.0",
        "scenarioContentHash": None,
        "seed": seed,
    }


def _seg(seg_id: int, boot_id: str = "boot-1", started_at: int = 0) -> dict:
    return {
        "segmentId": seg_id,
        "sourceId": "synthetic.oracle",
        "clockKind": "virtual-monotonic",
        "tickFrequencyHz": 1000,
        "bootId": boot_id,
        "resolutionTicks": 1,
        "mappingUncertaintyNs": None,
        "startedAtAppend": started_at,
    }


def build_golden_vectors() -> dict:
    raw_golden = encode_synthetic_raw_v1(1, 2968, 0)
    assert raw_golden.hex() == "0100980b00000000"

    cases = [
        (
            "01-empty-complete",
            "Empty valid evidence scope with 1 registered clock segment and Complete terminal state.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("empty-scope"),
                "clockSegments": [_seg(1)],
                "records": [],
                "terminalAppendIndex": 0,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "02-valid-zero",
            "Single Supported/Valid measurement with numeric value 0.0 (mantissa 0, scale -1).",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("valid-zero"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 0,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.engine_speed",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "rpm",
                            "value": {"mantissa": 0, "scaleExponent": -1},
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "03-missing-measurement",
            "Single Supported/Missing measurement with explicit null value tag (0x00).",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("missing-sample"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 1000,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.coolant_temp",
                            "availability": "Supported",
                            "validity": "Missing",
                            "unit": "degC",
                            "value": None,
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "04-raw-8byte-observation",
            "Single 8-byte ovl.synthetic.raw.v1 observation preserving little-endian bytes 0100980b00000000.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("raw-observation"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "RawBytes",
                        "segmentId": 1,
                        "ticks": 500,
                        "channel": "sim.raw0",
                        "sourceSequence": 1,
                        "rawPayload": {
                            "formatId": "ovl.synthetic.raw.v1",
                            "hex": raw_golden.hex(),
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "05-known-quality-gap",
            "Known loss event (3 lost records, seq 2..4) resulting in Incomplete(KnownSourceLoss).",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("known-gap"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "QualityEvent",
                        "segmentId": 1,
                        "ticks": 2000,
                        "channel": "sim.ch0",
                        "sourceSequence": None,
                        "quality": {
                            "kind": "KnownGap",
                            "stage": "source",
                            "knownCount": 3,
                            "sequenceStart": 2,
                            "sequenceEnd": 4,
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Incomplete",
                "completenessReasons": ["KnownSourceLoss"],
            },
        ),
        (
            "06-unknown-quality-gap",
            "Unknown loss event (knownCount null) resulting in Incomplete(UnknownSourceLoss).",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("unknown-gap"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "QualityEvent",
                        "segmentId": 1,
                        "ticks": 4000,
                        "channel": "sim.ch0",
                        "sourceSequence": None,
                        "quality": {
                            "kind": "UnknownGap",
                            "stage": "transport",
                            "knownCount": None,
                            "sequenceStart": None,
                            "sequenceEnd": None,
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Incomplete",
                "completenessReasons": ["UnknownSourceLoss"],
            },
        ),
        (
            "07-multiple-clock-segments",
            "Two clock segments with boot reset and post-reset sequence 0.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("multi-segment"),
                "clockSegments": [_seg(1, "boot-1", 0), _seg(2, "boot-2", 1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 1000,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.engine_speed",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "rpm",
                            "value": {"mantissa": 7500, "scaleExponent": -1},
                        },
                    },
                    {
                        "appendIndex": 2,
                        "kind": "SyntheticSample",
                        "segmentId": 2,
                        "ticks": 0,
                        "channel": "sim.ch0",
                        "sourceSequence": 0,
                        "sample": {
                            "signalId": "synthetic.engine_speed",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "rpm",
                            "value": {"mantissa": 8000, "scaleExponent": -1},
                        },
                    },
                ],
                "terminalAppendIndex": 2,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "08-duplicate-source-sequence",
            "Duplicate source sequence preserved verbatim with explicit DuplicateSequence quality event.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("duplicate-seq"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 0,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.engine_speed",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "rpm",
                            "value": {"mantissa": 7800, "scaleExponent": -1},
                        },
                    },
                    {
                        "appendIndex": 2,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 1000,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.engine_speed",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "rpm",
                            "value": {"mantissa": 7800, "scaleExponent": -1},
                        },
                    },
                    {
                        "appendIndex": 3,
                        "kind": "QualityEvent",
                        "segmentId": 1,
                        "ticks": 1000,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "quality": {
                            "kind": "DuplicateSequence",
                            "stage": "source",
                            "knownCount": 1,
                            "sequenceStart": 1,
                            "sequenceEnd": 1,
                        },
                    },
                ],
                "terminalAppendIndex": 3,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "09-normal-complete-terminal",
            "Normal complete terminal state baseline for comparison against 10-incomplete-terminal.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("terminal-compare"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 0,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.coolant_temp",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "degC",
                            "value": {"mantissa": 200, "scaleExponent": -1},
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "StoppedNormally",
                "completeness": "Complete",
                "completenessReasons": [],
            },
        ),
        (
            "10-incomplete-terminal",
            "Identical record prefix to 09-normal-complete-terminal but Cancelled/Incomplete; must yield different bytes and digest.",
            {
                "schemaVersion": "1.0",
                "provenance": _base_prov("terminal-compare"),
                "clockSegments": [_seg(1)],
                "records": [
                    {
                        "appendIndex": 1,
                        "kind": "SyntheticSample",
                        "segmentId": 1,
                        "ticks": 0,
                        "channel": "sim.ch0",
                        "sourceSequence": 1,
                        "sample": {
                            "signalId": "synthetic.coolant_temp",
                            "availability": "Supported",
                            "validity": "Valid",
                            "unit": "degC",
                            "value": {"mantissa": 200, "scaleExponent": -1},
                        },
                    }
                ],
                "terminalAppendIndex": 1,
                "operationalOutcome": "Cancelled",
                "completeness": "Incomplete",
                "completenessReasons": ["CancelledBeforeEnd"],
            },
        ),
    ]

    vectors = []
    for name, description, session in cases:
        raw, digest = encode_ovl_canon_1(session)
        vectors.append(
            {
                "name": name,
                "description": description,
                "canonicalVersion": "OVL-CANON-1",
                "session": session,
                "expectedCanonicalHex": raw.hex(),
                "expectedDigest": digest,
            }
        )

    return {
        "format": "OVL-CANON-1",
        "origin": "Synthetic",
        "generatedBy": "fixtures/synthetic/canonical-v1/reference_oracle.py (Python stdlib)",
        "splitMix64Vectors": {
            "0": [str(x) for x in splitmix64_sequence(0, 4)],
            "42": [str(x) for x in splitmix64_sequence(42, 4)],
            "18446744073709551615": [str(x) for x in splitmix64_sequence((1 << 64) - 1, 4)],
        },
        "syntheticRawV1Vector": {
            "signalTag": 1,
            "rawValue": 2968,
            "flags": 0,
            "expectedHex": raw_golden.hex(),
        },
        "vectors": vectors,
    }


def main() -> int:
    out_path = pathlib.Path(__file__).with_name("golden_vectors.json")
    data = build_golden_vectors()

    if "--verify" in sys.argv:
        existing = json.loads(out_path.read_text(encoding="utf-8"))
        if existing != data:
            print("ERROR: golden_vectors.json does not match independent Python oracle output.", file=sys.stderr)
            return 1
        print(f"OK: verified {len(data['vectors'])} golden vectors and SplitMix64/RawV1 oracles.")
        return 0

    out_path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"Generated {out_path} with {len(data['vectors'])} golden vectors.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
