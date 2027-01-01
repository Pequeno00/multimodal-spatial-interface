# Development log

Short, dated notes on decisions, problems and findings. Observations marked *(qualitative)* are impressions, not measurements; measured results are in `analysis/` and summarised below from 2026-11-26 onward.

## Architecture (as built)

Python vision node (OpenCV + MediaPipe HandLandmarker) -> UDP JSON on `127.0.0.1:5052` -> Unity 6 (6000.6) C# receiver -> Cube position.

- **Why UDP, not TCP:** positions are streamed continuously, so a lost packet is superseded by the next one within ~33 ms. TCP retransmission would only deliver stale data late and add latency. Dropping a frame occasionally is preferable to accumulating lag.
- **Why a decoupled design:** ML inference runs in its own process so it cannot block Unity's render loop.
- **Why a background thread in Unity:** `UdpClient.Receive()` blocks; calling it from `Update()` would freeze the Editor. A background thread stores only the *latest* message under a lock; `Update()` (main thread) reads it, because Unity's API (`transform`, etc.) is main-thread only.
- **Why normalised coordinates (0-1):** MediaPipe landmarks are resolution-independent, so the same data works for any camera resolution and can be mapped to any target space (here, Unity world units).

## 2026-09-10 to 2026-09-12: Python pipeline

- Built the pipeline in phases: webcam capture, hand landmarks, index fingertip (landmark 8) and wrist (landmark 0), UDP send, plus a standalone UDP listener script to verify data left the sender before Unity existed.
- Environment issues on Windows: `python3` is not a valid command (Microsoft Store alias); the venv needs `py -m venv` and plain `python` once activated; PowerShell needs `Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned` in each new terminal.
- OpenCV's default `MSMF` backend opened the webcam but failed to read frames. Switching to `cv2.CAP_DSHOW` fixed it. `cv2.flip(frame, 1)` mirrors the image so that moving the hand right moves the cursor right (the return value must be assigned; the function does not flip in place).
- MediaPipe 1.0.1 **removed the legacy `mp.solutions` API**. The Tasks API (`HandLandmarker`) is required, and the model (`hand_landmarker.task`) is a separate download rather than part of the pip package. It is git-ignored (7.8 MB binary).
- Frames must be converted BGR -> RGB before being wrapped in `mp.Image`.
- `hand_landmarks` is an empty list when no hand is detected, so every access must be guarded.

## 2026-09-13: Unity project

- Created `UnityProject` (Universal 3D / URP template) inside the same repo. Unity 6 no longer offers the old Built-in "3D Core" template in the Hub.
- Chose "Select none" for Unity's built-in version control, because git is managed from the terminal at the repo root.

## 2026-11-12: Unity receiver and repository hygiene

- Receiver verified end to end: JSON arrived in the Unity Console from the Python node.
- The Unity `.gitignore` template uses root-anchored patterns (`/[Ll]ibrary/`), so in this monorepo it ignored nothing and ~28,000 files showed up as untracked. Fix: a `.gitignore` inside `UnityProject/`, with Python/editor rules kept at the repo root.
- Shutdown handling: a `volatile` running flag is set to false *before* closing the socket, and the receive loop only logs errors while the flag is true. Otherwise every normal Stop produced a spurious red error. `Thread.Abort()` was avoided (unsupported on modern .NET, which Unity is moving to).
- Unity regenerates project files it finds missing. Switching git branches with the Editor open made `git pull` fail on regenerated untracked files. Close Unity before switching branches.
- Unity writes LF line endings while git here uses `core.autocrlf=true`, so some Unity settings files appear modified with no real diff (`QualitySettings.asset`). A `.gitattributes` would fix it; not done yet.

## Mid November 2026: Mapping hand to Cube

- Parsing: `JsonUtility` with a `[System.Serializable]` class, run in `Update()` after copying the message inside the lock.
- Mapping: `Mathf.Lerp(min, max, t)`, with Y flipped (`1 - y`, because image y grows downward and Unity Y grows upward). X needs no flip because the Python side mirrors the image. Z is left unchanged because MediaPipe's z is only a relative, single-camera estimate and is noisy.
- Range found by measuring the visible edges in the Game view (about X -6.7 to 7.4 and Y -1.1 to 6.8 for the current camera pose). These values depend on camera position and Game view aspect ratio and must be re-measured if either changes.
- Result: the Cube follows the index fingertip in the correct directions *(qualitative)*.
- Issues seen at this stage *(qualitative)*: noticeable jitter with a still hand, and detection becomes unreliable when the hand is near the bottom of the image (the wrist and palm leave the frame, which the palm detector handles poorly).

