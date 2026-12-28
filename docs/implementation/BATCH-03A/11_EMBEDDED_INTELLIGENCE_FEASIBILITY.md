# 11 - Embedded-Intelligence Feasibility Appendix (ESP32-S3)

- **Status:** Feasibility analysis only. **No firmware was read for this appendix beyond what the audit documents quote, no firmware was changed, no hardware was touched, and no performance was measured.** Every statement about speed, latency, jitter, memory pressure or accuracy on the device is therefore a *hypothesis or a design constraint*, never a result. Where a number appears it is either (a) arithmetic on a hypothetical model (labelled), (b) a vendor-reported figure (labelled, not reproduced as a project claim), or (c) a value taken from official documentation (cited to the source register in [09](09_RT1_TECHNICAL_SPECIFICATION.md) section 14, accessed 2026-12-17).
- **Target identity caveat:** the project's board is *reported* as ESP32-S3 `N16R8` (16 MB flash, 8 MB PSRAM by the usual module naming). Exact module, flash capacity and PSRAM mode are **not physically verified** (audit finding `F-FW1`, `docs/tasks/OVL-006H-B.md`); the committed `sdkconfig.defaults` hard-codes 16 MB flash. Nothing below may be relied on until `OVL-006H-B` records the real identity.
- **Scope boundary:** the device in this repository is a CAN capture/synthetic-wire device (`OVL-WIRE-1`, host USB link). The ELM/STN acquisition studied in doc 09 runs entirely on the Windows host and does **not** involve the ESP32. Embedded analysis would operate on device-side CAN/wire observations after `G1`/`G2`.
- **Hard rules (from `docs/SAFETY.md`/`AGENTS.md`):** an embedded model is **advisory only**; it cannot gate, trigger, suppress or originate any CAN transmission, DTC clear, actuator, or diagnostic request; no AI hardware control; physical gates unpassed.

---

## 1. Three architectures compared

```mermaid
flowchart LR
    subgraph O1["Option 1: host only"]
        D1["ESP32: capture + wire frames"] --> H1["Windows host: record, AN1, findings"]
    end
    subgraph O2["Option 2: lightweight features on device"]
        D2["ESP32: capture + integer features (mean/var/min/max/count/gap)"] --> H2["Host: record raw + features, recompute, AN1 advanced"]
    end
    subgraph O3["Option 3: optional embedded inference"]
        D3["ESP32: capture + features + quantised model (advisory score)"] --> H3["Host: record raw + features + score, independent host re-inference/verification"]
    end
```

| Criterion | 1. Host only | 2. Deterministic features on device | 3. Embedded inference + host verification |
|---|---|---|---|
| Evidence integrity | Best: raw bytes are the only truth; analysis is a projection | Good if features are **derived, labelled, recomputed on host** and raw is always kept | Same as 2, plus model output is a third-class (advisory) artifact |
| Firmware change risk | None | Moderate: new code in the capture path (CPU time, stack, jitter on the capture task) | High: runtime + model + arena + scheduling isolation |
| Host/device parity burden | None | Moderate: integer features can be **bit-exact** (section 3) | High: quantised float semantics, op kernels, version coupling |
| Latency benefit | None; host latency bounded by USB and scheduling (unmeasured) | Possible bandwidth reduction (send aggregates, not samples) - **only if the link is the bottleneck, which is unmeasured** | Possible on-device alerting; value unproven for this product |
| Testability today | Full (offline, deterministic, doc 09 fixtures) | Host-side bit-exact oracle possible now; on-device unverifiable until `G1` | Needs trained model, dataset (none synthetic that is representative), hardware |
| Alignment with project policy | Matches ("immutable raw, versioned interpretation") | Acceptable with provenance of feature version | Acceptable only as advisory with independent verification |
| Recommendation | **Default now** | Revisit after `G1` and after a measured need | **Research only**, behind a separate task and review |

No option is chosen *for implementation* in this appendix; the table is the evidence for an owner decision.

---

## 2. Platform facts that constrain the design (official documentation)

