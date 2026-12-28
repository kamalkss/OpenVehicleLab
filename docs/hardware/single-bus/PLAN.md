# Single-bus delivery sequence

[Overview](README.md) · [Findings](REVIEW.md) · [Design](DATA_PATH.md) · [Gate criteria](SAFETY_CASE.md)

**Recommended next change — [SB07](tasks/SB07.md), Windows replay of synthetic CAN evidence.** It needs no board decision. Then SB09 exercises a known counter and SB14 can independently introduce simulated diagnostic readings. The [handoff](HANDOFF.md) provides a ready-to-use prompt.

**First firmware change — SB01.** The selected driver will reject the current configuration even if the bench wiring is perfect. Resolve the driver and guard together, with the hardware transmit path still physically absent. No pad selection until the actual board schematic is available. If blocked, progress SB05, SB06 and SB07 independently.

These are local proposal IDs under the existing OVL-007/008 bench, OVL-009 applicability, OVL-010 passive and potential OVL-011 diagnostic tracks. Each title defines requirement R-SBnn. The corresponding task's problem defines G-SBnn and its acceptance section defines the closure test. No new gate or accepted ADR. Effort is a rough estimate for engineering work, excluding external reviews, procurement, target tests and waiting for documentation.

| Task | Required outcome | Milestone | Priority | Depends on | Days |
|---|---|---|---|---|---|
| [SB01](tasks/SB01.md) | Reconcile the TWAI driver with physical silence | Firmware | P0 | — | 2–4 |
| [SB02](tasks/SB02.md) | Make passive startup and health explicit | Firmware | P0 | SB01 | 2–4 |
| [SB03](tasks/SB03.md) | Close the receive window without silent loss | Firmware | P0 | SB02 | 3–6 |
| [SB04](tasks/SB04.md) | Validate bus identity and final telemetry | Host | P0 | SB03 | 2–4 |
| [SB05](tasks/SB05.md) | Deny unauthorized physical opens in both hosts | Host | P0 | — | 2–4 |
| [SB06](tasks/SB06.md) | Separate checkpoint phases and verify build artifacts | Safety | P0 | — | 2–3 |
| [SB07](tasks/SB07.md) | Replay a raw CAN recording in WPF | Windows | P2 | — | 2–4 |
| [SB08](tasks/SB08.md) | Share one bounded capture workflow with Windows | Windows | P1 | SB04 SB05 SB07 | 3–5 |
| [SB09](tasks/SB09.md) | Decode one documented synthetic sequence signal | Readings | P2 | SB07 | 2–4 |
| [SB10](tasks/SB10.md) | Prove end-to-end behaviour under load | Validation | P1 | SB08 SB09 | 2–4 |
| [SB11](tasks/SB11.md) | Review the protected one-channel vehicle design | Safety | P0 | — | 3–7 |
| [SB12](tasks/SB12.md) | Prepare a bounded G1 decision packet | Acceptance | P1 | SB06 SB10 | 1–2 |
| [SB13](tasks/SB13.md) | Specify passive vehicle acceptance and comparison | Acceptance | P2 | SB11 SB12 | 1–3 |
| [SB14](tasks/SB14.md) | Model ECU-specific diagnostic readings offline | Diagnostics | P2 | — | 3–6 |
| [SB15](tasks/SB15.md) | Compose the Windows USB endpoint under a closed policy | Windows | P1 | SB08 SB06 | 2–4 |
| [SB16](tasks/SB16.md) | Qualify the first real broadcast reading offline | Readings | P2 | SB09 SB13 and accepted G2 evidence | 2–5 |
| [SB17](tasks/SB17.md) | Preserve simulated exchange context and quality | Diagnostics | P2 | SB14 | 2–3 |
| [SB18](tasks/SB18.md) | Display synthetic RPM and coolant by ECU in Windows | Windows | P2 | SB07 SB17 | 2–4 |
| [SB19](tasks/SB19.md) | Verify synthetic fault and freeze-frame attribution | Diagnostics | P2 | SB18 | 2–3 |
| [SB20](tasks/SB20.md) | Review the active reader architecture and limits | Safety | P1 | SB11 SB19 | 2–4 |

```mermaid
flowchart LR
  SB01 --> SB02
  SB02 --> SB03
  SB03 --> SB04
  SB04 --> SB08
  SB05 --> SB08
  SB07 --> SB08
  SB07 --> SB09
  SB08 --> SB10
  SB09 --> SB10
  SB06 --> SB12
  SB10 --> SB12
  SB11 --> SB13
  SB12 --> SB13
  SB14 --> SB17
  SB17 --> SB18
  SB18 --> SB19
  SB07 --> SB18
  SB19 --> SB20
  SB11 --> SB20
  SB08 --> SB15
  SB06 --> SB15
  SB15 --> OwnerG1{Separate G1 approvals}
  SB12 --> OwnerG1
  OwnerG1 --> Bench[Independent G1 evidence]
  Bench --> SB13
  SB13 --> OwnerG2{Separate G2 decision}
  OwnerG2 --> Evidence[Accepted G2 evidence]
  Evidence --> SB16
  SB09 --> SB16
  SB20 --> OwnerG3{Owner design decision only}
```

## Acceptance by milestone

* **Firmware and host.** SB01 → SB02 → SB03 → SB04 is the blocking chain for trustworthy live capture. Work on fake streams and identity denial can start before the hardware is known. Changes to defaults, status or timing must preserve v1.0 and documented v1.1 compatibility or introduce an explicitly reviewed new version.
* **Windows.** SB07 provides a usable replay view first. SB08 must prove identical cancellation semantics for both hosts with a fake endpoint. SB09 demonstrates the difference between an observed counter and an inferred vehicle signal. SB10 measures behaviour before considering more buffering or a separate process.
* **Bench.** SB06 and SB12 prepare decisions only. The first actual power, identification, backup, firmware write, generator operation, port access and physical exercise each require their applicable explicit authorizations. A single breakout suffices for the listener when the approved independent source provides its own interface. Do not substitute the car for that source.
* **Vehicle.** SB11 can proceed as a paper review in parallel. SB13 can be drafted offline, but requires accepted G1 evidence for the actual protected revision before G2 entry. The first target is a private, stationary, independently checked frame recording. The absence of useful broadcasts is a valid engineering result.
* **Diagnostics.** SB14 can start with existing synthetic decoder fixtures. SB17–19 deliver the offline diagnostic demonstration without waiting on physical testing. SB20 prepares a design decision only. On-demand measurements require a separate active-device decision, safety review and independent validation. Prioritize verified RPM and coolant before broader polling. No vehicle request is approved.

For each task use one scoped change, review the latest baseline and preserve owner edits. Require reproducible test evidence and approval before moving on. Reopen the design if the vehicle exposes a different protocol, no documented mappings, a different board revision or load exceeding tested limits.
