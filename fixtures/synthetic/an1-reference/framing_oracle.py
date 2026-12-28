#!/usr/bin/env python3
"""
RT1 framing / correlation / ISO-TP reference oracle (Batch 03A, Agent 6).  Python stdlib only.

Defines the PROPOSED byte-level behaviour (spec section 5 of 09_RT1_TECHNICAL_SPECIFICATION.md)
as small executable functions, plus deterministic synthetic fixtures with expected outputs.
It is an independent oracle for a future C# implementation; it does not describe what the
current baseline code does (see `observed_baseline_behaviour` for that, measured separately).

Synthetic only: no adapter, no vehicle, no real captures.  ECU identifiers are generic CAN
response IDs used purely as labels.  Time is virtual (integer milliseconds).

Usage (from this directory):
    python -I framing_oracle.py            # rewrite framing_expected.json
    python -I framing_oracle.py --check    # exit 1 on drift
"""

from __future__ import annotations

import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE / "framing_expected.json"


# ----------------------------------------------------------------------------- framing
def split_frames(chunks, max_chars=8192, eof=False):
    """Split a chunk stream into prompt-delimited frames; keep trailing bytes as carry.

    Event types: Frame{text,chunk_count,first_chunk}, Overflow, ResyncComplete, Eof{partial}.
    A frame body is the text before '>' (the prompt is a delimiter, not content).
    Bytes after a prompt belong to the NEXT frame and are never discarded.
    """
    events, buf, discarding = [], "", False
    contributing = []  # chunk indices contributing to buf
    for ci, chunk in enumerate(chunks):
        rest = chunk
        while True:
            idx = rest.find(">")
            if idx < 0:
                if discarding:
                    break
                buf += rest
                if rest:
                    contributing.append(ci)
                if len(buf) > max_chars:
                    events.append({"type": "Overflow", "buffered_chars": len(buf)})
                    buf, contributing, discarding = "", [], True
                break
            part, rest = rest[:idx], rest[idx + 1 :]
            if discarding:
                events.append({"type": "ResyncComplete"})
                discarding = False
                continue
            body = buf + part
            if part:
                contributing.append(ci)
            if len(body) > max_chars:
                events.append({"type": "Overflow", "buffered_chars": len(body)})
            else:
                uniq = sorted(set(contributing))
                events.append(
                    {"type": "Frame", "text": body, "chunk_count": len(uniq), "first_chunk": uniq[0] if uniq else ci}
                )
            buf, contributing = "", []
    if eof:
        events.append({"type": "Eof", "partial": buf})
    return events


# ----------------------------------------------------------------------------- correlation
def simulate_session(cmds, frame_arrivals, timeout_ms, drain_ms):
    """Strict FIFO correlation.  The adapter is serial: the Nth reply belongs to the Nth command.

    cmds: [{id, request_ms}]  frame_arrivals: [arrival_ms ...] in wire order.
    Rule: after a timeout the session does NOT write the next command until the owed frame
    arrives (LateFrame, bound to the timed-out command) or drain_ms elapses (ResyncFailed).
    """
    out, ready, fi = [], 0, 0
    for c in cmds:
        t_write = max(ready, c["request_ms"])
        deadline = t_write + timeout_ms
        if fi < len(frame_arrivals):
            arr = frame_arrivals[fi]
        else:
            arr = None
        if arr is not None and arr <= deadline:
            out.append({"id": c["id"], "write_ms": t_write, "outcome": "OnTime", "latency_ms": arr - t_write})
            ready, fi = arr, fi + 1
        elif arr is not None and arr <= deadline + drain_ms:
            out.append({"id": c["id"], "write_ms": t_write, "outcome": "TimeoutThenLateFrame",
                        "timeout_at_ms": deadline, "late_frame_ms": arr, "latency_ms": arr - t_write})
            ready, fi = arr, fi + 1
        else:
            out.append({"id": c["id"], "write_ms": t_write, "outcome": "TimeoutResyncFailed",
                        "timeout_at_ms": deadline, "drain_expired_ms": deadline + drain_ms})
            out.append({"id": "(session)", "outcome": "Faulted", "reason": "ResyncFailed"})
            return out
    return out


