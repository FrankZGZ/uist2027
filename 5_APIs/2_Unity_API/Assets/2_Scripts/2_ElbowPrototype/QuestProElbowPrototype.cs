using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using Debug = UnityEngine.Debug;
using XRDevice = UnityEngine.XR.InputDevice;

/// <summary>
/// Meta body tracking (Quest 3 Inside-Out Body Tracking) -> elbow flexion -> eTactileKit output.
/// The class keeps its old name so scenes made by the earlier Quest Pro prototype still load.
///
/// Mapping (study v3): flexion is measured from the participant's own straight arm (0 deg).
///   below onsetAngle            -> no output
///   onsetAngle .. plateauAngle  -> Graded: minIntensity rising linearly to maxIntensity
///                                  Cue:    tactileLow -> cueIntensity in study mode
///   above plateauAngle          -> Graded: maxIntensity (plateau, never higher)
/// Output stays on, re-sent at sendRate, as long as the elbow is inside the zone; it switches off
/// when flexion falls below onsetAngle - hysteresisDeg.
/// </summary>
[DefaultExecutionOrder(100)]
public class QuestProElbowPrototype : MonoBehaviour
{
    public OVRCameraRig rig;
    public OVRBody body;
    public ETactileKitManager manager;
    public enum TrackedArm { Left, Right }
    public enum StimMode { Off, Cue, Graded }

    [Header("Which arm the electrode is on")]
    [Tooltip("Arm whose elbow angle drives the stimulation. Y on the left controller also toggles it (not in study mode).")]
    public TrackedArm arm = TrackedArm.Right;
    public bool leftArm { get => arm == TrackedArm.Left; set => arm = value ? TrackedArm.Left : TrackedArm.Right; }
    [Tooltip("On: drive every electrode the kit was set up with. Off: drive only Electrode Ids.")]
    public bool allElectrodes = true;
    public int[] electrodeIds = { 0 };

    [Header("Body tracking")]
    [Tooltip("Ask the runtime for high-fidelity body tracking (Inside-Out Body Tracking, Quest 3 only) at start. " +
             "IOBT may fall back to low fidelity (no elbow tracking) if the system is busy, so check the log line.")]
    public bool requestHighFidelity = true;

    [Header("Stimulation zone (flexion deg; 0 = this participant's straight arm)")]
    public StimMode stimMode = StimMode.Graded;
    [Range(0, 150)] public float onsetAngle = 55;
    [Range(1, 170)] public float plateauAngle = 75;
    [Tooltip("Output switches off only below Onset - this, so it does not flicker at the boundary.")]
    [Range(0, 10)] public float hysteresisDeg = 2.5f;
    [Range(1, 90)] public float sendRate = 50;

    [Header("Angle smoothing (reduces body-tracking jitter)")]
    public bool enableFilter = true;
    [Tooltip("Median over this many samples removes single-frame glitches. 1 = off, 3 adds ~1 sample delay.")]
    [Range(1, 7)] public int spikeMedianWindow = 3;
    [Tooltip("One Euro min cutoff (Hz). Lower = steadier when still, more lag.")]
    [Range(0.05f, 10f)] public float minCutoffHz = 1.0f;
    [Tooltip("One Euro speed coefficient (per deg/s). Higher = less lag during fast bends, more jitter.")]
    [Range(0f, 1f)] public float beta = 0.05f;
    [Range(0.1f, 10f)] public float derivativeCutoffHz = 1.0f;
    public Material lineMaterial;

    [Header("Body visuals")]
    public bool showAvatar = true;
    public bool showSkeletonLines = false;

    [Header("Per-participant elbow calibration")]
    [Tooltip("Raw tracked angle when the participant's arm is straight; subtracted so their straight arm reads 0 deg.")]
    public float zeroOffsetDeg = 0;
    [Tooltip("Largest flexion the participant reached (after zeroing). Logged; must exceed 110 deg.")]
    public float romMaxDeg = 0;

    [Header("Per-participant current levels (raw DAC 0-4095, calibrated this session)")]
    public string participantId = "P00";
    public bool OutputLocked { get; internal set; }
    [Range(0, 4095)] public int tactileLow;
    [Tooltip("Upper non-painful tactile endpoint.")]
    [Range(0, 4095)] public int cueIntensity = 0;
    [Tooltip("Lower endpoint of the discomfort condition.")]
    [Range(0, 4095)] public int minIntensity = 0;
    [Tooltip("Upper endpoint of the discomfort condition.")]
    [Range(0, 4095)] public int maxIntensity = 0;
    [Tooltip("Absolute ceiling in DAC units, applied after everything else.")]
    [Range(0, 4095)] public int hardCap = 450;

    [Header("Live current calibration (staircase by hand)")]
    [Range(1, 50)] public int calibrationStep = 5;
    [Range(0, 4095)] public int calibrationMax = 450;
    [Tooltip("On: 0.5 s on / 0.5 s off. Off: continuous.")]
    public bool calibrationBlink = true;
    [Range(0.1f, 2f)] public float blinkInterval = 0.5f;

    [Header("Study mode")]
    [Tooltip("On: no head-locked HUD, no state bar, no controller buzzes, no arm switching, so nothing tells " +
             "the participant when or why stimulation happens. Set by ElbowStudySession.")]
    public bool studyMode = false;

    [Header("Logging (one CSV row per frame)")]
    public bool enableLog = true;

    public bool Calibrating { get; private set; }
    public int CalibrationIntensity { get; private set; }
    public bool Armed { get; private set; }
    public bool TrackingValid { get; private set; }
    public float Flexion { get; private set; }       // filtered, zeroed angle that drives output
    public float FlexionRaw { get; private set; }    // unfiltered geometric angle from the latest body sample
    public float FlexionUnzeroed { get; private set; } // filtered geometric angle before zeroing
    public bool InZone { get; private set; }         // elbow inside the stimulation zone (with hysteresis)
    public int TargetIntensity { get; private set; } // what the mapping asks for
    public int OutputIntensity { get; private set; } // what was actually commanded (0 = off)
    /// <summary>When inhibited, the zone and target are computed and logged, but nothing is sent.</summary>
    public bool SuppressOutput { get; set; }
    public bool ReferencePulseActive => refPulseUntil > 0;
    public bool ShoulderValid { get; private set; }
    public Vector3 ShoulderPosition { get; private set; } // world position of the stimulated arm's shoulder
    public Vector3 ElbowPosition { get; private set; }
    public Vector3 WristPosition { get; private set; }
    public double BodySampleTime { get; private set; } = double.NaN;
    public bool BodySampleNew { get; private set; }
    // Task send attempts only. Kept through a same-frame Disarm so the last command remains auditable.
    public double CommandTime { get; private set; } = double.NaN;
    public int CommandLevel { get; private set; }
    public bool CommandAccepted { get; private set; }
    public string Status { get; private set; } = "Waiting for body tracking";
    public string LogPath { get; private set; }
    public string FidelityRequestResult { get; private set; } = "not requested";
    /// <summary>Raised when B (right controller), Esc or the STOP button is pressed.</summary>
    public event Action StopPressed;

