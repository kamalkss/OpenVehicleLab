# Architecture — Consolidated Direction (v0.3, Offline Scope Accepted)

- **Status:** Offline architectural direction accepted by owner (Gate `G0` accepted); `OVL-001`–`OVL-006H-B`, `OVL-D01`, `OVL-D02` (`PR #27`), `OpenVehicleLab.Desktop` (`PR #28`–`#33`), and `OVL-S1` (`PR #34`) and Batch 02 (`OVL-S3`, `OVL-D1`–`OVL-D5`, `F-A1`, `V1`; `PR #35`, merge commit `e5af2ae`) are merged on `main`. Batch 03A (audit-finding remediation, security and publication readiness) is in progress and not yet merged. OpenVehicleLab is simplified to a local-first single-user Windows diagnostic workbench (`OpenVehicleLab.Desktop` WPF UI + CLI + SQLite) with remote CI/CD workflows removed. Physical USB/hardware opening, flashing, enhanced OEM DIDs, AI/MCP, and license selection remain deferred/unauthorized, and all physical safety gates (`G1`–`G5`) remain unpassed.
- **Note on Wire Adapter (`OpenVehicleLab.Adapters.Wire`):** `WireObservationSource` supports EOF completion by default and an explicitly selected `TerminalMessage` completion policy (`OVL-006H-B`) for persistent streams; cooperative I/O cancellation limits apply. Physical USB verification remains gated (`OVL-006H-B` checkpoint).
- **Baseline:** Refines [ADR 0001](adr/0001-foundation.md) and supersedes the split draft [docs/architecture/V0.2.md](architecture/V0.2.md). Note: architecture document version `v0.3` is independent of product release numbering (`Product v0.1` offline baseline `OVL-001`–`OVL-005` is merged on `main`; Product v0.2/v0.3 slices remain in incremental delivery).
- **Normative details:** Decisions in [ADR 0002](adr/0002-offline-engine.md); exact data/lifecycle/storage rules in [docs/contracts/EVIDENCE.md](contracts/EVIDENCE.md); replay/digest rules in [docs/contracts/CANONICAL.md](contracts/CANONICAL.md); deferred wire framing in [docs/contracts/WIRE.md](contracts/WIRE.md); physical gates in [docs/SAFETY.md](SAFETY.md).

## 1. Architectural style

OpenVehicleLab is a **local-first modular monolith** using ports and adapters, capability-oriented vertical slices, explicit dependency inversion, bounded asynchronous processing, evidence-first persistence, pure versioned decoding, and thin application hosts.

Explicitly excluded from the architecture:
- Microservices, Kafka, RabbitMQ, Redis, Kubernetes, cloud databases.
- Generic repository frameworks, MediatR (without demonstrated necessity), event-bus frameworks, full CQRS infrastructure, multiple database-provider abstractions.
- Dynamic executable plugin loaders, runtime scripting engines, service-locator patterns, reflection-based wiring as a substitute for explicit composition.
- Generic arbitrary transmit APIs (`Send(byte[])`), remote network listeners, and AI hardware authority.

## 2. Logical data-flow architecture

Arrows represent **data flow**, not unrestricted command authority. Replay composition never instantiates physical adapters; future MCP reads only approved read-only snapshots in an isolated process.

```mermaid
flowchart TD
    SIM[Synthetic source] --> SOURCE[Source contract]
    IMP[Future file importer] --> SOURCE
    VCI[Future approved diagnostic adapter] --> SOURCE
    ESP[Future gated ESP32 adapter] --> SOURCE

    SOURCE --> VAL[Validation and ownership]
    VAL --> QUEUE[Bounded ingress]
    QUEUE --> RECORD[Recording coordinator]
    RECORD --> STORE[Single-writer evidence store]

    STORE --> RAW[Committed raw evidence]
    RAW --> REPLAY[Replay and integrity verification]
    RAW --> DEC[Versioned interpretation]
    RAW --> QUERY[Evidence queries]

    DEC --> FIND[Future diagnostic findings]
    QUERY --> CLI[CLI]
    REPLAY --> CLI
    DEC --> CLI

    QUERY --> REPORT[Future reports]
    QUERY --> DESKTOP[Future desktop]
    FIND --> DESKTOP

    RAW --> SNAPSHOT[Future approved read-only snapshot]
    SNAPSHOT --> MCP[Isolated MCP process]
```

## 3. Compile-time assembly dependencies

Compile-time project references always point **inward** toward `OpenVehicleLab.Core`. Executable hosts act as composition roots and may reference concrete adapters only to wire approved use cases.

