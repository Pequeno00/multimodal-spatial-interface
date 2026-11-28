# Development log

Short, dated notes on decisions, problems and findings. Observations marked *(qualitative)* are impressions, not measurements; measured results will go in `analysis/` once instrumentation exists.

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
- Observed trade-off *(qualitative)*: at `13` there is **noticeable lag when the hand moves fast**. This is the expected cost of a fixed-strength filter: the same smoothing is applied whether the hand is still or fast, so it cannot remove jitter at rest without also delaying fast motion. This motivates comparing against the One Euro filter, which adapts its smoothing to hand speed. The `smoothing` value is a single tunable parameter, so it can be swept and measured once instrumentation exists.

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
- Python 3.13.0 is used; as far as I recall, 3.13 made `time.time()` high resolution on Windows (to be confirmed in the release notes). Unity's `DateTimeOffset.UtcNow` resolution is still unverified. Averages vary smoothly, which suggests no ~15 ms clock quantisation, but only per-packet data can confirm it.

**Tracking loss.** Gap per packet = `seq - previousSeq - 1`. With the hand out of view, the logged loss matched the sequence arithmetic exactly (e.g. a jump of 160 with 30 packets received gives 130 lost frames; 78 minus 30 gives 48). Hand in view: 0 lost.
- Restart bug: restarting `main.py` while Unity kept running reset `seq` to 1, producing a negative "loss" (-742). Fix: only count a gap when `seq > previousSeq + 1`; if `seq <= previousSeq` the sender restarted, so a warning is logged and nothing is added.
- Known simplifications: frames before the first detection of a run (and after a restart) are not counted as lost, because Unity has no earlier `seq` to compare with; a log window that straddles a restart mixes packets from both runs. "Lost" here includes frames without a hand and, rarely, packets overwritten in the latest-only buffer before `Update` read them, so tracking loss and packet loss cannot yet be separated.

**Limitations to state in the write-up.** This measures software pipeline latency only, from the moment `cap.read()` returns to Unity's `Update`. Camera exposure and buffering, and display latency, need an external method such as slow-motion video.

**Idea to test (not done yet):** `cv2.imshow` is called before inference and the send, so it counts against the arrival latency. Moving `imshow`/`waitKey` after `sendto` should lower it; to be measured before/after with the CSV.

## Open questions and next steps

- **Filter comparison (next):** exponential smoothing is in place (`smoothing = 13`, with lag on fast movement). Next, compare it against the One Euro filter (Casiez et al., CHI 2012), which adapts smoothing to speed to trade lag against jitter, and quantify both once instrumentation exists.
- **Bottom-of-image loss:** remap the usable input range with `Mathf.InverseLerp`, and/or reposition the camera.
- **Instrumentation (in progress):** capture timestamp, sequence number, arrival/update latency and lost-frame counting are done (see 2026-11-26 to 2026-11-28). Next: log one row per packet to CSV (seq, gap, t_capture, t_arrival, t_update, target and smoothed position, smoothing), then analyse latency distribution, jitter and tracking loss in a notebook. A shared timestamp measures pipeline latency (capture to Unity `Update`) only; camera exposure and display latency need an external method such as slow-motion video.
- **Interaction:** pinch to grab (thumb-index distance normalised by hand size, with hysteresis), then scaling.
- **Multimodal:** voice commands combined with gesture.
- **Housekeeping:** `.gitattributes` for line endings; README architecture diagram and demo GIF.
