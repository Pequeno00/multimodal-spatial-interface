# Roadmap

Where the project is heading, and why. Progress and measured results live in `devlog.md`; this file records the plan and the decision points. Effort sizes are relative (S = a session, M = several sessions, L = many), not dates.

## Direction

A real-time, measured hand-interaction pipeline (webcam -> MediaPipe -> UDP -> Unity), extended into a live loop where a real object held up to the webcam becomes a 3D model in Unity that can be grabbed, moved, rotated and scaled by hand. The measurement-first approach (latency, jitter, tracking loss, error against ground truth) is kept throughout; it is what separates this from a demo.

The research hook is **metric scale**: single-image 3D models have no real-world size. MediaPipe's `hand_world_landmarks` are in metres, so the hand can act as a ruler. Caveat to report honestly: that metric scale comes from a learned prior about typical hand size, not a measurement, so it is biased for hands larger or smaller than average and is only valid at the depth of the hand. The experiment is therefore *uncalibrated vs calibrated* (measure the user's real hand size once) against a ruler, over 10-20 objects.

Voice + gesture fusion (the original plan) is now an optional stretch, not a core stage.

## Stages

| Stage | Goal | Measurable output | Size | Status |
|---|---|---|---|---|
| 0 | Baseline measurements and an honest README | 3x still and 3x motion runs; README that matches the devlog | S | done |
| 1 | Tracking quality | Exponential vs One Euro filter: jitter, lag, trade-off curve | M | done |
| 2 | Interaction core | Grab, move, rotate, scale; detection precision/recall | L | |
| 3 | Object to 3D, offline | Photo to `.glb` to Unity, with failure cases | M | |
| 4 | Live reconstruction loop | Capture-to-interactable time (p50/p95) | L | |
| 5 | Metric scale | Size error over 10-20 objects, uncalibrated vs calibrated | M | |
| 6 | Evaluation and write-up | Small user study, README GIF, short report | L | |
| parallel | Open-source contributions | 1-2 real contributions | ongoing | |

### Stage 0: baseline and README (done)
- Six baseline recordings (3 still, 3 motion) under the same conditions, a multi-run notebook comparison, and the `imshow`-after-`sendto` experiment (no measurable effect). README rewritten to match the measurements; `requirements.txt` is UTF-8. Results are in `devlog.md`.

### Stage 1: tracking quality (done)
- The CSV stores the raw `target`, so recorded runs were **replayed through different filters offline in the notebook** without re-recording.
- Exponential smoothing and the One Euro filter (Casiez et al., CHI 2012) were compared on jitter, lag and the trade-off curve, with parameters chosen on one session and tested on another (notebook sections 10-12). One Euro (1.2 / 1.5, follow ease 60) is the default; the exponential filter stays selectable. The time step comes from the sequence number.
- Tracking loss at the image edges was measured (section 13). A vertical remap (`yLimit = 0.90`) leaves at most 2.5 % of the Cube's travel unreachable on slow downward movement. Left open: the loss point drifts between sessions (a calibration step would replace the constant) and fast movement was not re-recorded with the remap.

### Stage 2: interaction core
- Protocol v2: all 21 landmarks, handedness and world landmarks, with a version field; document it.
- Pinch-to-grab with hysteresis (thumb-index distance normalised by hand size), rotation from the palm normal (landmarks 0, 5, 17), then scaling.
- Metrics on recorded sequences: grab detection precision/recall, false releases. Unit tests on recorded landmark data.
- Decision to make here: compute gestures in Python or in Unity.

### Stage 3: object to 3D, offline
- Hardware (confirmed): neither available machine has an NVIDIA GPU (main PC: AMD Radeon RX 6700; Fedora laptop: no dedicated GPU), and most open image-to-3D models target CUDA. Plan: run reconstruction offline on a hosted GPU (Colab/Kaggle; check current limits) and treat the model as a black box; optionally time-box one session to try local routes (CPU, or ONNX Runtime with DirectML on the AMD GPU). A live loop would then need a remote reconstruction service or a lighter model, which is a decision for the gate below.
- The metric-scale contribution (stage 5) does not depend on running the reconstruction live, so it is not blocked by this.
- Photo -> remove hand/background -> image-to-3D -> `.glb`, imported into Unity by hand. Judge quality on own objects; record failure cases (transparent, thin, occluded).
- **Gate:** if quality or hardware makes a live loop unrealistic, narrow the project to stages 0-2 plus the evaluation (still a strong portfolio piece).

### Stage 4: live loop
- Reconstruction runs as a **separate process** (it must never stall the 30 fps tracking). The mesh is written to disk; only a small `mesh_ready` message with the path goes to Unity, which loads it at runtime.
- Extend the notebook with capture-to-interactable time.

### Stage 5: metric scale
- Scale the mesh from the hand's world landmarks; measure against a ruler for 10-20 objects; compare uncalibrated and calibrated scale; report failures.

### Stage 6: evaluation and write-up
- Small user study (8-10 people: task time, errors, SUS), demo GIF at the top of the README, architecture diagram, short report in workshop-paper style.

### Open-source track
- Start after stage 2, when real issues from this project exist. Pick one or two projects and stay with them (documentation and examples around MediaPipe's Tasks API are the realistic entry). Verify recent activity and issue labels before investing time.
