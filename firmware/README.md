# Firmware (`OVL-006` / `OVL-006H-A`, Software-Only Build Track)

Contains:
- `firmware/protocol/` (`ovl_wire`): Portable zero-heap C++17 `OVL-WIRE-1` codec, incremental parser, unit/fuzz tests, and host fixture tool.
- `firmware/app/capture/` (`ovl_firmware_capture`): Target-independent one-shot synthetic capture session, fixed-size `OVL-SYNTHETIC-CONTROL-1` trigger gate, and host-native tests linking `ovl_wire`.
- `firmware/esp32s3_synthetic/`: Minimal **ESP-IDF `v5.4.5`** `esp32s3` target build reusing `ovl_wire` and `ovl_firmware_capture` cleanly without copying code.

**Safety boundary:** The OVL-006H-B task authorizes software changes and read-only Windows device enumeration; this does not authorize opening a physical COM port, flashing, CAN peripherals, or vehicle connection. Exact owner N16R16 PCB revision, pinout, and USB routing remain unverified. The physical USB experiment requires its separate owner confirmation checkpoint. All physical safety gates (`G1`–`G5`) remain unpassed. See [docs/contracts/SYNTHETIC_CONTROL.md](../docs/contracts/SYNTHETIC_CONTROL.md), [docs/tasks/OVL-006H-A.md](../docs/tasks/OVL-006H-A.md), [docs/tasks/OVL-006H-B.md](../docs/tasks/OVL-006H-B.md), and [docs/SAFETY.md](../docs/SAFETY.md).
