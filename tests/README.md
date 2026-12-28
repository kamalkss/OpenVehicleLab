# Tests

Current test projects (`OVL-006`):
- `OpenVehicleLab.Core.Tests` — NUnit test suite verifying `Core` invariants, compile-time and evaluated-MSBuild architecture dependency boundaries, `OVL-CANON-1` / `OVL-INTERP-1` golden vectors, and CLI smoke behaviour.
- `OpenVehicleLab.Protocol.Tests` — NUnit test suite verifying `OVL-WIRE-1` CRC-32C KAT, COBS boundaries, incremental stream parsing, deterministic fuzzing, 10 Python golden vectors, zero-dependency boundaries, and real compiled C++17-to-C# interoperability mapped into `Core` evidence.
- `OpenVehicleLab.Storage.Tests` — NUnit test suite verifying real-file SQLite WAL/FULL/STRICT/foreign_keys enforcement, rollback/fault-injection, crash recovery, lifecycle regressions, replay/export determinism, CLI characterization, and an `[Explicit]` local offline throughput benchmark.

- `OpenVehicleLab.Adapters.Wire.Tests` — wire adapter session/recording tests, including the real compiled C++ producer streamed through the production adapter into SQLite.
- `OpenVehicleLab.Desktop.Tests` — Desktop harness/lifecycle tests. `tests/DesktopReplaySmoke.cs` is a separate file-based WPF smoke (not in `OpenVehicleLab.slnx`).

## Running everything locally

```powershell
pwsh -NoProfile -File tools/verify-all.ps1        # restore --locked-mode, build, native fixture, all tests, Python oracles, desktop smoke
pwsh -NoProfile -File tools/build-native-fixtures.ps1   # only the C++ producer (needed before `dotnet test` of interop tests)
```

The native C++ fixture producer (`firmware/protocol/build/ovl_wire_fixture_producer[.exe]`) is a gitignored build artifact. Three interop tests **fail by design** (never skip) when it is missing. See [docs/implementation/BATCH-03A/LOCAL_VERIFICATION_GUIDE.md](../docs/implementation/BATCH-03A/LOCAL_VERIFICATION_GUIDE.md).

Ordinary CI runs offline synthetic tests only; hardware-in-loop is a separate gated activity. See [docs/agents/TEST_AND_REVIEW.md](../docs/agents/TEST_AND_REVIEW.md).
