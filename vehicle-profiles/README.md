# Vehicle profiles

What the project knows about its cars, in words. The JSON files are built into the program (`CarKnowledge` in `OpenVehicleLab.Core`), so the app, the report, the command line and the AI server use the same text.

| File | Holds | Format |
|---|---|---|
| `common/faults.json` | Fault codes with the same meaning for every car. No maker codes (such as P1xxx) | `ovl.car-faults.v1` |
| `common/sensors.json` | Plain name, meaning and group of every sensor the app can read | `ovl.car-sensors.v1` |
| `<car>/car.json` | Name, year, engine, market and connection. Each fact is `confirmed` or `expected` and has a source | `ovl.car.v1` |
| `<car>/faults.json` | Codes explained for this car. It wins over `common`, and it may explain maker codes | `ovl.car-faults.v1` |
| `<car>/sensors.json` | Sensors explained for this car. It wins over `common` | `ovl.car-sensors.v1` |

A folder may also hold `limits.json` (`ovl.rule-thresholds.v1`): limits that some rules need, each with its `source` and `citation`. A car's limit wins over `common`, and a person's own `limits.json` replaces all built-in ones. **None is shipped now** (see below).

`car-profiles.v1.txt` and `car-read-table.v3.txt` are not information files. They are the reviewed lists of how a car may be read, and code is checked against them.

## Rules

- **Information only.** A car file cannot add a request, choose a connection, unblock a car or mark a car as verified. Only `limits.json` sets a limit, and only a cited one. Unknown names are refused, and tests prove it.
- Write in your own words. No text from a standard or a manual, and no restricted maker data.
- The meaning of every code and every sensor needs **two public documents that were read** and that agree. When there are not two, leave the code out: the app then says "No explanation is stored for this code." A test counts the sources.
- Possible causes, first checks and safety notes are this project's own general hints. They are marked with the source `ovl-guidance` and no car maker checked them.
- A maker's document is often about other years or countries. Say in `scope` which cars it is about.
- Give no "normal" values. They differ per car and need the maker's own data. A test refuses numbers with a unit.
- No VIN, number plate or personal notes. Those belong in a person's own `my-car.json`, outside this repository.
- One mistake refuses the whole file. The tests load every file here, so a mistake fails the build check.
- A new folder must have the ID of a car in `CarProfile`.

## Limits that are still missing

Rules R4, R5, R6, R7, R8, R10, R11, R13, R14, R15, R19 and R21 are off for all three cars. No public document for these cars and years that was read gives their limits; they wait for the makers' repair information. The further checks of R17, R18 and R20 are off for the same reason.

One document was found and left out: Lexus bulletin L-SB-0035-16 (8 July 2016) gives 13.2 to 14.8 V, but for the 2014 and 2015 IS250 and IS350, not the 2011 car, and measured with a meter at the battery at 2,000 rpm, not by a module at any speed.
