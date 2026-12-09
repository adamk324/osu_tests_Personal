"""Let the model play maps (in the built-in simulator), practice, and export .osr replays."""
from __future__ import annotations

import datetime
import math
import os
import random

import numpy as np
import torch
from osrparse import GameMode, Key, Mod, Replay, ReplayEventOsu

from . import beatmap as bmod
from .features import CENTER, DT, VEL_SCALE, build_input, concat_samples, make_samples, static_features, timeline
from .model import Policy, fit, save
from .sim import judge


@torch.no_grad()
def rollout(model: Policy, bm: bmod.Beatmap, attempts: int = 1, noise: float = 0.0,
            key_noise: float = 0.0, seed: int | None = None):
    """Play the map `attempts` times in parallel. Attempt 0 is always noise-free.

    Returns times (T,), cursor (B,T,2), held (B,T) and the static features."""
    dev = next(model.parameters()).device
    model.eval()
    g = torch.Generator(device="cpu")
    g.manual_seed(seed if seed is not None else random.randrange(1 << 30))
    times = timeline(bm)
    st = static_features(bm, times)
    S = {k: torch.as_tensor(st[k], device=dev) for k in ("pos", "look", "feat", "glob", "visible")}
    spin_now = st["spinner_now"]
    T, B = len(times), attempts
    scale = torch.zeros(B, 1, device=dev)
    scale[1:] = 1.0  # attempt 0 explores nothing

    cur = torch.tensor(CENTER, device=dev).repeat(B, 1)
    prev1, prev2 = cur.clone(), cur.clone()
    held = torch.zeros(B, device=dev)
    ou = torch.zeros(B, 2, device=dev)  # smooth exploration noise
    key_bias = (torch.randn(B, generator=g) * key_noise).to(dev) * scale[:, 0]
    cursors = torch.zeros(B, T, 2, device=dev)
    helds = torch.zeros(B, T, dtype=torch.bool, device=dev)
    angle, spin_rate = 0.0, 2 * math.pi * 8 * DT / 1000  # ~8 rotations / s
    lo = torch.tensor([-60.0, -60.0], device=dev)
    hi = torch.tensor([572.0, 444.0], device=dev)

    for i in range(T):
        cursors[:, i] = cur
        helds[:, i] = held > 0.5
        if spin_now[i]:
            angle += spin_rate
            nxt = torch.tensor([CENTER[0] + 60 * math.cos(angle), CENTER[1] + 60 * math.sin(angle)],
                               device=dev).repeat(B, 1)
            nheld = torch.ones(B, device=dev)
        else:
            x = build_input(*(S[k][i].expand(B, *S[k].shape[1:]) for k in ("pos", "look", "feat", "glob", "visible")),
                            cur, cur - prev1, prev1 - prev2, held)
            out = model(x)
            if noise > 0:
                ou = 0.9 * ou + 0.44 * torch.randn(B, 2, generator=g).to(dev) * noise
            delta = out[:, :2] * VEL_SCALE + ou * scale
            nxt = torch.max(torch.min(cur + delta, hi), lo)
            p = torch.sigmoid(out[:, 2] + key_bias)
            # hysteresis so keys don't flicker
            nheld = torch.where(held > 0.5, (p > 0.25).float(), (p > 0.45).float())
        prev2, prev1, cur, held = prev1, cur, nxt, nheld
    return times, cursors.cpu().numpy(), helds.cpu().numpy(), st


def play(model: Policy, bm: bmod.Beatmap, out: str | None = None) -> dict:
    times, cur, held, _ = rollout(model, bm, 1)
    res = judge(bm, times, cur[0], held[0])
    if out:
        write_replay(bm, times, cur[0], held[0], res, out)
    return res


