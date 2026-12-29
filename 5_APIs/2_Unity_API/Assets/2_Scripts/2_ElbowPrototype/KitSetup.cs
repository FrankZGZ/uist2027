#if TA_RING_KIT_SETUP
using System;
using UnityEngine;

// Separate APK, same body capture, transport and calibration definitions.
// No path scheduler. A baseline or saved settings can never issue an output.
public partial class ElbowStudySession
{
    const string SetupProtocol = "kit_setup_v1";
    private int editLevel;
    private bool editing, verified;
    private float nextKitCheck, requestUntil;
    private bool WaitingForBench => requestUntil > Time.unscaledTime;
    private bool KitOnline => verified && proto.manager.IsConnected;
    private bool HasGuard => KitOnline && proto.manager.SetupBoard?.expiryGuard == true &&
        proto.manager.SetupBoard?.fw == "1.1-guard1";

    private void HaltSetup()
    {
        requestUntil = 0;
        editing = false;
        editLevel = 0;
        proto.OutputLocked = true;
        proto.StopCalibration();
        proto.EndReferencePulse();
        proto.Disarm();
        if (proto.manager.IsConnected) proto.manager.SendOff();
    }

    private void ReleaseBoard()
    {
        HaltSetup();
        verified = false;
        proto.manager.DisconnectDevice();
    }

    private void ConnectSetup()
    {
        ReleaseBoard();
        var m = proto.manager;
        if (!m.SetupReady) { panelMessage = "Electrode map unavailable."; return; }
        try
        {
            m.ConnectDevice();
            if (m.IsConnected)
            {
                m.SendOff();
                verified = m.CheckSetupLink(true);
            }
        }
        catch (Exception e) { Debug.LogWarning("Setup connection: " + e.Message); }
        if (!verified) ReleaseBoard();
        panelMessage = verified ? "Board linked. Zero command sent." : "Check the board, Wi-Fi and host availability.";
        nextKitCheck = Time.unscaledTime + 1;
    }

    private void SetupAction(string cmd, Vector3 hand)
    {
        if (cmd == "stop") { HaltSetup(); paused = true; panelMessage = "Stopped."; return; }
        if (cmd == "release") { ReleaseBoard(); panelMessage = "Board disconnected."; return; }
        if (cmd == "cal-off") { HaltSetup(); panelMessage = "Output locked."; return; }
        if (paused) { if (cmd == "resume") { HaltSetup(); paused=false; panelMessage=""; } return; }
        if (cmd == "connect" && !KitOnline && !editing && !WaitingForBench && proto.OutputLocked) { ConnectSetup(); return; }
        if (cmd == "drop")
        {
            editLevel = 0;
            if (proto.Calibrating || WaitingForBench) HaltSetup();
            return;
        }
        if (!proto.Calibrating && !WaitingForBench)
        {
            if (cmd == "zero" && proto.TrackingValid) { proto.ClearBodyCalibration(); SetZero(); return; }
            if (cmd == "rom" && proto.TrackingValid && proto.ZeroSet) { SetRom(); return; }
            if (cmd == "length" && proto.TrackingValid && PilotInputReady) { SetArmLength(hand); return; }
            if (cmd == "edit" && !editing && proto.OutputLocked)
            {
                HaltSetup();
                editing=true;
                panelMessage="Editing settings only. No stimulation.";
                return;
            }
            // Bench request is unavailable with the original hold-last-pattern firmware.
            // Never authorize remotely. A new local approval is needed after any stop.
            if (cmd == "bench-request" && HasGuard && !editing && proto.OutputLocked && proto.TrackingValid && PilotInputReady)
            {
                HaltSetup();
                requestUntil = Time.unscaledTime + 10;
                panelMessage = "Bench only. Awaiting local confirmation.";
                return;
            }
        }
        if (!editing && !proto.Calibrating) return;
        int dir = cmd == "up" ? 1 : cmd == "down" ? -1 : 0;
        int slot = Array.IndexOf(new[]{"t-high","p-low","p-high","t-low"},cmd);
        if (editing)
        {
            if (dir != 0) editLevel=Mathf.Clamp(editLevel+dir*proto.calibrationStep,0,
                Mathf.Min(proto.hardCap,proto.calibrationMax));
            if (slot >= 0) { proto.StoreSetting(slot,editLevel); panelMessage="Slot updated. No stimulation."; }
            return;
        }
        if (!HasGuard || !proto.TrackingValid || !PilotInputReady || proto.OutputLocked)
        { HaltSetup(); return; }
        if (dir!=0) proto.RequestStep(dir);
        if (slot>=0) proto.RequestSetLevel(slot);
    }

