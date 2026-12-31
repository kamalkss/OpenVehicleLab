# Build and test

Windows, with the .NET 10 SDK named in [global.json](../global.json). No car or hardware is needed.

```powershell
dotnet restore OpenVehicleLab.slnx --locked-mode
dotnet build OpenVehicleLab.slnx -c Release --no-restore
dotnet test OpenVehicleLab.slnx -c Release --no-build
```

Full check (also needs Python 3 and the C++ build tools):

```powershell
pwsh -File tools/verify-all.ps1
```

Run the app with invented data:

```powershell
dotnet run --project src/OpenVehicleLab.Desktop -c Release -- --demo
```

The setup program: [Making a release](release/RELEASING.md).

## More

[Architecture](ARCHITECTURE.md) · [Decisions](adr/) · [Evidence format](contracts/EVIDENCE.md) · [Supported sensors](reference/SUPPORTED_PIDS.md) · [Safety gates](SAFETY.md)
