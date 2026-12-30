using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using Footprint = AiBlockTask.Footprint;
using Me = AiMakeWay.Me;
using Way = AiMakeWay.Way;

// Getting out of the way of a robot driving at it (AiMakeWay, slice 6c), on made-up floors: no scene, no physics. When it
// is in the way, which way it goes, and both robots stepped through to the end. The real robots: AiAllySessionValidation.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiMakeWayValidation.RunBatchValidate -quit
public static class AiMakeWayValidation
{
    private const string Title = "Validate AI Make Way";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Make Way", false, 69)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    // 654V_v3's numbers, near enough.
    private static readonly AiPurePursuit.Drive V3 = new AiPurePursuit.Drive
        { topSpeed = 17.4f, halfTrack = 1.3f, pivotRate = 0.42f, movingRate = 0.16f, lateralGrip = 4.9f };
    private static Vector2 V(float x, float y) => new Vector2(x, y);
    private static Footprint Robot(Vector2 at, Vector2 facing) => new Footprint { Middle = at, Forward = facing.normalized, Ahead = 2.3f, Behind = 2.3f, Side = 1.8f };
    private static Me At(Vector2 at, Vector2 facing, AiNavGrid grid = null, float speed = 0f) => new Me { Body = Robot(at, facing), Drive = V3, Grid = grid, Speed = speed };
    private static readonly Footprint[] Nobody = new Footprint[0];

    private static AiNavGrid Floor(params (Vector2 min, Vector2 max)[] solid)
    {
        var grid = new AiNavGrid(V(-18f, -18f), V(18f, 18f), 0.5f);
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
                foreach ((Vector2 min, Vector2 max) in solid)
                {
                    Vector2 c = grid.CellCentre(x, z);
                    if (c.x >= min.x && c.x <= max.x && c.y >= min.y && c.y <= max.y) grid.SetSolid(x, z, true);
                }
        grid.Inflate(2.2f);
        return grid;
    }

    private sealed class Ran { public float Gap = float.PositiveInfinity, Moved, Seconds; public int Times, Turns; public bool Over; public Vector2 End; public string First = "stay";
        public override string ToString() => $"{First}, least gap {Gap:F2}, moved {Moved:F1}, {Times} times, {Turns} changes, {Seconds:F1} s"; }

    // Both stepped through at 100 Hz: the other straight on at `velocity`, this one as told.
    private static Ran Play(Me me, Footprint other, Vector2 velocity, float seconds = 3f, params Footprint[] others)
    {
        var way = new AiMakeWay();
        var ran = new Ran();
        Vector2 from = me.Body.Middle;
        Way last = default;
        float told = 0f, braking = 0f;
        for (float t = 0f; t < seconds; t += 0.01f)
        {
            bool making = way.Look(me, other, velocity, others, others.Length, t);
            Way going = making ? way.Going : default;
            if (making) ran.Seconds += 0.01f;
            if (going.Any && !last.Any && ran.First == "stay") ran.First = going.ToString();
            if (!going.Same(last)) ran.Turns++;
            last = going;
            // As v3 answers its sticks: slow to turn, quick to go, slow to stop (traced 12-29).
            float throttle = making ? way.Throttle : 0f, turn = making ? way.Turn : 0f;
            told = Mathf.MoveTowards(told, throttle * AiMakeWay.MostSpeed, 43f * 0.01f);
            if (throttle == 0f) braking += 0.01f; else braking = 0f;
            if (throttle != 0f) me.Speed = Mathf.MoveTowards(me.Speed, told, 43f * 0.01f);
            else if (braking > 0.12f) me.Speed = Mathf.MoveTowards(me.Speed, 0f, 14f * 0.01f);
            // It spins up over 0.3 s, and let go it turns on for as long.
            me.YawRate = Mathf.MoveTowards(me.YawRate, turn * 5.6f, 20f * 0.01f);
            float yaw = -me.YawRate * 0.01f;
            me.Body.Forward = V(me.Body.Forward.x * Mathf.Cos(yaw) - me.Body.Forward.y * Mathf.Sin(yaw), me.Body.Forward.x * Mathf.Sin(yaw) + me.Body.Forward.y * Mathf.Cos(yaw));
            me.Body.Middle += me.Body.Forward * (me.Speed * 0.01f);
            other.Middle += velocity * 0.01f;
            ran.Gap = Mathf.Min(ran.Gap, AiBlockTask.Gap(me.Body, other));
        }
        ran.Moved = (me.Body.Middle - from).magnitude;
        ran.Times = way.Times;
        ran.Over = !way.Moving;
        ran.End = me.Body.Middle;
        return ran;
    }

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Vector2 north = Vector2.up, east = Vector2.right;
        void Row(string what, Ran r) => table.Append($"\n{what}: {r}");

