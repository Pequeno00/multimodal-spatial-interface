# Roadmap

Where the project is heading, and why. Progress and measured results live in `devlog.md`; this file records the plan and the decision points. Effort sizes are relative (S = a session, M = several sessions, L = many), not dates.

## Direction

A real-time, measured hand-interaction pipeline (webcam -> MediaPipe -> UDP -> Unity), extended into a live loop where a real object held up to the webcam becomes a 3D model in Unity that can be grabbed, moved, rotated and scaled by hand. The measurement-first approach (latency, jitter, tracking loss, error against ground truth) is kept throughout; it is what separates this from a demo.

The research hook is **metric scale**: single-image 3D models have no real-world size. MediaPipe's `hand_world_landmarks` are in metres, so the hand can act as a ruler. Caveat to report honestly: that metric scale comes from a learned prior about typical hand size, not a measurement, so it is biased for hands larger or smaller than average and is only valid at the depth of the hand. The experiment is therefore *uncalibrated vs calibrated* (measure the user's real hand size once) against a ruler, over 10-20 objects.

Voice + gesture fusion (the original plan) is now an optional stretch, not a core stage.

## Stages

| Stage | Goal | Measurable output | Size |
|---|---|---|---|
| 0 | Baseline measurements and an honest README | 3x still and 3x motion runs; README that matches the devlog | S |
| 1 | Tracking quality | Exponential vs One Euro filter: jitter, lag, trade-off curve | M |
| 2 | Interaction core | Grab, move, rotate, scale; detection precision/recall | L |
| 3 | Object to 3D, offline | Photo to `.glb` to Unity, with failure cases | M |
| 4 | Live reconstruction loop | Capture-to-interactable time (p50/p95) | L |
| 5 | Metric scale | Size error over 10-20 objects, uncalibrated vs calibrated | M |
| 6 | Evaluation and write-up | Small user study, README GIF, short report | L |
| parallel | Open-source contributions | 1-2 real contributions | ongoing |

### Stage 0: baseline and README
- Record, under the same conditions (Editor, `smoothing = 13`, same lighting and hand position): a **still-hand** run and a **motion** run, three times each (~30 s). Rename each CSV to say what it is (e.g. `baseline_still_1.csv`).
- Extend the notebook to load several runs and compare them (spread between runs, not a single run).
- Experiment: move `cv2.imshow`/`waitKey` after `sendto` in `main.py`, repeat the six recordings, compare arrival latency before and after.
- README: Unity 6, Python version, model download, run from `spatial-interface/`, measured latency table; drop "near-zero latency" and the Kalman remark. Re-save `spatial-interface/requirements.txt` as UTF-8 (currently UTF-16).

### Stage 1: tracking quality
- The CSV stores the raw `target`, so recorded runs can be **replayed through different filters offline in the notebook** without re-recording.
- Compare exponential smoothing and the One Euro filter (Casiez et al., CHI 2012) on jitter (spread of the output during still runs), lag (motion runs) and the trade-off curve while sweeping each filter's parameters.
- Implement the winner in C#. Fix the bottom-of-image tracking loss (`Mathf.InverseLerp` range and/or camera position) after a controlled slow-downward test that records the `y` value where tracking drops.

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

## Milestones (soft targets)

The goal is a **finished, recruiter-ready repository** rather than the maximum number of features: a feature that is half done reads worse than a smaller scope that is complete and measured. Dates are soft; they follow the university calendar (tests and course projects until 10 December, vacation from 11 December).

- **v0.2, about 20 December:** stage 0 and stage 1 done. Honest README (matches the measurements), filter comparison with results, `InverseLerp` fix.
- **v1.0, around 31 December:** stage 2 done (at least grab, move and rotate; scaling if time allows), README with demo GIF, architecture diagram and results table, one sample CSV so the notebook runs from a fresh clone, tag and GitHub release.
- **v2, January onward:** stages 3-6 (object to 3D, live loop, metric scale, user study), clearly labelled as in progress in the README until finished.

**v1.0 checklist (what a recruiter sees in the first minute):**
- Demo GIF at the top of the README and a three-line summary of what it does.
- Results table with measured numbers (latency p50/p95, tracking loss, jitter before and after filtering) linking to the notebook.
- Architecture diagram and the design decisions (UDP, separate process, background thread), in a few lines.
- "How to run" verified on a **fresh clone**.
- Limitations stated honestly; devlog linked.
- Repository description and topics set, repository pinned on the GitHub profile.

**Plan B** if stage 2 slips: v1.0 is stages 0-1 plus grab and move. Cut order if time gets tight: voice, user study, live loop.

## Optional stretch
- Voice + gesture fusion ("make this bigger" while holding the object), framed by Bolt's "Put-That-There".

## Claims to verify before citing
Papers and models mentioned in planning conversations (for example recent feed-forward reconstruction papers and SAM 3D) and the state of third-party open-source repositories were not verified.
