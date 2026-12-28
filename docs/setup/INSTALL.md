# Set up OpenVehicleLab

[فارسی](INSTALL.fa.md)

This guide is for a car owner. You need no programming and no other software.

OpenVehicleLab is an **experimental** tool. It reads fault codes and sensor values from a car and explains them in plain words. It has been tested with pretend adapters on a computer. **It has not passed the project's safety checks on a real car.** It does not replace a mechanic.

**Price:** free for noncommercial use. Using it to make money, for example on customers' cars in a garage, needs a [paid licence](../../COMMERCIAL.md) first.

## What you need

- A Windows 10 (version 2004 or newer) or Windows 11 computer with a 64-bit Intel or AMD processor. A laptop, if you want to take it to the car.
- To read a car: an OBD-II adapter of the ELM327 type, with Bluetooth LE, Bluetooth or USB.
- To only try the app: nothing else.

## 1. Download

1. Open the [releases page](https://github.com/kamalkss/OpenVehicleLab/releases) and take the newest release.
2. Under **Assets**, click `OpenVehicleLab-Setup-<number>.exe`.

## 2. Install

1. Double-click the file you downloaded.
2. Windows may show a blue box, **Windows protected your PC**. This happens because the program is not signed with a paid certificate. If you downloaded it from the releases page above, click **More info**, then **Run anyway**.
3. Accept the licence, read the page **Please read before you install**, then click **Next** until **Install**.
4. Click **Finish**. The app starts.

It installs for you only and asks for no administrator password. Later you start it with **OpenVehicleLab Car** on the Desktop or in the Start menu.

## 3. Try it without a car

On the **Start** page, click **Try the demo**. The values are invented. Look at **Check-up**, **Visual map**, **Wiki** and **Sensors** to see what the app does.

## 4. Read your car

Do this only if you accept that the app has not been proven on a real car.

**Before you start:** park outdoors, gearbox in **Park** or neutral, handbrake on. Nobody drives while the app is in use. Keep the cable away from the pedals.

1. Plug the adapter into the car's diagnostic socket, usually under the dashboard by the steering wheel. Switch the ignition on. Leave the engine off.
2. In the app, on **Start**, click **Read my car**.
3. Choose your car, then click **Next**. The app has details for the Lexus IS250 (2011), Honda Civic (2008, UK) and Honda CR-V (2015).
4. Click **Find my adapter**, choose yours and click **Use this adapter**. The list can show other people's devices, so choose your own.
5. Tick both boxes and click **Allow**. This lets the app use this one adapter for 4 hours.
6. Click **Start reading**. It takes 2 to 5 minutes, then saves and disconnects by itself.
7. Click **See the check-up**. When you are done, switch the ignition off and **unplug the adapter**.

**Stop at once** (press **Stop**, ignition off, unplug) if a new warning lamp or message appears, the engine behaves differently, or the adapter or socket gets hot or smells.

The app only reads. It does not clear fault codes. An empty list means only that the car reported nothing; it never means the car is healthy.

## Update

Close the app, download the newer setup file and run it. Your recordings and diary stay. The next time at the car, click **Allow** again.

## Remove

Windows **Settings** → **Apps** → **Installed apps** → **OpenVehicleLab Car** → **Uninstall**.

Your own data stays on the computer. To delete it too, remove these two folders (this cannot be undone):

- `OpenVehicleLab-car-workspace` in your user folder: readings of your car and your notes.
- `%LOCALAPPDATA%\OpenVehicleLab`: diary, settings and permissions. Paste that line into the address bar of File Explorer.

## If something goes wrong

| You see | Do this |
|---|---|
| **Windows protected your PC** | Click **More info**, then **Run anyway**, only for a file from the releases page. |
| Your antivirus removes the file | Do not switch the antivirus off. Report it on the project's Issues page. |
| The adapter is not found | Ignition on? Adapter pushed fully in? For Bluetooth without "LE", pair it in Windows first. |
| The reading fails | Click **Copy adapter report** and send that text with your question. |

Never send a photo with your number plate or VIN.

## Check the download (optional)

Each release lists a SHA-256 number. In PowerShell, in your Downloads folder:

```powershell
Get-FileHash .\OpenVehicleLab-Setup-0.1.0.exe -Algorithm SHA256
```

The number must be the same as the one on the release page.