        // --- When it is in the way ---
        Me still = At(V(0f, 0f), north);
        bool In(Me me, Vector2 at, Vector2 velocity) => AiMakeWay.InTheWay(me, Robot(at, velocity.sqrMagnitude > 0f ? velocity : east), velocity);
        checks.That(In(still, V(-10f, 0f), east * 8f), "driven at from 10 units off at 8 a second: in the way");
        checks.That(!In(still, V(-17f, 0f), east * 8f), "...from 17 units off: not yet");
        checks.That(!In(still, V(-5f, 0f), Vector2.zero) && !In(still, V(-5f, 0f), east), "one parked beside it, or creeping, is not coming");
        checks.That(!In(still, V(-5f, 0f), -east * 8f) && !In(still, V(-4.8f, 0f), north * 8f), "nor is one driving away, or past it");
        checks.That(!In(still, V(-8f, 5f), east * 8f), "nor one whose way goes by in front of it");
        checks.That(In(still, V(-4.1f, 0f), east * 3f) && !In(still, V(-4.1f, 0f), -east * 3f), "touching: pushed on it is in the way, and let go it is not");
        checks.That(!In(At(V(0f, 0f), north, null, 14f), V(-12f, 0f), east * 8f) && In(At(V(0f, 0f), north, null, 14f), V(-5f, 0f), east * 12f),
            "driving on out of the other's way in time, it is not in the way; too late for that, it is");
        AiNavGrid between = Floor((V(-5f, -1f), V(-4f, 1f)));
        checks.That(!In(At(V(0f, 0f), north, between), V(-9f, 0f), east * 8f), "with a goal between the two, it is not in the way");
        checks.That(AiMakeWay.GoingTo(V(5f, 0f), north, 0f, 0f) == V(5f, 0f) && AiMakeWay.GoingTo(V(0.5f, 0f), north, 1f, 1f).y > AiMakeWay.Coming &&
                    AiMakeWay.GoingTo(V(0.5f, 0f), north, -1f, -1f).y < -AiMakeWay.Coming && AiMakeWay.GoingTo(Vector2.zero, north, 1f, -1f) == Vector2.zero &&
                    AiMakeWay.GoingTo(Vector2.zero, north, 0.1f, 0.1f) == Vector2.zero,
            "a robot goes the way it moves; held up, the way its sticks push it; turning on the spot or let go, nowhere");

        // --- Which way, and both stepped through ---
        AiNavGrid open = Floor();
        Ran r = Play(At(V(0f, 0f), north, open), Robot(V(-12f, 1f), east), east * 8f);
        Row("driven at from the side, a little ahead of its middle", r);
        checks.That(r.First == "backwards" && r.Gap > 0f && r.Times == 1 && r.Over, $"driven at from the side, ahead of its middle: straight back, not touched, once ({r})");
        r = Play(At(V(0f, 0f), north, open), Robot(V(-12f, -1f), east), east * 8f);
        checks.That(r.First == "forwards" && r.Gap > 0f && r.Times == 1, $"...behind its middle: straight forwards ({r})");
        checks.That(r.Moved < 6.5f, $"...and no further than it must ({r.Moved:F1} of the 3 to 4 it takes)");
        r = Play(At(V(0f, 0f), north, open), Robot(V(-17f, 0f), east), east * 14f);
        Row("the same at 14 a second", r);
        checks.That(r.Gap > 0f, $"driven at from the side at 14 a second: not touched ({r})");
        r = Play(At(V(0f, 0f), north, open), Robot(V(-9f, 0f), east), east * 14f);
        Row("...from too near", r);
        checks.That(r.Turns <= 3 && r.Moved > 2f, $"from too near to get clear it still goes, one way ({r})");
        r = Play(At(V(0f, 0f), north, open), Robot(V(-4.2f, 0f), east), east * 3f);
        Row("from touching", r);
        checks.That(r.First.EndsWith("wards") && r.Turns <= 3 && r.Moved > 4.4f, $"pushed on from touching, it goes, one way, until it is clear ({r})");
        r = Play(At(V(0f, 0f), -east, open), Robot(V(-14f, 0f), east), east * 8f);
        Row("nose to nose", r);
        checks.That(r.Gap > 0f && r.Turns <= 6, $"driven at nose to nose: not touched, and it does not dither ({r})");
        r = Play(At(V(0f, 0f), north, open), Robot(V(-12f, 3.4f), east), east * 8f);
        checks.That(r.First == "backwards" && r.Moved < 5f && r.Gap > 0f, $"clipped at a corner it only goes a little ({r})");