```mermaid
flowchart BT
    CLI["OpenVehicleLab.Cli (OVL-002)"] --> CORE["OpenVehicleLab.Core (OVL-002)"]
    CLI -. "OVL-004+" .-> SQLITE["OpenVehicleLab.Storage.Sqlite (OVL-004)"]
    SQLITE --> CORE

    CTESTS["OpenVehicleLab.Core.Tests (OVL-002)"] --> CORE
    STESTS["OpenVehicleLab.Storage.Tests (OVL-004)"] --> SQLITE
    STESTS --> CORE

    REPORT["Future: OpenVehicleLab.Reporting"] -.-> CORE
    DESK["OpenVehicleLab.Desktop (WPF)"] --> CORE
    DESK --> SQLITE
    ESP["Future: OpenVehicleLab.Adapters.Esp32"] -.-> CORE
    OBD["Future: OpenVehicleLab.Adapters.Obd"] -.-> CORE
    MCP["Future: OpenVehicleLab.Mcp"] -.-> CORE
```

### Assembly boundaries
- **OVL-002 (initial):** `src/OpenVehicleLab.Core`, `src/OpenVehicleLab.Cli`, `tests/OpenVehicleLab.Core.Tests`. Deterministic simulation initially lives inside `Core` (portable, zero external I/O).
- **OVL-004 (persistence):** Add `src/OpenVehicleLab.Storage.Sqlite` and `tests/OpenVehicleLab.Storage.Tests`. Do not create a generic `Infrastructure` project or empty placeholder assemblies.
- **Desktop (`src/OpenVehicleLab.Desktop`):** Windows WPF (`net10.0-windows`; the optional car build uses `net10.0-windows10.0.19041.0` for Bluetooth LE) diagnostic workbench consuming `Core` and `Storage.Sqlite` directly (read-only replay + offline synthetic demo generation; zero CLI subprocess calls).
- **Future assemblies:** `Adapters.Esp32`, `Adapters.Obd`, `Reporting`, `Mcp` are created only when an authorized vertical slice requires them.
- **Core prohibitions (enforced by automated architecture tests from OVL-002):** `Core` must not reference SQLite, WPF, Avalonia, WinUI, serial/USB libraries, ESP32 details, reporting frameworks, cloud SDKs, AI providers, or executable hosts.

## 4. Parallel delivery tracks

Custom embedded hardware is decoupled from software and practical vehicle-data progress. All three tracks share Core evidence contracts without forcing artificial blocking, while preserving all safety gates in [docs/SAFETY.md](SAFETY.md):

- **Track A — Software:** Offline evidence engine (`OVL-002`–`005`), versioned reinterpretation, semantic comparison, static offline HTML reporting, and future desktop workbench (`OVL-012`).
- **Track B — Practical vehicle data (gated):** Bounded offline imports of existing diagnostic/oscilloscope exports, existing reputable diagnostic interfaces after applicable review, exact vehicle applicability verification, and reference comparisons.
- **Track C — Embedded engineering (gated):** Exact ESP32 board and SDK verification, USB transport and wire framing spike (`OVL-006`), golden vectors, electrical protection review, isolated bench passive capture (`G1`), and vehicle passive validation (`G2`). A design draft for a CAN FD unit, not built: [car unit V2](hardware/car-unit/CAR_UNIT_V2_CANFD_ISOLATED_SPEC.md).

## 5. Key architectural pillars (pointers to normative contracts)

- **Evidence & Quality Model ([contracts/EVIDENCE.md](contracts/EVIDENCE.md)):** Separates evidence origin (`Synthetic | Physical | Unknown`), acquisition method (`Generator | LiveAdapter | FileImport`), execution mode (`Recording | Replay | Analysis`), representation, and provenance. Separates capability availability, sample validity (`Valid(0)` ≠ `Missing`), view-time freshness, and capture completeness. Original observations are immutable; interpretations are versioned projections.
- **Time & Ordering ([contracts/EVIDENCE.md](contracts/EVIDENCE.md)):** Authoritative stream order is writer-assigned `AppendIndex`. Monotonic ticks are scoped to explicitly registered `ClockSegment`s. UTC wall clock never determines event order; cross-device clock alignment is never invented.
- **Bounded Pipeline & SQLite Storage ([contracts/EVIDENCE.md](contracts/EVIDENCE.md)):** Single-use source consumption, item-count and payload-byte bounded ingress, explicit known/unknown loss accounting, dedicated single SQLite writer per session (because `Microsoft.Data.Sqlite` async methods execute synchronously), minimal 4-table raw-only schema (`session`, `metadata`, `clock_segments`, `records`), atomic batch + cursor commit, and recovery that distinguishes live writers from abandoned sessions.
- **Canonical Serialization & Replay ([contracts/CANONICAL.md](contracts/CANONICAL.md)):** Distinguishes **Evidence digest** (canonical original evidence), **Interpretation digest** (derived results + decoder/definition identity), and **Artifact checksum** (exported file bytes). Replay never composes physical adapters.
- **Deferred Areas:** Desktop UI toolkit (WPF vs Avalonia vs WinUI — replay-only spike after `OVL-005`), static offline HTML reporting (no web server or remote assets), diagnostic findings (hypotheses + alternatives + evidence links), isolated read-only MCP process (no transmit/shell/write authority), wire protocol framing (`COBS/CRC-32C` vs length-prefix/resync spike in `OVL-006`), and performance benchmarks (provisional workloads: `100`, `1,000`, `5,000` synthetic observations/s — targets, not measured results).
