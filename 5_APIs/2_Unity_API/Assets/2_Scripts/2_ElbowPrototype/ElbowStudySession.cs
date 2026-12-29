using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using Trial = SteeringProtocol.Trial;

/// <summary>
/// Within-participant study of posture and movement-contingent elbow feedback.
/// Legacy six-block protocol or a separate, output-locked TA/Ring pilot.
/// </summary>
[DefaultExecutionOrder(200)] // after QuestProElbowPrototype (100) has read the body this frame
public partial class ElbowStudySession : MonoBehaviour
{
    public enum Condition { Baseline, Tactile, Discomfort }
    public enum Stance { Wall, Free, Standing, SeatedSupported }
    public enum Phase { Idle, Calibration, PreFatigue, StanceIntro, Practice, Announce, WarmUp, DriftCheck, Task, Questionnaire, Rest, StanceBreak, Done }
    private enum TrialState { Home, Ready, Go, Running, Feedback }

    [Header("References")]
    public QuestProElbowPrototype proto;
    public OVRCameraRig rig;
    [Tooltip("Transparent, double-sided material for the start and goal (the setup menu creates one). Empty = made at runtime.")]
    [UnityEngine.Serialization.FormerlySerializedAs("tubeMaterial")]
    public Material markerMaterial;

    [Header("Participant")]
    [Min(1)] public int participantNumber = 1;
    public QuestProElbowPrototype.TrackedArm stimulatedArm = QuestProElbowPrototype.TrackedArm.Right;
    [Tooltip("Clear current levels, elbow zero and ROM when Play starts, so nothing carries over from the last participant.")]
    public bool clearCalibrationAtStart = true;

    [Header("Stimulation zones (flexion deg, 0 = straight)")]
    public float sharedOnset = 55, sharedPlateau = 75;
    [Tooltip("Rehearse without kit output. Read once on entering Play.")]
    public bool dryRun = true;
    private bool preview;

    [Header("Steering task")]
    [Tooltip("Path height below the shoulder (m).")]
    public float heightBelowShoulder = 0.10f;
    [Tooltip("Cursor offset from the controller anchor, in the controller's local space (m).")]
    public Vector3 cursorOffset = new Vector3(0f, 0f, 0.05f);
    [Tooltip("Before each path the head must be within this distance of the stance start spot (m, horizontal).")]
    public float homeRadius = 0.15f;
    public float startHoldSeconds = 0.3f;
    public float trialTimeoutSeconds = 30f;
    private const string taskInstruction = "Move the white ring along the wire without touching it.\n" +
                                          "Move as quickly and as accurately as you can.";

    [Header("Block timing")]
    public int warmUpReps = 4;
    public float restSeconds = 60f;
    public float referencePulseSeconds = 1f;

    [Header("Calibration results (set during the session)")]
    [Tooltip("Arm length L (m): shoulder to cursor with the arm held straight forward.")]
    public float armLength = 0f;

    private readonly VrQuestionnaire questionnaire = new VrQuestionnaire();
    private static bool IsSurvey(Phase p) => p == Phase.Questionnaire || p == Phase.PreFatigue;

    // Six permutations balance position and first-order carryover within each stance.
    private static readonly Condition[][] Williams =
    {
        new[] { Condition.Baseline, Condition.Tactile, Condition.Discomfort },
        new[] { Condition.Baseline, Condition.Discomfort, Condition.Tactile },
        new[] { Condition.Tactile, Condition.Baseline, Condition.Discomfort },
        new[] { Condition.Tactile, Condition.Discomfort, Condition.Baseline },
        new[] { Condition.Discomfort, Condition.Baseline, Condition.Tactile },
        new[] { Condition.Discomfort, Condition.Tactile, Condition.Baseline },
    };

    public Phase CurrentPhase { get; private set; } = Phase.Idle;
    public string ParticipantId => "P" + participantNumber.ToString("00");
    public int WilliamsRow => Mathf.Max(0, participantNumber - 1) % Williams.Length;
    public bool WallFirst => ((participantNumber - 1) / Williams.Length) % 2 == 0;

    private Condition[] order;
    private Stance[] stanceOrder;
    private int stanceIdx, condIdx, blockNumber;
    private Stance CurStance => stanceOrder[stanceIdx];
    private Condition CurCondition => order[condIdx];

    private List<Trial> trials = new List<Trial>();
    private int trialIdx;
    private TrialState trialState;
    private float stateTime;
    private double heldSince;
    private int attempt;
    private double frameTime, previousTime, entryTime, endTime;
    private Vector3 previousCursor, previousHead;
    private float lastMt, timedDelta, shoulderTime, maxShoulderBack;
    private bool exitInside, shoulderAnchorValid;
    private bool touching, behindEntry;
    private float travel, retreatTime, contactTime;
    private int retreats;
    private double firstOutput, goTime;
    private float firstOutputFromNear;
    private Vector3 timedPosition;
    private Half near, far;

    // Time-weighted kinematics in fixed physical halves. Invalid samples never contribute zeros.
    private struct Half
    {
        public float time, flexTime, shoulderTime, flexSum, backSum;
        public void Add(float dt, QuestProElbowPrototype body, float back)
        {
            time += dt;
            if (body.TrackingValid) { flexTime += dt; flexSum += dt * body.Flexion; }
            if (!float.IsNaN(back)) { shoulderTime += dt; backSum += dt * back; }
        }
        public float Flexion => flexTime > 0 ? flexSum / flexTime : float.NaN;
        public float Back => shoulderTime > 0 ? backSum / shoulderTime : float.NaN;
    }
    private bool paused;
    private bool manualStart = true;   // the experimenter releases each path with Space
    private bool goRequested;
    private float restUntil;
    private string panelMessage = "";

    // Stance anchor (world-fixed from practice through all three blocks)
    private Vector3 anchorHead, anchorShoulder, anchorFwd, anchorRight;

    // Per-trial metrics
    private float devSum, devMax, timeOutside, nearDevSum, farDevSum;
    private float flexSum, flexMax, flexMin, timeInZone, dose, headTravel, maxHeadBack, maxForward, maxShoulderRise, runTime;
    private int crossings, zoneEntries, maxTarget;
    private bool prevInZone;

    // Visuals
    private SteeringTrack track;
    private Transform cursor, homeMarker, heldModel;
    private bool hidModel;
    private Renderer cursorRenderer, homeRenderer;
    private Canvas panelCanvas;
    private Text panelText;
    private Image panelBackground;

    // Logs
    private StreamWriter framesLog, trialsLog, questLog, eventsLog;
    private float nextFlush;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    //--------------------------------------------------------------------------------------//
    // Setup
    //--------------------------------------------------------------------------------------//
    private void Awake()
    {
        if (proto == null) proto = FindFirstObjectByType<QuestProElbowPrototype>();
        if (rig == null && proto != null) rig = proto.rig;
        if (proto == null || proto.manager == null || rig == null) { Debug.LogError("[Study] Needs QuestProElbowPrototype and OVRCameraRig.", this); enabled = false; return; }
        // Runs before the prototype's Start, so its own log already carries the right id and arm.
        proto.participantId = ParticipantId;
        proto.arm = stimulatedArm;
        proto.studyMode = true;
#if TA_RING_PILOT40
        pilot40 = true;
#endif
#if ELBOW_OUTPUT_LOCKED
        dryRun = true;
#endif
#if TA_RING_KIT_SETUP
        pilot40 = false;
        dryRun = true;
        participantNumber = 9007;
        proto.manager.PrepareSetup();
#endif
        preview = pilot40 || dryRun;
        if (pilot40)
        {
            // Reference angles for offline coverage. The pilot has no output path.
            sharedOnset = 55f;
            sharedPlateau = 75f;
            manualStart = false;
            questionnaire.UsePilotItems(!proto.leftArm);
        }
        proto.OutputLocked = preview;
#if !TA_RING_KIT_SETUP
        if (preview) proto.manager.enabled = false;
#endif
        proto.allElectrodes = true; // one pad alone was not perceptible at the elbow
        proto.stimMode = QuestProElbowPrototype.StimMode.Off;
        proto.showPcPanel = false;
        if (preview || clearCalibrationAtStart || Application.platform==RuntimePlatform.Android)
        {
            proto.tactileLow = proto.cueIntensity = proto.minIntensity = proto.maxIntensity = 0;
            proto.zeroOffsetDeg = 0;
            proto.romMaxDeg = 0;
            armLength = 0;
        }
        SelectOrder();
    }

