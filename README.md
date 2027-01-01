<p align="center"><img src="docs/assets/openvehiclelab-logo.png" alt="OpenVehicleLab" width="160"></p>

<h1 align="center">OpenVehicleLab</h1>

<p align="center">Read your car's fault codes and sensor values on your own Windows computer, explained in plain words.</p>

<p align="center">
<img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
<img alt="Status: experimental" src="https://img.shields.io/badge/status-experimental-orange">
<img alt="License: PolyForm Noncommercial" src="https://img.shields.io/badge/license-PolyForm%20Noncommercial-blue">
</p>

<p align="center"><b><a href="https://github.com/kamalkss/OpenVehicleLab/releases/latest">Download for Windows</a></b> · <a href="docs/setup/INSTALL.md">Setup guide</a> · <a href="docs/setup/INSTALL.fa.md">راهنمای فارسی</a></p>

> **Experimental.** Tested on a computer with pretend adapters. No real car has passed the project's safety checks. It does not replace a mechanic.

## Install

1. [Download](https://github.com/kamalkss/OpenVehicleLab/releases/latest) `OpenVehicleLab-Setup-<number>.exe`.
2. Double-click it. If Windows says **Windows protected your PC**, click **More info**, then **Run anyway** (the file is not signed).
3. Open **OpenVehicleLab Car** and click **Try the demo**. No car is needed.

Nothing else to install. To read your own car, follow the [setup guide](docs/setup/INSTALL.md#4-read-your-car).

## What it does

- **Check-up:** fault codes, warning light, self-tests and voltage on one page.
- **Sensors and trends:** live values, graphs and changes over months.
- **Visual map and Wiki:** what each reading says about the car's systems, with offline guides.
- **Car diary:** fuel, repairs and notes beside your readings.
- **Export:** a report you can give to a mechanic, without your VIN.
- **Private:** your recordings stay on your computer. **Ask AI** is optional and sends what the assistant reads to its provider.

## What you need

- 64-bit Windows 10 (version 2004 or newer) or Windows 11.
- To read a car: an ELM327-type OBD-II adapter (Bluetooth LE, Bluetooth or USB).
- Car details are included for the Lexus IS250 (2011), Honda Civic (2008, UK) and Honda CR-V (2015).
- Other Japanese and European cars: standard readings only.

## Safety

Read a car only while it is parked with the handbrake on. The app only reads: it does not clear codes or change anything in the car. It never says that a car is healthy. Details: [safety notes](docs/SAFETY.md).

## License

Free for noncommercial use under [PolyForm Noncommercial 1.0.0](LICENSE.md). Commercial use, for example in a garage, needs a [paid license](COMMERCIAL.md). This is not an open source license. [Third-party notices](THIRD-PARTY-NOTICES.md).

## For developers

[Build and test](docs/DEVELOPING.md) · [Contributing](CONTRIBUTING.md) · [Security](SECURITY.md)