## 2026-11-24: VIDEO running mode

- Switched the detector from `IMAGE` to `VIDEO` mode. `IMAGE` mode re-detects the hand from scratch on every frame; `VIDEO` mode tracks between frames. It requires an integer millisecond timestamp that strictly increases on every call.
- Bug found in review: computing the timestamp once before the loop would reuse the same value every frame and raise an error. It must be computed per frame.
- Result: *(qualitative)* "definitely better" and no errors. This is the baseline impression to compare against measured numbers later.

## 2026-11-25: Exponential smoothing in Unity

- Implementation: `ProcessData` now only updates a stored `targetPosition`; `Update()` moves the Cube toward it on **every rendered frame** with `alpha = 1 - exp(-smoothing * Time.deltaTime)`, which keeps the feel independent of frame rate. The first version applied the `Lerp` inside the "new packet arrived" branch, so the Cube only stepped ~30 times per second and froze between packets; moving it outside the branch fixed that.
- Pitfalls hit: (1) the target must be initialised to the Cube's own position in `Start()`, otherwise the Cube drifts toward the origin; (2) a field default written in code does not change a value already stored on an existing component, so `smoothing` stayed at 0 (the Cube never moved) until it was set in the Inspector; (3) assigning the value in `Start()` overrides the Inspector and makes tuning impossible; (4) values changed in Play mode are discarded on Stop.
- Tuning *(qualitative)*: lower `smoothing` values gave less jitter; `13` was chosen as the best subjective balance.
- Observed trade-off *(qualitative)*: at `13` there is **noticeable lag when the hand moves fast**. This is the expected cost of a fixed-strength filter: the same smoothing is applied whether the hand is still or fast, so it cannot remove jitter at rest without also delaying fast motion. This motivates comparing against the One Euro filter, which adapts its smoothing to hand speed. The `smoothing` value is a single tunable parameter, so it can be swept and measured (instrumentation now exists; the sweep is planned for the filter comparison).

## 2026-11-26 to 2026-11-28: Instrumentation (capture timestamp, sequence number, latency, loss)

**Payload.** Each UDP message now carries `t` (capture time, Unix epoch ms, integer) and `seq` (frame counter). `t` is stamped right after `cap.read()` returns, before flip, inference and send, so it marks the start of the pipeline. `seq` increments for **every captured frame**, including frames where no hand is found (those send nothing), so gaps in `seq` at the receiver reveal frames that never arrived.

- Bugs found in review: (1) `seq` and `t` were module-level variables that `main()` then assigned to, which makes them local to the function and raises `UnboundLocalError` on the first `seq + 1`; the counters now live inside `main()`. (2) `time.time() * 1000` is a float with decimals; it is wrapped in `int()` so Unity's `JsonUtility` can read it into a `long`.

**Unity side.** `HandData` gained `long t` and `int seq` (a `float` cannot hold a Unix timestamp in ms). Two latencies are logged as a 30-packet average:
- *arrival latency*: `t_arrival - t_capture`, where `t_arrival` is stamped in `ReceiveLoop` immediately after `Receive()` returns. The arrival time must travel with the message, so the string and its timestamp are written together inside the same `lock` block; otherwise `Update` could pair a message with another packet's timestamp.
- *update latency*: `t_update - t_capture`, stamped at the top of `ProcessData` (before parsing) on the main thread.