        // --- What it may not go into ---
        AiNavGrid behind = Floor((V(-2f, -7f), V(2f, -5f)));
        r = Play(At(V(0f, 0f), north, behind), Robot(V(-12f, 1f), east), east * 8f);
        Row("a goal behind it", r);
        checks.That(r.First != "backwards" && r.Gap > 0f && !behind.IsBlocked(r.End), $"a goal behind it, where it would go: another way, and not touched ({r})");
        Footprint third = Robot(V(0f, -5.2f), north);
        r = Play(At(V(0f, 0f), north, open), Robot(V(-12f, 1f), east), east * 8f, 3f, third);
        Row("a third robot behind it", r);
        checks.That(r.First != "backwards" && r.Gap > 0f, $"another robot there: the same ({r})");
        AiNavGrid boxed = Floor((V(-3f, 4f), V(3f, 5f)), (V(-3f, -5f), V(3f, -4f)));
        r = Play(At(V(0f, 0f), north, boxed), Robot(V(-12f, 0f), east), east * 8f, 1.2f);
        checks.That(r.Moved < 1.2f, $"goals at its nose and tail: it stays ({r})");

        // --- When it ends ---
        var way = new AiMakeWay();
        Me me = At(V(0f, 0f), north, open);
        Footprint coming = Robot(V(-8f, 1f), east);
        checks.That(!way.Look(me, coming, east * 8f, Nobody, 0, 0f) && !way.Look(me, coming, east * 8f, Nobody, 0, AiMakeWay.ReactSeconds * 0.5f) &&
                    way.Look(me, coming, east * 8f, Nobody, 0, AiMakeWay.ReactSeconds + 0.01f), $"it goes once the other has been coming for {AiMakeWay.ReactSeconds} s");
        var glance = new AiMakeWay();
        glance.Look(me, coming, east * 8f, Nobody, 0, 0f);
        glance.Look(me, coming, Vector2.zero, Nobody, 0, 0.05f);
        checks.That(!glance.Look(me, coming, east * 8f, Nobody, 0, 0.12f), "...on end: one turning past does not send it off");
        me.Body.Middle = V(0f, -5f);
        checks.That(way.Look(me, coming, east * 8f, Nobody, 0, 0.5f) && !way.Going.Any, "out of the way it waits, while the other would still hit where it stood");
        checks.That(!way.Look(me, Robot(V(8f, 1f), east), east * 8f, Nobody, 0, 0.9f) && !way.Moving, "...and is done once that one is past");
        me.Body.Middle = V(0f, 0f);
        way.Look(me, coming, east * 8f, Nobody, 0, 1f);
        checks.That(!way.Look(me, coming, east * 8f, Nobody, 0, 0.9f + AiMakeWay.RestSeconds - 0.05f), $"not again within {AiMakeWay.RestSeconds} s");
        way.Look(me, coming, east * 8f, Nobody, 0, 2f);
        checks.That(way.Look(me, coming, east * 8f, Nobody, 0, 2.2f) && way.Look(me, coming, east * 8f, Nobody, 0, 2.2f + AiMakeWay.MostSeconds - 0.05f) &&
                    !way.Look(me, coming, east * 8f, Nobody, 0, 2.2f + AiMakeWay.MostSeconds + 0.05f), $"after that it may, and for {AiMakeWay.MostSeconds} s at the most");
        return checks.Report(Title, table.ToString());
    }
}
