using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// The block task on a real field (slice 3f of Docs/Autonomous-Opponents.md): a Play session on LiteScene
// with the test AI robot, blue, as the BLOCKER, and a second AI robot, red, put on the field here as the
// ATTACKER, a red and yellow pin in its intake (the north goal's own pin taken off the field, so the goal
// takes it). The player's robot, red too, stays parked at its spawn carrying nothing.
//
//   1. Control. The blocker's task off and out of the way: the attacker (AiScore) lowers its pin over the
//      north goal.
//   2. Block. The task on: it names the attacker and the north goal, and gets between, nose to it, before
//      the attacker is sent. The attacker never gets to lower its pin there. In open floor, nothing fixed
//      behind the attacker, so this is getting between and holding ground, not the wall rule (part 4).
//   3. Shove. The attacker driven straight at it, flat out, for 3 s: it pushes back (it measured shoved
//      4.6 and spun 105 degrees braked), and keeps its ground and its heading. The attacker is in the
//      open, free to back away, so no Holding count starts (GG17 counts pinning, not pushing).
//   4. Pin. The attacker with its tail on the east wall: touching it from between it and the goal is
//      Pinning. A count starts, it backs off before the 3-count, and it does not touch the attacker
//      again for the 5-count. Measured by this file as well: the longest it stayed touching the attacker.
//   5. SG9. The attacker sent to its own alliance goal: left alone, and the blocker never goes near it.
//   6. SG13. The attacker parked in its Load Zone, carrying: left alone.
//   Through all of it the player's robot, carrying nothing, is never named.
//
// Usage: Unity -batchmode -projectPath . -executeMethod AiBlockTaskSessionValidation.RunBatch
//        -aiPlayOut <file> [-aiPlayFailFast]   (editor closed; no -quit: the session exits itself)
[InitializeOnLoad]
public static class AiBlockTaskSessionValidation
{
    private const string Name = "AiBlockTaskSessionValidation";
    private const string AttackerHost = "AiBlockTaskSession Attacker";
    private const string AttackerName = "Attacker (red)";

    // LiteScene's open floor (the 12-09 census: every loose piece is in a corner or at (6, 5.9)).
    private static readonly Vector2 AttackerSpawn = new Vector2(4f, -1f);
    private static readonly Vector2 OutOfTheWay = new Vector2(-12f, 3f);
    // Where the attacker is handed its pin: clear of every guard spot below.
    private static readonly Vector2 PickUpAt = new Vector2(-10f, -6f);
    // Where it is sent to the north goal from: open floor, its side 6.6 off the north wall (z = -11.94) and
    // 9.6 of floor behind it towards -X, so a blocker pushing it away from the goal does not press it onto
    // anything fixed. Part 2 tests getting between; the wall rule is part 4's. 11.8 from the goal, so on the
    // guard spot (4.5 out) the two noses are about 1.8 apart: a v3 reaches 2.71 ahead, and from 10.0 they
    // touched (0.11 apart, touching within 0.15) and the blocker never settled. Of the goals its pin is worth
    // anything on, the north goal is the nearest by far (its own alliance goal is across the field; the central
    // goal, 10.9, is topped by a pin, where a pin is worth nothing), so a goal guessed from where it stands is
    // the one it is sent to.
    // It was (-4, -8), its side 2.15 off the north wall, until 12-13: a blocker 15 s late pushed the attacker
    // back onto that wall, the GG17 count started, it backed off and kept its hands off 5 s, and the attacker
    // scored. From here the blocker, coming from BlockerWaits, has a 130-degree turn left on the spot: that
    // found it shaking between reaching the spot and facing (AiBlockTask.OnSpotSlack).
    private static readonly Vector2 ScoreFrom = new Vector2(-5.5f, -3.5f);
    private static readonly Vector2 BlockerWaits = new Vector2(-2f, 2f);
    // The shove: head-on, in open floor. From the old ScoreFrom, 3.9 off the north wall, a flat-out shove glanced
    // off the blocker's nose every time (6 runs): the attacker slid along the wall, or veered off with the blocker
    // pushing after it. Kept for the doc; this checks holding ground.
    private static readonly Vector2 ShoveFrom = new Vector2(-4f, -3.5f);
    private static readonly Vector2 PinBlockerWaits = new Vector2(9f, 3f);
    // The red alliance goal the nearest from here (7.1; the central 11.7).
    private static readonly Vector2 RedGoalFrom = new Vector2(10f, 12f);
    private static readonly Vector2 RedGoalBlockerWaits = new Vector2(-6f, 8f);
    private static readonly Vector2 ZoneBlockerWaits = new Vector2(-8f, 8f);

