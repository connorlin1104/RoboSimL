using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// Slice 3f of Docs/Autonomous-Opponents.md, the part measured first: what one 654V_v3 can do to stop
// another scoring. A PROBE. It measures, and claims nothing about the game (only that it found what it
// measures with). Not in validate-all.
//
// Two AI robots on LiteScene: the test AI robot, blue, is the BLOCKER; a second one, red, put on the
// field by this probe, is the ATTACKER. The player's own robot stays parked at its spawn.
//
//   1. PUSH CONTESTS on open floor. The blocker parked side-on, parked nose-on, and nose-on driving
//      back; the attacker drives into it at full throttle for 3 s. How far the blocker is shoved,
//      how far the attacker gets, and how far either tips.
//   2. A SCORE with nobody in the way: the attacker picks up a pin and AiScore takes it to the north
//      goal (its starting pin taken off, so a pin goes on). Where the attacker stands as it lowers
//      the pin (its STANCE), and how long the score takes.
//   3. The same score with the blocker parked in that stance: broadside, then nose-out. Did the
//      attacker score, how long it took, how far it shoved the blocker.
//
//   Unity -batchmode -projectPath . -executeMethod AiBlockProbe.RunBatch -logFile <log>
//
// The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiBlockProbe
{
    private const string Name = "AiBlockProbe";
    private const string AttackerHost = "AiBlockProbe Attacker";

    // LiteScene's open floor: the line z = -1 between x = -8 and x = 4 is clear of every loose piece
    // (the census, 12-09) and at least 5 units from the central and north goals.
    private static readonly Vector2 AttackerSpawn = new Vector2(4f, -1f);
    private static readonly Vector2 BlockerAt = new Vector2(-5f, -1f);
    private static readonly Vector2 AttackerAt = new Vector2(3f, -1f);
    private static readonly Vector2 ScoreFrom = new Vector2(-2f, -1f);
    private static readonly Vector2 OutOfTheWay = new Vector2(-12f, 3f);
    private static readonly Vector2 Staging = new Vector2(-6f, 5f);   // the attacker, while the blocker parks

    private const float PushSeconds = 3f;
    private const float AfterSeconds = 1.5f;
    private const float ReachSeconds = 8f;
    private const float FetchSeconds = 20f;
    private const float ScoreSeconds = 75f;

    static AiBlockProbe() => Register(Name, Session, () => RestoreSelectedModel(Name), 2400);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, AttackerHost, AttackerSpawn);
        Begin(Name);
    }

    private static BlockPlay.Bot blocker, attacker;
    private static readonly StringBuilder Table = new StringBuilder();

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        GameObject blue = null, red = null;
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None))
        {
            if (s.SpawnedRobot == null) continue;
            Alliance a = RobotAlliance.Of(s.SpawnedRobot.transform);
            if (a == Alliance.Blue) blue = s.SpawnedRobot;
            else if (a == Alliance.Red) red = s.SpawnedRobot;
        }
        GoalStack north = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == "GoalNeutralNorth");
        Claim(blue != null && red != null && north != null,
            $"found the blue blocker ({blue != null}), the red attacker ({red != null}) and the north goal ({north != null})");
        if (blue == null || red == null || north == null) yield break;
        blocker = new BlockPlay.Bot("blocker", blue);
        attacker = new BlockPlay.Bot("attacker", red);
        Note($"blocker at {Fmt(blocker.Position)} facing {Fmt(blocker.Forward)}; attacker at {Fmt(attacker.Position)} facing {Fmt(attacker.Forward)}; " +
             $"v3 reaches {blocker.Driver.FrontReach:F2} ahead, {blocker.Driver.RearReach:F2} behind, {blocker.Driver.HalfWidth:F2} each side; " +
             $"turn radius {blocker.Driver.TurnRadius:F2}");
        Vector2 goal = Flat(FieldLayout.PositionOf(north));
        Note($"north goal at {Fmt(goal)}");

        // --- 1. Push contests ------------------------------------------------------------------
        Table.AppendLine("PUSH CONTESTS (attacker full throttle for 3 s, then 1.5 s let go):");
        var contests = new (string name, bool sideOn, bool pushBack)[]
        {
            ("side-on, braked", true, false),
            ("nose-on, braked", false, false),
            ("nose-on, driving back", false, true),
        };
        foreach (var c in contests)
        {
            Doing = "push: " + c.name;
            foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
            foreach (object _ in BlockPlay.Place(attacker, AttackerAt + Vector2.right * 3f, Vector2.left)) yield return null;
            foreach (object _ in BlockPlay.Place(blocker, BlockerAt, c.sideOn ? Vector2.up : Vector2.right)) yield return null;
            foreach (object _ in BlockPlay.Place(attacker, AttackerAt, Vector2.left)) yield return null;

            Vector2 bWas = blocker.Position, aWas = attacker.Position;
            float bYaw = blocker.Yaw;
            float aSign = Vector2.Dot(attacker.Forward, Vector2.left) >= 0f ? 1f : -1f;
            float bSign = Vector2.Dot(blocker.Forward, Vector2.right) >= 0f ? 1f : -1f;
            float bTilt = 0f, aTilt = 0f, aTop = 0f, bTop = 0f;
            Vector2 aLast = aWas, bLast = bWas;
            float contactAt = -1f, started = Time.time;
            float gapAtStart = AiBlockTask.Gap(attacker.Footprint, blocker.Footprint);
            EachStep(() =>
            {
                attacker.Motor.SetManualInput(aSign, 0f);
                if (c.pushBack) blocker.Motor.SetManualInput(bSign, 0f);
                float dt = Time.fixedDeltaTime;
                aTop = Mathf.Max(aTop, (attacker.Position - aLast).magnitude / dt);
                bTop = Mathf.Max(bTop, (blocker.Position - bLast).magnitude / dt);
                aLast = attacker.Position;
                bLast = blocker.Position;
                aTilt = Mathf.Max(aTilt, attacker.Tilt);
                bTilt = Mathf.Max(bTilt, blocker.Tilt);
                if (contactAt < 0f && AiBlockTask.Gap(attacker.Footprint, blocker.Footprint) < 0.05f) contactAt = Time.time - started;
            });
            foreach (object _ in Hold(PushSeconds)) yield return null;
            StopEachStep();
            attacker.Motor.SetManualInput(0f, 0f);
            blocker.Motor.SetManualInput(0f, 0f);
            foreach (object _ in Hold(AfterSeconds)) yield return null;

            Vector2 shove = blocker.Position - bWas;
            float along = Vector2.Dot(shove, Vector2.left), across = Mathf.Abs(Vector2.Dot(shove, Vector2.up));
            float advance = Vector2.Dot(attacker.Position - aWas, Vector2.left);
            float turned = Mathf.Abs(Mathf.DeltaAngle(bYaw, blocker.Yaw));
            string row = $"  {c.name}: gap {gapAtStart:F2} at the start, contact after {contactAt:F2} s; blocker shoved {shove.magnitude:F2} " +
                         $"({along:F2} along the push, {across:F2} across), turned {turned:F0} deg; attacker got {advance:F2} along; " +
                         $"top speeds attacker {aTop:F1} blocker {bTop:F1} u/s; most tilt attacker {aTilt:F1} blocker {bTilt:F1} deg";
            Table.AppendLine(row);
            Note(row);
        }
        foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;

        // --- 2 and 3. Scores ---------------------------------------------------------------------
        var counted = new List<Rigidbody>();
        north.SeatedPieces(counted);
        Rigidbody pin = counted.FirstOrDefault(p => p.name.StartsWith("Pin", StringComparison.Ordinal));
        Claim(pin != null, $"the north goal starts with a pin to take off for the attacker ({north.DescribeStack()})");
        if (pin == null) yield break;

        Table.AppendLine("SCORES on the north goal (the attacker's AiScore; its starting pin taken off and given to the attacker):");
        Vector2 stance = Vector2.zero, stanceFacing = Vector2.zero;
        bool haveStance = false;
        var runs = new (string name, int how)[] { ("nobody in the way", 0), ("blocker broadside in the stance", 1), ("blocker nose-out in the stance", 2), ("nobody in the way, again", 0) };
        foreach (var run in runs)
        {
            Doing = "score: " + run.name;
            if (run.how > 0 && !haveStance) { Note($"{run.name}: skipped, no stance measured"); continue; }

            // The blocker out of the way, or into the stance with the attacker parked clear of its route.
            foreach (object _ in BlockPlay.BackAway(attacker)) yield return null;
            if (run.how == 0) foreach (object _ in BlockPlay.Place(blocker, OutOfTheWay, Vector2.right)) yield return null;
            else
            {
                foreach (object _ in BlockPlay.Place(attacker, Staging, Vector2.right)) yield return null;
                foreach (object _ in Stand(blocker, goal, stance, run.how == 1)) yield return null;
            }
            Vector2 bWas = blocker.Position;
            float bYaw = blocker.Yaw;
            Note($"{run.name}: blocker at {Fmt(blocker.Position)} facing {Fmt(blocker.Forward)}, {(blocker.Position - goal).magnitude:F2} from the goal's axis" +
                 (run.how > 0 ? $", {(blocker.Position - stance).magnitude:F2} off the stance" : ""));

            foreach (object _ in BlockPlay.Place(attacker, ScoreFrom, Vector2.right)) yield return null;

            // The pin, lying along the attacker's way in front of its floor intake.
            if (IntakePull.CarrierOf(pin) == null)
            {
                BlockPlay.Lay(pin, attacker.Position + attacker.Forward * (attacker.Driver.FrontReach + 1.6f), attacker.Forward);
                foreach (object _ in Hold(1.5f)) yield return null;
                attacker.Picker.PickUp(pin);
                float t0 = Time.time;
                while ((attacker.Picker.State == AiPickup.PickupState.Approaching || attacker.Picker.State == AiPickup.PickupState.Closing) &&
                       Time.time - t0 < FetchSeconds) yield return null;
                if (attacker.Picker.State == AiPickup.PickupState.Approaching || attacker.Picker.State == AiPickup.PickupState.Closing) attacker.Picker.Cancel();
                foreach (object _ in Hold(0.5f)) yield return null;
            }
            IntakePull carrier = IntakePull.CarrierOf(pin);
            bool holds = carrier != null && carrier.GetComponentInParent<AiRobot>() != null &&
                         carrier.GetComponentInParent<AiRobot>().gameObject == attacker.Robot;
            if (!holds) { Note($"{run.name}: the attacker did not get the pin ({attacker.Picker.State} {attacker.Picker.Why}); skipped"); continue; }

            // Score, watching every step.
            var states = new List<string>();
            AiScore.ScoreState last = AiScore.ScoreState.Idle;
            float started = Time.time, nearest = float.PositiveInfinity, bMost = 0f;
            Vector2 lowerAt = Vector2.zero, lowerFacing = Vector2.zero;
            bool lowered = false;
            bool sent = attacker.Scorer.ScoreOn(north);
            EachStep(() =>
            {
                AiScore.ScoreState now = attacker.Scorer.State;
                if (now != last)
                {
                    states.Add($"{now}@{Time.time - started:F1}");
                    if (now == AiScore.ScoreState.Lowering && !lowered)
                    {
                        lowered = true;
                        lowerAt = attacker.Position;
                        lowerFacing = attacker.Forward;
                    }
                    last = now;
                }
                nearest = Mathf.Min(nearest, AiBlockTask.Gap(attacker.Footprint, blocker.Footprint));
                bMost = Mathf.Max(bMost, (blocker.Position - bWas).magnitude);
            });
            while (sent && attacker.Scorer.Busy && Time.time - started < ScoreSeconds) yield return null;
            StopEachStep();
            if (attacker.Scorer.Busy) attacker.Scorer.Cancel();
            float took = Time.time - started;
            foreach (object _ in Hold(1f)) yield return null;

            north.SeatedPieces(counted);
            bool seated = counted.Contains(pin);
            if (run.how == 0 && lowered && !haveStance)
            {
                haveStance = true;
                stance = lowerAt;
                stanceFacing = lowerFacing;
            }
            Vector2 radial = (lowerAt - goal).normalized;
            string row = $"  {run.name}: {(sent ? attacker.Scorer.State.ToString() : "refused")} {(attacker.Scorer.Why != AiScore.Failure.None ? attacker.Scorer.Why.ToString() : "")} " +
                         $"in {took:F1} s; pin {(seated ? "ON the goal" : "not on the goal")}; " +
                         (lowered ? $"lowered from {Fmt(lowerAt)}, {(lowerAt - goal).magnitude:F2} from the axis, facing {Vector2.Angle(lowerFacing, radial):F0} deg off straight out; " : "never lowered; ") +
                         $"robots came within {nearest:F2}; blocker shoved up to {bMost:F2}, ended {(blocker.Position - bWas).magnitude:F2} off, turned {Mathf.Abs(Mathf.DeltaAngle(bYaw, blocker.Yaw)):F0} deg; " +
                         $"steps {string.Join(" ", states)}";
            Table.AppendLine(row);
            Note(row);
            if (attacker.Scorer.Busy || attacker.Scorer.State == AiScore.ScoreState.Failed)
                foreach (object _ in Hold(2f)) yield return null;
        }

        if (haveStance)
            Table.AppendLine($"STANCE: the attacker lowers with the middle of its wheels {(stance - goal).magnitude:F2} from the goal's axis, " +
                             $"facing {Vector2.Angle(stanceFacing, (stance - goal).normalized):F0} deg off straight out from the goal");
        Note("\n" + Table);
    }

    // --- Moving the robots ------------------------------------------------------------------------

    // Parks the blocker with the middle of its wheels on `stance`: broadside (its side to the goal's
    // way out through the stance) or nose-out (its tail to the goal). It comes in along the facing it
    // ends with, so it does no turning near the goal.
    private static IEnumerable Stand(BlockPlay.Bot bot, Vector2 goal, Vector2 stance, bool broadside)
    {
        Vector2 radial = (stance - goal).normalized;
        Vector2 tangent = new Vector2(-radial.y, radial.x);
        if (broadside)
        {
            foreach (object _ in BlockPlay.Place(bot, stance - tangent * 4f, tangent)) yield return null;
            bot.Driver.Reach(new Vector2(0f, 0.01f), new Vector3(stance.x, 0f, stance.y), 2f);
        }
        else
        {
            foreach (object _ in BlockPlay.Place(bot, stance + radial * 4f, radial)) yield return null;
            bot.Driver.Reach(new Vector2(0f, -0.01f), new Vector3(stance.x, 0f, stance.y), 2f);
        }
        float t0 = Time.time;
        while (bot.Driver.State == AiDriver.DriveState.Driving && Time.time - t0 < ReachSeconds) yield return null;
        bot.Driver.Stop();
        foreach (object _ in Hold(1f)) yield return null;
    }

    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}
