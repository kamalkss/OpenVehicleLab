# First test card: 2011 Lexus IS250 and the Bluetooth adapter

Print this or keep it on your phone. It is the short form of section 3 of the [plan](IS250_BLUETOOTH_DIAGNOSIS_PLAN.md).
**It gives no permission by itself.** Do it only after you have approved the test (D-13). The repairs it waited for (CAR-69 to CAR-73, [why](IS250_REVIEW_AND_NEXT_STEPS.md)) were merged on 2026-12-20.

## Before you go

- [ ] Handheld code reader and a multimeter in hand.
- [ ] Older Bluetooth adapter: paired in Windows. Bluetooth LE needs no pairing.
- [ ] The app installed with the setup program, or `Install car app.cmd` in the project folder double-clicked once (it ends with **INSTALLED**). The version is in the title of the window: write it down.

## At the car

Parked outdoors, level, **Park**, parking brake, wheels chocked, laptop on battery, cable clear of pedals. Nobody drives.
Open **OpenVehicleLab Car** from the Desktop, then **Monitor** and **Live car**. The app explains each step.

| # | Do | Write down |
|---|---|---|
| 1 | Ignition off, plug in. Ignition on, engine **off** | Warning lamps that are not normally there |
| 2 | Choose the car, **Next**, **Find my adapter**, choose yours, **Use this adapter**. Tick both boxes, **Allow** | The check result |
| 3 | Measure the battery with the meter | The meter voltage |
| 4 | **Start reading**. It takes 2 to 5 minutes, saves and disconnects | Outside temperature |
| 5 | Look at the results and **See sensors** before going on | Faults, and what was not read |
| 6 | Unplug the adapter. Read faults with the handheld reader, then plug the adapter in again | Its codes |
| 7 | Only if all was clean: **Monitor**, **Live car**, **Record with engine running**. Start the engine from cold, **Start reading**. It takes 10 minutes | Start time |
| 8 | During it: lights and heated rear window on for 1 minute, then off. Later about 2,000 to 2,500 rpm for 1 minute, then idle | Meter voltage while they are on |
| 9 | **Finish**. Engine off, ignition off, **unplug the adapter** | Warning lamps at the next start |

## Stop at once if

A new warning lamp or message appears, the engine runs differently, the adapter or socket gets hot or smells, the battery is below 11.0 V with the engine off, coolant goes above normal, the app reports a bus error, or the link drops twice.
Press **Stop**, ignition off, unplug. Do not clear any code. Photograph the dashboard.

## Send back

Press **Export report** and choose a folder. Send `report.html`, `readings.csv` (or `readings-partial.csv`), `summary.txt` and `adapter.txt`. They contain no VIN, address or file paths. For a CSV file that you imported yourself, the names of its columns are included.

If the adapter was not found, did not answer or lost the connection, press **Copy adapter report** instead and paste the text into your message. It says which step failed, why, and how fast the adapter answered.

Add what you wrote down. Never send the recording itself, photos with a number plate or VIN, or the permission file.
