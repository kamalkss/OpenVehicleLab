## OpenVehicleLab 0.1.0 (first setup program)

Read your car's fault codes and sensor values on your own Windows computer, with plain-word explanations. Your recordings stay on your computer.

**Experimental.** Tested on a computer with pretend adapters. No real car has passed the project's safety checks. It is not certified equipment and never says that a car is healthy.

### Install

Download `OpenVehicleLab-Setup-0.1.0.exe` below and double-click it. Nothing else is needed. Guide: [English](https://github.com/kamalkss/OpenVehicleLab/blob/v0.1.0/docs/setup/INSTALL.md) · [فارسی](https://github.com/kamalkss/OpenVehicleLab/blob/v0.1.0/docs/setup/INSTALL.fa.md)

Windows may warn **Windows protected your PC**, because the program is not signed. Choose **More info**, then **Run anyway**.

### In it

- The car version of the app: check-up, visual map, wiki, sensor cards, car diary, guided tests, report export, a demo without a car.
- **Trends** over months, with your diary repairs marked on the chart.
- **Cockpit gauges** with misfire bars, and **Key moments** to jump through a recording.
- Reading a parked car through an ELM327-type adapter (Bluetooth LE, Bluetooth or USB). Read only.
- Car details for Lexus IS250 2011, Honda Civic 2008 (UK) and Honda CR-V 2015.
- **Generic OBD-II / EOBD Car (Any Make):** standard readings only, for other Japanese and European cars.
- Over Bluetooth LE or USB, when a car's connection type is not fixed, the app tries CAN 500 kbit/s and then K-line. CAN 250 kbit/s is tried only if you tick it, because a wrong speed can cause errors on the car's network.
- Below 11.0 V with the engine off, the app asks the car nothing.
- A read-only connection for AI apps (**Ask AI**).

### Multi-module scan (G4): needs a separate permission

This screen is in the app, but the app has no button that gives its permission. It has only run against pretend adapters, and its module addresses are not checked on any car. A paired Bluetooth (COM port) adapter cannot use it.

- Fault codes from a fixed list of modules for each make group (UDS `0x19`, with KWP `0x18` if a module asks for it). Airbag, camera and broadcast addresses are refused.
- Sensor readings from your own definition file, only for signals already marked as verified.
- A guarded trial of one unverified signal against a standard reading.

Needs 64-bit Windows 10 (version 2004 or newer) or Windows 11.

### License

Free for noncommercial use ([PolyForm Noncommercial 1.0.0](https://github.com/kamalkss/OpenVehicleLab/blob/v0.1.0/LICENSE.md)). Commercial use, for example in a garage, needs a [paid licence](https://github.com/kamalkss/OpenVehicleLab/blob/v0.1.0/COMMERCIAL.md). This is not an open source licence.

SHA-256: `<fill in from the .sha256 file>`