    private static readonly OVRPlugin.BoneId[] joints = {
        OVRPlugin.BoneId.Body_LeftArmUpper, OVRPlugin.BoneId.Body_LeftArmLower,
        OVRPlugin.BoneId.Body_LeftHandWrist, OVRPlugin.BoneId.Body_RightArmUpper,
        OVRPlugin.BoneId.Body_RightArmLower, OVRPlugin.BoneId.Body_RightHandWrist,
        OVRPlugin.BoneId.Body_Hips, OVRPlugin.BoneId.Body_SpineUpper,
        OVRPlugin.BoneId.Body_Head,
        OVRPlugin.BoneId.Body_LeftHandThumbMetacarpal, OVRPlugin.BoneId.Body_RightHandThumbMetacarpal,
        OVRPlugin.BoneId.Body_LeftHandPalm, OVRPlugin.BoneId.Body_RightHandPalm
    };
    private readonly Vector3[] points = new Vector3[joints.Length];
    private readonly bool[] valid = new bool[joints.Length];
    private int Thumb => leftArm ? 9 : 10;
    // FullBody and Body are aliases in OVRPlugin. Keep the CSV name stable across runtimes.
    public string HandSource => leftArm ? nameof(OVRPlugin.BoneId.Body_LeftHandThumbMetacarpal)
                                        : nameof(OVRPlugin.BoneId.Body_RightHandThumbMetacarpal);
    public bool HandValid => valid[Thumb];
    public bool FourValid => TrackingValid && HandValid;
    public int BodySampleSeq { get; private set; }
    // Optional samples are independent of the three-joint tracking and filter interlocks.
    public Vector3? HandPoint => Point(Thumb);
    public Vector3? PalmPoint => Point(Thumb + 2);
    public Vector3? OppositeShoulder => Point(leftArm ? 3 : 0);
    public Vector3? UpperSpine => Point(7);
    public Vector3? Hips => Point(6);
    public Vector3? ElbowPoint => Point(leftArm ? 1 : 4);
    public Vector3? WristPoint => Point(leftArm ? 2 : 5);
    private Vector3? Point(int index) => valid[index] ? points[index] : (Vector3?)null;
    private readonly int[,] links = { {0,1}, {1,2}, {3,4}, {4,5}, {0,7}, {3,7}, {6,7}, {7,8} };
    private LineRenderer[] lines;
    private Canvas hudCanvas;
    private Text hud;
    private bool outputSent, paused;
    private bool calPhaseOn;
    private float nextBlink, repeatAt;
    private int heldDir, lastCalSent;
    private float refPulseUntil;
    private int refPulseIntensity;
    private bool refPulseSent;

    private readonly bool[] xrPrev = new bool[8];
    private readonly float[] lastFire = new float[8];
    private bool guiStop, guiArm, guiCal, guiNext, guiDrop, guiReconnect, guiSwitch, guiZero, guiRom;
    private int guiStep, guiSetLevel = -1;
    private bool prevActive;
    private LineRenderer indicator;
    private string inputLine = "", bodyCalLine = "";
    private float wheelAcc;

    /// <summary>One unambiguous word for what the prototype is doing right now.</summary>
    public string ModeName => manager == null || !manager.IsConnected ? "OFFLINE"
        : Calibrating ? $"CURRENT CALIBRATION (level {CalibrationIntensity}/{calibrationMax})"
        : ReferencePulseActive ? $"REFERENCE PULSE ({refPulseIntensity})"
        : Armed && SuppressOutput ? "ARMED, output suppressed"
        : Armed && InZone ? "STIMULATING"
        : Armed ? "ENABLED (bend to stimulate)"
        : "PREVIEW (output off)";
    private double lastSample = double.NaN;
    private float freshAt, nextSend;
    private string armRefusal;

    private StreamWriter log;
    private float nextFlush;
    private string frameEvent;
    private double frameSendMs;
    private readonly Stopwatch sendTimer = new Stopwatch();
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private void Start()
    {
        if (rig == null || body == null || manager == null)
        {
            Debug.LogError("Elbow prototype needs rig, body and manager references.", this);
            enabled = false;
            return;
        }
        if (requestHighFidelity) RequestHighFidelityBodyTracking();
        manager.AmplitudeGain = 0;
        lines = new LineRenderer[links.GetLength(0)];
        for (int i = 0; i < lines.Length; i++)
        {
            var go = new GameObject("Body segment " + i);
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = lineMaterial;
            line.positionCount = 2;
            line.startWidth = line.endWidth = 0.008f;
            line.startColor = line.endColor = Color.cyan;
            line.enabled = false;
            lines[i] = line;
        }
        CreateHud();
        if (showAvatar && GetComponent<ElbowAvatar>() == null && FindFirstObjectByType<ElbowHumanoidAvatar>() == null)
        {
            var avatar = gameObject.AddComponent<ElbowAvatar>();
            avatar.rig = rig;
            avatar.body = body;
        }
        CreateIndicator();
        if (enableLog && !OutputLocked && !studyMode) OpenLog();
    }

    /// <summary>
    /// Requests high fidelity (IOBT) through whatever the installed Meta SDK exposes. Done by reflection so
    /// this file compiles against SDK versions that name things differently; the result is logged and
    /// shown on the PC panel. The OVRManager inspector setting "Body Tracking Fidelity = High" (Movement
    /// Tracking section) is the documented route and is set by the setup menu.
    /// </summary>
    private void RequestHighFidelityBodyTracking()
    {
        try
        {
            Type plugin = typeof(OVRPlugin);
            Type fidelity = plugin.GetNestedType("BodyTrackingFidelity2", BindingFlags.Public);
            MethodInfo request = plugin.GetMethod("RequestBodyTrackingFidelity", BindingFlags.Public | BindingFlags.Static);
            if (fidelity != null && request != null && request.GetParameters().Length == 1)
            {
                object high = Enum.Parse(fidelity, "High");
                object ok = request.Invoke(null, new[] { high });
                FidelityRequestResult = "OVRPlugin.RequestBodyTrackingFidelity(High) -> " + (ok ?? "done");
            }
            else FidelityRequestResult = "no runtime API found; relying on OVRManager 'Body Tracking Fidelity' setting";
        }
        catch (Exception e)
        {
            FidelityRequestResult = "request failed: " + e.GetType().Name + " " + e.Message;
        }
        Debug.Log("[Elbow] Body tracking fidelity: " + FidelityRequestResult, this);
    }

