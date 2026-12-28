# 10 - Signal-Processing Foundations for AN1

- **Status:** Educational companion to [09 section 8](09_RT1_TECHNICAL_SPECIFICATION.md). Explains *why* each AN1 method is specified the way it is, with derivations, numerical behaviour, applicability and failure modes. No code in `src/` is changed; all numbers quoted from fixtures are in [`an1_expected.json`](../../../fixtures/synthetic/an1-reference/an1_expected.json) and are reproducible with `python -I an1_oracle.py --check`.
- **Reading order for the owner:** section 1 (data reality) -> 2 (numerics) -> 4 (time weighting) -> 6 (change detection) -> 8 (failure catalogue). Section 9 lists what to study next.
- **Sources:** Welford/Chan/West material is taken from the secondary source S14 in the 09 source register (Wikipedia, accessed 2026-12-17); the primary papers were **not** accessed. CUSUM parameters are from NIST S13. Everything else is mathematics derived here and checked by exact-arithmetic fixtures.

---

## 1. What the data actually looks like

An OBD poll of one PID is a **sample-and-hold measurement taken at an unknown instant inside a request/response window**, delivered at **irregular intervals** that depend on every other channel's latency (single serial adapter, strictly one exchange in flight), quantised to the PID's resolution, and sometimes missing (`NoData`, `Timeout`, malformed). Consequences that drive every choice below:

| Property | Consequence for analysis |
|---|---|
| Irregular sampling (period = sum of all exchange latencies + interval) | Unweighted sample statistics are biased toward densely sampled periods; spectral methods need resampling; derivatives need the true `dt`. |
| Unknown measurement instant (section 4 of doc 09) | Cross-signal alignment has an irreducible uncertainty about equal to the exchange latency; v1 records carry only a request-start proxy. |
| Quantisation | Differences below one resolution step are noise; MAD can collapse to 0 on slowly varying channels. |
| Missingness is informative | `Timeout` bursts correlate with bus load or adapter trouble, not random loss. Never impute. |
| Regime dependence | A coolant-temperature distribution is a mixture over warm-up/steady states; pooling hides structure. |
| Segment discontinuities | Different `ClockSegment`s are different clocks; subtracting their ticks is meaningless. |

---

## 2. Numerically stable mean and variance

### 2.1 The failure of the textbook formula
`s^2 = (sum x^2 - (sum x)^2 / n) / (n-1)` subtracts two nearly equal large numbers when the mean is large relative to the spread. Fixture `A2` uses the four values 4, 7, 13, 16 (exact sample variance 30) shifted by a constant:

| Offset | naive sum-of-squares | two-pass | Welford |
|---|---|---|---|
| 0 | 30 | 30 | 30 |
| 1e8 | 29.3333... | 30 | 30 |
| 1e9 | **0.0** | 30 | 30 |
| 1e12 | **0.0** | 30 | 30 |

A realistic analogue: a battery-voltage channel at `14.0 V` with `0.01 V` noise has `mean/stddev ~ 1400`; with doubles this is still safe, but **absolute tick counters or UTC milliseconds used as values** (offset `~1e12`) are exactly the failure case. AN1 therefore forbids the formula in every window type and tests it with a deliberately failing negative control.

### 2.2 Welford's recurrence
Maintain `n`, `mean_n`, `M2_n = sum (x_i - mean_n)^2`:

```
n += 1
d  = x - mean
mean += d / n
M2   += d * (x - mean)        # uses the NEW mean
```
Why it works: with `mean_n = mean_{n-1} + d/n` and `d = x_n - mean_{n-1}`, expanding `sum (x_i - mean_n)^2` gives `M2_n = M2_{n-1} + d (x_n - mean_n)`. Every term added is a product of two *deviations* (small), never a difference of large sums. Variance is `M2/(n-1)` (sample) or `M2/n` (population). Cost O(1) per sample, O(1) memory. Fixture `A1` hand check: values 2,4,4,4,5,5,7,9: mean 5, squared deviations 9,1,1,1,0,0,4,16, `M2 = 32`, population variance 4, sample variance 32/7.

