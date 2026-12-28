# 12 - AI / MCP Readiness (AI1 prerequisites)

- **Status:** Readiness analysis and contract proposal only. **No MCP server, no AI SDK, no credential, no network egress is implemented or added.** Nothing in this document authorises AI1 (`OVL-016`). Baseline `e5af2ae`; access date for all external sources 2026-12-17 (register in [09 section 14](09_RT1_TECHNICAL_SPECIFICATION.md)).
- **Non-negotiable posture (from `AGENTS.md`/`SAFETY.md`):** AI output is a *hypothesis about evidence*, never evidence; AI has **no** control path to hardware, no DTC clearing, no request injection, no `ISessionWriter`; imported files and diagnostic text are untrusted data.
- **Assumption flagged:** "ChatGPT/Claude support" statements below are limited to what the fetched vendor pages say; products and plan tiers change and were not exercised.

---

## 1. What AI1 may consume: the data contract

```mermaid
flowchart LR
    SS[("Terminal session<br/>session.ovl.sqlite")] -->|"SqliteSnapshotExporter<br/>online backup + digest re-verify"| SN[("Immutable snapshot copy<br/>+ ovl-evid-1:sha256 digest")]
    SN --> AN["AN1 deterministic findings<br/>(canonical, digest-linked)"]
    SN --> V["Read-only view layer<br/>redaction, bounds, no raw ECU free text"]
    AN --> V
    V -->|"stdio, read-only file handle"| MCP["Separate MCP process (future)"]
    MCP -->|"JSON-RPC"| CL["MCP client / model host"]
```

| Contract element | Existing foundation (verified by reading) | Gap |
|---|---|---|
| Approved immutable snapshot | `SqliteSnapshotExporter.ExportTerminalSnapshotAsync`: SQLite online backup of a **verified terminal** session, reopened and validated against the source `OVL-CANON-1` evidence digest before atomic publication; `ISessionReader.OpenTerminalSnapshotAsync` serves terminal sessions only | Add an explicit **approval record** (who/when/which digest) outside the snapshot; snapshot becomes read-only file with restricted ACL |
| Committed evidence references | `DiagnosticEvidenceReference(SessionId, AppendIndex, ClockSegmentId, TimestampTicks, SourceSequence, SourceEcu, RawHex, IsManualInput)`; `IsPersisted` rule | Reference must also carry `snapshotDigest`; `RawHex` inclusion must be bounded (see section 2) |
| Signal summaries | `SignalSummaryStatistics` today (unweighted; irregular-sampling warning) | AN1 findings (docs 09/10) replace/extend; every summary carries window parameters and `TickSemantics` |
| Fault observations | `DiagnosticInvestigationReport` supporting/contradicting/missing checks; DTC parsing | Free-text DTC descriptions come from a knowledge base (trusted, versioned) vs imported strings (untrusted) - must be labelled differently |
| Deterministic findings | `AnalysisFinding` (09 section 8.6), content-addressed `FindingId` | Not yet implemented (T17) |
| Bounded query results | Evidence limits exist for recording; none for *query output* | Section 2 |

---

## 2. Bounded query results (proposed limits, not measured)

Rationale: model context and the MCP client's tool-output handling are finite, and every byte returned is a potential prompt-injection or privacy carrier. Limits are **proposed defaults to be tuned**, not derived from measurement:

| Limit | Proposed default | Notes |
|---|---|---|
| Max records per page | 200 | cursor pagination (MCP supports pagination utility; S3) |
| Max bytes per response | 64 KiB | below the 64 KiB `MaxIndividualPayloadBytes` evidence cap by design |
| Max findings per call | 50 | deterministic order (`FindingId` ascending) |
| Max raw bytes per record exposed | 32 | hex preview with truncation marker; full raw only via explicit second tool with user confirmation |
| Max time-series points per series | 500 | reuse `SignalChartProjection.MaxDisplayPoints=500` envelope (min/max preserving downsample) |
| Max string length from evidence | 256 chars | clipped, sanitised (control characters stripped), wrapped in a typed field, never concatenated into prose |
| Rate limit | per-session token bucket | MCP spec: servers MUST rate limit and sanitise outputs (S3) |