    private void LateUpdate()
    {
        if (rig == null || body == null || manager == null)
        {
            TrackingValid = false;
            UpdateZone();
            StopCalibration();
            EndReferencePulse();
            Disarm();
            return;
        }
        frameEvent = "";
        frameSendMs = 0;
        CommandTime = double.NaN;
        CommandLevel = 0;
        CommandAccepted = false;
        TrackingValid = ReadBody();
        UpdateZone();
        XRDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        XRDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        bool stopPressed  = Fire(0, OVRInput.GetDown(OVRInput.Button.Two)   | XrDown(right, CommonUsages.secondaryButton, 0)  | guiStop);
        bool armPressed   = Fire(1, OVRInput.GetDown(OVRInput.Button.One)   | XrDown(right, CommonUsages.primaryButton, 1)    | guiArm);
        bool calPressed   = Fire(2, OVRInput.GetDown(OVRInput.Button.PrimaryThumbstick) | XrDown(left, CommonUsages.primary2DAxisClick, 2) | guiCal);
        bool nextPressed  = Fire(3, OVRInput.GetDown(OVRInput.Button.SecondaryIndexTrigger) | XrDown(right, CommonUsages.triggerButton, 3) | guiNext);
        bool dropPressed  = Fire(4, OVRInput.GetDown(OVRInput.Button.PrimaryIndexTrigger)   | XrDown(left, CommonUsages.triggerButton, 4)  | guiDrop);
        bool reconnectPressed = Fire(5, OVRInput.GetDown(OVRInput.Button.Three) | XrDown(left, CommonUsages.primaryButton, 5) | guiReconnect);
        bool switchPressed    = Fire(6, OVRInput.GetDown(OVRInput.Button.Four)  | XrDown(left, CommonUsages.secondaryButton, 6) | guiSwitch);
        // In study mode the participant holds the controllers: only B (stop) stays live for them.
        if (studyMode) { armPressed = guiArm; calPressed = guiCal; nextPressed = guiNext; dropPressed = guiDrop; reconnectPressed = guiReconnect; switchPressed = false; }
        float stickY = studyMode ? 0f : OVRInput.Get(OVRInput.Axis2D.SecondaryThumbstick).y;
        if (!studyMode && right.isValid && right.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 xrStick) && Mathf.Abs(xrStick.y) > Mathf.Abs(stickY))
            stickY = xrStick.y;
        bool upHeld = stickY > 0.7f, downHeld = stickY < -0.7f;
        int guiDir = guiStep;
        int setLevel = guiSetLevel;
        bool zeroPressed = guiZero, romPressed = guiRom;
        guiStop = guiArm = guiCal = guiNext = guiDrop = guiReconnect = guiSwitch = guiZero = guiRom = false;
        guiStep = 0;
        guiSetLevel = -1;
#if UNITY_EDITOR || UNITY_STANDALONE
        stopPressed |= Input.GetKeyDown(KeyCode.Escape);
        if (!studyMode)
        {
            armPressed |= Input.GetKeyDown(KeyCode.Space);
            calPressed |= Input.GetKeyDown(KeyCode.C);
            nextPressed |= Input.GetKeyDown(KeyCode.P);
            dropPressed |= Input.GetKeyDown(KeyCode.D);
            if (Input.GetKeyDown(KeyCode.Alpha1)) setLevel = 0;
            if (Input.GetKeyDown(KeyCode.Alpha2)) setLevel = 1;
            if (Input.GetKeyDown(KeyCode.Alpha3)) setLevel = 2;
            // In study mode the session's calibration buttons do this, so a stray key cannot move the zero mid-study.
            zeroPressed |= !studyMode && Input.GetKeyDown(KeyCode.Z);
            romPressed |= !studyMode && Input.GetKeyDown(KeyCode.M);
            upHeld |= Input.GetKey(KeyCode.UpArrow);
            downHeld |= Input.GetKey(KeyCode.DownArrow);
            wheelAcc += Input.mouseScrollDelta.y;
            while (wheelAcc >= 1f) { guiDir += 1; wheelAcc -= 1f; }
            while (wheelAcc <= -1f) { guiDir -= 1; wheelAcc += 1f; }
            if (!Calibrating) wheelAcc = 0f;
        }
#endif
        bool wasArmed = Armed, wasCal = Calibrating;
        if (stopPressed) { StopCalibration(); EndReferencePulse(); Disarm(); LogNote("STOP pressed"); StopPressed?.Invoke(); }
        else if (calPressed) { if (Calibrating) StopCalibration(); else StartCalibration(); }
        else if (armPressed) { StopCalibration(); Arm(); if (!Armed) Buzz(right, 0.3f, 0.05f); }
        if (reconnectPressed) { StopCalibration(); EndReferencePulse(); Disarm(); manager.ConnectDevice(); }
        if (switchPressed) { StopCalibration(); Disarm(); leftArm = !leftArm; Buzz(left, 0.5f, 0.08f); }
        if (zeroPressed) SetZeroFromCurrent();
        if (romPressed) SetRomMaxFromCurrent();
        if (Armed && !wasArmed) Buzz(right, 1f, 0.25f);
        if (Calibrating && !wasCal) Buzz(left, 1f, 0.25f);
        if ((wasArmed && !Armed) || (wasCal && !Calibrating)) { Buzz(right, 0.6f, 0.08f); Buzz(left, 0.6f, 0.08f); }

        if (Calibrating)
        {
            if (OutputLocked || paused || !manager.IsConnected || (studyMode && !TrackingValid)) { StopCalibration(); Status = "WiFi disconnected (X: reconnect)"; }
            else
            {
                int dir = StepRepeat(upHeld, downHeld) + guiDir;
                if (nextPressed || dropPressed) Buzz(nextPressed ? right : left, 1f, 0.15f);
                if (dir != 0) CalibrationIntensity = Mathf.Clamp(CalibrationIntensity + dir * calibrationStep, 0, calibrationMax);
                if (setLevel >= 0) RecordLevel(setLevel);
                else if (nextPressed) RecordLevel(NextUnsetLevel());
                else if (dropPressed) { CalibrationIntensity = 0; LogNote("calibration dropped to 0"); }
                UpdateCalibrationOutput();
            }
        }
        else if (ReferencePulseActive)
        {
            UpdateReferencePulse();
        }
        else if (OutputLocked || !TrackingValid || paused || !manager.IsConnected)
        {
            Disarm();
            Status = OutputLocked ? "Output locked" : !TrackingValid ? "Waiting for valid body joints" : "WiFi disconnected (X: reconnect)";
        }
        else if (!Armed) { StopOutput(); Status = armRefusal ?? "Preview (output off)"; }
        else if (!InZone) { StopOutput(); Status = "Armed / below onset"; }
        else if (SuppressOutput) { StopOutput(); Status = "Armed / in zone / output suppressed"; }
        else if (Time.unscaledTime >= nextSend)
        {
            // Advance by whole periods so the average rate really is sendRate
            float period = 1f / Mathf.Max(1, sendRate);
            nextSend = Mathf.Max(nextSend + period, Time.unscaledTime - period);
            bool ok = SendChecked(TargetIntensity, "on");
            Status = ok ? "Sending feedback" : "Output rejected";
            if (!ok) Disarm();
        }
        bool ovrAHeld = OVRInput.Get(OVRInput.Button.One);
        bool xrAHeld = right.isValid && right.TryGetFeatureValue(CommonUsages.primaryButton, out bool xa) && xa;
        inputLine = $"Right controller: {(right.isValid ? right.name : "NOT FOUND")}   A held: OVR {(ovrAHeld ? 1 : 0)} / XR {(xrAHeld ? 1 : 0)}";
        bodyCalLine = body.GetBodyTrackingCalibrationStatus().ToString();

        bool stimulating = Armed && InZone && !SuppressOutput;
        if (stimulating && !prevActive) Buzz(right, 0.4f, 0.1f);
        prevActive = stimulating;
        UpdateIndicator();

