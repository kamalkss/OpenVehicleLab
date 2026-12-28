# ADR 0004 — Active single-transceiver diagnostic reader architecture and limits

- Status: **Accepted** by the repository owner on 2026-12-19 (design decision only; no physical permission)
- Date: 2026-12-18
- Revised: 2026-12-19 (CAR-38), to match owner decisions D-1 and D-3 and read table version 2
- Task: SB20
- Updated: 2026-12-19 (CAR-46): read table facts in point 3, and a generic Bluetooth adapter route below (points 8 and 10 to 13). The owner confirms these by merging
- Updated: 2026-12-25: point 8 covers a module that is late or missing while another answers. The owner approved the change in chat
- Owner decision: ACCEPTED on 2026-12-19, with the refusal of repeats after a timeout (point 9). Independent reviews are still outstanding

> **Non-authorization notice:** This ADR is an **accepted** architecture and safety boundary. Acceptance conveys **no** permission to open any serial/USB port, flash firmware, transmit on any CAN bus, or connect to any vehicle, and leaves all physical safety gates (`G1`–`G5`) **unpassed**.

---

## Evidence Classification

| Category | Scope in This ADR | Authority / Verification State |
|---|---|---|
| **Verified Code Facts** | Offline `SB14` diagnostic model in `OpenVehicleLab.Core.Diagnostics`: `SingleRequestDiagnosticReader`, `ActiveReadPlanValidator`, `ActiveReadAllowlist`, `ActiveReadLimits`, `ActiveReadOperation`, `ActiveReadRefusalReason`, `SyntheticDiagnosticResponder`. Enforces 1 outstanding request (`RequestOutstanding`), finite bounded deadline, `MaxSingleFrameApplicationBytes = 7`, `ActiveReadAllowlist.SingleFrameMode01` (`0x01/0x00`, `0x01/0x05`, `0x01/0x0C`), independent host (`NotAllowlistedByHost`) and responder (`NotAllowlistedByResponder`) refusal, `(Responder, Service, Parameter)` and `(Responder, Service)` timeout poisoning (`PoisonedAfterTimeout`), bounded `NRC 0x78` extension (`MaxExtendedDeadline = 5 s`), fixed capacities (`MaxExchanges = 1024`, `MaxReplies = 4096`, `MaxRefusals = 1024`, `MaxRespondersPerWindow = 64`, `MaxLoggedReplyBytes = 64`), and explicit `Resynchronise()` epoch recovery. | Observed in `OpenVehicleLab.Core` source (`SB14`/`SB19` offline model) |
| **Owner-Supplied Schematic Facts** | Passive baseline uses `ESP32-S3` (`M0N16R8`) + Adafruit CAN Pal rev A (`TJA1051T/3` + `AP3602`) with `CAN1_TX`/`CAN1_S` hard-wired to `3V3` and dummy `GPIO11` `tx_io` for `G1` bench only; `G2` protected passive draft (`SB11`) requires galvanic isolation and zero termination. | Recorded in `SAFETY_CASE.md` and `G2_PROTECTED_DESIGN_DRAFT.md`; **not** independently bench-verified on physical hardware |
| **Verified Code Facts (car reader, added 2026-12-19)** | `firmware/app/car_reader` and `firmware/esp32s3_vehicle_reader` (CAR-04 to CAR-06): listen-only unless built with `sdkconfig.active`; one open request at a time; long replies assembled with flow control. Tested on the PC against an invented car and compiled for the board | Observed in source and native tests; **never run on a board** |
| **Unverified Assumptions** | `OVL-009` UK/RHD 2011 Lexus IS250 (`4GR-FSE`) exact DLC pinout, accessible CAN bus(es), gateway policy, nominal bit rate, ECU addresses, P2/P2* timing ceilings, bus-load ceilings, and exact commercial read-only OBD interface part/model selection for `G3`. | **UNVERIFIED / `Unknown`** — blocked on private `OVL-009` EWD, commercial reference selection, and independent human electrical review |

---

## Context

`OpenVehicleLab` currently separates offline software (`G0`, accepted) from physical bench (`G1`, unpassed), passive vehicle observation (`G2`, unpassed), and any future active diagnostic polling (`G3`, unpassed). The passive firmware target (`esp32s3_passive_can`) is permanently constrained to receive-only operation with no transmit primitive and a hardware TX-inhibit path.

