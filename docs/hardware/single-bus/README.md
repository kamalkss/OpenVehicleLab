# One CAN bus from the diagnostic connector to Windows

**Revision 2 · 17 December 2026 · [GitHub main 753181c](https://github.com/kamalkss/OpenVehicleLab/commit/753181c51774367dc1e46a9801ad0c4f0e71cd09)**

Start with [the implementation handoff](HANDOFF.md). It covers the existing CAN Pal, the reference scanner, the Windows workflow and the next scoped task. The [sequence](PLAN.md) contains 20 proposed changes. The earlier hardware review and executed tests apply to 2c8f79a.

Only G0 is accepted. [G1 item 16](../../tasks/OVL-007-G1-BENCH-CHECKPOINT.md) is NOT GIVEN. This plan confers no permission to power, flash, open ports, connect, probe or transmit. The [safety case](../../SAFETY.md) governs every stage. The vehicle interface described here is a design target requiring independent electrical review.

## Recommendation

Build **one ESP32-S3, one Classical CAN channel and one transceiver** in the vehicle-facing unit. Use the S3's integrated TWAI controller and native USB binary endpoint. Windows records the original frames and calculates readings. No second MCU, ELM dongle, wireless link or external CAN controller in the normal data path. An independent instrument and traffic source are still needed for validation. The bench generator never travels with the vehicle unit.

**Do not connect the current CAN Pal bench assembly to the car.** Direct access here means a dedicated protected interface at the diagnostic connector. The ESP32 GPIOs never meet the bus pair or vehicle power. Preserve galvanic isolation all the way to the PC, including supplies, shields and debug paths. Require a separate vehicle revision with no fitted bus termination and no electrical TX path for G2. A passive interface cannot request sensor data.

| What the owner wants to see | Earliest demonstration | Proof required |
|---|---|---|
| Windows recognizes the correct device and session | G0 fake endpoint, G1 real bench | User selects a reviewed device, identity checks agree, bounded start, stop, disconnect and reopen work |
| Frame IDs, bytes, frequency, gaps and bus health | G0 fixture replay, G1 bench, G2 stationary vehicle | Reference trace comparison and independent silence evidence per configuration |
| Physical values from existing broadcasts | G2 only if messages are actually visible and documented | Exact platform, bus, message variant, units and scaling plus matched reference. An empty bus view is possible |
| Engine speed, coolant and other supported OBD measurements on demand | G0 synthetic ECU, separately reviewed G3 active interface | Verified protocol and ECU support, allowlisted requests, safe limits and reference comparisons |
| Other networks, CAN FD, OEM diagnostics, writes | Outside this design | One access point cannot establish ECU coverage. No bus switching, gateway bypass or writes |

## What changed since the earlier audit

Between 418c8d2 and 2c8f79a, 317 files changed. The [audit index](../../audit/00_AUDIT_INDEX.md) and [Batch 03A](../../implementation/BATCH-03A/INDEX.md) are historical evidence. PR #36 added the passive capture route, #37 integrated reliability work, #38 changed ELM prompt and timeout handling, #39 added bench guards and guidance. Commit 2c8f79a added the unsigned checkpoint. PR #40 added per-responder capability and exchange timing support plus ADR 0003. PR #41 added failed-exchange evidence and partial-reply filtering. The passive firmware, tools and checkpoint were unchanged in that delta. ELM text framing is a separate transport. Do not route ESP32 binary traffic through the ELM simulator.

The [OVL-007 report](../../implementation/OVL-007-G1/00_SUMMARY_AND_VERIFICATION.md) records compilation and software tests. [Source review](REVIEW.md) finds a driver precondition that prevents the proposed configuration from starting. A successful firmware build, a syntactically valid Hello and a complete database each answer different questions.

## Delivery map

1. [Evidence and blockers](REVIEW.md) identifies what is usable and what must change.
2. [Electrical design and gate evidence](SAFETY_CASE.md) defines one-transceiver options, stop conditions and the approval packet.
3. [Firmware, Windows and readings](DATA_PATH.md) defines contracts, budgets and worked samples.
4. [Implementation sequence and individual specifications](PLAN.md) assigns one outcome per change. Begin with [SB07](tasks/SB07.md) for offline Windows replay. [SB01](tasks/SB01.md) is the first firmware prerequisite. Each needs owner authorization.
5. [Verification record](VERIFICATION.md) separates executed checks from future acceptance tests.

```mermaid
flowchart LR
  DLC[Verified single DLC network] --> Protection[Protected high impedance interface]
  Protection --> PHY[One CAN transceiver in silent mode]
  PHY --> Isolation[Isolated receive path]
  Isolation --> S3[ESP32-S3 TWAI listener]
  S3 -->|Wire frames| Host[Windows capture owner]
  Host -->|USB capture control only| S3
  Host --> Store[Bounded recorder and SQLite]
  Host --> Preview[Provisional monitor]
  Store --> Replay[Committed replay and verified readings]
```

The diagram shows the proposed passive signal path. Isolated bus-side power is required separately. For on-demand OBD the owner must decide whether to retain the existing commercial reference route in [the roadmap](../../ROADMAP.md) or commission a distinct, reviewed, single-transceiver active device. This plan includes an offline design for the latter and keeps the passive unit permanently silent. No software mode switch can convert the passive build.

**First useful milestone** — a scripted USB stream containing both bench IDs reaches the actual wire parser, SQLite and a bounded Windows frame view. The user can stop, reopen, inspect raw bytes and see a forced disconnect reported as incomplete, with no physical access. Firmware readiness and electrical assessment can advance independently.