    private const float LowerWithin = 25f;     // seconds the attacker may take to lower, with nobody in the way (it took 7.4)
    private const float BlockWatch = 30f;      // seconds the blocked attempt is watched
    private const float BetweenWithin = 25f;   // seconds the blocker may take to get between
    private const float OnSpot = 1f;           // units off the guard spot that count as on it
    private const float Facing = 20f;          // degrees its nose may be off the attacker
    private const float ShoveSeconds = 3f;
    private const float ShovedAtMost = 1.5f;   // units the blocker may be shoved towards the goal, pushing back
    private const float TurnedAtMost = 30f;    // degrees
    private const float PinWatch = 15f;
    private const float ThreeCount = 3f;
    private const float HandsOffWatch = 4.5f;  // seconds after backing off it must not touch the attacker
    private const float RuleWatch = 12f;       // seconds the SG9 and SG13 cases are watched
    private const float KeptFromRedGoal = 6f;  // units the blocker stays from the red alliance goal's axis

    static AiBlockTaskSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 2400);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, AttackerHost, AttackerSpawn);
        Begin(Name);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        // --- Who is on the field -------------------------------------------------------------
        Doing = "the field";
        GameObject blue = null, red = null;
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None))
        {
            if (s.SpawnedRobot == null) continue;
            Alliance a = RobotAlliance.Of(s.SpawnedRobot.transform);
            if (a == Alliance.Blue) blue = s.SpawnedRobot;
            else if (a == Alliance.Red) red = s.SpawnedRobot;
        }
        RobotMotorController playerMotor = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None)
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        GameObject player = playerMotor != null ? playerMotor.GetComponentInParent<RobotAlliance>()?.gameObject : null;
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        GoalStack north = goals.FirstOrDefault(g => g.name == "GoalNeutralNorth");
        GoalStack redGoal = goals.FirstOrDefault(g => g.name == "GoalRedSouth");
        AiBlockTask task = blue != null ? blue.GetComponent<AiBlockTask>() : null;
        Claim(blue != null && red != null && player != null && north != null && redGoal != null && task != null,
            $"found the blue blocker and its block task, the red attacker, the player's robot, the north goal and the red alliance goal " +
            $"({blue != null}, {task != null}, {red != null}, {player != null}, {north != null}, {redGoal != null})");
        if (blue == null || red == null || player == null || north == null || redGoal == null || task == null) yield break;
        red.name = AttackerName;
        var blocker = new BlockPlay.Bot("blocker", blue);
        var attacker = new BlockPlay.Bot("attacker", red);
        // It stands in for a player, who does not steer round a blocker to be polite.
        attacker.Driver.avoidRobots = false;
        Claim(RobotAlliance.Of(player.transform) == Alliance.Red && task.State == AiBlockTask.TaskState.Off,
            $"the player's robot plays for red, and the block task starts off ({RobotAlliance.Of(player.transform)}, {task.State})");
        Vector2 northAt = Flat(FieldLayout.PositionOf(north)), redGoalAt = Flat(FieldLayout.PositionOf(redGoal));

        // The attacker's pin: a red and yellow one, worth 5 to red with its red half up. The north goal's own
        // pin (yellow and yellow, worth nothing to red unless red owns yellow) goes off the field, so the
        // attacker's pin goes into the empty pocket.
        Note("goals at the start: " + string.Join("; ", goals.Select(g => $"{g.name} {g.DescribeStack()}")));
        var counted = new List<Rigidbody>();
        var seated = new HashSet<Rigidbody>();
        foreach (GoalStack g in goals) { g.SeatedPieces(counted); seated.UnionWith(counted); }
        north.SeatedPieces(counted);
        foreach (Rigidbody onNorth in counted) onNorth.gameObject.SetActive(false);
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => GamePiece.IsPiece(p.gameObject) && p.name.StartsWith("PinRedYellow", StringComparison.Ordinal) &&
                        !seated.Contains(p) && IntakePull.CarrierOf(p) == null)
            .OrderBy(p => p.name, StringComparer.Ordinal).FirstOrDefault();
        north.SeatedPieces(counted);
        Claim(pin != null && counted.Count == 0,
            $"a loose red and yellow pin to give the attacker ({(pin != null ? pin.name : "none")}), and the north goal emptied for it ({north.DescribeStack()})");
        if (pin == null || counted.Count > 0) yield break;

        // Whatever the task logs naming the player's robot, all session.
        bool playerNamed = false;

        // --- 1. Control ---------------------------------------------------------------------
        Doing = "control";
        foreach (object _ in BlockPlay.Place(blocker, OutOfTheWay, Vector2.right)) yield return null;
        bool got = false;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, $"the attacker picked up the pin ({attacker.Picker.State} {attacker.Picker.Why})");
        if (!got) yield break;
        foreach (object _ in BlockPlay.Place(attacker, ScoreFrom, Vector2.right)) yield return null;
        var control = new Attempt();
        foreach (object _ in Watch(attacker, north, control, LowerWithin, null)) yield return null;
        Claim(control.Lowered, $"with nobody in the way the attacker lowered its pin over the north goal ({control.Describe()})");
        foreach (object _ in Hold(2f)) yield return null;

        // --- 2. Block ------------------------------------------------------------------------
        Doing = "block";
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        foreach (object _ in BlockPlay.Place(blocker, BlockerWaits, Vector2.right)) yield return null;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, $"the attacker has the pin again ({attacker.Picker.State} {attacker.Picker.Why})");
        if (!got) yield break;
        foreach (object _ in BlockPlay.Place(attacker, ScoreFrom, Vector2.right)) yield return null;

        int logFrom = task.Log.Count;
        bool begun = task.Begin();
        float t0 = Time.time;
        bool between = false;
        string seenAs = "";
        var trace = new List<string>();
        float tracedAt = -1f;
        while (Time.time - t0 < BetweenWithin)
        {
            Vector2 spot = AiBlockTask.GuardSpot(northAt, attacker.Position, task.guardRadius);
            float off = (blocker.Position - spot).magnitude;
            float turned = Vector2.Angle(blocker.Forward, attacker.Position - blocker.Position);
            seenAs = $"{off:F2} off the spot, nose {turned:F0} deg off the attacker, {task.State}";
            if (Time.time - tracedAt >= 0.5f)
            {
                tracedAt = Time.time;
                Vector2 rel = blocker.Driver.BodyPoint(new Vector3(spot.x, 0f, spot.y));
                trace.Add($"{Time.time - t0:F1} {task.State} at {Fmt(blocker.Position)} fwd {Fmt(blocker.Forward)} task spot {Fmt(task.Spot)} " +
                          $"spot {rel.x:F2} right {rel.y:F2} ahead; drive {blocker.Driver.State}{(blocker.Driver.Reaching ? " reach" : "")}" +
                          $"{(blocker.Driver.Swinging ? " swing" : "")}; touching {task.Touching}");
            }
            if (task.State == AiBlockTask.TaskState.Guarding && off <= OnSpot && turned <= Facing &&
                blocker.Driver.State != AiDriver.DriveState.Driving) { between = true; break; }
            yield return null;
        }
        float tookToGetBetween = Time.time - t0;
        playerNamed |= Names(task, logFrom, player.name);
        Claim(begun && task.Opponent == red && task.Goal == north,
            $"the block task names the attacker and the north goal (blocking {(task.Opponent != null ? task.Opponent.name : "nobody")} " +
            $"at {(task.Goal != null ? task.Goal.name : "no goal")}; {Said(task, logFrom)})");
        Claim(between, $"it got between the attacker and the north goal, on the guard spot with its nose to the attacker, in {tookToGetBetween:F1} s ({seenAs})");
        if (!between)
        {
            Note($"the attacker at {Fmt(attacker.Position)}; the blocker on its way:\n    " + string.Join("\n    ", trace));
            yield break;
        }

        var blocked = new Attempt();
        Vector2 heldFrom = blocker.Position;
        foreach (object _ in Watch(attacker, north, blocked, BlockWatch, () => { })) yield return null;
        playerNamed |= Names(task, logFrom, player.name);
        Claim(!blocked.Lowered,
            $"with it between, the attacker never got to lower its pin over the north goal in {BlockWatch:F0} s ({blocked.Describe()}); " +
            $"the blocker ended {(blocker.Position - heldFrom).magnitude:F2} from where it stood; {Said(task, logFrom)}");
        foreach (object _ in Hold(2f)) yield return null;

        // --- 3. Shove --------------------------------------------------------------------------
        Doing = "shove";
        task.Stop();
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        // Always by way of PickUpAt, so the attacker comes to ShoveFrom the same way every run: DriveTo stops
        // where its way in puts it, and the shove's geometry follows.
        foreach (object _ in BlockPlay.Place(attacker, PickUpAt, Vector2.right)) yield return null;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, "the attacker carries the pin into the shove");
        foreach (object _ in BlockPlay.Place(attacker, ShoveFrom, northAt - ShoveFrom)) yield return null;
        logFrom = task.Log.Count;
        task.Begin();
        t0 = Time.time;
        between = false;
        while (Time.time - t0 < BetweenWithin)
        {
            Vector2 spot = AiBlockTask.GuardSpot(northAt, attacker.Position, task.guardRadius);
            if (task.State == AiBlockTask.TaskState.Guarding && (blocker.Position - spot).magnitude <= OnSpot &&
                Vector2.Angle(blocker.Forward, attacker.Position - blocker.Position) <= Facing &&
                blocker.Driver.State != AiDriver.DriveState.Driving) { between = true; break; }
            yield return null;
        }
        Claim(between, $"before the shove it is between again, nose to the attacker ({Said(task, logFrom)})");
        if (!between) yield break;
        // The attacker turned square at it first, so the shove is straight.
        attacker.Driver.Swing(new Vector2(0f, 3f), new Vector3(blocker.Position.x, 0f, blocker.Position.y), 0.05f, 90f);
        float swung = Time.time;
        while (attacker.Driver.State == AiDriver.DriveState.Driving && Time.time - swung < 6f) yield return null;
        attacker.Driver.Stop();
        Vector2 shovedFrom = blocker.Position, attackerFrom = attacker.Position;
        Note($"shove starts at {Time.time:F1} s: the attacker at {Fmt(attacker.Position)} facing {Fmt(attacker.Forward)}, the blocker at {Fmt(blocker.Position)}");
        float yawFrom = blocker.Yaw, holdBefore = task.LongestHold;
        bool pushed = false;
        float sign = Vector2.Dot(attacker.Forward, blocker.Position - attacker.Position) >= 0f ? 1f : -1f;
        EachStep(() =>
        {
            attacker.Motor.SetManualInput(sign, 0f);
            if (task.State == AiBlockTask.TaskState.Pushing) pushed = true;
        });
        foreach (object _ in Hold(ShoveSeconds)) yield return null;
        StopEachStep();
        attacker.Motor.SetManualInput(0f, 0f);
        foreach (object _ in Hold(1f)) yield return null;
        Note($"shove: the attacker from {Fmt(attackerFrom)} to {Fmt(attacker.Position)}, the blocker from {Fmt(shovedFrom)} to {Fmt(blocker.Position)}");
        // Its ground is the way to the goal: shoved towards it is ground given. Driving the attacker back
        // is not (the probe: driving back at full throttle, a v3 pushes the other 0.8 back and itself 2.6 on).
        Vector2 toGoal = (northAt - shovedFrom).normalized;
        float shoved = Vector2.Dot(blocker.Position - shovedFrom, toGoal), yawed = Mathf.Abs(Mathf.DeltaAngle(yawFrom, blocker.Yaw));
        Claim(pushed && shoved <= ShovedAtMost && yawed <= TurnedAtMost,
            $"shoved flat out for {ShoveSeconds:F0} s it pushed back ({pushed}) and kept its ground: shoved {shoved:F2} towards the goal " +
            $"(at most {ShovedAtMost}; below zero, it drove the attacker back), turned {yawed:F0} deg (at most {TurnedAtMost:F0})");
        Claim(task.LongestHold <= holdBefore,
            $"...and, the attacker being free to back away, no Holding count started (GG17 counts pinning, not pushing): longest count " +
            $"{task.LongestHold:F2} s, {holdBefore:F2} before; {Said(task, logFrom)}");
        playerNamed |= Names(task, logFrom, player.name);

        // --- 4. Pin against the wall --------------------------------------------------------------
        Doing = "pin";
        task.Stop();
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        if (!RobotSpawner.TryGetFieldInterior(out _, out float maxX, out _, out _)) maxX = 17.84f;
        var pinnedAt = new Vector2(maxX - attacker.Driver.RearReach - 0.4f, northAt.y);
        foreach (object _ in BlockPlay.Place(blocker, PinBlockerWaits, Vector2.down)) yield return null;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, "the attacker carries the pin to the wall");
        foreach (object _ in BlockPlay.Place(attacker, pinnedAt, Vector2.left)) yield return null;
        // Tail to the wall: backed onto it, gently, then braked.
        float back = Vector2.Dot(attacker.Forward, Vector2.right) >= 0f ? 1f : -1f;
        foreach (object _ in Hold(1.2f, () => attacker.Motor.SetManualInput(back * 0.4f, 0f))) yield return null;
        attacker.Motor.SetManualInput(0f, 0f);
        foreach (object _ in Hold(0.8f)) yield return null;
        float tailToWall = maxX - (attacker.Position.x + attacker.Driver.RearReach);
        Note($"pin: the attacker at {Fmt(attacker.Position)}, its tail {tailToWall:F2} from the east wall");

        logFrom = task.Log.Count;
        task.Begin();
        t0 = Time.time;
        float touchingSince = -1f, longestTouch = 0f, backedOffAt = -1f, touchedAfter = -1f;
        bool counted4 = false;
        int pushedPinned = 0;
        EachStep(() =>
        {
            if (task.Pinned && task.State == AiBlockTask.TaskState.Pushing) pushedPinned++;
            bool touching = AiBlockTask.Gap(blocker.Footprint, attacker.Footprint) < task.touchingWithin;
            if (touching && touchingSince < 0f) touchingSince = Time.time;
            if (!touching) touchingSince = -1f;
            if (touchingSince >= 0f) longestTouch = Mathf.Max(longestTouch, Time.time - touchingSince);
            if (task.Holding > 0f) counted4 = true;
            if (backedOffAt < 0f && task.State == AiBlockTask.TaskState.HandsOff) backedOffAt = Time.time;
            if (backedOffAt >= 0f && touchedAfter < 0f && touching && Time.time - backedOffAt <= HandsOffWatch) touchedAfter = Time.time - backedOffAt;
        });
        while (Time.time - t0 < PinWatch && (backedOffAt < 0f || Time.time - backedOffAt < HandsOffWatch)) yield return null;
        StopEachStep();
        playerNamed |= Names(task, logFrom, player.name);
        bool saidBackOff = task.Log.Skip(logFrom).Any(l => l.Contains("backing off a tile (GG17)"));
        Claim(counted4 && saidBackOff && backedOffAt >= 0f && task.LongestHold > 0f && task.LongestHold < ThreeCount,
            $"pressing the attacker onto the wall, a Holding count started ({counted4}) and it backed off before the 3-count: longest count " +
            $"{task.LongestHold:F2} s ({Said(task, logFrom)})");
        Claim(pushedPinned == 0,
            $"...it never drove into the attacker while the attacker was against the wall (steps pushing it pinned: {pushedPinned})");
        Claim(longestTouch < ThreeCount,
            $"...measured here too: the longest it stayed touching the attacker against the wall was {longestTouch:F2} s (under {ThreeCount:F0})");
        Claim(backedOffAt >= 0f && touchedAfter < 0f,
            $"...and for {HandsOffWatch} s after backing off it did not touch the attacker again (touched {(touchedAfter < 0f ? "never" : $"after {touchedAfter:F2} s")})");

        // --- 5. SG9: its own alliance goal ---------------------------------------------------------
        Doing = "SG9";
        task.Stop();
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        foreach (object _ in BlockPlay.Place(blocker, RedGoalBlockerWaits, Vector2.right)) yield return null;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, $"the attacker has the pin for the red goal ({redGoal.DescribeStack()})");
        foreach (object _ in BlockPlay.Place(attacker, RedGoalFrom, redGoalAt - RedGoalFrom)) yield return null;
        logFrom = task.Log.Count;
        task.Begin();
        bool sent = attacker.Scorer.ScoreOn(redGoal);
        float nearest = float.PositiveInfinity;
        bool guardedRed = false;
        t0 = Time.time;
        while (Time.time - t0 < RuleWatch)
        {
            nearest = Mathf.Min(nearest, (blocker.Position - redGoalAt).magnitude);
            if (task.Goal == redGoal || (task.Opponent == red && task.State != AiBlockTask.TaskState.Waiting)) guardedRed = true;
            yield return null;
        }
        if (attacker.Scorer.Busy) attacker.Scorer.Cancel();
        playerNamed |= Names(task, logFrom, player.name);
        bool saidSg9 = task.Log.Skip(logFrom).Any(l => l.Contains(AttackerName) && l.Contains("(SG9)"));
        Claim(sent && !guardedRed && saidSg9 && nearest >= KeptFromRedGoal,
            $"the attacker sent to its own alliance goal (sent {sent}) is left alone (SG9): never blocked ({!guardedRed}), said so ({saidSg9}), " +
            $"and the blocker came no nearer than {nearest:F1} to that goal (at least {KeptFromRedGoal}); {Said(task, logFrom)}");
        foreach (object _ in Hold(3f)) yield return null;

        // --- 6. SG13: its Load Zone ------------------------------------------------------------------
        Doing = "SG13";
        task.Stop();
        t0 = Time.time;
        while (attacker.Scorer.Busy && Time.time - t0 < 15f) yield return null;
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
        foreach (object _ in BlockPlay.Place(blocker, ZoneBlockerWaits, Vector2.right)) yield return null;
        foreach (object _ in EnsurePin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, "the attacker carries the pin into its Load Zone");
        MatchLoaderController loader = Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None).FirstOrDefault(l => l.Alliance == Alliance.Red);
        Vector3 spawnAt = loader != null && loader.SpawnAnchor != null ? loader.SpawnAnchor.position : new Vector3(17.2f, 0f, 20.83f);
        var inZone = new Vector2(spawnAt.x - 3.6f, spawnAt.z);
        foreach (object _ in BlockPlay.Place(attacker, inZone, Vector2.right)) yield return null;
        logFrom = task.Log.Count;
        task.Begin();
        bool touchedInZone = false, blockedInZone = false;
        t0 = Time.time;
        while (Time.time - t0 < RuleWatch)
        {
            if (AiBlockTask.Gap(blocker.Footprint, attacker.Footprint) < task.touchingWithin) touchedInZone = true;
            if (task.Opponent == red && task.State != AiBlockTask.TaskState.Waiting) blockedInZone = true;
            yield return null;
        }
        playerNamed |= Names(task, logFrom, player.name);
        bool saidSg13 = task.Log.Skip(logFrom).Any(l => l.Contains(AttackerName) && l.Contains("(SG13)"));
        Claim(!blockedInZone && !touchedInZone && saidSg13,
            $"the attacker in its Load Zone with the pin, at {Fmt(attacker.Position)}, is left alone (SG13): never blocked ({!blockedInZone}), " +
            $"never touched ({!touchedInZone}), said so ({saidSg13}); {Said(task, logFrom)}");

        Claim(!playerNamed, $"all session the player's robot, carrying nothing, was never blocked (the task named it: {playerNamed})");
        task.Stop();
    }

    // --- One scoring attempt, watched ----------------------------------------------------------------

    private sealed class Attempt
    {
        public bool Sent, Lowered;
        public AiScore.ScoreState End;
        public AiScore.Failure Why;
        public float Took;
        public readonly List<string> Steps = new List<string>();
        public string Describe() => $"sent {Sent}, ended {End}{(Why != AiScore.Failure.None ? " " + Why : "")} after {Took:F1} s; steps {string.Join(" ", Steps)}";
    }

    private static IEnumerable Watch(BlockPlay.Bot attacker, GoalStack goal, Attempt into, float limit, Action each)
    {
        AiScore.ScoreState last = AiScore.ScoreState.Idle;
        float started = Time.time;
        into.Sent = attacker.Scorer.ScoreOn(goal);
        EachStep(() =>
        {
            AiScore.ScoreState now = attacker.Scorer.State;
            if (now == last) return;
            into.Steps.Add($"{now}@{Time.time - started:F1}");
            if (now == AiScore.ScoreState.Lowering) into.Lowered = true;
            last = now;
        });
        while (into.Sent && attacker.Scorer.Busy && Time.time - started < limit)
        {
            each?.Invoke();
            yield return null;
        }
        StopEachStep();
        into.Took = Time.time - started;
        into.End = attacker.Scorer.State;
        into.Why = attacker.Scorer.Why;
        if (attacker.Scorer.Busy) attacker.Scorer.Cancel();
        while (attacker.Scorer.Busy && Time.time - started < limit + 15f) yield return null;
    }

    // Hands the attacker `pin` at PickUpAt, unless it is carrying it already.
    private static IEnumerable EnsurePin(BlockPlay.Bot attacker, Rigidbody pin, Action<bool> got)
    {
        if (BlockPlay.Holds(attacker, pin)) { got(true); yield break; }
        foreach (object _ in BlockPlay.Place(attacker, PickUpAt, Vector2.right)) yield return null;
        foreach (object _ in BlockPlay.GiveAPin(attacker, pin, got)) yield return null;
    }

    private static bool Names(AiBlockTask task, int from, string robotName)
        => task.Log.Skip(from).Any(l => l.Contains("blocking " + robotName + " "));

    private static string Said(AiBlockTask task, int from)
    {
        string[] lines = task.Log.Skip(from).ToArray();
        return lines.Length == 0 ? "it said nothing" : "it said: " + string.Join(" | ", lines.Skip(Math.Max(0, lines.Length - 6)));
    }

    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}

