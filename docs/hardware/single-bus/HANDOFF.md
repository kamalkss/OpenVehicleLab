# OpenVehicleLab · Continue the single-bus implementation

[Overview](README.md) · [Task graph](PLAN.md) · [Safety](SAFETY_CASE.md) · [Verification history](VERIFICATION.md)

**Working target** — one ESP32-S3, one Adafruit CAN Pal and the Windows WPF application over native USB. Keep the existing boards for development. No purchase is assumed. The proposed vehicle interface still needs electrical review. The first usable demonstration runs entirely offline.

## Baseline and owner boundaries

GitHub main was [753181c](https://github.com/kamalkss/OpenVehicleLab/commit/753181c51774367dc1e46a9801ad0c4f0e71cd09) when this revision was prepared. The local plan was drafted against 2c8f79a. Review the actual checkout before each task. If the receiving branch lacks PR #40 or #41, reconcile its changes before starting the diagnostic tasks. Preserve owner work and the original historical verification results. The document bundle contains proposals only.

G0 is accepted. G1–G5 remain unpassed. The G1 checkpoint still lacks item 16 approval. No permission to open a port, flash, power a bench, transmit, connect a vehicle, purchase or publish is conveyed by these files. A successful software task leaves the gates unchanged.

## What the reference scanner changes

The [How2Electronics article](https://how2electronics.com/diy-esp32-can-bus-obd-ii-scanner-with-ble-android-app/) describes an ESP32-S3 scanner tested by its author on a BMW X1. The author used active Mode 01 requests to discover and poll supported parameters. The report is useful design evidence, with no demonstrated applicability to the UK 2011 Lexus IS250. The schematic supplied for review appears to share ground. No electrical isolation certification or verified transient test results were available.

| Reference design | OpenVehicleLab decision | Verification before relying on it |
|---|---|---|
| SN65HVD233 transceiver and S3 TWAI | Evaluate the existing TJA1051T/3 CAN Pal in the same functional role. No second transceiver in the vehicle unit | Verify the exact board revision, logic supply, charge pump, silent state, boot behaviour and independent TX inhibition |
| Vehicle supply, fuse, polarity protection and buck converter | Keep vehicle power out of the initial host-powered design. Maintain isolation through the proposed bus-side supply | Review all ground and debug paths, loading and fault states. Do not apply vehicle battery voltage to development-board power inputs |
| NUP2105LT1G protection and omitted vehicle termination | Treat that TVS as a design example. Inventory protection already fitted. Require a vehicle design with no added termination | Check clamping, capacitance, return path, transient ratings, unpowered loading and inaccessible termination. A TVS provides no isolation |
| CP2104 and BLE Android dashboard | Use existing native USB binary link to Windows. UART is reserved for logs. No BLE requirement | Fake fragmented streams, cancellation, re-enumeration and later independently approved bench tests |
| Diagnostic requests and decoded values | Simulate per-ECU discovery first. Keep passive capture incapable of requesting data | Validate supported, unknown, conflicting and failed outcomes. Physical diagnostics require a new approved active design and G3 review |

[Adafruit pinout](https://learn.adafruit.com/adafruit-can-pal/pinouts) documents silent mode and selectable termination. [Espressif TWAI modes](https://docs.espressif.com/projects/esp-idf/en/v5.2.7/esp32s3/api-reference/peripherals/twai.html) explain why listen-only cannot solicit responses. Retain the independent G1 traffic source and observer requirement. A successful demonstration in the article cannot substitute for that evidence. Do not copy its firmware, PCB files or app into the repository.

## Implementation order and proof

1. **Windows first.** [SB07](tasks/SB07.md) opens a synthetic SQLite session, shows raw frames and navigates to the same append index. [SB09](tasks/SB09.md) adds the generator counter. Both work with the physical button locked.
2. **Diagnostic demonstration.** [SB14](tasks/SB14.md) → [SB17](tasks/SB17.md) → [SB18](tasks/SB18.md) → [SB19](tasks/SB19.md). Display RPM, coolant, fault context and explicit missing data from a scripted ECU. Use this to validate the Windows experience without implying physical acquisition.
3. **Firmware in parallel when separately assigned.** SB01 needs an exact board schematic and a physically disconnected output assignment compatible with the SDK. If unavailable, leave the guard intact. SB02–06 cover lifecycle, telemetry, denial and manifest checks. SB08, SB10 and SB15 bring the same workflow to Windows with fake endpoints.
4. **Hardware decisions.** SB11–13 establish the protection review and bench and passive vehicle decision packets. SB16 needs independently validated broadcast definitions. SB20 evaluates an active reader design only. Neither passive testing nor this handoff authorizes any transmission.

## Synthetic test matrix

| Input | Expected result |
|---|---|
| Standard and extended IDs both numerically 0x100 | Separate rows and original bytes, with IDE preserved |
| Three samples at 0, 10,000 and 20,000 ticks on a 1 MHz segment | 100 Hz observed. A segment reset breaks the calculation |
| ECU A supports RPM, ECU B declares it unsupported | Two capability rows. A positive from B creates Conflict. Unknown responder remains separate |
| A replies 41 0C 0F A0 and 41 05 7D to matching requests | 1,000 rpm and 85 °C. Zero RPM remains a valid value |
| Truncated engine speed, late reply, wrong responder or timeout | Preserve reason and source context. No numeric sample for the failed exchange |
| Valid data with adapter error | PartialWithAdapterError stays visible. Exclude from AN1 by default |
| Same DTC in two ECUs, freeze frame for only one | Separate fault identities. Link only the matching ECU and frame |
| USB loss before terminal or a changed boot | Keep committed prefix, unknown tail and no automatic restart |

## PR #40 and #41 compatibility

Follow [ADR 0003](https://github.com/kamalkss/OpenVehicleLab/blob/753181c51774367dc1e46a9801ad0c4f0e71cd09/docs/adr/0003-rt1-exchange-timing-and-partial-adapter-errors.md). Reuse ResponderId, SignalChannelId, ParameterCapabilityView and CapabilityEvidenceClassifier. Keep raw CAN keys independent of named ECU identity. ParameterCapabilityView lacks append references, so carry them separately from the source record. Never fabricate a reference for a preview.

For ELM exchanges preserve write-complete t2 and reply-complete t4 in memory. Nominal time is t4. Record the ADR half-width (t4−t2)/2 separately and retain both endpoints. It is not a guaranteed symmetric error bound around t4. Passive CAN dequeue time has different semantics. Discovery and error transcripts must not inflate CommittedObservationCount. PR #41 already persists failed exchanges through EvidenceEvent and RecordKind.EvidenceRecord. DiagnosticSessionReplay defaults includePartialAdapterErrors to false. Check successful discovery separately before assuming every discovery path uses this record kind. Persisting additional record kinds or v2 timing needs a separate decision. Where current storage cannot represent a distinction, show unavailable on replay and leave the format unchanged.

## First implementation prompt

> After owner authorization, implement SB07 only from docs/hardware/single-bus/tasks/SB07.md. Inspect git status, SHA, SDK, AGENTS.md and the current desktop and storage contracts. Preserve owner changes. Build a synthetic CAN SQLite fixture and a bounded read-only WPF frame view using the existing visual style. Prove exact append navigation, separation of standard and extended IDs, RTR handling, gap and reset behaviour, cancellation, digest parity and zero physical composition. Keep physical mode locked. Run the applicable offline tests and report commands, counts, failures and limitations. Stop before SB08 or any hardware action.

For implementation on a checkout with a current native producer, use the repository's locked restore and Release build. Run the relevant solution tests with the verified producer path as described in [verification](VERIFICATION.md). Recheck commands against the receiving commit. The earlier 631-test result is historical.
