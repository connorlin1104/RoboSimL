using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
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
//   Unity -batchmode -projectPath . -executeMethod AiChooserProbe.RunBatchFour [-aiPlayOut <file>]   (SampleScene, 2v2)
//
// RunBatchFour (slice 4c) is the game's own 2v2 with the player parked, every drawn frame exactly 1/30 s long
// (Time.captureDeltaTime), as on a phone held to 30 fps: each holds 3 or 4 physics steps. What the three AI
// robots' thinking costs a step and a frame: how many prices land in one, and the time in every script's FixedUpdate.
//
// The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiChooserProbe
{
    private const string Name = "AiChooserProbe";
    private const int PriceCalls = 10;
    private const float DriveSeconds = 30f;
    private const float MatchSeconds = 75f;

    private const string FourName = "AiChooserProbe four robots";
    private const float FourSeconds = 60f;
    private const float StartSeconds = 2f;      // the first prices build the planning grids: counted apart

    static AiChooserProbe()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 1200);
        Register(FourName, FourSession, () => RestoreSelectedModel(FourName), 900);
    }

    public static void RunBatchFour()
    {
        RequireBatchMode(FourName);
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene(RoboSimPaths.MainScene, UnityEditor.SceneManagement.OpenSceneMode.Single);
        GiveThePlayer(FourName, AddTestAiRobot.AiPrefabPath);
        Begin(FourName, true, MatchRobots.TwoVsTwo);
    }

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

    // --- Four robots (slice 4c) -------------------------------------------------------------------

    private struct BeforeScripts { }    // name the two systems in the player loop
    private struct AfterScripts { }

    // Calls `before` and `after` round every script's FixedUpdate, each physics step.
    private static void AroundFixedUpdate(System.Action before, System.Action after)
    {
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        for (int i = 0; i < loop.subSystemList.Length; i++)
        {
            if (loop.subSystemList[i].type != typeof(UnityEngine.PlayerLoop.FixedUpdate)) continue;
            List<PlayerLoopSystem> systems = loop.subSystemList[i].subSystemList.ToList();
            int at = systems.FindIndex(x => x.type == typeof(UnityEngine.PlayerLoop.FixedUpdate.ScriptRunBehaviourFixedUpdate));
            if (at < 0) continue;
            systems.Insert(at + 1, new PlayerLoopSystem { type = typeof(AfterScripts), updateDelegate = () => after() });
            systems.Insert(at, new PlayerLoopSystem { type = typeof(BeforeScripts), updateDelegate = () => before() });
            loop.subSystemList[i].subSystemList = systems.ToArray();
        }
        PlayerLoop.SetPlayerLoop(loop);
    }

    private sealed class Tally
    {
        public readonly List<float> FrameMs = new List<float>(), StepMs = new List<float>(), PriceMs = new List<float>();
        public readonly List<int> FramePrices = new List<int>(), StepPrices = new List<int>();

        public string Say()
        {
            string Of(List<float> all)
            {
                if (all.Count == 0) return "none";
                List<float> s = all.OrderBy(x => x).ToList();
                float At(float q) => s[Mathf.Min((int)(q * s.Count), s.Count - 1)];
                return $"mean {s.Average():F2}, median {At(0.5f):F2}, 95% {At(0.95f):F2}, 99% {At(0.99f):F2}, worst {s[s.Count - 1]:F2}";
            }
            string Counts(List<int> all) => string.Join(", ", all.GroupBy(n => n).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"));
            return $"{FrameMs.Count} frames, {StepMs.Count} steps\n" +
                   $"    scripts' FixedUpdate, ms a frame: {Of(FrameMs)}\n    scripts' FixedUpdate, ms a step:  {Of(StepMs)}\n" +
                   $"    choosers' asking, ms a frame that asked: {Of(PriceMs)}\n" +
                   $"    frames by prices in them: {Counts(FramePrices)}\n    steps by prices in them: {Counts(StepPrices)}";
        }
    }

    private const int SlowSteps = 12;
    private static System.Action<float, float> stepDone;

    private static IEnumerator FourSession()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;
        Doing = "four robots";
        var starting = new Tally();
        var playing = new Tally();
        var choosers = new List<AiChooser>();
        var watch = new Stopwatch();
        float firstPrice = -1f, frameMs = 0f, wasMs = 0f, frameAsk = 0f;
        int was = 0, framePrices = 0, frame = -1;
        AroundFixedUpdate(() => watch.Restart(), () =>
        {
            watch.Stop();
            if (choosers.Count == 0) return;
            float ms = (float)watch.Elapsed.TotalMilliseconds;
            int prices = choosers.Sum(c => c.Prices);
            float ask = choosers.Sum(c => c.TotalPriceMs);
            int took = Mathf.Max(prices - was, 0);
            float asked = Mathf.Max(ask - wasMs, 0f);
            was = prices;
            wasMs = ask;
            if (firstPrice < 0f && took > 0) firstPrice = Time.time;
            if (firstPrice < 0f) return;
            Tally tally = Time.time - firstPrice < StartSeconds ? starting : playing;
            if (Time.frameCount != frame)
            {
                if (frame >= 0) { tally.FrameMs.Add(frameMs); tally.FramePrices.Add(framePrices); if (framePrices > 0) tally.PriceMs.Add(frameAsk); }
                frame = Time.frameCount;
                frameMs = frameAsk = 0f;
                framePrices = 0;
            }
            frameMs += ms;
            frameAsk += asked;
            framePrices += took;
            stepDone?.Invoke(ms, asked);
            tally.StepMs.Add(ms);
            tally.StepPrices.Add(took);
        });

        // The slowest steps, and what every robot's log says of them.
        var slow = new List<(float ms, float asked, float at)>();
        stepDone = (ms, asked) =>
        {
            slow.Add((ms, asked, Time.time));
            if (slow.Count > 200) slow = slow.OrderByDescending(x => x.ms).Take(SlowSteps).ToList();
        };

        var clock = Stopwatch.StartNew();
        float until = Time.time + FourSeconds;
        while (Time.time < until)
        {
            if (choosers.Count < 3)
            {
                choosers.Clear();
                choosers.AddRange(Object.FindObjectsByType<AiChooser>(FindObjectsSortMode.None));
            }
            yield return null;
        }
        Time.captureDeltaTime = 0f;
        Claim(choosers.Count == 3 && choosers.All(c => c.Prices > 0), $"three AI robots, each asking its tasks ({string.Join(", ", choosers.Select(c => c.Prices))} prices)");
        Note($"{FourSeconds:F0} s of game time in {clock.Elapsed.TotalSeconds:F0} s");
        Note($"the first {StartSeconds:F0} s: {starting.Say()}");
        Note($"after that: {playing.Say()}");
        foreach ((float ms, float asked, float at) in slow.OrderByDescending(x => x.ms).Take(SlowSteps))
        {
            string stamp = $"{at:F1} s:";
            var said = new List<string>();
            foreach (AiChooser c in choosers)
                foreach ((string who, IReadOnlyList<string> log) in new (string, IReadOnlyList<string>)[]
                         {
                             ("chooser", c.Log), ("goal", c.GetComponent<AiGoalTask>().Log), ("Toggle", c.GetComponent<AiToggleTask>().Log),
                             ("load", c.GetComponent<AiLoadTask>().Log), ("block", c.GetComponent<AiBlockTask>().Log),
                         })
                    said.AddRange(log.Where(l => l.StartsWith(stamp)).Select(l => $"[{c.name} {who}] {(l.Length > 110 ? l.Substring(0, 110) : l)}"));
            Note($"slow step at {at:F2} s: {ms:F1} ms, {asked:F1} of it asking. {(said.Count > 0 ? string.Join(" | ", said) : "no log says anything of it")}");
        }

        // The parts: the fixed half of a grid from the field, and the loose pieces priced onto one.
        AiDriver driver = choosers[0].GetComponent<AiDriver>();
        watch.Restart();
        for (int k = 0; k < PriceCalls; k++) AiNavGrid.FromScene(driver.HalfWidth + driver.clearance, driver.cellSize, 0.2f, 4f);
        Note($"parts: AiNavGrid.FromScene {watch.Elapsed.TotalMilliseconds / PriceCalls:F1} ms");
        watch.Restart();
        for (int k = 0; k < PriceCalls; k++) driver.PricedGrid();
        Note($"parts: PricedGrid {watch.Elapsed.TotalMilliseconds / PriceCalls:F2} ms");
    }
}
