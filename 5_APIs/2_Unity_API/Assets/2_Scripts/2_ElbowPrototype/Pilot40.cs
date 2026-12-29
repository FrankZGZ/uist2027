using UnityEngine;
using Trial = SteeringProtocol.Trial;

// Solo baseline pilot. The APK build selects this mode independently of serialized scene values.
public partial class ElbowStudySession
{
#if UNITY_EDITOR
    [SerializeField, Tooltip("Preview the output-locked 40-path pilot in Play Mode. Use BuildPilot40.command for the APK.")]
#endif
    private bool pilot40;
    private const float PilotRest = 15f;
    private int pilotSegment, pilotFinished;
    private float pauseStarted, fourValidTime;
    private double autoAt, surveyStart;
    private bool lastTimedOut;
    private Vector2 gateIn, gateOut;
    private Vector3 inputPosition;
    private Quaternion inputRotation;
    private bool inputPosValid, inputRotValid;
    private OVRInput.Controller inputSource;
    private float sampleWindow, sampleHz, handPercent;
    private int newSamples, goodHands;
    private bool PilotInputReady => inputPosValid && inputRotValid &&
        inputSource == (proto.leftArm ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch);
    private bool HasPath => (CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task) && trialIdx < trials.Count;
    private Trial PilotContext => HasPath ? trials[trialIdx] :
        (CurrentPhase == Phase.Questionnaire || CurrentPhase == Phase.Rest) && trials.Count > 0
            ? trials[trials.Count-1] : default;
    private string ProtocolName => pilot40 ? SteeringProtocol.Pilot : SteeringProtocol.Task;
    private Vector2 GateOffset(Vector3 p)
    {
        var d = p - track.Axis.origin;
        return new Vector2(Vector3.Dot(d, anchorRight), d.y);
    }

    private void SelectOrder()
    {
        order = pilot40 ? new[] { Condition.Baseline } : Williams[WilliamsRow];
        stanceOrder = pilot40 ? new[] { Stance.Standing, Stance.SeatedSupported } :
            WallFirst ? new[] { Stance.Wall, Stance.Free } : new[] { Stance.Free, Stance.Wall };
    }

    private void ReadPilotInput(Transform anchor)
    {
        // Match OVRCameraRig's controller selection, including its fallback for an idle hand.
        var touch = proto.leftArm ? OVRInput.Controller.LTouch : OVRInput.Controller.RTouch;
        var hand = proto.leftArm ? OVRInput.Controller.LHand : OVRInput.Controller.RHand;
        var source = OVRInput.GetActiveControllerForHand(proto.leftArm
            ? OVRInput.Handedness.LeftHanded : OVRInput.Handedness.RightHanded);
        if (source == OVRInput.Controller.None)
        {
            if (OVRInput.GetControllerPositionValid(hand)) source = hand;
            else if (OVRInput.GetControllerPositionValid(touch)) source = touch;
        }
        if (source != inputSource && CurrentPhase != Phase.Done) LogEvent($"input {inputSource} -> {source}");
        inputSource = source;
        inputPosValid = source != OVRInput.Controller.None && OVRInput.GetControllerPositionValid(source);
        inputRotValid = source != OVRInput.Controller.None && OVRInput.GetControllerOrientationValid(source);
        inputPosition = anchor.position;
        inputRotation = anchor.rotation;
        if (proto.BodySampleNew) { newSamples++; if (proto.HandValid) goodHands++; }
        float span = Time.unscaledTime - sampleWindow;
        if (span >= 1f)
        {
            sampleHz = newSamples / span;
            handPercent = newSamples == 0 ? 0 : 100f * goodHands / newSamples;
            newSamples = goodHands = 0;
            sampleWindow = Time.unscaledTime;
        }
    }

    private void PilotRecentered()
    {
        LogEvent("tracking origin recentered");
        if (CurrentPhase == Phase.Practice || CurrentPhase == Phase.Task) OnStopPressed();
    }