    private void Start()
    {
        proto.StopPressed += OnStopPressed;
        if (pilot40 && OVRManager.display != null) OVRManager.display.RecenteredPose += PilotRecentered;
        var go = new GameObject("Steering track");
        track = go.AddComponent<SteeringTrack>();
        cursor = track.Init(markerMaterial != null ? markerMaterial : MakeMaterial(new Color(0.55f, 0.8f, 1f, 0.28f), true),
                   MakeMaterial(Color.white, false), out cursorRenderer);
        bool right = stimulatedArm == QuestProElbowPrototype.TrackedArm.Right;
        var anchor = right ? rig.rightControllerInHandAnchor : rig.leftControllerInHandAnchor;
        if (anchor != null) heldModel = anchor.Find(right ? "Controller Model Right" : "Controller Model Left");
        homeMarker = MakePrimitive(PrimitiveType.Cylinder, "Start spot", new Vector3(homeRadius * 2f, 0.003f, homeRadius * 2f),
                                   new Color(0.2f, 0.9f, 0.4f), out homeRenderer);
        cursor.gameObject.SetActive(false);
        homeMarker.gameObject.SetActive(false);
        CreatePanel();
#if UNITY_ANDROID && !UNITY_EDITOR
        StartMacPanel();
#else
        OpenLogs();
        LogEvent($"session ready participant={ParticipantId} williams_row={WilliamsRow} order={string.Join(">", order)} " +
                 $"stances={string.Join(">", stanceOrder)} arm={stimulatedArm} fidelity=\"{proto.FidelityRequestResult}\"");
#endif
#if TA_RING_KIT_SETUP
        SetPhase(Phase.Calibration);
#else
        SetPhase(Phase.Idle);
#endif
    }

    private void OnDestroy()
    {
        if (pilot40 && OVRManager.display != null) OVRManager.display.RecenteredPose -= PilotRecentered;
        if (proto != null) { proto.Disarm(); proto.StopPressed -= OnStopPressed; }
        link?.Dispose();
        CloseLogs();
    }

    private void OnApplicationQuit() => CloseLogs();

    //--------------------------------------------------------------------------------------//
    // Main loop
    //--------------------------------------------------------------------------------------//
    private void LateUpdate()
    {
        if (proto == null) return;
        Vector3 head = rig.centerEyeAnchor.position;
        Transform hand = stimulatedArm == QuestProElbowPrototype.TrackedArm.Right ? rig.rightHandAnchor : rig.leftHandAnchor;
        Vector3 cursorPos = hand.TransformPoint(cursorOffset);
        if (CurrentPhase == Phase.Calibration)
            cursor.rotation = Quaternion.LookRotation(rig.centerEyeAnchor.forward);
        cursor.position = cursorPos;
        frameTime = Time.realtimeSinceStartupAsDouble;
        if (pilot40) ReadPilotInput(hand);
#if TA_RING_KIT_SETUP
        UpdateKitSetup(cursorPos);
        UpdatePanel(head);
        return;
#else
        UpdateMac(cursorPos,head);

        timedDelta = 0;
        float dev = float.NaN, progress = float.NaN;
        Phase framePhase = CurrentPhase; // so the Return that submits the questionnaire does not also skip the rest
        if (!paused)
        {
            switch (CurrentPhase)
            {
                case Phase.Calibration:
                case Phase.StanceIntro:
                case Phase.StanceBreak:
                case Phase.Announce:
                    if (pilot40) PilotTick(cursorPos, OVRInput.GetDown(OVRInput.RawButton.A, OVRInput.Controller.RTouch));
                    break;
                case Phase.Practice:
                case Phase.Task:
                    if (CurrentPhase == Phase.Task && !CheckOutput()) break;
                    if (!pilot40 || PilotCanStep()) StepTrial(head, cursorPos, out dev, out progress);
                    break;
                case Phase.PreFatigue:
                case Phase.Questionnaire:
                    questionnaire.Tick(rig.centerEyeAnchor, rig.leftHandAnchor, rig.rightHandAnchor, stimulatedArm == QuestProElbowPrototype.TrackedArm.Right);
                    if (questionnaire.Done) SubmitSurvey();
                    break;
                case Phase.Rest:
                    if (Time.unscaledTime >= restUntil) AdvanceAfterRest();
                    break;
            }
        }
#if UNITY_EDITOR || UNITY_STANDALONE
        if (!paused && (CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task) &&
            trialState == TrialState.Home && Input.GetKeyDown(KeyCode.Space)) goRequested = true;
        if (Input.GetKeyDown(KeyCode.Return) && !IsSurvey(framePhase) && CurrentPhase == framePhase)
        { if (paused) Resume(); else Continue(); }
        if (!preview && !paused && Input.GetKeyDown(KeyCode.F)) ReferencePulse();
        if (Input.GetKeyDown(KeyCode.L)) SetArmLength(cursorPos);
#endif
        questionnaire.SetVisible(IsSurvey(CurrentPhase) && !paused);
        bool steering = !paused && (CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task)
                        && trialState != TrialState.Home && trialState != TrialState.Feedback;
        cursor.gameObject.SetActive(steering || (!paused && CurrentPhase == Phase.Calibration));
        // Hide only the visible controller model, leaving the tracked anchor and input active.
        if (heldModel != null)
        {
            if (steering && heldModel.gameObject.activeSelf) { heldModel.gameObject.SetActive(false); hidModel = true; }
            if (!steering && hidModel) { heldModel.gameObject.SetActive(true); hidModel = false; }
        }
        UpdatePanel(head);
        WriteFrame(head, cursorPos, dev, progress);
#endif
    }

    private void SubmitSurvey()
    {
        WriteQuestionnaire();
        if (CurrentPhase == Phase.PreFatigue) SetPhase(Phase.StanceIntro);
        else if (pilot40) SetPhase(stanceIdx == 1 && pilotSegment == 1 ? Phase.Done : Phase.Rest);
        else SetPhase(blockNumber == 6 ? Phase.Done : Phase.Rest);
    }

    private bool CheckOutput()
    {
        if (preview || trialState != TrialState.Running) return true;
        if (proto.TrackingValid && (CurCondition == Condition.Baseline || (proto.Armed && proto.manager.IsConnected))) return true;
        proto.Disarm();
        OnStopPressed();
        panelMessage = "Output unavailable. Check tracking and connection before Resume.";
        return false;
    }

    private void OnDisable()
    {
        link?.Dispose();
        if (hidModel && heldModel != null) { heldModel.gameObject.SetActive(true); hidModel = false; }
        if (proto == null) return;
        proto.StopCalibration();
        proto.EndReferencePulse();
        proto.Disarm();
        paused = true;
    }

    private void OnStopPressed()
    {
#if TA_RING_KIT_SETUP
        HaltSetup();
#endif
        if (CurrentPhase == Phase.Idle || CurrentPhase == Phase.Done) return;
        if (pilot40 && paused) return;
        if (pilot40) pauseStarted = Time.unscaledTime;
        paused = true;
        track.Show(false);
        LogEvent($"STOP pressed in phase {CurrentPhase} (trial {trialIdx}); session paused");
    }

    private void Resume()
    {
        if (!paused) return;
        paused = false;
        if (pilot40)
        {
            if (CurrentPhase == Phase.Rest) restUntil += Time.unscaledTime - pauseStarted;
            ResetPilotTimer();
        }
        panelMessage = "";
        LogEvent("resumed");
        if (CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task)
        {
            if (trialState == TrialState.Feedback) { trialIdx++; attempt = 0; }
            else LogEvent($"trial {trialIdx} attempt {attempt} interrupted, restarting");
            BeginTrial(); // the interrupted path is run again from the start spot
        }
    }

