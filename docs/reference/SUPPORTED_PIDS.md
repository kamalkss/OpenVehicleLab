# Supported Standardized OBD-II PIDs (Offline Software Decoders)

Catalog version: `ObdPidCatalog.DefinitionVersion = "2.1"` (`ovl.obd.pid.j1979` + specialized multi-field decoders).
All definitions follow SAE J1979 / ISO 15031-5 scaling and byte order for Service `01` (current) and Service `02` (freeze-frame), preserving `Unsupported` vs `Supported (Undecoded)` vs `Missing` vs `Valid(0)`.

## 1. Single-Value Numeric PIDs (`ObdPidCatalog`)

| PID | Signal ID | Kind | Bytes | Formula | Unit | Precision |
|---|---|---|---|---|---|---|
| `0x04` | `obd.calculated_engine_load` | ECU Calculated | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x05` | `obd.coolant_temp` | Physical Sensor | 1 | `A - 40` | `degC` | Exact `1` |
| `0x06` | `obd.short_term_fuel_trim_bank1` | ECU Calculated | 1 | `(A - 128) * 100 / 128` | `%` | Exact `10^-5` |
| `0x07` | `obd.long_term_fuel_trim_bank1` | ECU Calculated | 1 | `(A - 128) * 100 / 128` | `%` | Exact `10^-5` |
| `0x08` | `obd.short_term_fuel_trim_bank2` | ECU Calculated | 1 | `(A - 128) * 100 / 128` | `%` | Exact `10^-5` |
| `0x09` | `obd.long_term_fuel_trim_bank2` | ECU Calculated | 1 | `(A - 128) * 100 / 128` | `%` | Exact `10^-5` |
| `0x0A` | `obd.fuel_pressure` | Physical Sensor | 1 | `3 * A` (gauge) | `kPa` | Exact `1` |
| `0x0B` | `obd.intake_manifold_abs_pressure` | Physical Sensor | 1 | `A` (absolute) | `kPa` | Exact `1` |
| `0x0C` | `obd.engine_speed` | ECU Calculated | 2 | `((A * 256) + B) / 4` | `rpm` | Exact `0.01` |
| `0x0D` | `obd.vehicle_speed` | ECU Calculated | 1 | `A` | `km/h` | Exact `1` |
| `0x0E` | `obd.timing_advance` | ECU Calculated | 1 | `(A / 2) - 64` (BTDC) | `deg` | Exact `0.1` |
| `0x0F` | `obd.intake_air_temp` | Physical Sensor | 1 | `A - 40` | `degC` | Exact `1` |
| `0x10` | `obd.maf_air_flow` | Physical Sensor | 2 | `((A * 256) + B) / 100` | `g/s` | Exact `0.01` |
| `0x11` | `obd.throttle_position` | Actuator Feedback | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x1F` | `obd.engine_run_time` | ECU Calculated | 2 | `(A * 256) + B` | `s` | Exact `1` |
| `0x21` | `obd.distance_with_mil_on` | ECU Calculated | 2 | `(A * 256) + B` | `km` | Exact `1` |
| `0x22` | `obd.fuel_rail_pressure_relative` | Physical Sensor | 2 | `((A * 256) + B) * 0.079` | `kPa` | Exact `0.001` |
| `0x23` | `obd.fuel_rail_gauge_pressure` | Physical Sensor | 2 | `((A * 256) + B) * 10` | `kPa` | Exact `1` |
| `0x2E` | `obd.commanded_evap_purge` | Actuator Feedback | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x30` | `obd.warmups_since_codes_cleared` | ECU Calculated | 1 | `A` | `count` | Exact `1` |
| `0x31` | `obd.distance_since_codes_cleared` | ECU Calculated | 2 | `(A * 256) + B` | `km` | Exact `1` |
| `0x33` | `obd.barometric_pressure` | Physical Sensor | 1 | `A` (absolute) | `kPa` | Exact `1` |
| `0x3C` | `obd.catalyst_temp_bank1_sensor1` | Physical Sensor | 2 | `(((A * 256) + B) / 10) - 40` | `degC` | Exact `0.1` |
| `0x3D` | `obd.catalyst_temp_bank2_sensor1` | Physical Sensor | 2 | `(((A * 256) + B) / 10) - 40` | `degC` | Exact `0.1` |
| `0x42` | `obd.control_module_voltage` | Physical Sensor | 2 | `((A * 256) + B) / 1000` | `V` | Exact `0.001` |
| `0x44` | `obd.commanded_air_fuel_equiv_ratio` | ECU Calculated | 2 | `((A * 256) + B) * 2 / 65536` | `lambda` | Rounded `0.0001` |
| `0x45` | `obd.relative_throttle_position` | Actuator Feedback | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x46` | `obd.ambient_air_temp` | Physical Sensor | 1 | `A - 40` | `degC` | Exact `1` |
| `0x47` | `obd.absolute_throttle_position_b` | Actuator Feedback | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x49` | `obd.accelerator_pedal_position_d` | Physical Sensor | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x4A` | `obd.accelerator_pedal_position_e` | Physical Sensor | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x4C` | `obd.commanded_throttle_actuator` | Actuator Feedback | 1 | `A * 100 / 255` | `%` | Rounded `0.01%` |
| `0x4D` | `obd.time_run_with_mil_on` | ECU Calculated | 2 | `(A * 256) + B` | `min` | Exact `1` |
| `0x4E` | `obd.time_since_codes_cleared` | ECU Calculated | 2 | `(A * 256) + B` | `min` | Exact `1` |
| `0x5C` | `obd.engine_oil_temp` | Physical Sensor | 1 | `A - 40` | `degC` | Exact `1` |

## 2. Multi-Field & Specialized Decoders

- **Support Bitmaps (`0x00`, `0x20`, `0x40`, `0x60`, `0x80`, `0xA0`, `0xC0`):** Per-ECU, per-service bitmasks via `ObdCapabilityTracker`.
- **Service 01 PID `0x01` (`ObdMonitorStatus`):** MIL lamp state, confirmed DTC count, compression vs spark ignition indicator, readiness bit flags.
- **Service 02 PID `0x02` (`ObdPidDecoder.TryDecodeFreezeFrameDtc`):** Freeze-frame triggering DTC word per `(named ECU, frame)`.
- **Service 01/02 PID `0x03` (`ObdFuelSystemStatus`):** Dual fuel-system bitmask states (A = System 1, B = System 2); rejects reserved/multi-bit values without flattening into a scalar.
- **Service 01/02 PIDs `0x24`–`0x2B` & `0x34`–`0x3B` (`ObdOxygenSensorReading`):** Wideband O2/AFR equivalence ratio (`2/65536`, rounded `10^-4`) paired with sensor voltage (`8/65536`, rounded `10^-4 V`) or current (`(CD/256)-128`, rounded `10^-3 mA`).
  - *Note:* Narrowband O2 (`0x14`–`0x1B`, voltage + STFT or `0xFF` unused marker) is implemented and unit-tested directly in `ObdOxygenSensorReading.TryParse`, while `OfflineDiagnosticInvestigator` currently preserves PID `0x14`'s `Supported (Undecoded)` behaviour in `DecodedMeasurements` for backward compatibility with `ovl.synthetic.diagnostics.v1`.
- **Service 06 (`ObdMonitorTestResult`):** Preserves MID, TID, UASID, and 16-bit raw test/min/max values without inventing unverified UASID scaling.

## 3. Known Limitations

- Vehicle applicability of any PID depends on actual ECU support discovered from the vehicle; unsupported parameters never default to `0`.
- Dual-bank numbering (`0x24`–`0x2B`, `0x34`–`0x3B`) follows conventional dual-bank ordering (`Slots 1–4 = B1`, `5–8 = B2`), which varies on some OEM powertrains (verify against OEM TechDoc before diagnosing cylinder banks).
- Manufacturer-specific UDS (`0x22`) DIDs and active bus commands are not implemented or authorized in offline mode.
