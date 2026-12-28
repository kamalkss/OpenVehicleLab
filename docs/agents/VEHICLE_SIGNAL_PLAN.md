# Signal plan: what we read from each car, and how we prove it

- **Status:** Proposal, 2026-12-18. Detail for phase 4 of the [real-vehicle plan](REAL_VEHICLE_PLAN.md). It authorizes no flashing, transmission or vehicle connection.
- **Input:** the owner's IS250 and Civic research notes, checked against this repository and public sources.
- **Rule:** read, never write. No Techstream or Honda dealer tool.

## 1. What the research changed

### 1.1 New facts

| Finding | Source | Effect |
|---|---|---|
| **IS250 2005-2013:** CAN on pins 6 and 14, 500 kbit/s. Pedal, brake, RPM, gear, speed, steering angle and four wheel speeds are available by listening | Racelogic; AiM agrees on the pins | Listening gives real data, not only a connection check |
| **CR-V 2012-2016:** same pins and speed. The same kinds of signals, plus throttle and driver seat belt | Racelogic | Same |
| **Civic 2005-2011:** same pins and speed. Speed, three wheel speeds and yaw rate | Racelogic; AiM agrees on the pins for 2006-2011 | The Civic is now likely to work with the CAN Pal |
| Every 2006-2014 Civic has both CAN and K-line at the socket | Honda service document, US market | Some Civic modules may still be K-line only |
| 2011 IS: engine, steering, airbag, skid control, yaw and steering-angle units are on CAN. Climate, tyre pressure, parking sensors, meter, doors and body units are on BEAN, behind a gateway | A page that appears to be from Toyota's IS350/250 new-features book, found on an owners' forum | Body data is much harder than engine data |

Both logger makers say that not every signal is present on every variant. None of this has been checked on your cars.

### 1.2 Research points we do not follow

| Research says | We do | Why |
|---|---|---|
| Use Techstream or HDS as the reference | Use standard values, the dashboard, a handheld reader and known physical states (section 3) | You ruled out dealer tools |
| Read RPM, wheel speeds, steering and yaw at 10-20 Hz each | Take fast signals from broadcasts. Requests start at 10 per second **in total** | Asking for all of them would exceed our limit |
| Give AI a live-data tool | AI reads finished recordings only | Your rule; no route from AI to the car |
| Use service `09` in full | Calibration ID only | Other parts include the VIN, which we never request |
| About 335 signals on the IS250, 375 on the Civic | No target number | The notes themselves call these estimates or catalogue entries. We count only what a car has answered |
| Start on machine learning once data flows | Rules, then statistics, then perhaps a 1D CNN (section 5) | There is no labelled data yet |

**Not reviewed:** the Civic Excel workbook. Only its summary was in the notes.

## 2. What to expect, system by system

**Routes:** **A** standard request, **B** listening to broadcasts, **C** Toyota or Honda read request, **-** no known route.

| System | Useful values | IS250 | CR-V | Civic |
|---|---|---|---|---|
| Engine | RPM, load, temperatures, airflow, trims, timing, oxygen sensors, voltage | A | A | A |
| Engine faults | Stored, pending and permanent codes, freeze frame | A | A | A |
| Misfire count per cylinder | Last and current drive cycles | A (service `06`), if supported | Same | Same |
| High-pressure fuel | Rail pressure | A, if supported | A, if supported | Probably not relevant |
| Driver inputs | Pedal, brake, steering angle | B | B | Not listed |
| Wheel speeds | Each wheel | B | B | B, three listed |
| Yaw rate | Turning rate | C | C | B |
| Gear | Current gear | B | B | Not listed by Racelogic |
| Gearbox | Fluid temperature, turbine speed, lock-up | C, through the engine unit | C | C |
| Brakes and stability | Module faults, sensor values | C | C | C, may be K-line |
| Power steering | Torque, motor current | C | C | C, may be K-line |
| Climate, tyre pressure, parking, doors, meter | Temperatures, pressures, switches | C through the gateway; may not be possible | Unknown | Unknown |
| Airbag | Fault codes only | Last, own decision | Last, own decision | Last, own decision |