### 2.3 Merging partitions (Chan-Golub-LeVeque)
For aggregates `(nA, meanA, M2A)` and `(nB, meanB, M2B)` with `d = meanB - meanA`:
```
n    = nA + nB
mean = (nA*meanA + nB*meanB) / n        # weighted-average form
M2   = M2A + M2B + d^2 * nA * nB / n
```
Derivation sketch: write each deviation about the combined mean as `(x - meanA) + (meanA - mean)`, sum squares, the cross term vanishes because the deviations about a group's own mean sum to zero, leaving the `d^2 nA nB / n` between-group term. The weighted-average mean avoids the instability of `meanA + d*nB/n` when `nA ~ nB` (noted in S14). Fixture `A3`: 4000 deterministic integers at offset `1e9`, 16-way merge relative error `1.2e-11` against `1.6e-11` for the single pass: merging does not cost accuracy.

### 2.4 Sliding windows: why not subtract
The *removal* recurrence (`mean' = (n mean - x_old)/(n-1)`, `M2' = M2 - (x_old - mean)(x_old - mean')`) subtracts large quantities and accumulates rounding error. Fixture `A3`, window of 50 at offset `1e9`: removal max relative error `7.8e-9`, two-stack `7.0e-10` over 4000 steps (an informal longer scratch run to 200,000 steps showed error wandering between roughly `1e-9` and `1e-8` for removal and `1e-11` to `1e-10` for two-stack, i.e. **no catastrophic divergence observed but a consistent 10-100x gap**; that scratch run is not committed).

**Two-stack aggregator:** keep a *back* aggregate that is only added to, and a *front* stack where each entry stores the aggregate of itself plus everything older in the stack (suffix aggregates). Pop from the front; when it empties, rebuild it from the back items in one O(w) pass (each item merged once -> amortised O(1)). Query = `merge(front.top, back)`. No subtraction anywhere, so the error is that of a short merge chain. Alternative: recompute the retained window exactly each evaluation (O(w)); for the small window sizes AN1 uses (tens to hundreds) it is also acceptable and simplest to verify. Choice in spec: two-stack by default, exact recompute allowed, bare removal forbidden without periodic exact recompute.

Complexity table:

| Operation | Naive recompute | Removal | Two-stack |
|---|---|---|---|
| update | O(w) | O(1) | amortised O(1), worst-case O(w) (rebuild) |
| memory | O(w) | O(w) (needs the queue) | O(w) |
| error behaviour | exact | drifts | merge-chain bounded |

### 2.5 Higher moments
Skewness/kurtosis (not in AN1.0) need the Pebay/Terriberry generalisation of the same merge; adding them later does not change the window machinery.

---

## 3. Order statistics: median and MAD