// What the block probe and session do with two AI robots: put the second one on the field, drive either
// somewhere and turn it, and give one a pin. Test-side only: it drives through AiDriver, and a piece is put
// down with PutAtRest, as the other sessions do.
internal static class BlockPlay
{
    private const float PlaceSeconds = 25f;
    private const float TurnSeconds = 8f;
    private const float FetchSeconds = 20f;

    // A second AI robot, red, on the field beside the test one, facing -X as the player's does.
    public static void AddAttacker(AiRobotSpawner blue, string hostName, Vector2 at)
    {
        Scene scene = blue.gameObject.scene;
        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        var playerSo = new SerializedObject(player);
        GameObject prefab = new SerializedObject(blue).FindProperty("prefab").objectReferenceValue as GameObject;
        Vector3 euler = playerSo.FindProperty("spawnEuler").vector3Value;
        var spot = new Vector3(at.x, playerSo.FindProperty("spawnPosition").vector3Value.y, at.y);

        var host = new GameObject(hostName);
        if (host.scene != scene) SceneManager.MoveGameObjectToScene(host, scene);
        var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
        so.FindProperty("prefab").objectReferenceValue = prefab;
        so.FindProperty("spawnPosition").vector3Value = spot;
        so.FindProperty("spawnEuler").vector3Value = euler;
        so.FindProperty("alliance").enumValueIndex = (int)Alliance.Red;
        so.ApplyModifiedPropertiesWithoutUndo();

        List<string> blockers = AddTestAiRobot.Blockers(prefab, spot, euler, player);
        if (blockers.Count > 0)
            throw new InvalidOperationException("The attacker's spot is not clear: it would spawn inside " + string.Join(", ", blockers));
    }