- The new-features page shows no separate gearbox unit on the IS250 network. That supports the research: gearbox values should come from the engine unit.
- Public formulas for Toyota fluid temperature (`2182`, `21D9`) **disagree with each other** and come from other models. They are leads, not definitions.
- Fault codes outside the engine need a confirmed read request for each module. **I have not found one for these cars.**

## 3. Proving a signal without a dealer tool

Racelogic and AiM show that the signals exist. They do not publish the message IDs, and their data files are not ours to copy. We find the IDs ourselves.

**The key idea: standard requests are our reference.** The car tells us its RPM in a published format. We record the broadcasts at the same moment and look for the message that moves in the same way.

1. Record all broadcasts and a few standard values together, stamped by the same ESP32 clock.
2. Do one planned action at a time, with a written start and stop.
3. The app ranks message fields by how well they follow the reference.
4. You choose a candidate. It starts as "unconfirmed".
5. Repeat on another day. It becomes "cross-checked" only if the second recording agrees.

| Signal | Action, parked | Reference |
|---|---|---|
| RPM | Idle, then two steady higher speeds | `010C` |
| Pedal | Press slowly, ignition on, engine off | `0149` or `0111` |
| Brake | Five presses | The written times |
| Steering angle | Centre, left, right | The written steps |
| Coolant temperature | Warm-up from cold | `0105` |
| Gear | P, R, N, D with the foot brake held. **Only if the reviewer accepts it** | Gear display |
| Wheel speeds, yaw | **Not possible while parked** | Needs decision D-8 |

Protection against false matches:

- The action must change the signal at least three times.
- A field that also follows a different action is rejected.
- Counters and checksums are found first and excluded.
- Ranking is a suggestion. The app never promotes a signal by itself.

The same method works for Toyota and Honda read requests. Each one is reviewed and sent once, never as a range or sweep.

## 4. Work packages

These continue the numbering in the main plan. S, M and L mean the same as there.

### 4.1 Can be built now, without hardware

| ID | Work | Size | Done when |
|---|---|---|---|
| **CAR-25** | Read table version 2: more standard values | M | See 4.2 |
| **CAR-26** | Services `06` and calibration ID | M | Per-cylinder misfire results from the pretend car show with the right cylinder; a VIN request fails the build |
| **CAR-27** | Record broadcasts and replies together | L | See 4.3 |
| **CAR-28** | Signal finder, as in section 3 | L | Finds planted signals in synthetic traffic and reports none where none exist |
| **CAR-29** | One signal definition format for requests and broadcasts | M | See 4.4 |
| **CAR-30** | Calculated values | S | Each shows its inputs and gives no value if one is missing or too old |
| **CAR-31** | More read-only MCP tools | M | See 4.5 |

**Order:** CAR-25, CAR-26, CAR-29, CAR-27, CAR-10, CAR-28, CAR-30, CAR-31.

### 4.2 CAR-25: the quickest gain

**Built in software on 2026-12-18, together with CAR-26.** Tested on the PC against the pretend car only. The read table is version 2 with 95 requests.
Left out: `13`, `1D` and `41` are bit fields that still need their own decoders. Oxygen sensor bank numbers assume the usual two-bank layout.
Misfire results and calibration IDs are read once per connection and appear after recording, not on the live screen.
ADR 0004 lists `06` and `0904` since 2026-12-19. It was accepted on 2026-12-19.

The read table asks for 21 live values. The app already has decoders for more that it never requests.

| Group | PIDs | Work |
|---|---|---|
| Decoder exists, not requested | `21 22 2E 30 31 33 3C 3D 44 45 47 49 4A 4C 4D 4E` | Add to the table |
| Oxygen sensor decoder exists, not requested | `14`-`1B`, `24`-`2B`, `34`-`3B`, with sensor layout `13` and `1D` | Add to the table, check the display |
| No decoder yet | `2F` fuel level, `32`, `3E`, `3F`, `41`, `43`, `48`, `4B`, `5E` fuel rate | Add decoder, tests and table rows |
| Freeze frame | Same values as the first live set | Add rows; today only coolant and RPM are read |

- The app asks only for values the car says it supports, so a longer table does not mean more traffic.
- The table stays one reviewed file that generates both the C# and C++ copies. Old firmware with a different table is refused.
- Slow values stay in the slow group.

### 4.3 CAR-27: broadcasts and replies together

