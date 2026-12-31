using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// The Aggression knob (AiBlockTask.aggression, slice 7a of Docs/Autonomous-Opponents.md) on a real field: a Play
// session on LiteScene with the test AI robot, blue, as the blocker, and a second AI robot, red, standing still in
// open floor with a red and yellow pin. Nobody moves the attacker, so what changes is only the knob.
//
//   1. Price. The same block, nobody having moved: at 0.5 worth half of what it is at 1, in the same seconds; at 0
//      no offer at all, and no way listed for sharing out the jobs either.
//   2. Never. Told to block at 0: it stays Waiting and stays where it is.
//   3. Blocks. At 1, from the same spot: it names the attacker and gets to it.
//   4. Lets go. Turned to 0 while it blocks: the block is over, and it does not come back.
//   5. A half still blocks: 0.5 makes a block worth less, it does not switch it off.
//   6. The chooser. Playing for itself, at 1 it is offered the block; at 0 it is not, and never takes it.
//   7. Following on purpose, a test mode, goes on at 0.
//
// Usage: Unity -batchmode -projectPath . -executeMethod AiAggressionSessionValidation.RunBatch
//        -aiPlayOut <file> [-aiPlayFailFast]   (editor closed; no -quit: the session exits itself)
[InitializeOnLoad]
public static class AiAggressionSessionValidation
{
    private const string Name = "AiAggressionSessionValidation";

    // As AiBlockTaskSessionValidation's, where the reasons for them are.
    private static readonly Vector2 AttackerSpawn = new Vector2(4f, -1f);
    private static readonly Vector2 PickUpAt = new Vector2(-10f, -6f);
    private static readonly Vector2 AttackerStands = new Vector2(-5.5f, -3.5f);
    private static readonly Vector2 BlockerWaits = new Vector2(-2f, 2f);

    private const float StaysFor = 5f;         // seconds it is watched not blocking: it looks for a block every 0.5 s
    private const float StayedWithin = 0.5f;   // units it may settle, told not to block
    private const float LetsGoWithin = 1.5f;   // seconds: it looks again every 0.5 s
    private const float GetsThereWithin = 12f;  // it took 3 to 4 s in AiBlockTaskSessionValidation
    private const float OfferedWithin = 10f;   // seconds the chooser may take to ask its four tasks
    private const float Near = 1f;             // units off the guard spot that count as there

