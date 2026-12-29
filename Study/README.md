# Ring-and-Wire on Quest 3

> **Earlier Ring-only protocol.** For the current study, see the [TA + Ring project guide](TA-Ring/README.md) and [Pilot 40 instructions](Pilot40.zh-CN.md).

[Short paper draft](ShortPaper.md) · [中文方案](README.zh-CN.md) · [Introduction and sources](Introduction.md) · [Mac guide](Mac/README.md) · [Mouse preview](Preview.html)

Does freedom to reposition change the performance cost of movement-contingent elbow feedback? The checked-in scene starts in **Dry Run**, with device output locked. Keep the device disconnected for rehearsal. The study reuses eTactileKit hardware. No human or physical output testing is implied by a successful build.

## Session design

Each participant performs 72 formal paths and eight practice paths. Each stance begins with two practice pushes and two practice pulls. The three feedback blocks in that stance each shuffle six pushes and six pulls. There are no extra trials. Practice is logged separately.

| Factor | Definition |
|---|---|
| Stance | Free allows body movement and stepping. Wall requires back contact. |
| Feedback | Baseline (B, no output), Tactile (T), Discomfort (D). T and D share an elbow-flexion mapping with separate individual endpoints. The labels describe intended sensations. |
| Direction | Push away from the body or pull toward the body along the same straight path. |
| Length | 25 cm between entry and exit planes, independent of reach. |
| Order | IDs 1–9999. Six feedback permutations repeat across stances. Starting stance alternates every six IDs. IDs 1–12 cover all order combinations. |

The stance anchor is captured at practice onset. All three blocks within a stance share the same world-fixed path. The axis follows horizontal gaze at anchoring, 10 cm below the shoulder. For shoulder-to-ring-centre reach L, the far end is placed at horizontal depth sqrt((0.95 L)² − 0.10²) − 0.02 m. This reserves space for the pull staging marker. The near end is 25 cm closer. Check both ends, tracking noise, controller visibility and posture in a disconnected rehearsal. Dry Run uses L = 0.65 m if unset and can fall back to an estimated shoulder.

## Ring-and-Wire geometry and timing

Use the v0.2.0 app with the matching console. The ring has a 5 cm inner diameter and a 1 cm thick rim. The wire diameter is 1 cm. Diametral clearance is 4 cm, so the radius available to the ring centre is **2 cm**. The white ring translates with the controller offset, 5 cm along its local forward axis. The ring plane stays perpendicular to the wire. Nothing snaps the ring onto the wire. The orange and blue outlines are guides.