- The car reader adds a separate line type for each received frame: time, ID, length and data. Replies keep their current form.
- One ESP32 clock stamps both, so they can be compared.
- Lost frames are counted and shown. A gap is never hidden.
- **Sizing test:** a full 500 kbit/s bus carries roughly 3,800 frames per second, or about 7 million in a 30-minute session. The test must pass at that rate, or the app must state a lower proven limit.
- It must work with the transmitter off, so the first listening session already produces useful recordings.

**Built in software on 2026-12-21.** Tested on the PC only: no board, USB link or car was used.
The two changed firmware files compile without warnings with ESP-IDF 5.2.7 for both builds; a complete image was not built.
There is no screen for it in the app yet. Line format: [firmware README](../../firmware/esp32s3_vehicle_reader/README.md).

| Sizing on the development PC | Result |
|---|---|
| Required rate | 3,800 frames/s for 5 s with about 11 questions/s: every frame stored |
| Queue at that rate | At most 113 of 16,384 places used |
| Highest rate stored without loss | About 20,000 frames/s for 6 s |
| Overload (40,000 frames/s) | 18,000 to 25,000 frames/s stored. The session is marked incomplete and the lost frames are counted |
| Storage | About 109 bytes per frame |

- Use `RecordingOptions.ForCarBroadcasts`. With the default 256 records per commit, this PC stores only about 4,000 records/s, because every commit waits for the disk.
- **Limit:** a recording ends by itself after 1,500,000 broadcasts, to stay inside the 256 MB limit of one session. That is about 6.5 minutes of a full bus. The 7 million frames of a full 30-minute session do not fit.
- The USB link and the board are not part of these numbers. They must be measured on the bench.

### 4.3a DBC-01 and CAR-10: decoding recorded broadcasts

**Built in software on 2026-12-22.** Tested with invented files and recordings only. No `.dbc` file of a real car is in the repository, and none was tried.

| Part | What it does |
|---|---|
| `DbcParser` | Reads `BO_`, `SG_` and `VAL_` from a `.dbc` file of at most 2 MB. A file is understood completely or refused with a line number |
| `DbcBitExtractor` | Takes a value out of a frame, in Intel or Motorola bit order, signed or unsigned, 1 to 64 bits |
| `DbcBroadcastDecoder` | Decodes the frames of any finished recording. Each value keeps the clock and time of its frame |
| `ovl export-can` | Copies the frames of a finished recording into CSV files for SavvyCAN |

- **Left out and named in a warning:** multiplexed signals, floating-point signals, and signals that belong to no message.
- **Refused:** more than 8 data bytes, a signal past the end of its message, two signals that share a name or a bit, a zero or unusable scale, and any unknown statement.
- **No value, never zero:** a frame that is shorter than its definition or has the other identifier type. A longer frame is decoded.
- A value outside its declared range is kept and marked. It is never cut to the limit.
- Every imported signal has level 1 and is unconfirmed. A file cannot raise its own level.
- **Still open from CAR-10:** checksums are not checked, because a `.dbc` file does not say how they are calculated. CAR-29 must add that.
- `DbcDatabase` is what an import gives, not a second definition format. CAR-29 decides how it goes into `VehicleDefinitionPack`.

**About the CSV export**

- One file for each recorded clock. Times of different clocks are never put in one file.
- `Time Stamp` is the recorded clock in microseconds. The reader's clock has steps of 1 ms, so several frames can share a time.
- Columns after `LEN` bytes stay empty. SavvyCAN itself writes `00` there.
- The format cannot show losses, remote requests or error frames. `manifest.json` lists or counts them.
- Raw frames of a real car can contain the VIN. The command says so. Never commit or share an export unchecked.

### 4.4 CAR-29: signal definitions

Extend the existing `VehicleDefinitionPack`, which covers only service `22` today. Do not create a second format. Each signal stores:

| Field | Example |
|---|---|
| Car | Model, year, market, engine, gearbox |
| Route | Standard, broadcast, `21` or `22` |
| Address | Module request and reply IDs, or broadcast ID |
| Layout | Start, length, byte order, sign, scale, offset, unit |
| Limits | Valid range and maximum age |
| Evidence | Level 0 to 3, source, licence, private recording reference |
| Calibration | Software ID on which it was confirmed |

