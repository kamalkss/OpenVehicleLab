# The 12 bench tests: what the PC shows, and what it cannot

- **Verified offline against PC simulator; physical board qualification (`G1`–`G3`) remains unpassed.**
- Tests: `tests/OpenVehicleLab.Adapters.Wire.Tests/BenchQualificationMatrixTests.cs`. List: [section 7.1 of the vehicle plan](../../agents/REAL_VEHICLE_PLAN.md).
- They run the real app code and the real `car_reader` firmware logic against the invented `pretend_car`, all on one PC. No port is opened.
- The simulator writes its own log of every start, stop and frame at the bus. The tests read that log instead of trusting the reader's report.

| # | Tests | What the PC shows | Still needs real boards |
|---|---|---|---|
| 1 | `T01_…` (3 cases) | With ARM off, or in the listen-only build, all 681 requests are refused and the CAN controller never leaves listen-only. Releasing ARM stops it | **Logic analyser:** power-up, reset, flash, crash; no acknowledgements |
| 2 | `T02_…` (3) | All 681 requests give exactly one frame with the expected address, length and bytes, for the Lexus and the CR-V. **The Civic is blocked in the app**, so it can send nothing | **Logic analyser or third CAN device:** the same frames on the wire. The Civic cannot be tested until its protocol is confirmed |
| 3 | `T03_…` | Text sent straight to the firmware, around every app check, is refused, including the VIN request, clearing and programming | Same test over real USB |
| 4 | `T04_…` (2) | A different table checksum stops the connection before the CAN controller starts | Two really different builds |
| 5 | `T05_…` (2) | 11 values match hand-worked results, 11-bit and 29-bit | Same values from the second board, seen on screen |
| 6 | `T06_…` (10) | 0, 1, 2, 3 and 20 engine codes, right module. **The pretend gearbox always answers "no codes"**, so codes from two modules at once are shown only with typed-in replies (test 8) | Codes from two boards or a richer pretend car |
| 7 | `T07_…` (11) | Silence, refusal, waiting, late and damaged replies are never zero and never "no faults" | Same faults with real timing |
| 8 | `T08_…` (2) | Two long replies arriving together are not mixed. **Requests to `750` are CAR-21, which is not built**; they are refused | All of it, once CAR-21 exists |
| 9 | `T09_…` (4) | After a USB pull or a hang nothing more is sent and the recording is marked incomplete. An idle PC returns the reader to listen-only after 5 s. The saved data of a killed app: `CrashRecoveryAndOwnershipTests` | **Oscilloscope:** the cut-off time after a real hang, and silence after a real USB pull |
| 10 | `T10_…` (2) | Bus errors while listening stop the connection; nothing is sent. The simulator only counts errors, it has no real bit timing | A bus really running at another speed |
| 11 | `T11_…` | A short burst: 120 rounds of requests during heavy traffic, no frame lost | **One hour**, with real USB, memory and heat |
| 12 | `T12_…` | 20 connect, record and stop cycles, all complete | 20 cycles with real USB |

The simulator's clock runs faster than real time in many tests. They therefore say nothing about real timing.
