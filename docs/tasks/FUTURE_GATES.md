# Deferred Work and Physical Gates — Not Authorized by This Document

All work beyond Product v0.1 (`OVL-001`–`005`) is **deferred** and requires its own scoped task brief, accepted prerequisites, safety/privacy review, allowed paths, tests, residual risk record, and explicit owner authorization. See [docs/ROADMAP.md](../ROADMAP.md) and [docs/SAFETY.md](../SAFETY.md).

## Parallel post-v0.1 tracks

- **Track A — Software (offline):** Product v0.2 (declarative versioned definitions, `reinterpret`, `diff`, static offline HTML report without external assets/servers, expanded scenarios, redacted `doctor`) and Product v0.3 (`OVL-012` desktop framework spike comparing WPF/Avalonia/WinUI over replay only).
- **Track B — Practical vehicle data (gated):** Bounded offline file importers (untrusted CSV/log/oscilloscope exports, kept outside Git for real data), exact target vehicle verification (`OVL-009`), and reviewed read-only acquisition via an existing reputable interface (`OVL-011`, Gate `G3`).
- **Track C — Embedded ESP32 engineering (gated):** Board/SDK inventory and USB/wire framing spike with C++/C# golden vectors (`OVL-006`), electrical protection review and isolated bench passive verification (`OVL-007`, Gate `G1`), passive adapter integration (`OVL-008`), and passive vehicle session (`OVL-010`, Gate `G2`).
- **Advanced diagnostics & release:** Read-only DTC/reporting (`OVL-013`, no clearing), enhanced profiles (`OVL-014`, Gate `G4`), oscilloscope analysis (`OVL-015`, Gate `G5`), isolated read-only MCP snapshot consumer (`OVL-016`), and public release audit (`OVL-017`, explicit owner approval).

All physical gates (`G1`–`G5`) remain **unpassed**. No physical work in ordinary CI; no arbitrary transmission, DTC clearing, flashing, security bypass, or unreviewed vehicle connection.
