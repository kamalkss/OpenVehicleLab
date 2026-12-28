#!/usr/bin/env python3
"""Independent Python 3 stdlib oracle verifying OVL-D02 synthetic diagnostic fixtures."""

import argparse
import json
from pathlib import Path

KNOWN_GENERIC_CODES = {
    "P0010", "P0016", "P0018",
    "P0101", "P0102", "P0103",
    "P0115", "P0117", "P0118", "P0128",
    "P0171", "P0172", "P0174", "P0175",
    "P0300", "P0301", "P0302", "P0303", "P0304", "P0305", "P0306",
    "P0420", "P0430",
    "P0562", "P0563", "P0700",
    "U0100", "U0101",
}
BITMAP_PIDS = {0x00, 0x20, 0x40, 0x60, 0x80, 0xA0, 0xC0}

PID_CATALOG = {
    0x04: ("obd.calculated_engine_load", 1, "%"),
    0x05: ("obd.coolant_temp", 1, "degC"),
    0x06: ("obd.short_term_fuel_trim_bank1", 1, "%"),
    0x07: ("obd.long_term_fuel_trim_bank1", 1, "%"),
    0x08: ("obd.short_term_fuel_trim_bank2", 1, "%"),
    0x09: ("obd.long_term_fuel_trim_bank2", 1, "%"),
    0x0A: ("obd.fuel_pressure", 1, "kPa"),
    0x0B: ("obd.intake_manifold_abs_pressure", 1, "kPa"),
    0x0C: ("obd.engine_speed", 2, "rpm"),
    0x0D: ("obd.vehicle_speed", 1, "km/h"),
    0x0E: ("obd.timing_advance", 1, "deg"),
    0x0F: ("obd.intake_air_temp", 1, "degC"),
    0x10: ("obd.maf_air_flow", 2, "g/s"),
    0x11: ("obd.throttle_position", 1, "%"),
    0x1F: ("obd.engine_run_time", 2, "s"),
    0x21: ("obd.distance_with_mil_on", 2, "km"),
    0x22: ("obd.fuel_rail_pressure_relative", 2, "kPa"),
    0x23: ("obd.fuel_rail_gauge_pressure", 2, "kPa"),
    0x2E: ("obd.commanded_evap_purge", 1, "%"),
    0x30: ("obd.warmups_since_codes_cleared", 1, "count"),
    0x31: ("obd.distance_since_codes_cleared", 2, "km"),
    0x33: ("obd.barometric_pressure", 1, "kPa"),
    0x3C: ("obd.catalyst_temp_bank1_sensor1", 2, "degC"),
    0x3D: ("obd.catalyst_temp_bank2_sensor1", 2, "degC"),
    0x42: ("obd.control_module_voltage", 2, "V"),
    0x44: ("obd.commanded_air_fuel_equiv_ratio", 2, "lambda"),
    0x45: ("obd.relative_throttle_position", 1, "%"),
    0x46: ("obd.ambient_air_temp", 1, "degC"),
    0x47: ("obd.absolute_throttle_position_b", 1, "%"),
    0x49: ("obd.accelerator_pedal_position_d", 1, "%"),
    0x4A: ("obd.accelerator_pedal_position_e", 1, "%"),
    0x4C: ("obd.commanded_throttle_actuator", 1, "%"),
    0x4D: ("obd.time_run_with_mil_on", 2, "min"),
    0x4E: ("obd.time_since_codes_cleared", 2, "min"),
    0x5C: ("obd.engine_oil_temp", 1, "degC"),
}


def classify_dtc_namespace(prefix: str, d1: int, d2_hex: str) -> str:
    if d1 == 0:
        return "SaeJ2012Standard"
    if d1 == 1:
        return "ManufacturerSpecific"
    if d1 == 2:
        return "SaeJ2012Standard" if prefix == "P" else "ManufacturerSpecific"
    if d1 == 3:
        if prefix == "P":
            if "0" <= d2_hex <= "3":
                return "ManufacturerSpecific"
            if "4" <= d2_hex <= "9":
                return "SaeJ2012Standard"
            return "Reserved"
        return "Reserved"
    return "Unknown"


def parse_manual_dtc(code: str) -> dict:
    norm = code.strip().upper()
    sys_bits = {"P": 0, "C": 1, "B": 2, "U": 3}[norm[0]]
    d1 = int(norm[1])
    b0 = (sys_bits << 6) | (d1 << 4) | int(norm[2], 16)
    b1 = (int(norm[3], 16) << 4) | int(norm[4], 16)
    return {
        "code": norm,
        "namespace": classify_dtc_namespace(norm[0], d1, norm[2]),
        "status": "ManualEntry",
        "ecu": None,
        "raw_hex": f"{b0:02X}{b1:02X}",
    }


def decode_dtc_word(b0: int, b1: int) -> tuple[str, str]:
    prefixes = ("P", "C", "B", "U")
    prefix = prefixes[(b0 >> 6) & 0x03]
    d1 = (b0 >> 4) & 0x03
    d2 = b0 & 0x0F
    d3 = (b1 >> 4) & 0x0F
    d4 = b1 & 0x0F
    code = f"{prefix}{d1}{d2:X}{d3:X}{d4:X}"
    return code, classify_dtc_namespace(prefix, d1, f"{d2:X}")