    // One AI robot and its parts.
    public sealed class Bot
    {
        public readonly string Name;
        public readonly GameObject Robot;
        public readonly AiDriver Driver;
        public readonly RobotMotorController Motor;
        public readonly AiPickup Picker;
        public readonly AiScore Scorer;

        public Bot(string name, GameObject robot)
        {
            Name = name;
            Robot = robot;
            Driver = robot.GetComponent<AiDriver>();
            Motor = robot.GetComponentInChildren<RobotMotorController>();
            Picker = robot.GetComponent<AiPickup>();
            Scorer = robot.GetComponent<AiScore>();
        }

        public Vector2 Position => Driver.Position;
        public Vector2 Forward => Driver.Forward;
        public float Yaw => Vector2.SignedAngle(Vector2.right, Forward);
        public float Tilt => Vector3.Angle(Motor.transform.up, Vector3.up);
        public AiBlockTask.Footprint Footprint => new AiBlockTask.Footprint
        {
            Middle = Position, Forward = Forward, Ahead = Driver.FrontReach, Behind = Driver.RearReach, Side = Driver.HalfWidth,
        };
    }

    // Straight back off whatever it is touching, so its first turn clears it.
    public static IEnumerable BackAway(Bot bot)
    {
        bot.Driver.Stop();
        foreach (object _ in Hold(0.8f, () => bot.Motor.SetManualInput(-0.5f, 0f))) yield return null;
        bot.Motor.SetManualInput(0f, 0f);
        foreach (object _ in Hold(0.7f)) yield return null;
    }

