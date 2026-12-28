# Making a release

A release is the owner's decision. Nothing here publishes anything by itself, and a merge, a release, a license and a visibility change each need the owner's explicit yes.

## Owner decisions first

| Question | Why it blocks or matters |
|---|---|
| License | Chosen by the owner: [PolyForm Noncommercial 1.0.0](../../LICENSE.md) with [paid commercial licences](../../COMMERCIAL.md). Have a lawyer check it before charging anyone. |
| Who can download | Everyone, once the repository is public. Before that, and before each release, check that nothing personal or restricted is in the history, branches, issues, logs or artifacts ([PUBLICATION.md](../PUBLICATION.md)). |
| Live car reading | The setup program holds the car build. Gates G1 to G5 are unpassed ([SAFETY.md](../SAFETY.md)). |
| Signing | Unsigned, Windows SmartScreen warns on first run. Signing needs a certificate in the owner's name. |

## Tools

- The .NET 10 SDK named by `global.json`.
- [Inno Setup 6.7.3](https://github.com/jrsoftware/issrc/releases/download/is-6_7_3/innosetup-6.7.3.exe), only on the computer that builds. SHA-256 `9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732` (as listed by winget for `JRSoftware.InnoSetup` 6.7.3). Read its [license](https://jrsoftware.org/files/is/license.txt).

Why Inno Setup: one `.exe`, a familiar wizard, install for one user without administrator rights, and an uninstaller, from a short script. It is not part of the app and adds no package to it. The script refuses any other version.

## Build

1. Merge what belongs in the release. Check out that commit of `main`, with no changes in the folder.
2. `pwsh -File tools/verify-all.ps1` passes.
3. Build (use the new number):

```powershell
pwsh -File tools/build-installer.ps1 -Version 0.1.0
```

The result is `artifacts\installer\OpenVehicleLab-Setup-0.1.0.exe` with its `.sha256`. The build checks that the app carries its own .NET and that no file holds this computer's user or project folder. A version ending in `-changed` in the app's title means the folder had changes: do not release it.

## Try the setup program

On a Windows user or virtual machine without .NET: install, open, **Try the demo**, **Ask AI** shows commands, install again over it, uninstall. Do not connect an adapter. Write down what was done and what was not.

Tried on 2026-12-28 with an uncommitted build, silently, on the build computer (which has .NET): install, start with the demo, install again over it, uninstall. It left no program folder or shortcut and did not touch the permission file or recordings. **Not tried:** the wizard screens by eye, **Ask AI** from the installed app, and a computer without .NET.

The setup program's shortcuts have the same name as those of `Install car app.cmd`: installing replaces them, and uninstalling removes them.

## Publish (only after the owner's yes)

1. Copy [the release notes](NOTES-0.1.0.md) for the new number and fill in the SHA-256.
2. Make a draft, look at it on GitHub, then publish it there:

```powershell
gh release create v0.1.0 artifacts\installer\OpenVehicleLab-Setup-0.1.0.exe artifacts\installer\OpenVehicleLab-Setup-0.1.0.exe.sha256 --target main --title "OpenVehicleLab 0.1.0" --notes-file docs\release\NOTES-0.1.0.md --draft
```
