# Hardware delta review

[Plan](README.md) · [Tasks](PLAN.md) · [Results](VERIFICATION.md). Line references use 2c8f79a. Findings below are scoped to the new hardware path. Severity is engineering judgment. Static confirmation concerns code behaviour only.

## H1 · High · confirmed configuration conflict · SB01

[InstallAndStartListenOnlyTwai](../../../firmware/esp32s3_passive_can/main/app_main.cpp#L220) passes TWAI_IO_UNUSED as the first argument of TWAI_GENERAL_CONFIG_DEFAULT. The pinned candidate [ESP-IDF v5.4.5 header lines 29–45 and 80](https://github.com/espressif/esp-idf/blob/v5.4.5/components/driver/twai/include/driver/twai.h#L29-L80) assigns that argument to tx_io and defines the sentinel as −1. The [installer at line 443](https://github.com/espressif/esp-idf/blob/v5.4.5/components/driver/twai/twai.c#L438-L445) requires a [valid output GPIO](https://github.com/espressif/esp-idf/blob/v5.4.5/components/esp_driver_gpio/include/driver/gpio.h#L28) even for listen-only. The installed 5.2.7 tree has the same test at driver/twai/twai.c:393.

Substitute −1 into the nonnegative predicate. Installation returns ESP_ERR_INVALID_ARG before TWAI starts. [check-no-tx.ps1](../../../tools/check-no-tx.ps1#L53) currently enforces this incompatible spelling. Its successful run illustrates the test gap. No target runtime was observed. Preserve the physical disconnect and listen-only invariant. Reject any fix that connects an output to the transceiver or disables the guard. See [SB01](tasks/SB01.md) for alternatives and prerequisites.

## H2 · High · confirmed ordering, loss risk unmeasured · SB02–03

In [app_main.cpp:306–329](../../../firmware/esp32s3_passive_can/main/app_main.cpp#L306), Start emits Hello before driver install. Installation failure resets without a terminal error. StatusPing only pumps while active. [PumpAvailable](../../../firmware/app/capture/src/passive_can_session.cpp#L226) can flush without a heartbeat being due. The [control contract](../../contracts/CAPTURE_CONTROL_V2.md) promises status. A host can mistake silence for an idle device. Inject installation failure after Hello and ping before one second. Require a bounded, explicit failure or response and no successful capture.

At stop, counters are read **before** producer shutdown. [Lines 153–213](../../../firmware/esp32s3_passive_can/main/app_main.cpp#L153) return zero-initialized counters on status failure, ignore non-timeout receive failures, and end a bounded wait without checking that the worker exited. The driver queue can contain unread frames. Stop ignores the session result. A loss between snapshot and shutdown could disappear from the closing totals. Simulate a late frame, failed status read and worker that misses its deadline. Require a defined cutoff, acknowledged quiescence and incomplete evidence on ambiguity. Do not reset shared state underneath a worker.

## H3 · High · confirmed validation gaps · SB04

[WireSessionValidator:404–487](../../../src/OpenVehicleLab.Adapters.Wire/WireSessionValidator.cs#L404) accepts the reported bus into the envelope. [CanBenchAcquisitionWorkflow:41–64](../../../src/OpenVehicleLab.Cli/Commands/CanBenchAcquisitionWorkflow.cs#L41) records the requested bus/rate in scenario text without binding it to an expected frame bus. A valid bus 2 frame can appear in a bus 1 request. The heartbeat handler sums missed and overrun counters before checking monotonicity. A change from (4,0) to (0,4) passes that check. Bus error count is on [the wire](../../contracts/WIRE.md#L112) but absent from this decision. Presence of a terminal message alone does not prove an error-free bench run. Require per-field validation, explicit final telemetry and a distinct bench verdict. Preserve compatibility for other session types.

## H4 · High · confirmed permission coverage gap · SB05–06

[AcquireCanCommand:127–175](../../../src/OpenVehicleLab.Cli/Commands/AcquireCanCommand.cs#L127) checks port enumeration, then opens before checking buffered input. The [older synthetic command](../../../src/OpenVehicleLab.Cli/Commands/AcquireCommand.cs) also owns a physical port. A disabled desktop button and an explicit port name do not enforce approval in the CLI. Test with a fake factory that counts calls. Denied requests must never construct or open a transport.

[flash-bench.ps1:66–93](../../../tools/flash-bench.ps1#L66) checks sign-off for write, while identification and backup can construct operations without it. Backup assumes 16 MiB even for an unverified second board. The write loop verifies hashes of listed artifacts but accepts a nonempty subset. The self-test even constructs an app-only example. [hw-preflight.ps1](../../../tools/hw-preflight.ps1) references a build-firmware.ps1 absent from tracked tools. Resolve the approval sequence and artifact set before use. No live command was exercised.

## H5 · Medium · confirmed fidelity limitations · SB03, SB07–09

The [receive task](../../../firmware/esp32s3_passive_can/main/app_main.cpp#L164) timestamps after dequeue and clips DLC above eight. [Emission](../../../firmware/app/capture/src/passive_can_session.cpp#L268) raises older ticks to the previous emitted tick. A heartbeat overtaking a queued frame can hide its original time. Reproduce with an earlier frame published after heartbeat sampling. Never infer exact bus timing or measured zero jitter. Separate acquisition ticks from serialization order or explicitly flag timing uncertainty. Reject unsupported DLC with a recorded reason.

[DiagnosticSessionReplay:94–150](../../../src/OpenVehicleLab.Core/Diagnostics/DiagnosticSessionReplay.cs#L94) handles UDS and OBD application envelopes and skips other raw formats. [CanRawEnvelopeV1](../../../src/OpenVehicleLab.Core/Diagnostics/CanRawEnvelopeV1.cs) already retains bus, identifier, flags, DLC and bytes. [MainWindow.xaml:74](../../../src/OpenVehicleLab.Desktop/MainWindow.xaml#L74) locks physical mode. Raw recording is a useful foundation. There is currently no corresponding end-to-end WPF CAN signal path. Treat this as a feature gap. A successful generic digest cannot verify a decoded sensor.

## H6 · Medium · suspected responsiveness risk · SB03, SB10

The pump consumes until the ring is empty. Slow USB writes while a producer continuously refills it can postpone the next command poll. A bounded ring limits memory, not service latency. Hold the fake sink just below producer rate, request Stop, measure maximum time to service control and account for overflow. A frame/time quantum and a separate bounded final drain are preferable to a larger queue if the test reproduces starvation.