    //--------------------------------------------------------------------------------------//
    // Phases
    //--------------------------------------------------------------------------------------//
    private void SetPhase(Phase p)
    {
        CurrentPhase = p;
        if (pilot40) ResetPilotTimer();
        panelMessage = "";
        track.Show(false);
        homeMarker.gameObject.SetActive(false);
        if (p != Phase.Task) { proto.Disarm(); proto.SuppressOutput = false; }
        switch (p)
        {
            case Phase.Calibration:
                proto.Configure(QuestProElbowPrototype.StimMode.Off, sharedOnset, sharedPlateau);
                break;
            case Phase.Practice:
                proto.Configure(QuestProElbowPrototype.StimMode.Off, sharedOnset, sharedPlateau);
                StartTrials(true);
                break;
            case Phase.Announce:
                if (pilot40) blockNumber = stanceIdx + 1;
                else blockNumber++;
                ConfigureCondition(CurCondition);
                break;
            case Phase.Task:
                StartTrials(false);
                break;
            case Phase.PreFatigue:
            case Phase.Questionnaire:
                surveyStart = frameTime;
                questionnaire.Begin(!pilot40 && p == Phase.PreFatigue, stimulatedArm == QuestProElbowPrototype.TrackedArm.Right);
                break;
            case Phase.Rest:
                restUntil = Time.unscaledTime + (pilot40 ? PilotRest : restSeconds);
                break;
        }
        LogEvent($"phase {p}" + (p == Phase.Announce || p == Phase.Task || p == Phase.Questionnaire
            ? $" stance={CurStance} condition={CurCondition} block={blockNumber}" : p == Phase.StanceIntro || p == Phase.Practice ? $" stance={CurStance}" : ""));
        if (p==Phase.Done) FlushAll();
    }

    private void ConfigureCondition(Condition c)
    {
        switch (c)
        {
            case Condition.Baseline: proto.Configure(QuestProElbowPrototype.StimMode.Off, sharedOnset, sharedPlateau); break;
            case Condition.Tactile:  proto.Configure(QuestProElbowPrototype.StimMode.Cue, sharedOnset, sharedPlateau); break;
            case Condition.Discomfort: proto.Configure(QuestProElbowPrototype.StimMode.Graded, sharedOnset, sharedPlateau); break;
        }
    }

    /// <summary>Experimenter's "Continue" for phases that wait on them.</summary>
    public void Continue()
    {
        if (link!=null && !link.Connected) { panelMessage="Mac disconnected"; return; }
        if (paused) { panelMessage = "Paused after STOP: press Resume first."; return; }
        // Only the participant's right A button can acknowledge a pilot stance.
        if (pilot40 && CurrentPhase != Phase.Idle) return;
        switch (CurrentPhase)
        {
            case Phase.Idle: SetPhase(Phase.Calibration); break;
            case Phase.Calibration:
                string missing = MissingCalibration();
                if (missing.Length > 0) { panelMessage = "Calibration incomplete: " + missing; return; }
                LogEvent($"calibration done zero={proto.zeroOffsetDeg:F2} rom={proto.romMaxDeg:F1} L={armLength:F3} " +
                         $"tLow={proto.tactileLow} tHigh={proto.cueIntensity} min={proto.minIntensity} max={proto.maxIntensity}");
                stanceIdx = 0;
                SetPhase(Phase.PreFatigue);
                break;
            case Phase.StanceIntro:
                if (!preview && !proto.ShoulderValid) { panelMessage = "Check shoulder tracking before practice."; return; }
                SetPhase(Phase.Practice);
                break;
            case Phase.Announce: SetPhase(Phase.WarmUp); break;
            case Phase.WarmUp: SetPhase(preview || CurCondition == Condition.Baseline ? Phase.Task : Phase.DriftCheck); break;
            case Phase.DriftCheck:
                if (proto.ReferencePulseActive || !proto.LevelsValid(proto.stimMode) || proto.cueIntensity >= proto.minIntensity)
                { panelMessage = "Check calibration or wait for pulse to finish."; return; }
                SetPhase(Phase.Task); break;
            case Phase.Rest: AdvanceAfterRest(); break;
            case Phase.StanceBreak: stanceIdx = 1; condIdx = 0; SetPhase(Phase.StanceIntro); break;
            default: panelMessage = $"Nothing to continue in {CurrentPhase}."; break;
        }
    }

    private void AdvanceAfterRest()
    {
        if (pilot40)
        {
            if (pilotSegment == 0) { pilotSegment = 1; SetPhase(Phase.Announce); }
            else SetPhase(Phase.StanceBreak);
            return;
        }
        if (condIdx < order.Length - 1) { condIdx++; SetPhase(Phase.Announce); }
        else if (stanceIdx == 0) SetPhase(Phase.StanceBreak);
        else SetPhase(Phase.Done);
    }

    private string MissingCalibration()
    {
        var m = new List<string>();
        if (participantNumber < 1) m.Add("participant number");
        if (preview && !pilot40 && armLength <= 0.2f) armLength = 0.65f;
        if (armLength < MinCalibArmLengthM) m.Add($"arm length L ({armLength * 100f:F0} cm) is below 50 cm");
        if (proto.ZeroSet && proto.zeroOffsetDeg > MaxCalibFlexionRawDeg)
            m.Add($"elbow zero ({proto.zeroOffsetDeg:F0} deg) is above {MaxCalibFlexionRawDeg:F0} deg; straighten arm");
        if (!(SteeringProtocol.FarDepth(armLength, heightBelowShoulder) > SteeringProtocol.Length + SteeringProtocol.StagingOffset))
            m.Add("check measured reach for a 25 cm path");
        if (sharedOnset < 0 || sharedPlateau < sharedOnset + 1) m.Add("invalid angle range");
        if (preview) return string.Join(", ", m);
        if (!proto.ZeroSet) m.Add("elbow zero");
        if (!proto.RomSet) m.Add("ROM max");
        else if (proto.romMaxDeg <= 110f) m.Add($"ROM {proto.romMaxDeg:F0} deg is not above 110 (screening)");
        if (!proto.LevelsValid(QuestProElbowPrototype.StimMode.Cue)) m.Add("T low / T high");
        if (!proto.LevelsValid(QuestProElbowPrototype.StimMode.Graded)) m.Add("I_min / I_max");
        if (proto.cueIntensity >= proto.minIntensity) m.Add("T high must be below D low");
        if (proto.Calibrating) m.Add("end current calibration first");
        return string.Join(", ", m);
    }

    //--------------------------------------------------------------------------------------//
    // Calibration helpers
    //--------------------------------------------------------------------------------------//
    private void SetArmLength(Vector3 cursorPos)
    {
        if (CurrentPhase != Phase.Calibration) return;
        if (!proto.ShoulderValid) { panelMessage = "Arm length not set: shoulder not tracked."; return; }
        armLength = Vector3.Distance(proto.ShoulderPosition, cursorPos);
        LogEvent($"set arm length L={armLength:F3} m");
    }

    private void SetZero() { if (proto.SetZeroFromCurrent()) LogEvent($"set zero offset={proto.zeroOffsetDeg:F2}"); }
    private void SetRom() { if (proto.SetRomMaxFromCurrent()) LogEvent($"set ROM max={proto.romMaxDeg:F1}"); }

    private int DriftLevel() => CurCondition == Condition.Tactile ? proto.cueIntensity
                              : CurCondition == Condition.Baseline ? 0 : proto.maxIntensity;

    public void ReferencePulse()
    {
        if (preview || paused || proto.ReferencePulseActive || CurrentPhase != Phase.DriftCheck) { panelMessage = "Reference pulse only in the drift check."; return; }
        int level = DriftLevel();
        if (!proto.StartReferencePulse(level, referencePulseSeconds)) { panelMessage = "Reference pulse refused (kit offline?)."; return; }
        LogEvent($"drift check pulse condition={CurCondition} level={level}");
    }

    private void LogDriftRating(int nrs) => LogEvent($"drift check NRS={nrs} condition={CurCondition} level={DriftLevel()}");

    //--------------------------------------------------------------------------------------//
    // Steering trials
    //--------------------------------------------------------------------------------------//
    private void StartTrials(bool practice)
    {
        try
        {
            trials = pilot40 ? SteeringProtocol.PilotTrials(stanceIdx, practice, pilotSegment)
                             : SteeringProtocol.Schedule(participantNumber, stanceIdx, blockNumber, practice);
            trialIdx = attempt = 0;
            if (practice) AnchorStance();
            BeginTrial();
        }
        catch (Exception e)
        {
            Debug.LogError("[Study] Could not start the paths: " + e);
            LogEvent("ERROR starting paths: " + e.Message);
            panelMessage = "Could not start the paths: " + e.Message;
            paused = true;
        }
    }

