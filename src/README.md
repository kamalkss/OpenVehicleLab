# Source code

Current projects (`OVL-006`):
- `OpenVehicleLab.Core` — portable `.NET 10` library with zero project or external NuGet package references; owns evidence/quality/clock contracts, deterministic simulator, `OVL-CANON-1` / `OVL-INTERP-1` encoders, bounded recording, replay, and formula-safe CSV export.
- `OpenVehicleLab.Protocol` — portable `.NET 10` library with zero project or external NuGet package references; implements `OVL-WIRE-1` (`COBS + CRC-32C`) framing, message codecs, and bounded incremental stream parsing.
- `OpenVehicleLab.Storage.Sqlite` — single-writer SQLite persistence (`Microsoft.Data.Sqlite` `10.0.15`), 4-table `STRICT` raw schema, OS exclusive `SessionLock`, bounded streaming reader, snapshot exporter, and `ISessionRecovery`.
- `OpenVehicleLab.Cli` (`ovl`) — thin offline command-line host (`preview`, `simulate`, `inspect`, `replay`, `export`) referencing `OpenVehicleLab.Core` and `OpenVehicleLab.Storage.Sqlite`.

Planned later projects (do not create before authorized tasks):
- Later assemblies (`Reporting`, `Desktop`, `Adapters.Esp32`, `Adapters.Obd`, `Mcp`) are created only when their authorized vertical slices require them.

See [docs/ARCHITECTURE.md](../docs/ARCHITECTURE.md) and [docs/tasks/](../docs/tasks/).