| Topic | Fact (source) | Design consequence |
|---|---|---|
| PSRAM mapping | ESP32-S3 can map up to 32 MB external RAM into the address space; modes: memory-map only, capability allocator (`MALLOC_CAP_SPIRAM`), or `malloc()` default (ESP-IDF stable guide, S7: **v6.1.1**; repo uses **v5.4.5**, so re-verify against the 5.4.5 page) | Large buffers (model arena, history) can live in PSRAM; hot per-sample state must not |
| PSRAM and flash cache | PSRAM access is impossible while the flash cache is disabled (e.g. during flash writes) and raises an exception (S7) | Any code that runs while the cache is off (some ISRs, flash writes, NVS) must not touch PSRAM; **inference buffers in PSRAM stall or fault around flash operations** unless the design isolates them |
| DMA | DMA descriptors cannot be in PSRAM; DMA bandwidth to PSRAM is limited (S7) | Capture/USB DMA buffers stay in internal RAM |
| Cache behaviour | Large transfers (> 32 KB) exceed the cache and run at PSRAM speed and can evict cached flash code (S7) | Model weights/activations larger than the cache can slow *other* code; **effect size is unmeasured** |
| Task stacks | `xTaskCreate` stacks and TCBs are internal by default (S7) | Inference task stack must fit internal RAM |
| Watchdogs | IWDT: tick-fed, detects interrupts blocked too long, panic on timeout; TWDT: idle-task monitoring per core, optionally panic; PSRAM raises IWDT default (S8, v5.4.5) | A long non-yielding inference step on a core starves its idle task and can trip TWDT; budget, chunk, or pin to a core without capture duties |
| Timers | `esp_timer_get_time` 1 us resolution, ISR-safe; default timer callbacks run serially in one task so a slow callback delays the rest; ISR dispatch reduces latency but callbacks must be a few microseconds (S9) | Do not run features/inference in timer callbacks; use a worker task with explicit period |
| NN kernels | ESP-NN provides optimised **s8** kernels for conv (incl. 1x1), depthwise conv 3x3/5x5, fully connected, add, mul, pooling; ESP32-S3 uses vector-instruction assembly (S10). Espressif's `esp-tflite-micro` packages TFLite Micro with ESP-NN for IDF 5.3-6.0 (S11). | An int8 1D-CNN built from these ops is *plausible*; **operator coverage for any specific model must be confirmed by conversion and a build**, not assumed |
| TFLM constraints | no OS requirement, no libc requirement, **no dynamic allocation**, limited op subset, 32-bit platform (S12) | Static tensor arena sized at build time; model change = re-size = new build |
| Vendor performance claims | ESP-NN page reports large speed-ups vs C reference on S3 (S10) | **Not reproduced and not used as project claims.** Any latency figure for this project requires measurement on the verified module |

---

## 3. Fixed-point deterministic features (Option 2)

### 3.1 Why integers sidestep the numerical hazard
Doc 10 explains that the naive variance fails in *floating point* because of cancellation. In exact **integer** arithmetic `n*sum(x^2) - (sum x)^2` is exact and non-negative (Cauchy-Schwarz), and only the final division introduces rounding. So on the device the simple sum/sum-of-squares form is acceptable **if and only if** the accumulators cannot overflow.

Bound (pure arithmetic, no measurement): with raw signal values `|x| <= 2^16` (all standard PID raw magnitudes in the catalogue should be checked against this per signal) and a window of `n <= 2^15` samples: `sum(x^2) <= n * x_max^2 = 2^15 * 2^32 = 2^47`; `n * sum(x^2) <= 2^62 < 2^63`; `(sum x)^2 <= (2^31)^2 = 2^62`. So `int64` is exact. Outside these bounds use `unsigned __int128`/two-limb arithmetic or reduce `n`.

### 3.2 Feature list candidates (all integer-exact or exactly specified rounding)
`count`, `count_valid`, `min`, `max`, `sum`, `sum_sq`, `last`, `last_age_ticks`, `gap_count`, `max_gap_ticks`. Mean/variance are derived on the **host** from `(count, sum, sum_sq)` with the doc-09 exact formulas, so the device never performs rounded division that the host must mimic. Features are emitted with a `feature_set_version` and the window definition (sample or time), never as bare numbers.

### 3.3 Parity contract
Host recomputes every feature from the recorded raw samples with an independent implementation (the Python oracle style of `fixtures/synthetic/an1-reference/`, extended with an integer-feature fixture - **not delivered here, listed as a prerequisite**). Pass criterion for integer features is **bit-exact equality**; any mismatch is a recorded `FeatureMismatch` quality event and the device feature is ignored. Firmware features never replace raw evidence in storage.

### 3.4 Failure modes
Overflow beyond bounds; window semantics drift between firmware and host (clock segment boundaries on device reset: a device reset starts a new `ClockSegment`; features cross it = defect); feature emission delaying the capture task; stale feature after loss events.

---

## 4. Quantised 1D CNN (Option 3) - constraints and arithmetic

### 4.1 What a model would be (hypothetical, for sizing only)
Input: window of `W=128` samples x `C=4` channels, int8. Layers (illustrative): conv1d `k=5`, 16 filters; conv1d `k=5`, 32 filters; global pooling; dense to `K` outputs.
Parameter counts (arithmetic): layer 1 `5*4*16 + 16 = 336`; layer 2 `5*16*32 + 32 = 2,592`; dense `32*K + K` (K=4: 132). Total about 3,060 int8 parameters (approx. 3 KB weights). Activation tensors: layer-1 output `124*16 = 1,984` bytes; layer-2 `120*32 = 3,840` bytes; peak arena depends on the allocator's reuse (TFLM arena planner) - **order of tens of KB, to be measured at build time with the real tool**, not claimed here. These are *teaching numbers* for a made-up network, not a proposal.

