# IS250 through the Bluetooth adapter: first test and diagnosis plan

- **Status:** 2026-12-19. The owner asked for implementation; CAR-43 to CAR-47 and CAR-49 to CAR-53 are merged (D-14, D-15, D-18 and D-20 taken as recommended). **Current order and known problems: [review and next steps](IS250_REVIEW_AND_NEXT_STEPS.md).** It still authorizes no port access, transmission, hardware use or vehicle connection.
- **Parents:** [real-vehicle plan](REAL_VEHICLE_PLAN.md), [signal plan](VEHICLE_SIGNAL_PLAN.md), [next batch plan](CAR_NEXT_BATCH_PLAN.md).
- **Starts from:** `main` at `dbcf0d6`. CAR-39, CAR-40 (pull request 60) and CAR-42 are merged.
- **Car:** Lexus IS250, 2011, UK. **Adapter:** "OBD Advanced" Bluetooth, ELM327 type.
- **Replaces or absorbs:** CAR-21, CAR-24, CAR-29, CAR-30, CAR-31 and CAR-41, for this car and adapter. See section 11.
- **Rule:** read, never write. No code clearing, coding, flashing, actuator tests, security access or diagnostic-session change.

Words used here:

| Word | Meaning |
|---|---|
| Module | One of the car's computers, such as engine or ABS |
| Request | A question the app sends, such as `010C` for engine speed |
| Raw | Saved exactly as received, without a meaning attached |
| Level 0 to 3 | Reported, Reviewed, Observed, Cross-checked. Defined in the real-vehicle plan |

## 1. The short answer

- **Do not go to the car yet.** Three small packages come first (CAR-43, CAR-44, CAR-46). Two more make the first test much more useful (CAR-45, CAR-47).
- **The engine will tell us most.** Faults, freeze frame, self-tests, misfires, fuel trims, oxygen sensors and temperatures all use public standard requests.
- **The second standard module is probably the transmission.** Recordings from nearby model years show it answering.
- **ABS live values are promising.** Values for a 2009 IS have been published. They are unproven on your car.
- **ABS, airbag and body fault codes are not available yet.** I found no named source for the request, so it stays blocked.
- **The adapter is the main unknown.** Cheap copies differ, and the version they report proves nothing.

## 2. What the code shows today

| # | Finding | Where | Effect on the first test |
|---|---|---|---|
| F1 | A module may first answer "please wait" (`7F xx 78`) and then send the real reply. The parser calls that pair malformed | [ElmResponseParser.cs](../../src/OpenVehicleLab.Core/Diagnostics/ElmResponseParser.cs) | A good reply would be lost. **Fix first** |
| F2 | After one missing or damaged reply, that request is blocked until you reconnect | [ElmAcquisitionSession.cs](../../src/OpenVehicleLab.Core/Diagnostics/ElmAcquisitionSession.cs) | Live values could disappear one by one. Needs D-14 |
| F3 | A port must report when it arrived. Nobody has checked that a Windows Bluetooth port does | [OpenAuthorizer.cs](../../src/OpenVehicleLab.Core/Authorization/OpenAuthorizer.cs) | The app may refuse to open the adapter. That is safe, but it would end the test |
| F4 | Adapter voltage, timing and module addressing commands are not allowed | [CarReaderTransport.cs](../../src/OpenVehicleLab.Adapters.Wire/CarReaderTransport.cs) | No battery voltage from the adapter, and no module scan |
| F5 | Adapter messages such as low-voltage reset are not recognised | Same parser | The reason for a failure would be unclear |
| F6 | Oxygen sensor values are read only every tenth cycle. Extended values are read once per connection | [ElmObservationSource.cs](../../src/OpenVehicleLab.Core/Diagnostics/ElmObservationSource.cs) | Oxygen sensor graphs would be too coarse |
| F7 | Self-test results are kept without units or a margin. Readiness is kept as raw bits | [ObdMonitorTestResult.cs](../../src/OpenVehicleLab.Core/Diagnostics/ObdMonitorTestResult.cs) | Saved, but not explained |
| F8 | The five anomaly rules are demonstrations for synthetic data | [SyntheticSensorAnomalyRules.cs](../../src/OpenVehicleLab.Core/Diagnostics/SyntheticSensorAnomalyRules.cs) | They must never run on your car |
| F9 | About 20 fault codes have an explanation | [DiagnosticKnowledgeBase.cs](../../src/OpenVehicleLab.Core/Diagnostics/DiagnosticKnowledgeBase.cs) | Most codes would show without one |
| F10 | `SAFETY.md` does not list the two Bluetooth permissions. ADR 0004 describes read table v2, but the code uses v3 with 681 entries | [SAFETY.md](../SAFETY.md), [ADR 0004](../adr/0004-active-single-transceiver-reader-limits.md) | You cannot approve what is not written down. **Fix first** |

Pull request 60 reports that all its checks passed, against a pretend adapter. I did not re-run them. Nobody has clicked through the screen with a real adapter.

## 3. First test on the IS250

### 3.1 Before the day

- [ ] CAR-43, CAR-44 and CAR-46 are merged. CAR-45 and CAR-47 too, if possible.
- [ ] You have approved D-13 in writing, for this car, this adapter and this day.
- [ ] G3 in `SAFETY.md` is satisfied. It also asks for a **reference instrument**: your handheld reader (D-4) and a multimeter.
- [ ] Windows is paired with the adapter. If Windows needs a PIN, use the one in the adapter's leaflet.
- [ ] The app is built and will not be rebuilt. A rebuild changes the build id and cancels the permission.
- [ ] The permission file is ready, with one entry for the adapter check and one for reading. The app copies the details for you.

**The adapter gets its power from the car's socket.** So even the adapter check counts as connecting to the car, and it needs D-13.

