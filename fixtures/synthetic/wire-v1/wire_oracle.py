#!/usr/bin/env python3
"""
Independent Python 3 standard-library reference implementation, frame validator,
and golden-vector oracle for OVL-WIRE-1 (COBS + 0x00 + CRC-32C + 32-byte LE header).

Modes:
  --generate                Generate fixtures/synthetic/wire-v1/golden_vectors.json (LF)
  --verify                  Independently verify KAT, COBS, and all 15 golden vectors
  --verify-native <binary>  Pipe all 15 shared golden vectors through the compiled C++
                            ovl_wire_fixture_producer --decode binary and verify exact match
"""

from __future__ import annotations

import json
import pathlib
import struct
import subprocess
import sys
from typing import Any

PROTOCOL_MAJOR = 1
PROTOCOL_MINOR = 0
HEADER_BYTES = 32
CRC_BYTES = 4
MIN_DECODED_FRAME_BYTES = HEADER_BYTES + CRC_BYTES  # 36
MAX_PAYLOAD_BYTES = 512
MAX_DECODED_FRAME_BYTES = HEADER_BYTES + MAX_PAYLOAD_BYTES + CRC_BYTES  # 548
MAX_COBS_ENCODED_BYTES = 551
MAX_WIRE_FRAME_BYTES = 552

MSG_HELLO = 0x01
MSG_SYNTHETIC_OBSERVATION = 0x02
MSG_DEVICE_STATUS = 0x03
MSG_ERROR = 0x04

CRC32C_POLY_REFLECTED = 0x82F63B78
MAX_SIGNED_INT64 = (1 << 63) - 1


def require(cond: bool, msg: str) -> None:
    if not cond:
        raise RuntimeError(msg)


def crc32c(data: bytes) -> int:
    crc = 0xFFFFFFFF
    for b in data:
        crc ^= b
        for _ in range(8):
            if crc & 1:
                crc = (crc >> 1) ^ CRC32C_POLY_REFLECTED
            else:
                crc >>= 1
    return crc ^ 0xFFFFFFFF


def cobs_encode(data: bytes) -> bytes:
    out = bytearray()
    code_index = 0
    out.append(0)
    code = 1
    for b in data:
        if b == 0:
            out[code_index] = code
            code_index = len(out)
            out.append(0)
            code = 1
        else:
            out.append(b)
            code += 1
            if code == 0xFF:
                out[code_index] = code
                code_index = len(out)
                out.append(0)
                code = 1
    out[code_index] = code
    return bytes(out)


def cobs_decode(encoded: bytes) -> bytes:
    if not encoded:
        raise ValueError("Empty COBS frame")
    out = bytearray()
    idx = 0
    n = len(encoded)
    while idx < n:
        code = encoded[idx]
        if code == 0:
            raise ValueError("Unexpected zero byte inside COBS payload")
        idx += 1
        end = idx + code - 1
        if end > n:
            raise ValueError("Truncated COBS block")
        for b in encoded[idx:end]:
            if b == 0:
                raise ValueError("Unexpected zero byte inside COBS data block")
            out.append(b)
        idx = end
        if code < 0xFF and idx < n:
            out.append(0)
    return bytes(out)


def validate_wire_frame(wire: bytes) -> tuple[str, dict[str, Any] | None]:
    """Independent Python reference validator implementing OVL-WIRE-1 framing and header validation steps 1-7."""
    if not wire.endswith(b"\x00"):
        return ("TruncatedFrame", None)
    cobs_body = wire[:-1]
    if len(cobs_body) > MAX_COBS_ENCODED_BYTES:
        return ("FrameTooLarge", None)
    try:
        dec = cobs_decode(cobs_body)
    except ValueError:
        return ("MalformedCobs", None)
    if len(dec) > MAX_DECODED_FRAME_BYTES:
        return ("FrameTooLarge", None)
    if len(dec) < MIN_DECODED_FRAME_BYTES:
        return ("FrameTooShort", None)

    major, minor, msg_type, flags, payload_len, reserved, boot_id, transport_seq, device_ticks = struct.unpack(
        "<BBBBHHQQQ", dec[:HEADER_BYTES]
    )
    if payload_len > MAX_PAYLOAD_BYTES:
        return ("FrameTooLarge", None)
    if len(dec) != HEADER_BYTES + payload_len + CRC_BYTES:
        return ("LengthMismatch", None)

    body_len = HEADER_BYTES + payload_len
    expected_crc = crc32c(dec[:body_len])
    (actual_crc,) = struct.unpack("<I", dec[body_len : body_len + CRC_BYTES])
    if actual_crc != expected_crc:
        return ("CrcMismatch", None)

    if major != PROTOCOL_MAJOR or minor != PROTOCOL_MINOR:
        return ("UnsupportedVersion", None)
    if flags != 0 or reserved != 0 or boot_id == 0 or transport_seq == 0:
        return ("InvalidHeader", None)
    if msg_type not in (MSG_HELLO, MSG_SYNTHETIC_OBSERVATION, MSG_DEVICE_STATUS, MSG_ERROR):
        return ("InvalidMessageType", None)

    payload = dec[HEADER_BYTES:body_len]
    return (
        "Ok",
        {
            "major": major,
            "minor": minor,
            "msg_type": msg_type,
            "boot_id": str(boot_id),
            "transport_seq": str(transport_seq),
            "device_ticks": str(device_ticks),
            "payload_hex": payload.hex(),
        },
    )


