"""Minimal osu!standard .osu parser with slider path evaluation."""
from __future__ import annotations

import hashlib
import math
from dataclasses import dataclass

import numpy as np

PLAYFIELD_W, PLAYFIELD_H = 512.0, 384.0
CENTER = (256.0, 192.0)


@dataclass
class HitObject:
    x: float
    y: float
    time: float
    kind: str  # "circle" | "slider" | "spinner"
    end_time: float
    path: np.ndarray | None = None  # (N, 2) evenly spaced points of ONE span
    span_duration: float = 0.0
    slides: int = 1
    tick_interval: float = 0.0  # ms between slider ticks

    def pos_at(self, ts: np.ndarray) -> np.ndarray:
        """Ball / object position for an array of times -> (len(ts), 2)."""
        ts = np.asarray(ts, dtype=np.float64)
        if self.kind == "spinner":
            return np.tile(np.array(CENTER), (len(ts), 1))
        if self.kind != "slider" or self.path is None:
            return np.tile(np.array([self.x, self.y]), (len(ts), 1))
        prog = np.clip((ts - self.time) / max(self.span_duration, 1e-6), 0.0, self.slides)
        span = np.minimum(np.floor(prog), self.slides - 1)
        frac = prog - span
        frac = np.where(span % 2 == 1, 1.0 - frac, frac)
        f = frac * (len(self.path) - 1)
        i0 = np.clip(np.floor(f).astype(int), 0, len(self.path) - 1)
        i1 = np.minimum(i0 + 1, len(self.path) - 1)
        w = (f - i0)[:, None]
        return self.path[i0] * (1 - w) + self.path[i1] * w

    def end_pos(self) -> np.ndarray:
        return self.pos_at(np.array([self.end_time]))[0]


@dataclass
class Beatmap:
    path: str
    md5: str
    title: str
    version: str
    cs: float
    od: float
    ar: float
    slider_multiplier: float
    tick_rate: float
    objects: list[HitObject]

    # --- derived difficulty values (osu!stable formulas) ---
    @property
    def radius(self) -> float:
        return 54.4 - 4.48 * self.cs

    @property
    def windows(self) -> tuple[float, float, float]:
        return 80 - 6 * self.od, 140 - 8 * self.od, 200 - 10 * self.od

    @property
    def preempt(self) -> float:
        ar = self.ar
        if ar < 5:
            return 1200 + 600 * (5 - ar) / 5
        return 1200 - 750 * (ar - 5) / 5

    def with_hardrock(self) -> "Beatmap":
        objs = []
        for o in self.objects:
            p = None if o.path is None else np.column_stack([o.path[:, 0], PLAYFIELD_H - o.path[:, 1]])
            objs.append(HitObject(o.x, PLAYFIELD_H - o.y, o.time, o.kind, o.end_time, p,
                                  o.span_duration, o.slides, o.tick_interval))
        return Beatmap(self.path, self.md5, self.title, self.version + " +HR",
                       min(self.cs * 1.3, 10), min(self.od * 1.4, 10), min(self.ar * 1.4, 10),
                       self.slider_multiplier, self.tick_rate, objs)


# ---------------------------------------------------------------- curves
def _bezier(pts: np.ndarray, n: int) -> np.ndarray:
    t = np.linspace(0, 1, n)[:, None, None]
    p = np.broadcast_to(pts, (n,) + pts.shape).copy()
    for k in range(len(pts) - 1, 0, -1):
        p = p[:, :k] * (1 - t) + p[:, 1:k + 1] * t
    return p[:, 0]


def _bezier_path(pts: np.ndarray) -> np.ndarray:
    # repeated consecutive points ("red anchors") split the curve into segments
    segs, cur = [], [pts[0]]
    for i in range(1, len(pts)):
        if np.allclose(pts[i], pts[i - 1]):
            segs.append(np.array(cur))
            cur = [pts[i]]
        else:
            cur.append(pts[i])
    segs.append(np.array(cur))
    out = []
    for s in segs:
        if len(s) < 2:
            continue
        out.append(s if len(s) == 2 else _bezier(s, max(20, 15 * len(s))))
    return np.concatenate(out) if out else pts


def _perfect_path(pts: np.ndarray) -> np.ndarray:
    a, b, c = pts
    d = 2 * (a[0] * (b[1] - c[1]) + b[0] * (c[1] - a[1]) + c[0] * (a[1] - b[1]))
    if abs(d) < 1e-6:
        return _bezier_path(pts)
    sa, sb, sc = a @ a, b @ b, c @ c
    cx = (sa * (b[1] - c[1]) + sb * (c[1] - a[1]) + sc * (a[1] - b[1])) / d
    cy = (sa * (c[0] - b[0]) + sb * (a[0] - c[0]) + sc * (b[0] - a[0])) / d
    r = math.hypot(a[0] - cx, a[1] - cy)
    t0 = math.atan2(a[1] - cy, a[0] - cx)
    t2 = math.atan2(c[1] - cy, c[0] - cx)
    # direction: sign of cross product (a->b, b->c)
    cross = (b[0] - a[0]) * (c[1] - b[1]) - (b[1] - a[1]) * (c[0] - b[0])
    if cross > 0:
        while t2 < t0:
            t2 += 2 * math.pi
    else:
        while t2 > t0:
            t2 -= 2 * math.pi
    ts = np.linspace(t0, t2, 100)
    return np.column_stack([cx + r * np.cos(ts), cy + r * np.sin(ts)])