def write_replay(bm: bmod.Beatmap, times, cursor, held, res: dict, out: str,
                 username: str = "osu-ai") -> None:
    frames = [ReplayEventOsu(0, 256, -500, Key(0)), ReplayEventOsu(-1, 256, -500, Key(0))]
    last_t, key, was = 0.0, Key(0), False
    use_k1 = False
    for t, (x, y), h in zip(times, cursor, held):
        if h and not was:
            use_k1 = not use_k1
            key = (Key.K1 | Key.M1) if use_k1 else (Key.K2 | Key.M2)
        k = key if h else Key(0)
        was = bool(h)
        frames.append(ReplayEventOsu(int(round(t - last_t)) if frames[2:] else int(round(t)) + 1,
                                     float(x), float(y), k))
        last_t = round(t)
    r = Replay(mode=GameMode.STD, game_version=20260101, beatmap_hash=bm.md5, username=username,
               replay_hash="0" * 32, count_300=res["n300"], count_100=res["n100"], count_50=res["n50"],
               count_geki=0, count_katu=0, count_miss=res["miss"],
               score=int(res["acc"] * 1_000_000), max_combo=res["max_combo"],
               perfect=res["miss"] == 0, mods=Mod.NoMod, life_bar_graph=None,
               timestamp=datetime.datetime.now(datetime.timezone.utc), replay_data=frames,
               replay_id=0, rng_seed=None)
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    r.write_path(out)


def practice(model: Policy, maps: list[bmod.Beatmap], iters: int, attempts: int, noise: float,
             model_out: str, replay_dir: str | None, base_data: dict | None, train_steps: int = 150) -> None:
    """Self-improvement: try each map many times with exploration, keep what scored
    best for every single object, and train on those moments (self-imitation)."""
    best = {bm.md5: -1.0 for bm in maps}
    memory: dict = {}
    for it in range(1, iters + 1):
        chunks, line = [], []
        for bm in maps:
            times, cur, held, st = rollout(model, bm, attempts, noise=noise, key_noise=1.0)
            res = [judge(bm, times, cur[b], held[b]) for b in range(attempts)]
            per_obj = np.stack([r["results"] for r in res])  # (B, nobj)
            greedy = res[0]
            top = int(np.argmax([r["acc"] for r in res]))
            if res[top]["acc"] > best[bm.md5]:
                best[bm.md5] = res[top]["acc"]
                if replay_dir:
                    write_replay(bm, times, cur[top], held[top], res[top],
                                 os.path.join(replay_dir, _safe(f"{bm.title} [{bm.version}]") + ".osr"))
            line.append(f"{bm.title[:24]}: greedy {greedy['acc']:.1%} ({greedy['miss']}x) best {res[top]['acc']:.1%}")
            # memory: for every object keep the best way it has EVER been played
            for oi, o in enumerate(bm.objects):
                if o.kind == "spinner":
                    continue
                b = int(np.argmax(per_obj[:, oi]))  # ties -> lowest index, i.e. the greedy try
                score = per_obj[b, oi]
                key = (bm.md5, oi)
                if score < 100 or (key in memory and memory[key][0] >= score):
                    continue
                a = np.searchsorted(times, o.time - 350)
                e = np.searchsorted(times, o.end_time + 30)
                idx = np.arange(a, e)
                idx = idx[~st["spinner_now"][idx]]
                memory[key] = (score, make_samples(st, cur[b], held[b], idx))
        print(f"[iter {it}/{iters}] " + " | ".join(line) + f"  | memory {len(memory)} objects", flush=True)
        if memory:
            data = concat_samples([v[1] for v in memory.values()])
            n = len(data["cur"])
            fit(model, data, epochs=train_steps * 2048 / max(n, 1), lr=3e-4, batch=2048, extra=base_data,
                extra_frac=0.5 if base_data is not None else 0.0)
            save(model, model_out)
        noise = max(noise * 0.95, 1.0)
    print("best simulated accuracy per map:")
    for bm in maps:
        print(f"  {best[bm.md5]:.2%}  {bm.title} [{bm.version}]")


def _safe(name: str) -> str:
    keep = "".join(c if c.isalnum() or c in " .-_[]" else "_" for c in name)
    return keep.replace("[", "-").replace("]", "").strip()[:100]