    private bool PilotCanStep()
    {
        if (PilotInputReady || trialState == TrialState.Feedback) return true;
        // Do not interpolate across a lost controller or a switch to optical hand input.
        if (trialState == TrialState.Running || trialState == TrialState.Go)
        {
            LogEvent("input lost, retry");
            BeginTrial();
        }
        heldSince = double.NaN;
        return false;
    }

    private void ResetPilotTimer()
    {
        // Acknowledgement 1 shares the reach calibration. StanceIntro is the
        // hands-down reminder after the initial survey, not a third gate.
        autoAt = CurrentPhase == Phase.StanceIntro ? frameTime + 8 :
                 CurrentPhase == Phase.Announce ? frameTime + 4 : double.NaN;
    }

    private const float MaxCalibFlexionRawDeg = 30f;
    private const float MaxCalibHeightDiffM = 0.15f;
    private const float MinCalibArmLengthM = 0.50f;

    private bool StancePrompt => CurrentPhase == Phase.Calibration || CurrentPhase == Phase.StanceBreak;
    private bool SeatPrompt => CurrentPhase == Phase.StanceBreak;
    private Stance PromptStance => SeatPrompt ? Stance.SeatedSupported : Stance.Standing;
    private static string StanceBadge(bool seated) => seated
        ? "<color=#FFCA68>SEATED</color>" : "<color=#66F1DC>STANDING</color>";

    private string CalibrationPostureError(Vector3 cursorPos)
    {
        if (!float.IsFinite(proto.FlexionRaw) || !float.IsFinite((cursorPos - proto.ShoulderPosition).sqrMagnitude))
            return "Check right arm tracking.";
        if (proto.FlexionRaw > MaxCalibFlexionRawDeg)
            return $"Straighten your right arm. Elbow bend: {proto.FlexionRaw:F0} deg.";
        float dy = cursorPos.y - proto.ShoulderPosition.y;
        if (Mathf.Abs(dy) > MaxCalibHeightDiffM)
            return $"{(dy > 0 ? "Lower" : "Raise")} your hand to shoulder height ({Mathf.Abs(dy) * 100f:F0} cm).";
        float reach = Vector3.Distance(proto.ShoulderPosition, cursorPos);
        if (reach < MinCalibArmLengthM)
            return "Reach straight ahead at shoulder height.";
        return "";
    }

    private void PilotTick(Vector3 cursorPos, bool rightADown)
    {
        if (StancePrompt && double.IsNaN(autoAt))
        {
            if (!rightADown) return;
            panelMessage = "";
            autoAt = frameTime + 3;
            LogEvent($"stance A pressed target={PromptStance} controller=RTouch");
        }
        if (double.IsNaN(autoAt)) return;
        if (CurrentPhase != Phase.Announce && (!proto.TrackingValid || !proto.ShoulderValid || !PilotInputReady ||
            Mathf.Abs(rig.centerEyeAnchor.forward.y) > .7f))
        {
            panelMessage = "Look ahead. Keep your right controller in view.";
            autoAt = frameTime + 3;
            return;
        }
        if (CurrentPhase == Phase.Calibration)
        {
            string postureErr = CalibrationPostureError(cursorPos);
            if (postureErr.Length > 0)
            {
                panelMessage = postureErr;
                autoAt = frameTime + 3;
                return;
            }
        }
        panelMessage = "";
        if (frameTime < autoAt) return;
        switch (CurrentPhase)
        {
            case Phase.Calibration:
                SetArmLength(cursorPos);
                SetZero();
                panelMessage = MissingCalibration();
                if (panelMessage.Length > 0) { autoAt = double.NaN; return; }
                LogEvent($"pilot calibration zero={proto.zeroOffsetDeg:F3} L={armLength:F6}");
                LogEvent("stance confirmed target=Standing source=right_A");
                SetPhase(Phase.PreFatigue);
                break;
            case Phase.StanceBreak:
                LogEvent("stance confirmed target=SeatedSupported source=right_A");
                stanceIdx = 1;
                pilotSegment = 0;
                blockNumber = 0;
                SetPhase(Phase.Practice);
                break;
            case Phase.StanceIntro: SetPhase(Phase.Practice); break;
            case Phase.Announce: SetPhase(Phase.Task); break;
        }
    }

