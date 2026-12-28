# Capture and reading contracts

[Plan](PLAN.md) · [Review](REVIEW.md) · [Wire draft](../../contracts/WIRE.md) · [USB control](../../contracts/CAPTURE_CONTROL_V2.md)

## Two independent sources

Use [the handoff matrix](HANDOFF.md) for simulated request/response measurements. Raw CAN replay and simulated diagnostic exchanges have separate source types and clocks. Share the Windows presentation and evidence navigation only where the contracts match. Never route BLE or ELM text into the binary parser. The sequence below is the proposed passive hardware workflow.

## End-to-end behaviour to build

```mermaid
sequenceDiagram
 participant UI as Windows Monitor
 participant Owner as Capture owner
 participant S as S3 passive firmware
 participant DB as SQLite recorder
 UI->>Owner: Start reviewed profile
 Owner->>Owner: Validate permission, endpoint and quota
 Owner->>DB: Create incomplete session
 Owner->>S: Bounded passive start after read is armed
 S->>S: Validate configuration and confirm listener ready
 S-->>Owner: Hello and readiness evidence
 loop Until stop or fault
 S-->>Owner: Frames and cumulative health
 Owner-->>UI: Coalesced provisional view
 Owner->>DB: Bounded observations and quality
 DB-->>Owner: Committed cursor
 end
 Owner->>S: Stop once
 S->>S: Close intake and account for queues
 S-->>Owner: Final counters and terminal state
 Owner->>DB: Drain and finalize
 Owner->>Owner: Close transport exactly once
 Owner-->>UI: Inspection result and replay link
```

This is the target ordering. On any timeout or fault retain the last confirmed cursor, make the unverified tail explicit and settle ownership before allowing another session. A disconnected or crashed host must not leave an indefinitely running device. A terminal write observed locally is different from delivery to the host, SQLite commit and independent bench acceptance.

## Firmware and USB

* Keep native USB Serial/JTAG binary-only. UART0 bridge is logs only. Never choose a COM number from an old observation. Preserve the 12-byte CRC-32C control allowlist. No shell, generic writes, ELM strings or raw frame injection.
* Model Idle → Starting → Capturing → Quiescing → Draining → Idle, with a latched fault for uncertain teardown. Require fresh manual authorization after interruption. No active work on boot. One capture per boot until the current per-boot sequence contract and per-start Reset are reconciled. An explicit next-session identity would require a compatible version decision.
* A successful Hello must have well-defined semantics. For the passive profile, send readiness only after driver install, start and worker acknowledgement. If retaining an earlier Hello, require a separate reviewed ready signal before reporting active. On failure report bounded fault status where possible. The existing v1.1 data cannot prove firmware hash, configured rate or physical wiring. Verify by controlled inventory and independent comparison. If device-side identification is required, design a negotiated extension with golden vectors. Never treat CRC as identity.
* Core 1 is the only ring producer. Preserve original dequeue time in microseconds, with boot ID and clock segment. The driver queue, arbitration and scheduling add unknown delay. Core 0 owns serialization, control and USB. Limit each active pump by count and elapsed time, revisit control, and bound zero-progress writes. For shutdown define the last admitted driver frame, reconcile remaining queue depth and errors, require worker acknowledgement before reuse and emit final health before terminal. Mark unknown loss if a reliable cutoff cannot be established. No guessed zeros or invented times.
* Existing ring capacity is 2,048 entries, driver RX queue 128, USB TX buffer 16 KiB. For full eight-byte data frames v1.1 carries 32 + 16 + 8 + 4 = 60 decoded bytes, 62 bytes with COBS and delimiter. At a synthetic 2,000 frames/s the stream needs about 124 kB/s plus control and health. An empty ring absorbs at most about 1.024 s at that rate with the consumer fully stopped. These are sizing calculations. Measure USB and disk separately. The 115200 serial API setting does not demonstrate native USB throughput.

## Windows composition

Move stream orchestration and the typed capture-control encoder out of CLI-only ownership when WPF becomes a second caller. Keep the reusable implementation in Adapters.Wire, the protocol primitives in Protocol and evidence contracts in Core. Keep CLI argument parsing in Cli. Prove desktop dependency rules before adding a reference. If necessary, start with desktop replay of CLI-created sessions and leave connection disabled until a reviewed composition root exists. No service, bridge process or new framework is required.