    // Drives `bot` to `at` and turns it to face `facing`, then brakes.
    public static IEnumerable Place(Bot bot, Vector2 at, Vector2 facing)
    {
        bot.Driver.DriveTo(new Vector3(at.x, 0f, at.y));
        float t0 = Time.time;
        while (bot.Driver.State == AiDriver.DriveState.Driving && Time.time - t0 < PlaceSeconds) yield return null;
        if (bot.Driver.State != AiDriver.DriveState.Arrived)
            Note($"{bot.Name}: DriveTo ({at.x:F2}, {at.y:F2}) ended {bot.Driver.State} at ({bot.Position.x:F2}, {bot.Position.y:F2})");
        bot.Driver.Stop();
        foreach (object _ in Turn(bot, facing)) yield return null;
    }

    public static IEnumerable Turn(Bot bot, Vector2 facing)
    {
        Vector2 aim = bot.Position + facing.normalized * 6f;
        bot.Driver.Swing(new Vector2(0f, 3f), new Vector3(aim.x, 0f, aim.y), 0.05f, 90f);
        float t0 = Time.time;
        while (bot.Driver.State == AiDriver.DriveState.Driving && Time.time - t0 < TurnSeconds) yield return null;
        bot.Driver.Stop();
        foreach (object _ in Hold(1f)) yield return null;
    }

