# ADR 0001 — Architecture foundation

Status: Accepted for offline software scope (OVL-002–005) by owner, 2026-12-07; hardware, UI, license, and publication items remain deferred and all safety gates (G0–G5) remain unpassed.

Context: first vehicle Lexus IS250, exact configuration and ESP32-S3 board identity unverified. Need useful offline diagnostics, future adapters, reproducible evidence and safety isolation without excessive upfront projects.

Proposals:
1. Monorepo, modular monolith, portable core and thin Windows shell; .NET 10 LTS. WPF candidate, final UI choice deferred.
2. ESP-IDF hybrid boundary: firmware timing and safety, host interpretation; passive-only initial firmware, no raw TX API.
3. Explicit source capabilities; separate request and scope interfaces; simulation first.
4. Raw evidence, quality and provenance, deterministic replay. SQLite initially, Parquet later.
5. USB initially. Candidate COBS/CRC-32C; decide after throughput and golden-vector spike.
6. Versioned data-driven profiles; exact OEM coverage and rights unknown.
7. AI isolated read-only; public release requires explicit audit and owner decision.

Consequences: fewer early abstractions; possible later infrastructure extraction; firmware/host compatibility tests; no real-car data until validation. Alternatives in ARCHITECTURE.md. No proposal constitutes hardware approval, license selection or test results.