def hex_bytes(line):
    toks = line.split()
    return bytes(int(t, 16) for t in toks)


def echo_check(service, pid, payload):
    """Positive response must start with (service|0x40, pid) for Mode 01/02 requests."""
    if len(payload) < 2:
        return "TooShort"
    if payload[0] == 0x7F:
        return "NegativeResponse"
    if payload[0] != (service | 0x40):
        return "ServiceMismatch"
    if pid is not None and payload[1] != pid:
        return "PidMismatch"
    return "Match"


# ----------------------------------------------------------------------------- ISO-TP (public frame format only)
def assemble(lines):
    """Assemble one ECU's CAN lines ('<id> <8 data bytes>').  Returns dict(status, payload_hex)."""
    # drop 11-bit id token (first token) -- fixtures use 3-hex-digit ids
    data = [hex_bytes(" ".join(l.split()[1:])) for l in lines]
    first = data[0]
    pci = first[0] >> 4
    if pci == 0:
        n = first[0] & 0x0F
        if n < 1 or n > 7 or n > len(first) - 1:
            return {"status": "BadSingleFrame", "payload_hex": None}
        if len(data) != 1:
            return {"status": "TrailingFramesAfterSingleFrame", "payload_hex": None}
        return {"status": "Ok", "payload_hex": first[1 : 1 + n].hex().upper()}
    if pci != 1:
        return {"status": "UnexpectedFirstPci", "payload_hex": None}
    total = ((first[0] & 0x0F) << 8) | first[1]
    if total < 8:
        return {"status": "BadFirstFrameLength", "payload_hex": None}
    acc = bytearray(first[2:])
    expect = 1
    for cf in data[1:]:
        if (cf[0] >> 4) != 2:
            return {"status": "UnexpectedPciInSequence", "payload_hex": None}
        if (cf[0] & 0x0F) != (expect & 0x0F):
            return {"status": "SequenceError", "payload_hex": None, "expected": expect & 0x0F, "got": cf[0] & 0x0F}
        acc += cf[1:]
        expect += 1
    if len(acc) < total:
        return {"status": "TruncatedMultiFrame", "payload_hex": None, "have": len(acc), "declared": total}
    return {"status": "Ok", "payload_hex": bytes(acc[:total]).hex().upper()}


# ----------------------------------------------------------------------------- fixtures
def framing_fixtures():
    spec = [
        ("fragmented-1char", ["7", "E", "8", " ", "0", "4", " 41 0C 1A F8", "\r", "\r", ">"], 8192, False),
        ("split-prompt", ["7E8 04 41 0C 1A F8\r\r", ">"], 8192, False),
        ("two-frames-one-chunk", ["41 0C 1A F8\r\r>41 0D 3C\r\r>"], 8192, False),
        ("trailing-partial-then-completion", ["41 0C 1A F8\r\r>41 0D", " 3C\r\r>"], 8192, False),
        ("prompt-only-empty-body", [">"], 8192, False),
        ("overflow-then-resync", ["AAAAAAAAAA", "BBBBBBBBBB", "CC>41 0D 3C\r>"], 16, False),
        ("eof-mid-response", ["41 0C 1A"], 8192, True),
    ]
    return [{"id": i, "chunks": c, "max_chars": m, "eof": e, "expected_events": split_frames(c, m, e)} for i, c, m, e in spec]


def session_fixtures():
    cmds = [{"id": "010C", "request_ms": 0}, {"id": "010D", "request_ms": 0}]
    spec = [
        ("all-on-time", cmds, [40, 90], 100, 100),
        ("late-reply-within-drain", cmds, [150, 170], 100, 100),
        ("reply-never-arrives", cmds, [], 100, 100),
        ("late-reply-after-drain", cmds, [250, 270], 100, 100),
    ]
    return [
        {"id": i, "commands": c, "frame_arrivals_ms": a, "timeout_ms": t, "drain_ms": d,
         "expected": simulate_session(c, a, t, d)}
        for i, c, a, t, d in spec
    ]


