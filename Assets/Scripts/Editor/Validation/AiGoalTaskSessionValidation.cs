using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless: the test AI robot plays on the lite field ON ITS OWN, and slice 3c of
// Docs/Autonomous-Opponents.md is checked on what the field and the scoreboard end up saying.
//
// AiGoalTaskValidation checks the arithmetic (route costs, which piece and goal, which way up) in
// edit mode. This is the half that cannot be argued: a real v3 choosing for itself, fetching pieces
// off the real floor, putting them on real goals, and the game's own scoreboard counting the points.
//
//   - ON ITS OWN. Nothing is handed to it: the spawner is told to play on its own, and it does,
//     until nothing on the floor is worth a trip or the time is up. It plays for blue. On the lite
//     field blue has no goal of its own, so it may use the central goal and the neutral north one,
//     and NEVER the red south goal, though that one is empty and so the cheapest place for a pin
//     (SG9). Both of those have a pin on top, so blue scores nothing until it has put a cup on one.
//     The lite field's one free cup stands in a ring of four lying pins, with no clear way in; so the
//     test takes the pin out of the other cup (Cup1) and stands it where no robot can reach. That is
//     the test arranging the field, before the robot is let go.
//   - What is claimed is read off the field, never taken from the task's word: the scoreboard's blue
//     and red, each goal's own reading of its stack, which goal AiScore was sent to.
//
// And THE RETRIES:
//
//   - with its floor intake deaf to its motor, every pickup misses: it goes at the piece three times,
//     backing straight off between goes, then leaves that piece alone and goes for another;
//   - with a piece set down inside the circle its corners sweep, it backs straight off before it
//     turns, and the piece is not knocked. CONTROL: with no room asked for, the turn knocks it.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit (see HeadlessPlaySession):
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiGoalTaskSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, and the task's own log as notes
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiGoalTaskSessionValidation
{
    private const string Name = "AiGoalTaskSessionValidation";
    private const float PlaySeconds = 150f;     // game time it is given to play on its own
    private const float DoneWaiting = 3f;       // ...or until it has scored and waited this long with nothing worth a trip

    static AiGoalTaskSessionValidation() => Register(Name, Session, Restore, 1500);

    public static void RunBatch()
    {
        AiRobotSpawner spawner = StartAiSession(Name);
        var so = new SerializedObject(spawner);
        so.FindProperty("playOnItsOwn").boolValue = true;
        so.ApplyModifiedPropertiesWithoutUndo();
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    private static RobotMotorController ai;
    private static AiDriver driver;
    private static AiPickup picker;
    private static AiScore scorer;
    private static AiGoalTask task;
    private static int noted;

    // The task's log, as notes, from where it was last read.
    private static void NoteLog()
    {
        IReadOnlyList<string> log = task.Log;
        for (; noted < log.Count; noted++) Note("task: " + log[noted]);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        picker = ai != null ? ai.GetComponentInParent<AiPickup>() : null;
        scorer = ai != null ? ai.GetComponentInParent<AiScore>() : null;
        task = ai != null ? ai.GetComponentInParent<AiGoalTask>() : null;
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        Claim(robots.Length == 2 && player != null && driver != null && picker != null && scorer != null && task != null && board != null,
            $"two robots are on the field, the player's and an AI one with a goal task, and the match is being scored (found {robots.Length} robots)");
        if (task == null || player == null || board == null) yield break;
        Alliance us = RobotAlliance.Of(ai);
        Claim(task.State != AiGoalTask.TaskState.Off && us == Alliance.Blue,
            $"told to play on its own, the AI robot is playing, for blue ({task.State}, {us})");

        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        GoalStack red = goals.FirstOrDefault(g => g.name.StartsWith("GoalRed", StringComparison.Ordinal));
        Claim(red != null && red.SeatedCount == 0, $"the lite field has a red alliance goal, empty ({(red != null ? red.name + ": " + red.DescribeStack() : "none")})");
        string redWas = red != null ? red.DescribeStack() : "";

        // The cup in the middle of the field freed: its pin stood in the corner, out of reach.
        Rigidbody cupPin = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).FirstOrDefault(r => r.name == "PinRedBlue1");
        Claim(cupPin != null, "the lite field has the red and blue pin that stands in Cup1");
        if (cupPin == null) yield break;
        Rigidbody ringCup = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).FirstOrDefault(r => r.name == "Cup8");
        Claim(ringCup != null, "...and the cup in the ring of lying pins, Cup8");
        if (ringCup == null) yield break;
        Quaternion pinStood = cupPin.rotation, cupStood = ringCup.rotation;
        floor = SolidBounds(ai.GetComponentInParent<AiRobot>().gameObject).min.y;
        OnFloor(cupPin, new Vector2(16.6f, -10.7f), pinStood);
        foreach (object _ in Hold(1.5f)) yield return null;
        var playerWas = new Snapshot(player);

        // --- On its own -----------------------------------------------------------------------------
        Doing = "playing on its own";
        int blueHalvesAtStart = board.TallyFor(Alliance.Blue).PinHalves, redAtStart = board.Red, redMost = board.Red;
        var sentTo = new HashSet<string>();
        float firstRate = float.NaN;
        int firstPoints = 0;
        EachStep(() =>
        {
            if (scorer.Busy && scorer.Goal != null) sentTo.Add(scorer.Goal.name);
            redMost = Mathf.Max(redMost, board.Red);
            if (float.IsNaN(firstRate) && task.State == AiGoalTask.TaskState.Fetching) { firstRate = task.Plan.Rate; firstPoints = task.Plan.Points; }
        });
        float started = Time.time, waitingSince = float.NaN;
        while (Time.time - started < PlaySeconds)
        {
            NoteLog();
            if (task.State == AiGoalTask.TaskState.Waiting) { if (float.IsNaN(waitingSince)) waitingSince = Time.time; }
            else waitingSince = float.NaN;
            if (task.Scores > 0 && !float.IsNaN(waitingSince) && Time.time - waitingSince > DoneWaiting) break;
            yield return null;
        }
        StopEachStep();
        NoteLog();
        board.Look();
        int blueHalves = board.TallyFor(Alliance.Blue).PinHalves;
        Note($"played {Time.time - started:F0} s: {task.Scores} scored; blue pin halves on the goals {blueHalvesAtStart} -> {blueHalves}, " +
             $"blue {board.Blue} in all (Midfield robots and owned yellow too), red {redAtStart} -> {board.Red}; sent to {string.Join(", ", sentTo)}; ended {task.State}");
        // Against what the flip map said when it CHOSE the piece: LandsAs is read off the piece again
        // once the scoring intake has it, and would agree with the goal whatever the prediction was.
        int landedRight = 0, predicted = 0;
        foreach (AiGoalTask.Record r in task.Scored)
        {
            bool seated = r.Goal != null && r.Piece != null && r.Goal.IsSeated(r.Piece);
            string reads = r.Goal != null && r.Piece != null && PieceHalves.TryStackPiece(r.Piece, r.Goal.stackAnchor.up, out MatchRules.StackPiece on)
                ? AiGoalTask.Describe(on) : "unreadable";
            if (r.WasPredicted) predicted++;
            if (r.WasPredicted && seated && reads == AiGoalTask.Describe(r.Predicted)) landedRight++;
            Note($"scored {r.Piece?.name} on {r.Goal?.name} at {r.Time:F1} s: chosen to land {(r.WasPredicted ? AiGoalTask.Describe(r.Predicted) : "(not chosen off the floor)")}, " +
                 $"{AiGoalTask.Describe(r.LandsAs)} read off it once held, for {r.Points}; the goal reads {reads}{(seated ? "" : ", NOT in its place")}");
        }
        foreach (GoalStack g in goals) Note($"goal {g.name}: {g.DescribeStack()}");

        Claim(!float.IsNaN(firstRate) && firstRate > 0f, $"its first choice was worth points ({firstPoints} points, {firstRate:F3} a second, with what it makes room for)");
        Claim(task.Scores >= 1 && blueHalves > blueHalvesAtStart,
            $"on its own it scored for points: the scoreboard counts {blueHalves} blue pin halves on the goals, from {blueHalvesAtStart} ({task.Scores} pieces scored)");
        Claim(task.Scores > 0 && predicted == task.Scores && landedRight == task.Scores,
            $"every piece it scored is in its place on its goal, the way up the flip map said when it chose it ({landedRight} of {task.Scores}; {predicted} chosen off the floor)");
        Claim(red != null && !sentTo.Contains(red.name) && red.DescribeStack() == redWas,
            $"it never went to score on the red alliance's goal, though that is the cheapest place for a pin (SG9): sent to {string.Join(", ", sentTo)}; {red?.name} {red?.DescribeStack()}");
        Claim(redMost <= redAtStart, $"red's score never went up from what it did (red {redAtStart}, at most {redMost})");
        task.Stop();
        // The pin it scored last, for the misses (the record is cleared each time it begins again).
        Rigidbody pin = task.Scored.Select(r => r.Piece).LastOrDefault(p => p != null && p.name.StartsWith("Pin", StringComparison.Ordinal));
        Claim(pin != null, $"it scored a pin ({(pin != null ? pin.name : "none")})");
        if (pin == null) yield break;

        // --- Too close to turn by -------------------------------------------------------------------
        // The case slice 1c found: a cup stood 2.6 units to the robot's right, inside the circle its
        // corners sweep. Worth a trip with a pin to follow it (both goals have a pin on top), so the
        // red and blue pin is stood within reach, as it stood in its cup (it lands blue up).
        GoalStack central = goals.OrderBy(g => (Flat(g.stackAnchor.position) - Flat(FieldCentre())).sqrMagnitude).First();
        var close = new Close();
        foreach (object _ in TooClose("too close", ringCup, cupStood, cupPin, pinStood, close, true)) yield return null;
        Claim(close.backedOffFirst && close.turned < 10f && close.gapThen >= driver.TurnRadius,
            $"with a cup {close.beside:F1} units beside it (inside the {close.radius:F1} its corners sweep, with room to spare), it went straight away first: " +
            $"{(close.backedOffFirst ? "backed off" : "did NOT back off")}, turning {close.turned:F0} degrees, until the cup was {close.gapThen:F1} units off, " +
            $"outside the {driver.TurnRadius:F1} its corners reach");
        Claim(close.got && close.knocked < Shoved,
            $"...and then picked it up where it stood ({(close.got ? "got it" : "did NOT get it")}; pushed {close.knocked:F2} units before the intake had it)");
        Claim(close.restartedBusy && !float.IsNaN(close.scorerDoneAfter) && !float.IsNaN(close.pickerAfter) && close.pickerAfter >= close.scorerDoneAfter && close.failsAfter == 0,
            $"called off and begun again as it was still leaving the goal with that cup ({close.restartedIn}), it let the scorer finish first " +
            $"(done {close.scorerDoneAfter:F1} s later) before it went for anything ({close.pickerAfter:F1} s later), and that pickup did not fail at once ({close.failsAfter} failed in its first {Watch} s)");
        var control = new Close();
        float margin = task.turnMargin;
        task.turnMargin = -100f;
        foreach (object _ in TooClose("CONTROL: no room asked for", ringCup, cupStood, cupPin, pinStood, control, false)) yield return null;
        task.turnMargin = margin;
        Claim(!control.backedOffFirst && control.knocked > KnockedAway,
            $"CONTROL: asked for no room to turn, it turned for the same cup where it was and knocked it {control.knocked:F2} units " +
            $"before the intake had it ({(control.backedOffFirst ? "it backed off anyway" : "no backing off")})");
        // Out of the way for what comes next: out of play, where it cannot be chosen.
        ringCup.isKinematic = true;
        ringCup.position = new Vector3(40f, floor + 1f, 40f);

        // --- A miss, and again ----------------------------------------------------------------------
        Doing = "missing";
        IntakePull ground = AiPickup.FloorIntake(task.gameObject);
        foreach (object _ in Settle(central, pin)) yield return null;
        Vector2 spot = OpenSpot(Flat(WheelMiddle(ai)));
        Vector2 toRobot = (Flat(WheelMiddle(ai)) - spot).normalized;
        OnFloor(pin, spot, Quaternion.FromToRotation(MarkedEnd(pin), new Vector3(toRobot.x, 0f, toRobot.y)) * pin.rotation);
        // Something else worth a trip once it gives up on that one: the red and blue pin, out of the corner,
        // farther off, standing as it stood in its cup (it lands blue up, 5 points against that one's 10).
        Vector2 farther = OpenSpot(spot, 10f);
        OnFloor(cupPin, farther, cupPin.rotation);
        Note($"the pin to miss at {spot}, {(spot - Flat(WheelMiddle(ai))).magnitude:F1} units off; {cupPin.name} at {farther}, {(farther - Flat(WheelMiddle(ai))).magnitude:F1} off");
        foreach (object _ in Hold(1.5f)) yield return null;
        float listensAbove = ground.inputThreshold;
        ground.inputThreshold = 2f;    // no input a motor can be given is above this: the intake never runs
        var goes = new List<Go>();
        Go go = null;
        AiPickup.PickupState was = picker.State;
        bool backing = false;
        Vector2 backedFrom = Vector2.zero, facedFrom = Vector2.zero;   // where and which way it faced as it began to back off
        float straightest = 0f;
        EachStep(() =>
        {
            AiPickup.PickupState now = picker.State;
            if (now == AiPickup.PickupState.Approaching && was != AiPickup.PickupState.Approaching)
            {
                go = new Go { piece = picker.Target, backedOff = backing ? (Flat(WheelMiddle(ai)) - backedFrom).magnitude : 0f, turnedBacking = straightest };
                goes.Add(go);
            }
            if (go != null && now == AiPickup.PickupState.Failed && was != AiPickup.PickupState.Failed) go.why = picker.Why;
            if (task.State == AiGoalTask.TaskState.BackingOff && !backing) { backing = true; backedFrom = Flat(WheelMiddle(ai)); facedFrom = FacingOf(ai); straightest = 0f; }
            if (backing) straightest = Mathf.Max(straightest, Vector2.Angle(facedFrom, FacingOf(ai)));
            if (task.State != AiGoalTask.TaskState.BackingOff) backing = false;
            was = now;
        });
        task.Begin();
        float since = Time.time;
        while (Time.time - since < 90f && !(goes.Count > 0 && goes[goes.Count - 1].piece != pin && goes.Count(g => g.piece == pin) >= 1)) { NoteLog(); yield return null; }
        StopEachStep();
        NoteLog();
        ground.inputThreshold = listensAbove;
        task.Stop();
        foreach (Go g in goes) Note($"go at {(g.piece != null ? g.piece.name : "?")}: ended {g.why}; backed off {g.backedOff:F1} units from the piece first, turning {g.turnedBacking:F0} degrees");
        List<Go> atPin = goes.TakeWhile(g => g.piece == pin).ToList();
        Claim(atPin.Count == task.triesPerPiece && atPin.All(g => g.why == AiPickup.Failure.Missed),
            $"with its intake deaf, it went at {pin.name} {atPin.Count} times, each a miss ({string.Join(", ", atPin.Select(g => g.why))}), before anything else");
        Claim(atPin.Count > 1 && atPin.Skip(1).All(g => g.backedOff >= 1f && g.turnedBacking < 15f),
            $"...backing straight off before each go after the first, clear of the circle its corners sweep, as far as there was room " +
            $"({string.Join(", ", atPin.Skip(1).Select(g => $"{g.backedOff:F1} units, {g.turnedBacking:F0} degrees"))})");
        Go next = goes.Count > atPin.Count ? goes[atPin.Count] : null;
        Claim(next != null && next.piece != pin && task.IsLeftAlone(pin, AiPickup.Where(pin)),
            $"...and then went for another piece ({(next != null && next.piece != null ? next.piece.name : "none")}), leaving {pin.name} alone");

        Claim(playerWas.DriveStayedPut(out string detail), $"and through all of it the player's robot did not move ({detail})");
    }

    private const float Shoved = 1f;        // units a piece may be pushed before the intake has it and still have been taken where it stood (as slice 1c)
    private const float KnockedAway = 1.5f; // ...and must be, to have been knocked away
    private const float Watch = 0.5f;       // s a pickup begun after a restart is watched: the fight with the scorer failed it in 0.15 (12-10)
    private static float floor;

    private sealed class Go
    {
        public Rigidbody piece;
        public AiPickup.Failure why = AiPickup.Failure.None;
        public float backedOff, turnedBacking;
    }

    private sealed class Close
    {
        public float beside, radius, turned, gapThen, knocked;
        public bool backedOffFirst, got;
        public bool restartedBusy;                                  // begun again while AiScore was leaving or stowing
        public string restartedIn = "not begun again";
        public float scorerDoneAfter = float.NaN, pickerAfter = float.NaN;   // seconds after that
        public int failsAfter;
    }

    // Stands `cup` as it stood beside the robot, 2.6 units to its side, and `pin` in the open further
    // off; lets it play until the cup is on a goal. What it did first, and how far the cup was pushed
    // before the intake had it. With `restart`, it is called off and begun again as it leaves the goal
    // with the cup: how long it then waits.
    private static IEnumerable TooClose(string what, Rigidbody cup, Quaternion cupStood, Rigidbody pin, Quaternion pinStood, Close c, bool restart)
    {
        Doing = what;
        task.Stop();
        // Wait for it to come to rest: a robot still rolling puts the cup somewhere else by the time it looks.
        float stopping = Time.time;
        foreach (object _ in Hold(0.5f)) yield return null;
        while (Time.time - stopping < 4f && Flat(ai.GetComponent<ArticulationBody>().linearVelocity).magnitude > 0.05f) yield return null;
        Claim(HoldingNothing(), $"{what}: the robot holds nothing as the trial starts");
        Vector2 at = driver.Position, f = driver.Forward, right = new Vector2(f.y, -f.x);
        Vector2 spot = Clear(at + right * 2.6f) ? at + right * 2.6f : at - right * 2.6f;
        OnFloor(cup, spot, cupStood);
        OnFloor(pin, OpenSpot(at, 8f), pinStood);
        foreach (object _ in Hold(1.5f)) yield return null;
        Vector2 cupAt = Flat(AiPickup.Where(cup));
        Vector2 body = driver.BodyPoint(AiPickup.Where(cup)), robotFrom = driver.Position;
        c.beside = body.magnitude;
        c.radius = driver.TurnRadius + task.turnMargin;
        Vector2 facing = FacingOf(ai);
        Note($"{what}: the cup is at ({body.x:F2} right, {body.y:F2} ahead) of the robot as it drives; {pin.name} {(Flat(AiPickup.Where(pin)) - at).magnitude:F1} units off");
        Vector2 bodyThen = Vector2.zero, robotThen = Vector2.zero;
        float gotAt = float.NaN, began = Time.time;
        bool approached = false;
        EachStep(() =>
        {
            if (!approached && task.State == AiGoalTask.TaskState.BackingOff) c.backedOffFirst = true;
            if (!approached && picker.State == AiPickup.PickupState.Approaching && picker.Target == cup)
            {
                approached = true;
                c.turned = Vector2.Angle(facing, FacingOf(ai));
                bodyThen = driver.BodyPoint(AiPickup.Where(cup));
                robotThen = driver.Position;
                c.gapThen = bodyThen.magnitude;
            }
            if (IntakePull.CarrierOf(cup) == null && float.IsNaN(gotAt)) c.knocked = Mathf.Max(c.knocked, (Flat(AiPickup.Where(cup)) - cupAt).magnitude);
            else if (float.IsNaN(gotAt)) gotAt = Time.time - began;
        });
        task.Begin();
        while (Time.time - began < 30f && float.IsNaN(gotAt)) { NoteLog(); yield return null; }
        c.got = !float.IsNaN(gotAt);
        if (restart && c.got)
        {
            // Called off and begun again as AiScore leaves the goal: AiScore finishes that whatever it
            // is told, so the task must let it before it starts anything else.
            while (Time.time - began < 60f && scorer.State != AiScore.ScoreState.Leaving && scorer.State != AiScore.ScoreState.Stowing) { NoteLog(); yield return null; }
            StopEachStep();
            c.restartedBusy = scorer.State == AiScore.ScoreState.Leaving || scorer.State == AiScore.ScoreState.Stowing;
            c.restartedIn = scorer.State.ToString();
            task.Stop();
            task.Begin();
            float restarted = Time.time, scorerDone = float.NaN, pickerFrom = float.NaN;
            AiPickup.PickupState seen = picker.State;
            int fails = 0;
            EachStep(() =>
            {
                if (float.IsNaN(scorerDone) && !scorer.Busy) scorerDone = Time.time - restarted;
                AiPickup.PickupState now = picker.State;
                if (float.IsNaN(pickerFrom) && now == AiPickup.PickupState.Approaching && seen != now) pickerFrom = Time.time - restarted;
                if (!float.IsNaN(pickerFrom) && Time.time - restarted < pickerFrom + Watch && now == AiPickup.PickupState.Failed && seen != now) fails++;
                seen = now;
            });
            while (Time.time - restarted < 20f && (float.IsNaN(pickerFrom) || Time.time - restarted < pickerFrom + Watch)) { NoteLog(); yield return null; }
            StopEachStep();
            c.scorerDoneAfter = scorerDone;
            c.pickerAfter = pickerFrom;
            c.failsAfter = fails;
            task.Stop();
            while (Time.time - restarted < 30f && scorer.Busy) yield return null;
        }
        else
        {
            // Let it put the cup on a goal, and stop it before it is carrying anything else.
            while (Time.time - began < 80f && !(OnAGoal(cup) && HoldingNothing() && !scorer.Busy)) { NoteLog(); yield return null; }
        }
        StopEachStep();
        NoteLog();
        task.Stop();
        Note($"{what}: cup {c.beside:F1} units off, its corners sweep {c.radius:F1}; backed off first: {c.backedOffFirst}, {(robotThen - robotFrom).magnitude:F2} units; " +
             $"as it set off for the cup, turned {c.turned:F0} degrees and the cup at ({bodyThen.x:F2}, {bodyThen.y:F2}); " +
             $"pushed {c.knocked:F2} before the intake had it; got it: {c.got}{(c.got ? $" after {gotAt:F1} s" : "")}; on a goal: {OnAGoal(cup)}");
    }

    private static bool OnAGoal(Rigidbody piece) => Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).Any(g => g.IsSeated(piece));

    private static bool HoldingNothing() => ai.GetComponentInParent<AiRobot>().GetComponentsInChildren<IntakePull>().All(i => i.HeldCount == 0);

    // The pin off the goal if it is on one, and the robot holding nothing.
    private static IEnumerable Settle(GoalStack central, Rigidbody pin)
    {
        if (central.IsSeated(pin)) OnFloor(pin, OpenSpot(Flat(WheelMiddle(ai))), pin.rotation);
        foreach (object _ in Hold(1f)) yield return null;
    }

    // Open floor 6 to 10 units from `from` (or from `nearest` on), well inside the walls: nothing but
    // floor within 1.8 units.
    private static Vector2 OpenSpot(Vector2 from, float nearest = 6f)
    {
        foreach (float range in new[] { nearest, nearest + 2f, nearest + 4f })
            for (int i = 0; i < 8; i++)
            {
                Vector2 s = from + (Vector2)(Quaternion.Euler(0f, 0f, i * 45f) * Vector2.right) * range;
                if (Mathf.Abs(s.x) < 13f && s.y > -7f && s.y < 19f && Clear(s, 1.8f)) return s;
            }
        return from + Vector2.right * 6f;
    }

    private static bool Clear(Vector2 s, float radius = 0.6f) =>
        Physics.OverlapSphere(new Vector3(s.x, floor + 1.5f, s.y), radius, ~0, QueryTriggerInteraction.Ignore).All(k => k.bounds.max.y < floor + 0.05f)
        && Physics.OverlapSphere(new Vector3(s.x, floor + 0.6f, s.y), radius, ~0, QueryTriggerInteraction.Ignore).All(k => k.bounds.max.y < floor + 0.05f);

    // A pin's yellow half's direction from its other half.
    private static Vector3 MarkedEnd(Rigidbody piece)
    {
        Vector3 marked = Vector3.zero, other = Vector3.zero;
        foreach (MeshRenderer r in piece.GetComponentsInChildren<MeshRenderer>())
        {
            PieceHalves.Look look = PieceHalves.Classify(r.sharedMaterial);
            if (look == PieceHalves.Look.Unknown) continue;
            if (look == PieceHalves.Look.Yellow) marked = r.bounds.center;
            else other = r.bounds.center;
        }
        return (marked - other).normalized;
    }

    // Puts `piece` at `spot` turned to `rotation`, its lowest point a touch off the floor, at rest.
    private static void OnFloor(Rigidbody piece, Vector2 spot, Quaternion rotation)
    {
        PutAtRest(piece, spot, floor + 5f, rotation);
        float above = SolidBounds(piece.gameObject).min.y - (floor + 0.02f);
        PutAtRest(piece, spot, piece.worldCenterOfMass.y - above, rotation);
    }
}