| User action | Proposed behaviour | Error path |
|---|---|---|
| Select source | Replay, simulator and approved bench profile remain distinct. Show device role, rate, duration, workspace, capture constraints and locked reason | Reject ambiguity, log bridge, missing approval and changed identity before opening. No probe-by-open |
| Connect and start | One owner per endpoint. Validate profile, storage capacity and session ID, prepare reader then start once. Explicit progress from opening through listening | Stale bytes, wrong origin/version/capability, missing readiness or wrong bus stop the session. No auto-reconnect |
| Monitor | Show bus, ID format, ID, flags, DLC, data, count, last device tick, host age, observed rate, drop stages, controller errors and committed cursor | Missing heartbeat makes connection uncertain. A quiet bus with healthy heartbeat remains distinct. Break trends on gaps and resets |
| Stop, switch, close | Disable duplicate actions, send Stop once, wait within deadlines, drain recorder, verify persisted terminal snapshot, release handles, invalidate callbacks | Hard abort closes the transport and reports incomplete or unconfirmed progress. Keep prior committed data accessible |
| Inspect and replay | Open the exact workspace/session and append index. Show raw envelope alongside versioned interpretation | Replay constructs no port factory. Unknown definitions keep bytes visible. No automatic research upload |

Use bounded immutable snapshots at a proposed 10 Hz, one pending dispatcher action and generation checks. Limit visible keys to 512 with an explicit overflow count and paged persisted lookup. Keep at most 500 recent points per selected channel for up to eight selections. Coalescing applies only to display. The recorder must retain every admitted event or account for loss. Follow the [WPF dispatcher guidance](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model) for small UI operations and [Microsoft.Data.Sqlite guidance](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/async) for synchronous database work off the UI thread.

## Three kinds of readings

1. **Frame facts.** Key by session, segment, bus, IDE, identifier and frame type. Standard 0x100 differs from extended 0x100. RTR carries no data even with a nonzero requested DLC. Count errors separately. For N ≥ 2 over positive elapsed device time, observed Hz = (N−1) × tick frequency / (last−first). Three frames at 0, 10,000 and 20,000 µs give 100 Hz. Equal ticks yield unknown rate. With gaps, label the observed rate incomplete. Never compare device ticks to PC UTC.
2. **Documented broadcast interpretation.** A versioned definition must match exact platform, network, ID width, DLC, multiplexor, bit order, signedness, scale, offset, units and invalid encodings. Preserve definition hash, rights, verification tier and exact source references. A single frame identifier does not identify the sending ECU by itself. A synthetic definition for the generator's standard 0x100 can decode bytes 0–1 little-endian as a sequence counter. FE FF → 65534, FF FF → 65535, 00 00 → 0. It does not establish engine speed. The extended generator example 03 41 0C xx lacks the second RPM byte. Assert that it produces **no RPM**.
3. **Requested OBD evidence.** A passive tap cannot make a missing response appear. An observed exchange may be decoded offline only with sufficient request, responder, transport and applicability context. Separate ISO-TP by endpoint pair, direction, addressing mode, segment and transaction. Bound length, sequence and time. Never send flow control in passive mode. [ISO-TP overview](https://docs.kernel.org/networking/iso15765-2.html) explains why multi-frame transfers can require it. Keep constituent append references and status, then project a complete application payload into the existing diagnostic decoder. Do not overwrite CAN rows with application bytes.

Synthetic decoder checks for the proposed G3 simulator use application responses 41 0C 0F A0 → (15 × 256 + 160) / 4 = 1,000 rpm and 41 05 7D → 125 − 40 = 85 °C, using [ObdPidCatalog](../../../src/OpenVehicleLab.Core/Diagnostics/ObdPidCatalog.cs). Verify ECU-specific bitmap before scheduling. Wrong responder, wrong PID, truncation, negative response, unsupported, timeout and valid zero must stay distinct. No Lexus ID or support is inferred.

**Active design boundary.** If approved in the future, use a separate firmware target and typed read plans validated independently by host and device. Start with one outstanding request and only documented single-frame measurements. Require a physical enable interlock, independent deadline, bounded bus load, per-ECU support and immediate stop on errors or loss of host. Multi-frame flow control and enhanced diagnostics require additional review. The transport contract in this repository currently permits none of these transmissions.
