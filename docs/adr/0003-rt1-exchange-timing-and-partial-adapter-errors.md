# ADR 0003 — RT1 exchange timing semantics (D-RT1-1) and partial adapter errors (R-F10)

- Status: Accepted with amendments (owner, 2026-12-17)
- Date: 2026-12-17
- Task: Batch 03B part 2 — RT1 T02 (timing stamps, F-R1) and T05 (parser hardening, R-F10)
- Owner decision: D-RT1-1 Option A and R-F10 "keep data and flag the error" were chosen by the owner on 2026-12-17 in plan mode. This ADR is not Accepted until the owner signs it.
- Owner decision (2026-12-17, question 1): error transcripts and discovery evidence are **evidence, not committed observations**. They must be stored separately and must not change `CommittedObservationCount`. Implementing this needs a new record kind, which is a storage-format change; it is not implemented yet and needs explicit go-ahead.
- Owner decision (2026-12-17, question 2): accepted with the two amendments below, as recommended.
  - Amendment 1: this ADR does not authorise the envelope change. Persisting the T02 stamps needs its own decision.
  - Amendment 2: `PartialWithAdapterError` data is excluded from AN1 analysis by default. An analysis may include it only by an explicit opt-in.

## Context

- Each ELM/STN exchange previously stamped one instant: the time the reply was read. The wall clock (`ObservedUtc`) and the monotonic tick were taken at different points, which is finding F-R1.
- A stamp taken only at reply time hides how long the adapter took. Cross-signal alignment needs a bound on that uncertainty.
- Before this change a reply containing both valid ECU data and an adapter error token (for example `CAN ERROR`) was reduced to an error status with no data. That dropped evidence, which violates the rule to preserve immutable raw evidence (N4).
- Facts: the Core now records `LastWriteCompleteElapsed` and `LastReplyCompleteElapsed` on the session (T02, in memory). `ElmResponseStatus.PartialWithAdapterError` exists (T05). Both are tested with a virtual clock.
- Assumptions, unverified: real ELM327/STN adapters' latency distribution. Tests use synthetic transports only.

## Alternatives

1. **Option A (chosen): response-complete as nominal time, half-width `(t4 - t2) / 2` recorded.** The nominal time is when the reply was fully read. The half-width is the bound on the uncertainty. Simple to explain; the nominal time is never earlier than the physical sample.
2. Option B: midpoint `(t2 + t4) / 2` as nominal time. Smaller worst-case error, but harder to explain and not what the adapter's reply proves.
3. Defer: keep the single-stamp behaviour. Rejected: it leaves F-R1 open and keeps evidence loss.

For R-F10, the alternatives were drop the data (current behaviour before this change; rejected because it discards evidence) or keep the data and flag it (chosen).

## Proposed decision

- Nominal sample time of an exchange = `t4` (reply complete, on the session clock). Uncertainty half-width = `(t4 - t2) / 2`, where `t2` = write complete and `t4` = reply complete.
- Historical v1 records (only one stage recorded) keep their single timestamp and are marked with an **unknown, one-sided** uncertainty: the reply was later than the nominal time by an unrecorded latency of at most the configured command timeout. Analyses that need sub-latency alignment must refuse v1 streams or declare the added uncertainty. They must not silently treat the v1 tick as the sample instant.
- Invariant: a reply that contains valid responder data and an adapter error token is kept with status `PartialWithAdapterError`. It is never reported as `Ok`. Consumers that trust only `Ok` exclude it. AN1 excludes it by default and includes it only through an explicit opt-in (amendment 2).
- Responder keys for headerless lines are ordinal (`__anon_0000`, `__anon_0001`, ...) in line order, so identical lines are never merged and keys do not depend on a per-process hash (R-F11).

## Consequences

- Benefits: honest timing with a stated bound; no evidence dropped on error replies.
- Costs: the half-width is held in memory only for now. Persisting it requires a change to the raw envelope (`ovl.obd.raw.v2`, task T07). That change is not made by this ADR and needs its own decision (amendment 1).
- Failure modes: a session that is reset between stages loses the in-memory stamps. Analysis must not assume they exist for records written before the v2 envelope.
- Migration: v1 files stay readable. The uncertainty rule above is applied when reading them.

## Validation

- Tests in `ElmVirtualTimeTests` (virtual clock, no wall-clock sleeps): reply tick equals the virtual instant (400 000 µs); write-complete 0, reply-complete 400 ms, half-width 200 ms.
- Tests in `ElmIsoTpParserTests`: lone First Frame → `TruncatedMultiFrame`; error plus data → `PartialWithAdapterError` with data kept; identical headerless lines → two responders.
- Not verified: persisted envelope fields; real adapter latency; AN1 handling of `PartialWithAdapterError`.

## Reconsideration trigger

- Real-adapter captures show that the reply-complete instant is systematically late enough that the half-width exceeds the sample period, or that the uncertainty bound is violated.
- The owner chooses Option B, or an AN1 requirement needs sub-half-width alignment.