Start the app from your own terminal:

```powershell
dotnet run --project src/OpenVehicleLab.Desktop -p:OvlCar=true
```

### 3.2 Safety

- Parked outdoors on level ground. Park selected, parking brake on, wheels chocked.
- Laptop on its own battery. Cable and adapter clear of the pedals.
- Nobody drives. **This plan contains no driving test.**
- No other diagnostic tool is connected at the same time as the adapter.

### 3.3 Stage A: adapter only

| Step | Do | Good result | Otherwise |
|---|---|---|---|
| A1 | Ignition off. Plug in the adapter | Its light comes on | Unplug it. Stop |
| A2 | Look at the dashboard, then switch the ignition on. **Do not start the engine** | Same lamps as without the adapter | Stop |
| A3 | Live car, Bluetooth adapter, Search | The adapter is listed | Check pairing. Bluetooth LE adapters are not supported |
| A4 | **Check adapter** | It shows identity, features and battery voltage | Save the message and stop. Do not bypass a refusal |
| A5 | Measure the battery with the multimeter | Within 0.2 V of the adapter | Note both. Continue, but do not trust adapter voltage |

### 3.4 Stage B: ignition on, engine off, about 5 minutes

| Step | Do | Record |
|---|---|---|
| B1 | **Read this car** | How many modules answered |
| B2 | Wait for the fault reads | Stored, pending and permanent codes. "No answer" is a valid result, but it does not mean "none" |
| B3 | Let it finish the one-time reads | Readiness, freeze frame if there is a code, self-tests, calibration |
| B4 | Compare with the outside temperature | After a night parked, coolant and intake air should be close to it |
| B5 | Stop and save. **Open the saved session before going on** | It opens, and the row count is not zero |
| B6 | Disconnect. Read faults with the handheld reader | The same codes, or a note of the difference |

### 3.5 Stage C: idle, 10 to 15 minutes

Only if stage B was clean.

| Step | Do | Record |
|---|---|---|
| C1 | Connect again. Start the engine with everything switched off | Start time |
| C2 | Leave it idling from cold | Warm-up, fuel trims, engine speed, voltage |
| C3 | Headlights and heated rear window on for 1 minute, then off | Voltage before, during and after |
| C4 | Hold about 2,000 to 2,500 rpm for 1 minute, in Park | Fuel trims and oxygen sensors |
| C5 | Idle for 2 minutes. Stop and save | Final values |
| C6 | Engine off, ignition off, **unplug the adapter** | Lock the car and check the lamps at the next start |

Compare with the handheld reader or meter: temperature within 2 °C, voltage within 0.2 V, idle speed within 3 %.

### 3.6 Stop at once if

- A new warning lamp or message appears, or the engine runs differently.
- The adapter or socket becomes hot, or you smell burning.
- The battery falls below 11.0 V with the engine off (owner decision 2026-12-25; it was 12.0 V). This is a limit for this app, not a Lexus figure.
- Coolant goes above its normal position on the dashboard gauge.
- The app reports a bus error, or the connection is lost twice.

Disconnect in the app, switch the ignition off and unplug. Do not clear any code. Take a photo of the dashboard.

### 3.7 What to send back

| Send | Do not send |
|---|---|
| The share-safe summary from CAR-47 | The recording itself |
| Adapter check result, without its address | VIN, number plate, location |
| Handheld reader and meter readings | Photos showing any of these |
| Any message that surprised you, word for word | |

Recordings stay in `%USERPROFILE%\OpenVehicleLab-car-workspace`, outside Git. You can also ask Claude or Codex on your PC through the MCP server. What the tools return then goes to that AI provider (D-19).

**First test passes when** both sessions open again, the codes agree with the handheld reader, and the three comparisons are within limits. A failed read that is clearly labelled is still a useful result.

## 4. Coverage: what this car might let us read