def encode_header(
    msg_type: int,
    payload_len: int,
    boot_id: int,
    transport_seq: int,
    device_ticks: int,
    major: int = PROTOCOL_MAJOR,
    minor: int = PROTOCOL_MINOR,
    flags: int = 0,
    reserved: int = 0,
) -> bytes:
    return struct.pack(
        "<BBBBHHQQQ",
        major,
        minor,
        msg_type,
        flags,
        payload_len,
        reserved,
        boot_id,
        transport_seq,
        device_ticks,
    )


def encode_frame(
    msg_type: int,
    payload: bytes,
    boot_id: int,
    transport_seq: int,
    device_ticks: int,
    major: int = PROTOCOL_MAJOR,
    minor: int = PROTOCOL_MINOR,
    flags: int = 0,
    reserved: int = 0,
    declared_len_override: int | None = None,
) -> tuple[bytes, int, bytes]:
    declared_len = len(payload) if declared_len_override is None else declared_len_override
    header = encode_header(
        msg_type,
        declared_len,
        boot_id,
        transport_seq,
        device_ticks,
        major=major,
        minor=minor,
        flags=flags,
        reserved=reserved,
    )
    body = header + payload
    crc = crc32c(body)
    decoded = body + struct.pack("<I", crc)
    wire = cobs_encode(decoded) + b"\x00"
    return decoded, crc, wire


def encode_hello(tick_freq_hz: int, resolution_ticks: int, cap_flags: int = 1, origin_tag: int = 1) -> bytes:
    return struct.pack("<QQHBB", tick_freq_hz, resolution_ticks, cap_flags, origin_tag, 0)


def encode_synthetic_obs(obs_seq: int, channel_id: int, format_tag: int, raw_payload: bytes, obs_flags: int = 0) -> bytes:
    return struct.pack("<QHBB", obs_seq, channel_id, format_tag, obs_flags) + raw_payload


def encode_device_status(emitted: int, dropped: int, watermark: int, device_state: int) -> bytes:
    return struct.pack("<QQIII", emitted, dropped, watermark, device_state, 0)


def encode_error(error_code: int, detail_code: int) -> bytes:
    return struct.pack("<HHI", error_code, detail_code, 0)


