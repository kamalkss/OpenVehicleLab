#!/usr/bin/env python3
"""
Independent Python 3 stdlib oracle for OVL-WIRE-1 v1.1 (Passive CAN + ClockHeartbeat).

Modes:
  --verify                  Verify v1.1 encoders, decoders, and negative vectors in Python
  --verify-native <binary>  Cross-verify against compiled ovl_wire_fixture_producer
                            (--decode for Python vectors and --produce-can for C++ -> Python)
"""

from __future__ import annotations

import struct
import subprocess
import sys

PROTOCOL_MAJOR = 1
PROTOCOL_MINOR_V10 = 0
PROTOCOL_MINOR_V11 = 1
HEADER_BYTES = 32
CRC_BYTES = 4
MAX_PAYLOAD_BYTES = 512
MAX_COBS_ENCODED_BYTES = 551

MSG_HELLO = 0x01
MSG_SYNTHETIC_OBSERVATION = 0x02
MSG_DEVICE_STATUS = 0x03
MSG_ERROR = 0x04
MSG_CAN_FRAME_OBSERVATION = 0x05
MSG_CLOCK_HEARTBEAT = 0x06

ORIGIN_SYNTHETIC = 1
ORIGIN_PHYSICAL = 2
CAP_SYNTHETIC = 0x0001
CAP_PASSIVE_CAN = 0x0002

CAN_FLAG_EXT = 0x01
CAN_FLAG_RTR = 0x02
CAN_FLAG_ERR = 0x04


def require(cond: bool, msg: str) -> None:
    if not cond:
        raise RuntimeError(msg)


def crc32c(data: bytes) -> int:
    crc = 0xFFFFFFFF
    for b in data:
        crc ^= b
        for _ in range(8):
            crc = (crc >> 1) ^ 0x82F63B78 if (crc & 1) else (crc >> 1)
    return crc ^ 0xFFFFFFFF


def cobs_encode(data: bytes) -> bytes:
    out = bytearray([0])
    code_idx = 0
    code = 1
    for b in data:
        if b == 0:
            out[code_idx] = code
            code_idx = len(out)
            out.append(0)
            code = 1
        else:
            out.append(b)
            code += 1
            if code == 0xFF:
                out[code_idx] = code
                code_idx = len(out)
                out.append(0)
                code = 1
    out[code_idx] = code
    return bytes(out)


def cobs_decode(encoded: bytes) -> bytes:
    if not encoded:
        raise ValueError("Empty COBS")
    out = bytearray()
    idx = 0
    n = len(encoded)
    while idx < n:
        code = encoded[idx]
        if code == 0:
            raise ValueError("Zero code")
        idx += 1
        end = idx + code - 1
        if end > n:
            raise ValueError("Truncated COBS")
        for b in encoded[idx:end]:
            if b == 0:
                raise ValueError("Zero inside block")
            out.append(b)
        idx = end
        if code < 0xFF and idx < n:
            out.append(0)
    return bytes(out)


def encode_frame(msg_type: int, payload: bytes, boot_id: int, seq: int, ticks: int, minor: int = PROTOCOL_MINOR_V11) -> bytes:
    header = struct.pack("<BBBBHHQQQ", PROTOCOL_MAJOR, minor, msg_type, 0, len(payload), 0, boot_id, seq, ticks)
    body = header + payload
    crc = struct.pack("<I", crc32c(body))
    return cobs_encode(body + crc) + b"\x00"


def encode_hello(freq: int, res: int, cap: int, origin: int) -> bytes:
    return struct.pack("<QQHBB", freq, res, cap, origin, 0)


def encode_can(obs_seq: int, bus_id: int, can_id: int, can_flags: int, dlc: int, data: bytes) -> bytes:
    return struct.pack("<QHIBB", obs_seq, bus_id, can_id, can_flags, dlc) + data


def encode_heartbeat(emitted: int, dropped_ring: int, rx_missed: int, rx_overrun: int, bus_err: int, q_hwm: int) -> bytes:
    return struct.pack("<QQIIII", emitted, dropped_ring, rx_missed, rx_overrun, bus_err, q_hwm)


def encode_status(emitted: int, dropped: int, q_hwm: int, state: int) -> bytes:
    return struct.pack("<QQIII", emitted, dropped, q_hwm, state, 0)