- Levels 0 to 3 are those in section 6 of the main plan. Level 0 is never sent or shown.
- A signal confirmed on one calibration is "unconfirmed" on another.
- Definitions never contain requests for services outside the allowed list.

**Built in software on 2026-12-26 (invented data only).** `ovl.vehicle-def.v2` is version 1 with optional fields on each signal:
`verificationState`, `sourceTier` (1 to 9), `licenseNotice` and `dualAnchorReferenceSignal`. Both versions load. A signal that is
`Candidate`, `Conflicting`, `Unknown` or `DemonstratedUnsupported` cannot claim level 2 or higher and is never asked.

- `ObdbSignalsetImporter` reads a user-supplied OBDb v3 signalset (at most 256 KiB) into level 0 candidates, and lists what it skipped and why.
  No OBDb file ships with the app. Only whole bytes (1, 2 or 4) on a byte boundary are taken. The published schema does not say where `bix`
  counts from or in which order `mul`, `div` and `add` apply. We assume the first byte after the echoed identifier, and raw × mul ÷ div + add.
- `DualAnchorVerifier` compares decoded values with a standard reading of the same module on the same clock: at least 10 pairs, 5 different
  values, all within 1 % (or a set absolute amount). A pass promotes that one signal to level 2 and binds the pack to the calibration.
- No screen or command uses the importer or the verifier yet, and no broadcast layout is in the format yet.

**CAR-28, built the same day:** `Core/Diagnostics/Discovery`. `CanBroadcastSignalFinder` fits 8 and 16-bit fields of recorded broadcasts to
engine speed, road speed, coolant temperature and throttle within 250 ms on one clock, and leaves out counters and checksum-like bytes.
`IsoTpCaptureCorrelator` does the same for service `21` and `22` answers and marks R² of 0.9999 or more as strong; nothing calls it yet.
Every result is `candidate_unverified`. The MCP tool is `find_can_signal_candidates`.

### 4.5 CAR-31: MCP tools

The server has `list_sessions`, `read_faults` and `read_sensors`. All tools stay read-only and work on finished recordings.

| Research proposal | Decision |
|---|---|
| Signal history | Add, with a limit on points |
| Freeze frame | Add |
| Compare recordings | Add, using the existing comparison code |
| Signal evidence | Add after CAR-29 |
| Vehicle profile, list of modules | Add to `list_sessions` |
| Engine and gearbox "health" | **Do not add a score.** Return calculated values with their inputs |
| Anomalies | Later, after section 5 |
| Live data | **No** |

### 4.6 Needs the car

| ID | Work | After |
|---|---|---|
| CAR-32 | IS250: broadcast signals from parked actions | CAR-16, CAR-28 |
| CAR-33 | CR-V: the same, with opendbc definitions as candidates | CAR-18 |
| CAR-34 | Civic: the same | CAR-19 |
| CAR-21 | IS250 gearbox temperature, then ABS, then steering | CAR-17, CAR-29 |
| CAR-20 | CR-V modules | CAR-18, CAR-29 |

### 4.7 CAR-30: calculated values

**Built in software on 2026-12-22.** Tested with invented data only. `DerivedSignalCatalog` holds each formula, its version and its limits.
Results are in `DiagnosticInvestigationReport.DerivedSignals`. No screen shows them yet, and they judge nothing: rules are in section 4.8.

| Value | Unit | Needs |
|---|---|---|
| `calc.total_fuel_trim_bank1`, `_bank2` | % | Short-term and long-term trim |
| `calc.fuel_trim_bank_delta` | % | All four trims within 2 s |
| `calc.coolant_warmup_rate` | degC/min | 60 s or more with the engine confirmed at 400 rpm or more |
| `calc.charging_voltage_delta` | V | Two or more module voltages with the engine running |
| `calc.supply_voltage_drop` | V | Adapter voltage. **No recording has it yet** |
| `calc.o2_upstream_switching_rate` | Hz | A narrow-range sensor, 10 readings, 3 per second. Counts crossings, two for each full cycle |
| `calc.o2_downstream_variance` | V | 10 readings, coolant at 70 degC or more, closed loop. It is highest minus lowest, not a statistical variance |
| `calc.maf_vs_speed_density_ratio` | L | Air flow, engine speed, intake temperature, and manifold pressure |
| `calc.pedal_throttle_tracking_delta` | % | Relative pedal (`5A`) and relative (`45`) or absolute (`11`) throttle |
| `calc.torque_converter_slip` | rpm | A level 3 definition named `transmission.turbine_speed`. **None exists yet** |

