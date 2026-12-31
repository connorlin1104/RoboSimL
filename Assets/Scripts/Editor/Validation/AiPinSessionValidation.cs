using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless: the block task PINNING ON PURPOSE on the lite field (AiBlockTask.pinOnPurpose,
// the test mode Connor asked for 12-12 to watch and record), checked on where the robots really are.
//
// The test AI robot, blue, pins; a second AI robot, red, parked BROADSIDE to the north wall 4 units off it, is
// pinned. Broadside on purpose: pushed square into a wall it meets it with its side, which the GG17 Pinning
// reading does not count (its way out along its length stays open), and a pin keyed on that reading would
// push it forever. The player's robot stays parked at its spawn, farther off.
//
//   1. It pushes red against the wall, and holds it there pinSeconds.
//   2. It gets a tile away inside the 3-count: from the moment it had red against the wall to a tile apart.
//   3. Hands off for handsOffSeconds (it does not touch red again inside that).
//   4. Then it pins red again.
//   And all session it never goes for the player's robot.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPinSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiPinSessionValidation
{
    private const string Name = "AiPinSessionValidation";
    private const string TargetHost = "AiPinSession Target";

    // 4 units off the north wall (z = -11.94), 10 from the North Toggle's middle and 16 from the north goal.
    private static readonly Vector2 TargetSpawn = new Vector2(4f, -1f);   // AiBlockTaskSessionValidation's open floor
    private static readonly Vector2 TargetAt = new Vector2(-10f, -7.94f);
    private const float FirstPinWithin = 25f;
    private const float HeldSlack = 0.25f;      // seconds past pinSeconds the hold may last (a step or a few)
    private const float ThreeCount = 3f;
    private const float AgainWithin = 30f;      // seconds after backing off for the second pin

    private const string SlowName = "AiPinSessionValidation slow driver";

    static AiPinSessionValidation()
    {
        Register(Name, () => Session(1f), () => RestoreSelectedModel(Name), 1500);
        Register(SlowName, () => Session(AiDriver.LeastSkill), () => RestoreSelectedModel(SlowName), 1500);
    }

    public static void RunBatch() => Start(Name);

    // The same with the least driving skill (slice 7b): slow on its routes, it must still be away inside the 3-count.
    public static void RunBatchSlow() => Start(SlowName);

    private static void Start(string name)
    {
        AiRobotSpawner blue = StartAiSession(name);
        BlockPlay.AddAttacker(blue, TargetHost, TargetSpawn);
        Begin(name);
    }

    private static IEnumerator Session(float drivingSkill)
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
        RobotMotorController playerMotor = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None)
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        GameObject player = playerMotor != null ? playerMotor.GetComponentInParent<RobotAlliance>()?.gameObject : null;
        AiBlockTask task = blue != null ? blue.GetComponent<AiBlockTask>() : null;
        Claim(blue != null && red != null && player != null && task != null, "found the blue pinner and its block task, the red robot and the player's robot");
        if (blue == null || red == null || player == null || task == null) yield break;
        var pinner = new BlockPlay.Bot("pinner", blue);
        pinner.Driver.drivingSkill = drivingSkill;
        var target = new BlockPlay.Bot("target", red);
        foreach (object _ in BlockPlay.Place(target, TargetAt, Vector2.right)) yield return null;
        RobotSpawner.TryGetFieldInterior(out _, out _, out float minZ, out _);
        float sideOff = target.Position.y - minZ - target.Driver.HalfWidth;
        Claim(Mathf.Abs(Vector2.Dot(target.Forward, Vector2.up)) < 0.2f && sideOff > 1.5f,
            $"red stands broadside to the north wall, {sideOff:F2} of floor between its side and the wall (facing {target.Forward.x:F2}, {target.Forward.y:F2})");
        float playerFrom = (Flat(player.transform.position) - pinner.Position).magnitude, targetFrom = (target.Position - pinner.Position).magnitude;
        Note($"from the pinner: red {targetFrom:F1}, the player's robot {playerFrom:F1}");

        // --- 1. The first pin ----------------------------------------------------------------------
        Doing = "the first pin";
        task.pinOnPurpose = true;
        float pinSeconds = task.pinSeconds;
        bool begun = task.Begin();
        float t0 = Time.time, againstAt = float.NaN, apartAt = float.NaN, backedAt = float.NaN;
        bool playerNamed = false;
        int noted = 0;
        float wallGapAtPin = float.NaN;
        while (Time.time - t0 < FirstPinWithin + 10f)
        {
            for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
            playerNamed |= task.Opponent == player;
            if (float.IsNaN(againstAt) && task.AgainstWall)
            {
                againstAt = Time.time;
                wallGapAtPin = target.Position.y - minZ - target.Driver.HalfWidth;
            }
            if (!float.IsNaN(againstAt) && float.IsNaN(backedAt) && task.State == AiBlockTask.TaskState.BackingOff) backedAt = Time.time;
            if (!float.IsNaN(backedAt) && AiBlockTask.Gap(pinner.Footprint, target.Footprint) >= task.tile) { apartAt = Time.time; break; }
            yield return null;
        }
        for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
        Claim(begun && !float.IsNaN(againstAt) && againstAt - t0 <= FirstPinWithin && wallGapAtPin <= task.againstWallWithin + 0.1f,
            $"it pushed red against the wall in {(float.IsNaN(againstAt) ? "never" : (againstAt - t0).ToString("F1") + " s")} " +
            $"(at most {FirstPinWithin}): {wallGapAtPin:F2} of floor left between red's side and the wall");
        AiBlockTask.PinRecord first = task.Pins.Count > 0 ? task.Pins[0] : default;
        Claim(task.Pins.Count >= 1 && first.Held >= pinSeconds && first.Held <= pinSeconds + HeldSlack && first.Wall == "North",
            $"...and held it against the {first.Wall} wall {first.Held:F2} s (pinSeconds {pinSeconds}, at most {HeldSlack} over)");
        float pinToApart = apartAt - againstAt;
        Claim(!float.IsNaN(apartAt) && pinToApart <= ThreeCount,
            $"...then was a tile away {(float.IsNaN(apartAt) ? "never" : pinToApart.ToString("F2") + " s")} after it first had red against the wall " +
            $"(inside the {ThreeCount} s count; backing off took {(apartAt - backedAt):F2} s); the GG17 count, by its own reading, ran {first.Count:F2} s");

        // --- 2. Hands off, then again -------------------------------------------------------------
        Doing = "hands off";
        bool touched = false;
        float handsOffFrom = Time.time;
        while (Time.time - handsOffFrom < task.handsOffSeconds - 0.5f)
        {
            for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
            if (AiBlockTask.Gap(pinner.Footprint, target.Footprint) < task.touchingWithin) touched = true;
            yield return null;
        }
        Claim(!touched, $"it kept its hands off red for {task.handsOffSeconds - 0.5f:F1} s after backing off ({task.State})");

        Doing = "again";
        float again = Time.time;
        while (task.Pins.Count < 2 && Time.time - again < AgainWithin)
        {
            for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
            playerNamed |= task.Opponent == player;
            yield return null;
        }
        for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
        Claim(task.Pins.Count >= 2, $"then it pinned red again ({task.Pins.Count} pins: {string.Join(", ", task.Pins.Select(p => $"{p.Held:F2} s against {p.Wall}"))})");
        Claim(!playerNamed, "all session it never went for the player's robot (red was the nearer)");
        task.Stop();
    }
}