A read-only diagnostic application can still alter vehicle bus traffic if it transmits request frames, triggers multi-ECU functional responses, sends ISO-TP flow control (`0x30`) frames, generates dominant ACK/error frames, or fails to cease transmission on host loss or fault. Therefore, active diagnostic polling cannot be enabled by unlocking `esp32s3_passive_can` or repurposing a bench traffic generator.

On 2026-12-18 the owner chose the project's own ESP32 unit as the main `G3` route (D-1) and allowed flow control for long replies (D-3), with the rule **read, never write**: fixed read requests and the "continue" frame a long reply needs, and nothing that changes anything stored in the car. See the [decision queue](../agents/DECISION_QUEUE.md) and the [real-vehicle plan](../agents/REAL_VEHICLE_PLAN.md). This ADR writes those choices down; the owner accepted it on 2026-12-19.

---

## Alternatives

| Dimension | Option A: Commercial read-only OBD interface as the main route | Option B: Dedicated active ESP32-S3 target (the project's own unit) | Option C: Unlock `esp32s3_passive_can` or reuse the bench generator |
|---|---|---|---|
| **Isolation and protection** | Supplied by the adapter; still to be verified | Needs USB or CAN isolation, surge protection, no termination and no 12 V wire, all reviewed | No protection or isolation |
| **What limits transmission** | Adapter firmware, which the project cannot inspect, plus host checks | Read table checked on the host and again in firmware, plus a physical cut-off and ARM switch | Removes the passive listener's guarantee |
| **Engineering and review burden** | Lowest hardware risk | High; also needs an independent commercial reference | Not acceptable |
| **Recommendation** | Not the main route. A basic handheld reader serves as the reference | **Proposed main route** (owner decision D-1), only if every condition below is met | **Permanently prohibited** |

---

## Decision

1. **Keep `esp32s3_passive_can` permanently unable to transmit.** It never gains transmit capability, diagnostic polling or flow control.
2. **The main `G3` route is a separate ESP32-S3 target**, `esp32s3_vehicle_reader` (`Vehicle D`). It enters no vehicle test without an independent commercial read-only reference (a basic handheld OBD reader), an independent electrical review and a `G3` safety case.
3. **Only requests in the read table may be sent.** The source is [`car-read-table.v3.txt`](../../vehicle-profiles/car-read-table.v3.txt): version `car-read.v3`, 681 requests, checksum `0xF4989887` (FNV-1a 32). The app and the firmware must report the same checksum or the session does not start. Each request is sent once as a single frame; the host never supplies a CAN address or frame bytes.
   - **Services:** `01` current values, `02` freeze frame, `03` stored codes, `06` on-board monitor results, `07` pending codes, `0A` permanent codes, and parts `00`, `04`, `06`, `08`, `0A` and `0B` of service `09`.
   - **The VIN stays forbidden**: service `09` part `02` is not in the table, nor is any part not listed above.
   - **Prohibited, with no exception:** `04` (clear codes), `08`, `10`, `11`, `14`, `27`, `28`, `2C`, `2E`, `2F`, `31`, `34` to `37`, `3B`, `3D`, `85`, any coding, programming or actuator function, and any free-form frame.
   - Adding or changing a request needs review and a new checksum.
4. **Long replies.** After a module starts a long reply to the request just asked, the unit may send one flow-control frame (`30 00 05`: send all, 5 ms apart) to that module's own address. Nothing else in ISO-TP is transmitted.
   - A reply is at most **256 bytes**, from at most **8 modules** per request. A longer reply gets no flow control and is reported as cut off.
   - The sequence is checked; a damaged reply is rejected. Consecutive frames time out after 1 s and an exchange after 6 s.
5. **Pace and waiting.** One request open at a time, at least 100 ms apart. The unit listens for 1 s before its first request. A "please wait" reply (`NRC 0x78`) extends the wait by 5 s, and no exchange lasts more than 6 s.
6. **Independent physical transmit inhibit.** Unchanged and required:
   - The transceiver is silent by default at power-up, reset, brownout, rail loss, firmware hang and loss of the host.
   - A physical ARM switch and a hardware cut-off driven by a firmware heartbeat, not a software flag alone, must be proven to stop transmission within a limit the reviewer sets.
   - **This circuit is designed on paper only. It is not built or reviewed.**
7. **Fault behaviour.** A bus error, lost frame, failed transmit, released ARM switch or lost host silences the unit until the operator resets it. It never re-arms itself. A quiet host returns it to listen-only after 5 s.
8. **No repeat after an incomplete answer.** A request is incomplete if no module replies, if a module that asked to wait or started a long reply never finishes, if a module that answered this request earlier in the session does not, or if a matching reply arrives after the window has closed. The unit does not send that request again until the operator resets the session, and answers `BLOCKED AFTER TIMEOUT`; nothing is sent. The same request is never sent twice within 500 ms, so that a late reply can be seen. A reply carries no request number, so a later one from a module not seen before for this request cannot be told from a new one. The unit remembers 16 modules in a session; a request answered by one more is not repeated.
9. **Evidence.** Diagnostic exchanges and passive raw frames stay distinct sources with separate clocks. Vehicle support, bus speed and module identity are never assumed.

In active mode the unit also acknowledges other traffic on the bus, as every CAN node does. Only ARM off or listen-only mode is passive.

### Generic Bluetooth adapter route (CAR-40, CAR-43 to CAR-45)

A commercial ELM327-type adapter may also read a parked car. Its firmware cannot be inspected, so points 2, 4, 6 and 7 do not apply to it, and these limits apply instead:

10. **The app enforces the read table.** Only approved commands reach the port (with the one form in point 14), with their own local permission (`G3BluetoothRead`). Checking the adapter (`G3BluetoothAdapter`) allows only `ATZ`, `ATE0`, `ATI`, `ATRV` and `ATAT1`, none of which asks the car anything.
11. **What the adapter does by itself is not under control**, including its own flow control and wake behaviour. It stays unplugged when not in use.
12. **Repeats (owner decision D-14, an exception to point 8).** A live service `01` value that has already answered in this connection may be asked again after a clear `NO DATA`, and is dropped after 3 misses in a row. Never after a timeout, a damaged or empty reply or a bus error. A one-time read is never repeated.

    **Amendment (owner decision, 2026-12-25; replaced the same day by the revision below).** A live service `01` value that the car lists as supported, and that has not answered yet in this connection, may be asked **once** more after a clear `NO DATA`. A second miss drops it.

    **Revision (owner instruction, 2026-12-25; wording awaits owner review).** On a commercial adapter, for a live service `01` value that the car lists as supported:
    - the 3-miss `NO DATA` budget applies from the first request, not only after an answer;
    - after a damaged reply it may be asked again, up to 2 damaged replies in a row; the third drops it.

    Both counts start again after a good answer. A timeout or an empty reply still drops the value at once. Fault code reads, other one-time reads and values the car does not list are never repeated, and our own car reader is unchanged. The reason: the first real reading lost a listed value for its whole length through one miss.
13. **An adapter that restarts or warns about power** ends the session, because its settings are lost. "Please wait" without a later reply is not an answer.
14. **Reply count (CAR-51).** An approved service `01` current-value read in live polling (revision on the owner's instruction, 2026-12-25, wording awaits review; it was focus mode, 1 to 4 values, only) may be followed by `1` or `2`, the number of replies the adapter should wait for. The adapter consumes the digit, so the request on the car's bus is unchanged. It is off until the adapter in use has been measured (CAR-70). When on, it is used only after the same number of single-frame replies 3 times, is checked again every 20th time, and counts are forgotten on each new connection. Any counted reply that is not the same kind of answer as before drops the digit for that value until the next connection. Such a reply does not count against the value: it is asked the normal way in the next round. This is a narrow exception to point 12 (decision D-21); a timeout is not covered and still blocks the value. No other command takes a digit.

15. **Several values in one request (2026-12-26, asked for by the owner; wording awaits owner review).** Through a commercial adapter only, which always runs at CAN 500 kbit/s, 2 to 6 different service `01` live values may be asked in one request (`01 P1 … P6`, one CAN frame). Each value must be one the app polls, listed as supported by the car, of one fixed known length and of the same polling tier; "what do you support" items, other services and repeated items are refused by the policy and again at the last gate. No reply count is added. Our own reader never sends it: its read table does not hold it.
    - Each value in the reply is recorded as its own reply, with the module that gave it and one shared time. The reply is cut by known lengths; a reply that does not fit gives no value.
    - **The first request that is not answered cleanly and completely** (no data, a refusal, `?`, a damaged or cut-off reply, a value left out, or a timeout) ends shared requests until the next connection. It is kept as evidence and is not repeated. Its values are then asked one by one in the same round, and it does not count against any of them. **This repeats values after a timeout in a shared request, which point 8 and point 12 do not allow for a single request.**
    - **Pace.** Questions are spaced so that their frames use at most 5 % of a 500 kbit/s bus (135 bits a frame). When the typical reply takes more than twice as long as at the start, the app waits twice that time between questions, up to 1 s, until replies are quick again.

16. **The adapter's own voltage while reading (2026-12-26, asked for by the owner; wording awaits owner review).** A commercial adapter's read link may send `ATRV`, at the start of a recording and then about every 15 s. The adapter answers from its own measurement and sends nothing to the car. The answer is saved as evidence of its own kind, never as a module's reply. An adapter that does not answer is not asked again. Our own reader does not know the command and is never sent it. This widens point 10, which listed `ATRV` only for checking an adapter.

---

## Consequences

- **Benefits:**
  - The passive listener can never be turned into a transmitting device.
  - The same closed list is enforced by the host and again by the firmware.
  - Modules with more than two stored codes can report all of them.
- **Costs and constraints:**
  - The project now owns the electrical safety of a transmitting unit: its design, review and bench proof.
  - The unit transmits flow-control frames as well as requests.
  - A second firmware target and test set must be maintained.

---

## Open points for the reviewer

- The built car reader refuses a repeated request per request, not per module. A module that has never answered a request and replies more than 500 ms late can still be taken for the answer to a repeat (point 8).
- The generic Bluetooth adapter route judges a reply as a whole, so a module missing from it is not noticed there.
- The `SB14` offline model (`ActiveReadAllowlist`, three requests) is a separate, older list. Keep or retire it.
- Nobody is named to review the electrical design (2026-12-19). No unit goes near a vehicle until someone does.

---

## Validation

Acceptance before any physical `G3` work requires:
1. **Bounded Simulator-Only Acceptance Plan** (offline, against an invented car: the car reader's native and end-to-end tests; the `SB14` model below describes the behaviour first asked for, and see Open points):
   - **One outstanding operation at a time:** Response window remains open until deadline (`RequestOutstanding` refusal on overlap).
   - **Protocol-derived ceilings:** Fixed capacities (`MaxExchanges`, `MaxReplies`, `MaxRefusals`, `MaxRespondersPerWindow`, `MaxLoggedReplyBytes`, `MaxExtendedDeadline`) enforced without silent loss (`IsComplete == false` on exhaustion); unverified vehicle/protocol limits kept explicitly `Unknown`.
   - **Independent host and device refusal:** Host validator (`NotAllowlistedByHost`, `NoVerifiedDefinition`, `MultiFrameRefused`, `SupportNotDeclared`, `DeclaredUnsupported`, `UnknownResponder`, `InvalidDeadline`) and device/responder allowlist (`NotAllowlistedByResponder`) each independently reject unauthorized operations.
   - **Timeout and correlation poisoning:** Deadline expiry transitions exchange to `Timeout`, poisons `(Responder, Service, Parameter)` and `(Responder, Service)` (`PoisonedAfterTimeout`), enforces optional `QuietPeriod`, and bounds `NRC 0x78` extensions by `MaxExtendedDeadline`.
   - **Loss of host:** Simulated host disconnect / stalled sink triggers device deadline expiry, immediate transition to TX-inhibited idle, no auto-rearm, preserved committed prefix, and explicit unknown tail.
   - **Manual recovery only:** Recovery from timeout poisoning or fault requires explicit operator `Resynchronise()` / manual re-authorization; automatic retry or auto-reconnect is prohibited.
2. **Mandatory Tabletop Blocking Checks:** Unknown protocol, undocumented limits, invalid identity, unsafe/write operation (anything in the prohibited list above), absent commercial reference, read-table checksum mismatch, or unsuccessful TX-inhibit cutoff each evaluate immediately to **`BLOCKED`**.

---

## Reconsideration trigger

- Verified `OVL-009` EWD and private vehicle applicability dossier establishing exact Classical CAN protocol, bit rate, gateway policy, and ECU support.
- Independent human electrical and safety review of the dedicated active unit's schematic, or its rejection, which would return the choice to Option A.
- A new request type, a longer reply limit or any change to what is transmitted.

---

## Sign-Off and Acceptance Ledger (reviewer rows strictly blank)

| Role | Scope | Name | Date | Status |
|---|---|---|---|---|
| **Lead Automotive Electronics Reviewer** | Electrical isolation, physical TX-inhibit interlock, startup/fault defaults | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Safety & Hardware Verification Reviewer** | Simulator acceptance evidence, cutoff/fault-injection proof, commercial reference comparison | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | ADR `0004` acceptance & architecture choice | Repository owner (in chat) | 2026-12-19 | **`ACCEPTED`** (dedicated ESP32-S3 unit) |

## Revision note: routes in use (2026-12-25, for owner review)

The commercial-adapter section was written for a classic Bluetooth serial adapter. The same read table and rules (points 8 to 14) are now also used by the USB OBD-II adapter route and the Bluetooth LE (GATT) route. This note records that; it does not accept or change any gate, and every physical gate stays unpassed.

## Revision note: J2534 Pass-Thru route (2026-12-26, asked for by the owner; awaits owner review)

A third commercial route: a SAE J2534-1 04.04 interface through its maker's 64-bit driver, in the car build only. It uses the same read table and the generic-adapter rules (points 8 to 16), with these differences:

- The app, not the adapter, builds each request. A byte-level gate allows only an approved read, to the functional address, on ISO 15765 500 kbit/s (11-bit or 29-bit), ISO 9141-2 or ISO 14230-4.
- **K-line is new.** It is not a protocol this ADR covered: it adds a wake-up (5-baud to address `33`, or the fast `81` StartCommunication) sent with the first question. No car profile selects it, so the app cannot use it yet. Accepting or removing it is the owner's decision. Fault-code services are refused on K-line until their replies can be decoded.
- The permission is bound to the SHA-256 of the driver DLL, because an interface gives no identity before its driver is loaded.
- The voltage in point 16 is read with `READ_VBATT`.

This note records the route. It does not accept the ADR, and it accepts or changes no gate; every physical gate stays unpassed.

## Revision note: reads of other modules, gate G4 (2026-12-26, awaits owner review)

Nothing here is accepted. It records what the code now does so that the owner can decide.

- A new open scope `G4EnhancedRead` (car build only, J2534 role) is separate from every `G3` scope. No button grants it.
- `EnhancedReadExecutor` sends only `0x19`, `0x21` and `0x22` reads that an applicable vehicle definition (level 2 or higher) names, checked again on the bytes before sending. No screen or command calls it.
- Hard exclusions: airbag (`0x780`, Honda `0x53`) and the Honda multi-purpose camera (`0xB0`). The VIN identifiers `F190` and `F802` are refused.
- Extended addressing uses the J2534 flag `0x80` (`ISO15765_ADDR_TYPE`). It has not been tried on a real interface.
- Gate `G4` stays unpassed.

## Revision note: gate G4 reads through an ELM327 adapter (2026-12-28, awaits owner review)

Nothing here is accepted. It records what the code now does so that the owner can decide.

- Two open scopes, `G4BleEnhancedRead` (Bluetooth LE) and `G4UsbObdEnhancedRead` (USB OBD-II), car build only. No `G3` scope covers them and no button grants them.
- A separate gate (`ElmEnhancedCommandGate`) and executor (`ElmEnhancedReadExecutor`). The `G3` gate and points 8 to 16 are unchanged. No screen or command calls the executor.
- The host chooses the module address here, from a validated target. Point 3 says the host never supplies a CAN address; this route does, for the read services above only.
- Fault codes of a module (`19 02 FF`, `19 04`, `19 06`) may be read at an allowed address that no definition names, except behind a `0x750` gateway.
- Offline and synthetic tests only. ELM327 flow control with extended addressing is unverified. Gates `G1` to `G5` stay unpassed.