        if (hudCanvas != null) hudCanvas.enabled = !studyMode;
        if (hud != null && !studyMode) hud.text =
            $"ELBOW  {participantId}   {(leftArm ? "LEFT" : "RIGHT")} arm   WiFi {(manager.IsConnected ? "connected" : "OFFLINE")}\n" +
            $"Angle {Flexion:F1} deg   zone {onsetAngle:F0}->{plateauAngle:F0} ({stimMode})   target {TargetIntensity}   out {OutputIntensity}\n" +
            $"MODE: {ModeName}   cue {cueIntensity}  min {minIntensity}  max {maxIntensity}\n" +
            $"> {Status}\n" +
            $"Body calibration: {bodyCalLine}   zero {zeroOffsetDeg:F1}   ROM {romMaxDeg:F0}\n{inputLine}\n" +
            "A/Space enable   B/Esc stop all   X reconnect   Y switch arm\n" +
            "Calibrate: L-stick click/C   R-stick, Up/Down or wheel +-" + calibrationStep + "\n" +
            "   R-trigger/P = set next level (cue, min, max)   L-trigger/D = drop to 0";
        WriteLogRow();
    }

    //--------------------------------------------------------------------------------------//
    // Zone and intensity
    //--------------------------------------------------------------------------------------//
    // Shared angle mapping for the dry trace and the existing cue/graded driver.
    // Active and ramp are separate: an active hysteresis band has a zero ramp.
    public float SoftLimitRamp => InZone ? Mathf.InverseLerp(onsetAngle, plateauAngle, Flexion) : 0f;
    internal static bool ZoneAt(float angle, bool previous, float onset, float hysteresis)
        => previous ? angle > onset - hysteresis : angle >= onset;

    internal void UpdateZone()
    {
        if (!TrackingValid || !float.IsFinite(Flexion) || (stimMode == StimMode.Off && !studyMode)) { InZone = false; TargetIntensity = 0; return; }
        InZone = ZoneAt(Flexion, InZone, onsetAngle, hysteresisDeg);
        TargetIntensity = InZone ? IntensityAt(Flexion) : 0;
    }

    /// <summary>The mapping's output at a given flexion, ignoring hysteresis.</summary>
    public int IntensityAt(float flexion)
    {
        int value;
        if (stimMode == StimMode.Cue) value = studyMode
            ? Mathf.RoundToInt(Mathf.Lerp(tactileLow, cueIntensity, Mathf.InverseLerp(onsetAngle, plateauAngle, flexion)))
            : cueIntensity;
        else if (stimMode == StimMode.Graded)
            value = Mathf.RoundToInt(Mathf.Lerp(minIntensity, maxIntensity, Mathf.InverseLerp(onsetAngle, plateauAngle, flexion)));
        else value = 0;
        return Mathf.Clamp(value, 0, hardCap);
    }

    /// <summary>Levels needed by a mode are set and within the hard cap.</summary>
    public bool LevelsValid(StimMode mode)
    {
        switch (mode)
        {
            case StimMode.Cue: return cueIntensity > 0 && cueIntensity <= hardCap && (!studyMode || (tactileLow > 0 && tactileLow < cueIntensity));
            case StimMode.Graded: return minIntensity > 0 && maxIntensity > minIntensity && maxIntensity <= hardCap;
            default: return false;
        }
    }

    /// <summary>Configures the zone for one condition. Disarms first, so nothing is sent with old settings.</summary>
    public void Configure(StimMode mode, float onset, float plateau)
    {
        Disarm();
        SuppressOutput = false;
        stimMode = mode;
        onsetAngle = onset;
        plateauAngle = Mathf.Max(onset + 1, plateau);
        InZone = false;
        LogNote($"configure mode={mode} onset={onsetAngle:F1} plateau={plateauAngle:F1}");
    }

    //--------------------------------------------------------------------------------------//
    // Elbow zero and range of motion
    //--------------------------------------------------------------------------------------//
    /// <summary>True once the elbow zero / ROM were captured this session (not carried from the Inspector).</summary>
    public bool ZeroSet { get; private set; }
    public bool RomSet { get; private set; }

    /// <summary>Preload a stored body calibration (pilot runs).</summary>
    public void LoadBodyCalibration(float zeroDeg, float romDeg)
    {
        zeroOffsetDeg = zeroDeg;
        romMaxDeg = romDeg;
        ZeroSet = RomSet = true;
        LogNote($"loaded stored calibration zero={zeroDeg:F2} rom={romDeg:F1}");
    }

    /// <summary>Forget zero and ROM so they are measured again.</summary>
    public void ClearBodyCalibration()
    {
        zeroOffsetDeg = romMaxDeg = 0;
        ZeroSet = RomSet = false;
    }

    public bool SetZeroFromCurrent()
    {
        if (!TrackingValid) { Status = "Zero not set: no valid body joints"; return false; }
        zeroOffsetDeg = FlexionUnzeroed;
        Flexion = FlexionUnzeroed - zeroOffsetDeg;
        ZeroSet = true;
        LogNote($"set zero offset={zeroOffsetDeg:F2}");
#if UNITY_EDITOR
        if (!studyMode) ElbowCalibrationCarry.Store(this);
#endif
        return true;
    }

    public bool SetRomMaxFromCurrent()
    {
        if (!TrackingValid) { Status = "ROM not set: no valid body joints"; return false; }
        romMaxDeg = Flexion;
        RomSet = true;
        LogNote($"set ROM max={romMaxDeg:F2}{(romMaxDeg <= 110f ? " (BELOW 110 deg screening limit)" : "")}");
#if UNITY_EDITOR
        if (!studyMode) ElbowCalibrationCarry.Store(this);
#endif
        return true;
    }

    //--------------------------------------------------------------------------------------//
    // Reference pulse: fixed intensity for a fixed time, independent of the angle (drift check)
    //--------------------------------------------------------------------------------------//
    public bool StartReferencePulse(int intensity, float seconds)
    {
        if (OutputLocked || !TrackingValid || manager == null || !manager.IsConnected || paused || Calibrating) return false;
        intensity = Mathf.Clamp(intensity, 0, hardCap);
        if (intensity <= 0) return false;
        Disarm();
        refPulseIntensity = intensity;
        refPulseUntil = Time.unscaledTime + Mathf.Clamp(seconds, 0.1f, 2f);
        refPulseSent = false;
        LogNote($"reference pulse intensity={intensity} seconds={seconds:F2}");
        return true;
    }

    private void UpdateReferencePulse()
    {
        if (OutputLocked || !TrackingValid || !manager.IsConnected || paused || Time.unscaledTime >= refPulseUntil) { EndReferencePulse(); return; }
        if (!refPulseSent)
        {
            bool ok = SendChecked(refPulseIntensity, "ref_on");
            refPulseSent = ok;
            if (!ok) { EndReferencePulse(); Status = "Output rejected"; return; }
        }
        OutputIntensity = refPulseIntensity;
        Status = "Reference pulse";
    }

    internal void EndReferencePulse()
    {
        if (refPulseUntil <= 0) return;
        refPulseUntil = 0;
        refPulseSent = false;
        StopOutput();
    }

    //--------------------------------------------------------------------------------------//
    // Live current calibration (staircase stepped by hand)
    //--------------------------------------------------------------------------------------//
    public void StartCalibration()
    {
        if (OutputLocked || (studyMode && !TrackingValid) || manager == null || !manager.IsConnected || paused) { Status = "Calibration needs the kit connected"; return; }
        EndReferencePulse();
        Disarm();
        Calibrating = true;
        CalibrationIntensity = 0;
        calPhaseOn = true;
        nextBlink = Time.unscaledTime + blinkInterval;
        lastCalSent = 0;
        heldDir = 0;
        LogNote("calibration start");
    }

    public void StopCalibration()
    {
        if (!Calibrating) return;
        Calibrating = false;
        CalibrationIntensity = 0;
        lastCalSent = 0;
        StopOutput();
        LogNote("calibration stop");
    }

    private int StepRepeat(bool upHeld, bool downHeld)
    {
        int dir = upHeld == downHeld ? 0 : (upHeld ? 1 : -1);
        if (dir == 0) { heldDir = 0; return 0; }
        if (dir != heldDir) { heldDir = dir; repeatAt = Time.unscaledTime + 0.4f; return dir; }
        if (Time.unscaledTime >= repeatAt) { repeatAt = Time.unscaledTime + 0.1f; return dir; }
        return 0;
    }

    private void UpdateCalibrationOutput()
    {
        if (calibrationBlink && Time.unscaledTime >= nextBlink)
        {
            calPhaseOn = !calPhaseOn;
            nextBlink = Time.unscaledTime + blinkInterval;
        }
        int send = CalibrationIntensity > 0 && (!calibrationBlink || calPhaseOn) ? Mathf.Min(CalibrationIntensity, hardCap) : 0;
        if (send != lastCalSent)
        {
            if (send > 0)
            {
                bool ok = SendChecked(send, "cal_on");
                if (!ok) { StopCalibration(); Status = "Output rejected"; return; }
            }
            else StopOutput();
            lastCalSent = send;
        }
        OutputIntensity = send;
        string next = studyMode ? "Use the study panel" : new[] { "clearly felt, not uncomfortable -> set I_cue",
                              "discomfort begins (NRS 1-2) -> set I_min",
                              "clear but tolerable (NRS 4-5), no twitch -> set I_max",
                              "all set: C to finish" }[NextUnsetLevel(true)];
        Status = $"CALIBRATING  level {CalibrationIntensity}  ({(send > 0 ? "ON" : "off")})   {next}";
    }

    /// <summary>0 = cue, 1 = min, 2 = max; with allowDone, 3 once all three are set.</summary>
    private int NextUnsetLevel(bool allowDone = false)
    {
        if (cueIntensity <= 0) return 0;
        if (minIntensity <= 0) return 1;
        if (maxIntensity <= 0) return 2;
        return allowDone ? 3 : 2;
    }

    private void RecordLevel(int which) => StoreSetting(which, CalibrationIntensity);

    internal void StoreSetting(int which, int v)
    {
        if (which < 0 || which > 3 || v < 0 || v > Mathf.Min(hardCap, calibrationMax)) return;
        if (which == 3) tactileLow = v;
        else if (which == 0) cueIntensity = v;
        else if (which == 1) minIntensity = v;
        else
        {
            maxIntensity = v;
            CalibrationIntensity = 0; // back off immediately once the top level is reached
        }
        string msg = $"set {(which == 3 ? "T low" : which == 0 ? "I_cue" : which == 1 ? "I_min" : "I_max")}={v} " +
                     $"(cue={cueIntensity} min={minIntensity} max={maxIntensity} cap={hardCap})";
        if (maxIntensity > 0 && minIntensity > maxIntensity) msg += " WARNING: I_min > I_max";
        if (cueIntensity > 0 && minIntensity > 0 && cueIntensity >= minIntensity) msg += " WARNING: I_cue >= I_min";
        Debug.Log("[Elbow] Calibration " + msg, this);
        LogNote(msg);
#if UNITY_EDITOR
        if (!studyMode) ElbowCalibrationCarry.Store(this);
#endif
    }

    //--------------------------------------------------------------------------------------//
    // Body reading
    //--------------------------------------------------------------------------------------//
    private bool ReadBody()
    {
        var sample = body.isActiveAndEnabled ? body.BodyState : null;
        bool available = sample.HasValue && sample.Value.JointLocations != null;
        BodySampleTime = available ? sample.Value.Time : double.NaN;
        BodySampleNew = available && !double.IsNaN(BodySampleTime) && BodySampleTime != lastSample;
        if (BodySampleNew)
        {
            BodySampleSeq++;
            lastSample = sample.Value.Time;
            freshAt = Time.unscaledTime;
        }
        bool newSample = available && sample.Value.Time != filterSampleTime;
        // Bridge 90 Hz render frames vs 60-72 Hz IOBT samples, but drop stale poses within 60 ms.
        available &= !double.IsNaN(BodySampleTime) && !double.IsNaN(lastSample) && Time.unscaledTime - freshAt < 0.06f;
        for (int i = 0; i < joints.Length; i++)
        {
            valid[i] = false;
            int index = (int)joints[i];
            if (!available || index >= sample.Value.JointLocations.Length) continue;
            var joint = sample.Value.JointLocations[index];
            if (!joint.PositionValid) continue;
            var p = joint.Pose.Position;
            var local = new Vector3(p.x, p.y, -p.z); // OVR right-handed -> Unity left-handed
            if (!Finite(local)) continue;
            points[i] = rig.trackingSpace.TransformPoint(local);
            valid[i] = true;
        }
        if (lines != null) for (int i = 0; i < lines.Length; i++)
        {
            int a = links[i,0], b = links[i,1];
            lines[i].enabled = showSkeletonLines && valid[a] && valid[b];
            if (lines[i].enabled) { lines[i].SetPosition(0, points[a]); lines[i].SetPosition(1, points[b]); }
        }
        int first = leftArm ? 0 : 3;
        ShoulderValid = valid[first];
        if (ShoulderValid) ShoulderPosition = points[first];
        if (!valid[first] || !valid[first+1] || !valid[first+2] || first != filterArm) { ResetFilter(); filterArm = first; }
        if (!valid[first] || !valid[first+1] || !valid[first+2]) return false;
        ElbowPosition = points[first+1];
        WristPosition = points[first+2];
        Vector3 upper = points[first] - points[first+1], lower = points[first+2] - points[first+1];
        if (upper.sqrMagnitude < 0.0001f || lower.sqrMagnitude < 0.0001f) { ResetFilter(); return false; }
        if (newSample)
        {
            double t = sample.Value.Time;
            float dt = double.IsNaN(filterSampleTime) ? 1f / 72f : Mathf.Clamp((float)(t - filterSampleTime), 1f / 500f, 0.1f);
            filterSampleTime = t;
            FlexionRaw = 180f - Vector3.Angle(upper, lower);
            FlexionUnzeroed = enableFilter ? FilterAngle(FlexionRaw, dt) : FlexionRaw;
            Flexion = FlexionUnzeroed - zeroOffsetDeg;
        }
        return true;
    }

    //--------------------------------------------------------------------------------------//
    // Angle smoothing, once per new body-tracking sample: median (spikes), then One Euro
    // (Casiez et al., CHI 2012): cutoff = minCutoff + beta x |angular speed|.
    //--------------------------------------------------------------------------------------//
    private readonly float[] medianBuf = new float[7];
    private readonly float[] medianSort = new float[7];
    private int medianCount, medianHead, filterArm = -1;
    private double filterSampleTime = double.NaN;
    private bool euroInit;
    private float euroX, euroDx;

    private void ResetFilter() { medianCount = 0; medianHead = 0; euroInit = false; filterSampleTime = double.NaN; }

    private float FilterAngle(float raw, float dt)
    {
        int n = Mathf.Clamp(spikeMedianWindow | 1, 1, medianBuf.Length);
        medianBuf[medianHead] = raw;
        medianHead = (medianHead + 1) % n;
        medianCount = Mathf.Min(medianCount + 1, n);
        Array.Copy(medianBuf, medianSort, medianCount);
        Array.Sort(medianSort, 0, medianCount);
        float x = medianSort[medianCount / 2];

        if (!euroInit) { euroInit = true; euroX = x; euroDx = 0; return x; }
        float dx = (x - euroX) / dt;
        euroDx = Mathf.Lerp(euroDx, dx, Alpha(derivativeCutoffHz, dt));
        float cutoff = minCutoffHz + beta * Mathf.Abs(euroDx);
        euroX = Mathf.Lerp(euroX, x, Alpha(cutoff, dt));
        return euroX;
    }

    private static float Alpha(float cutoffHz, float dt)
    {
        float tau = 1f / (2f * Mathf.PI * Mathf.Max(0.001f, cutoffHz));
        return 1f / (1f + tau / dt);
    }

    private static bool Finite(Vector3 p) => !(float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z)
        || float.IsInfinity(p.x) || float.IsInfinity(p.y) || float.IsInfinity(p.z));

    private int[] allIds;
    private int[] ActiveIds()
    {
        if (!allElectrodes) return electrodeIds;
        int n = manager != null ? manager.ElectrodeCount : 0;
        if (allIds == null || allIds.Length != n)
        {
            allIds = new int[n];
            for (int i = 0; i < n; i++) allIds[i] = i;
        }
        return allIds;
    }

    public void Arm()
    {
        if (OutputLocked || paused || !TrackingValid || manager == null || !manager.IsConnected || Calibrating) return;
        int[] ids = ActiveIds();
        if (ids == null || ids.Length == 0) return;
        foreach (int id in ids) if (id < 0 || id >= manager.ElectrodeCount) return;
        if (stimMode == StimMode.Off) { armRefusal = "Not armed: stimulation mode is Off"; return; }
        if (!LevelsValid(stimMode))
        {
            armRefusal = $"Not armed: levels not set for {stimMode} (cue={cueIntensity} min={minIntensity} max={maxIntensity} cap={hardCap})";
            Debug.LogWarning("[Elbow] " + armRefusal, this);
            return;
        }
        armRefusal = null;
        if (!Armed) LogNote("armed");
        Armed = true;
    }
    public void Disarm() { if (Armed) LogNote("disarmed"); Armed = false; StopOutput(); }
    // One nonzero command path. A transport return is NOT a measurement at the pad.
    // A failed write may follow an accepted write, so attempt OFF even on rejection.
    private bool SendChecked(int level, string reason)
    {
#if ELBOW_OUTPUT_LOCKED || TA_RING_PILOT40
        return false;
#else
#if TA_RING_KIT_SETUP
        if (reason != "cal_on" || !Calibrating || !Application.isFocused ||
            manager == null || manager.SetupBoard?.expiryGuard != true) return false;
#endif
        if (OutputLocked || paused || !TrackingValid || !float.IsFinite(Flexion) ||
            manager == null || !manager.IsConnected || level <= 0 || level > hardCap ||
            !(Calibrating || ReferencePulseActive || (Armed && InZone && !SuppressOutput)))
        {
            StopOutput();
            return false;
        }
        CommandTime = Time.realtimeSinceStartupAsDouble;
        CommandLevel = level;
        CommandAccepted = false;
        outputSent = true; // Until a failed or interrupted send has attempted OFF.
        sendTimer.Restart();
        try { CommandAccepted = manager.SendIntensity(ActiveIds(), level); }
        catch (System.Exception ex) { Debug.LogError("[Elbow] send failed: " + ex.Message); }
        finally { sendTimer.Stop(); frameSendMs += sendTimer.Elapsed.TotalMilliseconds; }
        if (!CommandAccepted) { StopOutput(); return false; }
        OutputIntensity = level;
        frameEvent = reason;
        return true;
#endif
    }
    private void StopOutput()
    {
        OutputIntensity = 0;
        if (manager != null)
        {
            manager.AmplitudeGain = 0;
            if (outputSent)
            {
                sendTimer.Restart();
                try { manager.SendOff(); }
                catch (System.Exception ex) { Debug.LogError("[Elbow] OFF unconfirmed: " + ex.Message); }
                finally { sendTimer.Stop(); frameSendMs += sendTimer.Elapsed.TotalMilliseconds; }
                frameEvent = "off";
            }
        }
        outputSent = false;
    }
    private void OnApplicationPause(bool value) { paused = value; if (value) { StopCalibration(); EndReferencePulse(); Disarm(); if (studyMode) StopPressed?.Invoke(); } }
    private void OnApplicationFocus(bool value) { if (!value) { StopCalibration(); EndReferencePulse(); Disarm(); if (studyMode) StopPressed?.Invoke(); } }
    private void OnDisable()
    {
        StopCalibration();
        EndReferencePulse();
        Disarm();
        WriteLogRow();
        CloseLog();
        if (lines != null) foreach (var line in lines) if (line != null) line.enabled = false;
    }
    private void OnApplicationQuit() => CloseLog();
    private void OnValidate()
    {
        plateauAngle = Mathf.Max(onsetAngle + 1, plateauAngle);
        maxIntensity = Mathf.Max(maxIntensity, minIntensity);
    }

    //--------------------------------------------------------------------------------------//
    // CSV log: one row per LateUpdate. Columns:
    //   t_unity_s, ovr_now_s, body_sample_s, tracking_age_ms
    //   flexion_deg (filtered, zeroed; drives output), tracking_valid, armed, in_zone, output_suppressed
    //   target_intensity (what the mapping asks for), intensity (actually commanded; 0 = off)
    //   stim_mode, onset_deg, plateau_deg
    //   event: "on" stimulation frame, "cal_on" calibration frame, "ref_on" reference pulse,
    //          "off" zero frame. Settings and calibration steps are "#" note lines in between.
    //   send_ms, status, flexion_raw_deg (unfiltered, not zeroed)
    //--------------------------------------------------------------------------------------//
    private void OpenLog()
    {
        try
        {
            string folder = Application.isEditor
                ? Path.GetFullPath(Path.Combine(Application.dataPath, "..", "ElbowLogs"))
                : Path.Combine(Application.persistentDataPath, "ElbowLogs");
            Directory.CreateDirectory(folder);
            string safeId = SafeId(participantId);
            LogPath = Path.Combine(folder, $"elbow_{safeId}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            log = new StreamWriter(LogPath, false, new UTF8Encoding(false));
            log.WriteLine(string.Format(Inv,
                "# participant={0} arm={1} electrodes={2} all_electrodes={3} cue={4} min={5} max={6} hard_cap={7} " +
                "hysteresis_deg={8} send_rate_hz={9} started={10:o} filter={11} median={12} min_cutoff_hz={13} beta={14} " +
                "zero_offset_deg={15} fidelity_request=\"{16}\"",
                safeId, leftArm ? "left" : "right", string.Join(";", electrodeIds ?? new int[0]), allElectrodes,
                cueIntensity, minIntensity, maxIntensity, hardCap, hysteresisDeg, sendRate, DateTime.Now,
                enableFilter, spikeMedianWindow, minCutoffHz, beta, zeroOffsetDeg, FidelityRequestResult));
            log.WriteLine("t_unity_s,ovr_now_s,body_sample_s,tracking_age_ms,flexion_deg,tracking_valid,armed,in_zone,output_suppressed," +
                          "target_intensity,intensity,stim_mode,onset_deg,plateau_deg,event,send_ms,status,flexion_raw_deg");
            Debug.Log("[Elbow] Logging to " + LogPath, this);
        }
        catch (Exception e)
        {
            log = null;
            Debug.LogError("[Elbow] Could not open log: " + e.Message, this);
        }
    }

    public static string SafeId(string id)
    {
        string safe = string.IsNullOrWhiteSpace(id) ? "P00" : id.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
        return safe;
    }

    private void WriteLogRow()
    {
        if (log == null) return;
        double ovrNow = OVRPlugin.GetTimeInSeconds();
        double age = double.IsNaN(lastSample) ? double.NaN : (ovrNow - lastSample) * 1000.0;
        log.WriteLine(string.Format(Inv,
            "{0:F6},{1:F6},{2:F6},{3:F2},{4:F2},{5},{6},{7},{8},{9},{10},{11},{12:F1},{13:F1},{14},{15:F3},\"{16}\",{17:F2}",
            Time.realtimeSinceStartupAsDouble, ovrNow, lastSample, age, Flexion,
            TrackingValid ? 1 : 0, Armed ? 1 : 0, InZone ? 1 : 0, SuppressOutput ? 1 : 0,
            TargetIntensity, OutputIntensity, stimMode, onsetAngle, plateauAngle,
            frameEvent, frameSendMs, (Status ?? "").Replace("\"", "'"), FlexionRaw));
        if (Time.unscaledTime >= nextFlush)
        {
            log.Flush();
            nextFlush = Time.unscaledTime + 1f;
        }
    }

    /// <summary>Writes a "#" line into the CSV (skipped by pd.read_csv(comment='#')).</summary>
    public void LogNote(string note)
    {
        if (log == null) return;
        log.WriteLine(string.Format(Inv, "# t_unity_s={0:F6} {1}", Time.realtimeSinceStartupAsDouble, note));
    }

    private void CloseLog()
    {
        if (log == null) return;
        try { log.Flush(); log.Dispose(); } catch (Exception) { }
        log = null;
    }

    /// <summary>World-space UI panel locked to the head (experimenter debugging; hidden in study mode).</summary>
    private void CreateHud()
    {
        var canvasGo = new GameObject("Elbow status", typeof(RectTransform), typeof(Canvas));
        canvasGo.transform.SetParent(rig.centerEyeAnchor, false);
        hudCanvas = canvasGo.GetComponent<Canvas>();
        hudCanvas.renderMode = RenderMode.WorldSpace;
        hudCanvas.sortingOrder = 100;
        var rt = (RectTransform)canvasGo.transform;
        rt.sizeDelta = new Vector2(700, 250);
        rt.localPosition = new Vector3(0f, -0.16f, 0.75f);
        rt.localRotation = Quaternion.Euler(12f, 0f, 0f);
        rt.localScale = Vector3.one * 0.001f;

        var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
        bg.transform.SetParent(canvasGo.transform, false);
        Stretch((RectTransform)bg.transform, 0);
        bg.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        textGo.transform.SetParent(canvasGo.transform, false);
        Stretch((RectTransform)textGo.transform, 10);
        hud = textGo.GetComponent<Text>();
        hud.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        hud.fontSize = 20;
        hud.lineSpacing = 1.05f;
        hud.color = Color.white;
        hud.alignment = TextAnchor.UpperLeft;
        hud.horizontalOverflow = HorizontalWrapMode.Overflow;
        hud.verticalOverflow = VerticalWrapMode.Overflow;
    }

    private static void Stretch(RectTransform r, float pad)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = new Vector2(pad, pad);
        r.offsetMax = new Vector2(-pad, -pad);
    }

    /// <summary>Head-locked state bar (hidden in study mode). Colour = state, length = intensity.</summary>
    private void CreateIndicator()
    {
        var go = new GameObject("Elbow state bar");
        go.transform.SetParent(rig.centerEyeAnchor, false);
        go.transform.localPosition = new Vector3(0f, -0.22f, 0.7f);
        indicator = go.AddComponent<LineRenderer>();
        indicator.sharedMaterial = lineMaterial;
        indicator.useWorldSpace = false;
        indicator.positionCount = 2;
        indicator.startWidth = indicator.endWidth = 0.025f;
    }

    private void UpdateIndicator()
    {
        if (indicator == null) return;
        indicator.enabled = !studyMode;
        if (studyMode) return;
        Color c; float fill;
        int top = Mathf.Max(1, maxIntensity, cueIntensity);
        if (!manager.IsConnected) { c = new Color(0.5f, 0f, 0f); fill = 1f; }
        else if (Calibrating) { c = new Color(0.2f, 0.5f, 1f); fill = (float)CalibrationIntensity / Mathf.Max(1, calibrationMax); }
        else if (ReferencePulseActive) { c = Color.magenta; fill = (float)OutputIntensity / top; }
        else if (Armed && InZone) { c = SuppressOutput ? new Color(1f, 0.5f, 0f) : Color.red; fill = (float)TargetIntensity / top; }
        else if (Armed) { c = Color.yellow; fill = 0.15f; }
        else { c = new Color(0.6f, 0.6f, 0.6f); fill = 0.15f; }
        float half = 0.02f + 0.13f * Mathf.Clamp01(fill);
        indicator.SetPosition(0, new Vector3(-half, 0, 0));
        indicator.SetPosition(1, new Vector3(half, 0, 0));
        indicator.startColor = indicator.endColor = c;
        if (indicatorProps == null) indicatorProps = new MaterialPropertyBlock();
        indicator.GetPropertyBlock(indicatorProps);
        indicatorProps.SetColor("_BaseColor", c);
        indicatorProps.SetColor("_Color", c);
        indicator.SetPropertyBlock(indicatorProps);
    }
    private MaterialPropertyBlock indicatorProps;

    private bool Fire(int action, bool pressed)
    {
        if (!pressed || Time.unscaledTime - lastFire[action] < 0.25f) return false;
        lastFire[action] = Time.unscaledTime;
        return true;
    }

    private bool XrDown(XRDevice d, InputFeatureUsage<bool> usage, int slot)
    {
        bool now = d.isValid && d.TryGetFeatureValue(usage, out bool v) && v;
        bool down = now && !xrPrev[slot];
        xrPrev[slot] = now;
        return down;
    }

    private void Buzz(XRDevice d, float amplitude, float seconds)
    {
        if (studyMode) return; // a buzz at onset would tell the participant the rule
        if (d.isValid && d.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            d.SendHapticImpulse(0, amplitude, seconds);
    }

    // Requests from other components (the study session's experimenter panel)
    public void RequestStop() => guiStop = true;
    public void RequestCalibrationToggle() => guiCal = true;
    public void RequestStep(int dir) => guiStep += dir;
    public void RequestSetLevel(int which) => guiSetLevel = Mathf.Clamp(which, 0, 3);
    public void RequestDrop() => guiDrop = true;
    public void RequestReconnect() => guiReconnect = true;
    public void RequestZero() => guiZero = true;
    public void RequestRomMax() => guiRom = true;

    /// <summary>Show this script's own PC panel. The study session draws its own panel and turns this off.
    /// Not serialized (and outside the #if), so Editor and Android builds keep the same field layout.</summary>
    [NonSerialized] public bool showPcPanel = true;
#if UNITY_EDITOR || UNITY_STANDALONE
    private GUIStyle guiBox, guiBtn;
    private void OnGUI()
    {
        if (manager == null || !showPcPanel) return;
        if (guiBox == null)
        {
            guiBox = new GUIStyle(GUI.skin.box) { fontSize = 18, alignment = TextAnchor.UpperLeft, wordWrap = false };
            guiBox.normal.textColor = Color.white;
            guiBtn = new GUIStyle(GUI.skin.button) { fontSize = 16 };
        }
        Color old = GUI.backgroundColor;
        GUI.backgroundColor = !manager.IsConnected ? new Color(0.5f, 0, 0) : Calibrating ? new Color(0.2f, 0.5f, 1f)
                            : Armed && InZone ? Color.red : Armed ? Color.yellow : Color.gray;
        GUI.Box(new Rect(10, 10, 600, 196),
            $"MODE: {ModeName}\n{(leftArm ? "LEFT" : "RIGHT")} arm   angle {Flexion:F1} deg   tracking {(TrackingValid ? "ok" : "LOST")}\n" +
            $"Zone {onsetAngle:F0}->{plateauAngle:F0} ({stimMode})   target {TargetIntensity}   out {OutputIntensity}\n" +
            $"cue {cueIntensity}  min {minIntensity}  max {maxIntensity}  cap {hardCap}   zero {zeroOffsetDeg:F1}  ROM {romMaxDeg:F0}\n" +
            $"{Status}\nFidelity: {FidelityRequestResult}", guiBox);
        GUI.backgroundColor = old;
        float y = 214, w = 110, h = 34;
        if (GUI.Button(new Rect(10, y, w, h), "Enable", guiBtn)) guiArm = true;
        if (GUI.Button(new Rect(124, y, w, h), "STOP", guiBtn)) guiStop = true;
        if (GUI.Button(new Rect(238, y, w, h), Calibrating ? "End calib" : "Calibrate", guiBtn)) guiCal = true;
        if (GUI.Button(new Rect(352, y, w, h), "Switch arm", guiBtn)) guiSwitch = true;
        y += h + 6;
        GUI.enabled = Calibrating;
        if (GUI.Button(new Rect(10, y, w, h), "+" + calibrationStep, guiBtn)) guiStep += 1;
        if (GUI.Button(new Rect(124, y, w, h), "-" + calibrationStep, guiBtn)) guiStep -= 1;
        if (GUI.Button(new Rect(238, y, w, h), "Set I_cue", guiBtn)) guiSetLevel = 0;
        if (GUI.Button(new Rect(352, y, w, h), "Set I_min", guiBtn)) guiSetLevel = 1;
        if (GUI.Button(new Rect(466, y, w, h), "Set I_max", guiBtn)) guiSetLevel = 2;
        GUI.enabled = true;
        y += h + 6;
        if (GUI.Button(new Rect(10, y, w, h), "Reconnect", guiBtn)) guiReconnect = true;
        if (GUI.Button(new Rect(124, y, w, h), "Set 0 deg", guiBtn)) guiZero = true;
        if (GUI.Button(new Rect(238, y, w, h), "Set ROM max", guiBtn)) guiRom = true;
    }
#endif
}

