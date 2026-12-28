# Start Here — Coding Agents

- **Repository:** `kamalkss/OpenVehicleLab` (private; default branch `main`).
- **Verified baseline (historical, 2026-12-07):** PR #1 (`342ee6a`) and PR #7 (`6bdc349`, OVL-001) are **merged** into `main`. Offline architectural direction in ADR 0001 and ADR 0002 for `OVL-002`–`005` was accepted by the owner on 2026-12-07. Deferred hardware, UI, licensing, and publication decisions remain open, and all safety gates (`G0`–`G5`) remain unpassed.
- **Authoritative docs:** Read [AGENTS.md](../../AGENTS.md), [README.md](../../README.md), [docs/ARCHITECTURE.md](../ARCHITECTURE.md), [docs/SAFETY.md](../SAFETY.md), [docs/PUBLICATION.md](../PUBLICATION.md), [docs/adr/0002-offline-engine.md](../adr/0002-offline-engine.md), [docs/contracts/EVIDENCE.md](../contracts/EVIDENCE.md), and [docs/contracts/CANONICAL.md](../contracts/CANONICAL.md). Then read **exactly one** authorized task under [docs/tasks/](../tasks/). Use [TEST_AND_REVIEW.md](TEST_AND_REVIEW.md) for validation and [RISK_REGISTER.md](RISK_REGISTER.md) / [DECISION_QUEUE.md](DECISION_QUEUE.md) for open risks and deferred decisions.

## Current status (2026-12-25)
Offline software up to PR #106 is merged into `main`, including the connect wizard, check-up, sensor cards, guided tests and report export. Car work follows [REAL_VEHICLE_PLAN.md](REAL_VEHICLE_PLAN.md) and, for the IS250 through a Bluetooth adapter, [IS250_BLUETOOTH_DIAGNOSIS_PLAN.md](IS250_BLUETOOTH_DIAGNOSIS_PLAN.md), with the current order in [IS250_REVIEW_AND_NEXT_STEPS.md](IS250_REVIEW_AND_NEXT_STEPS.md). Software packages do not authorize any port open or vehicle connection; the [first-test card](FIRST_TEST_CARD.md) needs explicit owner authorization. All physical safety gates (`G1`–`G5`) remain unpassed.

## Historical status & sequence (up to OVL-006)
- **OVL-001 (completed & accepted):** PR #7 merged (`6bdc349`); offline direction accepted for `OVL-002`–`005`.
- **OVL-002 & OVL-002-R (completed & verified):** PR #8 (`3bee02c`) and PR #10 (`a1ad455`) merged; main CI (`47906984046`) green on Windows and Ubuntu.
- **OVL-003 (completed & verified):** PR #11 (`a067649`) merged; main CI (`47921768207`) green on Windows and Ubuntu.
- **OVL-004 (completed & verified):** PR #12 (`d6f9cc4`) merged; main CI (`48031793874`) green on Windows and Ubuntu.
- **OVL-005-R & Gate G0 (completed & accepted):** PR #15 (`2575f14`) merged; main CI (`48071004545`) green on Windows and Ubuntu; Gate `G0` (Offline Software) accepted by owner (2026-12-08).
- **OVL-006 (in owner review):** Software-only portable `OVL-WIRE-1` binary protocol (`COBS + 0x00 + CRC-32C`) implemented independently in zero-heap C++17 (`firmware/protocol/`), zero-dependency C# (`OpenVehicleLab.Protocol`), and Python 3 stdlib oracle (`fixtures/synthetic/wire-v1/`), with real compiled C++-to-C# interoperability on `task/OVL-006-wire-protocol`.
- **Subsequent tasks (blocked until OVL-006 is reviewed/accepted and separately authorized):**
  - `OVL-007` (Gate `G1` bench), Product v0.2 / Track B / Track C / desktop UI (`OVL-012`) / AI/MCP (`OVL-016`) remain deferred; all physical gates (`G1`–`G5`) remain unpassed.
- Hardware (Tracks B & C), desktop UI (`OVL-012`), and AI/MCP (`OVL-016`) remain deferred.

## Agent roles
- **Implementation:** One approved vertical slice, small diff, negative tests, and exact command outputs.
- **Reviewer:** Independent read-only diff review with file/line evidence; never claim your own work as independent review.
- **Owner:** Approves decisions/ADRs, merges PRs, selects license, authorizes visibility changes, and governs physical gates (`G0`–`G5`).

Work from a clean topic branch (e.g., `task/OVL-002-solution-foundation`). Preserve existing user changes. No autonomous multi-task chains. Stop and report if requirements conflict or safety/privacy is uncertain.