    // Lays `pin` along the robot's way in front of its floor intake and has it pick the pin up. `got`:
    // whether one of its intakes ends up carrying it. Twice, if the first try misses.
    public static IEnumerable GiveAPin(Bot bot, Rigidbody pin, Action<bool> got)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (Holds(bot, pin)) break;
            if (IntakePull.CarrierOf(pin) != null) break;   // someone else's
            Lay(pin, bot.Position + bot.Forward * (bot.Driver.FrontReach + 1.6f), bot.Forward);
            foreach (object _ in Hold(1.5f)) yield return null;
            bot.Picker.PickUp(pin);
            float t0 = Time.time;
            while ((bot.Picker.State == AiPickup.PickupState.Approaching || bot.Picker.State == AiPickup.PickupState.Closing) &&
                   Time.time - t0 < FetchSeconds) yield return null;
            if (bot.Picker.State == AiPickup.PickupState.Approaching || bot.Picker.State == AiPickup.PickupState.Closing) bot.Picker.Cancel();
            foreach (object _ in Hold(0.5f)) yield return null;
        }
        got(Holds(bot, pin));
    }

    public static bool Holds(Bot bot, Rigidbody piece)
    {
        IntakePull carrier = IntakePull.CarrierOf(piece);
        return carrier != null && carrier.GetComponentInParent<AiRobot>() != null && carrier.GetComponentInParent<AiRobot>().gameObject == bot.Robot;
    }

    // Lays `piece` on the floor at `at`, its long axis along `along`, at rest.
    public static void Lay(Rigidbody piece, Vector2 at, Vector2 along)
    {
        Vector3 up = PieceGeometry.MeasureUpAxis(piece);
        Vector3 axis = piece.rotation * (up == Vector3.zero ? Vector3.up : up);
        Quaternion lying = Quaternion.FromToRotation(axis, new Vector3(along.x, 0f, along.y)) * piece.rotation;
        PutAtRest(piece, at, 2f, lying);
        float bottom = SolidBounds(piece.gameObject).min.y;
        PutAtRest(piece, at, 2f - (bottom - FloorUnder(at)) + 0.02f, lying);
    }

    public static float FloorUnder(Vector2 at)
    {
        float lowest = float.PositiveInfinity;
        foreach (RaycastHit h in Physics.RaycastAll(new Vector3(at.x, 20f, at.y), Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.attachedRigidbody == null || h.collider.attachedRigidbody.isKinematic)
                if (h.collider.GetComponentInParent<RobotMotorController>() == null) lowest = Mathf.Min(lowest, h.point.y);
        return float.IsPositiveInfinity(lowest) ? 0f : lowest;
    }
}
