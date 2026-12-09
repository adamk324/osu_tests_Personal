"""Approximate osu!standard judgement of a cursor/key trajectory.

Not a pixel-perfect copy of the game: no notelock, simplified slider ticks and
spinner rules. Good enough to score practice attempts; the real verdict is
watching the exported replay in lazer.
"""
from __future__ import annotations

import math

import numpy as np

from .beatmap import CENTER, Beatmap


def _spinner_rps(od: float) -> float:
    return 3 + 0.4 * od if od < 5 else 2.5 + 0.5 * od


def judge(bm: Beatmap, times: np.ndarray, cursor: np.ndarray, held: np.ndarray) -> dict:
    """times (T,), cursor (T,2), held (T,) bool -> result dict."""
    t0, dt = float(times[0]), float(times[1] - times[0])
    T = len(times)

    def idx(t):
        return int(np.clip(round((t - t0) / dt), 0, T - 1))

    held = np.asarray(held, dtype=bool)
    press_idx = np.nonzero(held & ~np.concatenate([[False], held[:-1]]))[0]
    press_t = times[press_idx]
    used = np.zeros(len(press_idx), dtype=bool)

    r = bm.radius
    w300, w100, w50 = bm.windows
    results, errors = [], []

    for o in bm.objects:
        if o.kind == "spinner":
            a, b = idx(o.time), idx(o.end_time)
            d = cursor[a:b + 1] - np.array(CENTER)
            ang = np.unwrap(np.arctan2(d[:, 1], d[:, 0]))
            dang = np.diff(ang) * held[a + 1:b + 1]
            spins = abs(dang.sum()) / (2 * math.pi)
            need = max((o.end_time - o.time) / 1000 * _spinner_rps(bm.od), 0.5)
            ratio = spins / need
            results.append(300 if ratio >= 1 else 100 if ratio >= 0.75 else 50 if ratio >= 0.5 else 0)
            continue

        # --- head (circle or slider head)
        lo = np.searchsorted(press_t, o.time - w50)
        hi = np.searchsorted(press_t, o.time + w50, side="right")
        head = 0
        for k in range(lo, hi):
            if used[k]:
                continue
            c = cursor[press_idx[k]]
            if math.hypot(c[0] - o.x, c[1] - o.y) <= r:
                used[k] = True
                err = press_t[k] - o.time
                errors.append(err)
                e = abs(err)
                head = 300 if e <= w300 else 100 if e <= w100 else 50
                break

        if o.kind == "circle":
            results.append(head)
            continue

        # --- slider body: ticks, repeats, end (end checked 36ms early like stable)
        checks = []
        if o.tick_interval > 0:
            for s in range(o.slides):
                st = o.time + s * o.span_duration
                k = 1
                while k * o.tick_interval < o.span_duration - 10:
                    checks.append(st + k * o.tick_interval)
                    k += 1
                if s < o.slides - 1:
                    checks.append(st + o.span_duration)
        checks.append(max(o.end_time - 36, o.time))
        cts = np.array(checks)
        ball = o.pos_at(cts)
        ii = np.clip(np.round((cts - t0) / dt).astype(int), 0, T - 1)
        ok = held[ii] & (np.linalg.norm(cursor[ii] - ball, axis=1) <= 2.4 * r)
        ratio = (int(head > 0) + int(ok.sum())) / (1 + len(cts))
        results.append(300 if ratio >= 1 else 100 if ratio >= 0.5 else 50 if ratio > 0 else 0)

    res = np.array(results)
    n = max(len(res), 1)
    combo = best = 0
    for v in res:
        combo = combo + 1 if v > 0 else 0
        best = max(best, combo)
    return {
        "results": res,
        "n300": int((res == 300).sum()), "n100": int((res == 100).sum()),
        "n50": int((res == 50).sum()), "miss": int((res == 0).sum()),
        "acc": float(res.sum() / (300 * n)),
        "max_combo": best,
        "unstable_rate": float(np.std(errors) * 10) if errors else 0.0,
    }
