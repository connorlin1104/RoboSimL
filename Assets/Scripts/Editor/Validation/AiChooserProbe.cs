using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// Slice 3g of Docs/Autonomous-Opponents.md, the part measured first: what the chooser has to work with.
// A PROBE. It measures, and claims nothing about the game (only that it found what it measures with). Not
// in validate-all.
//
// The test AI robot, blue, idle at its spawn; the player's robot parked at its own.
//
//   1. PRICES. Each task's Price, PriceCalls times from where the robot stands: what it offers, and how long
//      asking takes (the chooser asks all four every lookEvery seconds, on the phone too).
//   2. THE MIDFIELD. The drive from the spawn to where the chooser parks: the route over routeSpeed, the
//      chooser's estimate, against the seconds it took; and whether it ended in the Midfield (SC6).
//   3. A MATCH. The chooser plays MatchSeconds on the match clock: what it chose and when, how long its looks
//      took, when it set off for the Midfield and whether it was there at the buzzer.
//
//   Unity -batchmode -projectPath . -executeMethod AiChooserProbe.RunBatch [-aiPlayOut <file>]       (LiteScene)
//   Unity -batchmode -projectPath . -executeMethod AiChooserProbe.RunBatchFull [-aiPlayOut <file>]   (SampleScene)
//
// The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiChooserProbe
{
    private const string Name = "AiChooserProbe";
    private const int PriceCalls = 10;
    private const float DriveSeconds = 30f;
    private const float MatchSeconds = 75f;

    static AiChooserProbe() => Register(Name, Session, () => RestoreSelectedModel(Name), 1200);

    public static void RunBatch()
    {
        StartAiSession(Name);
        Begin(Name);
    }

    public static void RunBatchFull()
    {
        StartAiSession(Name, RoboSimPaths.MainScene);
        Begin(Name);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController ai = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None)
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        AiChooser chooser = ai != null ? ai.GetComponentInParent<AiChooser>() : null;
        AiDriver driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        Claim(chooser != null && driver != null && board != null, "an AI robot with a chooser and a driver, and a scoreboard");
        if (chooser == null || driver == null || board == null) yield break;
        Note($"scene {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}; the AI robot is {RobotAlliance.Of(ai)}, " +
             $"at ({driver.Position.x:F1}, {driver.Position.y:F1})");

        // --- 1. Prices --------------------------------------------------------------------------------
        Doing = "prices";
        GameObject robot = chooser.gameObject;
        AiChooser.ITask[] tasks =
        {
            robot.GetComponent<AiGoalTask>(), robot.GetComponent<AiToggleTask>(), robot.GetComponent<AiLoadTask>(), robot.GetComponent<AiBlockTask>(),
        };
        var watch = new Stopwatch();
        float all = 0f;
        for (int i = 0; i < tasks.Length; i++)
        {
            float most = 0f, total = 0f;
            AiChooser.Offer offer = default;
            for (int k = 0; k < PriceCalls; k++)
            {
                watch.Restart();
                offer = tasks[i].Price();
                watch.Stop();
                float ms = (float)watch.Elapsed.TotalMilliseconds;
                total += ms;
                if (k > 0) most = Mathf.Max(most, ms);  // the first call warms up
            }
            all += total / PriceCalls;
            Note($"price {AiChooser.TaskNames[i]}: {offer}; {total / PriceCalls:F2} ms a call on average, {most:F2} ms the longest after the first");
        }
        Note($"price all four: {all:F2} ms on average (asked every {chooser.lookEvery:F1} s)");

        // What a price is made of: pricing the loose pieces onto the grid (every PricedGrid), and one flood.
        float priced = 0f, flooded = 0f;
        AiNavGrid g0 = null;
        for (int k = 0; k < PriceCalls; k++)
        {
            watch.Restart();
            g0 = driver.PricedGrid();
            watch.Stop();
            priced += (float)watch.Elapsed.TotalMilliseconds;
            if (g0 == null) continue;
            var into = new float[g0.Width * g0.Height];
            watch.Restart();
            g0.Flood(driver.Position, into);
            watch.Stop();
            flooded += (float)watch.Elapsed.TotalMilliseconds;
        }
        Note($"parts: PricedGrid {priced / PriceCalls:F2} ms, one Flood {flooded / PriceCalls:F2} ms " +
             $"(grid {(g0 != null ? g0.Width + " x " + g0.Height : "none")})");

        // --- 2. The Midfield ------------------------------------------------------------------------
        Doing = "the Midfield";
        FieldLayout.TryBuild(out FieldLayout layout);
        Vector2 spot = AiChooser.ParkSpotFor(layout.Centre, driver.Position, chooser.parkDepth);
        AiNavGrid grid = driver.PricedGrid();
        float units = float.NaN;
        if (grid != null)
        {
            var flood = new float[grid.Width * grid.Height];
            grid.Flood(driver.Position, flood);
            units = grid.CostTo(flood, spot);
        }
        float straight = (spot - driver.Position).magnitude;
        driver.DriveTo(new Vector3(spot.x, 0f, spot.y));
        float started = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - started < DriveSeconds) yield return null;
        float took = Time.time - started;
        var inside = new List<RobotAlliance>();
        layout.RobotsInMidfield(inside);
        bool selfIn = inside.Contains(robot.GetComponentInParent<RobotAlliance>());
        Note($"midfield: spot ({spot.x:F1}, {spot.y:F1}), straight {straight:F1} u, route {units:F1} u = {units / chooser.routeSpeed:F1} s " +
             $"estimated at {chooser.routeSpeed} u/s; took {took:F1} s ({driver.State}), ended {(driver.Position - spot).magnitude:F2} u off it, " +
             $"{(selfIn ? "IN" : "NOT in")} the Midfield");
        driver.Stop();
        foreach (object _ in Hold(1f)) yield return null;

        // --- 3. A match -----------------------------------------------------------------------------
        Doing = "a match";
        MatchClock clock = Object.FindAnyObjectByType<MatchClock>();
        Claim(clock != null, "the field has a match clock");
        if (clock == null) yield break;
        clock.StartMatch(MatchSeconds);
        bool begun = chooser.Begin();
        Claim(begun, "the chooser starts");
        int noted = 0;
        float buzzedAt = -1f;
        bool inAtBuzzer = false;
        int blueAtBuzzer = 0;
        while (clock.State == MatchClock.Phase.Running || (clock.State == MatchClock.Phase.Buzzed && (buzzedAt < 0f || Time.time - buzzedAt < 0.2f)))
        {
            for (; noted < chooser.Log.Count; noted++) Note("chooser: " + chooser.Log[noted]);
            if (clock.State == MatchClock.Phase.Buzzed && buzzedAt < 0f)
            {
                buzzedAt = Time.time;
                layout.RobotsInMidfield(inside);
                inAtBuzzer = inside.Contains(robot.GetComponentInParent<RobotAlliance>());
                blueAtBuzzer = board.BlueRobotsInMidfield;
            }
            yield return null;
        }
        for (; noted < chooser.Log.Count; noted++) Note("chooser: " + chooser.Log[noted]);
        foreach (AiChooser.ITask t in tasks)
        {
            IReadOnlyList<string> log = t is AiGoalTask g ? g.Log : t is AiToggleTask tt ? tt.Log : t is AiLoadTask l ? l.Log : ((AiBlockTask)t).Log;
            foreach (string line in log) Note($"{t.GetType().Name}: {line}");
        }
        Note($"asking: {chooser.Prices} prices, {chooser.TotalPriceMs / Mathf.Max(chooser.Prices, 1):F2} ms on average, the longest step " +
             $"{chooser.LongestStepMs:F2} ms; the longest of each: {string.Join(", ", chooser.LongestPriceMs.Select((ms, i) => $"{AiChooser.TaskNames[i]} {ms:F1}"))}");
        Note($"switches: {string.Join(", ", chooser.Switches.Select(s => $"{s.Time:F1} s {(s.From >= 0 ? AiChooser.TaskNames[s.From] : "none")}->{(s.To >= 0 ? AiChooser.TaskNames[s.To] : "none")}{(s.FromIdle ? " (ran out)" : "")}"))}");
        Note($"park: set off with {chooser.ParkStartedWith:F1} s left at {chooser.ParkStartedAt:F1} s; at the buzzer it was {(inAtBuzzer ? "IN" : "NOT in")} the Midfield; " +
             $"the scoreboard counted {blueAtBuzzer} blue robots there; final blue {board.Blue}, red {board.Red}");
    }
}