    static AiAggressionSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 1200);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, "AiAggressionSession Attacker", AttackerSpawn);
        Begin(Name);
    }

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
            if (RobotAlliance.Of(s.SpawnedRobot.transform) == Alliance.Blue) blue = s.SpawnedRobot;
            else red = s.SpawnedRobot;
        }
        AiBlockTask task = blue != null ? blue.GetComponent<AiBlockTask>() : null;
        AiChooser chooser = blue != null ? blue.GetComponent<AiChooser>() : null;
        // The north goal's own pin goes off the field, so the attacker's is worth something to red there; as
        // AiBlockTaskSessionValidation does.
        var counted = new List<Rigidbody>();
        var seated = new HashSet<Rigidbody>();
        foreach (GoalStack g in Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None))
        {
            g.SeatedPieces(counted);
            if (g.name == "GoalNeutralNorth") foreach (Rigidbody onNorth in counted) onNorth.gameObject.SetActive(false);
            else seated.UnionWith(counted);
        }
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => GamePiece.IsPiece(p.gameObject) && p.name.StartsWith("PinRedYellow", StringComparison.Ordinal) &&
                        !seated.Contains(p) && IntakePull.CarrierOf(p) == null)
            .OrderBy(p => p.name, StringComparer.Ordinal).FirstOrDefault();
        Claim(task != null && chooser != null && red != null && pin != null,
            $"found the blocker, its block task and chooser, the attacker and a pin for it ({task != null}, {chooser != null}, {red != null}, {pin != null})");
        if (task == null || chooser == null || red == null || pin == null) yield break;
        red.name = "Attacker (red)";
        var blocker = new BlockPlay.Bot("blocker", blue);
        var attacker = new BlockPlay.Bot("attacker", red);
        float oddsAtFirst = task.blockOdds;

        foreach (object _ in BlockPlay.Place(attacker, PickUpAt, Vector2.right)) yield return null;
        bool got = false;
        foreach (object _ in BlockPlay.GiveAPin(attacker, pin, ok => got = ok)) yield return null;
        Claim(got, $"the attacker picked up the pin ({attacker.Picker.State} {attacker.Picker.Why})");
        if (!got) yield break;
        foreach (object _ in BlockPlay.Place(attacker, AttackerStands, Vector2.right)) yield return null;
        foreach (object _ in BlockPlay.Place(blocker, BlockerWaits, Vector2.right)) yield return null;

        // --- 1. Price ---------------------------------------------------------------------------
        Doing = "price";
        AiChooser.Offer full = At(task, 1f), half = At(task, 0.5f), none = At(task, 0f);
        int waysAtNone = task.Ways.Count;
        AiChooser.Offer again = At(task, 1f);
        Claim(full.Any && full.Rate == again.Rate, $"at 1 a block is worth something, the same asked twice ({full}; {again})");
        if (!full.Any) yield break;     // nothing below means anything without a block to make
        Claim(half.Any && Mathf.Abs(half.Rate - full.Rate / 2f) < 0.001f && Mathf.Abs(half.Points - full.Points / 2f) < 0.001f &&
              Mathf.Abs(half.Seconds - full.Seconds) < 0.001f,
            $"at 0.5 the same block is worth half, in the same seconds ({half} against {full})");
        Claim(!none.Any && waysAtNone == 0, $"at 0 there is no block to offer, and no way to share out ({none}, {waysAtNone} ways)");

        // Driving skill (slice 7b): a slower drive there is allowed for.
        blocker.Driver.drivingSkill = AiDriver.LeastSkill;
        AiChooser.Offer slow = At(task, 1f);
        blocker.Driver.drivingSkill = 1f;
        float drive = full.Seconds - task.blockSeconds;
        Claim(drive > 0.5f && Mathf.Abs(slow.Seconds - task.blockSeconds - drive / AiDriver.RouteShare(AiDriver.LeastSkill)) < 0.01f,
            $"at the least driving skill the drive to the block is reckoned longer ({drive:F2} s, then {slow.Seconds - task.blockSeconds:F2})");

        // --- 2. Never ---------------------------------------------------------------------------
        Doing = "never";
        task.aggression = 0f;
        Vector2 from = blocker.Position;
        float farthest = 0f;
        bool began = task.Begin(), named = false;
        foreach (object _ in Hold(StaysFor))
        {
            farthest = Mathf.Max(farthest, (blocker.Position - from).magnitude);
            named |= task.State != AiBlockTask.TaskState.Waiting;
            yield return null;
        }
        Claim(began && !named && task.Opponent == null && farthest <= StayedWithin,
            $"told to block at 0, it waited {StaysFor:F0} s where it was (began {began}, blocked {named}, moved {farthest:F2} at the most)");

        // --- 3. Blocks --------------------------------------------------------------------------
        Doing = "blocks";
        task.aggression = 1f;
        var there = new Reached();
        foreach (object _ in Get(task, blocker, there)) yield return null;
        Claim(there.Yes && task.Opponent == red,
            $"turned up to 1 it blocked the attacker, and got to it in {there.Took:F1} s ({there.Off:F2} off its spot, {task.State})");

        // --- 4. Lets go -------------------------------------------------------------------------
        Doing = "lets go";
        task.aggression = 0f;
        float t0 = Time.time;
        while (!task.Idle && Time.time - t0 < LetsGoWithin) yield return null;
        float letGo = Time.time - t0;
        bool idle = task.Idle, back = false;
        foreach (object _ in Hold(StaysFor)) { back |= !task.Idle; yield return null; }
        Claim(idle && !back, $"turned to 0 while it blocked, it let go in {letGo:F1} s and did not come back in {StaysFor:F0} s (let go {idle}, came back {back})");

        // --- 5. A half ---------------------------------------------------------------------------
        Doing = "a half";
        task.Stop();
        foreach (object _ in BlockPlay.BackAway(blocker)) yield return null;
        foreach (object _ in BlockPlay.Place(blocker, BlockerWaits, Vector2.right)) yield return null;
        task.aggression = 0.5f;
        task.Begin();
        foreach (object _ in Get(task, blocker, there)) yield return null;
        Claim(there.Yes && task.Opponent == red, $"at 0.5, told to block, it still did, there in {there.Took:F1} s ({there.Off:F2} off its spot, {task.State})");
        task.Stop();

        // --- 6. The chooser ----------------------------------------------------------------------
        Doing = "the chooser";
        foreach (object _ in BlockPlay.BackAway(blocker)) yield return null;
        task.aggression = 1f;
        Claim(chooser.Begin(), "the chooser started");
        t0 = Time.time;
        bool offered = false;
        while (!offered && Time.time - t0 < OfferedWithin)
        {
            offered = chooser.Offers[AiChooser.BlockTask].Any;
            yield return null;
        }
        Claim(offered, $"playing for itself at 1, it was offered the block after {Time.time - t0:F1} s ({chooser.Offers[AiChooser.BlockTask]})");
        task.aggression = 0f;
        foreach (object _ in Hold(LetsGoWithin)) yield return null;
        bool offeredAtNone = false, took = false;
        foreach (object _ in Hold(StaysFor))
        {
            offeredAtNone |= chooser.Offers[AiChooser.BlockTask].Any;
            took |= chooser.Doing == AiChooser.BlockTask;
            yield return null;
        }
        Claim(!offeredAtNone && !took && BlockPlay.Holds(attacker, pin),
            $"at 0 it was not offered it and never took it in {StaysFor:F0} s, the attacker still carrying " +
            $"(offered {offeredAtNone}, took it {took}, carrying {BlockPlay.Holds(attacker, pin)}; doing {chooser.DoingName})");
        chooser.Stop();

        // --- 7. Following on purpose -----------------------------------------------------------------
        Doing = "following";
        task.followOnPurpose = true;
        bool following = task.Begin() && task.Opponent != null && !task.Idle;
        Claim(following, $"following on purpose goes on at 0 ({task.State}, {(task.Opponent != null ? task.Opponent.name : "nobody")})");
        task.Stop();
        Claim(task.blockOdds == oddsAtFirst, $"blockOdds, slice 8's to tune, was left alone ({oddsAtFirst} and {task.blockOdds})");
    }

    private static AiChooser.Offer At(AiBlockTask task, float aggression)
    {
        task.aggression = aggression;
        return task.Price();
    }

    private sealed class Reached { public bool Yes; public float Took, Off; }

    // Until the blocker is on its guard spot, blocking.
    private static IEnumerable Get(AiBlockTask task, BlockPlay.Bot blocker, Reached into)
    {
        float t0 = Time.time;
        into.Yes = false;
        while (!into.Yes && Time.time - t0 < GetsThereWithin)
        {
            into.Off = (blocker.Position - task.Spot).magnitude;
            into.Yes = !task.Idle && into.Off <= Near;
            yield return null;
        }
        into.Took = Time.time - t0;
    }
}