#if UNITY_EDITOR
/// <summary>Play-mode edits are thrown away when Play stops. This keeps the last calibration (current
/// levels, elbow zero and ROM) and writes it into the Inspector when the Editor returns to edit mode.</summary>
[UnityEditor.InitializeOnLoad]
public static class ElbowCalibrationCarry
{
    private const string Key = "ElbowCalibrationCarry.";

    static ElbowCalibrationCarry()
    {
        UnityEditor.EditorApplication.playModeStateChanged += state =>
        {
            if (state != UnityEditor.PlayModeStateChange.EnteredEditMode) return;
            if (!UnityEditor.SessionState.GetBool(Key + "has", false)) return;
            UnityEditor.SessionState.SetBool(Key + "has", false);
            foreach (var p in UnityEngine.Object.FindObjectsByType<QuestProElbowPrototype>(FindObjectsSortMode.None))
            {
                UnityEditor.Undo.RecordObject(p, "Apply live elbow calibration");
                p.cueIntensity = UnityEditor.SessionState.GetInt(Key + "cue", 0);
                p.minIntensity = UnityEditor.SessionState.GetInt(Key + "min", 0);
                p.maxIntensity = Mathf.Max(UnityEditor.SessionState.GetInt(Key + "max", 0), p.minIntensity);
                p.zeroOffsetDeg = UnityEditor.SessionState.GetFloat(Key + "zero", 0);
                p.romMaxDeg = UnityEditor.SessionState.GetFloat(Key + "rom", 0);
                UnityEditor.EditorUtility.SetDirty(p);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(p.gameObject.scene);
                Debug.Log($"[Elbow] Applied live calibration to Inspector: cue={p.cueIntensity} min={p.minIntensity} " +
                          $"max={p.maxIntensity} zero={p.zeroOffsetDeg:F1} ROM={p.romMaxDeg:F0}. " +
                          "Clear these before the next participant (Ctrl+Z undoes).", p);
            }
        };
    }

    public static void Store(QuestProElbowPrototype p)
    {
        UnityEditor.SessionState.SetBool(Key + "has", true);
        UnityEditor.SessionState.SetInt(Key + "cue", p.cueIntensity);
        UnityEditor.SessionState.SetInt(Key + "min", p.minIntensity);
        UnityEditor.SessionState.SetInt(Key + "max", p.maxIntensity);
        UnityEditor.SessionState.SetFloat(Key + "zero", p.zeroOffsetDeg);
        UnityEditor.SessionState.SetFloat(Key + "rom", p.romMaxDeg);
    }
}
#endif
