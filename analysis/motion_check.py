"""Print how fast and how wide the hand moved in one or more recordings.

Usage (from the repository root, with the analysis venv active):
    python analysis/motion_check.py analysis/data/oe_motion_1.csv [more files...]

Why: the lag of the One Euro filter depends on hand speed (the exponential filter's does not),
so motion runs are only comparable when the hand moved at a similar speed. The baseline motion
runs had an RMS step of about 0.26-0.33 per frame and about 0.6-0.7 circles per second.
"""
import sys

import numpy as np
import pandas as pd

WARMUP_ROWS = 30
BASELINE_RANGE = (0.26, 0.33)

for path in sys.argv[1:]:
    d = pd.read_csv(path).iloc[WARMUP_ROWS:]
    t = (d["t_capture"] - d["t_capture"].iloc[0]).to_numpy() / 1000
    grid = np.arange(0, t[-1], 1 / 30)
    x = np.interp(grid, t, d["target_x"])
    y = np.interp(grid, t, d["target_y"])
    step = float(np.sqrt(np.mean(np.diff(x) ** 2 + np.diff(y) ** 2)))
    freqs = np.fft.rfftfreq(len(grid), 1 / 30)
    peak_x = freqs[1:][np.argmax(np.abs(np.fft.rfft(x - x.mean()))[1:])]
    peak_y = freqs[1:][np.argmax(np.abs(np.fft.rfft(y - y.mean()))[1:])]
    lo, hi = BASELINE_RANGE
    verdict = "OK (matches baseline)" if lo - 0.03 <= step <= hi + 0.03 else ("TOO FAST" if step > hi else "too slow")
    print(f"{path}: rms_step {step:.3f}  x_range {np.ptp(x):.1f}  y_range {np.ptp(y):.1f}  "
          f"circles/s ~{(peak_x + peak_y) / 2:.2f}  -> {verdict}")
