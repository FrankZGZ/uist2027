using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>One source of truth for the design, independent of serialized Inspector overrides.</summary>
public static class SteeringProtocol
{
    public const float Length = 0.25f, Width = 0.04f;
    public const float WireDiameter = 0.01f, RingInnerDiameter = WireDiameter + Width;
    public const float RingThickness = 0.01f, Tolerance = Width * 0.5f;
    public const string Pilot = "pilot_dry_v3";
    public const int PilotVersion = 3;
    public const string PilotBuild = "0.4.0";
    public const string Task = "ring_wire_v1";
    public const float StagingOffset = 0.02f, MarkerRadius = 0.012f;

    public struct Trial
    {
        public float width => Width;
        public bool push, practice, acquisition;
        public int sequence, taskOrder, repetition, withinSegment;
        public string segment;
        public string Label => acquisition ? "TA" : "Ring";
    }

    // Stance 0 is Free, stance 1 is Wall. Practice combines two 2-trial mini-segments.
    public static List<Trial> PilotTrials(int stance, bool practice, int segmentIndex)
    {
        if ((uint)stance > 1 || (uint)segmentIndex > 1 || (practice && segmentIndex != 0))
            throw new ArgumentOutOfRangeException();
        int count = practice ? 4 : 8;
        var items = new List<Trial>(count);
        for (int i = 0; i < count; ++i)
        {
            int order = practice ? i / 2 : segmentIndex;
            int local = practice ? i % 2 : i;
            items.Add(new Trial {
                sequence = 20 * stance + (practice ? 0 : 4 + 8 * order) + i + 1,
                segment = (practice ? "P" : "S") + (2 * stance + order + 1),
                acquisition = order == stance, push = i % 2 == stance, practice = practice,
                taskOrder = order + 1, repetition = local / 2 + 1, withinSegment = local
            });
        }
        return items;
    }

    public static List<Trial> Schedule(int participant, int stanceIndex, int block, bool practice)
    {
        var rng = new System.Random(participant * 1000 + (practice ? 900 + stanceIndex : block));
        var trials = new List<Trial>();
        for (int rep = 0; rep < (practice ? 2 : 6); rep++)
            foreach (bool push in new[] { true, false })
                trials.Add(new Trial { push = push, practice = practice });
        for (int i = trials.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (trials[i], trials[j]) = (trials[j], trials[i]);
        }
        return trials;
    }

    // Reserve room for the far staging marker even when pulling. L changes placement only.
    public static float FarDepth(float length, float drop) =>
        Mathf.Sqrt(Mathf.Max(0, 0.95f * 0.95f * length * length - drop * drop)) - StagingOffset;

    public static Vector3[] Path(Vector3 shoulder, Vector3 forward, float length, float drop, bool push)
    {
        Vector3 far = shoulder + forward * FarDepth(length, drop) + Vector3.down * drop;
        Vector3 near = far - forward * Length;
        return push ? new[] { near, far } : new[] { far, near };
    }

    // Physical position on the same wire, measured away from the user in either direction.
    public static float FromNear(float depth, bool push) => push ? depth : Length - depth;

    // Split the clipped time interval at the physical midpoint, even during reversals.
    public static float NearFraction(float from, float to)
    {
        const float mid = Length / 2;
        if (from == to) return from < mid ? 1 : 0;
        return Mathf.Clamp01((mid - Mathf.Min(from, to)) / Mathf.Abs(to - from));
    }

    public readonly struct Interval
    {
        public readonly double start, end;
        public readonly float first, last;
        public readonly bool completed, timedOut;
        public Interval(double previous, double now, double entry, float timeout, bool crossed, float exit)
        {
            double span = now - previous;
            double deadline = entry + timeout;
            double finish = crossed ? previous + span * exit : double.PositiveInfinity;
            completed = finish <= deadline;
            timedOut = !completed && now >= deadline;
            start = Math.Max(previous, entry);
            end = Math.Min(now, Math.Min(deadline, finish));
            first = (float)((start - previous) / span);
            last = (float)((end - previous) / span);
        }
    }

    public readonly struct Axis
    {
        public readonly Vector3 origin, direction;
        public Axis(Vector3 start, Vector3 end)
        {
            origin = start;
            direction = (end - start).normalized;
        }

        public float Depth(Vector3 point) => Vector3.Dot(point - origin, direction);
        public float Radial(Vector3 point) => (point - origin - Depth(point) * direction).magnitude;

        // Forward crossings only. Interpolate on the same segment for both time and position.
        public bool Crossing(Vector3 a, Vector3 b, float plane, out float fraction)
        {
            float z0 = Depth(a), z1 = Depth(b);
            fraction = 0;
            if (!(z0 < plane && z1 >= plane)) return false;
            fraction = (plane - z0) / (z1 - z0);
            return true;
        }
    }
}
