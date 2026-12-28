#!/usr/bin/env python3
"""
AN1 independent reference oracle (Batch 03A, Agent 6).  Python standard library only.

Purpose: produce hand-checkable EXPECTED VALUES for the deterministic signal-processing
specification in docs/implementation/BATCH-03A/09_RT1_TECHNICAL_SPECIFICATION.md (section 7)
and 10_SIGNAL_PROCESSING_FOUNDATIONS.md.

Design rule: every expected value is computed with exact rational arithmetic
(fractions.Fraction) using the DEFINITIONS (not the streaming algorithms).  Streaming
algorithms (Welford, Chan merge, two-stack window, removal formula) are implemented
separately in floating point and compared against the exact values.  A future C#
implementation must reproduce the exact values within the documented tolerances.

Everything here is fully synthetic.  No .NET, no repository code, no network.

Usage (from this directory):
    python -I an1_oracle.py            # rewrite an1_expected.json
    python -I an1_oracle.py --check    # exit 1 if an1_expected.json differs from regeneration
"""

from __future__ import annotations

import json
import math
import pathlib
import sys
from fractions import Fraction as F

HERE = pathlib.Path(__file__).resolve().parent
OUT = HERE / "an1_expected.json"


# ----------------------------------------------------------------------------- helpers
def fx(x):
    """Serialize an exact value as {exact:'p/q', approx:float}; ints/None/str pass through."""
    if isinstance(x, F):
        return {"exact": f"{x.numerator}/{x.denominator}", "approx": float(x)}
    if isinstance(x, (list, tuple)):
        return [fx(i) for i in x]
    if isinstance(x, dict):
        return {k: fx(v) for k, v in x.items()}
    return x


def fr(seq):
    return [F(v) for v in seq]


# ----------------------------------------------------------------------------- exact definitions
def ref_mean(xs):
    return sum(xs, F(0)) / len(xs)


def ref_m2(xs):
    m = ref_mean(xs)
    return sum(((x - m) ** 2 for x in xs), F(0))


def ref_var(xs, ddof):
    return ref_m2(xs) / (len(xs) - ddof)