def build_golden_vectors() -> dict[str, Any]:
    vectors: list[dict[str, Any]] = []

    # 1. Valid Hello
    hello_payload = encode_hello(tick_freq_hz=1_000_000, resolution_ticks=1, cap_flags=1, origin_tag=1)
    dec, crc, wire = encode_frame(MSG_HELLO, hello_payload, boot_id=0x0102030405060708, transport_seq=1, device_ticks=100)
    vectors.append({
        "name": "valid_hello",
        "expected_status": "Ok",
        "major": 1, "minor": 0, "msg_type": MSG_HELLO, "flags": 0, "reserved": 0,
        "boot_id": "72623859790382856", "transport_seq": "1", "device_ticks": "100",
        "payload_hex": hello_payload.hex(),
        "decoded_hex": dec.hex(),
        "crc32c_hex": f"{crc:08x}",
        "wire_hex": wire.hex(),
    })

    # 2. Valid SyntheticObservation with canonical raw vector 01 00 98 0B 00 00 00 00 (tag=1, raw=2968)
    raw_rpm = bytes.fromhex("0100980b00000000")
    obs_payload = encode_synthetic_obs(obs_seq=1, channel_id=1, format_tag=1, raw_payload=raw_rpm)
    dec, crc, wire = encode_frame(MSG_SYNTHETIC_OBSERVATION, obs_payload, boot_id=0x0102030405060708, transport_seq=2, device_ticks=1_000_100)
    vectors.append({
        "name": "valid_synthetic_obs_rpm",
        "expected_status": "Ok",
        "major": 1, "minor": 0, "msg_type": MSG_SYNTHETIC_OBSERVATION, "flags": 0, "reserved": 0,
        "boot_id": "72623859790382856", "transport_seq": "2", "device_ticks": "1000100",
        "payload_hex": obs_payload.hex(),
        "decoded_hex": dec.hex(),
        "crc32c_hex": f"{crc:08x}",
        "wire_hex": wire.hex(),
    })

    # 3. Valid DeviceStatus (TerminalComplete = 3)
    status_payload = encode_device_status(emitted=10, dropped=0, watermark=4, device_state=3)
    dec, crc, wire = encode_frame(MSG_DEVICE_STATUS, status_payload, boot_id=0x0102030405060708, transport_seq=3, device_ticks=2_000_000)
    vectors.append({
        "name": "valid_device_status_terminal",
        "expected_status": "Ok",
        "major": 1, "minor": 0, "msg_type": MSG_DEVICE_STATUS, "flags": 0, "reserved": 0,
        "boot_id": "72623859790382856", "transport_seq": "3", "device_ticks": "2000000",
        "payload_hex": status_payload.hex(),
        "decoded_hex": dec.hex(),
        "crc32c_hex": f"{crc:08x}",
        "wire_hex": wire.hex(),
    })

    # 4. Valid Error
    err_payload = encode_error(error_code=7, detail_code=42)
    dec, crc, wire = encode_frame(MSG_ERROR, err_payload, boot_id=0x0102030405060708, transport_seq=4, device_ticks=2_000_500)
    vectors.append({
        "name": "valid_error",
        "expected_status": "Ok",
        "major": 1, "minor": 0, "msg_type": MSG_ERROR, "flags": 0, "reserved": 0,
        "boot_id": "72623859790382856", "transport_seq": "4", "device_ticks": "2000500",
        "payload_hex": err_payload.hex(),
        "decoded_hex": dec.hex(),
        "crc32c_hex": f"{crc:08x}",
        "wire_hex": wire.hex(),
    })

    # 5..15 Invalid vectors (verified independently by validate_wire_frame)
    bad_crc_dec = bytearray(dec)
    bad_crc_dec[-1] ^= 0x01
    vectors.append({"name": "invalid_bad_crc", "expected_status": "CrcMismatch", "wire_hex": (cobs_encode(bytes(bad_crc_dec)) + b"\x00").hex()})

    _, _, bad_ver_wire = encode_frame(MSG_ERROR, err_payload, boot_id=1, transport_seq=1, device_ticks=10, major=2)
    vectors.append({"name": "invalid_unsupported_version", "expected_status": "UnsupportedVersion", "wire_hex": bad_ver_wire.hex()})

    _, _, bad_minor_wire = encode_frame(MSG_ERROR, err_payload, boot_id=1, transport_seq=1, device_ticks=10, minor=1)
    vectors.append({"name": "invalid_unsupported_minor_version", "expected_status": "UnsupportedVersion", "wire_hex": bad_minor_wire.hex()})

    _, _, bad_res_wire = encode_frame(MSG_ERROR, err_payload, boot_id=1, transport_seq=1, device_ticks=10, reserved=1)
    vectors.append({"name": "invalid_reserved_field", "expected_status": "InvalidHeader", "wire_hex": bad_res_wire.hex()})

    _, _, zero_seq_wire = encode_frame(MSG_ERROR, err_payload, boot_id=1, transport_seq=0, device_ticks=10)
    vectors.append({"name": "invalid_zero_transport_seq", "expected_status": "InvalidHeader", "wire_hex": zero_seq_wire.hex()})

    _, _, zero_boot_wire = encode_frame(MSG_ERROR, err_payload, boot_id=0, transport_seq=1, device_ticks=10)
    vectors.append({"name": "invalid_zero_boot_id", "expected_status": "InvalidHeader", "wire_hex": zero_boot_wire.hex()})

    _, _, unknown_type_wire = encode_frame(0x7F, err_payload, boot_id=1, transport_seq=1, device_ticks=10)
    vectors.append({"name": "invalid_unknown_message_type", "expected_status": "InvalidMessageType", "wire_hex": unknown_type_wire.hex()})

    _, _, len_mismatch_wire = encode_frame(MSG_ERROR, err_payload, boot_id=1, transport_seq=1, device_ticks=10, declared_len_override=4)
    vectors.append({"name": "invalid_length_mismatch", "expected_status": "LengthMismatch", "wire_hex": len_mismatch_wire.hex()})

    vectors.append({"name": "invalid_malformed_cobs", "expected_status": "MalformedCobs", "wire_hex": bytes([0x05, 0x11, 0x22, 0x00]).hex()})
    vectors.append({"name": "invalid_truncated_frame", "expected_status": "FrameTooShort", "wire_hex": (cobs_encode(b"\x01" * 10) + b"\x00").hex()})
    vectors.append({"name": "invalid_oversized_frame", "expected_status": "FrameTooLarge", "wire_hex": (b"\x42" * (MAX_COBS_ENCODED_BYTES + 1) + b"\x00").hex()})

    # Independently validate EVERY vector with validate_wire_frame
    for v in vectors:
        status, parsed = validate_wire_frame(bytes.fromhex(v["wire_hex"]))
        require(status == v["expected_status"], f"Oracle self-check failed for {v['name']}: got {status}, expected {v['expected_status']}")
        if status == "Ok":
            require(parsed is not None, f"Missing parsed fields for {v['name']}")
            for key in ("major", "minor", "msg_type", "boot_id", "transport_seq", "device_ticks", "payload_hex"):
                require(parsed[key] == v[key], f"Field mismatch for {v['name']}.{key}")

    return {
        "protocol": "OVL-WIRE-1",
        "version": "1.0",
        "crc32c_kat_123456789": f"{crc32c(b'123456789'):08x}",
        "vectors": vectors,
    }