[Amini et al., VRST 2025](https://mrezaamini.github.io/papers/vrst25-tunnels.pdf#page=5) compare the two steering tasks. [Amini et al., CHI 2026, §§4.3–4.4](https://mrezaamini.github.io/papers/chi26-steeringTP.pdf#page=5) include our selected 25 cm length and 4 cm clearance. The fixed geometry, stance manipulation, repetitions and error policy here serve a different research question.

1. Return within 15 cm horizontally of the head anchor. In manual mode the experimenter releases the trial with Space. Centre the ring within 1.2 cm of the staging point 2 cm before the wire. Hold for 0.30 s until green.
2. After Go, enter in the indicated direction with radial deviation below 2 cm. A miss returns to staging. Valid entry starts MT and requests arming in active device blocks. Go to entry includes approach travel. Keep this interval separate from MT.
3. Move quickly and accurately. Contact turns the ring red. Continue through the blue exit guide. The first forward crossing of the exit plane ends timing even if off-centre. Both gate times use linear interpolation between frames. A 30 s timeout counts as incomplete, with a blank exit flag. STOP during movement restarts that trial with a new attempt. STOP after the trial has been recorded preserves its result.
4. While on the wire, contact starts at radial deviation ≥ 2 cm. Outside time uses > 2 cm. Count each continuous contact once. Retreat behind the entry has its own count and duration. Intervals are clipped to the timing window and classified by their endpoint. A clean completion requires reaching the exit without contact or retreat.

## Ratings and time budget

After calibration and before first practice, record current arm fatigue once. After each block present five independent 0–10 numerical ratings, one per page. Ask participants to consider only the paths in that block, excluding calibration and reference checks. If nothing was felt, use zero for sensation, unpleasantness and pain. Worry and fatigue remain independently answerable. These are study-specific ratings. The fatigue item is a single NRS.

| CSV field | Reference period |
|---|---|
| arm_fatigue_now | Current fatigue of the task arm |
| sensation_strength_avg | Mean device sensation during the paths |
| unpleasantness_avg | Mean unpleasantness during the paths |
| pain_peak | Peak pain during the paths |
| movement_worry | Worry that moving the arm might feel uncomfortable |

Allow **45–60 minutes per participant** as a planning estimate. Budget 15–20 min for consent, fitting and individual calibration, 6–10 min for instructions, stance changes, warm-ups and checks, 11–16 min for 80 paths at 8–12 s each including reset, 3–5 min for surveys, five 60 s inter-block rests, and about 3 min for debriefing. The last survey ends the session. Longer rests and interruptions add time. Verify with a pilot.

## Data and planned analysis

Within a session, join by stance, block, practice flag, zero-based trial and attempt. The console displays trial numbers from one. The four raw CSVs are kept on the headset and synced to the console.

- **trials** has the final attempt. Check `task=ring_wire_v1` and exclude practice and dry runs for formal analysis. `path_length_m` is the design length. `travel_m` sums clipped 3D displacements. `mean_speed_m_s` divides travel by elapsed time. `crossings` counts contact episodes. `retreats` counts returns behind the entry. `clean_completion`, `completed` and `exit_inside` are distinct.
- **frames** contains preparation, pauses and surveys too. Match the final attempt and filter `phase=Task`, `practice=0`, `paused=0`, `timed_dt_s>0`, including the last frame in Feedback. `cursor_x/y/z` is the raw ring centre. Clipped `ring_local_x_m` and `ring_local_y_m` are rightward and upward offsets. `from_near_m` is signed distance from the near end along the wire, for both directions. Negative positions or positions past 25 cm can indicate retreat.
- **events** contains anchor positions, transitions, missed entries and retries. **questionnaire** has a fatigue-only row followed by six block rows. Ratings are shared across directions within a block.

### Sampling and interpretation

The Android app requests 90 Hz when supported. Use successive `t_unity_s` values for actual per-frame intervals. Body timestamps (`body_sample_time_s`) come from the tracking provider. Repeated poses can span multiple frames. Use `body_sample_new`, validity flags, raw elbow and wrist positions and `flexion_raw_deg` to examine tracking. `flexion_deg` is the filtered, zeroed estimate. Avoid treating head motion as a direct measure of steps.

Task commands target 50 Hz during active output. `command_sent_s`, `command_level` and `command_accepted` capture task intensity send attempts and the local API result. Calibration and off requests are excluded. `first_output_s` and `first_output_from_near_m` describe the first successful nonzero command within MT. A missing command is NaN. The command integral `dose_intensity_s` is in application units. Angle-zone occupancy can occur without stimulation. These logs cannot establish delivered charge or perceptual onset.

### Short paper contrasts

Run `python3 Study/baseline.py Study/Mac/Sessions/*_trials.csv`. Keep each original trials file beside its matching frames file. The script writes separate outputs per session.

| Suffix | Summary |
|---|---|
| trials_cells | 12 stance × feedback × direction cells with six formal attempts expected each |
| trials_baseline | Active conditions relative to the no-output baseline |
| trials_contrasts | D minus T in each stance and the Wall minus Free difference, by direction and equally weighted across directions |
| trials_quality | With companion frames, inter-frame gaps, observed app rate, valid new body samples per second and tracking coverage per final attempt |

The primary estimate is **(D − T)Wall − (D − T)Free** for `mt_s`, row `equal_push_pull`. Positive values indicate a larger D versus T time cost at the wall. Missing paired directions leave the estimate blank. Estimate uncertainty across participants. Check completion and clean completion on all formal trials, then MT, contact, outside fraction, exit accuracy and kinematics on completions. Inspect interruptions, missing data, sensation intensity and unpleasantness. Predefine a practical equivalence margin before claiming maintained performance.

Compare the same 12.5 cm halves in push and pull. The near half occurs first during pushes and last during pulls. Time crossing the midpoint is split by linear interpolation. Half means are time-weighted and include returns, with invalid body samples excluded from the relevant mean. Use the source trajectories to check anticipatory positioning and timing of first feedback. Fixed geometry supports no comparison of widths. Only legacy multi-width logs receive descriptive steering fits.

Run `python3 -m unittest discover -s Study` for the synthetic log test. In Unity use **eTactileKit → Quest 3 → Check steering protocol**. Batch APK builds run the same checks.

## Requirements

- Meta Quest 3 with developer mode and USB debugging
- Unity 6000.0.46f1 with Android Build Support (only to rebuild the app)
- Rehearsals use no board. Device sessions require a separately validated eTactileKit setup.
- Windows or macOS with Python 3 (standard library only)
- Headset and computer on the same network that allows TCP 47931

## Quick start (Windows)

All scripts are in `Study/Mac/`.

1. `Build.bat` builds `Quest3-SIID.apk` with Unity in batch mode. Skip this if you have an APK.
2. `Install.bat` installs the APK on a connected Quest over adb.
3. Put the headset on and start **Quest 3 Elbow Study**. The start screen shows the headset IP.
4. `Start.bat` starts the console and opens it in the browser.
5. Type the headset IP, press Enter to connect, enter the participant number, and press Enter to start.

On macOS use `Setup.command`, `Build.command`, `Install.command` and `Start.command`.

## Console keys

| Key | Action |
|---|---|
| Esc | Stop everything |
| Enter | Connect, start, or continue |
| Space | Release the next path in manual mode |
| A | Toggle manual or automatic path start |
| R | Resume after a stop |
| 1 / 2 / 3 | Straight arm, maximum flexion, reach |
| K | Reconnect and re-measure |
| C | Calibrate current level |
| Up / Down | Change current level |
| D | Export data |

## Bench test of the board

`Study/BoardTest.bat` runs `Study/board_test.py`, a standalone terminal tool that talks to board 604FE0 over Wi-Fi. It starts at zero, caps current at 450 and can drive all 32 electrodes or one. `python Study/board_test.py --check` only connects and configures, with no output.

## Safety

- Electrotactile stimulation on people needs ethics approval and informed consent.
- Test the board on the bench before any skin contact. Never place electrodes on the chest, head or neck, or on anyone with an implanted device.
- Current is capped at 450 in the app and in `board_test.py`.
- Stop with Esc in the console or button B on the right controller. The controller stop works without the network. Do not treat the wireless stop as a hardware emergency stop.
- The headset has no pairing code. It accepts only the first computer that connects after launch. Add a code before running on a shared network.
- Use separate calibration for each participant. The console rejects ID 0 and never restores pilot values.

## Layout

```
Study/
  Mac/              console (console.py, index.html), build and install scripts, board status
  board_test.py     bench tool for the board
  baseline.py       per-person baseline comparison of trials CSVs
  Introduction.md   draft Introduction for the paper
5_APIs/2_Unity_API/Assets/2_Scripts/2_ElbowPrototype/
  SteeringProtocol.cs   trial generator, geometry and gate timing
  ElbowStudySession.cs   study flow, blocks, paths, logging
  MacStudyPanel.cs       headset panel and console commands
  QuestStudyLink.cs      signed TCP link to the console
  VrQuestionnaire.cs     in-headset questionnaire
  ElbowHumanoidAvatar.cs arm and controller display
```

See the [short paper introduction and references](Introduction.md#references).
