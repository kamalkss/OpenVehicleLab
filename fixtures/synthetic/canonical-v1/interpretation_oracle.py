#!/usr/bin/env python3
"""
Independent Python 3 standard-library reference oracle for OVL-INTERP-1 and
versioned synthetic decoders (v1 vs v2) over ovl.synthetic.raw.v1.

Uses ONLY Python standard library (struct, hashlib, sys) — never invokes .NET.
"""

from __future__ import annotations

import hashlib
import struct
import sys
from dataclasses import dataclass
from typing import Optional

HEADER_MAGIC = b"OVL-INTERP-1\n"
TERMINAL_MAGIC = b"END-OVL-INTERP-1\n"
DIGEST_PREFIX = "ovl-interp-1:sha256:"

RAW_FORMAT_ID = "ovl.synthetic.raw.v1"
DECODER_ID = "ovl.synthetic.decoder"

# Enum tags matching OVL-CANON-1 / OVL-INTERP-1
TAG_DECODED_RAW = 1
TAG_PASSTHROUGH_SAMPLE = 2
TAG_QUALITY_EVENT_REF = 3
TAG_DECODER_FAILURE = 4

AVAIL_SUPPORTED = 1
AVAIL_UNSUPPORTED = 2
AVAIL_UNKNOWN = 3
AVAIL_NOT_APPLICABLE = 4

VALIDITY_VALID = 1
VALIDITY_MISSING = 2
VALIDITY_INVALID = 3


def lp_utf8(text: str) -> bytes:
    raw = text.encode("utf-8")
    return struct.pack(">I", len(raw)) + raw


def opt_lp_utf8(text: Optional[str]) -> bytes:
    if text is None:
        return b"\x00"
    return b"\x01" + lp_utf8(text)


def opt_fixed_point(mantissa: Optional[int], scale: Optional[int]) -> bytes:
    if mantissa is None or scale is None:
        return b"\x00"
    return b"\x01" + struct.pack(">qb", mantissa, scale)


@dataclass(frozen=True)
class InterpretedEntry:
    entry_tag: int
    append_index: int
    segment_id: int
    ticks: int
    signal_id: Optional[str]
    availability: int
    validity: int
    unit: Optional[str]
    mantissa: Optional[int]
    scale_exponent: Optional[int]
    failure_reason: Optional[str]


def decode_synthetic_raw(
    payload: bytes,
    version: str,
    append_index: int,
    segment_id: int,
    ticks: int,
    format_id: str = RAW_FORMAT_ID,
) -> InterpretedEntry:
    def fail(signal_id: Optional[str], reason: str) -> InterpretedEntry:
        return InterpretedEntry(
            TAG_DECODER_FAILURE, append_index, segment_id, ticks,
            signal_id, AVAIL_UNKNOWN, VALIDITY_INVALID, None, None, None, reason,
        )

    if format_id != RAW_FORMAT_ID:
        return fail(None, "UnsupportedFormatId")
    if len(payload) != 8:
        return fail(None, "InvalidPayloadLength")
    if payload[5:8] != b"\x00\x00\x00":
        return fail(None, "NonZeroReservedBytes")

    tag, raw_value, flags = struct.unpack("<HHB", payload[:5])
    if (flags & ~0x01) != 0:
        return fail(None, "ReservedFlagBitsSet")
    if (flags & 0x01) != 0 and raw_value != 0:
        sig = "synthetic.engine_speed" if tag == 1 else ("synthetic.coolant_temp" if tag == 2 else None)
        return fail(sig, "ContradictoryValidZeroFlag")

    if tag == 1:
        if version == "v1":
            return InterpretedEntry(
                TAG_DECODED_RAW, append_index, segment_id, ticks,
                "synthetic.engine_speed", AVAIL_SUPPORTED, VALIDITY_VALID, "rpm",
                raw_value * 5, -1, None,
            )
        if version == "v2":
            return InterpretedEntry(
                TAG_DECODED_RAW, append_index, segment_id, ticks,
                "synthetic.engine_speed", AVAIL_SUPPORTED, VALIDITY_VALID, "rpm",
                raw_value * 25, -2, None,
            )
        raise ValueError(f"Unknown decoder version: {version}")

    if tag == 2:
        return InterpretedEntry(
            TAG_DECODED_RAW, append_index, segment_id, ticks,
            "synthetic.coolant_temp", AVAIL_SUPPORTED, VALIDITY_VALID, "degC",
            raw_value - 400, -1, None,
        )

    return fail(None, "UnknownSignalTag")