- Inputs come from one named ECU, one clock and live data, at most 2 s apart. Anything else gives "not assessed" with a reason, never 0.
- The first 25,000 replies of a session are analysed. At 10 replies a second that is about 41 minutes. A longer one is marked as partial.
- Imported CSV values are not used, because a CSV file does not name the ECU.
- Without manifold pressure, the air-flow value uses barometric pressure and calculated load. Many cars calculate load from the
  same air-flow sensor, so this version can hide a sensor fault. Its `Subject` says when this happened.
- Raw pedal sensors (`49`, `4A`, `4B`) are not used: their rest position is not known.
- Oxygen sensor PIDs `16` and `1A` can be before or after the catalyst. They need PID `13` or `1D` from the same ECU.
- The 400 rpm, 70 degC, 3 per second and 30 s limits only decide whether a value can be calculated. They come from the task, except 30 s
  without engine speed and 1 s between oxygen sensor readings, which are our own choices.

### 4.8 CAR-59: production rules

**Built in software on 2026-12-22.** Tested with invented data only, never on a real car. `ProductionRuleCatalog` holds each rule and its
version. Results are in `DiagnosticInvestigationReport.ProductionRules`. No screen or command shows them yet.

These rules need no limit from us and always run:

| Rule | Finds | Highest confidence |
|---|---|---|
| U1 | A sensor at the very end of its scale | Medium |
| U2 (R9) | A value that does not move for 60 s while the engine changes | Medium |
| U3 | A temperature that jumps 30 degC or more within 2 s | Medium |
| U4 | An answer the car calls unsupported, or a car with its own scale (`4F`, `50`) | Medium |
| R1 | A Mode 06 self-test outside the car's own limit | High |
| R2 | A self-test that moves closer to its limit in every session | Medium |
| R3 | Warning lamp or code count that disagrees with the code list | High |
| R3b | Freeze-frame values outside everything seen live. For information only | Low |
| R12 | Misfires the car counted, by cylinder | Medium |

These rules are **off** until someone supplies a limit with its source and citation. Each limit switches on its own check:

| Rule | Limit names | Unit |
|---|---|---|
| R4 cold engine temperatures | `max_cold_soak_difference` | degC |
| R5 warm-up | `min_warmup_rate`; `max_coolant_temperature` | degC/min; degC |
| R6 fuel trim at two speeds | `max_trim_change` | % |
| R7 fuel trim between banks | `max_bank_difference` | % |
| R8 supply voltage | `min_running_voltage`, `max_running_voltage`, `max_voltage_spread`, `max_supply_drop` | V |
| R10 pedal and throttle | `max_pedal_throttle_difference`, `max_pedal_sensor_difference` | % |
| R11 air flow | `min_air_flow_index`, `max_air_flow_index` | L |
| R13 oxygen sensors | `min_switching_rate`; `max_downstream_spread` | Hz; V |
| R14 one wheel against three | `max_wheel_difference` | km/h or % |
| R15 wideband air/fuel sensor | `max_lambda_tracking_error`, `min_wideband_response_span` | lambda |
| R19 exhaust and particle filter | `max_egt_bank_delta`, `max_dpf_temp` | degC |
| R21 pressures with engine off | `max_key_on_map_baro_delta` | kPa |

Added on 2026-12-26. These have a part that always runs, and further checks that each need a limit:

| Rule | Always | With a limit |
|---|---|---|
| R16 misfire pattern | One cylinder with 75 % or more of the misfires and 5 or more, or several cylinders (Low) | none |
| R17 catalyst | A passing self-test with less than 5 % of the car's own range left (Low) | `max_catalyst_bank_temp_delta`, degC |
| R18 hybrid battery | Lowest block above highest; equal blocks while current moves | `max_hv_block_spread`, V; `max_hv_internal_resistance`, mOhm |
| R20 two coolant sensors | Sensor 2 above sensor 1, or both rising together, from cold (Low) | `max_dual_coolant_delta`, degC |

