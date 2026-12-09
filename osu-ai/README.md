# osu-ai

A small neural network (not an LLM) that learns to play osu!standard from **your
replays**, then keeps getting better on its own by practising maps over and over
in a built-in simulator. Results come out as `.osr` replays you watch in an
offline lazer build.

> Only use this offline / on the dev server. Never submit bot plays to the real
> osu! servers - that gets accounts banned.

## How it works

1. **Imitation learning.** Every 10 ms the model sees the next 4 hit objects
   *relative to its cursor* (timing, position, slider direction, spinner flag)
   plus its own recent movement, and predicts where to move and whether a key
   is down. It learns this by copying you, frame by frame, from your replays.
   Because everything is relative, it works on maps it has never seen.
2. **Practice (self-improvement).** On any map, it plays 24 attempts at once
   with a bit of random variation, scores each one in the simulator, and for
   **every single object** remembers the best way it has ever played it. It then
   trains on those best moments (mixed with your replays so it keeps your style),
   and repeats. Misses turn into hits over the iterations.
3. **Export.** The best attempt is saved as an `.osr` replay. Drop it into the
   offline lazer build and watch it play.

Spinners are spun by a simple script, not the network.

## Setup (Windows, RTX GPU)

```powershell
cd osu-ai
python -m venv .venv
.venv\Scripts\activate
# get the exact CUDA torch command from https://pytorch.org/get-started/locally/, e.g.
pip install torch --index-url https://download.pytorch.org/whl/cu126
pip install numpy osrparse
```

## 1. Build the training data from your replays

Point it at folders containing maps and replays. It pairs them by beatmap MD5.

- **osu!stable:** `C:\Users\<you>\AppData\Local\osu!\Songs` and `...\osu!\Replays`
- **osu!lazer:** `%APPDATA%\osu\files` (it sniffs the hash-named files), or export
  replays from the results screen (they land in `%APPDATA%\osu\exports`).

```powershell
python osu_ai.py dataset --dirs "C:\Users\<you>\AppData\Roaming\osu\files" --player YourName
```

Replays with DT/HT/EZ/Relax are skipped, HR is supported, and replays under 80%
accuracy are skipped (`--min-acc`). If memory gets tight, use `--stride 3` or
`--max-replays 300`.

## 2. Train

```powershell
python osu_ai.py train --epochs 15
```

On a 3060 Ti this takes a few minutes for a few hundred replays.

## 3. Play a map / practise a brand-new map

```powershell
python osu_ai.py play --map "path\to\map.osu"                 # -> replays\map.osr
python osu_ai.py practice --maps "path\to\new map.osu" --iters 30
python osu_ai.py practice --maps "path\to\a folder of maps" --iters 50
python osu_ai.py eval --maps "path\to\maps"                   # simulated accuracy
```

`practice` overwrites `models/policy.pt` with the improved model (use `--out` to
keep the original) and saves its best attempt per map into `replays/`. Each
iteration prints the noise-free accuracy (`greedy`) and the best try.

## 4. Watch it in an offline lazer build

1. In GitHub: **Actions -> "Offline lazer build (debug)" -> Run workflow**, then
   download the `osu-lazer-offline-debug-win-x64` artifact and run `osu!.exe`.
2. This debug build uses the **dev server** and a separate `osu-development`
   data folder, so it can't see your normal install or your account. Don't log in.
3. Import the map (drag the `.osz` in), then drag the bot's `.osr` in to watch.

## Limits / honest notes

- The simulator approximates osu! judging (no notelock, simplified slider ticks
  and spinners). Lazer's own replay playback is the real verdict.
- The model learns to play like **you**, at your level. Practice pushes it
  further on specific maps, but it won't magically jump to 8* plays.
- Tested end-to-end on generated maps and replays: about 84-100% on unseen maps
  straight after training, and practice took a hard stream map from 59% to 83%
  in 12 iterations.
