"""Find your beatmaps + replays, pair them by MD5 and turn them into training samples.

Works with osu!stable folders (Songs/, Replays/), exported .osr files, and the
osu!lazer `files/` store (hash-named files without extensions are sniffed).
"""
from __future__ import annotations

import os
import struct

import numpy as np
from osrparse import GameMode, Mod, Replay

from . import beatmap as bmod
from .features import DT, concat_samples, make_samples, static_features, timeline

SKIP_MODS = Mod.DoubleTime | Mod.HalfTime | Mod.Nightcore | Mod.Easy | Mod.Relax | Mod.Autopilot \
    | Mod.SpunOut | Mod.Autoplay | Mod.Cinema | Mod.Target


def _sniff(path: str) -> str | None:
    low = path.lower()
    if low.endswith(".osu"):
        return "osu"
    if low.endswith(".osr"):
        return "osr"
    if "." in os.path.basename(path):
        return None
    try:
        with open(path, "rb") as f:
            head = f.read(64)
    except OSError:
        return None
    if b"osu file format" in head:
        return "osu"
    # .osr: mode byte 0 (std), int32 version like 2026xxxx, then 0x0b string marker
    if len(head) > 6 and head[0] == 0 and head[5] in (0x0b, 0x00):
        ver = struct.unpack("<i", head[1:5])[0]
        if 20000000 <= ver <= 30000000:
            return "osr"
    return None


def scan(dirs: list[str]) -> tuple[dict, list]:
    maps, replays = {}, []
    for d in dirs:
        if os.path.isfile(d):
            walk = [(os.path.dirname(d), [], [os.path.basename(d)])]
        else:
            walk = os.walk(d)
        for root, _, files in walk:
            for fn in files:
                p = os.path.join(root, fn)
                kind = _sniff(p)
                if kind == "osu":
                    maps[bmod.md5_of(p)] = p
                elif kind == "osr":
                    replays.append(p)
    return maps, replays


def replay_accuracy(r: Replay) -> float:
    n = r.count_300 + r.count_100 + r.count_50 + r.count_miss
    return (300 * r.count_300 + 100 * r.count_100 + 50 * r.count_50) / max(300 * n, 1)


def replay_track(r: Replay, times: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Resample replay frames onto the fixed tick clock."""
    t, xs, ys, ks = [], [], [], []
    now = 0
    for ev in r.replay_data:
        now += ev.time_delta
        if ev.time_delta < 0 or (ev.x == 256 and ev.y == -500):
            continue
        t.append(now); xs.append(ev.x); ys.append(ev.y)
        ks.append(int(ev.keys) & 15 != 0)
    t = np.array(t, dtype=np.float64)
    order = np.argsort(t, kind="stable")
    t, xs, ys, ks = t[order], np.array(xs)[order], np.array(ys)[order], np.array(ks)[order]
    cursor = np.column_stack([np.interp(times, t, xs), np.interp(times, t, ys)])
    j = np.clip(np.searchsorted(t, times, side="right") - 1, 0, len(t) - 1)
    held = ks[j].copy()
    # don't lose short taps that fall between two ticks
    cell = np.clip(np.ceil((t[ks] - times[0]) / DT).astype(int), 0, len(times) - 1)
    held[cell] = True
    return cursor, held


def samples_from_replay(bm: bmod.Beatmap, r: Replay, stride: int = 2) -> dict:
    if r.mods & Mod.HardRock:
        bm = bm.with_hardrock()
    times = timeline(bm)
    st = static_features(bm, times)
    cursor, held = replay_track(r, times)
    idx = np.arange(0, len(times), stride)
    idx = idx[~st["spinner_now"][idx]]  # spinners are handled by a scripted spin
    return make_samples(st, cursor, held, idx)


def build(dirs: list[str], out: str, min_acc: float = 0.8, stride: int = 2,
          player: str | None = None, max_replays: int | None = None) -> None:
    maps, replay_paths = scan(dirs)
    print(f"found {len(maps)} beatmaps and {len(replay_paths)} replays")
    chunks, used, cache = [], 0, {}
    stats = {"no_map": 0, "mods": 0, "low_acc": 0, "other_player": 0, "not_std": 0, "error": 0}
    for p in replay_paths:
        if max_replays and used >= max_replays:
            break
        try:
            r = Replay.from_path(p)
        except Exception:
            stats["error"] += 1
            continue
        if r.mode != GameMode.STD:
            stats["not_std"] += 1; continue
        if player and r.username.lower() != player.lower():
            stats["other_player"] += 1; continue
        if r.mods & SKIP_MODS:
            stats["mods"] += 1; continue
        if replay_accuracy(r) < min_acc:
            stats["low_acc"] += 1; continue
        mp = maps.get(r.beatmap_hash)
        if not mp:
            stats["no_map"] += 1; continue
        try:
            bm = cache.get(mp) or bmod.parse(mp)
            cache[mp] = bm
            chunks.append(samples_from_replay(bm, r, stride))
            used += 1
            print(f"  + {r.username}: {bm.title} [{bm.version}]  acc {replay_accuracy(r):.2%}")
        except Exception as e:
            stats["error"] += 1
            print(f"  ! {os.path.basename(p)}: {e}")
    print(f"used {used} replays; skipped {stats}")
    if not chunks:
        raise SystemExit("no usable replays - check the folders and --min-acc / --player")
    data = concat_samples(chunks)
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    np.savez_compressed(out, **data)
    print(f"wrote {len(data['cur']):,} samples -> {out}")