### 4.2 Quantisation and parity
Post-training int8 quantisation introduces a bounded deviation from the float model; the deviation must be **measured on held-out synthetic and (later) real data** and recorded with the model. Parity levels:
1. *Integer kernel parity:* the same quantised `.tflite` run by the same TFLM kernels on host (reference build) and device should match the **int8 outputs exactly** if the kernel implementations are bit-exact; ESP-NN optimised kernels vs reference kernels bit-exactness is **not verified here** - must be tested per op.
2. *Model-level parity:* float vs int8 agreement measured as an error distribution, not a single number.
3. *Decision parity:* downstream advisory decisions compared on the verification set.

### 4.3 Model versioning and provenance
Embedded model artifact = `{model_id, sha256 of .tflite, quantisation params, input feature spec version, training data provenance, tool versions (TFLM commit, ESP-NN commit, ESP-IDF version)}`. The device reports `model_id+sha256` in its status record; the host refuses advisory scores whose id/hash is not in an approved registry; scores are stored as `Origin=EmbeddedAdvisory`, linked to the raw window by append-index range, with the host-side independent re-inference result next to it.

### 4.4 Independent host verification
For every advisory score the host re-runs the **same model on the same recorded raw window** (reference TFLM or float model), plus the doc-09 deterministic AN1 on that window. Disagreement beyond the recorded tolerance suppresses the advisory and records a quality event. The embedded score can never be the only support for a finding.

---

## 5. Memory placement (internal RAM vs PSRAM)

| Item | Placement | Reason |
|---|---|---|
| Capture/USB DMA buffers, ISR data | internal | DMA descriptors not in PSRAM; PSRAM unusable with cache off (S7) |
| Task stacks (capture, USB, inference) | internal | default allocation internal; stack in PSRAM needs explicit config (S7) |
| Per-channel feature accumulators | internal | small, hot |
| Model weights (flash, read-only) | flash via cache | normal TFLM practice; large weights contend for cache (S7) |
| Tensor arena | internal if it fits, else PSRAM with accepted slowdown **to be measured** | PSRAM speed vs cache hit rate is workload dependent (S7); hypothesis only |
| History ring buffers | PSRAM allowed | cold data; but never accessed from cache-disabled contexts |

Open measurement items: arena size actually required; internal RAM headroom after the capture/USB stacks (`F-FW1` notes UART0 stack/heap metrics are still unrecorded); effect of PSRAM traffic on capture-task jitter.

---

## 6. Latency, jitter, scheduling isolation, watchdog

None of these can be answered without measurement; the design constraints are:

- **Isolation:** run any analysis on a dedicated task pinned to a core that does not run the capture/USB path (ESP32-S3 is dual core); lowest practical priority; never inside ISR or `esp_timer` task callbacks (S9). Whether the existing firmware already pins tasks this way was **not** established for this appendix.
- **Budgeting:** each analysis step has a worst-case budget; steps that cannot complete within it must yield (chunk the work), because TWDT monitors idle tasks per core and IWDT detects blocked interrupts (S8). A watchdog trip inside the analysis path must not reset the capture path silently: a reset starts a new `ClockSegment` and is evidence of an `UnexpectedReset` (existing `SourceFailureKind`).
- **Jitter measurement plan (for later):** GPIO-toggle or `esp_timer` timestamps around capture-task iterations, with and without the analysis task, over >= 30 repetitions, reporting max and percentile - **to be run only after `OVL-006H-B` identity verification and owner authorization**.
- **Failure containment:** analysis task crash or overrun must degrade to "features absent" (host sees missing feature records), never to dropped capture.

---

## 7. Decision guidance

1. **Now:** Option 1. The host has the full evidence, deterministic analysis is fixture-verified (docs 09/10), and the device change risk and verification burden of Options 2/3 are not justified by any *measured* bottleneck.
2. **After G1 and a measured need** (for example USB bandwidth or host latency proven limiting): Option 2 with integer features, bit-exact host recomputation, features recorded as derived artifacts.
3. **Option 3** only as a research branch with its own task, a labelled synthetic dataset, a reference host implementation and an owner checkpoint; advisory-only, never in the evidence path.
4. In every case: **no firmware change is authorized by this document.**

## 8. Prerequisites before any embedded work
`OVL-006H-B` hardware identity and baseline resource metrics recorded; ESP-IDF v5.4.5 documentation pages re-read for the cited behaviours (several citations above are from the v6.1.1 stable page); integer-feature oracle fixture added; device-status record format extended for feature/model identity (new `OVL-WIRE` version, owner decision); measurement protocol approved; confirmation that Gate `G1` posture permits the planned test.
