# Multimodal Spatial Interface

A webcam hand-tracking pipeline that moves a 3D object in Unity in real time, built and **measured** end to end: latency, tracking loss and jitter are logged per packet and analysed in a notebook.

![Webcam preview with the tracked hand next to the Unity Cube following it](docs/media/demo.gif)

*Current version, with the fixed exponential smoothing; the preview (top left) shows the detected hand and the Cube follows the index fingertip.*

## What it does

Python reads the webcam, detects one hand with MediaPipe, and sends the index fingertip position over UDP to Unity, where a C# script smooths it and moves a Cube. The point of the project is less the demo itself than knowing how well it works: every frame carries a capture timestamp and a sequence number, so latency and lost frames can be measured instead of guessed.

## Architecture

```
webcam -> Python (OpenCV + MediaPipe HandLandmarker) -> UDP JSON, 127.0.0.1:5052 -> Unity 6 (C#) -> Cube
```

1. **Vision node (`spatial-interface/main.py`).** Captures frames, runs the MediaPipe HandLandmarker (Tasks API, `VIDEO` running mode, one hand) and sends `{x, y, z, t, seq}` for the index fingertip: normalised image coordinates, capture time (Unix ms) and a frame counter. Nothing is sent for frames without a hand.
2. **Transport.** One small JSON datagram per frame over UDP on localhost. UDP is used because a late position is worthless; a lost packet is simply replaced by the next one.
3. **Render node (`UnityProject/Assets/Scripts/UdpReceiver.cs`).** A background thread blocks on the socket and keeps only the latest message under a lock (blocking in `Update()` would freeze the Editor). `Update()` reads it on the main thread, maps it to the scene, applies frame-rate-independent exponential smoothing, and moves the Cube. Unity's API is main-thread only, hence the handoff.

Design notes and the reasoning behind each step are in [`docs/devlog.md`](docs/devlog.md).

## Measured results

All numbers come from six recordings of about 30 s each (three with a still hand, three with the hand moving in circles), Unity Editor, `smoothing = 13`, one webcam at 30 fps, 0 lost frames in all six. Median and p95 are given because the mean hides the spread. Full analysis: [`analysis/analysis.ipynb`](analysis/analysis.ipynb).

| | still hand | moving hand |
|---|---|---|
| Arrival latency, median / p95 | 11.3 / 13.3 ms | 11.0 / 13.3 ms |
| Update latency, median / p95 | 12.3 / 14.7 ms | 12.0 / 14.3 ms |
| Jitter, raw target to smoothed (Unity world units) | 0.011 to 0.004 | 0.285 to 0.270 |
| Jitter reduction by the smoothing | **64 %** (60 / 64 / 68) | 5 % (4 / 5 / 6) |

- **Arrival latency** is capture timestamp to the moment the packet is received in Unity. **Update latency** is capture timestamp to the `Update()` call that uses it. The handoff between the two is about 2 ms (p95).
- **Jitter** is the RMS of the frame-to-frame displacement of the position, in Unity world units (the scene maps the image to about 14 x 8 units, so 0.011 is roughly 0.1 % of the width per frame). The smoothing removes most of the jitter of a still hand but almost none while the hand moves, which is expected, since real motion is not noise. What it costs in lag has not been quantified yet.
- **Moving a display call out of the send path made no measurable difference.** Moving `cv2.imshow` after `sendto` changed latency by 0.1-0.7 ms, which is within the 1 ms timestamp resolution and the spread between runs ([devlog, 2026-12-01](docs/devlog.md)).

## Limitations

- **Software pipeline latency only.** The timestamp is taken after the frame is read, so camera exposure and display latency are not included, and the real camera-to-screen latency is higher. Capture timestamps also sit on a ~16 ms grid, probably because `cap.read()` returns on a scheduler tick (unconfirmed), which makes the measured latency slightly optimistic.
- **Tracking is lost near the bottom of the image.** Seen in two earlier recordings, where the hand moved fast toward the bottom edge; none of the six baseline runs lost a frame. A controlled test is still to do.
- **Depth (`z`) is not used.** Single-camera depth from MediaPipe is unreliable, so the Cube moves in 2D.
- **One hand, one condition.** Measurements are from one machine, one webcam and one lighting setup, in the Unity Editor, not a build. Motion speed in the moving runs was not controlled, so jitter is only compared between the still runs.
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
4. In the terminal from step 1 run `python main.py`. A preview window opens; move your hand in front of the camera. The detected hand is drawn on the preview (the index fingertip, the point sent to Unity, is the larger yellow dot), and "No hand detected" appears when tracking is lost. Press `q` in the preview window to quit.

**Recording a run.** When you stop Play mode, Unity writes one CSV row per received packet to `analysis/data/` (only if packets arrived; the file name includes the timestamp and the smoothing value). New recordings are git-ignored; the nine runs analysed in the notebook (`baseline_*`, `after_*`) and one example run are committed, so the notebook runs straight from a clone. The first sections of the notebook analyse the newest `hand_data_*.csv` in the folder. To run it:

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

Next: comparing exponential smoothing with the One Euro filter on the recorded data, then pinch-to-grab, rotation and scaling, and eventually putting a scanned real object in the scene sized by the hand. See [`docs/roadmap.md`](docs/roadmap.md).

## License

MIT, see [`LICENSE`](LICENSE).
