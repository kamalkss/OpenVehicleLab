#!/usr/bin/env python3
"""Independent SplitMix64 reference for the ESP32-S3 seed-1 capture fixture."""

from __future__ import annotations

import json
import pathlib
import sys

import wire_oracle as wire

MASK64 = (1 << 64) - 1
FIXTURE = pathlib.Path(__file__).with_name("esp32s3_capture_seed1.json")


def splitmix64(state: int) -> tuple[int, int]:
    state = (state + 0x9E3779B97F4A7C15) & MASK64
    value = state
    value = ((value ^ (value >> 30)) * 0xBF58476D1CE4E5B9) & MASK64
    value = ((value ^ (value >> 27)) * 0x94D049BB133111EB) & MASK64
    return state, value ^ (value >> 31)


def raw_v1(tag: int, value: int) -> bytes:
    return tag.to_bytes(2, "little") + value.to_bytes(2, "little") + b"\0" * 4


def verify() -> None:
    fixture = json.loads(FIXTURE.read_text(encoding="utf-8"))
    assert fixture["schema"] == "ovl.synthetic.capture.oracle.v1"
    assert fixture["generator"] == "SplitMix64"
    state = fixture["seed"]
    observations = fixture["observations"]
    assert len(observations) == 2

    expected = []
    for index in range(2):
        state, draw = splitmix64(state)
        channel = index % 2 + 1
        raw_value = 2800 + draw % 400 if channel == 1 else 1100 + draw % 200
        raw = raw_v1(channel, raw_value)
        if channel == 1:
            interpreted = ("synthetic.engine_speed", "rpm", raw_value * 5)
        else:
            interpreted = ("synthetic.coolant_temp", "degC", raw_value - 400)
        expected.append((index + 1, channel, raw.hex(), *interpreted))

    for index, (record, calculated) in enumerate(zip(observations, expected, strict=True)):
        sequence, channel, raw_hex, signal_id, unit, mantissa = calculated
        assert record["sequence"] == sequence, f"observation {index + 1}: sequence mismatch"
        assert record["channel_id"] == channel, f"observation {index + 1}: channel mismatch"
        assert record["raw_hex"] == raw_hex, f"observation {index + 1}: raw payload mismatch"
        assert record["signal_id"] == signal_id, f"observation {index + 1}: signal mismatch"
        assert record["unit"] == unit, f"observation {index + 1}: unit mismatch"
        assert record["mantissa"] == mantissa, f"observation {index + 1}: value mismatch"
        assert record["scale_exponent"] == -1, f"observation {index + 1}: scale mismatch"

    clock = fixture["clock"]
    boot_id = int(clock["boot_id_hex"], 16)
    clock_ticks = [100, *clock["observation_ticks"], clock["terminal_tick"]]
    frames = [
        wire.encode_frame(
            wire.MSG_HELLO,
            wire.encode_hello(clock["tick_frequency_hz"], clock["resolution_ticks"], 1, 1),
            boot_id,
            1,
            clock_ticks[0],
        )[2]
    ]
    for sequence, record in enumerate(observations, start=1):
        frames.append(
            wire.encode_frame(
                wire.MSG_SYNTHETIC_OBSERVATION,
                wire.encode_synthetic_obs(sequence, record["channel_id"], 1, bytes.fromhex(record["raw_hex"])),
                boot_id,
                sequence + 1,
                clock_ticks[sequence],
            )[2]
        )
    frames.append(
        wire.encode_frame(
            wire.MSG_DEVICE_STATUS,
            wire.encode_device_status(len(observations), 0, 1, 3),
            boot_id,
            len(observations) + 2,
            clock_ticks[-1],
        )[2]
    )
    independently_encoded_session = b"".join(frames).hex()
    assert fixture["wire_hex"] == independently_encoded_session, "complete wire-session encoding mismatch"

    print(
        f"verified {len(observations)} independent seed-{fixture['seed']} payloads, interpretations, "
        f"and {len(bytes.fromhex(independently_encoded_session))}-byte wire session"
    )


if __name__ == "__main__":
    if sys.argv[1:] != ["--verify"]:
        raise SystemExit("usage: firmware_capture_oracle.py --verify")
    verify()