    private void AnchorStance()
    {
        // Re-anchoring after an active block could absorb a change in posture.
        anchorHead = rig.centerEyeAnchor.position;
        Vector3 f = rig.centerEyeAnchor.forward; f.y = 0;
        anchorFwd = f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
        anchorRight = Vector3.Cross(Vector3.up, anchorFwd);
        float side = stimulatedArm == QuestProElbowPrototype.TrackedArm.Right ? 1f : -1f;
        shoulderAnchorValid = proto.ShoulderValid;
        anchorShoulder = shoulderAnchorValid ? proto.ShoulderPosition
                       : anchorHead + Vector3.down * 0.25f + anchorRight * (0.18f * side);
        LogEvent($"stance anchor head={V(anchorHead)} shoulder={V(anchorShoulder)} fwd={V(anchorFwd)} shoulder_tracked={proto.ShoulderValid}");
        // With an eye-level tracking origin the head sits near y = 0 (not 1.6 m above it), so the floor is below it.
        float originY = rig.trackingSpace.position.y;
        float floorY = anchorHead.y - originY < 0.9f ? anchorHead.y - 1.6f : originY;
        homeMarker.position = new Vector3(anchorHead.x, floorY + 0.002f, anchorHead.z);
        if (pilot40)
        {
            var ends = SteeringProtocol.Path(anchorShoulder, anchorFwd, armLength, heightBelowShoulder, true);
            LogEvent($"axis near={V(ends[0])} far={V(ends[1])} right={V(anchorRight)} up={V(Vector3.up)}");
        }
        LogEvent($"floor y={floorY:F2} (head y={anchorHead.y:F2}, origin y={originY:F2})");
    }

    private void BeginTrial()
    {
        if (trialIdx >= trials.Count)
        {
            proto.SuppressOutput = false;
            track.Show(false);
            homeMarker.gameObject.SetActive(false);
            if (CurrentPhase == Phase.Practice) SetPhase(Phase.Announce);
            else SetPhase(Phase.Questionnaire);
            return;
        }
        Trial t = trials[trialIdx];
        proto.Disarm();
        attempt++;
        track.Build(SteeringProtocol.Path(anchorShoulder, anchorFwd, armLength, heightBelowShoulder, t.push), pilot40, t.acquisition);
        if (pilot40 && t.withinSegment == 0 && attempt == 1) LogEvent("segment begin");
        SteeringTrack.SetColor(cursorRenderer, Color.white);
        cursor.rotation = Quaternion.LookRotation(anchorFwd, Vector3.up);
        trialState = TrialState.Home;
        track.Show(false);
        goRequested = false;
        stateTime = Time.unscaledTime;
        heldSince = double.NaN;
        ResetMetrics();
        LogEvent($"trial {trialIdx} begin width={t.width:F3} dir={(t.push ? "push" : "pull")} attempt={attempt} practice={t.practice}");
    }

    private float validTrackingTime;
    private void ResetMetrics()
    {
        devSum = devMax = timeOutside = nearDevSum = farDevSum = 0;
        validTrackingTime = 0;
        flexSum = timeInZone = dose = headTravel = maxHeadBack = maxForward = maxShoulderRise = runTime = 0;
        flexMax = float.NegativeInfinity; flexMin = float.PositiveInfinity;
        crossings = zoneEntries = maxTarget = 0;
        prevInZone = touching = behindEntry = false;
        travel = retreatTime = contactTime = 0;
        retreats = 0;
        near = far = default;
        firstOutput = goTime = double.NaN;
        firstOutputFromNear = float.NaN;
        shoulderTime = maxShoulderBack = 0;
        exitInside = false;
        fourValidTime = 0;
        gateIn = gateOut = default;
    }