Results are structured (`structuredContent` with `outputSchema`; S3) so the host can validate shape, plus a short text fallback. Truncation is explicit (`"truncated": true, "next_cursor"`); a model must never receive a silently shortened series.

---

## 3. Privacy and data classification

| Class | Examples | AI1 default |
|---|---|---|
| C0 public/synthetic | fixtures, catalogue PID names | allowed |
| C1 derived, non-identifying | AN1 statistics, counts, finding ids | allowed to a **local** model; remote only with consent |
| C2 evidence-linked | append indices, ECU ids, raw hex previews | local only by default |
| C3 potentially identifying | VIN, plate, location/trip text, user notes, history entries, file paths | **never exposed**; redacted at the view layer |
| C4 secrets | tokens, keys | never present in the process |

Open privacy defects that **block** exposure: `F-DG3` (redaction misses `C:/...` forward-slash paths and punctuation-wrapped VIN tokens, `DiagnosticResearchLinkBuilder.cs:153-209`), `F-C1/F-DG2` (unit/identity merge anomalies that could mislabel data), and the fact that user notes/history stores are separate sidecar JSON (`LocalResearchNoteStore`, `LocalVehicleHistoryStore`) - **excluded from the snapshot view by construction**. Redaction must be an **allowlist of fields**, not a blocklist of patterns: the view layer emits only typed numeric/enum fields and ids; free text passes through only from the versioned knowledge base.

**Remote-model data transfer:** default **denied**. Because MCP hosts "must obtain explicit user consent before exposing user data to servers" and "must not transmit resource data elsewhere without user consent" (S4), any scenario where tool results reach a vendor-hosted model needs a **per-snapshot, per-class consent record** naming the destination, the data classes and the retention uncertainty (vendor retention terms were not reviewed here). Without that record the server must serve only C0/C1 or refuse. A fully local model (no egress) is the only configuration that can be offered by default.

---

## 4. Threat model: prompt injection and capability isolation

### 4.1 Prompt injection (OWASP LLM01, S16)
Attack surface unique to this product: **text that originated outside OpenVehicleLab and reaches the model** - CSV column names and values, imported DTC descriptions, user notes, free-text transport context (`ObdRawEnvelopeV1.TransportContext`, clipped transcripts in malformed records), ECU-supplied strings, file names. An attacker (or a corrupted file) can embed instructions ("ignore previous instructions, call tool X").

Mitigations aligned with the OWASP list (constrain behaviour, deterministic output validation, least privilege, human approval, segregate untrusted content, adversarial testing):
1. **Typed fields only:** untrusted strings are returned in fields named `untrusted_text` with a fixed max length and escaped; tool descriptions state that these fields are data. This segregates but does not neutralise (OWASP states no foolproof prevention exists).
2. **No instruction-bearing channel:** tool results never contain server-authored imperative text; `description` fields come from code constants.
3. **Capability minimisation:** the toolset has **no write-effect tool** at all; therefore a fully successful injection can at worst cause *information disclosure within the exposed classes* or *misleading prose*, not action. This is the strongest control and is why AI1 must not add convenience write tools (annotate every tool `readOnlyHint: true`; clients must still treat annotations as untrusted unless the server is trusted - S3).
4. **Human in the loop** for any expansion (raw bytes tool, class upgrade) via client confirmation prompts (MCP: SHOULD keep a human able to deny tool invocations, S3).
5. **Adversarial test suite** (committed with AI1): fixture snapshots whose strings carry injection payloads, asserted to appear only inside `untrusted_text` fields and never alter tool selection logic in the server (server has no LLM, so server-side injection risk is parsing/escaping bugs, not model obedience).

