"""osu-ai: a small neural net that learns to play osu!standard from your replays,
then keeps improving on its own by practising maps in a built-in simulator.

  python osu_ai.py dataset  --dirs <Songs> <Replays>  --player YourName
  python osu_ai.py train
  python osu_ai.py play     --map "some map.osu"
  python osu_ai.py practice --maps <folder or .osu files>
  python osu_ai.py eval     --maps <folder>

See README.md for the full walkthrough.
"""
from __future__ import annotations

import argparse
import os
import sys

import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from osuai import beatmap as bmod  # noqa: E402
from osuai import dataset, model as mdl  # noqa: E402
from osuai.play import play, practice  # noqa: E402

DATA = "data/dataset.npz"
MODEL = "models/policy.pt"


def load_maps(paths: list[str]) -> list[bmod.Beatmap]:
    files = []
    for p in paths:
        if os.path.isdir(p):
            for root, _, fs in os.walk(p):
                files += [os.path.join(root, f) for f in fs if f.lower().endswith(".osu")]
        else:
            files.append(p)
    maps = []
    for f in sorted(files):
        try:
            maps.append(bmod.parse(f))
        except Exception as e:
            print(f"skip {os.path.basename(f)}: {e}")
    if not maps:
        raise SystemExit("no osu!standard maps found")
    return maps


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)

    d = sub.add_parser("dataset", help="pair your replays with beatmaps and build training data")
    d.add_argument("--dirs", nargs="+", required=True,
                   help="folders/files to scan: Songs, Replays, exported .osr, or lazer's files/ folder")
    d.add_argument("--out", default=DATA)
    d.add_argument("--player", help="only use replays by this username (recommended)")
    d.add_argument("--min-acc", type=float, default=0.80, help="skip replays below this accuracy")
    d.add_argument("--stride", type=int, default=2, help="use every Nth 10ms tick (memory saver)")
    d.add_argument("--max-replays", type=int)

    t = sub.add_parser("train", help="imitation learning on your replays")
    t.add_argument("--data", default=DATA)
    t.add_argument("--out", default=MODEL)
    t.add_argument("--epochs", type=float, default=15)
    t.add_argument("--lr", type=float, default=1e-3)
    t.add_argument("--hidden", type=int, default=256)
    t.add_argument("--resume", action="store_true", help="continue from --out instead of starting fresh")

    p = sub.add_parser("play", help="play a map once and export a replay")
    p.add_argument("--map", required=True)
    p.add_argument("--model", default=MODEL)
    p.add_argument("--out", help="replay path (default replays/<map>.osr)")
    p.add_argument("--hr", action="store_true", help="play with HardRock (flipped map)")

    pr = sub.add_parser("practice", help="self-improvement: try maps again and again and learn from the best tries")
    pr.add_argument("--maps", nargs="+", required=True)
    pr.add_argument("--model", default=MODEL)
    pr.add_argument("--out", help="where to save the improved model (default: overwrite --model)")
    pr.add_argument("--iters", type=int, default=30)
    pr.add_argument("--attempts", type=int, default=24, help="parallel tries per map per iteration")
    pr.add_argument("--noise", type=float, default=2.0, help="exploration noise in px per tick")
    pr.add_argument("--data", default=DATA, help="your replay dataset, mixed in so it doesn't forget (optional)")
    pr.add_argument("--replays", default="replays", help="best attempt per map is saved here")

    e = sub.add_parser("eval", help="simulated accuracy on a set of maps")
    e.add_argument("--maps", nargs="+", required=True)
    e.add_argument("--model", default=MODEL)

    a = ap.parse_args()
    dev = mdl.device()

    if a.cmd == "dataset":
        dataset.build(a.dirs, a.out, a.min_acc, a.stride, a.player, a.max_replays)

    elif a.cmd == "train":
        data = dict(np.load(a.data))
        print(f"{len(data['cur']):,} samples, device {dev}")
        m = mdl.load(a.out, dev) if a.resume and os.path.exists(a.out) else mdl.Policy(a.hidden).to(dev)
        os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
        val = mdl.fit(m, data, a.epochs, lr=a.lr, val_frac=0.05, log_every=200)
        mdl.save(m, a.out)
        print(f"saved {a.out} (val loss {val:.4f})")

    elif a.cmd == "play":
        m = mdl.load(a.model, dev)
        bm = bmod.parse(a.map)
        if a.hr:
            bm = bm.with_hardrock()
        out = a.out or os.path.join("replays", os.path.splitext(os.path.basename(a.map))[0] + ".osr")
        r = play(m, bm, out)
        print(f"{bm.title} [{bm.version}]: {r['acc']:.2%}  300:{r['n300']} 100:{r['n100']} 50:{r['n50']} "
              f"miss:{r['miss']}  combo {r['max_combo']}  (simulated)\nreplay -> {out}")

    elif a.cmd == "practice":
        m = mdl.load(a.model, dev)
        maps = load_maps(a.maps)
        base = dict(np.load(a.data)) if a.data and os.path.exists(a.data) else None
        if base is None:
            print("note: no replay dataset found, practising without it (may drift from your style)")
        practice(m, maps, a.iters, a.attempts, a.noise, a.out or a.model, a.replays, base)

    elif a.cmd == "eval":
        m = mdl.load(a.model, dev)
        accs = []
        for bm in load_maps(a.maps):
            r = play(m, bm)
            accs.append(r["acc"])
            print(f"{r['acc']:7.2%}  miss {r['miss']:4d}  {bm.title} [{bm.version}]")
        print(f"mean {np.mean(accs):.2%} over {len(accs)} maps")


if __name__ == "__main__":
    main()