    private void StepTrial(Vector3 head, Vector3 cursorPos, out float dev, out float progress)
    {
        dev = float.NaN; progress = float.NaN;
        if (trials.Count == 0 || trialIdx >= trials.Count) return;
        Trial t = trials[trialIdx];
        var axis = track.Axis;
        switch (trialState)
        {
            case TrialState.Home:
                homeMarker.gameObject.SetActive(true);
                track.Show(false);
                Vector3 rel = head - anchorHead;
                if ((goRequested || !manualStart) && new Vector2(rel.x, rel.z).magnitude <= homeRadius)
                {
                    goRequested = false;
                    trialState = TrialState.Ready;
                    heldSince = double.NaN;
                    LogEvent($"trial {trialIdx} released");
                }
                break;
            case TrialState.Ready:
                track.Show(true);
                bool staged = Vector3.Distance(cursorPos, track.StagingPoint) <= SteeringProtocol.MarkerRadius;
                if (!staged) heldSince = double.NaN;
                else if (double.IsNaN(heldSince)) heldSince = frameTime;
                Color marker = staged ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.53f, 0.13f);
                if (staged && frameTime - heldSince >= startHoldSeconds)
                {
                    goTime = frameTime;
                    trialState = TrialState.Go;
                    marker = new Color(0.2f, 0.9f, 0.3f);
                    LogEvent($"trial {trialIdx} go");
                }
                track.SetGuides(marker);
                break;
            case TrialState.Go:
            case TrialState.Running:
                if (frameTime <= previousTime) return;
                if (trialState == TrialState.Go)
                {
                    if (!axis.Crossing(previousCursor, cursorPos, 0, out float enter)) break;
                    if (axis.Radial(Vector3.Lerp(previousCursor, cursorPos, enter)) >= SteeringProtocol.Tolerance)
                    {
                        trialState = TrialState.Ready;
                        heldSince = double.NaN;
                        LogEvent($"trial {trialIdx} missed entry, return to staging marker");
                        break;
                    }
                    gateIn = GateOffset(Vector3.Lerp(previousCursor, cursorPos, enter));
                    entryTime = previousTime + (frameTime - previousTime) * enter;
                    trialState = TrialState.Running;
                    homeMarker.gameObject.SetActive(false);
                    track.HideStart();
                    LogEvent($"trial {trialIdx} attempt {attempt} entry_s={entryTime:F6}");
                    if (!preview && CurCondition != Condition.Baseline) proto.Arm();
                    if (!CheckOutput()) return;
                }

                // Clip both ends of the sampled interval, including a complete path in one frame.
                bool crossed = axis.Crossing(previousCursor, cursorPos, SteeringProtocol.Length, out float exit);
                var interval = new SteeringProtocol.Interval(previousTime, frameTime, entryTime, trialTimeoutSeconds, crossed, exit);
                endTime = interval.end;
                float dt = timedDelta = (float)(endTime - interval.start);
                Vector3 p = Vector3.Lerp(previousCursor, cursorPos, interval.last);
                Vector3 h = Vector3.Lerp(previousHead, head, interval.last);
                runTime = (float)(endTime - entryTime);
                dev = axis.Radial(p);
                progress = Mathf.Clamp01(axis.Depth(p) / SteeringProtocol.Length);
                timedPosition = p;
                Vector3 begin = Vector3.Lerp(previousCursor, cursorPos, interval.first);
                travel += Vector3.Distance(begin, p);
                bool retreat = axis.Depth(p) < -1e-6f;
                if (retreat && !behindEntry) retreats++;
                behindEntry = retreat;
                if (retreat) retreatTime += dt;
                // A retreat is distinct from contacting the wire. Count episodes, not frames.
                bool contact = !t.acquisition && !retreat && dev >= SteeringProtocol.Tolerance;
                if (contact && !touching) crossings++;
                touching = contact;
                if (contact) contactTime += dt;
                if (!t.acquisition && !retreat && dev > SteeringProtocol.Tolerance) timeOutside += dt;
                bool nowIn = !retreat && !contact;
                devSum += dev * dt;
                devMax = Mathf.Max(devMax, dev);
                float depth = SteeringProtocol.FromNear(axis.Depth(p), t.push);
                float nearDt = dt * SteeringProtocol.NearFraction(SteeringProtocol.FromNear(axis.Depth(begin), t.push), depth);
                float back = ShoulderBack();
                near.Add(nearDt, proto, back);
                far.Add(dt - nearDt, proto, back);
                nearDevSum += dev * nearDt;
                farDevSum += dev * (dt - nearDt);
                if (double.IsNaN(firstOutput) && proto.CommandAccepted && proto.CommandLevel > 0 &&
                    proto.CommandTime >= entryTime && proto.CommandTime <= endTime)
                {
                    firstOutput = proto.CommandTime;
                    float u = (float)((firstOutput - previousTime) / (frameTime - previousTime));
                    firstOutputFromNear = SteeringProtocol.FromNear(axis.Depth(Vector3.Lerp(previousCursor, cursorPos, u)), t.push);
                }
                if (proto.FourValid) fourValidTime += dt;
                if (proto.TrackingValid)
                {
                    validTrackingTime += dt;
                    flexSum += proto.Flexion * dt;
                    flexMax = Mathf.Max(flexMax, proto.Flexion);
                    flexMin = Mathf.Min(flexMin, proto.Flexion);
                }
                if (proto.InZone) { timeInZone += dt; if (!prevInZone) zoneEntries++; }
                prevInZone = proto.InZone;
                maxTarget = Mathf.Max(maxTarget, proto.TargetIntensity);
                dose += proto.OutputIntensity * dt;
                Vector3 step = h - Vector3.Lerp(previousHead, head, interval.first);
                step.y = 0;
                headTravel += step.magnitude;
                float fwd = Vector3.Dot(h - anchorHead, anchorFwd);
                maxHeadBack = Mathf.Max(maxHeadBack, -fwd);
                maxForward = Mathf.Max(maxForward, fwd);
                if (shoulderAnchorValid && proto.ShoulderValid)
                {
                    shoulderTime += dt;
                    Vector3 offset = proto.ShoulderPosition - anchorShoulder;
                    maxShoulderRise = Mathf.Max(maxShoulderRise, offset.y);
                    maxShoulderBack = Mathf.Max(maxShoulderBack, -Vector3.Dot(offset, anchorFwd));
                }
                SteeringTrack.SetColor(cursorRenderer, t.acquisition ? Color.white : nowIn ? new Color(0.3f, 1f, 0.4f) : new Color(1f, 0.3f, 0.3f));
                if (interval.completed || interval.timedOut)
                {
                    // The interpolated exit belongs to both tasks, even when contact is disabled.
                    gateOut = GateOffset(p);
                    exitInside = interval.completed && dev < SteeringProtocol.Tolerance;
                    proto.Disarm();
                    lastTimedOut = interval.timedOut;
                    lastMt = runTime;
                    WriteTrial(t, interval.completed);
                    if (pilot40)
                    {
                        pilotFinished = t.sequence;
                        if (t.withinSegment == (t.practice ? 1 : 7)) LogEvent("segment end");
                    }
                    trialState = TrialState.Feedback;
                    stateTime = Time.unscaledTime;
                    track.Show(false);
                }
                break;
            case TrialState.Feedback:
                if (Time.unscaledTime - stateTime >= 0.6f) { trialIdx++; attempt = 0; BeginTrial(); }
                break;
        }
        previousCursor = cursorPos;
        previousTime = frameTime;
        previousHead = head;
        if (trialState != TrialState.Running) SteeringTrack.SetColor(cursorRenderer, Color.white);
    }

    //--------------------------------------------------------------------------------------//
    // Participant panel (head-locked text only)
    //--------------------------------------------------------------------------------------//
    private void CreatePanel()
    {
        var canvasGo = new GameObject("Participant instructions", typeof(RectTransform), typeof(Canvas));
        canvasGo.transform.SetParent(rig.centerEyeAnchor, false);
        panelCanvas = canvasGo.GetComponent<Canvas>();
        panelCanvas.renderMode = RenderMode.WorldSpace;
        panelCanvas.sortingOrder = 90;
        var rt = (RectTransform)canvasGo.transform;
        rt.sizeDelta = new Vector2(1000, 520);
        rt.localPosition = new Vector3(0f, 0.12f, 1.4f);
        rt.localScale = Vector3.one * 0.0011f;
        var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
        bg.transform.SetParent(canvasGo.transform, false);
        Fill((RectTransform)bg.transform, 0);
        panelBackground = bg.GetComponent<Image>();
        panelBackground.color = new Color(0f, 0f, 0f, 0.55f);
        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(canvasGo.transform, false);
        Fill((RectTransform)textGo.transform, 24);
        panelText = textGo.GetComponent<Text>();
        panelText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        panelText.supportRichText = true;
        panelText.fontSize = 30;
        panelText.color = Color.white;
        panelText.alignment = TextAnchor.MiddleCenter;
        panelText.horizontalOverflow = HorizontalWrapMode.Wrap;
        panelText.verticalOverflow = VerticalWrapMode.Overflow;
    }

    private static void Fill(RectTransform r, float pad)
    {
        r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(pad, pad); r.offsetMax = new Vector2(-pad, -pad);
    }

    private string StanceText(Stance s) => s == Stance.Wall
        ? "Sit with your back against the backrest for this part (keep your right arm clear)."
        : "In this part you can stand and move your body however you like.";

    private string TrialHint(Vector3 head)
    {
        if (trials.Count == 0 || trialIdx >= trials.Count) return "";
        string count = (CurrentPhase == Phase.Practice ? "Practice " : "") + $"{trialIdx + 1} / {trials.Count}";
        if (pilot40)
        {
            var t = trials[trialIdx];
            count = $"<size=36>{StanceBadge(stanceIdx == 1)}</size>   {t.Label}   {count}    ({t.sequence}/40)";
            if (trialState != TrialState.Feedback && !PilotInputReady) return count + "\nKeep your right controller in view.";
            if (trialState == TrialState.Ready)
                return $"{count}   {(t.push ? "Push" : "Pull")}\n{StagingHint()}\n" +
                    (t.acquisition ? "Choose your path through the blue target." : "Follow the wire. Keep going if it turns red.");
            if (trialState == TrialState.Feedback) return count + "\n" + (lastTimedOut ? "Time up" : exitInside ? "Target hit" : "Missed target");
        }
        switch (trialState)
        {
            case TrialState.Home:
            {
                if (manualStart && !goRequested) return $"{count}\nGet ready.\nThe experimenter will start this path.";
                Vector3 rel = head - anchorHead;
                float ahead = Vector3.Dot(rel, anchorFwd), side = Vector3.Dot(rel, anchorRight);
                var move = new List<string>();
                if (Mathf.Abs(ahead) > 0.04f) move.Add($"{Mathf.Abs(ahead) * 100f:F0} cm {(ahead > 0 ? "back" : "forward")}");
                if (Mathf.Abs(side) > 0.04f) move.Add($"{Mathf.Abs(side) * 100f:F0} cm {(side > 0 ? "left" : "right")}");
                return count + (pilot40 ? "\nReturn to the green marker. Keep your posture.\n" : "\nReturn to the green circle on the floor.\n") +
                    (move.Count > 0 ? "Move " + string.Join(", ", move) : "");
            }
            case TrialState.Ready:
                return $"{count}   {(trials[trialIdx].push ? "Push away" : "Pull toward you")}\nAlign the white ring with the start guide. Hold until green.";
            case TrialState.Go: return trials[trialIdx].push ? "Go! Push past the blue guide." : "Go! Pull past the blue guide.";
            default: return "";
        }
    }

    private string CalibrationText()
    {
        if (preview) return "Calibration.\nPlease follow the experimenter's instructions.";
        string Mark(bool done) => done ? "done" : "--";
        string body = $"1 Arm straight: {Mark(proto.ZeroSet)}\n2 Bend fully: {Mark(proto.RomSet)}\n3 Arm forward: {Mark(armLength > 0.2f)}";
        string kit = !proto.manager.IsConnected ? "Stimulator NOT connected"
                   : proto.Calibrating ? $"STIMULATION ON   level {proto.CalibrationIntensity}" : "Stimulator connected, no current";
        return $"Calibration      elbow {proto.Flexion:F0} deg\n\n{body}\n\n{kit}\n" +
               $"T {proto.tactileLow} / {proto.cueIntensity}    D {proto.minIntensity} / {proto.maxIntensity}";
    }

    private void UpdatePanel(Vector3 head)
    {
        string text;
#if TA_RING_KIT_SETUP
        text=KitSetupText();
#else
        if (paused && link!=null && !link.Connected) text = "Paused.\n"+PairingText();
        else if (paused && pilot40) text = "Paused. Check tracking and position.\nPress Resume (R) on the Mac.";
        else if (paused) text = "Paused.\nThe experimenter will check in with you.";
        else if (!pilot40 || !PilotPanel(out text)) switch (CurrentPhase)
        {
            case Phase.Idle: text = link!=null || linkError!=null ? PairingText() : "Welcome. Please wait for the experimenter."; break;
            case Phase.Calibration: text = CalibrationText(); break;
            case Phase.StanceIntro: text = StanceText(CurStance) + "\n\n" + taskInstruction +
                "\n\nFor each path:\n1  Stand on the green circle on the floor.\n2  Align the white ring with the start guide until green.\n3  Push or pull past the blue guide. Keep going if the ring turns red." +
                "\n\nFirst, four practice paths."; break;
            case Phase.Announce:
                text = (preview || CurCondition == Condition.Baseline
                        ? "There will be no stimulation in this part."
                        : "In this part you may feel stimulation at your elbow.") + "\n\n" + StanceText(CurStance);
                break;
            case Phase.WarmUp: text = $"Slowly straighten and fully bend your arm {warmUpReps} times,\nthen wait."; break;
            case Phase.DriftCheck: text = "Hold your elbow at about 90 degrees and keep still.\nTell the experimenter how strong it feels, from 0 to 10."; break;
            case Phase.Practice:
            case Phase.Task:
                text = TrialHint(head);
                break;
            case Phase.PreFatigue:
            case Phase.Questionnaire: text = ""; break;
            case Phase.Rest: text = $"Rest your arm.\nThe next part starts in {Mathf.CeilToInt(Mathf.Max(0, restUntil - Time.unscaledTime))} s."; break;
            case Phase.StanceBreak: text = "Break.\nThe experimenter will help you take off the headset."; break;
            case Phase.Done: text = "Thank you. The VR part is finished."; break;
            default: text = ""; break;
        }
        #endif
        panelText.text = text;
        bool hint = CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task;
        var panelRt = (RectTransform)panelCanvas.transform;
        bool gate = pilot40 && !paused && StancePrompt;
        panelBackground.color = gate ? new Color(.025f,.07f,.13f,.97f) : new Color(0f,0f,0f,.55f);
        panelRt.sizeDelta = gate ? new Vector2(1150, 600) :
            hint ? new Vector2(900, 190) : new Vector2(1000, CurrentPhase == Phase.Questionnaire ? 700 : 520);
        panelRt.localPosition = new Vector3(0f, gate ? 0f : hint ? .30f : .12f, 1.4f);
        panelText.fontSize = CurrentPhase == Phase.Questionnaire ? 20 : 30;
        panelText.alignment = CurrentPhase == Phase.Questionnaire ? TextAnchor.UpperLeft : TextAnchor.MiddleCenter;
        panelCanvas.enabled = text.Length > 0;
    }

    //--------------------------------------------------------------------------------------//
    // Experimenter panel (PC game view over Quest Link)
    //--------------------------------------------------------------------------------------//