def ref_median(xs):
    s = sorted(xs)
    n = len(s)
    return s[n // 2] if n % 2 else (s[n // 2 - 1] + s[n // 2]) / 2


def ref_mad(xs):
    """Unscaled median absolute deviation about the median."""
    med = ref_median(xs)
    return ref_median([abs(x - med) for x in xs])


# MAD -> sigma consistency constant for Gaussian data: 1 / Phi^-1(0.75) = 1.482602218505602
MAD_SIGMA_CONSTANT = 1.482602218505602


def ref_tw_mean_zoh(ts, vs, t_end):
    """Time-weighted mean, sample-and-hold: sample i holds value on [t_i, t_{i+1}); last holds to t_end."""
    total = F(0)
    for i, (t, v) in enumerate(zip(ts, vs)):
        nxt = ts[i + 1] if i + 1 < len(ts) else t_end
        total += v * (nxt - t)
    return total / (t_end - ts[0])


def ref_tw_mean_trapezoid(ts, vs):
    total = F(0)
    for i in range(len(ts) - 1):
        total += (vs[i] + vs[i + 1]) / 2 * (ts[i + 1] - ts[i])
    return total / (ts[-1] - ts[0])


def ref_tw_var_zoh(ts, vs, t_end):
    """Duration-weighted population variance about the duration-weighted mean (reliability-free)."""
    mu = ref_tw_mean_zoh(ts, vs, t_end)
    total = F(0)
    for i, (t, v) in enumerate(zip(ts, vs)):
        nxt = ts[i + 1] if i + 1 < len(ts) else t_end
        total += (v - mu) ** 2 * (nxt - t)
    return total / (t_end - ts[0])


def ref_diffs(ts, vs):
    return [(vs[i + 1] - vs[i]) / (ts[i + 1] - ts[i]) for i in range(len(ts) - 1)]


def ref_ols_slope(ts, vs):
    tb, vb = ref_mean(ts), ref_mean(vs)
    num = sum(((t - tb) * (v - vb) for t, v in zip(ts, vs)), F(0))
    den = sum(((t - tb) ** 2 for t in ts), F(0))
    return num / den


def ref_cusum(xs, target, k, h):
    sp, sn, hi, lo = F(0), F(0), [], []
    first_alarm = None
    for i, x in enumerate(xs):
        sp = max(F(0), sp + x - target - k)
        sn = max(F(0), sn + target - k - x)
        hi.append(sp)
        lo.append(sn)
        if first_alarm is None and (sp > h or sn > h):
            first_alarm = i
    return {"s_hi": hi, "s_lo": lo, "first_alarm_index": first_alarm}


def ref_page_hinkley(xs, delta, lam):
    """Increase-detecting Page-Hinkley with m_0 = 0 included in the running minimum."""
    mean_acc, m, mmin, ph, first = F(0), F(0), F(0), [], None
    for i, x in enumerate(xs):
        mean_acc += x
        mu = mean_acc / (i + 1)
        m += x - mu - delta
        mmin = min(mmin, m)
        ph.append(m - mmin)
        if first is None and (m - mmin) > lam:
            first = i
    return {"ph": ph, "first_alarm_index": first}


def ref_hold_intervals(ts, hold, win_start, win_end):
    """Coverage intervals: sample i covers [t_i, min(t_{i+1}, t_i + hold, win_end)) clipped to window."""
    out = []
    for i, t in enumerate(ts):
        nxt = ts[i + 1] if i + 1 < len(ts) else win_end
        end = min(nxt, t + hold, win_end)
        start = max(t, win_start)
        if end > start:
            out.append((start, end))
    return out


def ref_coverage(ts, hold, win_start, win_end):
    cov = sum((e - s for s, e in ref_hold_intervals(ts, hold, win_start, win_end)), F(0))
    return cov / (win_end - win_start)


def ref_gaps(ts, period, factor):
    """Gap = consecutive-sample interval strictly greater than factor * expected period."""
    return [(ts[i], ts[i + 1]) for i in range(len(ts) - 1) if (ts[i + 1] - ts[i]) > factor * period]


def ref_align_zoh(ta, tb, vb, max_age):
    """For each ta, latest B sample with tb<=ta and (ta-tb)<=max_age.  Returns list of (ta_idx, b_val|None, reason)."""
    out = []
    for i, t in enumerate(ta):
        cand = [(j, tb[j]) for j in range(len(tb)) if tb[j] <= t]
        if not cand:
            out.append((i, None, "no_prior_sample"))
            continue
        j = max(cand, key=lambda c: c[1])[0]
        if t - tb[j] > max_age:
            out.append((i, None, "stale"))
        else:
            out.append((i, vb[j], "ok"))
    return out


def ref_pearson(xs, ys):
    xb, yb = ref_mean(xs), ref_mean(ys)
    sxy = sum(((x - xb) * (y - yb) for x, y in zip(xs, ys)), F(0))
    sxx = sum(((x - xb) ** 2 for x in xs), F(0))
    syy = sum(((y - yb) ** 2 for y in ys), F(0))
    r2 = (sxy * sxy) / (sxx * syy)
    sign = 1 if sxy > 0 else (-1 if sxy < 0 else 0)
    return {"r2": r2, "sign": sign, "r": sign * math.sqrt(float(r2))}


# ----------------------------------------------------------------------------- streaming algorithms (float)
def alg_naive_sample_var(xs):
    n = len(xs)
    s = sum(xs)
    s2 = sum(x * x for x in xs)
    return (s2 - s * s / n) / (n - 1)


def alg_two_pass_sample_var(xs):
    n = len(xs)
    m = sum(xs) / n
    return sum((x - m) ** 2 for x in xs) / (n - 1)


class Welford:
    """Welford (1962) online mean / M2.  Merge is Chan-Golub-LeVeque pairwise combination."""

    __slots__ = ("n", "mean", "m2")

    def __init__(self, n=0, mean=0.0, m2=0.0):
        self.n, self.mean, self.m2 = n, mean, m2

    def add(self, x):
        self.n += 1
        d = x - self.mean
        self.mean += d / self.n
        self.m2 += d * (x - self.mean)

    def remove(self, x):
        """Inverse update.  Valid only if x was previously added; accumulates rounding drift."""
        if self.n == 1:
            self.n, self.mean, self.m2 = 0, 0.0, 0.0
            return
        n1 = self.n - 1
        mean1 = (self.n * self.mean - x) / n1
        self.m2 -= (x - self.mean) * (x - mean1)
        self.n, self.mean = n1, mean1
        if self.m2 < 0.0:
            self.m2 = 0.0

    @staticmethod
    def merge(a, b):
        if a.n == 0:
            return Welford(b.n, b.mean, b.m2)
        if b.n == 0:
            return Welford(a.n, a.mean, a.m2)
        n = a.n + b.n
        mean = (a.n * a.mean + b.n * b.mean) / n  # weighted-average form (stable when n_a ~ n_b)
        d = b.mean - a.mean
        m2 = a.m2 + b.m2 + d * d * a.n * b.n / n
        return Welford(n, mean, m2)

    def sample_var(self):
        return self.m2 / (self.n - 1)


class TwoStackWindow:
    """FIFO sample-count window with O(1) amortized update and NO subtraction (Chan merges only)."""

    def __init__(self, capacity):
        self.cap = capacity
        self.back_items = []  # raw items pushed since last flip
        self.back_agg = Welford()
        self.front = []  # list of (item, suffix_aggregate); pop from end

    def push(self, x):
        if self.size() == self.cap:
            self._pop()
        self.back_items.append(x)
        self.back_agg.add(x)

    def size(self):
        return len(self.front) + len(self.back_items)

    def _pop(self):
        if not self.front:
            agg = Welford()
            for item in reversed(self.back_items):
                agg = Welford.merge(Welford(1, item, 0.0), agg)
                self.front.append((item, Welford(agg.n, agg.mean, agg.m2)))
            self.back_items, self.back_agg = [], Welford()
        self.front.pop()

    def aggregate(self):
        f = self.front[-1][1] if self.front else Welford()
        return Welford.merge(f, self.back_agg)


def lcg_ints(seed, count, modulus):
    """Deterministic integer sequence independent of platform RNGs."""
    state, out = seed, []
    for _ in range(count):
        state = (state * 6364136223846793005 + 1442695040888963407) & 0xFFFFFFFFFFFFFFFF
        out.append((state >> 33) % modulus)
    return out


# ----------------------------------------------------------------------------- fixtures
def fixture_basic_stats():
    xs = [2, 4, 4, 4, 5, 5, 7, 9]  # classic: mean 5, population variance 4
    fxs = fr(xs)
    return {
        "id": "A1-basic-stats",
        "description": "Hand-checkable: sum=40 mean=5; squared deviations 9,1,1,1,0,0,4,16 sum M2=32; population var 4; sample var 32/7.",
        "values": xs,
        "n": len(xs),
        "mean": fx(ref_mean(fxs)),
        "m2": fx(ref_m2(fxs)),
        "population_variance": fx(ref_var(fxs, 0)),
        "population_stddev": math.sqrt(4.0),
        "sample_variance": fx(ref_var(fxs, 1)),
        "median": fx(ref_median(fxs)),
        "mad_unscaled": fx(ref_mad(fxs)),
        "mad_scaled_sigma": float(ref_mad(fxs)) * MAD_SIGMA_CONSTANT,
        "note_mad": "|x-4.5| = 2.5,.5,.5,.5,.5,.5,2.5,4.5 -> sorted .5 x5, 2.5, 2.5, 4.5 -> median = mean of 4th and 5th values = (0.5+0.5)/2 = 0.5",
    }


def fixture_numerical_stability():
    base = [4, 7, 13, 16]  # exact sample variance 30 for any constant offset
    rows = []
    for off in (0, 10**8, 10**9, 10**12):
        xs_f = [float(off + b) for b in base]
        exact = ref_var(fr([off + b for b in base]), 1)  # = 30
        w = Welford()
        for x in xs_f:
            w.add(x)
        rows.append(
            {
                "offset": off,
                "exact_sample_variance": fx(exact),
                "naive_sum_of_squares": alg_naive_sample_var(xs_f),
                "two_pass": alg_two_pass_sample_var(xs_f),
                "welford": w.sample_var(),
            }
        )
    return {
        "id": "A2-numerical-stability",
        "description": "Same 4 values shifted by a large constant. Exact sample variance is 30 for every offset. Naive sum-of-squares loses all precision; Welford and two-pass stay correct.",
        "rows": rows,
        "requirement": "Implementations MUST NOT use sum-of-squares. Welford/Chan results must equal exact within 1e-9 relative at offsets up to 1e9.",
    }


def fixture_merge_and_windows():
    seq = lcg_ints(12345, 4000, 1000)  # integers 0..999
    off = 10**9
    xs = [float(off + v) for v in seq]
    # (a) chunked merge vs single pass vs exact
    parts = [xs[i : i + 250] for i in range(0, len(xs), 250)]
    acc = Welford()
    for p in parts:
        w = Welford()
        for x in p:
            w.add(x)
        acc = Welford.merge(acc, w)
    single = Welford()
    for x in xs:
        single.add(x)
    exact_var = ref_var(fr([off + v for v in seq]), 1)
    # (b) sliding window of 50 samples: removal-formula vs two-stack vs exact recompute
    cap = 50
    rem = Welford()
    ts = TwoStackWindow(cap)
    window = []
    max_rel_rem = max_rel_ts = 0.0
    for x_int in seq:
        x = float(off + x_int)
        if len(window) == cap:
            rem.remove(window.pop(0))
        window.append(x)
        rem.add(x)
        ts.push(x)
        if len(window) >= 2:
            ex = float(ref_var(fr([int(v) for v in window]), 1))
            max_rel_rem = max(max_rel_rem, abs(rem.sample_var() - ex) / ex)
            max_rel_ts = max(max_rel_ts, abs(ts.aggregate().sample_var() - ex) / ex)
    return {
        "id": "A3-merge-and-sliding-window",
        "description": "4000 deterministic LCG integers (0..999) + 1e9 offset. Compares Welford single pass, 16-way Chan merge, and sliding windows (cap 50).",
        "lcg": {"seed": 12345, "count": 4000, "modulus": 1000, "offset": off},
        "exact_sample_variance_all": fx(exact_var),
        "welford_single_pass_rel_error": abs(single.sample_var() - float(exact_var)) / float(exact_var),
        "chan_merge_16_parts_rel_error": abs(acc.sample_var() - float(exact_var)) / float(exact_var),
        "sliding_removal_formula_max_rel_error": max_rel_rem,
        "sliding_two_stack_max_rel_error": max_rel_ts,
        "finding": "At a 1e9 offset the subtraction-based removal window is roughly one to two orders of magnitude less accurate than the merge-only two-stack window (see the two error fields). Spec default: two-stack or exact recompute of the retained window; bare removal is not permitted without periodic exact recompute.",
    }


def fixture_time_weighted():
    ts, vs = fr([0, 1, 3, 4]), fr([10, 20, 10, 30])
    t_end = F(5)
    return {
        "id": "B1-time-weighted",
        "description": "Irregular samples t=[0,1,3,4] v=[10,20,10,30]. Hold (sample-and-hold) to t_end=5: 10*1+20*2+10*1+30*1=90 over 5s -> 18. Unweighted mean 17.5. Trapezoid over [0,4]: (15*1+15*2+20*1)/4 = 65/4.",
        "t": [0, 1, 3, 4],
        "v": [10, 20, 10, 30],
        "t_end": 5,
        "unweighted_mean": fx(ref_mean(vs)),
        "zoh_mean": fx(ref_tw_mean_zoh(ts, vs, t_end)),
        "zoh_population_variance": fx(ref_tw_var_zoh(ts, vs, t_end)),
        "trapezoid_mean_t0_to_t4": fx(ref_tw_mean_trapezoid(ts, vs)),
        "finite_difference_rates": fx(ref_diffs(ts, vs)),
        "ols_slope": fx(ref_ols_slope(ts, vs)),
        "endpoint_average_rate": fx((vs[-1] - vs[0]) / (ts[-1] - ts[0])),
        "note": "ZOH is the default for polled OBD values (value true until the next reply). Trapezoid assumes linear interpolation between polls and is NOT the default.",
    }


def fixture_change_detection():
    xs = fr([0, 0, 1, 2, 3, 0, 0, 0])
    cus = ref_cusum(xs, F(0), F(1, 2), F(3, 2))
    step = fr([10, 10, 10, 10, 14, 14, 14, 14])
    ph = ref_page_hinkley(step, F(1), F(6))
    return {
        "id": "C1-change-detection",
        "description": "CUSUM target 0, k=1/2, h=3/2: S+ = 0,0,1/2,2,9/2,4,7/2,3 -> first alarm at index 3 (2 > 3/2). Page-Hinkley on a 10->14 step, delta=1, lambda=6.",
        "cusum_input": [0, 0, 1, 2, 3, 0, 0, 0],
        "cusum_params": {"target": 0, "k": "1/2", "h": "3/2"},
        "cusum": {"s_hi": fx(cus["s_hi"]), "s_lo": fx(cus["s_lo"]), "first_alarm_index": cus["first_alarm_index"]},
        "page_hinkley_input": [10, 10, 10, 10, 14, 14, 14, 14],
        "page_hinkley_params": {"delta": 1, "lambda": 6},
        "page_hinkley": {"ph": fx(ph["ph"]), "first_alarm_index": ph["first_alarm_index"]},
    }


def fixture_validity_gaps():
    ts = fr([0, 1, 2, 5, 6])
    hold = F(3, 2)
    w0, w1 = F(0), F(7)
    gaps = ref_gaps(ts, F(1), F(5, 2))
    return {
        "id": "D1-window-validity-and-gaps",
        "description": "Samples at t=[0,1,2,5,6], expected period 1 s, max hold 1.5 s, window [0,7). Hold coverage = 1+1+1.5+1+1 = 5.5 of 7. Gap rule dt > 2.5*period flags (2,5).",
        "t": [0, 1, 2, 5, 6],
        "expected_period": 1,
        "gap_factor": "5/2",
        "max_hold": "3/2",
        "window": [0, 7],
        "gaps": [[fx(a), fx(b)] for a, b in gaps],
        "coverage": fx(ref_coverage(ts, hold, w0, w1)),
        "uncovered_seconds": fx(w1 - w0 - ref_coverage(ts, hold, w0, w1) * (w1 - w0)),
        "valid_if": "valid_sample_count >= n_min AND coverage >= c_min; both thresholds are explicit parameters, never defaults hidden in code",
    }


def fixture_correlation():
    ta = fr([0, 1, 2, 3, 4, 5])
    av = fr([1, 2, 3, 4, 5, 6])
    tb = fr([F(1, 2), F(3, 2), F(5, 2), F(7, 2)])
    bv = fr([5, 7, 9, 11])
    pairs = ref_align_zoh(ta, tb, bv, F(1))
    used = [(av[i], b) for i, b, reason in pairs if reason == "ok"]
    xs, ys = [p[0] for p in used], [p[1] for p in used]
    pe = ref_pearson(xs, ys)
    anti = ref_pearson(xs, [F(0) - y for y in ys])
    # tight max-age -> everything stale
    tight = ref_align_zoh(ta, tb, bv, F(2, 5))
    return {
        "id": "E1-cross-signal-correlation",
        "description": "A at integer seconds 0..5 (values 1..6); B polled at half seconds (5,7,9,11). Alignment: latest B at or before each A time, max age 1 s. t=0 has no prior B, t=5 is stale (age 1.5). Four pairs remain, B = 2A+1 -> r = +1 exactly.",
        "a_t": [0, 1, 2, 3, 4, 5],
        "a_v": [1, 2, 3, 4, 5, 6],
        "b_t": ["1/2", "3/2", "5/2", "7/2"],
        "b_v": [5, 7, 9, 11],
        "max_age": 1,
        "pairs": [{"a_index": i, "b": fx(b) if b is not None else None, "reason": reason} for i, b, reason in pairs],
        "n_pairs": len(used),
        "pearson": {"r2": fx(pe["r2"]), "sign": pe["sign"], "r": pe["r"]},
        "pearson_negated_b": {"r2": fx(anti["r2"]), "sign": anti["sign"], "r": anti["r"]},
        "max_age_2_5ths_reasons": [reason for _, _, reason in tight],
        "rule": "n_pairs < n_min -> result is InsufficientEvidence (null), never 0. Correlation is association only, never causation.",
    }


def fixture_regime():
    # Speed (ZOH) defines regime: stationary when speed == 0
    st, sv = fr([0, 10, 20, 30]), fr([0, 50, 50, 0])
    tt = fr([2, 6, 12, 18, 24, 28, 32])
    tv = fr([80, 82, 90, 92, 91, 85, 70])
    in_reg, out_reg = [], []
    for t, v in zip(tt, tv):
        prior = [i for i in range(len(st)) if st[i] <= t]
        speed = sv[prior[-1]]
        (in_reg if speed == 0 else out_reg).append(v)
    return {
        "id": "F1-operating-regime",
        "description": "Target samples are assigned to a regime by the held value of a conditioning signal (speed). stationary = speed==0 (t in [0,10) and [30,..)). Statistics are computed per regime and never pooled.",
        "speed_t": [0, 10, 20, 30],
        "speed_v": [0, 50, 50, 0],
        "target_t": [2, 6, 12, 18, 24, 28, 32],
        "target_v": [80, 82, 90, 92, 91, 85, 70],
        "stationary_values": fx(in_reg),
        "stationary_mean": fx(ref_mean(in_reg)),
        "moving_values": fx(out_reg),
        "moving_mean": fx(ref_mean(out_reg)),
        "pooled_mean_for_contrast": fx(ref_mean(tv)),
    }


def build():
    return {
        "schema": "ovl.an1.reference.v1",
        "origin": "Synthetic",
        "generator": "fixtures/synthetic/an1-reference/an1_oracle.py",
        "exact_arithmetic": "fractions.Fraction",
        "fixtures": [
            fixture_basic_stats(),
            fixture_numerical_stability(),
            fixture_merge_and_windows(),
            fixture_time_weighted(),
            fixture_change_detection(),
            fixture_validity_gaps(),
            fixture_correlation(),
            fixture_regime(),
        ],
    }


def main(argv):
    text = json.dumps(build(), indent=2, sort_keys=True, ensure_ascii=True) + "\n"
    if "--check" in argv:
        current = OUT.read_text(encoding="utf-8") if OUT.exists() else ""
        if current != text:
            print("an1_expected.json differs from regeneration", file=sys.stderr)
            return 1
        print("an1_expected.json matches regeneration")
        return 0
    OUT.write_text(text, encoding="utf-8", newline="\n")
    print(f"wrote {OUT.name} ({len(text)} bytes)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