def verify_native_binary(binary_path: str, corpus: dict[str, Any]) -> None:
    exe = pathlib.Path(binary_path)
    require(exe.is_file(), f"Native binary not found: {exe}")

    for v in corpus["vectors"]:
        wire = bytes.fromhex(v["wire_hex"])
        proc = subprocess.run(
            [str(exe), "--decode"],
            input=wire,
            capture_output=True,
            timeout=10,
            check=False,
        )
        require(proc.returncode == 0, f"Native --decode failed on {v['name']} (rc={proc.returncode}): {proc.stderr.decode('utf-8', 'replace')}")
        lines = [ln.strip() for ln in proc.stdout.decode("utf-8").splitlines() if ln.strip()]
        require(len(lines) == 1, f"Expected 1 output line for {v['name']}, got {lines}")
        line = lines[0]
        if v["expected_status"] == "Ok":
            expected_line = f"OK {v['msg_type']} {v['boot_id']} {v['transport_seq']} {v['device_ticks']} {v['payload_hex']}"
            require(line == expected_line, f"Native decode mismatch for {v['name']}:\n  actual:   {line}\n  expected: {expected_line}")
        else:
            expected_line = f"ERR {v['expected_status']}"
            require(line == expected_line, f"Native error mismatch for {v['name']}:\n  actual:   {line}\n  expected: {expected_line}")

    print(f"OK: native C++ binary verified against all {len(corpus['vectors'])} shared golden vectors.")


def main() -> None:
    require(crc32c(b"123456789") == 0xE3069283, "CRC-32C KAT failed!")
    require(crc32c(b"") == 0x00000000, "CRC-32C empty input failed!")

    for sample in [b"", b"\x00", b"\x00\x00", b"\x11\x22\x00\x33", bytes(range(1, 255)), b"\xAA" * MAX_DECODED_FRAME_BYTES]:
        enc = cobs_encode(sample)
        require(0 not in enc, "COBS output contained zero byte")
        require(cobs_decode(enc) == sample, "COBS round-trip mismatch")

    fixture_path = pathlib.Path(__file__).with_name("golden_vectors.json")
    expected = build_golden_vectors()

    if "--generate" in sys.argv:
        with fixture_path.open("w", encoding="utf-8", newline="\n") as f:
            json.dump(expected, f, indent=2)
            f.write("\n")
        print(f"Generated {len(expected['vectors'])} golden vectors at {fixture_path}.")
        return

    actual = json.loads(fixture_path.read_text(encoding="utf-8"))
    require(actual == expected, "golden_vectors.json does not match independent Python oracle!")

    if "--verify-native" in sys.argv:
        idx = sys.argv.index("--verify-native")
        require(idx + 1 < len(sys.argv), "Missing binary path after --verify-native")
        verify_native_binary(sys.argv[idx + 1], actual)
        return

    print(f"OK: verified CRC-32C KAT (0xE3069283), COBS boundaries, and {len(expected['vectors'])} OVL-WIRE-1 golden vectors.")


if __name__ == "__main__":
    main()