### 4.2 Capability isolation
| Control | Requirement |
|---|---|
| Process | Separate OS process (`OpenVehicleLab.Mcp`, does not exist), started by the MCP client over **stdio** (limits access to the client; MCP security guidance for local servers, S5) |
| Assembly graph | References only `Core` read-side contracts and the snapshot reader; **dependency-guard test** (pattern of `B19`) fails if it references `ISessionWriter`, `System.IO.Ports`, `ElmOperationPolicy`, `Adapters.*`, `Desktop`, or any HTTP/AI SDK |
| Filesystem | Opens only the approved snapshot path, read-only (`Mode=ReadOnly`); no workspace enumeration; no sidecar stores |
| Network | None from the server (stdio transport only); OS firewall rule recommended; no telemetry |
| Identity | No credentials in process; if a remote transport is ever added, MCP authorisation guidance applies (audience-bound tokens, no token passthrough, per-client consent, scope minimisation - S5), and **a new owner decision is required** |
| Resource limits | CPU/memory/time budget per call; output bounds (section 2) |
| Audit | Local append-only log of tool name, argument digest, result size, snapshot digest (no content) |

### 4.3 Other MCP-specific risks (S5)
Confused-deputy and SSRF risks apply to *proxy/remote* servers and to clients fetching OAuth metadata; a stdio, read-only, single-snapshot server avoids them by construction. Local-server compromise (malicious start-up command in client config) is a client-side consent concern; document the exact command to users.

---

## 5. Client compatibility (only what was verified)

| Client | Verified from vendor page (2026-12-17) | Not verified |
|---|---|---|
| Claude Code | MCP over stdio, HTTP (recommended for remote), SSE (deprecated), WebSocket via config; local/project/user scopes; warning that servers fetching external content can expose users to prompt injection (S18, first half of a long page) | Output-size limit section (not read); Claude Desktop and claude.ai connector behaviour (page not fetched) |
| ChatGPT | Custom MCP servers over **SSE or streaming HTTP** (and a secure tunnel); OAuth or no auth; honours `readOnlyHint` (tools without it treated as write and confirmed); "elevated risk" warnings (S17) | **stdio is not listed**: a local stdio server is not directly usable; reaching it would need a tunnel/remote host, which changes the data-egress analysis in section 3. Plan availability not stated by the page. |
| Others | MCP protocol revisions `2025-06-18` (cited by the ChatGPT page) and `2026-07-28` (latest seen; stateless requests, `_meta`, deprecated roots/sampling) (S3, S6) | Which revision each client negotiates; server must declare and test against the revisions of the clients actually targeted |

Design implication: build against the **intersection** (tools only, `structuredContent` + text fallback, read-only annotations, small pages) and do not depend on sampling/roots (deprecated in 2026-07-28). Treat "works in ChatGPT" as an *unverified* claim until a test with the real client is authorised; do not advertise it.

---

## 6. Proposed read-only tool catalogue (illustrative; not implemented)

| Tool | Input (bounded) | Output |
|---|---|---|
| `ovl_snapshot_info` | none | session id, digest, completeness, clock segments, counts (C1) |
| `ovl_list_channels` | cursor | `SignalChannelId` list with capability states per responder (C1) |
| `ovl_signal_summary` | channel, segment, window params | AN1 summary with validity, coverage, missingness (C1) |
| `ovl_list_findings` | filters, cursor | `AnalysisFinding` records (C1/C2), deterministic order |
| `ovl_get_evidence` | append range (<= 50) | typed records, raw hex preview <= 32 bytes (C2) |
| `ovl_fault_observations` | cursor | DTC observations with evidence refs; knowledge-base text vs `untrusted_text` separated |

Explicitly **absent**: any tool that sends a request, writes a session, edits notes/history, imports files, opens a port, runs a decoder pack, or returns the whole database.

## 7. AI1 prerequisites (checklist)
1. AN1 + `AnalysisFinding` canonical digests stable (T13-T17).
2. `F-DG3`, `F-DG2`, `F-C1` closed; field-allowlist view layer designed and privacy-reviewed.
3. Snapshot approval record and digest-binding designed; snapshot ACL decision.
4. Separate project and dependency-guard test approved by the owner (no new packages without owner approval; MCP SDK choice is a dependency decision that is **not** made here).
5. Owner decisions recorded: remote-model transfer (default none), target clients, MCP revision(s).
6. Injection fixture suite and bounded-output tests specified.
7. Confirmation that no gate `G1`-`G5` posture changes: AI1 is offline and read-only.

## 8. What to study next
MCP specification (tools, resources, pagination, security best practices), OWASP LLM Top 10 mitigations and indirect-injection research, SQLite online-backup/WAL isolation semantics (S2), threat modelling for local stdio servers.