def encode_and_hash_interpretation(
    decoder_version: str,
    definition_version: str,
    evidence_digest: str,
    entries: list[InterpretedEntry],
) -> tuple[bytes, str]:
    buf = bytearray()
    buf.extend(HEADER_MAGIC)
    buf.extend(lp_utf8(DECODER_ID))
    buf.extend(lp_utf8(decoder_version))
    buf.extend(lp_utf8(RAW_FORMAT_ID))
    buf.extend(lp_utf8(definition_version))
    buf.extend(struct.pack(">Q", len(entries)))

    for e in entries:
        buf.extend(struct.pack(">Bqiq", e.entry_tag, e.append_index, e.segment_id, e.ticks))
        buf.extend(opt_lp_utf8(e.signal_id))
        buf.extend(struct.pack(">BB", e.availability, e.validity))
        buf.extend(opt_lp_utf8(e.unit))
        buf.extend(opt_fixed_point(e.mantissa, e.scale_exponent))
        buf.extend(opt_lp_utf8(e.failure_reason))

    buf.extend(TERMINAL_MAGIC)
    buf.extend(lp_utf8(evidence_digest))
    buf.extend(struct.pack(">Q", len(entries)))

    digest = DIGEST_PREFIX + hashlib.sha256(buf).hexdigest()
    return bytes(buf), digest


def verify_self() -> None:
    # Golden vector from CANONICAL.md §5: 01 00 98 0B 00 00 00 00 => tag=1, raw=2968
    raw_rpm = bytes.fromhex("0100980B00000000")
    # Coolant raw=1250 => (1250 - 400) / 10 = 85.0 degC
    raw_coolant = struct.pack("<HHB3s", 2, 1250, 0, b"\x00\x00\x00")
    # Contradictory valid-zero flag on nonzero raw
    raw_bad_zero = struct.pack("<HHB3s", 1, 10, 1, b"\x00\x00\x00")

    e_v1_rpm = decode_synthetic_raw(raw_rpm, "v1", 1, 1, 1000)
    assert (e_v1_rpm.mantissa, e_v1_rpm.scale_exponent, e_v1_rpm.unit) == (14840, -1, "rpm")

    e_v2_rpm = decode_synthetic_raw(raw_rpm, "v2", 1, 1, 1000)
    assert (e_v2_rpm.mantissa, e_v2_rpm.scale_exponent, e_v2_rpm.unit) == (74200, -2, "rpm")

    e_v1_coolant = decode_synthetic_raw(raw_coolant, "v1", 2, 1, 2000)
    assert (e_v1_coolant.mantissa, e_v1_coolant.scale_exponent, e_v1_coolant.unit) == (850, -1, "degC")

    e_bad = decode_synthetic_raw(raw_bad_zero, "v1", 3, 1, 3000)
    assert e_bad.entry_tag == TAG_DECODER_FAILURE and e_bad.failure_reason == "ContradictoryValidZeroFlag"

    sample_evid_digest = "ovl-evid-1:sha256:" + ("a" * 64)
    _, d1 = encode_and_hash_interpretation("1.0.0", "1.0", sample_evid_digest, [e_v1_rpm, e_v1_coolant, e_bad])
    _, d2 = encode_and_hash_interpretation("2.0.0", "2.0", sample_evid_digest, [e_v2_rpm, e_v1_coolant, e_bad])
    assert d1 != d2
    print(f"OK: verified OVL-INTERP-1 Python oracle (v1={d1}, v2={d2}).")


if __name__ == "__main__":
    if "--verify" in sys.argv:
        verify_self()
    else:
        verify_self()