def is_pid_supported(range_base: int, mask: int, pid: int) -> bool:
    if pid <= range_base or pid > range_base + 0x20:
        return False
    return bool(mask & (1 << (31 - (pid - range_base - 1))))


def decode_pid_value(pid: int, data: bytes) -> tuple[int, int]:
    if pid in (0x04, 0x11, 0x2E, 0x45, 0x47, 0x49, 0x4A, 0x4C):
        return ((data[0] * 10_000) + 127) // 255, -2
    if pid in (0x05, 0x0F, 0x46, 0x5C):
        return data[0] - 40, 0
    if pid in (0x06, 0x07, 0x08, 0x09):
        return (data[0] - 128) * 78_125, -5
    if pid == 0x0A:
        return data[0] * 3, 0
    if pid in (0x0B, 0x0D, 0x30, 0x33):
        return data[0], 0
    if pid == 0x0C:
        return ((data[0] * 256) + data[1]) * 25, -2
    if pid == 0x0E:
        return (data[0] - 128) * 5, -1
    if pid == 0x10:
        return (data[0] * 256) + data[1], -2
    if pid in (0x1F, 0x21, 0x31, 0x4D, 0x4E):
        return (data[0] * 256) + data[1], 0
    if pid == 0x22:
        return ((data[0] * 256) + data[1]) * 79, -3
    if pid == 0x23:
        return ((data[0] * 256) + data[1]) * 10, 0
    if pid in (0x3C, 0x3D):
        return ((data[0] * 256) + data[1]) - 400, -1
    if pid == 0x42:
        return (data[0] * 256) + data[1], -3
    if pid == 0x44:
        return (((data[0] * 256) + data[1]) * 20_000 + 32_768) // 65_536, -4
    raise ValueError(f"Unmapped PID {pid:#x}")