- R18 uses only definition signals of level 2 or higher. The car's own battery figure (`5B`) is an estimate and never makes R18 pass.
- R19 has no particle filter pressure check, because the layout of PIDs `7A` and `7B` is not confirmed, and none of rail pressure, because no limit is defined.
- Exhaust temperatures (`78`, `79`) are read once per connection, so R19's bank comparison needs more readings than the app makes today.
- R20 assumes the second sensor is at the radiator outlet. Its place differs per car.
- R16 does not know which cylinders share a bank.

- `RuleThresholdPackLoader` reads limits from a local JSON file of up to 256 KiB. One error refuses the whole file:
  ```json
  {"formatVersion": "ovl.rule-thresholds.v1", "thresholds": [
    {"ruleId": "R7", "thresholdName": "max_bank_difference", "value": 1, "unit": "%", "source": "Who published it", "citation": "Document and page"}]}
  ```
  The value `1` only shows the format. It is not a real limit.
- A limit without a source or citation, in another unit, at zero or below, or given twice with different values is refused.
- A value exactly at a supplied limit is accepted. A rule that cannot judge says why. Silence is never a pass.
- One finding uses one named ECU and one clock. Only R2 compares sessions. Its caller must supply the earlier results, oldest first.
- Demonstration rules now run only on data marked synthetic, never on a physical or unknown recording.
- R11 does not use the version calculated from load, because that can hide a faulty air flow sensor.
- **Still missing:** decoded wheel speeds for R14, an adapter voltage for `max_supply_drop`, a command or screen to choose a limits file, and every cited limit.
- If one value is read less often than every 2 s, U3 and the warm closed-loop checks (R6, R7, R13) can stay not assessed.
- Our own choices, not from a standard: 3 readings for Medium, 30 s longest pause in U2, 60 s between lamp and list in R3, idle 400 to
  1,000 rpm and 2,200 to 2,800 rpm in R6, and 0.1 s between wheels in R14.

### 4.9 CAR-60: comparison with your healthy recordings

**Built in software on 2026-12-22.** Tested with invented data only. `BaselineComparator` compares one recording with **3 or more** earlier ones
that you marked as healthy. No screen or command uses it yet, and the caller must supply the car name, adapter kind and healthy mark.

**A fault present in every baseline session will appear normal.** Every comparison says so, and any screen must show it.

A recording is left out, with its reason, when any of these is true:

- It is not marked healthy, not earlier, a copy, or analysed only in part.
- It used another or an unknown kind of adapter.
- Its calibration IDs (`0904`) or verification numbers (`0906`) differ, or were read in only one of the two recordings.
- A repair or maintenance of this car came after it. The history has days, not times, so the same day also counts as after.

Two cars, or real and synthetic data, in one list refuse the whole comparison. So does a recording of unknown origin.

| Regime | Condition, from the same ECU within 2 s |
|---|---|
| `ColdSoak` | 0 rpm before the first start, coolant at 35 degC or less. Without an outside temperature, coolant within 5 degC of the intake also counts |
| `WarmIdle` | 400 to 1,000 rpm, coolant at 70 degC or more, vehicle speed 0 |
| `SteadyElevatedRpm` | 2,200 to 2,800 rpm, coolant at 70 degC or more, vehicle speed 0 |
| `LoadedElectrical` | 400 rpm or more, only in a recording you marked with electrical load. It then has no other regime |

- If the ECU never gives vehicle speed, engine speed must stay in the band for 10 s or more. The result says that standing still was assumed.
- Median, quartiles, IQR and MAD use one median per recording. P5 and P95 use all readings, with equal total weight per recording.
- Outside means that the median now is below P5 or above P95. If IQR and MAD are both 0, it means below or above everything seen before.
- Each recording needs 3 readings of a value in a regime, or 1 before a cold start.
- Shown but not judged: counters, fuel level, and values that follow the weather. These are outside air, intake air and barometer, and before a
  cold start also all temperatures and manifold pressure. The odometer is a counter.
- Since 2026-12-26 wide-range oxygen sensors (as equivalence ratio) and decoded signals of vehicle definitions (level 1 or higher, named
  module) are compared too.
- Not compared: values over a whole stretch (`calc.coolant_warmup_rate`, `calc.charging_voltage_delta` and the two oxygen sensor results).