def decode_and_validate_frame(wire_without_delim: bytes) -> tuple[str, dict | None]:
    if len(wire_without_delim) > MAX_COBS_ENCODED_BYTES:
        return ("FrameTooLarge", None)
    try:
        dec = cobs_decode(wire_without_delim)
    except ValueError:
        return ("MalformedCobs", None)
    if len(dec) < HEADER_BYTES + CRC_BYTES:
        return ("FrameTooShort", None)
    major, minor, msg_type, flags, payload_len, reserved, boot_id, seq, ticks = struct.unpack("<BBBBHHQQQ", dec[:HEADER_BYTES])
    if payload_len > MAX_PAYLOAD_BYTES:
        return ("FrameTooLarge", None)
    if len(dec) != HEADER_BYTES + payload_len + CRC_BYTES:
        return ("LengthMismatch", None)
    body_len = HEADER_BYTES + payload_len
    actual_crc, = struct.unpack("<I", dec[body_len : body_len + CRC_BYTES])
    if actual_crc != crc32c(dec[:body_len]):
        return ("CrcMismatch", None)
    if major != PROTOCOL_MAJOR or minor not in (PROTOCOL_MINOR_V10, PROTOCOL_MINOR_V11):
        return ("UnsupportedVersion", None)
    if flags != 0 or reserved != 0 or boot_id == 0 or seq == 0:
        return ("InvalidHeader", None)
    if minor == PROTOCOL_MINOR_V10 and not (MSG_HELLO <= msg_type <= MSG_ERROR):
        return ("InvalidMessageType", None)
    if minor == PROTOCOL_MINOR_V11 and not (MSG_HELLO <= msg_type <= MSG_CLOCK_HEARTBEAT):
        return ("InvalidMessageType", None)
    payload = dec[HEADER_BYTES:body_len]

    if msg_type == MSG_HELLO:
        if len(payload) != 20:
            return ("InvalidPayload", None)
        freq, res, cap, origin, h_res = struct.unpack("<QQHBB", payload)
        if freq == 0 or freq >= (1 << 63) or res >= (1 << 63) or h_res != 0:
            return ("InvalidPayload", None)
        if minor == PROTOCOL_MINOR_V10 and ((cap & ~CAP_SYNTHETIC) != 0 or origin != ORIGIN_SYNTHETIC):
            return ("InvalidPayload", None)
        if minor == PROTOCOL_MINOR_V11 and ((cap & ~(CAP_SYNTHETIC | CAP_PASSIVE_CAN)) != 0 or origin not in (ORIGIN_SYNTHETIC, ORIGIN_PHYSICAL)):
            return ("InvalidPayload", None)
    elif msg_type == MSG_CAN_FRAME_OBSERVATION:
        if len(payload) < 16 or len(payload) > 24:
            return ("InvalidPayload", None)
        obs_seq, bus_id, can_id, can_flags, dlc = struct.unpack("<QHIBB", payload[:16])
        if obs_seq == 0 or obs_seq >= (1 << 63) or bus_id == 0:
            return ("InvalidPayload", None)
        if (can_flags & ~(CAN_FLAG_EXT | CAN_FLAG_RTR | CAN_FLAG_ERR)) != 0:
            return ("InvalidPayload", None)
        if (can_flags & CAN_FLAG_RTR) and (can_flags & CAN_FLAG_ERR):
            return ("InvalidPayload", None)
        max_id = 0x1FFFFFFF if (can_flags & CAN_FLAG_EXT) else 0x7FF
        expected_len = 0 if (can_flags & CAN_FLAG_RTR) else dlc
        if can_id > max_id or dlc > 8 or (len(payload) - 16) != expected_len:
            return ("InvalidPayload", None)
    elif msg_type == MSG_CLOCK_HEARTBEAT:
        if len(payload) != 32:
            return ("InvalidPayload", None)

    return ("Ok", {"minor": minor, "msg_type": msg_type, "boot_id": str(boot_id), "seq": str(seq), "ticks": str(ticks), "payload_hex": payload.hex()})