#if UNITY_EDITOR || UNITY_STANDALONE
    private GUIStyle box, btn;
    private void OnGUI()
    {
        if (proto == null || proto.manager == null) return;
        if (box == null)
        {
            box = new GUIStyle(GUI.skin.box) { fontSize = 16, alignment = TextAnchor.UpperLeft, wordWrap = false };
            box.normal.textColor = Color.white;
            btn = new GUIStyle(GUI.skin.button) { fontSize = 15 };
        }
        string block = CurrentPhase >= Phase.StanceIntro && CurrentPhase <= Phase.StanceBreak
            ? $"stance {stanceIdx + 1}/2 {CurStance}   condition {condIdx + 1}/{order.Length} {CurCondition}   block {blockNumber}" : "";
        string trial = CurrentPhase == Phase.Task || CurrentPhase == Phase.Practice
            ? $"trial {Mathf.Min(trialIdx + 1, trials.Count)}/{trials.Count} {trialState}" : "";
        Color old = GUI.backgroundColor;
        GUI.backgroundColor = paused ? new Color(0.8f, 0.2f, 0.2f) : proto.Armed && proto.InZone && !proto.SuppressOutput ? Color.red : Color.gray;
        GUI.Box(new Rect(10, 10, 760, 230),
            $"{ParticipantId}   {(preview ? "DRY RUN" : "LIVE")} {WilliamsRow + 1} ({string.Join(" > ", order)})   stances {string.Join(" > ", stanceOrder)}\n" +
            $"PHASE: {CurrentPhase}{(paused ? "   *** PAUSED (STOP) ***" : "")}\n{block}\n{trial}\n" +
            $"Kit: {proto.ModeName}   tracking {(proto.TrackingValid ? "ok" : "LOST")}   angle {proto.Flexion:F1}   zone {proto.onsetAngle:F0}->{proto.plateauAngle:F0} {proto.stimMode}\n" +
            $"target {proto.TargetIntensity}  out {proto.OutputIntensity}   T {proto.tactileLow}-{proto.cueIntensity}  D {proto.minIntensity}-{proto.maxIntensity}  cap {proto.hardCap}\n" +
            $"zero {proto.zeroOffsetDeg:F1}  ROM {proto.romMaxDeg:F0}  L {armLength:F3} m   fidelity: {proto.FidelityRequestResult}\n" +
            $"{proto.Status}\n{panelMessage}", box);
        GUI.backgroundColor = old;

        float x = 10, y = 248, w = 104, h = 32;
        if (Button(ref x, y, w, h, paused ? "Resume" : "Continue")) { if (paused) Resume(); else Continue(); }
        if (Button(ref x, y, w, h, "STOP")) proto.RequestStop();
        if (!preview && !paused && Button(ref x, y, w, h, "Reconnect kit")) proto.RequestReconnect();
        if (CurrentPhase == Phase.Calibration)
        {
            x = 10; y += h + 6;
            if (Button(ref x, y, w, h, "Set 0 deg")) SetZero();
            if (Button(ref x, y, w, h, "Set ROM max")) SetRom();
            if (Button(ref x, y, w, h, "Set L (arm fwd)")) SetArmLength(cursor.position);
            if (preview)
            {
                GUI.Label(new Rect(10, y + 40, 760, 50), pilot40 ? "Pilot 40: hold straight forward, press A." : "DRY RUN: no stimulation. Continue uses L = 0.65 m if unset.", box);
                return;
            }
            if (paused) return;
            if (Button(ref x, y, w, h, proto.Calibrating ? "End currents" : "Calibrate currents")) proto.RequestCalibrationToggle();
            x = 10; y += h + 6;
            GUI.enabled = proto.Calibrating;
            if (Button(ref x, y, w, h, "+" + proto.calibrationStep)) proto.RequestStep(1);
            if (Button(ref x, y, w, h, "-" + proto.calibrationStep)) proto.RequestStep(-1);
            if (Button(ref x, y, w, h, "T low")) proto.RequestSetLevel(3);
            if (Button(ref x, y, w, h, "T high")) proto.RequestSetLevel(0);
            if (Button(ref x, y, w, h, "D low")) proto.RequestSetLevel(1);
            if (Button(ref x, y, w, h, "D high")) proto.RequestSetLevel(2);
            if (Button(ref x, y, w, h, "Drop to 0")) proto.RequestDrop();
            GUI.enabled = true;
            x = 10; y += h + 6;
            GUI.Label(new Rect(x, y, 760, 60),
                "Order: arm straight -> Set 0 deg; bend fully -> Set ROM max; arm straight forward -> Set L;\n" +
                "Use approved calibration: T low < T high < D low < D high. End currents before continuing.", box);
        }
        if (CurrentPhase == Phase.DriftCheck)
        {
            x = 10; y += h + 6;
            if (Button(ref x, y, w, h, "Reference pulse")) ReferencePulse();
            x = 10; y += h + 6;
            GUI.Label(new Rect(x, y, 80, h), "NRS:", box);
            x += 84;
            for (int i = 0; i <= 10; i++) if (Button(ref x, y, 40, h, i.ToString())) LogDriftRating(i);
        }
        if (!pilot40 && CurrentPhase == Phase.Rest)
        {
            x = 10; y += h + 6;
            if (Button(ref x, y, w, h, "Skip rest")) AdvanceAfterRest();
        }
    }

    private bool Button(ref float x, float y, float w, float h, string label)
    {
        bool hit = GUI.Button(new Rect(x, y, w, h), label, btn);
        x += w + 4;
        return hit;
    }
