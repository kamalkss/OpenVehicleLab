#!/usr/bin/env python3
"""
RT1 capability-state, timing-latency and clock-segment reference oracle (Batch 03A, Agent 6).
Python standard library only.  Fully synthetic; no hardware, no real ECU data.

Defines the PROPOSED per-ECU capability evidence model (spec section 6), the exchange timing
model (spec section 4) and the segment-split rule (spec section 7.1) as executable functions,
and writes deterministic expected outputs.

Usage (from this directory):
    python -I capability_timing_oracle.py            # rewrite capability_timing_expected.json
    python -I capability_timing_oracle.py --check    # exit 1 on drift
"""

from __future__ import annotations

import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE / "capability_timing_expected.json"

UNKNOWN_RESPONDER = "(unknown ECU)"


# ----------------------------------------------------------------------------- capability evidence
def mask_for(pids, base):
    """J1979-style 32-bit support mask: bit (32 - n) is PID base+n (n in 1..32); MSB is base+1."""
    m = 0
    for p in pids:
        n = p - base
        assert 1 <= n <= 32
        m |= 1 << (32 - n)
    return m


def pids_from_mask(mask, base):
    return [base + n for n in range(1, 33) if mask & (1 << (32 - n))]


def classify(declared, positives, consecutive_failures, fail_threshold):
    """declared: True|False|None (None = no bitmap for this range). Returns one state name."""
    if positives >= 1 and declared is False:
        return "Conflict"
    if consecutive_failures >= fail_threshold and (declared is True or positives >= 1):
        return "Failed"
    if positives >= 1:
        return "Observed"
    if declared is True:
        return "DeclaredSupported"
    if declared is False:
        return "DeclaredUnsupported"
    return "Unknown"


