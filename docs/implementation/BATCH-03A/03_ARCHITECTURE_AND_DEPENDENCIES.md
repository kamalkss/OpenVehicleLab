# 03 · Architecture and Dependencies

```mermaid
flowchart TD
    B[Agent 0: baseline + contracts] --> A1[Agent 1 SQLite F-S4]
    B --> A2[Agent 2 Import F-DG1]
    B --> A3[Agent 3 Repro F-T1]
    B --> A4[Agent 4 Resource F-C1..F-FW2]
    B --> A5[Agent 5 Security F-SEC1,F-P1]
    B --> A6[Agent 6 RT1 research]
    A1 & A2 & A3 & A4 & A5 & A6 --> R[Agent 7 independent review]
    R --> I[Agent 0 controlled integration]
    I --> V[Integrated verification]
    V --> H[Handover + RT1 proposal]
```

Architecture constraints retained (no change planned): Core stays portable and owns contracts; `Storage.Sqlite` and adapters depend inward; modular monolith; no new packages; no schema change unless a coordinated decision is recorded here. Any contract or schema change decided during the batch is listed in `14_INTEGRATION_REPORT.md`.
