# OVL-005-CODE-LAYOUT — Focused C# Files and Teaching Guide

- **Status:** Authorized follow-on to OVL-005 by repository owner, 2026-12-08; OVL-005 acceptance separately confirmed by owner in this chat.
- **Base commit:** `a31367584bb6d459953216e3d6d08de9451bf0c2`.
- **Branch:** `codex/ovl-005-code-layout-guide`.
- **Objective:** Organize existing production and test C# declarations so every enum, record/model, entity, interface, class, struct, delegate, and helper type has a dedicated file in its appropriate domain/test folder. Produce an external comprehensive DOCX teaching guide with diagrams that explains the resulting structure, every type, and major service methods.
- **Authorized scope:** File moves and declaration extraction only; preserve behavior, public contracts, serialized values, assembly references, safety boundaries, and tests. Internal nested implementation types may become top-level `internal` implementation types to satisfy one-type-per-file.
- **Allowed repository paths:** `src/**`, `tests/**`, and this task file.
- **External task artifacts:** Design, plan, inventory, ledger, and final DOCX in the current task visualization directory. The guide is not committed into the repository.
- **Non-goals:** New product behavior, new dependencies, hardware/vehicle work, schema/protocol changes, UI, v0.2 features, merge or release.
- **Required verification:** Locked restore, Release build, Release tests, documented offline CLI smoke checks, diff/one-type-per-file audit, and DOCX archive/content checks. Record actual commands, exit codes, test counts and any blockers.
- **Privacy:** Synthetic content only. Do not include real captures, VINs, private paths, credentials, or restricted materials in source or report.
- **Stop:** Finish this scoped task and hand over; do not start another OVL task.