def run_capability(events, fail_threshold):
    """events: [{ecu|None, kind: bitmap|positive|failure, ...}] -> per-(ecu,pid) state + unknown bucket."""
    bitmaps = {}  # (ecu, base) -> mask
    pos, fails = {}, {}
    unknown_positive = {}
    for e in events:
        ecu = e["ecu"]
        if e["kind"] == "bitmap":
            if ecu is None:
                continue  # never attributed to a named ECU
            bitmaps[(ecu, e["base"])] = mask_for(e["pids"], e["base"])
        elif e["kind"] == "positive":
            if ecu is None:
                unknown_positive[e["pid"]] = unknown_positive.get(e["pid"], 0) + 1
                continue
            pos[(ecu, e["pid"])] = pos.get((ecu, e["pid"]), 0) + 1
            fails[(ecu, e["pid"])] = 0
        elif e["kind"] == "failure":
            if ecu is None:
                continue
            fails[(ecu, e["pid"])] = fails.get((ecu, e["pid"]), 0) + 1
    keys = set(pos) | set(fails) | {(ecu, p) for (ecu, base), m in bitmaps.items() for p in range(base + 1, base + 33)}
    out, unsup = {}, {}
    for ecu, pid in sorted(keys):
        base = ((pid - 1) // 32) * 32
        mask = bitmaps.get((ecu, base))
        declared = None if mask is None else bool(mask & (1 << (32 - (pid - base))))
        state = classify(declared, pos.get((ecu, pid), 0), fails.get((ecu, pid), 0), fail_threshold)
        if state == "DeclaredUnsupported":
            unsup[ecu] = unsup.get(ecu, 0) + 1
        elif state != "Unknown":
            out[f"{ecu}/0x{pid:02X}"] = state
    return {"states": out, "declared_unsupported_pid_count_by_ecu": unsup, "unknown_responder_positive_counts": {f"0x{k:02X}": v for k, v in sorted(unknown_positive.items())}}


def capability_fixtures():
    e1 = [
        {"ecu": "7E8", "kind": "bitmap", "base": 0, "pids": [0x04, 0x05, 0x0C, 0x0D, 0x11]},
        {"ecu": "7E9", "kind": "bitmap", "base": 0, "pids": [0x04, 0x05]},
        {"ecu": "7E8", "kind": "positive", "pid": 0x0C},
        {"ecu": "7E9", "kind": "positive", "pid": 0x0D},      # declared unsupported on 7E9 -> Conflict
        {"ecu": None, "kind": "positive", "pid": 0x05},       # unknown responder: never promotes 7E8 or 7E9
        {"ecu": "7E8", "kind": "positive", "pid": 0x0D},
        {"ecu": "7E8", "kind": "failure", "pid": 0x0D},
        {"ecu": "7E8", "kind": "failure", "pid": 0x0D},
        {"ecu": "7E8", "kind": "failure", "pid": 0x0D},       # 3 consecutive failures after observed -> Failed
        {"ecu": "7E8", "kind": "failure", "pid": 0x11},       # declared supported, only failures -> Failed at threshold
        {"ecu": "7E8", "kind": "failure", "pid": 0x11},
        {"ecu": "7E8", "kind": "failure", "pid": 0x11},
    ]
    return [
        {
            "id": "multi-ecu-same-parameter",
            "fail_threshold": 3,
            "mask_7E8_range_00": f"0x{mask_for([0x04,0x05,0x0C,0x0D,0x11],0):08X}",
            "mask_roundtrip_7E8": [f"0x{p:02X}" for p in pids_from_mask(mask_for([0x04,0x05,0x0C,0x0D,0x11],0),0)],
            "events": e1,
            "expected": run_capability(e1, 3),
        }
    ]


# ----------------------------------------------------------------------------- timing
STAGES = ["request_start", "write_complete", "first_byte", "response_complete", "host_observed", "storage_admitted", "commit_confirmed"]


def derive_latencies(ts):
    """ts: dict stage -> integer microseconds on ONE host monotonic clock (or None if not recorded)."""
    def d(a, b):
        return None if ts.get(a) is None or ts.get(b) is None else ts[b] - ts[a]
    return {
        "write_us": d("request_start", "write_complete"),
        "adapter_plus_ecu_response_us": d("write_complete", "first_byte"),
        "response_transfer_us": d("first_byte", "response_complete"),
        "parse_us": d("response_complete", "host_observed"),
        "admission_wait_us": d("host_observed", "storage_admitted"),
        "persistence_us": d("storage_admitted", "commit_confirmed"),
        "request_to_response_us": d("request_start", "response_complete"),
        "end_to_end_us": d("request_start", "commit_confirmed"),
    }


def sample_time_bounds(ts):
    """ECU measurement instant is NOT observable.  Bound: after the host wrote the request and before the reply finished."""
    return {"earliest_us": ts["write_complete"], "latest_us": ts["response_complete"], "nominal_us": ts["response_complete"],
            "half_width_us": (ts["response_complete"] - ts["write_complete"]) // 2}


def timing_fixtures():
    full = {"request_start": 1_000_000, "write_complete": 1_000_400, "first_byte": 1_038_400, "response_complete": 1_041_900,
            "host_observed": 1_042_300, "storage_admitted": 1_042_900, "commit_confirmed": 1_190_000}
    today = {"request_start": 1_000_000, "write_complete": None, "first_byte": None, "response_complete": None,
             "host_observed": None, "storage_admitted": None, "commit_confirmed": None}
    return [
        {"id": "full-seven-stage", "stages_us": full, "expected_latencies": derive_latencies(full), "expected_sample_time_bounds": sample_time_bounds(full)},
        {"id": "baseline-today-only-request-start-recorded", "stages_us": today, "expected_latencies": derive_latencies(today),
         "note": "At baseline e5af2ae only a request-start-like tick (taken before the transport lock wait) is persisted per record; live callback also carries a post-reply UTC. Every latency above is therefore not inferable from persisted evidence."},
    ]


# ----------------------------------------------------------------------------- clock segments
def split_by_segment(samples):
    """samples: [(segment_id, ticks, value)] in append order -> {segment_id: [(ticks,value)...]}; cross-segment deltas forbidden."""
    out = {}
    for seg, t, v in samples:
        out.setdefault(seg, []).append((t, v))
    return out


def segment_fixtures():
    samples = [(1, 0, 10), (1, 1_000_000, 11), (1, 2_000_000, 12), (2, 500_000, 40), (2, 1_500_000, 42), (1, 3_000_000, 13)]
    split = split_by_segment(samples)
    spans = {str(k): (v[-1][0] - v[0][0]) for k, v in split.items()}
    return [{
        "id": "boot-reset-new-segment",
        "samples_segment_ticks_value": samples,
        "tick_frequency_hz": 1_000_000,
        "per_segment_samples": {str(k): v for k, v in split.items()},
        "per_segment_span_ticks": spans,
        "rule": "Rolling windows, rates and correlations are computed per segment. A tick delta between segment 1 and 2 is undefined (ClockArithmetic.DeltaTicks throws). A segment that reappears after another (1,2,1) is an ordering anomaly to be flagged, not merged silently.",
    }]


def build():
    return {
        "schema": "ovl.rt1.capability-timing.reference.v1",
        "origin": "Synthetic",
        "generator": "fixtures/synthetic/an1-reference/capability_timing_oracle.py",
        "capability_model": capability_fixtures(),
        "exchange_timing": timing_fixtures(),
        "clock_segments": segment_fixtures(),
    }


def main(argv):
    text = json.dumps(build(), indent=2, sort_keys=True, ensure_ascii=True) + "\n"
    if "--check" in argv:
        current = OUT.read_text(encoding="utf-8") if OUT.exists() else ""
        if current != text:
            print("capability_timing_expected.json differs from regeneration", file=sys.stderr)
            return 1
        print("capability_timing_expected.json matches regeneration")
        return 0
    OUT.write_text(text, encoding="utf-8", newline="\n")
    print(f"wrote {OUT.name} ({len(text)} bytes)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