    // Only advise depth before release. The timed TA movement has no path cues.
    private string StagingHint()
    {
        Vector3 delta = track.StagingPoint - cursor.position;
        float depth = Vector3.Dot(delta, anchorFwd);
        if (delta.magnitude <= SteeringProtocol.MarkerRadius) return "Hold still until green.";
        if (Mathf.Abs(depth) <= SteeringProtocol.MarkerRadius) return "Centre the white ring on orange. Hold until green.";
        return $"Move {(depth > 0 ? "away from you" : "toward you")} {Mathf.CeilToInt(Mathf.Abs(depth)*100)} cm to orange.";
    }

    private string StanceInstructions()
    {
        string step = SeatPrompt ? "PART 2 OF 2    /    PATHS 21-40" : "PART 1 OF 2    /    PATHS 1-20";
        string instruction = SeatPrompt
            ? "Sit with your back against the backrest.\nFace forward. Keep your right elbow clear."
            : "Stand freely, facing forward.\nReach straight ahead with your right arm at shoulder height.";
        string action = double.IsNaN(autoAt)
            ? (SeatPrompt ? "Seated and ready? Press right A" : "Press right A to calibrate")
            : panelMessage.Length > 0 ? "Adjust your position" : $"Hold still    {SecondsLeft} s";
        string status = panelMessage.Length > 0 ? panelMessage :
            $"Arm {(proto.TrackingValid && proto.ShoulderValid ? "OK" : "--")}    Hand {(proto.HandValid ? "OK" : "--")}    Controller {(PilotInputReady ? "OK" : "--")}    {sampleHz:F0} Hz";
        return $"<size=29>{step}    /    NO OUTPUT</size>\n<size=74>{StanceBadge(SeatPrompt)}</size>\n" +
               $"<size=34>{instruction}</size>\n<size=45>{action}</size>\n<size=26><color=#C1D4E7>{status}</color></size>";
    }

    private int SecondsLeft => Mathf.Max(0, Mathf.CeilToInt((float)(autoAt - frameTime)));

    private bool PilotPanel(out string text)
    {
        switch (CurrentPhase)
        {
            case Phase.Calibration:
            case Phase.StanceBreak:
                text = StanceInstructions();
                return true;
            case Phase.StanceIntro:
                text = $"<size=52>{StanceBadge(false)}</size>\nRelax your arm. Face forward and stay standing.\n" +
                    (panelMessage.Length > 0 ? panelMessage : $"Practice starts in {SecondsLeft} s");
                return true;
            case Phase.Announce:
                text = $"<size=50>{StanceBadge(stanceIdx == 1)}</size>\n" + (pilotSegment == stanceIdx ?
                    "TA     Choose your path through the blue target." : "Ring     Follow the wire. Keep going if it turns red.") +
                    $"\nMove quickly and accurately.    8 paths\nStarting in {SecondsLeft} s";
                return true;
            case Phase.Rest:
                text = $"Relax your arm.    {Mathf.Max(0, Mathf.CeilToInt(restUntil - Time.unscaledTime))} s\n" +
                    (stanceIdx == 0 && pilotSegment == 1
                        ? "Next: seated with back support. Wait for the prompt."
                        : stanceIdx == 1 ? "Stay seated with your back supported." : "Stay standing. The next set starts automatically.");
                return true;
            case Phase.Done:
                text = $"Finished    {pilotFinished} / 40\nWait for Synced on the Mac before closing.";
                return true;
            default: text = ""; return false;
        }
    }
}