    private void UpdateKitSetup(Vector3 hand)
    {
        if (link == null) return;
        ReadPilotInput(proto.leftArm ? rig.leftHandAnchor : rig.rightHandAnchor);
        bool online=link.Connected;
        if (hadLink && !online)
        {
            ReleaseBoard();
            panelMessage = "Mac disconnected. Board released.";
            paused=true;
        }
        hadLink=online;
        if (verified && (!proto.manager.IsConnected || Time.unscaledTime >= nextKitCheck))
        {
            nextKitCheck=Time.unscaledTime+1;
            if (!proto.manager.CheckSetupLink(proto.OutputLocked && !proto.Calibrating && !WaitingForBench))
            {
                ReleaseBoard(); paused=true;
                panelMessage="Board connection lost. Reconnect manually.";
            }
        }
        if (WaitingForBench || proto.Calibrating || !proto.OutputLocked)
        {
            if (!Application.isFocused || paused || !online || !HasGuard || !proto.TrackingValid ||
                !PilotInputReady || (!WaitingForBench && !proto.Calibrating))
            { HaltSetup(); panelMessage="Output locked. Check tracking and links."; }
            else if (WaitingForBench && OVRInput.GetDown(OVRInput.RawButton.A,OVRInput.Controller.RTouch))
            {
                requestUntil=0;
                proto.OutputLocked=false;
                proto.StartCalibration();
                if (!proto.Calibrating) HaltSetup();
                panelMessage=proto.Calibrating ? "Bench calibration. B stops." : "Calibration unavailable.";
            }
        }
        if (requestUntil>0 && !WaitingForBench) { HaltSetup(); panelMessage="Request expired."; }
        while (link.Read(out string command))
        {
            if (command=="stop") { SetupAction("stop",hand); while(link.Read(out _)) {} break; }
            if (!online) continue;
            var parts=command.Split(':');
            if (parts.Length==3 && parts[1]=="Calibration" && parts[2]=="0" &&
                (Application.isFocused || parts[0]=="release" || parts[0]=="cal-off" || parts[0]=="drop"))
                SetupAction(parts[0],hand);
        }
        if (Time.unscaledTime<nextStatus) return;
        nextStatus=Time.unscaledTime+.08f;
        var board=KitOnline ? proto.manager.SetupBoard : null;
        link.State=JsonUtility.ToJson(new Snapshot {
            phase="Calibration", participant=ParticipantId, block=0, protocol=SetupProtocol, profile=SetupProtocol,
            build=Application.version, dry=proto.OutputLocked, outputLocked=proto.OutputLocked,
            kit=KitOnline,boardId=board?.id??"",boardIp=board?.ip??"",boardFw=board?.fw??"",
            guarded=HasGuard, profileReady=proto.manager.SetupReady, electrodes=KitOnline?proto.manager.ElectrodeCount:0,
            paused=paused, draft=editing, bench=WaitingForBench, tracking=proto.TrackingValid, controllerValid=PilotInputReady,
            calibration=proto.Calibrating, output=proto.OutputIntensity, target=proto.TargetIntensity,
            level=editing?editLevel:proto.CalibrationIntensity, t0=proto.tactileLow,t1=proto.cueIntensity,
            p0=proto.minIntensity,p1=proto.maxIntensity,angle=proto.TrackingValid?proto.Flexion:0,
            zeroSet=proto.ZeroSet,romSet=proto.RomSet,elbowZero=proto.zeroOffsetDeg,elbowRom=proto.romMaxDeg,
            length=armLength,note=panelMessage
        });
    }

    private string KitSetupText()
    {
        if (link == null || !link.Connected) return PairingText();
        if (WaitingForBench) return "TEST LOAD ONLY\nNo electrodes on a person.\nA to confirm bench calibration. B to cancel.";
        string board=KitOnline?"604FE0 connected":"Board offline";
        string mode=proto.Calibrating?"BENCH CALIBRATION":paused?"STOPPED    /    OUTPUT LOCKED":"OUTPUT LOCKED";
        return $"<size=48>Kit setup</size>\n{board}    /    {mode}\n\n"+
            (proto.TrackingValid?$"Right elbow   {proto.Flexion:F1} degrees":"Check arm tracking")+
            $"\nT   {proto.tactileLow} / {proto.cueIntensity}       D   {proto.minIntensity} / {proto.maxIntensity}\n"+
            "Adjust on the Mac.    B stops.\n"+panelMessage;
    }
}
#endif
