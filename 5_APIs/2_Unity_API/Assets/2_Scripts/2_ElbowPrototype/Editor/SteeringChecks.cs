using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>Headless check via -executeMethod SteeringChecks.Run. No Play Mode or device needed.</summary>
public static class SteeringChecks
{
    private static void Require(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Steering check failed: " + label);
    }

    [MenuItem("eTactileKit/Quest 3/Check steering protocol")]
    public static void Run()
    {
        for (int id = 1; id <= 24; id++)
        {
            for (int block = 1; block <= 6; block++)
            {
                int stance = (block - 1) / 3;
                var items = SteeringProtocol.Schedule(id, stance, block, false);
                Require(items.Count == 12 && items.All(t => !t.practice), "12 formal trials");
                Require(items.SequenceEqual(SteeringProtocol.Schedule(id, stance, block, false)), "repeatable seed");
                Require(items.All(t => t.width == .04f) && items.Count(t => t.push) == 6, "six pushes, six pulls at 4 cm");
                var practice = SteeringProtocol.Schedule(id, stance, block, true);
                Require(practice.Count == 4 && practice.All(t => t.practice) && practice.Count(t => t.push) == 2 &&
                        practice.All(t => t.width == .04f), "practice balance");
            }
        }
        var pilot = Enumerable.Range(0, 2).SelectMany(stance =>
            SteeringProtocol.PilotTrials(stance, true, 0)
            .Concat(SteeringProtocol.PilotTrials(stance, false, 0))
            .Concat(SteeringProtocol.PilotTrials(stance, false, 1))).ToList();
        Require(pilot.Select(t => t.sequence).SequenceEqual(Enumerable.Range(1, 40)), "pilot sequence");
        Require(pilot.Count(t => t.practice) == 8 && pilot.Count(t => t.acquisition) == 20, "pilot practice");
        Require(string.Join(",",pilot.Where(t => !t.practice && t.withinSegment == 0).Select(t => t.Label)) ==
            "TA,Ring,Ring,TA", "pilot order");
        foreach (var segment in pilot.GroupBy(t => t.segment))
        {
            int half = segment.First().practice ? 1 : 4;
            Require(segment.Count(t => t.push) == half && segment.Count(t => !t.push) == half, "pilot balance");
        }
        var ring = SteeringTrack.Torus(SteeringProtocol.RingInnerDiameter, SteeringProtocol.RingThickness);
        try
        {
            float Radius(Vector3 v) => new Vector2(v.x, v.y).magnitude;
            Require(Mathf.Abs(ring.vertices.Min(Radius) - .025f) < 1e-6f &&
                    Mathf.Abs(ring.vertices.Max(Radius) - .035f) < 1e-6f, "actual aperture and rim");
            Require(Mathf.Abs(SteeringProtocol.RingInnerDiameter - SteeringProtocol.WireDiameter -
                              2 * SteeringProtocol.Tolerance) < 1e-6f, "ring and wire clearance");
        }
        finally { UnityEngine.Object.DestroyImmediate(ring); }
        Require(SteeringProtocol.NearFraction(0, .25f) == .5f &&
                SteeringProtocol.NearFraction(.25f, 0) == .5f &&
                SteeringProtocol.NearFraction(.1f, .1f) == 1f, "split time across halves");
        foreach (float reach in new[] { .45f, .65f, .85f })
            foreach (bool push in new[] { true, false })
                foreach (int rate in new[] { 72, 90, 120 })
                    CheckPath(reach, push, rate);

        var timeout = new SteeringProtocol.Interval(39.95, 40.05, 10, 30, true, .9f);
        Require(!timeout.completed && timeout.timedOut && timeout.end == 40, "late exit");
        var both = new SteeringProtocol.Interval(0, 1, .25, 30, true, .75f);
        Require(both.completed && both.end - both.start == .5, "same-frame entry and exit");
        var q = new VrQuestionnaire();
        q.Begin(true, true);
        Require(q.Values.Length == 1 && q.items[0].key == "arm_fatigue_now", "pre-task fatigue");
        q.Begin(false, true);
        Require(q.Values.Length == 5 && !q.Touched.Any(x => x) && q.items[4].key == "movement_worry", "block survey");
        q.UsePilotItems(true);
        q.Begin(false,true);
        Require(q.Values.Length == 2 && q.items[1].key == "shoulder_fatigue_now", "pilot survey");
        Debug.Log("STEERING_CHECKS_PASSED");
    }

    private static void CheckPath(float reach, bool push, int rate)
    {
        Vector3 forward = new Vector3(3, 0, 4).normalized;
        var points = SteeringProtocol.Path(new Vector3(1, 1, 1), forward, reach, .1f, push);
        var axis = new SteeringProtocol.Axis(points[0], points[1]);
        Require(Math.Abs(axis.Depth(points[1]) - .25) < 1e-6 && (Vector3.Dot(forward, axis.direction) > 0) == push, "path");
        Require(SteeringProtocol.MarkerRadius < SteeringProtocol.StagingOffset, "start outside timed region");
        Require(!axis.Crossing(points[1], points[0], .125f, out _), "ignore backward crossing");
        Require(Math.Abs(SteeringProtocol.FromNear(.05f, push) - (push ? .05f : .20f)) < 1e-6, "physical position");
        const float width = SteeringProtocol.Width;
        Vector3 At(double t) => points[0] + axis.direction * ((float)t * .20f - .023f) + Vector3.up * (width * .45f);
        Require(axis.Radial(At(.5)) < width / 2 && axis.Radial(At(.5) + Vector3.up * .01f) > width / 2, "clearance");
        double entry = double.NaN, duration = 0;
        for (int i = 1; i < rate * 2; i++)
        {
            double a = (i - 1.0) / rate, b = (double)i / rate;
            if (axis.Crossing(At(a), At(b), 0, out float enter)) entry = a + (b - a) * enter;
            if (double.IsNaN(entry)) continue;
            bool hit = axis.Crossing(At(a), At(b), SteeringProtocol.Length, out float exit);
            var dt = new SteeringProtocol.Interval(a, b, entry, 30, hit, exit);
            duration += dt.end - dt.start;
            if (dt.completed) break;
        }
        Require(Math.Abs(duration - 1.25) < 1e-5, "constant velocity timing in both directions");
    }
}