**PIDs added on 2026-12-26** (definition version 2.5): `2C`, `2D`, `59`, `66`, `78`, `79`, `7C`, `8E`, `9D`, `9E`. A sensor whose presence bit
is 0 is left out. `7A` and `7B` are not decoded: the public page read gives 7 bytes and no layout. The sensor order of `7C` and the scales of
`9D` (0.02 g/s) and `9E` (0.2 kg/h) are not confirmed by either public page read.

## 5. Analysis and AI, in this order

| Step | What | Needs |
|---|---|---|
| 1 | Calculated values and simple rules | CAR-30 |
| 2 | Compare with this car's own past recordings | Repeated recordings in similar conditions |
| 3 | Claude or Codex explains recordings | CAR-31 |
| 4 | Statistical anomaly detection | A baseline of normal recordings for each car |
| 5 | 1D CNN | Labelled faults and a separate test set. **Not planned until step 4 has proved useful** |

First calculated values:

| Value | Inputs | Use |
|---|---|---|
| Total fuel trim per bank | Short-term and long-term trim | Lean or rich pattern |
| Warm-up time | Coolant, run time, air temperature | Thermostat trend |
| Charging voltage, engine running | Voltage, RPM | Charging trend |
| Torque converter slip | RPM minus turbine speed | Only after turbine speed is confirmed |

- Voltage sampled at our request rate is too slow to judge a battery from cranking.
- An unusual pattern is never reported as a diagnosed fault.

**Cannot be measured on these cars, as far as we know:** oil pressure as a number, oil quality, pad thickness, compression, gearbox wear and real engine power. The app must not imply otherwise.

## 6. Decisions

| ID | Question | Recommendation |
|---|---|---|
| **D-8** | Allow a recording while the car moves, to find wheel speeds and yaw? The safety rules forbid it today | Not now. Finish every parked signal first. Later, a separate review: listen only, transmitter off, nobody operating the laptop while driving |
| **D-9** | Change gear while parked to find the gear signal? | Reviewer decides. Foot brake held, wheels chocked, engine off if the car allows it |
| **D-10** | Start with CAR-25 and CAR-26? | Yes. No hardware needed, and both help all three cars |

## 7. What only you can provide

1. Photos of each diagnostic socket, showing which pins have metal contacts. Keep number plates and VIN labels out of the picture.
2. The Civic Excel workbook, so its sources can be checked.
3. CR-V market, engine and gearbox. Civic gearbox.
4. Confirmation that the IS250 is the rear-drive automatic, and whether it has tyre pressure sensors and parking sensors.

## 8. Sources

Read directly:

- Racelogic, Lexus IS XE20: https://www.racelogic.co.uk/_downloads/vbox/Vehicles/Other/Docs/Lexus-IS%20(XE20)%202005-2013.pdf
- Racelogic, Honda Civic: https://www.racelogic.co.uk/_downloads/vbox/Vehicles/Other/Docs/Honda-Civic%202005-2011.pdf
- Racelogic, Honda CR-V: https://www.racelogic.co.uk/_downloads/vbox/Vehicles/Other/Docs/Honda-CR-V%202012-2016.pdf
- AiM, second-generation Lexus IS: https://store.aimsports.com/download/ecu/stock/toyota/ToyotaLexus_104_eng.pdf
- AiM, Honda Civic 2006-2011: https://store.aimsports.com/download/ecu/stock/honda/Honda_Civic_2006-2011_eng.pdf
- Honda socket circuits by model, US: https://static.nhtsa.gov/odi/tsbs/2017/MC-10116735-9999.pdf
- IS350/250 network page, forum copy: https://clublexus.com/forums/attachments/is-2nd-gen-2006-2013/185315d1283928247-2011-lexus-is-facelift-multiplex_communications_system.pdf
- Service `06` cylinder numbering, python-OBD: https://github.com/brendan-w/python-OBD/blob/master/obd/commands.py

From search summaries only: the conflicting Toyota fluid temperature formulas, https://clublexus.com/forums/es-6th-gen-2013-2018/992786-torque-app-settings-for-at-temperature.html

The repair-manual citations in the research notes had no page addresses, so they were not checked. The signal finder and its thresholds are my design proposals and have not been built or tested.
