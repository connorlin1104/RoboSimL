using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// The Driving skill knob (AiDriver.drivingSkill, slice 7b of Docs/Autonomous-Opponents.md) on the full field: a Play
// session on SampleScene with the test AI robot.
//
//   1. Trips. The same seven at 1, 0.5 and the least: slower each time, never over the cap, always arriving, and by
//      about as much as the tasks reckon (AiDriver.RouteShare). Set to 0 in code it still drives, as at the least.
//   2. Not slowed. Backing off as the block task does (GG17), and pushing: well over the cap at the least skill.
//      (AiPinSessionValidation.RunBatchSlow times the backing off against the 3-count.)
//   3. Prices. Standing still, the goal, Toggle and load tasks each reckon a longer trip at the least skill.
//      (The block's is in AiAggressionSessionValidation, which has an opponent to block.)
//   4. The Midfield. A long drive from it at the end of a match, at the least skill: it sets off early enough for the
//      slower drive, and is in at the buzzer.
//
// Usage: Unity -batchmode -projectPath . -executeMethod AiDrivingSessionValidation.RunBatch
//        -aiPlayOut <file> [-aiPlayFailFast]   (editor closed; no -quit: the session exits itself)
[InitializeOnLoad]
public static class AiDrivingSessionValidation
{
    private const string Name = "AiDrivingSessionValidation";
    private const float TripSeconds = 20f;
    private const float OverCap = 1.15f;        // of the cap: a turn swings the chassis a little faster than its wheels roll
    private const float ReckonedWithin = 0.12f; // the same trips vary about 8% from one go to the next
    private const float Unslowed = 1.5f;        // times the cap that show there is no cap

    // Parts of the field's width and depth. A ring round the goals, clear of the player's parked robot.
    private static readonly Vector2[] Ring =
    {
        new Vector2(0.2f, 0.2f), new Vector2(0.35f, 0.25f), new Vector2(0.75f, 0.2f), new Vector2(0.7f, 0.8f),
        new Vector2(0.55f, 0.75f), new Vector2(0.2f, 0.75f), new Vector2(0.25f, 0.4f),
    };

