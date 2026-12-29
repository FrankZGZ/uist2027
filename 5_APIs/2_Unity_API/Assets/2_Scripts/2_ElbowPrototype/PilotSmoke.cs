#if UNITY_EDITOR
using System;
using UnityEditor.SceneManagement;
using UnityEngine;

// Headless synthetic fixture. Exercises the actual session and CSV writers, with no XR device or kit.
public partial class ElbowStudySession
{
    public static void PilotSmoke()
    {
        EditorSceneManager.OpenScene("Assets/1_Scenes/QuestPro_Elbow_Prototype.unity");
        var s = UnityEngine.Object.FindFirstObjectByType<ElbowStudySession>();
        s.pilot40 = true;
        s.dryRun = false; // The dedicated build must lock output even if the scene flag is wrong.
        s.participantNumber = 9900;
        s.RunPilotFixture();
    }

    private void RunPilotFixture()
    {
        void Check(bool ok, string issue)
        {
            if (!ok) throw new Exception($"Pilot fixture: {issue} at {CurrentPhase} {pilotFinished} {trialState} {panelMessage}");
        }
        Awake();
        Check(preview && proto.OutputLocked && !proto.manager.enabled && !manualStart, "dry/auto");
        track = new GameObject().AddComponent<SteeringTrack>();
        cursor = track.Init(markerMaterial, MakeMaterial(Color.white,false), out cursorRenderer);
        homeMarker = new GameObject().transform;
        CreatePanel();
        Check(panelText.font && panelText.font.HasCharacter('A'), "stance font");
        OpenLogs();
        Check(framesLog != null, "open logs");
        LogEvent("SYNTHETIC EDITOR FIXTURE");
        frameTime = 1;
        inputSource = OVRInput.Controller.RTouch;
        inputRotValid = inputPosValid = true;
        inputRotation = Quaternion.identity;
        void Body(string prop, object value) => typeof(QuestProElbowPrototype).GetProperty(prop).SetValue(proto, value);
        Body("TrackingValid",true);
        proto.Configure(QuestProElbowPrototype.StimMode.Off,sharedOnset,sharedPlateau);
        void Bend(float angle) { Body("Flexion",angle); proto.UpdateZone(); }
        Bend(54); Check(!proto.InZone,"below threshold");
        Bend(55); Check(proto.InZone && proto.SoftLimitRamp==0,"enter");
        Bend(65); Check(proto.SoftLimitRamp==.5f,"graded midpoint");
        Bend(80); Check(proto.SoftLimitRamp==1 && proto.TargetIntensity==0,"saturated preview");
        Bend(54); Check(proto.InZone && proto.SoftLimitRamp==0,"hysteresis");
        Bend(52.5f); Check(!proto.InZone,"release");
        Bend(65); Body("TrackingValid",false); proto.UpdateZone();
        Check(!proto.InZone && proto.SoftLimitRamp==0 && proto.TargetIntensity==0,"lost tracking");
        Body("TrackingValid",true); Bend(0);
        proto.Arm(); proto.StartCalibration();
        Check(!proto.Armed && !proto.Calibrating && !proto.StartReferencePulse(1,.1f),"locked all routes");
        Body("ShoulderValid",true);
        Body("ShoulderPosition",Vector3.zero);
        var flags = (bool[])typeof(QuestProElbowPrototype).GetField("valid",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(proto);
        for (int i=0;i<flags.Length;++i) flags[i]=true;
        void Sample(float z, float y, double dt)
        {
            frameTime += dt;
            timedDelta = 0;
            var p = track.Axis.origin + z * track.Axis.direction + y * Vector3.up;
            inputPosition = p - cursorOffset;
            Body("BodySampleNew",true);
            Body("BodySampleTime",frameTime);
            Body("BodySampleSeq",proto.BodySampleSeq+1);
            Bend(z>0 ? 65f : 40f);
            StepTrial(anchorHead,p,out float dev,out float progress);
            WriteFrame(anchorHead,p,dev,progress);
        }
        Continue();
        int surveys=0, confirmations=0, rests=0;
        for (int i=0; i<100 && CurrentPhase!=Phase.Done; ++i)
        {
            Check(!paused && !goRequested && !manualStart && !proto.Armed && proto.OutputIntensity==0, "unexpected control");
            if (IsSurvey(CurrentPhase))
            {
                Check(questionnaire.Values.Length==2,"survey");
                surveys++;
                questionnaire.Values[0] = 2;
                questionnaire.Values[1] = 3;
                SubmitSurvey();
            }
            else if (CurrentPhase == Phase.Rest)
            {
                rests++;
                AdvanceAfterRest();
            }
            else if (HasPath)
            {
                var t = trials[trialIdx];
                int n = t.sequence;
                Check(StanceName() == (n<=20 ? "Standing" : "SeatedSupported"), "logged stance");
                Check(n==pilotFinished+1 && t.push==((n%2==1) ^ (stanceIdx==1)),"order");
                Check(confirmations == (n <= 20 ? 1 : 2), "no path before correct stance");
                Check(TrialHint(anchorHead).Contains(n <= 20 ? "STANDING" : "SEATED"), "stance reminder");
                void Stage()
                {
                    Sample(-.02f,0,.5);
                    Sample(-.02f,0,.05);
                    Check(track.WireVisible!=t.acquisition && trialState==TrialState.Ready, "track");
                    Sample(-.02f,0,.31);
                    Check(trialState==TrialState.Go,"automatic release");
                }
                Stage();
                if (n==1)
                {
                    Sample(-.01f,.1f,.05); Sample(.01f,.1f,.1);
                    Check(trialState==TrialState.Ready, "entry miss");
                    Sample(-.02f,0,.1); Sample(-.02f,0,.32);
                    Sample(.01f,0,.1);
                    OnStopPressed(); Resume();
                    Check(attempt==2,"STOP retry");
                    Stage();
                }
                if (n==9)
                {
                    inputPosValid=false;
                    Check(!PilotCanStep() && attempt==2, "lost controller");
                    inputPosValid=true;
                    Stage();
                }
                flags[10] = n != 8;
                Sample(.01f,0,.15);
                Check(trialState==TrialState.Running, "entry");
                Sample(.08f,.035f,.2);
                if (n==7) Sample(.10f,0,30.1);
                else
                {
                    Sample(.2f,0,.3);
                    Sample(.26f,n==6 || n==14 ? .04f : .01f,.2);
                }
                Check(trialState==TrialState.Feedback && exitInside==(n!=6 && n!=14 && n!=7),"exit");
                Check(t.acquisition ? crossings==0 && contactTime==0 : crossings>=1 && contactTime>0, "contact");
                Check(n!=8 || fourValidTime==0, "optional joint loss");
                if (n==8) { OnStopPressed(); Resume(); }
                else { stateTime = Time.unscaledTime-1; Sample(.26f,0,.65); }
            }
            else
            {
                var p = Vector3.forward*.65f;
                if (StancePrompt)
                {
                    Phase gate = CurrentPhase;
                    Check(pilotFinished == (SeatPrompt ? 20 : 0), "wrong gate index");
                    UpdatePanel(anchorHead);
                    Check(panelText.text.Contains(SeatPrompt ? "SEATED" : "STANDING") &&
                        panelText.text.Contains("right A") && panelText.text.Contains("NO OUTPUT"), "missing stance prompt");
                    Canvas.ForceUpdateCanvases();
                    Check(panelText.preferredHeight > 0 && panelText.preferredHeight <= panelText.rectTransform.rect.height,
                        $"prompt height {panelText.preferredHeight} / {panelText.rectTransform.rect.height}");
                    Continue(); // Simulate a stale Mac Next command.
                    frameTime += 30;
                    PilotTick(p, false);
                    Check(CurrentPhase == gate && double.IsNaN(autoAt), "advanced without A");
                    if (!SeatPrompt)
                    {
                        Body("FlexionRaw", 100f);
                        PilotTick(p, true);
                        frameTime += 4;
                        PilotTick(p, false);
                        Check(CurrentPhase == gate && panelMessage.Contains("Straighten"), "bent arm accepted");
                        Body("FlexionRaw", 0f);
                        PilotTick(p + Vector3.up * .25f, false);
                        Check(panelMessage.Contains("Lower"), "hand too high");
                        PilotTick(p, false);
                    }
                    else PilotTick(p, true);
                    confirmations++;
                    frameTime += 2.9;
                    PilotTick(p, false);
                    Check(CurrentPhase == gate, "countdown too short");
                    frameTime += .11;
                    PilotTick(p, false);
                    Check(CurrentPhase == (gate == Phase.Calibration ? Phase.PreFatigue : Phase.Practice), "countdown end");
                }
                else
                {
                    frameTime+=10;
                    PilotTick(p,false);
                }
            }
            if (!HasPath)
            {
                Body("BodySampleNew",false);
                WriteFrame(Vector3.zero,Vector3.zero,float.NaN,float.NaN);
            }
        }
        CloseLogs();
        Check(CurrentPhase==Phase.Done && pilotFinished==40 && surveys==5 && rests==3 && confirmations==2, "counts");
        Debug.Log("PILOT40_SMOKE_PASSED "+sessionId);
    }
}
#endif
