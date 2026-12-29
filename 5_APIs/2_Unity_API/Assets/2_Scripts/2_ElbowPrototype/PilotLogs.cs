using System.IO;
using UnityEngine;
using Trial = SteeringProtocol.Trial;

public partial class ElbowStudySession
{
    private string sessionId;
    private const string PilotKeys = ",session_id,protocol_version,profile,anchor_id,segment_id,task_order";
    private const string PilotTrialKeys = ",sequence_no,trial_uid,trial_in_block_0,trial_in_segment_0,dir_rep_1";
    private const string PilotInputHeader = ",frame_index,body_sample_seq,elbow_valid,wrist_valid,four_valid," +
        "hand_source,hand_valid,hand_x,hand_y,hand_z,palm_valid,palm_x,palm_y,palm_z," +
        "spine_upper_valid,spine_upper_x,spine_upper_y,spine_upper_z,hips_valid,hips_x,hips_y,hips_z," +
        "opposite_shoulder_valid,opposite_shoulder_x,opposite_shoulder_y,opposite_shoulder_z," +
        "input_source,controller_position_valid,controller_rotation_valid,controller_x,controller_y,controller_z," +
        "controller_qx,controller_qy,controller_qz,controller_qw,soft_limit_active,soft_limit_ramp_01,output_locked";
    private const string PilotScoreHeader = ",gate_radius_m,path_clearance_m,entry_x_m,entry_y_m,entry_error_m," +
        "exit_x_m,exit_y_m,exit_error_m,target_hit,four_valid_s,end_reason";

    private void WriteKeys(StreamWriter log, bool taskColumn, bool trialColumns)
    {
        var t = PilotContext;
        bool segment = t.sequence != 0;
        log.Write($",{sessionId},{SteeringProtocol.PilotVersion},{SteeringProtocol.Pilot},");
        if (segment) log.Write($"A{stanceIdx+1},{t.segment},{t.taskOrder}");
        else log.Write(",,");
        if (taskColumn) log.Write(segment ? "," + t.Label : ",");
        if (!trialColumns) return;
        if (!HasPath) { log.Write(",,,,,"); return; }
        int index = t.practice ? trialIdx : pilotSegment * 8 + trialIdx;
        log.Write($",{t.sequence},T{t.sequence:00},{index},{t.withinSegment},{t.repetition}");
    }

    private static void WritePoint(StreamWriter log, Vector3? p, bool flag = true)
    {
        if (flag) log.Write(p.HasValue ? ",1" : ",0");
        if (!p.HasValue) { log.Write(",,,"); return; }
        var v = p.Value;
        log.Write(string.Format(Inv, ",{0:G9},{1:G9},{2:G9}", v.x, v.y, v.z));
    }

    // Evaluate only the timed portion of a formal path, including its clipped exit frame.
    private bool ShadowZone => pilot40 && CurrentPhase == Phase.Task && timedDelta > 0 &&
        !paused && PilotInputReady && proto.TrackingValid && proto.InZone;

    private void WritePilotInput()
    {
        WriteKeys(framesLog, true, true);
        framesLog.Write($",{Time.frameCount},{proto.BodySampleSeq},{(proto.ElbowPoint.HasValue ? 1 : 0)}," +
            $"{(proto.WristPoint.HasValue ? 1 : 0)},{(proto.FourValid ? 1 : 0)},{proto.HandSource}");
        WritePoint(framesLog, proto.HandPoint);
        WritePoint(framesLog, proto.PalmPoint);
        WritePoint(framesLog, proto.UpperSpine);
        WritePoint(framesLog, proto.Hips);
        WritePoint(framesLog, proto.OppositeShoulder);
        framesLog.Write($",{inputSource},{(inputPosValid ? 1 : 0)},{(inputRotValid ? 1 : 0)}");
        WritePoint(framesLog, inputPosValid ? inputPosition : (Vector3?)null, false);
        var q = inputRotation;
        framesLog.Write(inputRotValid ? string.Format(Inv, ",{0:G9},{1:G9},{2:G9},{3:G9}", q.x,q.y,q.z,q.w) : ",,,,");
        framesLog.Write(string.Format(Inv, ",{0},{1:G9},{2}", ShadowZone ? 1 : 0,
            ShadowZone ? proto.SoftLimitRamp : 0f, proto.OutputLocked ? 1 : 0));
    }

    private void WritePilotScore(Trial t, bool completed)
    {
        WriteKeys(trialsLog, false, true);
        trialsLog.Write(string.Format(Inv, ",{0:F3},{1:F3},{2:G9},{3:G9},{4:G9}",
            SteeringProtocol.Tolerance, RingValue(t, SteeringProtocol.Width), gateIn.x, gateIn.y, gateIn.magnitude));
        trialsLog.Write(completed ? string.Format(Inv, ",{0:G9},{1:G9},{2:G9}", gateOut.x, gateOut.y, gateOut.magnitude) : ",,,");
        trialsLog.Write(string.Format(Inv, ",{0},{1:F6},{2}", exitInside ? 1 : 0, fourValidTime, completed ? "exit" : "timeout"));
    }

    // A TA path has no wire. Missing contact measurements must never enter a mean as zeros.
    private static object RingValue(Trial t, object value) => t.acquisition ? null : value;
}