def decode_pid(raw: bytes, bitmaps: dict[int, int], expected_sid: int, expected_pid: int | None) -> dict:
    if raw[0] == 0x7F:
        nrc = raw[2]
        avail = "Unsupported" if nrc in (0x11, 0x12) else "Unknown"
        pid = expected_pid or 0
        sig, _, unit = PID_CATALOG.get(pid, (f"obd.pid_0x{pid:02X}", 0, None))
        return {"signal_id": sig, "availability": avail, "validity": "Missing", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": None, "malformed": False, "is_positive": False}

    sid = raw[0] - 0x40
    header_len = 3 if sid == 2 else 2
    if len(raw) < header_len:
        pid = expected_pid or 0
        sig, _, unit = PID_CATALOG.get(pid, (f"obd.pid_0x{pid:02X}", 0, None))
        return {"signal_id": sig, "availability": "Unknown", "validity": "Invalid", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": None, "malformed": True, "is_positive": False}

    pid = raw[1]
    frame = raw[2] if sid == 2 else None
    sig, exp_len, unit = PID_CATALOG.get(pid, (f"obd.pid_0x{pid:02X}", 0, None))

    if sid != expected_sid or (expected_pid is not None and pid != expected_pid):
        return {"signal_id": sig, "availability": "Unknown", "validity": "Missing", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": frame, "malformed": True, "is_positive": False, "query_outcome": "UnrelatedResponse"}

    range_base = ((pid - 1) // 0x20) * 0x20
    declared_avail = None
    if range_base in bitmaps:
        declared_avail = "Supported" if is_pid_supported(range_base, bitmaps[range_base], pid) else "Unsupported"

    if declared_avail == "Unsupported":
        return {"signal_id": sig, "availability": "Unsupported", "validity": "Missing", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": frame, "malformed": False, "is_positive": True, "pid": pid}

    if pid not in PID_CATALOG:
        return {"signal_id": sig, "availability": declared_avail or "Unknown", "validity": "Missing", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": frame, "malformed": False, "is_positive": True, "pid": pid}

    data = raw[header_len:]
    if len(data) != exp_len:
        return {"signal_id": sig, "availability": "Unknown", "validity": "Invalid", "mantissa": None, "scale_exponent": None, "unit": unit, "frame": frame, "malformed": True, "is_positive": False}

    mantissa, scale = decode_pid_value(pid, data)
    return {"signal_id": sig, "availability": "Supported", "validity": "Valid", "mantissa": mantissa, "scale_exponent": scale, "unit": unit, "frame": frame, "malformed": False, "is_positive": True, "pid": pid}


def verify_fixture(path: Path) -> None:
    doc = json.loads(path.read_text(encoding="utf-8"))
    cases = doc["cases"]
    assert len(cases) == 17, f"Expected 17 cases, got {len(cases)}"

    for case in cases:
        ecu_bitmaps: dict[tuple[str, int], dict[int, int]] = {}
        dtcs = [parse_manual_dtc(c) for c in case.get("manual_dtcs", [])]
        measurements = []
        malformed_count = 0
        conflicts = 0
        freeze_dtc = None
        mon_status_count = 0
        s06_count = 0

        # Pass 1: discover bitmaps
        for resp in case["responses"]:
            ecu = resp["source_ecu"]
            sid = int(resp["service_id"])
            raw = bytes.fromhex(resp["raw_hex"])
            if ecu and sid in (1, 2) and len(raw) >= 6 and raw[0] == (0x40 + sid) and raw[1] in BITMAP_PIDS:
                offset = 3 if sid == 2 else 2
                ecu_bitmaps.setdefault((ecu, sid), {})[raw[1]] = int.from_bytes(raw[offset:offset + 4], "big")

        # Pass 2: decode
        for resp in case["responses"]:
            ecu = resp["source_ecu"]
            sid = int(resp["service_id"])
            raw = bytes.fromhex(resp["raw_hex"])

            if sid in (3, 7, 10):
                if len(raw) < 2 or raw[0] not in (0x43, 0x47, 0x4A) or (raw[0] - 0x40) != sid or len(raw) != 2 + raw[1] * 2:
                    malformed_count += 1
                    continue
                status = {0x43: "Stored", 0x47: "Pending", 0x4A: "Permanent"}[raw[0]]
                for i in range(raw[1]):
                    b0, b1 = raw[2 + 2 * i], raw[3 + 2 * i]
                    if b0 == 0 and b1 == 0:
                        continue
                    code, ns = decode_dtc_word(b0, b1)
                    dtcs.append({"code": code, "namespace": ns, "status": status, "ecu": ecu, "raw_hex": f"{b0:02X}{b1:02X}"})
            elif sid in (1, 2):
                if len(raw) >= 2 and raw[0] == (0x40 + sid) and raw[1] in BITMAP_PIDS:
                    continue
                if sid == 1 and len(raw) == 6 and raw[0] == 0x41 and raw[1] == 0x01:
                    mon_status_count += 1
                    continue
                if sid == 2 and len(raw) == 5 and raw[0] == 0x42 and raw[1] == 0x02:
                    freeze_dtc, _ = decode_dtc_word(raw[3], raw[4])
                    continue
                bitmaps = ecu_bitmaps.get((ecu, sid), {}) if ecu else {}
                m = decode_pid(raw, bitmaps, sid, resp.get("expected_pid"))
                if m["malformed"]:
                    malformed_count += 1
                if m.get("is_positive") and ecu and "pid" in m:
                    p = m["pid"]
                    rb = ((p - 1) // 0x20) * 0x20
                    if rb in bitmaps and not is_pid_supported(rb, bitmaps[rb], p):
                        conflicts += 1
                measurements.append({k: v for k, v in m.items() if k in ("signal_id", "availability", "validity", "mantissa", "scale_exponent", "unit", "frame", "query_outcome")})
            elif sid == 6 and raw[0] == 0x46 and len(raw) >= 10 and (len(raw) - 1) % 9 == 0:
                s06_count += (len(raw) - 1) // 9

        expected = case["expected"]
        assert dtcs == expected["dtcs"], f"{case['id']}: dtcs mismatch {dtcs} != {expected['dtcs']}"
        knowledge_codes = []
        for d in dtcs:
            if d["namespace"] == "SaeJ2012Standard" and d["code"] in KNOWN_GENERIC_CODES and d["code"] not in knowledge_codes:
                knowledge_codes.append(d["code"])
        assert knowledge_codes == expected["knowledge_codes"], f"{case['id']}: kb mismatch"
        assert len(measurements) == len(expected["measurements"]), f"{case['id']}: measurement count mismatch"
        for act, exp in zip(measurements, expected["measurements"]):
            for k, v in exp.items():
                assert act.get(k) == v, f"{case['id']}: {k} mismatch {act} != {exp}"
        assert malformed_count == expected["malformed_count"], f"{case['id']}: malformed mismatch {malformed_count}"
        if "capability_conflict_count" in expected:
            assert conflicts == expected["capability_conflict_count"], f"{case['id']}: conflicts {conflicts}"
        if "freeze_frame_dtc" in expected:
            assert freeze_dtc == expected["freeze_frame_dtc"], f"{case['id']}: freeze_dtc {freeze_dtc}"
        if "monitor_status_count" in expected:
            assert mon_status_count == expected["monitor_status_count"], f"{case['id']}: mon {mon_status_count}"
        if "service06_count" in expected:
            assert s06_count == expected["service06_count"], f"{case['id']}: s06 {s06_count}"

    print(f"OK: independently verified {len(cases)} diagnostic fixture cases in {path.name}.")


def main() -> None:
    parser = argparse.ArgumentParser(description="Verify OVL-D02 diagnostic fixtures.")
    parser.add_argument("--verify", action="store_true", help="Verify diagnostic_fixtures.json.")
    args = parser.parse_args()
    if args.verify:
        verify_fixture(Path(__file__).with_name("diagnostic_fixtures.json"))


if __name__ == "__main__":
    main()
