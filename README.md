# Multimodal Spatial Interface

A webcam hand-tracking pipeline that moves a 3D object in Unity in real time, built and **measured** end to end: latency, tracking loss and jitter are logged per packet and analysed in a notebook.

![Webcam preview with the tracked hand next to the Unity Cube following it](docs/media/demo.gif)

*Recorded with the exponential smoothing (the default is now the One Euro filter, see below); the preview (top left) shows the detected hand and the Cube follows the index fingertip.*

## What it does

Python reads the webcam, detects one hand with MediaPipe, and sends the hand landmarks over UDP to Unity, where a C# script smooths the index fingertip position and moves a Cube with it. The point of the project is less the demo itself than knowing how well it works: every frame carries a capture timestamp and a sequence number, so latency and lost frames can be measured instead of guessed.

## Architecture

```
webcam -> Python (OpenCV + MediaPipe HandLandmarker) -> UDP JSON, 127.0.0.1:5052 -> Unity 6 (C#) -> Cube
```

1. **Vision node (`spatial-interface/main.py`).** Captures frames, runs the MediaPipe HandLandmarker (Tasks API, `VIDEO` running mode, one hand) and sends `{x, y, z, t, seq}` for the index fingertip (normalised image coordinates, capture time in Unix ms, frame counter), plus `v = 2`, `hand` (`"Left"` / `"Right"`, swapped in Python because MediaPipe reported the opposite hand in this setup) and all 21 landmarks as flat lists of 63 numbers: `lm` (image) and `wl` (world, metres). Nothing is sent for frames without a hand. The Cube still uses only the fingertip; the other landmarks are for the gestures to come.
2. **Transport.** One JSON datagram (about 1.2 KB) per frame over UDP on localhost. UDP is used because a late position is worthless; a lost packet is simply replaced by the next one.
3. **Render node (`UnityProject/Assets/Scripts/UdpReceiver.cs`).** A background thread blocks on the socket and keeps only the latest message under a lock (blocking in `Update()` would freeze the Editor). `Update()` reads it on the main thread, maps it to the scene, filters it (frame-rate-independent exponential smoothing, or a [One Euro filter](https://gery.casiez.net/1euro/), selectable in the Inspector, One Euro by default), and moves the Cube. The One Euro filter takes its time step from the sequence number (30 fps), not from the capture timestamps, which sit on a 16 ms grid. Unity's API is main-thread only, hence the handoff.

Design notes and the reasoning behind each step are in [`docs/devlog.md`](docs/devlog.md).

## Measured results

All numbers come from recordings made in the Unity Editor with one webcam at 30 fps; each recording is a CSV with one row per packet. Median and p95 are given because the mean hides the spread. Full analysis: [`analysis/analysis.ipynb`](analysis/analysis.ipynb).

### Baseline: exponential smoothing

Six recordings of about 30 s each (three with a still hand, three with the hand moving in circles), `smoothing = 13`, 0 lost frames in all six.

| | still hand | moving hand |
|---|---|---|
| Arrival latency, median / p95 | 11.3 / 13.3 ms | 11.0 / 13.3 ms |
| Update latency, median / p95 | 12.3 / 14.7 ms | 12.0 / 14.3 ms |
| Jitter, raw target to smoothed (Unity world units) | 0.011 to 0.004 | 0.285 to 0.270 |
| Jitter reduction by the smoothing | **64 %** (60 / 64 / 68) | 5 % (4 / 5 / 6) |

- **Arrival latency** is capture timestamp to the moment the packet is received in Unity. **Update latency** is capture timestamp to the `Update()` call that uses it. The handoff between the two is about 2 ms (p95).
- **Jitter** is the RMS of the frame-to-frame displacement of the position, in Unity world units (the scene maps the image to about 14 x 8 units, so 0.011 is roughly 0.1 % of the width per frame). The smoothing removes most of the jitter of a still hand but almost none while the hand moves, which is expected, since real motion is not noise. What it costs in lag is measured in the next section.
- **Moving a display call out of the send path made no measurable difference.** Moving `cv2.imshow` after `sendto` changed latency by 0.1-0.7 ms, which is within the 1 ms timestamp resolution and the spread between runs ([devlog, 2026-12-01](docs/devlog.md)).

### Exponential smoothing vs One Euro filter

Three still and three moving runs per filter. The One Euro filter lowers the cutoff when the hand is still and raises it when the hand moves fast, so it can reduce both jitter and lag. Parameters were picked by hand (`min_cutoff = 1.2`, `beta = 1.5`, final ease `follow_smoothing = 60`); the moving runs were repeated until their speed matched the baseline, because the One Euro lag depends on speed and the exponential's does not.

| | exponential, `smoothing = 13` | One Euro 1.2 / 1.5 |
|---|---|---|
| Lag of the Cube position, moving hand | about 89 ms | about 40 ms |
| Still-hand jitter, relative to the raw signal | 36 % | 16 % |
| Update latency, median / p95 | 12 / 14-15 ms | 12 / 15 ms |

- **Lower lag has a price.** Replaying the recorded raw positions through both filters on two sessions (one used to choose parameters, the other to test them), the One Euro filter does not beat the exponential at *equal* amounts of noise passing while the hand moves: lag and that noise lie on one trade-off curve. What the One Euro filter adds is lower jitter on a still hand at a comparable lag, and a lower-lag operating point that lets more noise through during fast movement. Which point to use is a design choice; `min_cutoff` around 1.5-1.8 Hz is supported by both directions, `beta` is not settled by this data.
- **About 30 ms of the remaining lag is not the filter.** The position is held for a whole packet and then eased towards the filtered target.
- **Caveats.** The raw still-hand jitter was about twice as high in the One Euro session; the moving runs match in speed but not in pattern; parameters are not tuned for the end-to-end setup. Details in the notebook (sections 10-12) and the [devlog](docs/devlog.md).

### Tracking loss at the image edges

Three runs of 8 deliberate losses each (the fingertip moved slowly down, fast down, and slowly up as a control), with the fingertip's image position recovered from the log.

| | where the hand is lost (fingertip height in the image, 0 = top) |
|---|---|
| Slowly downward | 93-97 % of the height (8 of 8), still inside the image |
| Fast downward swipe | 65-88 % (median 76 %), at 1.8-3.2 image heights per second |
| Slowly upward | at or beyond the top edge (8 of 8); the tracker kept the hand for up to 0.4 s with the fingertip outside the image |

- **The bottom edge loses the hand early, the top edge does not.** A plausible but untested reason is that moving down takes the palm and wrist out of the image before the fingertip.
- **Fast movement is lost much higher up**, which no remapping of the range can fix; it is a limit of the tracker at 30 fps.
- **Vertical remap.** The receiver maps the image height `[0, yLimit]` onto the Cube's full vertical range (`yLimit = 0.90` in the scene), so the lowest position the tracker can still see is the bottom of the range. On slow downward movement the part of the range the hand could not reach fell from 3-7 % to at most 2.5 % of the travel (median 0 %). The usable range drifted between three sessions by more than the margin (the fingertip was at least 0.93, 0.91 and 0.88 of the way down in all losses of the three sessions, in order), so the limit is a property of the setup and has to be measured again if the camera or seat changes. Fast movement was not re-recorded with the remap.

## Limitations

- **Software pipeline latency only.** The timestamp is taken after the frame is read, so camera exposure and display latency are not included, and the real camera-to-screen latency is higher. Capture timestamps also sit on a ~16 ms grid, probably because `cap.read()` returns on a scheduler tick (unconfirmed), which makes the measured latency slightly optimistic.
- **Tracking is lost near the bottom of the image, and during fast movement.** Measured above; the remap reduces the bottom-edge zone for slow movement (see above), and the fast-movement loss is a tracker limit. None of the six baseline runs lost a frame, because the hand stayed in the middle of the image.
- **Depth (`z`) is not used.** Single-camera depth from MediaPipe is unreliable, so the Cube moves in 2D.
- **One hand, one condition.** Measurements are from one machine, one webcam and one lighting setup, in the Unity Editor, not a build. Jitter on moving runs is not compared across sessions (real motion is not noise); the filter comparison uses runs matched in speed, and the sessions differ in raw noise.
- **Windows only as written.** The camera is opened with `cv2.CAP_DSHOW`.
- Accuracy drops in low light, as with any RGB-only tracker.

## Run it

Requirements: Windows with a webcam, Python 3.13 (tested with 3.13.0), Unity 6000.6.0f1.

1. Clone the repository and create the Python environment:

   ```powershell
   git clone https://github.com/Pequeno00/multimodal-spatial-interface.git
   cd multimodal-spatial-interface/spatial-interface
   py -m venv venv
   .\venv\Scripts\Activate.ps1
   pip install -r requirements.txt
   ```

   If PowerShell blocks the activation script, run `Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned` first.

2. Download the MediaPipe hand model into `spatial-interface/` (it is not stored in the repository):

   ```powershell
   Invoke-WebRequest -Uri "https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task" -OutFile hand_landmarker.task
   ```

3. Open the `UnityProject` folder with Unity 6000.6.0f1, open `Assets/Scenes/SampleScene` and press **Play**.
4. In the terminal from step 1 run `python main.py`. A preview window opens; move your hand in front of the camera. The detected hand is drawn on the preview (the index fingertip, the point the Cube follows, is the larger yellow dot), and "No hand detected" appears when tracking is lost. Press `q` in the preview window to quit.

**Recording a run.** When you stop Play mode, Unity writes one CSV row per received packet to `analysis/data/` (only if packets arrived; the file name includes the timestamp and the filter settings). New recordings are git-ignored; the runs analysed in the notebook (`baseline_*`, `after_*`, `oe_*`, `bottom_*`, `top_*`) and one example run are committed, so the notebook runs straight from a clone. The first sections of the notebook analyse the newest `hand_data_*.csv` in the folder. To run it:

```powershell
cd analysis
py -m venv venv
.\venv\Scripts\Activate.ps1
pip install -r requirements.txt
jupyter notebook analysis.ipynb
```

`spatial-interface/udp_listener_test.py` prints the raw packets and is useful to check the Python side without Unity.

## Repository layout

| Path | Contents |
|---|---|
| `spatial-interface/` | Python vision node and a UDP test listener |
| `UnityProject/` | Unity 6 project; the receiver is `Assets/Scripts/UdpReceiver.cs` |
| `analysis/` | Notebook that analyses the recordings, with its own `requirements.txt` |
| `docs/devlog.md` | Chronological log of decisions, bugs and measurements |
| `docs/roadmap.md` | Where the project is going next |

## Where it is going

Next: pinch-to-grab, rotation and scaling, and eventually putting a scanned real object in the scene sized by the hand. See [`docs/roadmap.md`](docs/roadmap.md).

## License

MIT, see [`LICENSE`](LICENSE).