def build_vectors() -> list[tuple[str, bytes, str]]:
    boot = 0x1122334455667788
    return [
        ("v11_hello_physical", encode_frame(MSG_HELLO, encode_hello(1_000_000, 1, CAP_PASSIVE_CAN, ORIGIN_PHYSICAL), boot, 1, 100), "Ok"),
        ("v11_can_std_8b", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(1, 1, 0x7DF, 0, 8, bytes.fromhex("02010C0000000000")), boot, 2, 2500), "Ok"),
        ("v11_can_ext_4b", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(2, 1, 0x18DAF110, CAN_FLAG_EXT, 4, bytes.fromhex("03410C1A")), boot, 3, 5000), "Ok"),
        ("v11_can_rtr_zero_bytes", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(3, 1, 0x123, CAN_FLAG_RTR, 4, b""), boot, 4, 6000), "Ok"),
        ("v11_heartbeat", encode_frame(MSG_CLOCK_HEARTBEAT, encode_heartbeat(3, 1, 2, 0, 4, 32), boot, 5, 1_000_100), "Ok"),
        ("v11_terminal", encode_frame(MSG_DEVICE_STATUS, encode_status(3, 0, 32, 3), boot, 6, 1_000_500), "Ok"),
        ("neg_v10_rejects_can", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(1, 1, 0x100, 0, 2, b"\xAA\xBB"), boot, 1, 10, minor=PROTOCOL_MINOR_V10), "InvalidMessageType"),
        ("neg_std_id_overflow", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(1, 1, 0x800, 0, 1, b"\x01"), boot, 1, 10), "InvalidPayload"),
        ("neg_dlc_overflow", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(1, 1, 0x100, 0, 9, b"\x00" * 9), boot, 1, 10), "InvalidPayload"),
        ("neg_bad_can_flags", encode_frame(MSG_CAN_FRAME_OBSERVATION, encode_can(1, 1, 0x100, 0x80, 1, b"\x01"), boot, 1, 10), "InvalidPayload"),
    ]


def verify(native_bin: str | None) -> int:
    vectors = build_vectors()
    for name, wire, expected in vectors:
        status, _ = decode_and_validate_frame(wire[:-1])
        require(status == expected, f"{name}: Python expected {expected}, got {status}")

    if native_bin is not None:
        stream = b"".join(w for _, w, _ in vectors)
        proc = subprocess.run([native_bin, "--decode-v11"], input=stream, capture_output=True, check=True)
        lines = [line for line in proc.stdout.decode("ascii").splitlines() if line.strip()]
        require(len(lines) == len(vectors), f"Expected {len(vectors)} native decode lines, got {len(lines)}")
        for (name, _, expected), line in zip(vectors, lines):
            parts = line.split(" ")
            if expected == "Ok":
                require(parts[0] == "OK", f"{name}: native returned {line}")
            else:
                require(parts[0] == "ERR" and parts[1] == expected, f"{name}: native expected ERR {expected}, got {line}")

        can_proc = subprocess.run([native_bin, "--produce-can"], capture_output=True, check=True)
        raw_frames = [chunk for chunk in can_proc.stdout.split(b"\x00") if chunk]
        require(len(raw_frames) == 5, f"Expected 5 frames from --produce-can, got {len(raw_frames)}")
        expected_types = [MSG_HELLO, MSG_CAN_FRAME_OBSERVATION, MSG_CAN_FRAME_OBSERVATION, MSG_CLOCK_HEARTBEAT, MSG_DEVICE_STATUS]
        for idx, (chunk, exp_type) in enumerate(zip(raw_frames, expected_types)):
            st, info = decode_and_validate_frame(chunk)
            require(st == "Ok" and info is not None and info["msg_type"] == exp_type, f"--produce-can frame {idx}: st={st} info={info}")

    print(f"OK: verified {len(vectors)} OVL-WIRE-1 v1.1 vectors" + (" + native C++ --decode & --produce-can parity." if native_bin else "."))
    return 0


def main(argv: list[str]) -> int:
    if len(argv) >= 2 and argv[1] == "--verify":
        native = None
        if len(argv) >= 4 and argv[2] == "--verify-native":
            native = argv[3]
        return verify(native)
    print("Usage: wire_v11_oracle.py --verify [--verify-native <ovl_wire_fixture_producer>]")
    return 2


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