#endif

    //--------------------------------------------------------------------------------------//
    // Logs: frames (every frame), trials (one row per path), questionnaire, events
    //--------------------------------------------------------------------------------------//
    private float ShoulderBack() => shoulderAnchorValid && proto.ShoulderValid
        ? -Vector3.Dot(proto.ShoulderPosition - anchorShoulder, anchorFwd) : float.NaN;

    private void OpenLogs()
    {
        try
        {
            string folder = Application.isEditor
                ? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "ElbowLogs"))
                : Path.Combine(Application.persistentDataPath, "ElbowLogs");
            Directory.CreateDirectory(folder);
            string stem = Path.Combine(folder, $"study_{(preview ? "DRY_" : "")}{QuestProElbowPrototype.SafeId(ParticipantId)}_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
            sessionId = Path.GetFileName(stem);
            framesLog = Open(stem + "_frames.csv",
                "t_unity_s,phase,stance,condition,block,trial,trial_state,practice,attempt,width_m,direction," +
                "head_x,head_y,head_z,head_fwd_m,head_side_m,cursor_x,cursor_y,cursor_z,shoulder_x,shoulder_y,shoulder_z,shoulder_valid," +
                "flexion_deg,tracking_valid,armed,in_zone,target_intensity,output_intensity,deviation_m,progress,paused,timed_dt_s,shoulder_back_m," +
                "body_sample_time_s,body_sample_new,flexion_raw_deg,elbow_x,elbow_y,elbow_z,wrist_x,wrist_y,wrist_z," +
                "ring_local_x_m,ring_local_y_m,from_near_m,command_sent_s,command_level,command_accepted,contact,behind_entry" +
                (pilot40 ? PilotKeys + ",task" + PilotTrialKeys + PilotInputHeader : ""));
            trialsLog = Open(stem + "_trials.csv",
                "participant,williams_row,stance,stance_order,condition,condition_order,block,trial,practice,attempt,width_m,direction," +
                "completed,mt_s,mean_dev_m,max_dev_m,crossings,time_outside_s,near_mean_dev_m,far_mean_dev_m," +
                "mean_flexion_deg,max_flexion_deg,min_flexion_deg,time_in_zone_s,zone_entries,max_target_intensity,dose_intensity_s," +
                "max_head_back_m,max_head_forward_m,head_travel_m,max_shoulder_rise_m,arm_length_m,rom_max_deg,tactile_low,tactile_high,discomfort_low,discomfort_high,dry_run," +
                "path_length_m,task,wire_diameter_m,ring_inner_diameter_m,entry_s,end_s,exit_inside,outside_fraction," +
                "tracking_valid_s,shoulder_valid_s,max_shoulder_back_m,go_s,entry_delay_s,travel_m,mean_speed_m_s," +
                "contact_time_s,retreats,retreat_time_s,clean_completion,near_time_s,far_time_s," +
                "near_flexion_deg,far_flexion_deg,near_shoulder_back_m,far_shoulder_back_m," +
                "near_tracking_s,far_tracking_s,near_shoulder_s,far_shoulder_s,first_output_s,first_output_from_near_m" +
                (pilot40 ? PilotKeys + PilotTrialKeys + PilotScoreHeader : ""));
            questLog = Open(stem + "_questionnaire.csv",
                "participant,stance,condition,block," + string.Join(",", Array.ConvertAll(questionnaire.items, i => i.key)) + ",duration_s" +
                (pilot40 ? PilotKeys + ",task,start_s,submit_s" : ""));
            eventsLog = Open(stem + "_events.csv", "t_unity_s,event" +
                (pilot40 ? PilotKeys + ",task" + PilotTrialKeys + ",attempt,phase,stance,condition" : ""));
            if (pilot40) LogEvent($"build={Application.version} profile={SteeringProtocol.Pilot} output_locked={proto.OutputLocked} reference_deg={sharedOnset:F0}/{sharedPlateau:F0} hysteresis_deg={proto.hysteresisDeg.ToString(Inv)} arm={stimulatedArm} units=m,s world=Unity_Y_up hand={proto.HandSource} cursor_offset={V(cursorOffset)}");
            LogEvent($"protocol={ProtocolName} wire_m={SteeringProtocol.WireDiameter} ring_inner_m={SteeringProtocol.RingInnerDiameter} width_m={SteeringProtocol.Width} dry={preview}");
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                var display = OVRManager.display;
                var rates = display?.displayFrequenciesAvailable;
                bool supported = rates != null && Array.Exists(rates, hz => Mathf.Abs(hz - 90f) < .1f);
                if (supported) display.displayFrequency = 90f;
                LogEvent($"display requested_90hz={supported} reported_hz={display?.displayFrequency} fidelity_request={proto.FidelityRequestResult}");
            }
            catch (Exception ex) { LogEvent("Display request unavailable " + ex.Message); }
