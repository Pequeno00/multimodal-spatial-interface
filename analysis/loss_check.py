"""List tracking-loss events in recordings and where the fingertip was last seen.

Usage (from the repository root, with the analysis venv active):
    python analysis/loss_check.py analysis/data/bottom_slow_1.csv [more files...]

The Python node sends nothing for frames without a detected hand, so a jump in `seq` (column `gap`)
marks a loss. For each loss this prints the image position (0 = top / left, 1 = bottom / right) of the
fingertip in the last packet before it, and how fast it was moving. The recording stores positions in
Unity world units, so the Inspector range of the Cube's UdpReceiver is needed to convert back; keep
these four numbers in step with the scene.

Two things to keep in mind when reading the output:
- Unity maps the position with Mathf.Lerp, which clamps. A last-seen y of exactly 0.000 therefore means
  "at or beyond the top edge" (MediaPipe extrapolates landmarks outside the image), not "exactly 0".
- Losses shorter than LONG_LOSS_FRAMES frames are flicker (usually with the fingertip at an edge); they
  are counted but not listed. The speed is only given when the 4 packets before the loss are consecutive.
"""
import sys

import numpy as np
import pandas as pd

MIN_X, MAX_X = -6.7, 7.4
MIN_Y, MAX_Y = -1.13, 6.83
LONG_LOSS_FRAMES = 10


def to_image(world_x, world_y, y_limit=1.0):
    # inverse of: x_world = lerp(MIN_X, MAX_X, x_img)
    #             y_world = lerp(MIN_Y, MAX_Y, 1 - inverse_lerp(0, y_limit, y_img))
    # y_limit is the Inspector value of UdpReceiver (column `y_limit`; 1.0 = no remap, also for old files).
    # With y_limit < 1 every y_img at or beyond the limit is stored as the bottom of the range, so a
    # last-seen y equal to y_limit means "at or beyond the limit".
    return (world_x - MIN_X) / (MAX_X - MIN_X), y_limit * (1 - (world_y - MIN_Y) / (MAX_Y - MIN_Y))


def run_y_limit(d):
    return float(d["y_limit"].iloc[0]) if "y_limit" in d.columns else 1.0


def loss_events(d):
    """One row per loss: frames lost, where the fingertip was last seen, speed before, where it reappears."""
    d = d.reset_index(drop=True)
    xi, yi = to_image(d["target_x"].to_numpy(), d["target_y"].to_numpy(), run_y_limit(d))
    seq = d["seq"].to_numpy()
    rows = []
    for i in d.index[d["gap"] > 0]:
        if i == 0:
            continue
        j = i - 1                                    # last packet before the loss
        k = max(0, j - 3)
        consecutive = j > k and seq[j] - seq[k] == j - k
        speed = (yi[j] - yi[k]) / (j - k) * 30 if consecutive else np.nan   # image heights / s, + = down
        rows.append({"seq_lost_from": int(seq[j]) + 1, "frames_lost": int(d["gap"].iloc[i]),
                     "last_seen_x": xi[j], "last_seen_y": yi[j], "speed_y_per_s": speed,
                     "reappears_y": yi[i]})
    return pd.DataFrame(rows)


if __name__ == "__main__":
    for path in sys.argv[1:]:
        d = pd.read_csv(path)
        ev = loss_events(d)
        long_ev = ev[ev["frames_lost"] >= LONG_LOSS_FRAMES] if len(ev) else ev
        print(f"\n{path}: {len(d)} packets, {len(ev)} loss events "
              f"({len(long_ev)} of {LONG_LOSS_FRAMES}+ frames, {len(ev) - len(long_ev)} shorter), "
              f"{int(ev['frames_lost'].sum()) if len(ev) else 0} lost frames")
        if len(long_ev):
            print(long_ev.round(3).to_string(index=False))
            print(f"last-seen y of the long losses: min {long_ev['last_seen_y'].min():.2f}  "
                  f"median {long_ev['last_seen_y'].median():.2f}  max {long_ev['last_seen_y'].max():.2f}"
                  f"   (image height = 1.0; 0.00 = at or beyond the top edge)")