**Measured results** *(Unity Editor, development machine, mean of 30 packets read from the Console; rough figures, not yet a rigorous measurement)*:
- Arrival latency about 10.4-13 ms; update latency about 11.6-14.5 ms. So almost all of the pipeline latency happens **before** Unity (inference plus UDP on the Python side); the main-thread handoff costs only about 1.2-1.9 ms.
- I had predicted a handoff of about half a frame (~8 ms at 60 fps). The measured value suggests the Editor renders a frame every ~3 ms in this nearly empty scene (frame rate not verified). The handoff cost depends on Unity's frame rate, so it must be reported together with the conditions (a build capped at 60 fps would show more).
- The camera delivers 30 fps: `seq` advances by exactly 30 per second while the hand is in view.
- Clock resolution was an open question at this stage (Python 3.13.0 on the Python side; Unity's `DateTimeOffset.UtcNow` on the other). The 30-packet averages varied smoothly, but only per-packet data could settle it; see the 2026-11-29 entry below, which found that the capture timestamps sit on a ~16 ms grid.

**Tracking loss.** Gap per packet = `seq - previousSeq - 1`. With the hand out of view, the logged loss matched the sequence arithmetic exactly (e.g. a jump of 160 with 30 packets received gives 130 lost frames; 78 minus 30 gives 48). Hand in view: 0 lost.
- Restart bug: restarting `main.py` while Unity kept running reset `seq` to 1, producing a negative "loss" (-742). Fix: only count a gap when `seq > previousSeq + 1`; if `seq <= previousSeq` the sender restarted, so a warning is logged and nothing is added.
- Known simplifications: frames before the first detection of a run (and after a restart) are not counted as lost, because Unity has no earlier `seq` to compare with; a log window that straddles a restart mixes packets from both runs. "Lost" here includes frames without a hand and, rarely, packets overwritten in the latest-only buffer before `Update` read them, so tracking loss and packet loss cannot yet be separated.

**Limitations to state in the write-up.** This measures software pipeline latency only, from the moment `cap.read()` returns to Unity's `Update`. Camera exposure and buffering, and display latency, need an external method such as slow-motion video.

**Idea to test (not done yet):** `cv2.imshow` is called before inference and the send, so it counts against the arrival latency. Moving `imshow`/`waitKey` after `sendto` should lower it; to be measured before/after with the CSV.

## 2026-11-29: Per-packet CSV logging

**What is logged.** One row per processed packet, written to `analysis/data/hand_data_<timestamp>_s<smoothing>.csv` when Play mode stops: `seq, gap, t_capture, t_arrival, t_update, target_x, target_y, pos_x, pos_y, smoothing`. `gap` is the number of frames missed since the previous packet (0 for the first packet and after a sender restart). `target` is the mapped world-space target (the filter's input) and `pos` is the Cube's position after the smoothing step (the filter's output), so jitter and lag can be computed from the same file. The smoothing value is stored in each row and in the filename so runs with different settings can be told apart.

**Design decisions.**
- The row is built in `Update` **after** the Lerp. `ProcessData` runs before it, so reading `transform.position` there would record the previous frame's position. `ProcessData` therefore returns the packet-specific part of the row (seq, gap, three timestamps) as a string, and `Update` appends the position columns.
- Rows go into an in-memory `StringBuilder` and are written once in `OnDestroy`; writing to disk inside `Update` could stall a frame and distort the measurement. The cost is that a crash loses the run.
- Numbers are formatted with `FormattableString.Invariant` so the decimal separator is always a dot, regardless of the machine's locale (the CSV uses commas as separators).
- No file is written if no packets arrived (a counter of data rows, not counting the header). The file lives outside `Assets/` so Unity does not import it.
- Raw runs are git-ignored (`analysis/data/*.csv`); the named runs used in the analysis were later un-ignored and committed (see 2026-11-29: Baseline runs).

**Bugs found along the way** (all in the first versions of the logger): the row was appended before `ProcessData`, so it was built from a null string after `receivedData` had been cleared, which threw on every packet and stopped the Cube; the row was appended every rendered frame instead of every packet (~10x too many rows, mostly duplicates); `gap` was computed a second time with an off-by-one and wrong at the first packet and after a restart; the header was counted as a data row, so a header-only file was written when no sender was running.

**First recorded run** *(about 11 s, Unity Editor, `smoothing = 13`; a single run, so impressions rather than conclusions)*:
- 276 rows covering `seq` 82 to 409 (328 frames) with one gap of 52 lost frames: 328 - 52 = 276, so no packet is missing or duplicated.
- Arrival latency (`t_arrival - t_capture`): min 8, mean 11.4, max 29 ms. Update minus arrival: min 0, mean 3.4, max 25 ms. The mean suggested a tail of occasional main-thread waits of several ms (*correction: this did not reproduce in the six baseline runs, see 2026-11-29: Baseline runs*), but reporting percentiles and not only averages is still the right habit. The first rows of a run are warm-up outliers and should be excluded.
- **Capture timestamps sit on a ~16 ms grid.** Of 274 consecutive-frame intervals, 249 are exactly 32 ms, 23 are exactly 48 ms and only 2 are anything else; the mean is 33.3 ms (30 fps). The arrival and update timestamps taken in Unity have 1 ms resolution. Because arrival latency stays at 8-14 ms and does not spread over an extra 0-16 ms, a coarse clock flooring the time does not explain this; the working hypothesis is that `cap.read()` itself returns on a ~16 ms scheduler tick (Windows timer granularity). This is **unconfirmed**. If true, the real exposure happened earlier than the stamp by up to a frame, so the measured pipeline latency understates camera-to-Unity latency. To be reported as a limitation, and possibly tested with a different capture backend or an external timing method.
- A gap of 36 frames in an earlier run started right after the target moved rapidly toward the bottom of the image, which fits the bottom-of-image tracking loss noted earlier (one observation, not proof).

## 2026-11-29: Analysis notebook

**Setup.** `analysis/` has its own virtual environment (kept separate from the vision venv so the notebook can be run without installing MediaPipe/OpenCV), `requirements.txt` with pinned `pandas`, `matplotlib` and `jupyter`, and `analysis.ipynb`, committed with its outputs embedded so the plots render on GitHub. New raw CSVs are git-ignored; the nine named runs it analyses (`baseline_*`, `after_*`) and the first example run are un-ignored and committed, so the notebook runs from a fresh clone (verified).

**What it does.** Loads the newest run, derives arrival latency (`t_arrival - t_capture`), main-thread wait (`t_update - t_arrival`) and update latency (`t_update - t_capture`), checks data integrity (`rows + sum(gap) == frames spanned by seq`), and reports percentiles, a latency histogram and latency over time, the capture-interval distribution, tracking-loss events, and target vs smoothed position with gaps shaded. The first 30 rows (about 1 s) are excluded from latency statistics as warm-up.

**Results for the first run** *(the same single ~11 s recording at `smoothing = 13`, Unity Editor; 276 rows, 246 after warm-up; descriptive, not conclusions)*:

| latency (ms) | mean | median | p95 | p99 | max |
|---|---|---|---|---|---|
| arrival (capture to Unity socket) | 11.3 | 11 | 14 | 17.6 | 22 |
| main-thread wait (arrival to `Update`) | 3.6 | 2 | 16 | 21 | 25 |
| update (capture to `Update`) | 14.8 | 13 | 27 | 35.1 | 39 |

- Integrity check passes: 276 rows + 52 lost frames = 328 frames spanned, no sender restarts.
- **The main-thread wait showed a heavy tail in this run**: median 2 ms but p95 16 ms, which pushed the p95 of the full update latency to 27 ms against a median of 13 ms. *Correction:* this was **not reproduced**. In the six baseline runs (about 30 s each) the main-thread wait p95 is 2 ms and the update-latency p95 is 14-15 ms. It was most likely a transient effect of this short first run (for example Editor activity right after pressing Play), not a property of the pipeline. The cause was never identified, so it should not be cited as a finding.
- Capture intervals (warm-up excluded): 223 at 32 ms, 20 at 48 ms, one each at 31 and 33 ms; mean 33.3 ms, i.e. 30.0 fps. The ~16 ms grid is reproduced.
- Tracking loss: one event of 52 frames (about 1.7 s), 15.9% of the frames spanned. This is one event in a short run, not a representative loss rate.
- **Bottom-of-image loss, second observation.** In this run `target_y` falls steeply to about -0.4 immediately before the gap, as in the earlier run where a 36-frame gap followed a fast downward movement. Two observations in two recordings now point the same way, which supports the `InverseLerp` / camera-position fix, though a controlled test (move the hand slowly down and record where tracking drops) is still needed.
- The lag introduced by the smoothing is visible as the position curve trailing the target by a fraction of each oscillation. Jitter was **not** measured: it needs a recording with the hand held still.

## 2026-11-29: Baseline runs

**Setup.** Six recordings under the same conditions (Unity Editor, `smoothing = 13`, same lighting and camera position), 30-32 s each: three `still` (hand held as still as possible, for jitter) and three `motion` (steady circles/waving, for latency under movement). Saved as `analysis/data/baseline_<condition>_<n>.csv` (git-ignored). Notebook section 8 loads them all and compares the runs. All six: 30.0 fps, 0 lost frames, no sender restarts.

**Results** *(mean over 3 runs per condition, warm-up excluded; the spread between runs is small, medians differ by about 1 ms)*:

| | still | motion |
|---|---|---|
| arrival latency, median / p95 (ms) | 11.3 / 13.3 | 11.0 / 13.3 |
| update latency, median / p95 (ms) | 12.3 / 14.7 | 12.0 / 14.3 |
| main-thread wait, p95 (ms) | 2 | 2 |
| jitter, raw target to smoothed position (RMS step) | 0.011 to 0.004 | 0.285 to 0.270 |
| jitter reduction | 64 % (60, 64, 68) | 5 % (4, 5, 6) |

- **Latency is stable and the baseline for later comparisons** (the `imshow` experiment, filters): any change needs to exceed about 1 ms to be visible.
- **Smoothing at `smoothing = 13` removes about 64 % of the jitter of a still hand but only about 5 % when the hand moves.** That is expected, since real motion is not noise; what it costs in lag is not quantified yet.
- **Jitter metric:** RMS of the frame-to-frame displacement of (x, y), excluding frame pairs across a tracking-loss gap. The standard deviation over a whole run is dominated by slow drift and would hide the effect.
- **Limitation:** motion speed was not controlled (motion run 3 was faster than the other two), so jitter is only compared across the `still` runs; the latency figures are valid for all runs.
- **Correction of the first-run tail:** see the notes in the first-run sections above; the heavy main-thread wait was not reproduced.

## 2026-12-01: `imshow` after `sendto` (null result)

**Change.** In `main.py`, `cv2.imshow` moved from before inference to after `sendto` (`waitKey` stays last), so display work is no longer between the capture timestamp and the send. **Prediction made beforehand:** arrival latency drops by 1-3 ms, possibly nothing.

**Measurement.** Three `after_motion` runs (same conditions as the baseline) against the three `baseline_motion` runs; notebook section 9.

| (ms, mean of 3 runs) | before | after |
|---|---|---|
| arrival latency, mean | 11.13 | 11.21 |
| arrival latency, median / p95 | 11 / 13.3 | 11 / 13.7 |
| update latency, median / p95 | 12.0 / 14.3 | 12.3 / 15.0 |

**Result: no measurable effect.** The differences (0.1-0.7 ms) are at or below the 1 ms timestamp resolution and the between-run spread (std 0.2-0.6 ms), so they are noise in either direction. The change stays because it keeps display work off the send path, but it is not a latency optimisation. The ~11 ms arrival latency must therefore come mostly from inference and the UDP hop; timing `detect_for_video` on its own would confirm it (not done). One `after` run had a single 16-frame tracking loss, which does not affect the latency percentiles.

## 2026-12-01: Hand overlay on the preview

The preview window now draws the detected hand so the user can see that tracking works: a skeleton from MediaPipe's `HandLandmarksConnections.HAND_CONNECTIONS`, a dot per landmark, the index fingertip (landmark 8, the point sent to Unity) larger and yellow, and a red "No hand detected" when nothing is found. Landmarks are normalised (0-1), so they are converted to pixels with the frame width and height; the overlay is drawn on the mirrored frame, matching the coordinates the detector saw. Drawing happens after `sendto` and on `frame`, not on the RGB copy given to the detector, so it affects neither detection nor the measured latency (by construction; not re-measured).

## 2026-12-01: Filter comparison, offline (notebook section 10)

**Method.** The recorded raw `target` is replayed through exponential smoothing and the One Euro filter (per packet, x and y independently) and scored on **jitter** (RMS step on the three still runs) and **lag** (delay that best aligns the filtered output with the raw target on the three motion runs). Before trusting the replay, a held-input exponential model of the deployed filter was checked against the logged `pos`: residual about 3 % of the position-to-target distance.

**Results** *(three runs per condition; offline; descriptive)*:
- **The deployed filter lags about 89 ms on the motion runs** (measured on the logged position), against 58 ms for a plain per-packet exponential at the same `smoothing = 13`. The extra ~30 ms is about one packet interval: Unity holds each target for a packet, so the Cube follows the previous packet.
- **At equal lag, One Euro has much less jitter:** `min_cutoff = 0.3`, `beta = 0.4` gives 14 % of the raw still-hand jitter against 38 % for the exponential, at a lag of about 50 ms vs 58 ms (replay).
- **At equal still-hand jitter, One Euro has far less lag** (1-7 ms in the sweep), but the best settings sit at the edge of the parameter grid and stop filtering while the hand moves (motion roughness 119 % of raw), which the two metrics do not penalise. The lag-optimal setting is therefore not simply the best one. A "motion roughness" proxy was added but barely separates the filters, so it is only a warning. Choosing parameters needs end-to-end evidence (a tracing/pointing task, slow deliberate movements).
- Held-out check on the two `after_motion` runs without lost frames: lag 45 ms (exponential) vs 31 ms and 1.5 ms (two One Euro settings), consistent with the development runs.

**Limitations.** Replay is per packet whereas Unity also holds targets; jitter includes hand tremor; no held-out still recordings exist yet. Next: implement One Euro in Unity, record new still and slow-motion runs with it, and compare end to end.

## 2026-12-02: One Euro in Unity (notebook section 11)

**Implementation.** `OneEuroFilter` (own file, same maths as the notebook replay) is applied per packet to x and y in `ProcessData`, with `dt` from the packet capture timestamps and a reset on sender restart. `UdpReceiver` has a filter mode (exponential or One Euro) and Inspector parameters; the CSV records the raw `target` separately from the position shown, plus the filter name and parameters; filenames carry them too. A `recordData` checkbox disables logging for demos.

**Observation (qualitative).** Assigning the filtered value directly made the Cube look *steppier* than the exponential mode: the data arrives at 30 Hz and the exponential mode eases every rendered frame, while the filtered value was held for a whole packet. The fix is a fast ease (`follow_smoothing = 60`) towards the filtered target. With the hand-picked settings `min_cutoff = 1.2`, `beta = 1.5` the two modes could not be told apart reliably by eye.

**Measurement** *(three still and three motion runs each, Unity Editor; hand-picked parameters, not tuned)*:

| | exponential `smoothing = 13` | One Euro 1.2 / 1.5, follow 60 |
|---|---|---|
| lag of the Cube position, moving hand | about 89 ms | about 40 ms |
| still-hand jitter, relative to raw | 36 % (reduction 64 %) | 16 % (reduction 84 %) |
| still-hand jitter, absolute (world units) | about 0.004 | about 0.003 |
| update latency p50 / p95 | 12 / 14-15 ms | 12 / 15 ms |
| motion roughness vs raw | 103 % | 97 % (runs 88 / 80 / 122 %: no conclusion) |

- The C# filter reproduces the Python replay: residual 2-3 % (still) and about 8 % (motion) after accounting for one rendered frame (fitted at 2.5-3 ms).
- **Speed matching.** The first set of One Euro motion runs was faster than the baseline (RMS step 0.43-0.50 vs 0.26-0.33). The One Euro lag depends on speed (the exponential's does not), so those runs favoured One Euro; they were discarded and re-recorded with `analysis/motion_check.py`, which reports RMS step, ranges and circle rate against the baseline band. The accepted runs have RMS step 0.23-0.24, slightly slower than the baseline, which errs against One Euro. The lag result held (about 40 ms vs 89 ms).
- **Remaining limits:** the raw still-hand jitter was about twice as high in the One Euro session (0.022 vs 0.011); motion matched in speed, not in pattern (circle size differed); parameters were picked by hand, not tuned; one operating point; Editor only.
- **Next:** choose the parameters on data separate from the data used to test them (and compare a few settings end to end); then pinch-to-grab (stage 2).

## 2026-12-03: Parameter selection with a held-out test (notebook section 12)

**Method.** The raw targets of the two sessions (`baseline_*` and `oe_*`) were used as development and test sets for each other. Rule fixed in advance (rule A): among a grid of One Euro settings, keep those no worse than the deployed exponential (`smoothing = 13`) on still-hand jitter **and** on motion noise (energy above 4 Hz on the motion runs, as % of the raw signal), then take the lowest lag. A second rule (B, exploratory, added after seeing A) only requires motion noise at or below the raw signal.

**Two problems found on the way, both about the measurements**
- The first motion-noise metric (FFT of the resampled signal) was dominated by spectral leakage from slow drift: an exponential filter at 2 Hz appeared to keep 90 % of the energy above 4 Hz on a still hand, where a first-order low-pass should leave about 30 %. Detrending and windowing fixed it (31 % on still runs, 29 % on white noise).
- The capture timestamps sit on a 16 ms grid (32/48 ms intervals) while the camera runs at a steady 30.0 fps. A per-packet filter that takes `dt` from those timestamps changes strength from packet to packet and injects noise proportional to the distance between output and input (the exponential then looked like it passed 66-103 % of the motion noise instead of 34 %). Section 12 uses `dt = (change in seq) / 30`. The Unity filter still uses the timestamps; the effect on One Euro was small in the replay (86 % vs 89 % motion noise).

**Results** *(three runs per condition per set; replay; the follow ease of section 11 is not included)*
- Rule A selects `(min_cutoff, beta) = (1.8, 0.02)` on both sets: almost an exponential filter. On the held-out set it has 8-11 % less still-hand jitter and 8-9 % more lag than the exponential. At equal motion noise, One Euro has no clear advantage over the exponential.
- Lag and motion noise lie on one trade-off curve that the exponential also sits on. The hand-picked `(1.2, 1.5)` has a replay lag of 7-9 ms (exponential 58-59 ms) and 22-28 % less still-hand jitter, but passes 88-126 % of the raw motion noise (exponential 34-35 %).
- Rule B is unstable in `beta` (selects 0.8 on one set, 3.0 on the other); `min_cutoff` is stable at 1.5-1.8 Hz.
- The replay lag of the hand-picked setting (7-9 ms) is far below the 40 ms measured in Unity: about 30 ms comes from the output stage (target held for a packet, then eased with `follow_smoothing = 60`), not from the filter.

**Conclusion.** The One Euro filter's benefit is a different operating point (low lag at the price of noise while moving, and lower still-hand jitter), not a free improvement. `min_cutoff` near 1.5-1.8 Hz is supported by both directions; `beta` is a design choice that these metrics do not settle. The larger remaining lever on lag is the output stage.

## 2026-12-13: Tracking loss at the image edges (notebook section 13)

**Method.** Three controlled runs with the same camera position: the fingertip moved down slowly until the overlay said "No hand detected" (`bottom_slow_1`), down in a fast swipe (`bottom_fast_1`), and slowly up as a control (`top_slow_1`). A loss is a jump in `seq`; the fingertip's image position is recovered from the logged raw target (`analysis/loss_check.py`). Eight losses (10+ frames) in each run: seven show up as a jump in `seq`, the eighth is at the end of the recording (Unity stopped with the hand out of view) and is taken from the last packet, marked as inferred in the notebook.

**Results**
- **Slow, bottom:** all 8 losses with the fingertip at 93-97 % of the image height (median 94 %), at about zero speed. The hand reappears at a median of 90 %.
- **Fast, bottom:** the hand is lost at 65-88 % (median 76 %) at 1.8-3.2 image heights per second. The loss point depends on speed; a remap cannot fix this part.
- **Slow, top:** all 8 losses with the fingertip at or beyond the top edge. The tracker kept the hand for up to 13 frames (0.43 s) with the fingertip outside the image. Plus 16 short losses (1-4 frames), all within 4 % of the top edge (flicker). The bottom is therefore special; a plausible, untested reason is that moving down pushes the palm and wrist out of the image before the fingertip.
- **Usable-range limit:** an upper `y` limit of 0.90-0.92 would be reached before every slow loss (8 of 8) and before none of the fast ones (0 of 8 at 0.90 and 0.92). Chosen on the same data it is judged on, from one session.

**Two things to remember when reading recordings**
- Unity maps positions with `Mathf.Lerp`, which clamps: a logged `y = 0.000` means "at or beyond the top edge", not exactly 0.
- Single packets with 3 or more lost frames on both sides (3 in the top run) are stray detections (they appear at the bottom of the image in the middle of a loss at the top) and are dropped in the analysis.

**Next.** Remap the vertical range (see the next entry). Fast-movement loss is documented as a tracker limit.

## 2026-12-13: Vertical remap and check (notebook section 13.3)

**Change.** `UdpReceiver` maps the vertical image coordinate with `1 - Mathf.InverseLerp(0, yLimit, y)`, where `yLimit` is an Inspector value (code default 1.0 = no remap; scene value 0.90) and is logged as the last CSV column `y_limit`. `analysis/loss_check.py` reads that column (missing = 1.0) so older files are still read correctly.

**Two bugs caught in review.** The first version dropped the `1 -` (the Cube would have moved upside down) and replaced the fixed `z` with MediaPipe's `handData.z`; both were fixed before any recording.

**Check.** Two more slow downward runs of 8 losses (`bottom_slow_2` with limit 0.92, `bottom_slow_3` with 0.90). Yardstick: share of the Cube's vertical travel still to go when the hand was lost (0 = already at the bottom).

| run | limit | lamp | still to go, median / max | within 1 % of the bottom |
|---|---|---|---|---|
| `bottom_slow_1` | none | on | 5.6 % / 7.2 % | 0 of 8 |
| `bottom_slow_2` | 0.92 | off | 0.0 % / 0.65 % | 8 of 8 |
| `bottom_slow_3` | 0.90 | on | 0.04 % / 2.5 % | 5 of 8 |

- The remap works for slow movement: the unreachable part of the range falls from 3-7 % to at most 2.5 %.
- The loss point drifts between sessions by more than the margin chosen (lowest unclamped loss 0.928, 0.914, 0.878; the hand is found again at a median of 0.90, 0.85, 0.79). Cause not identified. A limit chosen on one session was slightly too high two sessions later, so the limit is a property of the setup; a calibration step would be better than a constant.
- The lamp was off only in `bottom_slow_2`, which lost the hand no earlier than `bottom_slow_3`; one run per condition cannot separate lighting from the drift. The lamp state is not logged.
- 0.90 was chosen after sessions 1 and 2, so `bottom_slow_3` is a real test of it. Fast movement was not re-recorded with the remap.

## 2026-12-13: Filter defaults and `dt` from the sequence number

Two small changes that close stage 1.

- **Default filter.** The scene already ran the One Euro filter (`min_cutoff = 1.2`, `beta = 1.5`, `follow_smoothing = 60`), the setup measured end to end (lag 89 to 40 ms, still-hand jitter 36 to 16 % of raw). The code defaults were still the exponential filter with `1.0 / 0 / 40`, so a freshly added component behaved differently from the scene. The code defaults now match the scene. The alternative (1.8, 0.8) from the exploratory rule B passes less noise while moving in the replay, but has no end-to-end measurement, so it was not adopted; a quick look at fast movement showed no visible extra shake with the new defaults.
- **`dt` from `seq`.** The C# One Euro filter took `dt` from the capture timestamps, which sit on a 16 ms grid (32/48 ms intervals) while the camera delivers a steady 30.0 fps. It now uses `(seq - previousSeq) / 30`, as the notebook replay in section 12 does. `previousCaptureMs` is gone. A sender restart resets the filters before `dt` is computed, and the first sample after a reset ignores `dt`. A hand lost for N frames gives `dt = (N + 1) / 30`. The constant 30 assumes the camera runs at 30 fps and has to change with it. The exponential mode uses `Time.deltaTime` and is unaffected.
- **Not re-measured.** The earlier replay showed a small effect of the timestamp grid on One Euro (motion noise 89 % vs 86 % of raw), so the README numbers were not redone. A motion run checked with `motion_check.py` and replayed with `dt` from `seq` would confirm that the C# matches the notebook.

## 2026-12-14 to 2026-12-31: Protocol v2, all landmarks and handedness (stage 2)

**Packet.** The v1 fields (`x, y, z, t, seq`) are unchanged, so the older receiver logic and the analysis keep working. New fields: `v = 2`, `hand` (`"Left"` / `"Right"`), `lm` (21 image landmarks) and `wl` (21 world landmarks, metres). `lm` and `wl` are flat lists `x0, y0, z0, x1, ...` of 63 floats rounded to 4 decimals, because Unity's `JsonUtility` does not parse arrays of arrays.

**Design.** Python only reports what it sees; gestures will be computed in Unity, where the time step comes from `seq` and a logged unthresholded value can be replayed against different thresholds offline, as was done for the filters. The world landmarks are sent so that distances are not distorted by the image aspect ratio, and for the metric-scale stage later.

**Measured.** Packets are about 1,170-1,215 bytes, so the test listener's 1024-byte buffer was raised to 65535. Both arrays arrive in Unity with 63 elements. Arrival latency in the Console windows stayed at about 10-11 ms (baseline median 11.3 ms); this is a glance at the live log, not a controlled recording.

**Handedness is reversed in this setup.** A raised left hand was reported as `Right` and a right hand as `Left`, so `main.py` swaps the label. The cause is not confirmed (a webcam that already mirrors the image, which `cv2.flip` would undo, is one possibility; not tested). After the swap, 36 of 37 packets were right for the left hand and 42 of 43 for the right. In both captures the wrong one was the first packet after the hand appeared. Two cases do not make a rule, but nothing should depend on the label of a single packet; use a short majority vote or skip the first frames.

**Unity side.** `HandData` declares the new fields and a packet counts as a full hand only if both arrays exist and have 63 elements. Open: the invalid-packet path is untested, its warning repeats on every bad packet, and the hand-change log does not print the label.

## Open questions and next steps

- **Filter comparison (done):** see 2026-12-01 to 2026-12-03 and 2026-12-13 (defaults). Optional: confirm end to end that the C# filter with `dt` from `seq` matches the replay on a speed-matched motion run.
- **Bottom-of-image loss:** measured and remapped (see the two entries of 2026-12-13). Open: the usable range drifts between sessions, so a calibration step (lowest position at which the hand is still tracked) would replace the constant `yLimit`; fast-movement loss stays a documented tracker limit.
- **Instrumentation (done; measurements to extend):** capture timestamp, sequence number, arrival/update latency, lost-frame counting, per-packet CSV logging and the analysis notebook are in place (see 2026-11-26 to 2026-11-29). Repeated runs and a still-hand recording are done (see 2026-11-29: Baseline runs). The named runs are committed, so the notebook re-runs from a clone. A shared timestamp measures pipeline latency (capture to Unity `Update`) only; camera exposure and display latency need an external method such as slow-motion video.
- **Latency breakdown (optional):** the `imshow` experiment (2026-12-01) showed no effect. Time `detect_for_video` separately in `main.py` to confirm that inference dominates the ~11 ms arrival latency.
- **Capture-time granularity:** check whether the ~16 ms grid in `t_capture` comes from `cap.read()` wake-ups or from the clock, and what it implies for the reported latency.
- **Interaction:** pinch to grab (thumb-index distance normalised by hand size, with hysteresis), then scaling.
- **Voice (optional stretch):** voice commands combined with gesture; not a core stage (see `roadmap.md`).
- **Housekeeping:** `.gitattributes` for line endings; README architecture diagram; replace the demo GIF (`docs/media/demo.gif`, 7.4 MB) with a final one after stage 2, with the preview window placed so it does not cover the Cube at the edges of its travel.