    static AiDrivingSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 900);

    public static void RunBatch()
    {
        StartAiSession(Name, RoboSimPaths.MainScene);
        Begin(Name);
    }

    private sealed class Went { public float Seconds, Top; public bool AllArrived = true; }

    private static Vector2 Spot(Vector2 part)
    {
        RobotSpawner.TryGetFieldInterior(out float x0, out float x1, out float z0, out float z1);
        return new Vector2(Mathf.Lerp(x0, x1, part.x), Mathf.Lerp(z0, z1, part.y));
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;   // a frame is 1/30 s of game however quick this machine is: quicker than real time
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        GameObject robot = Object.FindObjectsByType<AiDriver>(FindObjectsSortMode.None).Select(d => d.gameObject).FirstOrDefault();
        AiChooser chooser = robot != null ? robot.GetComponent<AiChooser>() : null;
        MatchClock clock = Object.FindAnyObjectByType<MatchClock>();
        FieldLayout.TryBuild(out FieldLayout layout);
        Claim(chooser != null && clock != null && layout != null, "found the AI robot, its chooser, the clock and the field");
        if (chooser == null || clock == null || layout == null) yield break;
        var bot = new BlockPlay.Bot("robot", robot);
        AiDriver driver = bot.Driver;
        ArticulationBody body = bot.Motor.GetComponent<ArticulationBody>();
        float topSpeed = bot.Motor.Tuning.topSpeed;
        Claim(driver.drivingSkill == 1f, $"a robot drives at full skill unless told otherwise ({driver.drivingSkill})");

        // --- 1. Trips ---------------------------------------------------------------------------
        Doing = "trips";
        foreach (object _ in Round(driver, body, new Went())) yield return null;   // knocks what is in the way out of it
        var full = new Went();
        foreach (object _ in Round(driver, body, full)) yield return null;
        Claim(full.AllArrived && full.Top > 0.6f * topSpeed, $"at 1 it got everywhere, in {full.Seconds:F1} s, {full.Top:F1} units/s at the most");
        float before = full.Seconds;
        foreach (float skill in new[] { 0.5f, AiDriver.LeastSkill })
        {
            driver.drivingSkill = skill;
            var went = new Went();
            foreach (object _ in Round(driver, body, went)) yield return null;
            float cap = skill * topSpeed, kept = full.Seconds / went.Seconds;
            Claim(went.AllArrived && went.Top <= cap * OverCap, $"at {skill} it got everywhere, {went.Top:F1} units/s at the most (the cap {cap:F1})");
            Claim(went.Seconds > before, $"...and took longer: {went.Seconds:F1} s, after {before:F1}");
            Claim(Mathf.Abs(kept - AiDriver.RouteShare(skill)) <= ReckonedWithin,
                $"...by about what the tasks reckon: {kept:F2} of its speed kept, reckoned {AiDriver.RouteShare(skill):F2}");
            before = went.Seconds;
        }

        driver.drivingSkill = 0f;
        var none = new Went();
        foreach (object _ in Trip(driver, body, Ring[0], none)) yield return null;
        Claim(none.AllArrived && none.Top > 0.5f * AiDriver.LeastSkill * topSpeed, $"set to 0 in code, it still drives, as at the least ({none.Top:F1} units/s at the most, {none.Seconds:F1} s)");

        // --- 2. Not slowed ----------------------------------------------------------------------
        Doing = "not slowed";
        driver.drivingSkill = AiDriver.LeastSkill;
        float least = AiDriver.LeastSkill * topSpeed;
        float backOff = robot.GetComponent<AiBlockTask>().backOffSpeed;
        foreach ((string what, float sign, float speed) in new[] { ("backing off", -1f, backOff), ("pushing", 1f, 20f) })
        {
            foreach (object _ in BlockPlay.Place(bot, Spot(Ring[1]), Vector2.right * sign)) yield return null;
            Vector2 to = bot.Position + bot.Forward * (sign * 12f);
            float t0 = Time.time, top = 0f;
            driver.Reach(new Vector2(0f, sign * 0.01f), new Vector3(to.x, 0f, to.y), speed);
            while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 6f)
            {
                top = Mathf.Max(top, body.linearVelocity.magnitude);
                yield return null;
            }
            driver.Stop();
            Claim(top > least * Unslowed, $"{what} is not slowed: {top:F1} units/s at the least skill, whose routes are capped at {least:F1}");
        }

        // --- 3. Prices --------------------------------------------------------------------------
        Doing = "prices";
        foreach (object _ in BlockPlay.Place(bot, Spot(Ring[0]), Vector2.right)) yield return null;
        foreach ((string what, AiChooser.ITask task) in new (string, AiChooser.ITask)[]
                 { ("goal", robot.GetComponent<AiGoalTask>()), ("Toggle", robot.GetComponent<AiToggleTask>()), ("load", robot.GetComponent<AiLoadTask>()) })
        {
            driver.drivingSkill = 1f;
            AiChooser.Offer quick = task.Price();
            driver.drivingSkill = AiDriver.LeastSkill;
            AiChooser.Offer slow = task.Price();
            Claim(quick.Any && slow.Any && slow.Seconds > quick.Seconds + 0.2f, $"the {what} task reckons longer at the least skill ({quick}; {slow})");
        }

        // --- 4. The Midfield --------------------------------------------------------------------
        Doing = "the Midfield";
        Vector2 spot = AiChooser.ParkSpotFor(layout.Centre, driver.Position, chooser.parkDepth);
        AiNavGrid grid = driver.PricedGrid();
        var flood = new float[grid.Width * grid.Height];
        grid.Flood(driver.Position, flood);
        float units = grid.CostTo(flood, spot);
        float reckoned = units / (chooser.routeSpeed * AiDriver.RouteShare(AiDriver.LeastSkill)), atFull = units / chooser.routeSpeed;
        var inside = new List<RobotAlliance>();
        RobotAlliance self = robot.GetComponent<RobotAlliance>();
        layout.RobotsInMidfield(inside);
        bool inAtStart = inside.Contains(self), inAtBuzzer = false;
        // Time to set off now for a drive as slow as this one's, and not yet for one at full skill.
        clock.StartMatch(chooser.arriveWith + (reckoned + atFull) / 2f + 0.5f);
        chooser.Begin();
        while (clock.State == MatchClock.Phase.Running)
        {
            layout.RobotsInMidfield(inside);
            inAtBuzzer = inside.Contains(self);
            yield return null;
        }
        Claim(!inAtStart && inAtBuzzer, $"{units:F0} units from the Midfield at the least skill, it was in it at the buzzer (in at the start {inAtStart}, at the buzzer {inAtBuzzer})");
        Claim(Mathf.Abs(chooser.ParkSecondsEstimate - reckoned) < 0.25f * (reckoned - atFull),
            $"...having reckoned the drive as slow as it is: {chooser.ParkSecondsEstimate:F1} s (due {reckoned:F1}; at full skill {atFull:F1}), " +
            $"setting off with {chooser.ParkStartedWith:F1} left");
    }

    // Once round the ring.
    private static IEnumerable Round(AiDriver driver, ArticulationBody body, Went into)
    {
        foreach (Vector2 part in Ring)
            foreach (object _ in Trip(driver, body, part, into)) yield return null;
    }

    private static IEnumerable Trip(AiDriver driver, ArticulationBody body, Vector2 part, Went into)
    {
        Vector2 to = Spot(part);
        float t0 = Time.time;
        driver.DriveTo(new Vector3(to.x, 0f, to.y));
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < TripSeconds)
        {
            into.Top = Mathf.Max(into.Top, body.linearVelocity.magnitude);
            yield return null;
        }
        into.Seconds += Time.time - t0;
        if (driver.State == AiDriver.DriveState.Arrived) yield break;
        into.AllArrived = false;
        Note($"at {driver.drivingSkill}: ended {driver.State} on the way to ({to.x:F1}, {to.y:F1})");
    }
}
