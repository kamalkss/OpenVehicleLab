# Architecture Decision Queue

All entries are **Proposed** or **Deferred** unless explicitly marked **Accepted** by the repository owner. Create only the ADRs required by the active implementation slice — do not generate 18 ADRs ahead of code. Use [docs/adr/TEMPLATE.md](../adr/TEMPLATE.md). Supersede rather than silently rewrite accepted ADRs.

| ADR | Scope | Status | Summary |
|---|---|---|---|
| [0001](../adr/0001-foundation.md) | Foundation baseline | **Accepted (offline scope)** | Initial offline-first monorepo foundation and safety posture (accepted 2026-12-07 for OVL-002–005; hardware/UI/license deferred) |
| [0002](../adr/0002-offline-engine.md) | Offline engine (`OVL-002`–`005`) | **Accepted (offline scope)** | Consolidates modules (`Core`, `Cli`, `Storage.Sqlite`), independent evidence/quality/clock models, single-use source, count+byte bounded ingress, 4-table raw SQLite writer, `OVL-CANON-1` digests, synthetic binary reinterpretation, CLI surface, and parallel Tracks A/B/C (accepted 2026-12-07) |
| [0004](../adr/0004-active-single-transceiver-reader-limits.md) | Car reader: what it may send, and its hardware limits (`G3`) | **Accepted** (2026-12-19; design only) | Own ESP32 unit (D-1), flow control for long replies (D-3), read table `car-read.v3`, physical transmit inhibit, no repeat after a timeout. Electrical review outstanding |
| [0005](../adr/0005-allow-button-writes-the-permission.md) | Allow button writes the local permission (car build only) | **Accepted** (2026-12-23) | One click after two ticks, one device and one build, 4 hours, never renewed automatically. Approves no gate and no car test |
| Deferred (0003+) | Wire framing & USB transport (`OVL-006`) | **Deferred** | Evaluate COBS/CRC-32C vs length-prefix/resync on verified board & SDK |
| Deferred | Desktop UI framework (`OVL-012`) | **Deferred** | Replay-only spike comparing WPF, Avalonia, and WinUI after `OVL-005` |
| Deferred | Bounded offline imports & Track B adapters | **Deferred** | Untrusted import bounds and reviewed existing diagnostic interfaces |
| Deferred | Vehicle profiles & rights (`OVL-014`) | **Deferred** | Data-driven applicability, provenance, redistribution rights, Gate `G4` |
| Deferred | Performance tuning | **Deferred** | Evidence-based tuning only after measured benchmarks identify bottlenecks |
| Deferred | Physical safety gates (`G1`–`G5`) | **Deferred** | Independent electrical/bench/vehicle review records |
| Deferred | License & public release (`OVL-017`) | **Deferred** | Owner license choice (Apache-2.0 vs MIT), history/privacy/claims audit |
| Deferred | Isolated read-only AI / MCP (`OVL-016`) | **Deferred** | Separate least-privilege read-only snapshot process with adversarial evaluation |
