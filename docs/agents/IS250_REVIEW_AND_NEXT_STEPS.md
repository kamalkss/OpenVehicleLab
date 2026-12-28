# IS250 Bluetooth work: review of Waves A and B, and what comes next

- **Status:** 2026-12-20. The owner started the repairs. CAR-69 to CAR-73 are merged into `main` ([pull request 64](https://github.com/kamalkss/OpenVehicleLab/pull/64)). They were tested with a pretend adapter only, not on a real adapter or car. This still authorizes no port access or vehicle connection.
- **Taken as recommended:** D-21 (reply count off until measured, with the small exception in ADR 0004 point 14). Say so if you did not mean that.
- **Reviewed:** `main` at `ccfee28` (CAR-43 to CAR-47, CAR-49 to CAR-53).
- **Replaces:** the order in section 13 of the [diagnosis plan](IS250_BLUETOOTH_DIAGNOSIS_PLAN.md). That plan's safety rules, package details and decisions still apply.
- **How it was checked:** reading the code, plus temporary tests against a pretend adapter and invented replies. The tests were removed afterwards. Nothing was tried on a real adapter or car. The author of the code did this review, so it is not an independent one.

## 1. The short answer

- **Do not do the first test yet.** The app never asks for the warning lamp and readiness (`0101`), which the test is meant to record.
- **One result can mislead.** A self-test that returns all zeros is shown as "inside" its limits.
- **No unapproved request was found.** The send gate held in every case tried.
- **Five small repair packages come first** (CAR-69 to CAR-73). Then the first test, then the screens.

## 2. Problems found

"Proven" means a temporary test showed it. "Read" means the code is clear without one.

### Fix before the first test

| # | Problem | Effect | Evidence |
|---|---|---|---|
| B1 | Only ticked values, and items without a name of their own, are asked. `0101` and `0103` cannot be ticked, so they are never asked. A supported value you did not tick is never asked either | No readiness, no fuel loop state, and many supported values missing from the recording | Proven. `ElmObservationSource.cs:189`, `AcquisitionMonitor.xaml.cs:1145` |
| B2 | Long replies (`0904`, then `06`) are asked before the live values. If the adapter freezes on one, the session ends | No live values at all on a weak adapter. The plan said short reads first | Proven. `ElmObservationSource.cs:185` |
| B3 | After **Stop** in the middle of a request, starting again more than 9 seconds later ends the connection with a technical message | The second recording fails until you reconnect | Proven, also when the late reply did arrive. `ElmAcquisitionSession.cs:700` |
| B4 | A self-test with value 0 and limits 0 to 0 reads "inside" | Looks like a pass, though it may mean the test has not run | Proven. `ObdSelfTestText.cs:73` |
| B5 | If the reply-count form brings a damaged or "please wait" reply, the value is dropped for the session. If it brings a refusal or unusable data, the app keeps using it | The speed feature can remove a good value, such as engine speed | Proven. `ElmAcquisitionSession.cs:72` |
| B6 | Reply counts are not forgotten on reconnect | After a change of car or adapter, the second module's answer can be missed for about 20 reads | Proven. `ElmAcquisitionSession.cs:151` |
| B7 | `read_sensors` gives the AI the calibration ID, its check number and the module name | Section 10.3 says these stay out unless you switch them on | Read. `SessionReader.cs:105` |

### Fix soon

| # | Problem | Effect | Evidence |
|---|---|---|---|
| B8 | After a damaged reply, the list shows the last good value but marks the row invalid and gives it the newer time | An old value looks new. This was there before Wave B | Proven. `DiagnosticSensorCatalogBuilder.cs:78` |
| B9 | If the car says an item is not supported but still answers, the words are shown as "Supported" | Hides a contradiction the plan wanted shown | Proven. `DiagnosticSensorCatalogBuilder.cs:90` |
| B10 | Items shown in words ("EOBD") are "unavailable" in their history and "no decoder" in the missing list. Readiness has no history | Two screens disagree. Names such as "Pid 0x1C" are not plain words | Proven |
| B11 | The distance to a limit also counts an end of the scale, such as 0, as a real limit | A count of 2 with limits 0 to 100 reads "2 from the nearest limit", like a near failure | Proven |
| B12 | Some units are claimed too strongly. GM shows `82` as ppm in places, and `02` to `06`, `81` and `83` to `86` as plain numbers, but all are labelled "count" | Wrong or odd unit, and the code comment says both sources agree | Read. `ObdSelfTestText.cs:39` |
| B13 | `014F` and `0150` can report a different largest value for pressure, airflow and oxygen sensors. Those values are still decoded the usual way | Possible wrong numbers, if this car uses them | Proven with invented data. Unknown for this car |
| B14 | Focus needs 4 values or fewer, but 6 are ticked at the start and the screen never says so. The rate counts one reading per module, not per request | Most people would never get focus. The rate reads high when two modules answer | Read. `AcquisitionMonitor.xaml.cs:535` |
| B15 | A `22` definition is accepted without a level or licence | CAR-52 wanted both for every maker-specific read | Read. `VehicleDefinitionLoader.cs:433` |

### Gaps, not bugs

- `0908` stays raw. It needs a second source or the standard itself (D-20).
- Fault texts cover 27 codes. The rest say "no explanation". They name SAE J2012 as the source, but the repository has no record that anyone here read it.
- The long-reply part of the adapter check was never built. CAR-69 makes it less important.

## 3. Repair packages

All are software only, tested with a pretend adapter. No new kind of request is added.

| ID | Work | Fixes | Size | Accepted when |
|---|---|---|---|---|
| **CAR-69** | Ask every standard item the car lists once, whether ticked or not. Order: faults, short items, live values start, then long replies between live rounds | B1, B2 | M | `0101`, `0103` and an unticked item are each asked once. Nothing the car did not list is asked. With a freeze on `0904`, values read before it are saved |
| **CAR-70** | Reply count: off by default, forgotten on reconnect, and dropped after any reply that is not usable. Such a reply does not remove the value. Say on screen when focus is on. Count the rate per request | B5, B6, B14 | S | Every bad reply in section 2 goes back to the normal form. A new connection starts without counts |
| **CAR-71** | Stop waits for the running request to finish, within the existing time limit | B3 | S | Stop, wait 10 seconds, start again: it records. A silent adapter still ends clearly |
| **CAR-72** | Honest results: all-zero tests, scale-end limits, units, contradictions, time of the last good value, one wording everywhere, and a warning when `4F` or `50` is not zero | B4, B8 to B13 | M | One test for each row. An all-zero test says "no result; it may not have run". No test text says "pass" |
| **CAR-73** | Keep module identity out of AI answers unless switched on. Require level and licence for `22` too | B7, B15 | S | Planted calibration ID, check number and module name never appear by default |

**About repeats in CAR-70:** ADR 0004 point 12 forbids asking again after a damaged reply. So the value is skipped for that round and asked the normal way in the next one. That is a small new exception and needs your yes (D-21).

## 4. Order for everything that is left

| Step | Packages | Why here |
|---|---|---|
| 1 | CAR-69, 71, 72, 73, 70 | Repairs. 69, 70 and 71 change the same files, so one after another. 72 and 73 are separate |
| 2 | **CAR-48: first test** | Needs step 1 and your approval (D-13). Its result may change everything below |
| 3 | CAR-54 | New screens. Splits the big live screen into smaller files, which later packages need |
| 4 | CAR-55, 56, 57 | Health check, self-tests and misfires, graphs |
| 5 | CAR-59, then 60 | Rules, then comparison with your own recordings |
| 6 | CAR-61, then 62 | More AI tools, then findings for the AI |
| 7 | CAR-58 | Guided tests. Before step 5 if fuel use is your main complaint |
| 8 | CAR-63 to 67 | Other modules. Needs D-16 and a good first test |
| Blocked | CAR-68 | Fault codes from ABS, airbag and body. No named source |

CAR-54 and CAR-61 do not need the car, so they can start while you wait for a good day to test.

**If the first test shows that your adapter...**

| Result | Then |
|---|---|
| Is refused by Windows or the app's permission check | Stop. Design another identity check. Never skip the gate |
| Freezes on long replies | Self-tests and misfires are not available with it. Use the ESP32 unit or a better adapter |
| Is slower than 3 readings a second | No oxygen sensor graphs with it. Warm-up, trims and voltage still work |
| Works well | Measure the reply count next. Then decide about other modules (D-16) |

## 5. Decisions needed

| # | Question | My recommendation |
|---|---|---|
| **New: repairs** | Start CAR-69 to CAR-73? | Yes, as one branch, like the last two waves |
| **D-21 (new)** | Keep the reply count off until your adapter has been measured, and allow the small exception in CAR-70? | Yes to both. The normal form is slower but better understood |
| **D-13** | Allow the parked first test? | Yes, after the repairs are merged |
| **D-19** | May AI tools return your car's data to Claude or Codex? | Yes, after CAR-73 |
| **D-20** | Buy SAE J1979-DA? | Wait for the first test. It shows which items are still raw on your car |

One question only you can answer: by "higher mpg", do you mean the car uses **more** fuel than before? If so, the useful data is fuel trims, warm-up, airflow and oxygen sensors, and CAR-57 and 58 should come first. A dragging brake or low tyre pressure can also raise fuel use, and engine data will not show either.

## 6. Still unproven

Everything about the real adapter and car: whether Windows allows the port, the real speed, long replies, which items this car answers, and every value's accuracy.
