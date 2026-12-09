"""What the network sees.

The bot runs on a fixed 10 ms clock. At every tick it gets the next K visible
hit objects *relative to the cursor* (so it generalises to maps it has never
seen) plus its own recent velocity, and predicts the cursor movement and
whether a key is held on the next tick.
"""
from __future__ import annotations

import numpy as np
import torch

from .beatmap import CENTER, Beatmap

DT = 10.0          # ms per tick
K = 4              # upcoming objects the model sees
LOOKAHEAD = 100.0  # ms ahead along a slider for the "where is it going" hint
POS_SCALE = np.array([512.0, 384.0], dtype=np.float32)
VEL_SCALE = 20.0   # px per tick
OBJ_F = 6          # dt, end_dt, is_slider, is_spinner, active, visible
N_IN = K * 2 + K * 2 + K * OBJ_F + 4 + 3


def timeline(bm: Beatmap) -> np.ndarray:
    start = max(0.0, bm.objects[0].time - 1500)
    end = max(o.end_time for o in bm.objects) + 500
    return np.arange(start, end, DT, dtype=np.float64)


def static_features(bm: Beatmap, times: np.ndarray) -> dict:
    """Everything that depends only on the map and the clock, not on the cursor."""
    T, objs = len(times), bm.objects
    n = len(objs)
    o_time = np.array([o.time for o in objs])
    o_end = np.array([o.end_time for o in objs])
    grace = 60.0
    first = np.searchsorted(np.maximum.accumulate(o_end + grace), times, side="left")

    slot = first[:, None] + np.arange(K)[None, :]          # (T,K) object index
    exists = slot < n
    sl = np.where(exists, slot, 0)
    dt_ = o_time[sl] - times[:, None]
    visible = exists & (dt_ <= bm.preempt)

    head = np.array([[o.x, o.y] for o in objs])
    endp = np.array([o.end_pos() for o in objs])
    kind = np.array([{"circle": 0, "slider": 1, "spinner": 2}[o.kind] for o in objs])
    is_sl = (kind[sl] == 1) & visible
    is_sp = (kind[sl] == 2) & visible
    active = visible & (times[:, None] >= o_time[sl]) & (times[:, None] <= o_end[sl])

    pos = np.where((times[:, None] > o_end[sl])[..., None], endp[sl], head[sl])
    look = pos.copy()
    for s in np.unique(sl[is_sl]):
        o = objs[s]
        m = (sl == s) & is_sl
        ti = np.nonzero(m)
        t = times[ti[0]]
        inside = (t >= o.time) & (t <= o.end_time)
        pos[ti] = np.where(inside[:, None], o.pos_at(np.clip(t, o.time, o.end_time)), pos[ti])
        look[ti] = o.pos_at(np.clip(t + LOOKAHEAD, o.time, o.end_time))
    pos[is_sp] = CENTER
    look[is_sp] = CENTER

    feat = np.stack([
        np.clip(dt_ / 1000, -0.3, 2.0),
        np.clip((o_end[sl] - times[:, None]) / 1000, -0.3, 5.0),
        is_sl, is_sp, active, visible,
    ], axis=-1).astype(np.float32)
    feat *= visible[..., None]
    pos = np.where(visible[..., None], pos, 0).astype(np.float32)
    look = np.where(visible[..., None], look, 0).astype(np.float32)
    glob = np.tile(np.array([bm.radius / 64, bm.preempt / 1000, bm.windows[2] / 200],
                            dtype=np.float32), (T, 1))
    spinner_now = active[:, 0] & is_sp[:, 0]
    return {"pos": pos, "look": look, "feat": feat, "glob": glob,
            "visible": visible.astype(np.float32), "spinner_now": spinner_now}


def make_samples(st: dict, cursor: np.ndarray, held: np.ndarray, idx: np.ndarray) -> dict:
    """Training samples at tick indices `idx` from a trajectory (cursor (T,2), held (T,))."""
    idx = idx[(idx >= 2) & (idx < len(cursor) - 1)]
    c = cursor.astype(np.float32)
    h = held.astype(np.float32)
    return {
        "pos": st["pos"][idx], "look": st["look"][idx], "feat": st["feat"][idx],
        "glob": st["glob"][idx], "visible": st["visible"][idx],
        "cur": c[idx], "vel1": c[idx] - c[idx - 1], "vel2": c[idx - 1] - c[idx - 2],
        "held": h[idx], "next": c[idx + 1], "held_next": h[idx + 1],
    }


def concat_samples(chunks: list[dict]) -> dict:
    return {k: np.concatenate([c[k] for c in chunks]) for k in chunks[0]}


def build_input(pos, look, feat, glob, visible, cur, vel1, vel2, held, offset=None, flip=None):
    """Torch version used for both training and live rollouts.

    `held` is accepted but deliberately NOT fed to the net: with it, the net just
    copies its previous key state and never lets go. Key timing comes from the map.

    offset: (B,2) cursor noise (teaches recovery); flip: (B,2) of +-1 mirror signs.
    """
    if offset is not None:
        cur = cur + offset
    scale = torch.as_tensor(POS_SCALE, device=cur.device)
    vis = visible.unsqueeze(-1)
    rel = (pos - cur[:, None, :]) / scale * vis
    rel_l = (look - cur[:, None, :]) / scale * vis
    v1, v2 = vel1 / VEL_SCALE, vel2 / VEL_SCALE
    if flip is not None:
        rel = rel * flip[:, None, :]
        rel_l = rel_l * flip[:, None, :]
        v1, v2 = v1 * flip, v2 * flip
    B = cur.shape[0]
    return torch.cat([rel.reshape(B, -1), rel_l.reshape(B, -1), feat.reshape(B, -1),
                      v1, v2, glob], dim=1)