def isotp_fixtures():
    spec = [
        ("single-frame", ["7E8 04 41 0C 1A F8 00 00"]),
        ("single-frame-unpadded", ["7E8 04 41 0C 1A F8"]),
        ("multi-frame-padded", ["7E8 10 0A 43 04 01 33 01 34", "7E8 21 02 00 02 01 55 55 55"]),
        ("first-frame-only-truncated", ["7E8 10 0A 43 04 01 33 01 34"]),
        ("consecutive-sequence-gap", ["7E8 10 0A 43 04 01 33 01 34", "7E8 22 02 00 02 01 55 55 55"]),
        ("consecutive-missing-tail", ["7E8 10 0F 43 04 01 33 01 34", "7E8 21 02 00 02 01 55 55 55"]),
    ]
    out = []
    for i, lines in spec:
        out.append({"id": i, "lines": lines, "expected": assemble(lines)})
    return out


def echo_fixtures():
    spec = [
        ("match", 0x01, 0x0D, "41 0D 3C"),
        ("stale-pid", 0x01, 0x0D, "41 0C 1A F8"),
        ("wrong-service", 0x01, 0x0D, "43 04 01 33"),
        ("negative-response", 0x01, 0x0D, "7F 01 12"),
    ]
    return [{"id": i, "service": s, "pid": p, "payload": h, "expected": echo_check(s, p, hex_bytes(h))} for i, s, p, h in spec]


def build():
    return {
        "schema": "ovl.rt1.framing.reference.v1",
        "origin": "Synthetic",
        "generator": "fixtures/synthetic/an1-reference/framing_oracle.py",
        "time_unit": "virtual milliseconds",
        "framing": framing_fixtures(),
        "session_correlation": session_fixtures(),
        "isotp_assembly": isotp_fixtures(),
        "response_echo_check": echo_fixtures(),
        "observed_baseline_behaviour": {
            "provenance": "Executed 2026-12-17 by Agent 6 against baseline e5af2ae using an uncommitted scratch console (core sources copied, scripted in-memory transport; no hardware). Reproduce by writing an equivalent probe; results are informational, not asserted by this file.",
            "two-frames-one-chunk": "ElmResponseParser.ReadUntilPromptAsync returned only '41 0C 1A F8'; the second reply '41 0D 3C' was silently discarded (no event, no quality record).",
            "first-frame-only-truncated": "ParseDiagnosticExchange returned Status=Ok, IsIsoTpReassembled=false, payload=10 14 49 02 01 31 47 31 (PCI bytes included) for a lone First Frame line.",
            "late-reply-within-drain": "After 010C timed out, 010D read 010C's late reply: live observation flagged UnrelatedResponse (PID mismatch) but the persisted raw envelope for 010D carried the stale payload with RequestedParameter=0x0D.",
            "identical-headerless-lines": "Two identical headerless lines '41 0C 1A F8' from distinct responders merged under one key and were rejected as Malformed (multiple lines without ISO-TP First Frame).",
            "error-token-with-data": "'7E8 04 41 0C 1A F8' + 'CAN ERROR' returned Status=CanError with zero responders; the valid data line was dropped from the result.",
        },
    }


def main(argv):
    text = json.dumps(build(), indent=2, sort_keys=True, ensure_ascii=True) + "\n"
    if "--check" in argv:
        current = OUT.read_text(encoding="utf-8") if OUT.exists() else ""
        if current != text:
            print("framing_expected.json differs from regeneration", file=sys.stderr)
            return 1
        print("framing_expected.json matches regeneration")
        return 0
    OUT.write_text(text, encoding="utf-8", newline="\n")
    print(f"wrote {OUT.name} ({len(text)} bytes)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