#endif
            FlushAll();
            if (link!=null) link.LogStem=stem;
        }
        catch (Exception e) { CloseLogs(); Debug.LogError("[Study] Could not open logs: " + e.Message, this); }
    }

    private static StreamWriter Open(string path, string header)
    {
        var w = new StreamWriter(path, false, new UTF8Encoding(false));
        w.WriteLine(header);
        return w;
    }

    private void WriteFrame(Vector3 head, Vector3 cursorPos, float dev, float progress)
    {
        if (framesLog == null || CurrentPhase == Phase.Idle || CurrentPhase == Phase.Done) return;
        bool inTrial = CurrentPhase == Phase.Task || CurrentPhase == Phase.Practice;
        Trial t = inTrial && trialIdx < trials.Count ? trials[trialIdx] : default;
        Vector3 rel = head - anchorHead;
        Vector3 missing = new Vector3(float.NaN, float.NaN, float.NaN);
        Vector3 sh = proto.ShoulderValid ? proto.ShoulderPosition : missing;
        Vector3 elbow = pilot40 ? (proto.ElbowPoint ?? missing) : proto.TrackingValid ? proto.ElbowPosition : missing;
        Vector3 wrist = pilot40 ? (proto.WristPoint ?? missing) : proto.TrackingValid ? proto.WristPosition : missing;
        bool timed = inTrial && timedDelta > 0;
        // Use a common right/up basis for push and pull. Raw cursor XYZ remains uncut.
        Vector3 relative = timed ? timedPosition - track.Axis.origin : missing;
        bool sent = !double.IsNaN(proto.CommandTime);
        framesLog.Write(string.Format(Inv,
            "{0:F6},{1},{2},{3},{4},{5},{6},{7},{8},{9:F3},{10},{11:F4},{12:F4},{13:F4},{14:F4},{15:F4},{16:G9},{17:G9},{18:G9},{19:G9},{20:G9},{21:G9},{22},{23:F2},{24},{25},{26},{27},{28},{29:F4},{30:F4},{31},{32:F7},{33:F4}," +
            "{34:F9},{35},{36:F3},{37:G9},{38:G9},{39:G9},{40:G9},{41:G9},{42:G9}," +
            "{43:F6},{44:F6},{45:F6},{46:F6},{47},{48},{49},{50}",
            frameTime, CurrentPhase, StanceName(), ConditionName(), blockNumber,
            inTrial ? trialIdx : -1, inTrial ? trialState.ToString() : "", t.practice ? 1 : 0, inTrial ? attempt : 0, inTrial ? t.width : 0,
            inTrial ? (t.push ? "push" : "pull") : "",
            head.x, head.y, head.z, Vector3.Dot(rel, anchorFwd), Vector3.Dot(rel, anchorRight),
            cursorPos.x, cursorPos.y, cursorPos.z, sh.x, sh.y, sh.z, proto.ShoulderValid ? 1 : 0,
            proto.TrackingValid ? proto.Flexion : float.NaN, proto.TrackingValid ? 1 : 0, proto.Armed ? 1 : 0, proto.InZone ? 1 : 0,
            proto.TargetIntensity, proto.OutputIntensity, dev, progress, paused ? 1 : 0, timedDelta,
            inTrial ? ShoulderBack() : float.NaN,
            proto.BodySampleTime, proto.BodySampleNew ? 1 : 0, proto.TrackingValid ? proto.FlexionRaw : float.NaN,
            elbow.x, elbow.y, elbow.z, wrist.x, wrist.y, wrist.z,
            Vector3.Dot(relative, anchorRight), relative.y,
            timed ? SteeringProtocol.FromNear(track.Axis.Depth(timedPosition), t.push) : float.NaN,
            proto.CommandTime, sent ? proto.CommandLevel.ToString(Inv) : "", sent ? (proto.CommandAccepted ? "1" : "0") : "",
            timed && !t.acquisition ? (touching ? "1" : "0") : "", timed ? (behindEntry ? "1" : "0") : ""));
        if (pilot40) WritePilotInput();
        framesLog.WriteLine();
        if (Time.unscaledTime >= nextFlush) { FlushAll(); nextFlush = Time.unscaledTime + 1f; }
    }

    private void WriteTrial(Trial t, bool completed)
    {
        if (trialsLog == null) return;
        float nearDev = near.time > 0 ? nearDevSum / near.time : float.NaN;
        float farDev = far.time > 0 ? farDevSum / far.time : float.NaN;
        float dur = Mathf.Max(runTime, 1e-6f);
        trialsLog.Write(string.Format(Inv,
            "{0},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10:F3},{11},{12},{13:F6},{14:F4},{15:F4},{16},{17:F3},{18:F4},{19:F4}," +
            "{20:F2},{21:F2},{22:F2},{23:F3},{24},{25},{26:F1},{27:F4},{28:F4},{29:F4},{30:F4},{31:F3},{32:F1},{33},{34},{35},{36},{37},{38:F4},{39}," +
            "{40:F3},{41:F3},{42:F6},{43:F6},{44},{45:F5},{46:F5},{47:F5},{48:F4}," +
            "{49:F6},{50:F6},{51:F5},{52:F5},{53:F6},{54},{55:F6},{56},{57:F6},{58:F6}," +
            "{59:F3},{60:F3},{61:F5},{62:F5},{63:F6},{64:F6},{65:F6},{66:F6},{67:F6},{68:F6}",
            ParticipantId, pilot40 ? "" : (WilliamsRow + 1).ToString(Inv), StanceName(), stanceIdx + 1, ConditionName(), condIdx + 1, blockNumber, trialIdx,
            t.practice ? 1 : 0, attempt, t.width, t.push ? "push" : "pull", completed ? 1 : 0, runTime,
            devSum / dur, devMax, RingValue(t, crossings), RingValue(t, timeOutside), nearDev, farDev,
            validTrackingTime > 0 ? flexSum / validTrackingTime : float.NaN, float.IsInfinity(flexMax) ? float.NaN : flexMax, float.IsInfinity(flexMin) ? float.NaN : flexMin,
            timeInZone, zoneEntries, maxTarget, dose,
            maxHeadBack, maxForward, headTravel, shoulderTime > 0 ? maxShoulderRise : float.NaN, armLength, proto.romMaxDeg,
            proto.tactileLow, proto.cueIntensity, proto.minIntensity, proto.maxIntensity, preview ? 1 : 0,
            track.Length, pilot40 ? t.Label : SteeringProtocol.Task, RingValue(t, SteeringProtocol.WireDiameter), SteeringProtocol.RingInnerDiameter,
            entryTime, endTime, completed ? (exitInside ? "1" : "0") : "", RingValue(t, timeOutside / dur),
            validTrackingTime, shoulderTime, shoulderTime > 0 ? maxShoulderBack : float.NaN,
            goTime, entryTime - goTime, travel, travel / dur, RingValue(t, contactTime), retreats, retreatTime,
            RingValue(t, completed && crossings == 0 && retreats == 0 ? 1 : 0), near.time, far.time,
            near.Flexion, far.Flexion, near.Back, far.Back, near.flexTime, far.flexTime,
            near.shoulderTime, far.shoulderTime, firstOutput, firstOutputFromNear));
        if (pilot40) WritePilotScore(t, completed);
        trialsLog.WriteLine();
        LogEvent($"trial {trialIdx} end completed={completed} mt={runTime:F6}");
    }

    private void WriteQuestionnaire()
    {
        if (questLog == null) return;
        var ratings = new string[questionnaire.items.Length];
        for (int i = 0; i < questionnaire.Values.Length; i++) ratings[i] = questionnaire.Values[i].ToString(Inv);
        questLog.Write(string.Format(Inv, "{0},{1},{2},{3},{4},{5:F1}",
            ParticipantId, StanceName(), ConditionName(), blockNumber, string.Join(",", ratings),
            Time.unscaledTime - questionnaire.StartedAt));
        if (pilot40)
        {
            WriteKeys(questLog, true, false);
            questLog.Write(string.Format(Inv, ",{0:F6},{1:F6}", surveyStart, frameTime));
        }
        questLog.WriteLine();
        LogEvent("questionnaire " + string.Join(";", questionnaire.Values));
    }

    private void LogEvent(string e)
    {
        if (proto != null) proto.LogNote("[study] " + e);
        if (eventsLog == null) return;
        eventsLog.Write(string.Format(Inv, "{0:F6},\"{1}\"", Time.realtimeSinceStartupAsDouble, e.Replace("\"", "'")));
        if (pilot40)
        {
            WriteKeys(eventsLog, true, true);
            eventsLog.Write($",{(HasPath ? attempt.ToString(Inv) : "")},{CurrentPhase},{StanceName()},{ConditionName()}");
        }
        eventsLog.WriteLine();
    }

    private string StanceName() => pilot40 && StancePrompt ? PromptStance.ToString() :
        CurrentPhase >= Phase.StanceIntro && CurrentPhase <= Phase.StanceBreak ? CurStance.ToString() : "";
    private string ConditionName() => pilot40 ? (CurrentPhase == Phase.Practice ? "NONE" :
        CurrentPhase >= Phase.Announce && CurrentPhase <= Phase.Rest ? "B" : "") : CurrentPhase >= Phase.Announce && CurrentPhase <= Phase.Rest ? CurCondition.ToString() : "";
    private static string V(Vector3 v) => string.Format(Inv, "({0:G9};{1:G9};{2:G9})", v.x, v.y, v.z);

    private void FlushAll()
    {
        foreach (var w in new[] { framesLog, trialsLog, questLog, eventsLog }) w?.Flush();
    }

    private void CloseLogs()
    {
        foreach (var w in new[] { framesLog, trialsLog, questLog, eventsLog })
            try { w?.Flush(); w?.Dispose(); } catch (Exception) { }
        framesLog = trialsLog = questLog = eventsLog = null;
    }

    //--------------------------------------------------------------------------------------//
    // Helpers
    //--------------------------------------------------------------------------------------//
    private Transform MakePrimitive(PrimitiveType type, string name, Vector3 scale, Color color, out Renderer r)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        Destroy(go.GetComponent<Collider>());
        go.transform.localScale = scale;
        r = go.GetComponent<Renderer>();
        r.sharedMaterial = MakeMaterial(color, false);
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        return go.transform;
    }

    /// <summary>URP Unlit material. Transparent variants made at runtime may be stripped from a build:
    /// assign the setup menu's marker material instead.</summary>
    public static Material MakeMaterial(Color c, bool transparent)
    {
        var shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Unlit/Color");
        var m = new Material(shader);
        if (transparent) MakeTransparent(m);
        m.SetColor(m.HasProperty("_BaseColor") ? "_BaseColor" : "_Color", c);
        return m;
    }

    public static void MakeTransparent(Material m)
    {
        if (m.HasProperty("_Surface")) m.SetFloat("_Surface", 1f);
        if (m.HasProperty("_Blend")) m.SetFloat("_Blend", 0f);
        if (m.HasProperty("_Cull")) m.SetFloat("_Cull", 0f); // both sides, markers are visible from either end
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        m.SetInt("_ZWrite", 0);
        m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
    }
}
