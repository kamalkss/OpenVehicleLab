# 20 · Next Batch Proposal (proposal only — nothing here is authorized or started)

## Recommended: Batch 03B / RT1 — Trustworthy Real-Time Multi-Signal Acquisition
Executable specification: `09_RT1_TECHNICAL_SPECIFICATION.md` (19 tasks T01–T19 with dependency graph and acceptance criteria). Smallest valuable first slice, **software-only, synthetic transport**:
1. Virtual-time scripted ELM transport (test infrastructure; no hardware).
2. Framing fixes N1–N4 with the 21 byte-level framing fixtures from `fixtures/synthetic/an1-reference/` (bytes after `>`, late-reply misattribution after timeout, lone ISO-TP First Frame, error+data).
3. Nine-stage timing record replacing the request-start proxy tick (closes F-R1 fully, N6 discovery tick 0).
4. Per-responder capability model (`supported/observed/unsupported/unknown/failed`, multi-ECU).
Then: scheduler (EDF, skip-and-count), committed-vs-provisional observations, initial deterministic summaries.

## Small prerequisite tasks before or alongside RT1 (each ≤ 1 day)
- R-003 fair lock acquisition; R-008 zero-test guard; R-009/doc drift; audit remaining SignalId-only consumers; non-UTC-host run of timestamp tests; `DesktopReplaySmoke` temp cleanup.
- Contract decision D-1 (unknown-time marker) — needed before AN1 windows.

## Path beyond
AN1 deterministic signal processing (spec: 10) → AI1 approved-snapshot read-only MCP (12; F-DG3 closure and redaction residuals block it) → AI2 evidence-grounded investigations → AN2 real reference recordings (owner-supplied, outside Git) → ML1 evaluated anomaly models → optional embedded inference (11; only after host baselines and measured ESP32 numbers) → offline optimization research.

## Separate owner-authorized tracks (not part of Batch 03B)
Hardware: OVL-006H-B physical checkpoint (F-FW1), gates G1–G5, ESP32 identity verification. Publication: OVL-017 (license, history sanitization, notices, security policy).

## Explicit exclusions for 03B
No physical ports, vehicle access, CAN TX, flashing; no MCP server; no AI SDKs or credentials; no schema/canonical changes without a recorded decision.