- **Median** is robust (breakdown point 50%): up to half the window can be corrupted without moving it arbitrarily. Even `n`: mean of the two middle values; this is a definition choice recorded in the finding parameters.
- **MAD** `= median(|x_i - median|)`. For Gaussian data `sigma ~ MAD / Phi^-1(0.75) = 1.4826 * MAD` (`1/0.6744897501960817 = 1.482602218505602`; the oracle's `MAD_SIGMA_CONSTANT`). Fixture `A1`: absolute deviations from the median `4.5` are `2.5, .5, .5, .5, .5, .5, 2.5, 4.5`; sorted `.5 x5, 2.5, 2.5, 4.5` (eight values); the median is the mean of the 4th and 5th values `(0.5+0.5)/2 = 0.5`, so `mad_unscaled = 1/2` and scaled sigma `0.7413`.
- **Degeneracy:** quantised channels often yield `MAD = 0` (more than half the values equal). Then scaled MAD says "zero spread" while the channel clearly varies. Spec: report `Degenerate`, fall back to IQR or the mean absolute deviation, never divide by it.
- Cost: sort O(w log w); for large windows an order-statistics tree or two-heap structure gives O(log w) updates, deferred until measurement shows need.

---

## 4. Time weighting and sampling

### 4.1 Why unweighted means mislead
Fixture `B1` (`t=[0,1,3,4]`, `v=[10,20,10,30]`, window end `5`): unweighted mean `17.5`; sample-and-hold mean `(10*1 + 20*2 + 10*1 + 30*1)/5 = 18`; trapezoid (linear between polls) over `[0,4]` is `65/4 = 16.25`. The three answers differ by 10% from one tiny series; irregular sampling is the norm in RT1.

**Default = sample-and-hold (zero-order hold):** a polled value is the best available belief until the next reply; it never invents values between polls and never uses a future sample. Trapezoid/linear interpolation assumes smoothness the evidence does not support; it is therefore an opt-in analysis, not a default.

Hold limit `H`: a value must not be held indefinitely; if the next sample is later than `t_i + H` (adapter stall, timeouts) the interval beyond `H` is **uncovered**, excluded from the weighted statistics and reported as lost coverage. Fixture `D1`: samples at `0,1,2,5,6`, `H = 1.5`, window `[0,7)`: coverage `1+1+1.5+1+1 = 5.5` of 7 = `11/14`; the 3 s gap `(2,5)` is flagged with gap factor `2.5` and period `1`.

### 4.2 Weighted variance
With weights `w_i = dt_i`: `mu_w = sum w x / sum w`, `Var_w = sum w (x - mu_w)^2 / sum w` (population-type). Fixture `B1`: deviations `-8, 2, -8, 12` with weights `1,2,1,1` -> `(64 + 8 + 64 + 144)/5 = 56`. Incremental form is West's weighted Welford (`S += w (x - mean_old)(x - mean_new)`, `W += w`). Using durations as *reliability* weights vs *frequency* weights changes the unbiased denominator; AN1 defaults to the population form and states the denominator in the finding.

### 4.3 Rate of change
Three different things people call "rate":
1. **Pairwise finite difference** `(x_{i+1}-x_i)/(t_{i+1}-t_i)`: fixture `B1` -> `10, -5, 20`.
2. **Endpoint average** `(x_n - x_0)/(t_n - t_0)`: `5` (this is what `SignalSummaryStatistics.AverageRateOfChangePerSecond` computes today).
3. **Least-squares slope** over the window: `3` (exact, `sum (t-tb)(x-xb) / sum (t-tb)^2 = 30/10`).
They answer different questions (instantaneous / net / trend). Noise amplification: for independent noise `sigma`, `Var(x_{i+1}-x_i) = 2 sigma^2`, so a pairwise rate has standard deviation `sqrt(2) sigma / dt`: halving `dt` *doubles* the rate noise. With quantised `x` (step `q`) the smallest non-zero pairwise rate is `q/dt`, so fine-grained derivatives of quantised channels are mostly steps. Hence AN1 defaults to OLS slope over a validated window, and exposes pairwise rates only with an explicit `min_dt`.

### 4.4 Sampling theory consequences
A signal polled every `T` seconds can only represent content below `1/(2T)` Hz; faster dynamics alias into the observed series. With irregular intervals aliasing is not a clean fold, but the rule survives: **polling-rate choices are an analysis decision**. RT1's per-channel measured period (section 7 of doc 09) is therefore part of the evidence for any spectral claim. AN1.0 contains **no frequency-domain method**; resampling and spectra are deferred.

---

## 5. Gaps, validity, missingness

- **Gap** = observed interval larger than `g` times the expected period (parameter, not constant). Distinguish: *scheduled slip* (RT1 recorded `ScheduleSlip`), *transport loss* (quality events), *signal unsupported* (capability state), *ECU silence* (`NoData`/`Timeout` samples). Each produces a different counter; AN1 never merges them.
- **Window validity** is a conjunction of explicit thresholds (`n_min`, `c_min`, `g_max`). An invalid window yields **no statistic** with a named reason. This is what prevents "statistics from three samples" from being reported alongside "statistics from three thousand".
- **Missingness mechanisms (vocabulary):** missing completely at random (MCAR), at random given observed data (MAR), not at random (MNAR). OBD polling failures are plausibly MNAR (load-dependent), so complete-case analysis is itself biased; the project policy is therefore *report, do not repair*.
- **No imputation, no forward fill, no interpolation** inside AN1. Sample-and-hold is an *interpretation of coverage*, not data creation, and is bounded by `H`.

---

## 6. Change detection

### 6.1 CUSUM (tabular, two-sided) - NIST S13
With target `mu0` and reference value `k`:
`S+_i = max(0, S+_{i-1} + x_i - mu0 - k)`, `S-_i = max(0, S-_{i-1} + mu0 - k - x_i)`; alarm when either exceeds `h`. Rule of thumb from the handbook: `k = delta*sigma/2` where `delta*sigma` is the smallest shift worth detecting; `h` about 4-5 `sigma`. Fixture `C1` (target 0, `k=1/2`, `h=3/2`, input `0,0,1,2,3,0,0,0`): `S+ = 0,0,1/2,2,9/2,4,7/2,3`, first alarm at index 3. Note the sticky tail: after the excursion ends `S+` decays by `k` per step (here `1/2`), so **alarm persistence reflects accumulated evidence, not that the shift is ongoing**; AN1 reports alarm *onset* and the index where the statistic returns below `h`.

Applicability: needs `mu0` and `sigma` from a *separate declared baseline* (otherwise the test chases its own data); assumes roughly independent, identically distributed deviations (the NIST page does not state iid explicitly); autocorrelated signals (thermal systems) produce far more false alarms than the nominal rate. For AN1 the baseline is a finding parameter (`baseline_window`, `mu0`, `sigma`), and **absence of a baseline is `InsufficientEvidence`**.

### 6.2 Page-Hinkley
`m_t = sum_{i<=t} (x_i - mean_i - delta)` where `mean_i` is the running mean up to `i`; `M_t = min(m_0 = 0, m_1, ..., m_t)`; `PH_t = m_t - M_t`; alarm when `PH_t > lambda`. It is the same one-sided sequential-test idea as CUSUM with the in-control mean *estimated online*, which makes it usable without a baseline but **slower and drifting when the baseline itself moves**. Fixture `C1` on a 10 -> 14 step (`delta=1`, `lambda=6`): `PH = 0,0,0,0,11/5, 58/15, ...`, first alarm at index 7 (the exact list is in the JSON). The primary reference (Page 1954) was not accessed; the **normative definition for this project is the oracle code**, stated above, including the `m_0 = 0` convention in the running minimum (conventions differ between texts, so a conformance test must use these).

### 6.3 Choosing between them
| Situation | Prefer |
|---|---|
| Known nominal target and spread (calibration-like channel) | CUSUM |
| Unknown baseline, want "has the level shifted since the start of this window" | Page-Hinkley (accept slower response) |
| Slow drift is the interest | OLS slope with validated window, not either detector |
| Heavy autocorrelation | Pre-whiten or report as exploratory; do not present nominal false-alarm rates |

False-alarm / detection-delay trade-off is characterised by the average run length (ARL) in the literature; AN1 does **not** quote ARLs because the assumptions fail on real vehicle data; it records parameters so a user can reproduce any alarm.

---

## 7. Cross-signal correlation and operating regimes

### 7.1 Alignment
Different channels have different poll instants. Pair each sample of A with the latest B sample at or before it, rejecting pairs older than `max_age` (zero-order hold). Interpolating B onto A's times would use a *future* B sample and create apparent correlation from smoothing; it is excluded. Fixture `E1`: A at `0..5 s`, B at half seconds `5,7,9,11` (so `B = 2A+1`), `max_age = 1 s`: `t=0` has no prior B, `t=5` is stale (age `1.5 s`), four pairs remain, `r = +1` exactly (`r^2 = 1/1`); negating B gives `r = -1`; with `max_age = 2/5 s` every pair is dropped -> `InsufficientEvidence`.

### 7.2 What correlation cannot say
- **Not causation**; two signals driven by a third (engine speed) correlate without influencing each other.
- **Trends create spurious correlation**: two monotonic warm-up curves correlate near 1 regardless of relation. Use detrended or differenced data, or per-regime windows.
- **Lag** matters (thermal and fuel-trim responses lag load); AN1.0 reports zero-lag association only and refuses lag scans (the maximum over many lags is optimistically biased).
- **Alignment uncertainty** `~` sum of both samples' latency half-widths; if it exceeds the signals' fastest time constant the correlation is not interpretable.
- `r` requires nonzero variance in both series; otherwise `Sxx*Syy = 0` -> `InsufficientEvidence`.

### 7.3 Operating-regime awareness
A statistic that mixes regimes is a mixture, not a property. Fixture `F1`: the target's mean is `232/3 = 77.3` while stationary, `179/2 = 89.5` while moving, `590/7 = 84.3` pooled - the pooled number describes neither. Regime labels come from a **conditioning signal held at the sample instant** (speed `== 0`), with the conditioning signal's own freshness required. Regime definitions are parameters; AN1 never infers regimes by clustering. Transition periods (first `s` seconds after a regime change) can be excluded by an explicit `settle` parameter.

---

## 8. Failure-mode catalogue

| Failure | Where it bites | Mitigation in spec |
|---|---|---|
| Catastrophic cancellation | any variance with large offset | Welford/Chan only; negative-control test |
| Subtraction drift in sliding windows | long runs | two-stack or exact recompute |
| Unequal sampling bias | means, variances | time-weighting with hold limit `H` |
| Latency bias | alignment, rates | nominal time semantics + uncertainty; refuse v1 for sub-latency work |
| Stale holds | stalled adapter looks "stable" | `H` clipping, coverage |
| Quantisation | MAD, rates, correlation | `Degenerate`, `min_dt`, IQR fallback |
| Non-stationarity | CUSUM/PH false alarms | baseline parameters, regime split |
| Autocorrelation | all alarm rates | declared limitation; no nominal false-alarm claims |
| Segment mixing | tick arithmetic | per-segment windows; throw on cross-segment delta |
| Silent zero | missing -> 0 | no sentinels; `InsufficientEvidence` |
| Spurious correlation | trending pairs | regime/detrend, report association only |
| Float non-determinism | replay | fixed order, no parallel reduction, canonical serialisation |
| Overflow of mantissa beyond `2^53` | fixed-point -> double | reject, do not round |

---

## 9. Known defects in the committed fixtures and open points (honest list)

1. **Corrected during this workstream:** the first draft of `A1-basic-stats.note_mad` carried a wrong hand computation (`1.5`); the numeric `mad_unscaled = 1/2` was always correct. The wrong note was present in the first fixture commit (`76f6eed`) and fixed in `an1_oracle.py` with the JSON regenerated in the following documentation commit. It is listed here because it shows why every expected value must be re-derived by hand, not trusted from generated text.
2. The `finite_difference_rates` and `endpoint_average_rate` fixtures exist to *contrast* definitions; AN1 conformance is judged on the definition selected in the finding parameters, not on all three.
3. No fixture exercises hold clipping inside a *mean* (only inside coverage, `D1`). Add one before implementing T14.
4. Page-Hinkley convention (`m_0 = 0`, running mean including the current sample) is project-defined; if the owner prefers another convention the oracle must change first.
5. Cross-platform float parity (x64/arm64, .NET JIT) is unmeasured.

## 10. What to study next
1. Higham, *Accuracy and Stability of Numerical Algorithms* (summation and variance chapters) and the Chan-Golub-LeVeque analysis (S14 reference list) - to understand error bounds rather than observed errors.
2. Sequential analysis: CUSUM and ARL (NIST handbook chapter, then a textbook treatment) - to learn why alarm rates degrade under autocorrelation.
3. Time-series basics: sampling/aliasing, irregular-sample methods (Lomb-Scargle) - prerequisite for any later frequency analysis.
4. Robust statistics: breakdown point, MAD, Hampel filters.
5. Causal inference basics - to word findings so they never imply causation from correlation.