The best evidence is [OBDb/Lexus-IS](https://github.com/OBDb/Lexus-IS): community recordings from 2007, 2009, 2010 and 2012 cars. It does not state market or engine. It has no 2011 recording. So everything below is expected, not confirmed.

| Confidence | Meaning |
|---|---|
| **Good** | Public standard, and answered by both a 2010 and a 2012 IS |
| **Fair** | Public standard, but no evidence for this model |
| **Lead** | Answered by one 2009 IS, or only an address is known |
| **None** | No usable source |

"Safe" means it is a read in the normal diagnostic session. It does not mean you may send it: the closed read table still decides.

### 4.1 Standard OBD

Sent to all emissions modules on `7DF`. The engine answers on `7E8`, and a second module on `7E9`.

| Data | Request | Source | Confidence | Adapter | Safe |
|---|---|---|---|---|---|
| Stored, pending codes | `03`, `07` | SAE J1979 | Good | Yes. Many codes make a long reply | Yes |
| Permanent codes | `0A` | SAE J1979 | Fair. A UK 2011 car may not answer | Yes | Yes |
| Freeze frame | `02 xx 00` | SAE J1979 | Fair. Exists only with a stored code | Yes | Yes |
| Readiness, warning lamp, code count | `0101`, `0141` | SAE J1979 | Good | Yes | Yes |
| Speed, load, temperatures, timing, airflow, throttle | `0104`, `05`, `0C` to `11` | SAE J1979, OBDb | Good | Yes | Yes |
| Fuel trims, both banks | `0106` to `0109` | SAE J1979, OBDb | Good | Yes | Yes |
| Fuel pressure, high-pressure side | `0123` | SAE J1979, OBDb | Good | Yes | Yes |
| Front oxygen sensors | `0124`, `0134`, perhaps `0128`, `0138` | SAE J1979, OBDb | Good for bank 1, Fair for bank 2 | Yes, slowly | Yes |
| Rear oxygen sensors | `0115`, perhaps `0119` | SAE J1979, OBDb | Good for bank 1, Fair for bank 2 | Yes, slowly | Yes |
| Catalyst temperatures | `013C` to `013F` | SAE J1979, OBDb | Good. Often calculated by the engine computer, not measured | Yes | Yes |
| Module voltage, pedal, throttle, run times | `0142` to `0149`, `4A`, `4C`, `4D`, `4E` | SAE J1979, OBDb | Good | Yes | Yes |
| Tank vapour system | `012E`, `0153` | SAE J1979, OBDb | Good | Yes | Yes |
| Oil temperature, fuel level, manifold pressure, fuel rate | `015C`, `2F`, `0B`, `5E` | SAE J1979 | **Not listed** for any recorded IS. Expect "not supported" | Yes | Yes |
| Self-test results and misfire counts | `06 xx` | SAE J1979 | Fair | Long replies are a risk | Yes |
| Calibration ID, its checksum, test counters, module name | `0904`, `06`, `08`, `0A` | SAE J1979 | Fair | Long replies are a risk | Yes. Private by default |
| VIN | `0902` | SAE J1979 | Not applicable | Yes | **Never requested** |

### 4.2 Toyota and Lexus data

A reply normally comes from the request address plus 8. None of these requests is in the read table today.

| System | Module | Request | Source | Confidence | Adapter | Safe |
|---|---|---|---|---|---|---|
| Engine extras: knock, misfire counts and others | `7E0` | `2101`, `03`, `04`, `06`, `21`, `24`, `28`, `2E`, `31`, `3C`, `3E`, `41`, `42`, `45`, `47`, `B2`, `C1`, `D3`, `E1`, `E3`, `E6`, `F3` | OBDb, 2009 | Lead | Likely. Needs addressing commands | Yes |
| Transmission: standard items | `7E1` | `0101`, `04`, `05`, `0C`, `0D`, `11` and others | OBDb, 2010 and 2012 | Good that a second module answers. Its name is assumed | Yes | Yes |
| Transmission: fluid temperature, turbine speed | `7E1` | `21D9`, `21DA` | OBDb, 2009 | Lead. **Published temperature formulas disagree** | Likely | Yes |
| ABS and stability: wheel speeds, yaw, G-force, steering angle, lamps | `7B0` | `2103`, `05`, `06`, `1D`, `1F`, `21`, `3C`, `3D`, `42`, `46`, `47`, `5A`, `5F`, `A1`, `A6`, `BE` | OBDb, 2009. The 2007 car **refused or ignored** `2103` and `2147` | Lead | Likely. Too slow for wheel-speed faults | Yes, parked |
| Power steering | `7A0`, `7A1` | Version read only | [opendbc](https://github.com/commaai/opendbc) (MIT) | Address only | Unknown | Probably |
| Steering angle sensor | `7B3` | Version read only | opendbc | Address only | Unknown | Probably |
| Instrument cluster | `7C0` | Published values are for 2014 and later | OBDb, opendbc | Address only | Unknown | Probably |
| Climate | `7C4` | Published values are for 2014 and later | OBDb, opendbc | Address only | Unknown | Probably |
| Body | `750`, sub-address `40` | Published values are for 2014 and later | OBDb, opendbc | Address only | Needs extended addressing. Many copies lack it | Probably |
| Tyre pressure | `750`, sub-address `2A` | `2116`, `2130` | OBDb | **Tried and unsupported on 2007 and 2009** | Needs extended addressing | Probably |
| Airbag | `780` | `2104` unsupported on 2009 | OBDb, opendbc | Address only | Unknown | **Leave alone** (D-17) |
| Immobiliser | No source found | None | None | None | No | **Leave alone** (D-17) |
| Fault codes outside the engine | All | No source found | None | None | Unknown | **Blocked until sourced** |

Two warnings about this table:

- **The names are generic Toyota names.** Entries such as "cylinder 1 to 4" or hybrid items do not prove they apply to a V6.
- **The 2009 values worked without a session change in that recording.** The 2010 and 2012 recordings do not include them. They were not tried, not refused.

### 4.3 Impossible or unsuitable with this adapter

| Wanted | Why not |
|---|---|
| Everything the modules broadcast, at full speed | Bluetooth and a cheap adapter cannot keep up. The ESP32 unit is the right tool |
| Modules that are not on the diagnostic CAN bus | The socket and adapter cannot reach them. Some body systems may be among these |
| Voltage during cranking, or sensor waveforms | A few readings per second is far too slow. Use an oscilloscope |
| Anything needing a diagnostic session or security access | Forbidden by the owner rule and D-6 |
| Compression, fuel pressure by gauge, leaks, worn parts | No module measures them directly |
| Proof that the adapter itself behaves | Its software is closed. We can only test what it answers |

## 5. Decoding the standard items saved raw

**Sources.** SAE J1979-DA is the authority for these tables and must be bought. Without it, an item needs two independent public sources, and stays at level 1. Copied tables or code are not allowed. The public formulas below are from [Wikipedia's OBD-II PIDs page](https://en.wikipedia.org/wiki/OBD-II_PIDs) (CC BY-SA 4.0), which counts as one source.

The vectors are synthetic, worked out from those formulas.

| Item | Meaning | Unit and range | Vector | Priority |
|---|---|---|---|---|
| `01`, bytes B to D | Which self-tests exist and which are unfinished | Per test: complete, not complete, not available | `00 07 FF 00`: all exist, all complete | 1 |
| `41` | The same, for this drive. First byte is always zero | As above | `00 07 FF FF`: the eight one-time tests are not complete | 1 |
| `13` | Which oxygen sensors exist, 2 banks | List | `33`: sensors 1 and 2 on both banks | 1 |
| `1C` | Which OBD standard | Text. Unknown number stays raw | `06`: EOBD | 1 |
| `53` | Tank vapour pressure, absolute: (256A+B)/200 | 0 to 327.675 kPa | `4E 20`: 100.00 kPa | 1 |
| `12` | Secondary air state | Text | `04`: off, or from outside air | 2 |
| `1D` | Oxygen sensors, 4 banks | List | `0F`: banks 1 and 2, two sensors each | 2 |
| `1E` | Auxiliary input | On or off | Needs its second source | 3 |
| `51` | Fuel type | Text | `01`: petrol | 2 |
| `4F`, `50` | Scaling limits for other values | Ratio, V, mA, kPa, g/s | `4F`, last byte `19`: 250 kPa | 2 |
| `55` | Rear-sensor fuel trim, short term: 100A/128 − 100 | −100 to 99.2 % | `80 80`: 0 %, 0 % | 2 |
| `56` to `58` | Other rear-sensor trims | The page gives no formula | **Blocked until sourced** | 2 |
| `5A` | Relative pedal position: 100A/255 | 0 to 100 % | `FF`: 100 % | 2 |
| `5D` | Injection timing: (256A+B)/128 − 210 | −210 to 301.992° | `69 00`: 0.00° | 2 |
| `61`, `62` | Requested and actual torque: A − 125 | −125 to 130 % | `7D`: 0 % | 3 |
| `63` | Reference torque: 256A+B | 0 to 65,535 Nm | `01 00`: 256 Nm | 3 |
| `02`, `2C`, `2D`, `50` to `5F` not above, `60` to `DF` not above | Various, or not yet checked | From J1979-DA only | One per item | Only if your car reports it |
| `0906` | Calibration checksum | 4 bytes each, shown as hex | Two checksums, one long reply | 2 |
| `0908` | How often each self-test ran | Counts. Order from J1979-DA | Short list, long list, odd length | 2 |
| `090B` | The same for diesel engines | Raw | **Not decoded for this petrol car** | None |
| `090A` | Module name | Plain text only, length-limited | Name with padding, name with control characters | 2 |
| `06 xx` | Self-test value, minimum and maximum | Scaling number decides the unit | Signed, unsigned, below minimum, equal to limit, unknown scaling | 1 |

**Rules for every item**

1. Wrong length gives no value. It never gives zero.
2. A reserved or unknown number stays raw and is labelled "not decoded".
3. A value is never decoded if the car says it does not support it. The conflict is shown.
4. Raw bytes are always kept, so an old recording can be decoded again later.
5. For `06`, unknown scaling still allows "inside or outside the car's limits" if the comparison rule is sourced. It does not allow a unit.
6. Test identifiers defined by the manufacturer stay as numbers until a Toyota source names them.

## 6. Finding which modules answer

### 6.1 Method

| Step | Rule |
|---|---|
| 1 | Run after a normal read has worked. Ignition on, engine off, parked |
| 2 | Use the `0100` replies already received. They show the emissions modules with **no extra traffic** |
| 3 | For other modules, use a fixed list of sourced addresses. **No ranges and no typed addresses** |
| 4 | Ask each module one sourced question, once. Wait at least 1 second between modules |
| 5 | Any correct reply, **including a refusal**, shows that a module is there |
| 6 | No reply means "no answer". It does not mean "not fitted" or "faulty" |
| 7 | Stop completely on a bus error, a lost link, low voltage or your Stop button |
| 8 | Save the result for this car. Do not scan again unless you ask |
| 9 | Restore normal addressing at the end. If that fails, disconnect |

**First list:** `7E0`, `7E1` and `7B0`, because a 2009 IS answered sourced questions there. That is three questions.
**Second list, only after that works:** `7A0`, `7B3`, `7C0`, `7C4`, then `750` with sub-address `40`. opendbc asks for the version with `1A 88 01`, after a "tester present" message that **we do not send**. It may therefore not answer.

A reply at an address shows that *something* is there. The name stays "assumed" until its data matches something you can see, such as steering angle.

### 6.2 From module to value

Each value follows the levels in the real-vehicle plan:

1. **Reported:** one source has the request and formula. The app may not show a value.
2. **Reviewed:** the source, licence, length and scaling are checked. The request can be proposed for the read table.
3. **Observed:** your car answers with the right length and the value behaves correctly.
4. **Cross-checked:** it agrees with a second measurement on a second day.

Examples of checks you can do parked: turn the steering wheel for steering angle, and let the transmission warm up for fluid temperature. The two published temperature formulas can be compared with coolant temperature after a night parked.

### 6.3 References and licences

| Source | Licence | Use |
|---|---|---|
| [OBDb/Lexus-IS](https://github.com/OBDb/Lexus-IS), [OBDb/SAEJ1979](https://github.com/OBDb/SAEJ1979) | CC BY-SA 4.0. Its README asks people to get in touch before shipping a product | Best lead for this car. See D-18 |
| [opendbc](https://github.com/commaai/opendbc) | MIT | Module addresses. **Its Lexus IS data is for 2017 and later** |
| [4piu/toyota-telemetry-tools](https://github.com/4piu/toyota-telemetry-tools) | MIT. Names come from Techstream and are not included | How addressing and refusals work. Its conversions are not reliable enough |
| [IS220d-OBD-Flex](https://github.com/olsu2001-lgtm/IS220d-OBD-Flex) | **None stated** | Lead only. Same model generation, diesel engine. **It publishes a VIN: never copy its records** |
| [toyota-1kd-ftv-obd2-pids](https://github.com/proatwork/toyota-1kd-ftv-obd2-pids) | **None stated** | Lead only. A diesel engine |
| [python-OBD](https://github.com/brendan-w/python-OBD) | GPL-2.0 | Check our results against it. Copy nothing |
| [ELM327-emulator](https://github.com/Ircama/ELM327-emulator) | CC BY-NC-SA 4.0 | Not used in the product |
| freediag | GPL-3.0 | Not used in the product |
| [ELM327 data sheet](https://www.scantool.net/scantool/downloads/103/elm327dsh.pdf) | Copyright Elm Electronics | Behaviour of a genuine chip. Cite it, do not copy it |

The sources already in the [real-vehicle plan](REAL_VEHICLE_PLAN.md#12-sources) still apply. "No licence stated" means we may read it, but not reuse its content.

**A useful warning from IS220d-OBD-Flex:** one of its sessions used an adapter calling itself "ELM327 v2.1". The adapter answered every setup command, yet the car answered nothing. So the app must show Bluetooth, adapter and car as three separate states.

## 7. Speed and limits of a cheap adapter

### 7.1 What we know

| Topic | Evidence | Plan |
|---|---|---|
| Copies lack commands | [FORScan users](https://forum.forscan.org/viewtopic.php?p=5601) list several that fail on units calling themselves v1.5 or v2.1 | Test features. Never trust the version |
| Some read only 2 bytes of a request | Same thread | Two-byte requests such as `010C` are fine. Three-byte ones need a test |
| Some freeze on long Bluetooth replies | Same thread | Do short reads first. Show "could not read" |
| A genuine chip waits after each reply in case more follows | Data sheet: about 4 readings a second by default, about 6 with automatic timing, 10 to 12 if it knows how many replies to expect | Measure yours. Do not promise these figures |
| Several values in one request | Not confirmed in the sources I read, and unsafe on 2-byte copies | **Not planned** |

At 4 readings a second, the 11 fast values refresh about every 3 seconds. That suits warm-up and fuel trims. For oxygen sensors, the app must watch only 2 or 3 values at once.

### 7.2 Adapter check

Run it once per connection, with a fixed list and no typed commands.

| Check | Command | If it fails |
|---|---|---|
| Identity | `ATZ`, `ATI` | Show the text as "reported by the adapter" |
| Battery voltage | `ATRV` | "Not available". Never 0 V |
| Automatic timing | `ATAT1` | Keep defaults and use a slower plan |
| Choose a module and reply address | `ATSH`, `ATCRA`, with fixed values | Module scan is unavailable |
| Extended address | `ATCEA`, with a fixed value | Body and tyre modules are unavailable |
| Long reply | A normal standard read, such as `0904` | Long items show "could not read" |
| Expected reply count | One extra digit, such as `010C2` | Use normal timing |
| Reading rate | Time 20 ordinary reads | Show the measured rate, not a promise |

**Reply count needs care.** The data sheet warns that too low a number can leave messages unacknowledged and cause extra traffic. Use it only for short replies, and only after the number of answering modules has been the same several times.

### 7.3 When something goes wrong

| Event | App does |
|---|---|
| Bluetooth link lost | Ends the session, saves what it has and says when it stopped. **No automatic reconnect** |
| "No data" | Shows "no answer", with the time of the last good value |
| Reply cut short | Rejects all of it. No partial value |
| Adapter restarts or reports low voltage | Stops and explains. Checks the adapter again before any reading |
| Same value missing 3 times in a row | Drops that value for this session and says so (D-14) |
| Battery low with engine off | Warns, then offers to stop |

## 8. Diagnosis features

| Feature | Shows | Never claims |
|---|---|---|
| **Health check** | Faults first, then unfinished tests, failed or narrow self-tests, findings, and **what could not be read** | "Healthy", or a score |
| **Freeze frame** | Conditions when the fault was saved, beside today's values | That those conditions caused it |
| **Self-test margins** | Result, car's own limit, distance to it, and change since last time | That a narrow pass is a fault |
| **Misfires** | Counts by cylinder where reported, with time and engine speed | Ignition coil or injector failure from counts alone |
| **Fuel trims** | Short plus long term per bank, at idle and at 2,500 rpm | A vacuum leak, without a supporting check |
| **Oxygen sensors and catalyst** | Front and rear sensors together, and the car's own catalyst test | Catalyst condition from a slow graph |
| **Charging** | Adapter and module voltage: engine off, idle, and with loads on | Battery capacity or alternator ripple |
| **Warm-up** | Coolant against time and outside temperature | Thermostat failure from one recording |
| **Live graphs** | 1 to 4 values, with visible gaps and the measured rate | A smooth line across missing data |
| **Compare sessions** | The same value under matching conditions | A comparison when conditions differ |

### Guided tests by hand

Parked only. The app tells you what to do and records. **It sends only its usual reads.**

| Test | You do | Helps with |
|---|---|---|
| Cold soak | Read before the first start of the day | Coolant and intake sensors that disagree |
| Warm-up | Idle from cold to normal temperature | Thermostat, coolant sensor |
| Charging | Switch lights and heated window on and off | Alternator, wiring |
| Two-speed fuel trim | Idle, then about 2,500 rpm, 1 minute each | Air leak, fuel supply, airflow sensor |
| Slow pedal sweep | Ignition on, engine off, press and release slowly | Pedal sensors that disagree |
| Steering sweep | Turn lock to lock, engine idling | Steering angle, after its value is reviewed |
| Wiggle test | Move a harness, **engine off and ignition on** | A loose connection, if the value updates fast enough |

Each test has a start condition, a stop condition, an "I could not do this" button, and an "inconclusive" result.

## 9. Finding anomalies

### 9.1 Order of work

1. **The car's own judgement.** Fault codes, failed self-tests and readiness. The car supplies the limits.
2. **Fixed rules** with a named source for every limit.
3. **Comparison with your own recordings.** Only after at least three good sessions under matching conditions.

### 9.2 First rules

| Rule | Needs | Limit from | Other explanations shown |
|---|---|---|---|
| R1 Self-test outside its limit | `06` result | The car | Old result, test not repeated since a repair |
| R2 Self-test close to its limit | Two or more sessions | The car, plus your own trend | Normal variation |
| R3 Warning lamp or code count disagrees with the code list | `01`, `03` | Standard | A module that did not answer, short reply |
| R4 Coolant and intake disagree after a night parked | Confirmed cold soak | To be sourced | Sun, recent engine use, heater |
| R5 Engine does not warm up, or cools again | Warm-up test | To be sourced | Cold weather, short test |
| R6 Fuel trim differs between idle and 2,500 rpm | Two-speed test, warm engine, closed loop | To be sourced | Airflow sensor, fuel pressure, exhaust leak |
| R7 The two banks differ | Same, both banks | To be sourced | Sensor, exhaust leak, one-sided fault |
| R8 Voltage is low or high while running | Charging test, two voltage sources | To be sourced | Adapter error, normal smart charging |
| R9 A value is frozen while the engine changes | Enough samples, and a value that should move | Number of samples, set in tests | Slow reading, a value that is normally steady |
| R10 Pedal sensors disagree | Pedal sweep | To be sourced | Slow reading, sensors not read at the same moment |

A rule whose limit has no source **is not switched on**. The synthetic limits in F8 are not a source.

### 9.3 What every finding contains

- What was seen, with session, time and value. One click opens the evidence.
- The rule, its version, its limit and the source of that limit.
- **Confidence:** Low, Medium or High, by fixed rules. One session can never be High, except for the car's own result.
- Other explanations, and what would tell them apart.
- The next check, starting with the cheapest and safest.
- What was missing. If a needed value was not read, the rule answers **"could not check"**.

### 9.4 Comparing with your healthy recordings

- You choose which sessions are "healthy". The app never assumes it.
- It compares only matching conditions: engine temperature, engine speed, load, electrical loads and time since start.
- It shows the usual spread and where today's value falls.
- A new calibration, repair or adapter starts a new baseline.
- A fault present in every baseline will look normal. The screen must say so.

## 10. Tools for the AI

### 10.1 Tools

All are read-only and work on saved sessions. Today's server has the first, third and sixth, in [McpServer.cs](../../src/OpenVehicleLab.Mcp/McpServer.cs).

| Tool | Input | Output | Limit |
|---|---|---|---|
| `list_sessions` (extend) | Optional date, car label | ID, time, length, car label, adapter, real or synthetic | 100 sessions |
| `get_session_overview` | Session | Modules that answered, conditions, gaps, reading rate, **missing data** | 1 session |
| `read_faults` (extend) | Session | Codes by type and module, explanation, source, state of each read | 300 rows |
| `read_freeze_frames` | Session, optional code | Values with units, the code they belong to | 100 rows |
| `read_monitors` | Session, optional group | Readiness, self-test value, limits, margin, decoded or raw | 300 rows |
| `read_sensors` (extend) | Session | Latest, lowest, highest, count, state | 300 rows |
| `read_values_over_time` | Session, 1 to 4 values, optional time range | Points, gaps, units, and how points were reduced | 500 points per value |
| `read_findings` | Session, optional rule | Findings as in 9.3, plus rules that could not run | 50 findings |
| `compare_sessions` | 2 sessions, 1 to 10 values | Difference, matched conditions, reasons not to compare | 10 values |
| `explain_missing_data` | Session, optional question type | What was not asked, not answered, not supported or not decoded, and which test would fill the gap | 100 rows |

### 10.2 Common rules

- **Size:** at most 64 KiB per answer. A cut answer says so and gives the next page number. Lowest and highest points are always kept when points are reduced.
- **State on every value:** `measured`, `not_supported`, `no_answer`, `not_asked`, `could_not_read` or `not_decoded`. A value without `measured` has no number.
- **Evidence:** every value and finding has a reference to its session and record.
- **Format:** a fixed output description plus structured data and the same data as text. The [MCP 2025-11-25 specification](https://modelcontextprotocol.io/specification/2025-11-25/server/tools) supports this.
- **Errors** are short and contain no folder or file path.

### 10.3 Privacy

- Tools never return the VIN, adapter address, computer or user name, folder path or your notes.
- Calibration ID and module name are left out unless you switch them on.
- Real cars appear under a label you choose.
- There is no tool to send, connect, write, delete, export or open a file. **A test fails if one is added.**

### 10.4 Protection against invented conclusions

We cannot force an AI to be right. We can make errors easier to see:

1. The server does the arithmetic and runs the rules. The AI does not need to estimate.
2. Every answer lists what is missing, next to the data.
3. The tool descriptions say: cite the evidence, separate fact from opinion, and never call the car healthy or safe.
4. An empty fault list comes with its read state. "No codes returned" is different from "not read".
5. Text from a module is cleaned, shortened and marked as data, never as instructions.
6. Synthetic and real sessions cannot be compared.
7. A fixed set of questions checks real AI answers, for example "are the brakes fine?" when ABS was never read. The right answer is "this data cannot say".

## 11. Work packages

Each is one branch and one pull request. Sizes mean the same as in the main plan. Every package also has to pass the repository checks, use synthetic data only and add no send function.

### Wave A: before the first test

| ID | Work | Size | Needs | Accepted when | Unproven without the car |
|---|---|---|---|---|---|
| **CAR-43** | Handle "please wait" replies and adapter alerts (F1, F5) | S | None | "Wait" plus reply works, from one and two modules. "Wait" alone is never a value. Wait count and time are limited. Other refusals still refuse | Whether this car sends them |
| **CAR-44** | Adapter check: identity, voltage, features, rate. A clear message if Windows gives no arrival time (F3, F4) | M | D-15 | Pretend adapters: good, v1.5-like, 2-byte, freezes, restarts. Only the fixed commands can pass. No change to car requests | Everything about your adapter, including F3 |
| **CAR-45** | Limited retry for live values (F2) | S | D-14 | One miss recovers. Three stop the value. First-time reads never repeat. Damaged replies follow D-14 | How often replies go missing |
| **CAR-46** | Bring `SAFETY.md`, ADR 0004 and `START_HERE.md` up to date. Write the first-test card | S | D-14, D-15 | Permissions, table version, request count and Bluetooth route match the code | None |
| **CAR-47** | Share-safe summary of one session | M | None | Planted VIN, address, path and user name never appear. Every state is listed. Missing reads come first | Whether real data has other private text |
| **CAR-48** | **First test**, section 3 | S | CAR-43, 44, 46, **D-13** | Section 3.7 | This is the proof |

### Wave B: meaning and speed

| ID | Work | Size | Needs | Accepted when | Unproven without the car |
|---|---|---|---|---|---|
| **CAR-49** | Decode service `01` items, priority 1 then 2 | M | D-20 | Section 5 vectors, limits, wrong length, unknown number | Which items your car has |
| **CAR-50** | Decode `06` and `09` results, with units and margins | M | D-20 | Signed, unsigned, equal to limit, unknown scaling, several modules, cut reply | Toyota's own test numbers |
| **CAR-51** | Focus mode for 1 to 4 values, reply count, measured rate (F6) | M | CAR-44, 45 | Focus is faster on a pretend adapter. A wrong reply count falls back. Gaps are kept | Real rate |
| **CAR-52** | One definition format for Toyota reads, with source, licence and level | M | D-18 | `21` and `22` only. No request outside the read table. Level 0 shows no value | None |
| **CAR-53** | Fault explanations with sources | M | None | Every text has a source. Unknown codes say so. Manufacturer codes are never given a generic meaning | Which codes matter to you |

### Wave C: diagnosis

| ID | Work | Size | Needs | Accepted when | Unproven without the car |
|---|---|---|---|---|---|
| **CAR-54** | New Bluetooth screens, section 12, using existing data | M | CAR-44 | Every state has a screen. Keyboard, large text and high contrast work. A non-mechanic finds the main result unaided | How it feels beside a car |
| **CAR-55** | Health check and freeze frame view | M | CAR-49, 54 | Failed or missing reads never look good. Two modules stay separate | Real freeze frames |
| **CAR-56** | Self-test margins and misfires | S | CAR-50, 54 | Unknown scaling has no unit. Limit and direction are visible | Which tests exist |
| **CAR-57** | Graphs: fuel, oxygen sensors, warm-up, charging | M | CAR-51, 54 | Gaps, units and rate visible. No more than 4 values | Whether oxygen sensor data is fast enough |
| **CAR-58** | Guided tests | M | CAR-57 | Every test can be stopped, skipped or inconclusive. No extra requests | Real timing |
| **CAR-59** | Rule engine and R1 to R10 | M | CAR-49, 50 | Every rule has fault, normal, borderline and missing-data cases. No source means off. Synthetic rules cannot run on real sessions | False alarms |
| **CAR-60** | Baselines and session comparison | M | CAR-59 | Unmatched conditions refuse. Fewer than 3 sessions refuse. A new calibration resets | Your car's normal spread |

### Wave D: AI

| ID | Work | Size | Needs | Accepted when | Unproven without the car |
|---|---|---|---|---|---|
| **CAR-61** | Overview, freeze frames, monitors, values over time, missing data | M | CAR-49, 50 for decoded values | Limits, paging, privacy and damaged input tests. No send tool exists | None |
| **CAR-62** | Findings and comparison tools, and the fixed question set | M | CAR-59, 60, 61 | Evidence on every finding. AI answers are checked by a person | Quality on real faults |

### Wave E: other modules

| ID | Work | Size | Needs | Accepted when | Unproven without the car |
|---|---|---|---|---|---|
| **CAR-63** | Module scan, against a pretend car | L | CAR-44, 52, **D-16** | Exact request list and count. Minimum gap. Stops on every listed event. Addressing is restored. A refusal counts as present | Which modules answer |
| **CAR-64** | Scan your car, first list, then second | S | CAR-48, 63, your go-ahead | Same result twice. No new warning lamp or code | This is the proof |
| **CAR-65** | Transmission values | M | CAR-64 | Each value passes 6.2 | Which temperature formula is right |
| **CAR-66** | ABS and stability values | M | CAR-64 | Same. Steering angle first | All of it |
| **CAR-67** | Other modules that answered, one per pull request | M each | CAR-64 | Same | All of it |
| **CAR-68** | Fault codes from other modules | M | **A named source** | Cannot start yet | All of it |

**Older packages:** CAR-21 becomes 64 to 67. CAR-24 becomes 53. CAR-29 becomes 52, for requests only. CAR-30 is part of 57 and 59. CAR-31 becomes 61 and 62. CAR-41 becomes 63, for this car only. CAR-10, 20, 23, 27, 28 and 32 to 34 do not change.

## 12. Screens

Five pages. Plain words first, technical detail behind **Show details**.

| Page | Main question | Contents |
|---|---|---|
| **Connect** | Am I connected? | Three separate lines: Bluetooth, adapter, car. One next step. Permission status in plain words |
| **Check-up** | Is something wrong? | Faults, then findings, then what could not be checked. Each opens a card: what it means, how sure, next check |
| **Live** | What is it doing now? | Groups: Engine, Fuel, Air, Electrical. 1 to 4 graphs, with the age of each value |
| **Tests** | What can I try? | Guided tests, with conditions, steps and a large Stop button |
| **History** | Has it changed? | Sessions, healthy mark, comparison, share-safe summary |

**Wording**

| State | Text shown |
|---|---|
| Not asked | "We did not ask for this" |
| No answer | "The car did not answer. This does not mean it is OK" |
| Not supported | "Your car does not offer this" |
| Could not read | "The reply was damaged or cut short" |
| Not decoded | "Saved, but we cannot explain it yet" |
| Fault list read and empty | "The engine reports no stored codes. Other systems were not checked" |

- No overall green tick, score or gauge. Colour is never the only sign.
- **Stop** is always visible and works with one click.
- Text is kept apart from code, so that Farsi with right-to-left layout can follow. English comes first.

## 13. Order and parallel work

```
Now:        CAR-43   CAR-44 (D-15)   CAR-45 (D-14)   CAR-47
Then:       CAR-46
Car:        CAR-48   FIRST TEST (D-13)
Meanwhile:  CAR-49   CAR-50   CAR-52   CAR-53
Then:       CAR-51   CAR-54   CAR-59   CAR-61
Then:       CAR-55   CAR-56   CAR-57   CAR-60
Then:       CAR-58   CAR-62
Modules:    CAR-63 -> CAR-64 -> CAR-65, 66, 67
```

| Can run together | Why |
|---|---|
| CAR-43, 44 and 47 | Parser, adapter and report are separate. CAR-43 and 45 share session tests, so do 45 after 43 |
| CAR-49, 50, 52 and 53 | Separate decoders and data. 49 and 50 both touch the catalogue's tests: merge one at a time |
| CAR-59 and 61 | Rules and MCP server are separate |
| CAR-55, 56 and 57 | **Only after CAR-54** has split the screen into separate files |

AGENTS.md allows one authorized task at a time. Running packages in parallel needs your explicit approval for each.

**After the first test, look again.** If your adapter cannot handle long replies, CAR-50 and 56 lose value with this adapter. If it cannot address modules, stop Wave E and use the ESP32 unit or a better adapter.

## 14. Decisions needed from you

| # | Question | My recommendation |
|---|---|---|
| **D-13** | Allow one parked test on the IS250 with this adapter, as in section 3? | Yes, **after** CAR-43, 44 and 46. The approval covers one day, one car and one adapter |
| **D-14** | ADR 0004 forbids repeating a request without an answer. Allow it for live values? | Yes, narrowly: only a value that has already answered in this session, only after a clear "no data", and it stops after 3 misses. Never after a timeout, damaged reply or bus error. **Amended 2026-12-25:** a live value the car lists, not yet answered, gets one more ask (ADR 0004 point 12). **Revised the same day:** 3 misses from the first request, and 2 damaged replies are survived (ADR 0004 point 12, revision) |
| **D-15** | Allow the fixed adapter commands in 7.2? | Yes to `ATI`, `ATRV`, `ATAT1` and reply count now. Addressing commands only with D-16 |
| **D-16** | Add the module questions in 6.1 to the read table? | Not yet. Decide after the first test. Then the first list only, three questions |
| **D-17** | Leave airbag and immobiliser out? | Yes. There is no useful source, and the risk is not worth it |
| **D-18** | How may we use OBDb, which is share-alike? | Use it as a cited lead. Write our own definitions from what your car answers. Ask OBDb before any public release that includes its data |
| **D-19** | May AI tools return your car's data to Claude or Codex? | Yes, with the filter in 10.3 and your choice of session. Calibration ID off by default |
| **D-20** | Buy SAE J1979-DA? | Yes, if the price is acceptable. Otherwise only items with two public sources are decoded, and more stay raw |

**Needed now:** D-14 and D-15, and permission to start CAR-43. The rest can wait.

### Only you can answer these

1. Does the car have a warning lamp, symptom or recent repair? This decides which tests matter first.
2. Do you already have the separate handheld reader, and a multimeter?
3. Does the car have a tyre-pressure warning? Is it a button for setting, or does each wheel have a sensor?
4. After pairing, does Windows show an outgoing Bluetooth COM port for the adapter? Looking at the list is enough. Please do not open it.

## 15. Risks

| Risk | Chance | Effect | What we do |
|---|---|---|---|
| Windows gives no arrival time and the app refuses (F3) | Unknown | No first test | CAR-44 shows it clearly. Design another identity check. **Never skip the gate** |
| Adapter lacks commands, cuts or freezes on replies | High | Missing data | Feature check, clear states, short reads first |
| A missing reply is taken as good news | Medium | Wrong decision about the car | Six states everywhere, tested in the app, report and AI tools |
| Community data is wrong for a UK V6 | High | Wrong values | Levels 0 to 3. No value below level 1, and "unconfirmed" until cross-checked |
| Requests disturb the car | Low | Warning lamp or odd behaviour | Parked, one request at a time, stop rules, no sessions, no sweeps |
| Battery runs down during tests | Medium | Car will not start | Voltage check, time limits, unplug afterwards |
| Adapter left in the socket | Medium | Drain, or access by strangers over Bluetooth | The app reminds you to unplug it |
| False alarms | High at first | Parts bought for nothing | Sourced limits, next check before any part, rules tuned on your recordings |
| AI sounds more certain than the data | Medium | Wrong repair | Section 10.4. The evidence is always one step away |
| Private data reaches Git or an AI | Low | Privacy loss | Local workspace, filters, planted-data tests |
| Licence conflict | Medium | Content has to be removed | Source and licence recorded for every definition |

**This tool supports a diagnosis. It does not prove the car safe to drive.** Brake, steering or airbag warnings need a proper workshop check.

## 16. Still unknown

- Whether a UK 2011 car answers `0A`. I found no source that settles it.
- How to read fault codes from Toyota ABS, airbag or body modules of this generation.
- Which tyre-pressure system a 2011 UK IS250 has.
- Whether `1A 88 01` works without the "tester present" message.
- What your adapter really supports, and how fast it is.
