from __future__ import annotations

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

from .features import N_IN, VEL_SCALE, build_input

KEYS = ["pos", "look", "feat", "glob", "visible", "cur", "vel1", "vel2", "held", "next", "held_next"]


class Policy(nn.Module):
    """Small MLP: features -> (dx, dy, key-held logit). ~150k params, <1 ms per step."""

    def __init__(self, hidden: int = 256):
        super().__init__()
        self.hidden = hidden
        self.net = nn.Sequential(
            nn.Linear(N_IN, hidden), nn.SiLU(),
            nn.Linear(hidden, hidden), nn.SiLU(),
            nn.Linear(hidden, hidden), nn.SiLU(),
            nn.Linear(hidden, 3),
        )

    def forward(self, x):
        return self.net(x)


def device() -> torch.device:
    return torch.device("cuda" if torch.cuda.is_available() else "cpu")


def save(model: Policy, path: str, extra: dict | None = None) -> None:
    torch.save({"state": model.state_dict(), "hidden": model.hidden, **(extra or {})}, path)


def load(path: str, dev=None) -> Policy:
    ck = torch.load(path, map_location="cpu", weights_only=False)
    m = Policy(ck.get("hidden", 256))
    m.load_state_dict(ck["state"])
    return m.to(dev or device())


def to_tensors(data: dict, dev) -> dict:
    return {k: torch.as_tensor(np.asarray(data[k]), dtype=torch.float32, device=dev) for k in KEYS}


def batch_loss(model: Policy, b: dict, noise_px: float = 12.0, augment: bool = True) -> torch.Tensor:
    B = b["cur"].shape[0]
    dev = b["cur"].device
    offset = flip = None
    if augment:
        # half the batch gets a nudged cursor and must learn to steer back
        offset = torch.randn(B, 2, device=dev) * noise_px * (torch.rand(B, 1, device=dev) < 0.5)
        flip = torch.where(torch.rand(B, 2, device=dev) < 0.5, -1.0, 1.0)
    x = build_input(b["pos"], b["look"], b["feat"], b["glob"], b["visible"], b["cur"],
                    b["vel1"], b["vel2"], b["held"], offset, flip)
    cur = b["cur"] + (offset if offset is not None else 0)
    target = (b["next"] - cur) / VEL_SCALE
    if flip is not None:
        target = target * flip
    target = target.clamp(-15, 15)
    out = model(x)
    move = F.smooth_l1_loss(out[:, :2], target, beta=0.1)
    key = F.binary_cross_entropy_with_logits(out[:, 2], b["held_next"])
    return move + 0.5 * key


def fit(model: Policy, data: dict, epochs: float, lr: float = 1e-3, batch: int = 4096,
        val_frac: float = 0.0, log_every: int = 0, extra: dict | None = None, extra_frac: float = 0.5) -> float:
    """Train on `data` (dict of arrays). If `extra` is given, each batch mixes in
    `extra_frac` of samples from it (used to avoid forgetting your replays during practice)."""
    dev = next(model.parameters()).device
    t = to_tensors(data, dev)
    n = t["cur"].shape[0]
    nval = int(n * val_frac)
    perm = torch.randperm(n, device=dev)
    val_idx, tr_idx = perm[:nval], perm[nval:]
    ex = to_tensors(extra, dev) if extra is not None else None
    opt = torch.optim.AdamW(model.parameters(), lr=lr, weight_decay=1e-4)
    steps = max(int(epochs * len(tr_idx) / batch), 1)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, max_lr=lr, total_steps=steps, pct_start=0.1)
    model.train()
    for s in range(steps):
        i = tr_idx[torch.randint(len(tr_idx), (batch,), device=dev)]
        b = {k: v[i] for k, v in t.items()}
        if ex is not None:
            ne = int(batch * extra_frac)
            j = torch.randint(ex["cur"].shape[0], (ne,), device=dev)
            b = {k: torch.cat([b[k][: batch - ne], ex[k][j]]) for k in b}
        loss = batch_loss(model, b)
        opt.zero_grad(set_to_none=True)
        loss.backward()
        nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        opt.step()
        sched.step()
        if log_every and (s % log_every == 0 or s == steps - 1):
            msg = f"  step {s + 1}/{steps}  loss {loss.item():.4f}"
            if nval:
                msg += f"  val {evaluate(model, t, val_idx):.4f}"
            print(msg, flush=True)
            model.train()
    model.eval()
    return evaluate(model, t, val_idx) if nval else float(loss.item())


@torch.no_grad()
def evaluate(model, t, idx, batch=16384) -> float:
    model.eval()
    tot, n = 0.0, 0
    for s in range(0, len(idx), batch):
        i = idx[s:s + batch]
        tot += batch_loss(model, {k: v[i] for k, v in t.items()}, augment=False).item() * len(i)
        n += len(i)
    return tot / max(n, 1)
