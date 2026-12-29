using System;
using UnityEngine;

// Runs only on standalone Quest. The browser never sends raw levels or an arm command.
public partial class ElbowStudySession
{
    QuestStudyLink link;
    float nextStatus;
    string linkError;
    bool hadLink;

    [Serializable]
    sealed class Snapshot
    {
        public string task, segment, profile, build;
        public string boardId, boardIp, boardFw;
        public bool profileReady, guarded, draft, bench;
        public int electrodes;
        public float elbowZero, elbowRom;
        public bool outputLocked, shadowZone;
        public float shadowRamp;
        public int finished, total, nBlocks, sequence;
        public float bodyHz, handPercent;
        public bool handValid, fourValid, controllerValid;
        public string participant, phase, stance, condition, step, note, schedule, mode, direction, protocol;
        public int block, trial, count, output, target, level, t0, t1, p0, p1;
        public bool dry, paused, tracking, kit, calibration, zeroSet, romSet, manual;
        public float angle, length, width, radialMm, x, y, z, headZ, pathLength, elapsed, lastTime;
    }

    void StartMacPanel()
    {
        try { link = new QuestStudyLink(); }
        catch (Exception e) { linkError = e.Message; Debug.LogError(linkError); }
    }
    string PairingText()
    {
        if (link == null) return "Mac link unavailable: " + linkError;
        if (link.Connected) return pilot40 ? "Pilot 40   /   v0.4.0   /   No output\nConnected. Start on the Mac." : "Mac connected. Please wait for the experimenter.";
        return "Elbow Study   /   " + SystemInfo.deviceModel + "\nOpen the operator console and pair\n" + "Headset IP: " + link.Address;
    }
    void PauseRemote()
    {
        proto.StopCalibration();
        proto.EndReferencePulse();
        proto.Disarm();
        proto.RequestStop();
        if (!paused) OnStopPressed();
        FlushAll();
    }
    void UpdateMac(Vector3 hand,Vector3 head)
    {
        if (link==null) return;
        bool online=link.Connected;
        if (hadLink && !online && !paused) PauseRemote();
        hadLink=online;
        while (link.Read(out string cmd))
        {
            if (cmd=="stop") { PauseRemote(); while (link.Read(out _)) { } break; }
            if (!online || !Application.isFocused) continue;
            var parts=cmd.Split(':');
            if (parts.Length!=3 || parts[1]!=CurrentPhase.ToString() || parts[2]!=blockNumber.ToString()) continue;
            string action=parts[0];
            if (paused) { if (action=="resume") Resume(); continue; }
            if (CurrentPhase==Phase.Idle)
            {
                if (!action.StartsWith("start-") || !int.TryParse(action.Substring(6),out int id) || id<1 || id>9999) continue;
                participantNumber=id;
                proto.participantId=ParticipantId;
                SelectOrder();
                OpenLogs();
                if (link.LogStem==null) { panelMessage="Cannot open logs. Check storage."; continue; }
                LogEvent($"start {ParticipantId} {string.Join(">",order)} {string.Join(">",stanceOrder)} arm={stimulatedArm} dry={preview}");
                Continue();
                continue;
            }
            if (action=="next" && !pilot40) { Continue(); continue; }
            if (pilot40) continue; // No manual path release, current controls, or calibration overrides.
            if (action=="auto") { manualStart=!manualStart; LogEvent($"manual start {manualStart}"); continue; }
            if (action=="go") { if ((CurrentPhase==Phase.Practice || CurrentPhase==Phase.Task) && trialState==TrialState.Home) goRequested=true; continue; }
            if (CurrentPhase==Phase.Calibration)
            {
                if (action=="zero") SetZero();
                if (action=="rom") SetRom();
                if (action=="length") SetArmLength(hand);
                if (preview) continue;
                if (action.StartsWith("apply-levels-"))
                {
                    var lv=action.Substring(13).Split('-');
                    int cap=Mathf.Min(proto.hardCap,proto.calibrationMax);
                    if (lv.Length==4 &&
                        int.TryParse(lv[0],out int t0) && int.TryParse(lv[1],out int t1) &&
                        int.TryParse(lv[2],out int p0) && int.TryParse(lv[3],out int p1) &&
                        t0>0 && t0<t1 && t1<p0 && p0<p1 && p1<=cap)
                    {
                        proto.StopCalibration();
                        proto.tactileLow=t0;
                        proto.cueIntensity=t1;
                        proto.minIntensity=p0;
                        proto.maxIntensity=p1;
                        panelMessage=$"Thresholds synced: T {t0}/{t1}, D {p0}/{p1}.";
                        LogEvent($"thresholds synced {t0} {t1} {p0} {p1}");
                        if (!proto.manager.IsConnected) proto.RequestReconnect();
                    }
                    continue;
                }
                if (action=="connect") { proto.StopCalibration(); proto.ClearBodyCalibration(); armLength=0; proto.RequestReconnect(); }
                if (action=="cal-on" && !proto.Calibrating && proto.TrackingValid) proto.RequestCalibrationToggle();
                if (action=="cal-off") proto.StopCalibration();
                if (proto.Calibrating)
                {
                    if (action=="up") proto.RequestStep(1);
                    if (action=="down") proto.RequestStep(-1);
                    if (action=="drop") proto.RequestDrop();
                    int index=Array.IndexOf(new[]{"t-high","p-low","p-high","t-low"},action);
                    if (index>=0) proto.RequestSetLevel(index);
                }
            }
            if (CurrentPhase==Phase.DriftCheck && !preview)
            {
                if (action=="pulse") ReferencePulse();
                if (action.StartsWith("rate-") && int.TryParse(action.Substring(5),out int rating) && rating>=0 && rating<=10)
                    LogDriftRating(rating);
            }
        }
        if (Time.unscaledTime<nextStatus) return;
        nextStatus=Time.unscaledTime+0.08f;
        bool path=(CurrentPhase==Phase.Task || CurrentPhase==Phase.Practice) && trialIdx<trials.Count;
        SteeringProtocol.Trial t=path?trials[trialIdx]:default;
        Vector3 rel=hand-anchorHead;
        link.State=JsonUtility.ToJson(new Snapshot {
            outputLocked=proto.OutputLocked, shadowZone=ShadowZone, shadowRamp=ShadowZone?proto.SoftLimitRamp:0,
            build=Application.version, protocol=ProtocolName, profile=ProtocolName, nBlocks=pilot40?2:6,
            task=pilot40 ? (PilotContext.sequence > 0 ? PilotContext.Label : "") : "Ring",
            segment=pilot40 ? PilotContext.segment : "", sequence=pilot40 && path?t.sequence:0,
            finished=pilotFinished, total=pilot40?40:80, bodyHz=sampleHz, handPercent=handPercent,
            handValid=proto.HandValid, fourValid=proto.FourValid, controllerValid=PilotInputReady,
            participant=ParticipantId,phase=CurrentPhase.ToString(),stance=StanceName(),condition=ConditionName(),
            step=path?trialState.ToString():"",note=panelMessage,
            schedule=pilot40 ? "1-20 Standing: TA + Ring    /    21-40 Seated with back support: Ring + TA" : string.Join(" / ",stanceOrder)+"   "+string.Join(" > ",order),
            mode=proto.ModeName,block=blockNumber,trial=path?trialIdx+1:0,count=path?trials.Count:0,
            output=proto.OutputIntensity,target=proto.TargetIntensity,level=proto.CalibrationIntensity,
            t0=proto.tactileLow,t1=proto.cueIntensity,p0=proto.minIntensity,p1=proto.maxIntensity,
            dry=preview,paused=paused,manual=manualStart,tracking=proto.TrackingValid,kit=proto.manager.IsConnected,
            calibration=proto.Calibrating,zeroSet=proto.ZeroSet,romSet=proto.RomSet,
            angle=proto.Flexion,length=armLength,width=path?t.width*100:0,radialMm=path?track.Axis.Radial(hand)*1000:0,direction=path?(t.push?"Push":"Pull"):"",
            pathLength=path?track.Length*100:0,elapsed=path && trialState==TrialState.Running?runTime:0,lastTime=lastMt,
            x=Vector3.Dot(rel,anchorRight),y=rel.y,z=Vector3.Dot(rel,anchorFwd),headZ=Vector3.Dot(head-anchorHead,anchorFwd)
        });
    }
}