def _catmull_path(pts: np.ndarray) -> np.ndarray:
    out = []
    for i in range(len(pts) - 1):
        p0 = pts[i - 1] if i > 0 else pts[i]
        p1, p2 = pts[i], pts[i + 1]
        p3 = pts[i + 2] if i + 2 < len(pts) else 2 * p2 - p1
        t = np.linspace(0, 1, 30)[:, None]
        out.append(0.5 * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t ** 2
                          + (-p0 + 3 * p1 - 3 * p2 + p3) * t ** 3))
    return np.concatenate(out)


def _fit_length(raw: np.ndarray, length: float) -> np.ndarray:
    """Trim/extend a polyline to `length` px and resample evenly."""
    seg = np.linalg.norm(np.diff(raw, axis=0), axis=1)
    keep = np.concatenate([[True], seg > 1e-9])
    raw = raw[keep]
    if len(raw) < 2:
        return np.vstack([raw[0], raw[0]])
    seg = np.linalg.norm(np.diff(raw, axis=0), axis=1)
    cum = np.concatenate([[0], np.cumsum(seg)])
    if length > cum[-1]:  # extend linearly along the last direction
        d = (raw[-1] - raw[-2]) / seg[-1]
        raw = np.vstack([raw, raw[-1] + d * (length - cum[-1])])
        cum = np.append(cum, length)
    n = max(2, int(length / 2) + 1)
    s = np.linspace(0, length, n)
    return np.column_stack([np.interp(s, cum, raw[:, 0]), np.interp(s, cum, raw[:, 1])])


# ---------------------------------------------------------------- parsing
def parse(path: str) -> Beatmap:
    data = open(path, "rb").read()
    md5 = hashlib.md5(data).hexdigest()
    text = data.decode("utf-8", errors="ignore")
    section, kv, timing, hits = None, {}, [], []
    for line in text.splitlines():
        line = line.strip()
        if not line or line.startswith("//"):
            continue
        if line.startswith("[") and line.endswith("]"):
            section = line[1:-1]
            continue
        if section in ("General", "Metadata", "Difficulty") and ":" in line:
            k, v = line.split(":", 1)
            kv[k.strip()] = v.strip()
        elif section == "TimingPoints":
            timing.append(line.split(","))
        elif section == "HitObjects":
            hits.append(line.split(","))
    if int(float(kv.get("Mode", 0))) != 0:
        raise ValueError("not an osu!standard map")

    od = float(kv.get("OverallDifficulty", 5))
    bm = Beatmap(path, md5, kv.get("Title", "?"), kv.get("Version", "?"),
                 float(kv.get("CircleSize", 4)), od, float(kv.get("ApproachRate", od)),
                 float(kv.get("SliderMultiplier", 1.4)), float(kv.get("SliderTickRate", 1)), [])

    # timing: (time, beat_len, sv) state changes
    tps = []
    for p in timing:
        if len(p) < 2:
            continue
        t, bl = float(p[0]), float(p[1])
        uninherited = (int(p[6]) == 1) if len(p) > 6 else bl > 0
        tps.append((t, bl, uninherited))
    tps.sort(key=lambda x: (x[0], not x[2]))  # red before green at same time
    states, beat_len, sv = [], 500.0, 1.0
    for t, bl, red in tps:
        if red and bl > 0:
            beat_len, sv = bl, 1.0
        elif bl < 0:
            sv = min(max(-100.0 / bl, 0.1), 10.0)
        states.append((t, beat_len, sv))
    st_times = np.array([s[0] for s in states]) if states else np.array([0.0])

    def timing_at(t):
        if not states:
            return 500.0, 1.0
        i = max(int(np.searchsorted(st_times, t + 1e-3, side="right")) - 1, 0)
        return states[i][1], states[i][2]

    for p in hits:
        if len(p) < 4:
            continue
        x, y, t, typ = float(p[0]), float(p[1]), float(p[2]), int(p[3])
        if typ & 2 and len(p) >= 8:
            spec = p[5].split("|")
            ctype = spec[0]
            pts = [(x, y)] + [tuple(map(float, c.split(":"))) for c in spec[1:] if ":" in c]
            pts = np.array(pts, dtype=np.float64)
            slides, length = max(int(p[6]), 1), float(p[7])
            if ctype == "P" and len(pts) == 3:
                raw = _perfect_path(pts)
            elif ctype == "C":
                raw = _catmull_path(pts)
            elif ctype == "L":
                raw = pts
            else:
                raw = _bezier_path(pts)
            if length <= 0:
                length = float(np.sum(np.linalg.norm(np.diff(raw, axis=0), axis=1)))
            path = _fit_length(raw, max(length, 1.0))
            bl, svm = timing_at(t)
            span = length / (bm.slider_multiplier * 100 * svm) * bl
            bm.objects.append(HitObject(x, y, t, "slider", t + span * slides, path, span, slides,
                                        bl / max(bm.tick_rate, 0.01)))
        elif typ & 8:
            end = float(p[5]) if len(p) > 5 else t + 1000
            bm.objects.append(HitObject(256, 192, t, "spinner", max(end, t + 1)))
        elif typ & 1:
            bm.objects.append(HitObject(x, y, t, "circle", t))
    bm.objects.sort(key=lambda o: o.time)
    if not bm.objects:
        raise ValueError("no hit objects")
    return bm


def md5_of(path: str) -> str:
    return hashlib.md5(open(path, "rb").read()).hexdigest()
