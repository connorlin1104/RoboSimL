using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless: the test AI robot plays a WHOLE MATCH on the lite field, choosing between
// its four tasks, and slice 3g of Docs/Autonomous-Opponents.md is checked on what the field, the scoreboard
// and the tasks' own states say.
//
// AiChooserValidation checks the arithmetic (which task, when to park, what parking is worth, what may be
// stopped) in edit mode. This is a real v3 choosing between real tasks on a real field.
//
//   A. ON ITS OWN. Blue, the chooser started and nothing handed to it. The lite field's one free cup is freed
//      as in AiGoalTaskSessionValidation (Cup1's pin stood out of reach), so the goal task has something to
//      offer; blue has no loader on the lite field, so the matchload task never does. It should set the
//      North Toggle, then score, switching on its own when a task runs out. Watched every physics step:
//      never two tasks running at once, never a task cut off in the middle of a strike, a load or a score,
//      and no flip-flopping.
//   B. BLOCK. With nothing left to do, a red AI robot (the attacker) picks up a cup and heads for the north
//      goal, where blue now owns the yellow: a cup there, opaque half down, hides it, 10 off blue. The
//      chooser should take up blocking within a few seconds. Then the attacker carries the cup into its own
//      Load Zone, where it may not be blocked (SG13): it should stop. The attacker spawns in that Load Zone
//      and waits there through A, so it never crosses the field (the first run's attacker, crossing it from
//      the middle, knocked Cup1 out of play and the goal task had nothing to offer).
//      Then the attacker lines up at its own alliance goal, still carrying the cup, worth nothing there: it may not be
//      blocked there (SG9, Connor 12-24), and it is not.
//   C. THE END. A short match on the match clock, the robot driven out of the Midfield and with nothing to do: it
//      should wait just outside the Midfield, set off at the last moment (its drive there plus arriveWith before the
//      buzzer, Connor 12-24: "only really try last 2-3 seconds"), get in with about arriveWith left, and be in the
//      Midfield at the buzzer, the scoreboard counting it; and after the buzzer the chooser and every task are off.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiChooserSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiChooserSessionValidation
{
    private const string Name = "AiChooserSessionValidation";
    private const string AttackerHost = "AiChooserSession Attacker";

    // As AiBlockTaskSessionValidation: where the attacker is handed its piece, and where it is sent to the
    // north goal from.
    private static readonly Vector2 PickUpAt = new Vector2(-10f, -6f);
    private static readonly Vector2 ScoreFrom = new Vector2(-4f, -8f);
    private static readonly Vector2 CupPinTo = new Vector2(16.6f, -10.7f);   // AiGoalTaskSessionValidation's out-of-reach corner
    private static readonly Vector2 OutOfMidfield = new Vector2(-12f, -6f);  // where blue is driven before phase C

    private const float PlaySeconds = 150f;     // phase A at most
    private const float DoneWaiting = 3f;       // ...or until it has scored and had nothing to do this long
    private const float ToggleWithin = 30f;     // seconds to the North Toggle showing blue (the probe: 9.2)
    private const float FlipWithin = 5f;        // a task left and taken up again inside this, with nothing ending, is flip-flopping
    private const int MostSwitches = 6;
    private const float TakesUpBlockWithin = 4f;    // seconds from the attacker setting off with its pin (blocks are asked every 0.5 s)
    private const float BlockWatch = 20f;
    private const float LetsGoWithin = 2.5f;    // seconds from the attacker in its Load Zone to the block given up
    private const float EndMatch = 20f;         // seconds on the clock for phase C
    private const float SetsOffSlack = 0.6f;    // seconds either side of its drive and arriveWith it may set off: one look (0.5) and a step
    private const float InLateBy = 1.5f;        // seconds past arriveWith it may still have had when it got into the Midfield
    private const float AtGoalOut = 4.5f;       // units from the red goal's axis the attacker stands, inside the SG9 area
    private const float AreaWatch = 6f;         // seconds the attacker is watched there

    static AiChooserSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 2400);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, AttackerHost, InRedZone());
        Begin(Name);
    }

    // In red's Load Zone, in front of its loader (AiBlockTaskSessionValidation's SG13 spot).
    private static Vector2 InRedZone()
    {
        MatchLoaderController loader = Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None).FirstOrDefault(l => l.Alliance == Alliance.Red);
        Vector3 spawnAt = loader != null && loader.SpawnAnchor != null ? loader.SpawnAnchor.position : new Vector3(17.2f, 0f, 20.83f);
        return new Vector2(spawnAt.x - 3.6f, spawnAt.z);
    }

    // The states a task must finish, the test's own list (each task's MayStopIn is what is under test).
    private static bool MustFinish(AiChooser.ITask task)
    {
        switch (task)
        {
            case AiGoalTask g: return g.State == AiGoalTask.TaskState.Scoring || g.State == AiGoalTask.TaskState.Emptying;
            case AiToggleTask t: return t.State == AiToggleTask.TaskState.Striking || t.State == AiToggleTask.TaskState.BackingOff ||
                                        t.State == AiToggleTask.TaskState.Reading;
            case AiLoadTask l: return l.State == AiLoadTask.TaskState.Parking || l.State == AiLoadTask.TaskState.Loading ||
                                      l.State == AiLoadTask.TaskState.BackingOff || l.State == AiLoadTask.TaskState.HandingOver ||
                                      l.State == AiLoadTask.TaskState.Scoring;
            case AiBlockTask b: return b.State == AiBlockTask.TaskState.BackingOff;
        }
        return false;
    }

    private static string StateOf(AiChooser.ITask task) => task switch
    {
        AiGoalTask g => g.State.ToString(),
        AiToggleTask t => t.State.ToString(),
        AiLoadTask l => l.State.ToString(),
        AiBlockTask b => b.State.ToString(),
        _ => "?",
    };

    private static bool Off(AiChooser.ITask task) => StateOf(task) == "Off";

    private static AiChooser chooser;
    private static AiChooser.ITask[] tasks;
    private static int notedChooser;
    private static readonly int[] notedTask = new int[4];

    private static void NoteLogs()
    {
        for (; notedChooser < chooser.Log.Count; notedChooser++) Note("chooser: " + chooser.Log[notedChooser]);
        for (int i = 0; i < tasks.Length; i++)
        {
            IReadOnlyList<string> log = tasks[i] switch
            {
                AiGoalTask g => g.Log, AiToggleTask t => t.Log, AiLoadTask l => l.Log, AiBlockTask b => b.Log, _ => new string[0],
            };
            if (notedTask[i] > log.Count) notedTask[i] = 0;   // the log drops its oldest lines past 200
            for (; notedTask[i] < log.Count; notedTask[i]++) Note($"{AiChooser.TaskNames[i]}: {log[notedTask[i]]}");
        }
    }

    // Every physics step: what each task was doing, and what went wrong.
    private sealed class Watcher
    {
        public readonly string[] Was = new string[4];
        public readonly bool[] WasMustFinish = new bool[4];
        public int MostRunning;
        public string TwoAtOnce = "";
        public string NotTheChosen = "";
        public string CutOff = "";
        public readonly HashSet<int> Ran = new HashSet<int>();

        public void Step()
        {
            int running = 0;
            for (int i = 0; i < tasks.Length; i++)
            {
                string now = StateOf(tasks[i]);
                bool off = now == "Off";
                if (!off)
                {
                    running++;
                    Ran.Add(i);
                    if (chooser.Doing != i && NotTheChosen == "")
                        NotTheChosen = $"{Time.time:F1} s: the {AiChooser.TaskNames[i]} task was {now} with the chooser doing {chooser.DoingName}";
                }
                if (off && Was[i] != null && Was[i] != "Off" && WasMustFinish[i] && CutOff == "")
                    CutOff = $"{Time.time:F1} s: the {AiChooser.TaskNames[i]} task went from {Was[i]} to Off";
                Was[i] = now;
                WasMustFinish[i] = MustFinish(tasks[i]);
            }
            if (running > MostRunning)
            {
                MostRunning = running;
                if (running > 1) TwoAtOnce = $"{Time.time:F1} s: " + string.Join(", ", tasks.Select((t, i) => $"{AiChooser.TaskNames[i]} {StateOf(t)}"));
            }
        }
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        // --- Who is on the field ---------------------------------------------------------------
        Doing = "the field";
        GameObject blue = null, red = null;
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None))
        {
            if (s.SpawnedRobot == null) continue;
            Alliance a = RobotAlliance.Of(s.SpawnedRobot.transform);
            if (a == Alliance.Blue) blue = s.SpawnedRobot;
            else if (a == Alliance.Red) red = s.SpawnedRobot;
        }
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        GoalStack north = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == "GoalNeutralNorth");
        chooser = blue != null ? blue.GetComponent<AiChooser>() : null;
        Claim(blue != null && red != null && chooser != null && board != null && north != null,
            $"found the blue AI robot and its chooser, the red attacker, the scoreboard and the north goal " +
            $"({blue != null}, {chooser != null}, {red != null}, {board != null}, {north != null})");
        if (blue == null || red == null || chooser == null || board == null || north == null) yield break;
        tasks = new AiChooser.ITask[]
        {
            blue.GetComponent<AiGoalTask>(), blue.GetComponent<AiToggleTask>(), blue.GetComponent<AiLoadTask>(), blue.GetComponent<AiBlockTask>(),
        };
        AiBlockTask block = (AiBlockTask)tasks[3];
        var attacker = new BlockPlay.Bot("attacker", red);
        Claim(chooser.State == AiChooser.Phase.Off && tasks.All(Off), "the chooser and the four tasks start off");

        // The attacker waits in its own Load Zone, carrying nothing, where it spawned.
        Vector2 inZone = InRedZone();
        Note($"the attacker waits at {attacker.Position.x:F1}, {attacker.Position.y:F1}");

        // Cup1 freed: its pin stood in the corner, out of reach.
        Rigidbody cupPin = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).FirstOrDefault(r => r.name == "PinRedBlue1");
        FieldLayout.Quadrant northQuadrant = FieldLayout.TryBuild(out FieldLayout layout) ? layout.Quadrants.FirstOrDefault(q => q.Name == "North") : null;
        RollerSnap northToggle = northQuadrant?.Toggle;
        Claim(cupPin != null && northToggle != null, $"the lite field has Cup1's pin and a North Toggle ({cupPin != null}, {northToggle != null})");
        if (cupPin == null || northToggle == null) yield break;
        PutOnFloor(cupPin, CupPinTo, cupPin.rotation);
        foreach (object _ in Hold(1.5f)) yield return null;

        // --- A. On its own --------------------------------------------------------------------------
        Doing = "on its own";
        var watch = new Watcher();
        EachStep(watch.Step);
        int blueAtStart = board.Blue;
        bool begun = chooser.Begin();
        Claim(begun && chooser.State == AiChooser.Phase.Choosing, $"the chooser starts ({chooser.State})");
        float started = Time.time, idleSince = float.NaN, northBlueAt = float.NaN;
        var goalTask = (AiGoalTask)tasks[0];
        while (Time.time - started < PlaySeconds)
        {
            NoteLogs();
            if (float.IsNaN(northBlueAt) && northQuadrant.ToggleColour == FieldColour.Blue) northBlueAt = Time.time - started;
            bool idle = chooser.Doing < 0 || tasks[chooser.Doing].Idle;
            if (idle) { if (float.IsNaN(idleSince)) idleSince = Time.time; }
            else idleSince = float.NaN;
            if (goalTask.Scores > 0 && !float.IsNaN(idleSince) && Time.time - idleSince > DoneWaiting) break;
            yield return null;
        }
        StopEachStep();
        NoteLogs();
        IReadOnlyList<AiChooser.Switch> switches = chooser.Switches;
        string Sw(AiChooser.Switch s) => $"{s.Time - started:F1} s {(s.From >= 0 ? AiChooser.TaskNames[s.From] : "none")}->{(s.To >= 0 ? AiChooser.TaskNames[s.To] : "none")}{(s.FromIdle ? " (ran out)" : "")}";
        Note("switches: " + string.Join(", ", switches.Select(Sw)));

        Claim(!float.IsNaN(northBlueAt) && northBlueAt <= ToggleWithin,
            $"it set the North Toggle to blue on its own, in {(float.IsNaN(northBlueAt) ? "never" : northBlueAt.ToString("F1") + " s")} (at most {ToggleWithin})");
        int toggleRanOut = switches.ToList().FindIndex(s => s.From == 1 && s.FromIdle);
        bool toggleThenGoal = toggleRanOut >= 0 && switches.Skip(toggleRanOut).Any(s => s.To == 0);
        Claim(goalTask.Scores > 0 && watch.Ran.Contains(0) && watch.Ran.Contains(1) && toggleThenGoal,
            $"...and went on to score with the goal task when the Toggle task ran out: {goalTask.Scores} scored, tasks run: " +
            $"{string.Join(", ", watch.Ran.Select(i => AiChooser.TaskNames[i]))}; blue {blueAtStart} -> {board.Blue}");
        Claim(watch.MostRunning <= 1 && watch.NotTheChosen == "",
            $"never two tasks running at once ({(watch.TwoAtOnce == "" ? "at most " + watch.MostRunning : watch.TwoAtOnce)}), and only the one " +
            $"the chooser was doing ({(watch.NotTheChosen == "" ? "so" : watch.NotTheChosen)})");
        Claim(watch.CutOff == "", $"no task was stopped in the middle of a strike, a load or a score ({(watch.CutOff == "" ? "none" : watch.CutOff)})");
        string flip = "";
        for (int i = 0; i + 1 < switches.Count && flip == ""; i++)
            for (int j = i + 1; j < switches.Count && flip == ""; j++)
                if (switches[j].Time - switches[i].Time <= FlipWithin && switches[i].From >= 0 && switches[j].To == switches[i].From &&
                    !switches[i].FromIdle && !switches.Skip(i + 1).Take(j - i).Any(s => s.FromIdle))
                    flip = $"{Sw(switches[i])} then {Sw(switches[j])}";
        Claim(switches.Count <= MostSwitches && flip == "",
            $"no flip-flopping: {switches.Count} switches (at most {MostSwitches}), no task left and taken up again inside {FlipWithin} s with nothing running out ({(flip == "" ? "none" : flip)})");
        Claim(Off(tasks[2]), $"the matchload task never ran: blue has no loader here ({StateOf(tasks[2])}; {chooser.Offers[2]})");

        // --- B. Block -------------------------------------------------------------------------------------
        Doing = "block";
        // A loose cup standing on the floor, for the attacker: on the north goal it hides blue's yellow.
        var counted = new List<Rigidbody>();
        var seated = new HashSet<Rigidbody>();
        foreach (GoalStack g in Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None)) { g.SeatedPieces(counted); seated.UnionWith(counted); }
        Rigidbody cup = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => GamePiece.IsPiece(p.gameObject) && p.name.StartsWith("Cup", StringComparison.Ordinal) && !seated.Contains(p) &&
                        IntakePull.CarrierOf(p) == null && p.gameObject.activeInHierarchy)
            .OrderBy(p => p.name, StringComparer.Ordinal).FirstOrDefault();
        bool idleBefore = chooser.Doing < 0 || tasks[chooser.Doing].Idle;
        Note($"north goal: {north.DescribeStack()}; North Toggle {northQuadrant.ToggleColour}");
        Claim(cup != null && idleBefore, $"a loose cup for the attacker ({(cup != null ? cup.name : "none")}), with blue idle ({chooser.DoingName})");
        if (cup == null) yield break;

        watch = new Watcher();
        EachStep(watch.Step);
        foreach (object _ in BlockPlay.Place(attacker, PickUpAt, Vector2.right)) yield return null;
        bool got = false;
        foreach (object _ in GiveACup(attacker, cup, ok => got = ok)) yield return null;
        Claim(got, $"the attacker picked up the cup ({attacker.Picker.State} {attacker.Picker.Why})");
        if (!got) yield break;
        float carried = Time.time, tookUp = float.NaN;
        attacker.Driver.DriveTo(new Vector3(ScoreFrom.x, 0f, ScoreFrom.y));
        while (Time.time - carried < BlockWatch)
        {
            NoteLogs();
            if (float.IsNaN(tookUp) && chooser.Doing == 3 && block.Opponent == red) tookUp = Time.time - carried;
            yield return null;
        }
        Claim(!float.IsNaN(tookUp) && tookUp <= TakesUpBlockWithin,
            $"with nothing else to do, it took up blocking the attacker {(float.IsNaN(tookUp) ? "never" : tookUp.ToString("F1") + " s")} after it set off with the cup " +
            $"(at most {TakesUpBlockWithin}); blocking {(block.Opponent != null ? block.Opponent.name : "nobody")} on its way to {(block.Goal != null ? block.Goal.name : "no goal")}");

        // Into its Load Zone with the cup: SG13.
        attacker.Driver.Stop();
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        attacker.Driver.DriveTo(new Vector3(inZone.x, 0f, inZone.y));
        float inZoneAt = float.NaN, letGo = float.NaN;
        float t0 = Time.time;
        while (Time.time - t0 < 40f && (float.IsNaN(inZoneAt) || Time.time - inZoneAt < LetsGoWithin + 1f))
        {
            NoteLogs();
            if (float.IsNaN(inZoneAt) && attacker.Driver.State != AiDriver.DriveState.Driving) inZoneAt = Time.time;
            if (!float.IsNaN(inZoneAt) && float.IsNaN(letGo) && chooser.Doing != 3) letGo = Time.time - inZoneAt;
            yield return null;
        }
        StopEachStep();
        bool stillHolds = BlockPlay.Holds(attacker, cup);
        Claim(!float.IsNaN(letGo) && letGo <= LetsGoWithin && stillHolds,
            $"the attacker in its Load Zone at {attacker.Position.x:F1}, {attacker.Position.y:F1} ({attacker.Driver.State}) still carrying the cup ({stillHolds}): " +
            $"the chooser gave up blocking {(float.IsNaN(letGo) ? "never" : letGo.ToString("F1") + " s")} after it got there (at most {LetsGoWithin}; SG13); doing {chooser.DoingName}");
        Claim(watch.MostRunning <= 1 && watch.NotTheChosen == "" && watch.CutOff == "",
            $"blocking too: one task at a time, the chosen one, none cut off ({watch.TwoAtOnce}{watch.NotTheChosen}{watch.CutOff})");

        // At its own alliance goal with the cup: SG9 (Connor 12-24: "they cannot block bots that are in the alliance goal
        // area"). A cup on the empty red goal is worth nothing (a pin goes first), so the block task never reads the attacker
        // as heading THERE: only the area keeps it from blocking. Lined up as if to score, AtGoalOut from the goal's axis on
        // the way in from the field's middle.
        Doing = "SG9 area";
        GoalStack redGoal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None)
            .FirstOrDefault(g => AiGoalValue.AllianceGoalOf(g.name) == Alliance.Red);
        Claim(redGoal != null, $"the lite field has a red alliance goal ({(redGoal != null ? redGoal.name + ": " + redGoal.DescribeStack() : "none")})");
        if (redGoal == null) yield break;
        Vector2 redAt = new Vector2(FieldLayout.PositionOf(redGoal).x, FieldLayout.PositionOf(redGoal).z);
        Vector2 inward = (layout.Centre - redAt).normalized;
        Vector2 atGoal = redAt + inward * AtGoalOut;
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        foreach (object _ in BlockPlay.Place(attacker, atGoal, -inward)) yield return null;
        float area = block.allianceGoalArea, nearestOut = 0f;
        bool blockedAtGoal = false;
        string blockedHow = "";
        t0 = Time.time;
        while (Time.time - t0 < AreaWatch)
        {
            NoteLogs();
            float out_ = (attacker.Position - redAt).magnitude;
            nearestOut = Mathf.Max(nearestOut, out_);
            bool blocking = chooser.Doing == 3 && block.Opponent == red && block.State != AiBlockTask.TaskState.Waiting &&
                            block.State != AiBlockTask.TaskState.BackingOff && block.State != AiBlockTask.TaskState.HandsOff;
            if (blocking && out_ < area && !blockedAtGoal)
            {
                blockedAtGoal = true;
                blockedHow = $"at {Time.time - t0:F1} s, {out_:F1} from {redGoal.name}: {block.State} on its way to {(block.Goal != null ? block.Goal.name : "?")}";
            }
            yield return null;
        }
        bool stillCarries = BlockPlay.Holds(attacker, cup);
        Claim(!blockedAtGoal && nearestOut < area && stillCarries,
            $"the attacker at its own alliance goal with the cup ({nearestOut:F1} out at most, the area {area}; carrying it {stillCarries}) is left alone " +
            $"(SG9): never blocked ({(blockedAtGoal ? blockedHow : "so")}); doing {chooser.DoingName}, the block offer {chooser.Offers[3]}");

        // --- C. The end -----------------------------------------------------------------------------------
        Doing = "the end";
        // Out of the Midfield first, so being in it at the end is its own doing: the chooser stopped, the robot
        // driven out, the chooser started again.
        chooser.Stop();
        var me = new BlockPlay.Bot("blue", blue);
        foreach (object _ in BlockPlay.Place(me, OutOfMidfield, Vector2.right)) yield return null;
        chooser.Begin();
        foreach (object _ in Hold(2f)) yield return null;
        MatchClock clock = Object.FindAnyObjectByType<MatchClock>();
        var inside = new List<RobotAlliance>();
        RobotAlliance self = blue.GetComponent<RobotAlliance>();
        layout.RobotsInMidfield(inside);
        bool inAtStart = inside.Contains(self);
        bool idleAtStart = chooser.Doing < 0 || tasks[chooser.Doing].Idle;
        Claim(clock != null && !inAtStart && idleAtStart,
            $"a match clock, and blue outside the Midfield with nothing to do ({clock != null}, in: {inAtStart}, doing {chooser.DoingName})");
        if (clock == null) yield break;
        clock.StartMatch(EndMatch);
        int blueInAtBuzzer = -1, boardAtBuzzer = -1;
        bool selfInAtBuzzer = false, inEarly = false;
        float lastIn = 0f, readiedWith = float.NaN, enteredWith = float.NaN, readyOff = float.NaN;
        while (clock.State == MatchClock.Phase.Running)
        {
            NoteLogs();
            layout.RobotsInMidfield(inside);
            selfInAtBuzzer = inside.Contains(self);
            if (float.IsNaN(readiedWith) && chooser.Readying) readiedWith = clock.Remaining;
            // In the Midfield before it set off for it: there early (Connor 12-24: "they go to the middle way to early").
            if (selfInAtBuzzer && chooser.ParkStartedAt < 0f) inEarly = true;
            if (selfInAtBuzzer && chooser.ParkStartedAt >= 0f && float.IsNaN(enteredWith)) enteredWith = clock.Remaining;
            if (chooser.ParkStartedAt >= 0f && float.IsNaN(readyOff)) readyOff = (chooser.ReadySpot - new Vector2(blue.transform.position.x, blue.transform.position.z)).magnitude;
            blueInAtBuzzer = board.BlueRobotsInMidfield;
            boardAtBuzzer = board.Blue;
            lastIn = clock.Remaining;
            yield return null;
        }
        NoteLogs();
        Claim(chooser.ParkStartedWith > 0f && selfInAtBuzzer && blueInAtBuzzer == 1,
            $"it parked in the Midfield before the buzzer: set off with {chooser.ParkStartedWith:F1} s left, in the Midfield at the buzzer ({selfInAtBuzzer}, " +
            $"{lastIn:F2} s left at the last look), the scoreboard counting {blueInAtBuzzer} blue robot there (blue {boardAtBuzzer})");
        float due = chooser.ParkSecondsEstimate + chooser.arriveWith;
        Claim(chooser.ParkStartedWith > 0f && Mathf.Abs(chooser.ParkStartedWith - due) <= SetsOffSlack,
            $"...setting off at the last moment: with {chooser.ParkStartedWith:F1} s left, its drive reckoned {chooser.ParkSecondsEstimate:F1} s and " +
            $"getting there with {chooser.arriveWith} left (due {due:F1}, give or take {SetsOffSlack})");
        Claim(!float.IsNaN(readiedWith) && !inEarly,
            $"...having waited by the Midfield, outside it, from {(float.IsNaN(readiedWith) ? "never" : readiedWith.ToString("F1") + " s left")} " +
            $"(in it before it set off: {inEarly}; it set off {readyOff:F1} from where it waited)");
        Claim(!float.IsNaN(enteredWith) && enteredWith > 0f && enteredWith <= chooser.arriveWith + InLateBy,
            $"...and got into it in the last seconds: with {(float.IsNaN(enteredWith) ? "never" : enteredWith.ToString("F1") + " s")} left " +
            $"(at most {chooser.arriveWith + InLateBy})");
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(chooser.State == AiChooser.Phase.Off && !chooser.enabled && tasks.All(Off),
            $"after the buzzer the chooser and every task are off ({chooser.State}, enabled {chooser.enabled}; " +
            $"{string.Join(", ", tasks.Select((t, i) => $"{AiChooser.TaskNames[i]} {StateOf(t)}"))})");
        Note($"asking: {chooser.Prices} prices, {chooser.TotalPriceMs / Mathf.Max(chooser.Prices, 1):F2} ms on average, the longest step {chooser.LongestStepMs:F2} ms");
        Note($"final: blue {board.Blue}, red {board.Red}");
    }

    // Stands `cup` upright in front of the robot's floor intake and has it pick the cup up; twice, if the first misses.
    private static IEnumerable GiveACup(BlockPlay.Bot bot, Rigidbody cup, Action<bool> got)
    {
        for (int attempt = 0; attempt < 2 && !BlockPlay.Holds(bot, cup); attempt++)
        {
            Vector3 up = PieceGeometry.MeasureUpAxis(cup);
            Quaternion standing = Quaternion.FromToRotation(cup.rotation * (up == Vector3.zero ? Vector3.up : up), Vector3.up) * cup.rotation;
            PutOnFloor(cup, bot.Position + bot.Forward * (bot.Driver.FrontReach + 1.6f), standing);
            foreach (object _ in Hold(1.5f)) yield return null;
            bot.Picker.PickUp(cup);
            float t0 = Time.time;
            while ((bot.Picker.State == AiPickup.PickupState.Approaching || bot.Picker.State == AiPickup.PickupState.Closing) && Time.time - t0 < 20f)
                yield return null;
            if (bot.Picker.State == AiPickup.PickupState.Approaching || bot.Picker.State == AiPickup.PickupState.Closing) bot.Picker.Cancel();
            foreach (object _ in Hold(0.5f)) yield return null;
        }
        got(BlockPlay.Holds(bot, cup));
    }

    private static void PutOnFloor(Rigidbody piece, Vector2 spot, Quaternion rotation)
    {
        float floor = BlockPlay.FloorUnder(spot);
        PutAtRest(piece, spot, floor + 5f, rotation);
        float above = SolidBounds(piece.gameObject).min.y - (floor + 0.02f);
        PutAtRest(piece, spot, piece.worldCenterOfMass.y - above, rotation);
    }
}
