using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the FULL field: the block task FOLLOWING ON PURPOSE (AiBlockTask.followOnPurpose),
// the test mode Add Test AI Robot (Blocks) now starts (Connor 12-12: "make it constant so that once it starts it
// always pushes against me and just follows me around. Also i want to do it on main field").
//
// The test AI robot, blue, is the spawner's own Blocks mode, started by the spawner as the menu leaves it. A second
// AI robot, red, stands in for the player: it carries NOTHING all session. The player's robot stays parked at its
// spawn, farther off.
//
//   1. It comes for red, carrying nothing, and touches it.
//   2. It pushes: red parked and braked is shoved away from the goal the task says red is heading for.
//   3. GG17: pushed on until red is against something fixed, a count starts; it backs off before the 3-count.
//      For handsOffSeconds after, it never touches red, and follows a tile off while red drives away. Then it
//      comes back and touches red again.
//   4. Wherever red goes: red put down twice across the field, it is back in front of red pushing each time.
//      Then red's side on a wall, pushed square into it: a count starts there too, and it backs off.
//   5. SG13: red parked in its Load Zone is not touched, and the task says why.
//   6. SG9: red parked by its own alliance goal, where following would put blue by that goal, is not touched.
//   And all session it never goes for the player's robot.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiFollowSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiFollowSessionValidation
{
    private const string Name = "AiFollowSessionValidation";
    private const string TargetHost = "AiFollowSession Target";
    private const string TargetName = "Target (red)";

    // Open floor on the full field's blue half, nearer the blue spawn (-16, 3.9) than the player's (16, 7.9).
    private static readonly Vector2[] TargetSpawns =
        { new Vector2(-7f, 6f), new Vector2(-6f, 2f), new Vector2(-6f, 10f), new Vector2(-3f, 0f), new Vector2(-3f, 12f) };

    private const float ComesWithin = 25f;      // seconds to touch red after it starts
    private const float PushWatch = 6f;         // seconds of pushing watched
    private const float PushedAtLeast = 1.5f;   // units red must be moved in that
    private const float AwayAtLeast = 1f;       // ...of them away from the goal it was heading for
    private const float PinWithin = 45f;        // seconds of pushing for red to end up against something fixed
    private const float ThreeCount = 3f;
    private const float FollowedAtLeast = 3f;   // units blue travels after red in that, red driving off 8-14
    private const float FollowedWithin = 16f;   // units between their middles at the end of hands off (a tile off is ~11)
    private const float BackWithin = 20f;       // seconds after hands off to touch red again
    private const float FindsWithin = 15f;      // seconds to be pushing red again, from in front, after it is put down across the field
    private const float RuleWatch = 10f;        // seconds the SG13 and SG9 cases are watched

    static AiFollowSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 2700);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name, RoboSimPaths.MainScene);
        var so = new SerializedObject(blue);
        AddTestAiRobot.OnlyMode(so, "blockOpponents");
        so.FindProperty("alliance").enumValueIndex = (int)Alliance.Blue;
        so.ApplyModifiedPropertiesWithoutUndo();

        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(blue.gameObject.scene);
        var playerSo = new SerializedObject(player);
        var prefab = so.FindProperty("prefab").objectReferenceValue as GameObject;
        Vector3 euler = playerSo.FindProperty("spawnEuler").vector3Value;
        float y = playerSo.FindProperty("spawnPosition").vector3Value.y;
        foreach (Vector2 at in TargetSpawns)
        {
            if (AddTestAiRobot.Blockers(prefab, new Vector3(at.x, y, at.y), euler, player).Count > 0) continue;
            BlockPlay.AddAttacker(blue, TargetHost, at);
            Begin(Name);
            return;
        }
        throw new InvalidOperationException("None of the target's spots is clear on " + RoboSimPaths.MainScene);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;   // a frame is 1/30 s of game however quick this machine is: quicker than real time
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        // --- Who is on the field -------------------------------------------------------------
        Doing = "the field";
        GameObject blue = null, red = null;
        AiRobotSpawner blueSpawner = null;
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None))
        {
            if (s.SpawnedRobot == null) continue;
            Alliance a = RobotAlliance.Of(s.SpawnedRobot.transform);
            if (a == Alliance.Blue) { blue = s.SpawnedRobot; blueSpawner = s; }
            else if (a == Alliance.Red) red = s.SpawnedRobot;
        }
        RobotMotorController playerMotor = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None)
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        GameObject player = playerMotor != null ? playerMotor.GetComponentInParent<RobotAlliance>()?.gameObject : null;
        AiBlockTask task = blue != null ? blue.GetComponent<AiBlockTask>() : null;
        Claim(blue != null && red != null && player != null && task != null,
            $"found the blue follower and its block task, the red target and the player's robot on {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}");
        if (blue == null || red == null || player == null || task == null) yield break;
        red.name = TargetName;
        var follower = new BlockPlay.Bot("follower", blue);
        var target = new BlockPlay.Bot("target", red);
        RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);
        Note($"field interior x {minX:F2}..{maxX:F2}, z {minZ:F2}..{maxZ:F2}; blue at {Fmt(follower.Position)}, red at {Fmt(target.Position)}, " +
             $"the player's robot at {Fmt(Flat(player.transform.position))}; blue reaches {follower.Driver.FrontReach:F2} ahead, " +
             $"{follower.Driver.RearReach:F2} behind, {follower.Driver.HalfWidth:F2} each side ({blue.name}); red {target.Driver.FrontReach:F2}, " +
             $"{target.Driver.RearReach:F2}, {target.Driver.HalfWidth:F2}");

        int noted = 0;
        bool playerNamed = false;
        void Watch()
        {
            for (; noted < task.Log.Count; noted++) Note("task: " + task.Log[noted]);
            playerNamed |= task.Opponent == player;
        }
        bool Touching() => AiBlockTask.Gap(follower.Footprint, target.Footprint) < task.touchingWithin;

        // --- 1. It comes for red, carrying nothing ---------------------------------------------
        Doing = "comes for it";
        float t0 = Time.time;
        while (task.State == AiBlockTask.TaskState.Off && Time.time - t0 < 10f) yield return null;
        Claim(task.followOnPurpose && task.State != AiBlockTask.TaskState.Off,
            $"the spawner's Blocks mode started the block task following on purpose ({task.followOnPurpose}, {task.State})");
        float touchedAt = float.NaN;
        while (Time.time - t0 < ComesWithin)
        {
            Watch();
            if (Touching()) { touchedAt = Time.time; break; }
            yield return null;
        }
        Watch();
        int carried = Carried(red);
        Claim(!float.IsNaN(touchedAt) && task.Opponent == red && carried == 0,
            $"it came for red, which carries nothing ({carried} pieces), and touched it in {(float.IsNaN(touchedAt) ? "never" : (touchedAt - t0).ToString("F1") + " s")} " +
            $"(at most {ComesWithin}; following {(task.Opponent != null ? task.Opponent.name : "nobody")}, {task.State})");
        if (float.IsNaN(touchedAt)) yield break;

        // --- 2. It pushes, and 3. GG17: pushed on against something fixed, it backs off ----------------------
        // One watch: the push is judged after PushWatch, or when it backs off if that comes first (red pushed into
        // something fixed is red pushed); hands off is watched from the moment it starts.
        Doing = "pushes";
        GoalStack goal = task.Goal;
        Vector2 goalAt = goal != null ? Flat(FieldLayout.PositionOf(goal)) : Vector2.zero;
        Vector2 redFrom = target.Position;
        int steps = 0, touching = 0;
        EachStep(() => { steps++; if (Touching()) touching++; });
        float p0 = Time.time, tracedAt = float.NegativeInfinity;
        bool pushJudged = false;
        while (Time.time - p0 < PushWatch + PinWithin && task.State != AiBlockTask.TaskState.HandsOff)
        {
            Watch();
            if (!pushJudged && (Time.time - p0 >= PushWatch || task.State == AiBlockTask.TaskState.BackingOff))
            {
                StopEachStep();
                JudgePush();
                pushJudged = true;
                Doing = "holding";
            }
            if (Time.time - tracedAt >= 3f)
            {
                tracedAt = Time.time;
                Note($"at {Time.time - p0:F0} s: red {Fmt(target.Position)} facing {Fmt(target.Forward)}, blue {Fmt(follower.Position)} " +
                     $"facing {Fmt(follower.Forward)}; {task.State}, touching {task.Touching}, pinned {task.Pinned}, goal {(task.Goal != null ? task.Goal.name : "none")}");
            }
            yield return null;
        }
        if (!pushJudged) { StopEachStep(); JudgePush(); }
        void JudgePush()
        {
            float moved = (target.Position - redFrom).magnitude;
            float away = goal != null ? (target.Position - goalAt).magnitude - (redFrom - goalAt).magnitude : float.NaN;
            Claim(goal != null && moved >= PushedAtLeast && away >= AwayAtLeast,
                $"it pushed red, parked: {moved:F2} units in {Time.time - p0:F1} s (at least {PushedAtLeast}), {away:F2} of them away from " +
                $"{(goal != null ? goal.name : "no goal")} (at least {AwayAtLeast}); touching {touching} of {steps} steps");
        }
        Watch();
        string countSaid = task.Log.FirstOrDefault(l => l.Contains("counting (GG17)")) ?? "none";
        Claim(task.LongestHold > 0f && task.State == AiBlockTask.TaskState.HandsOff && task.LongestHold < ThreeCount,
            $"pushed on, red ended up against something fixed and a count started ({countSaid}); it backed off and the longest " +
            $"count was {task.LongestHold:F2} s (under the {ThreeCount} s count; {task.State})");
        if (task.State != AiBlockTask.TaskState.HandsOff) yield break;

        Doing = "hands off";
        Vector2 centre = Flat(FieldCentre());
        GoalStack[] allGoals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).OrderBy(g => g.name, StringComparer.Ordinal).ToArray();
        Vector2[] goalPoints = allGoals.Select(g => Flat(FieldLayout.PositionOf(g))).ToArray();
        Vector2 playerAt = Flat(player.transform.position);
        // Open floor: a grid over the field, off the walls, the goals and the player's robot.
        List<Vector2> open = Grid(minX + 4f, maxX - 4f, minZ + 4f, maxZ - 4f, 2f)
            .Where(p => goalPoints.All(g => (p - g).magnitude >= 5f) && (p - playerAt).magnitude >= 7f).ToList();

        // Red drives off while it is hands off, away from blue (driving through blue would be red touching blue).
        Vector2 awayFromBlue = (target.Position - follower.Position).normalized;
        Vector2 offTo = open.Where(p => (p - target.Position).magnitude >= 8f && (p - target.Position).magnitude <= 14f)
            .OrderByDescending(p => Vector2.Dot((p - target.Position).normalized, awayFromBlue)).FirstOrDefault();
        target.Driver.DriveTo(new Vector3(offTo.x, 0f, offTo.y));
        Vector2 redAtHandsOff = target.Position;
        bool touchedInHandsOff = false;
        float nearestInHandsOff = float.PositiveInfinity, blueTravelled = 0f;
        Vector2 blueWas = follower.Position;
        while (task.State == AiBlockTask.TaskState.HandsOff)
        {
            Watch();
            if (Touching()) touchedInHandsOff = true;
            nearestInHandsOff = Mathf.Min(nearestInHandsOff, AiBlockTask.Gap(follower.Footprint, target.Footprint));
            blueTravelled += (follower.Position - blueWas).magnitude;
            blueWas = follower.Position;
            yield return null;
        }
        float apartAtEnd = (follower.Position - target.Position).magnitude;
        float redDrove = (target.Position - redAtHandsOff).magnitude;
        Claim(!touchedInHandsOff,
            $"for the {task.handsOffSeconds} s hands off it never touched red, which drove off away from it to {Fmt(offTo)} (nearest gap {nearestInHandsOff:F2})");
        Claim(apartAtEnd <= FollowedWithin && redDrove >= 4f && blueTravelled >= FollowedAtLeast,
            $"...and followed it a tile off: red drove {redDrove:F1} units (at least 4), blue {blueTravelled:F1} after it (at least {FollowedAtLeast}), " +
            $"and at the end their middles were {apartAtEnd:F1} apart (at most {FollowedWithin})");
        target.Driver.Stop();
        float b0 = Time.time, backAt = float.NaN, backTraced = float.NegativeInfinity;
        while (Time.time - b0 < BackWithin)
        {
            Watch();
            if (Touching()) { backAt = Time.time; break; }
            if (Time.time - backTraced >= 2f)
            {
                backTraced = Time.time;
                Note($"coming back {Time.time - b0:F0} s: red {Fmt(target.Position)} facing {Fmt(target.Forward)}, blue {Fmt(follower.Position)} facing " +
                     $"{Fmt(follower.Forward)}, its spot {Fmt(task.Spot)}; {task.State}, driver {follower.Driver.State}, goal {(task.Goal != null ? task.Goal.name : "none")}");
            }
            yield return null;
        }
        Claim(!float.IsNaN(backAt), $"then it came back and touched red again after {(float.IsNaN(backAt) ? "never" : (backAt - b0).ToString("F1") + " s")} (at most {BackWithin})");

        // --- 4. Wherever red goes ---------------------------------------------------------------
        int found = 0, tried = 0;
        bool offRedGoals(Vector2 p) => !allGoals.Where((g, i) => AiGoalValue.AllianceGoalOf(g.name) == Alliance.Red &&
            (goalPoints[i] - p).magnitude < task.allianceGoalArea + 5f).Any();
        var where = new List<string>();
        for (int n = 0; n < 2; n++)
        {
            Vector2 blueAt = follower.Position;
            // Not by red's own goals, where SG9 has blue leave it alone.
            Vector2 spot = open.Where(p => (p - blueAt).magnitude >= 12f && (p - blueAt).magnitude <= 24f && offRedGoals(p))
                .OrderBy(p => Mathf.Abs((p - blueAt).magnitude - 16f))
                .FirstOrDefault(p => InTheWay(target, p, centre - p).Count == 0);
            if (spot == default) { where.Add($"no clear spot 12-24 from blue at {Fmt(blueAt)}"); break; }
            Doing = "put down at " + Fmt(spot);
            tried++;
            foreach (object _ in PutDown(target, spot, centre - spot)) yield return null;
            float f0 = Time.time, foundAt = float.NaN;
            float from = (follower.Position - target.Position).magnitude;
            float traced = float.NegativeInfinity;
            while (Time.time - f0 < FindsWithin)
            {
                Watch();
                if (Touching() && task.State == AiBlockTask.TaskState.Pushing) { foundAt = Time.time; break; }
                if (Time.time - traced >= 2f)
                {
                    traced = Time.time;
                    Note($"finding {Time.time - f0:F0} s: red {Fmt(target.Position)} facing {Fmt(target.Forward)}, blue {Fmt(follower.Position)} facing " +
                         $"{Fmt(follower.Forward)}, its spot {Fmt(task.Spot)}; {task.State}, driver {follower.Driver.State}, touching {Touching()}, " +
                         $"goal {(task.Goal != null ? task.Goal.name : "none")}, against {string.Join("/", InTheWay(follower, follower.Position, follower.Forward).Distinct().Take(4))}");
                }
                yield return null;
            }
            where.Add($"{Fmt(target.Position)} from {from:F1} away: {(float.IsNaN(foundAt) ? "never" : (foundAt - f0).ToString("F1") + " s")}");
            if (!float.IsNaN(foundAt)) found++;
            else break;
        }
        Claim(found >= 2, $"red put down across the field, it was back in front of it pushing each time, at most {FindsWithin} s ({string.Join("; ", where)}; {tried} tried)");

        // --- 4b. GG17 side on: red's side on a wall, pushed square into it ---------------------------------
        // Red parked along the wall nearest a goal blue may guard, that goal straight off the wall: blue pushes red's
        // side into the wall. Its ends are open, so only the wider reading (any face the push meets) sees it pinned;
        // without it, blue pushes on into the wall (the 45 s a robot was shoved side first into a goal).
        Doing = "GG17 side on";
        bool[] blueMay = allGoals.Select(g => AiBlockTask.MayGuard(g.name, Alliance.Red)).ToArray();
        Vector2 wallSpot = default, along = default;
        string wallGoal = null;
        float side = target.Driver.HalfWidth + 0.12f;
        var wallRefused = new List<string>();
        int cleared = 0;
        for (int gi = 0; gi < allGoals.Length && wallGoal == null; gi++)
        {
            if (!blueMay[gi]) continue;
            Vector2 g = goalPoints[gi];
            // The nearest wall to this goal, and red against it, straight across from the goal.
            float[] gaps = { g.y - minZ, maxZ - g.y, g.x - minX, maxX - g.x };
            int w = System.Array.IndexOf(gaps, gaps.Min());
            if (gaps[w] > 7f) continue;
            Vector2 at = w == 0 ? new Vector2(g.x, minZ + side) : w == 1 ? new Vector2(g.x, maxZ - side)
                : w == 2 ? new Vector2(minX + side, g.y) : new Vector2(maxX - side, g.y);
            Vector2 run = w < 2 ? Vector2.right : Vector2.up;
            // Along the wall up to 3 either way (pieces stand straight off some goals): a push from the goal's line
            // there is still within 30 degrees of square to the wall.
            int refusedHere = 0;
            for (float slide = 0f; slide <= 3f && wallGoal == null; slide += 0.5f)
            {
                foreach (float sign in new[] { 1f, -1f })
                {
                    if (wallGoal != null) break;
                    Vector2 p = at + run * (sign * slide);
                    int heading = AiBlockTask.HeadingFor(p, Vector2.zero, goalPoints, blueMay, -1, 1f, 1f);
                    foreach (Vector2 facing in new[] { run, -run })
                    {
                        // Pieces lie along the walls straight off every goal: those in the way are taken off the field.
                        List<GameObject> pieces = PiecesInTheWay(target, p, facing);
                        List<string> inWay = InTheWay(target, p, facing).Where(n => pieces.All(pc => !IsPartOf(n, pc))).ToList();
                        if (heading == gi && (p - playerAt).magnitude >= 7f && inWay.Count == 0 && pieces.Count > 0)
                        {
                            foreach (GameObject pc in pieces) pc.SetActive(false);
                            cleared += pieces.Count;
                        }
                        if (heading != gi || (p - playerAt).magnitude < 7f || inWay.Count > 0)
                        {
                            if (refusedHere++ == 0)
                                wallRefused.Add($"{Fmt(p)} under {allGoals[gi].name}: heading {(heading >= 0 ? allGoals[heading].name : "none")}, " +
                                                $"in the way {string.Join("/", inWay.Distinct().Take(3))}");
                            continue;
                        }
                        wallSpot = p;
                        along = facing;
                        wallGoal = allGoals[gi].name;
                        break;
                    }
                }
            }
        }
        Claim(wallGoal != null, $"a clear spot for red side on to a wall, a goal blue may guard straight off it ({(wallGoal != null ? $"{Fmt(wallSpot)} under {wallGoal}, {cleared} pieces taken off there" : "none: " + string.Join("; ", wallRefused))})");
        if (wallGoal != null)
        {
            int fromLine = task.Log.Count;
            foreach (object _ in PutDown(target, wallSpot, along)) yield return null;
            float s0 = Time.time, countedAt = float.NaN, offAt = float.NaN;
            while (Time.time - s0 < FindsWithin + ThreeCount)
            {
                Watch();
                var lines = task.Log.Skip(fromLine).ToList();
                if (float.IsNaN(countedAt) && lines.Any(l => l.Contains("counting (GG17)"))) countedAt = Time.time;
                if (!float.IsNaN(countedAt) && lines.Any(l => l.Contains("backing off a tile (GG17)"))) { offAt = Time.time; break; }
                yield return null;
            }
            string held = task.Log.Skip(fromLine).FirstOrDefault(l => l.Contains("counting (GG17)")) ?? "no count";
            Claim(!float.IsNaN(offAt) && offAt - countedAt < ThreeCount,
                $"red side on to the wall at {Fmt(wallSpot)}, pushed square into it: a count started ({held}) and it backed off " +
                $"{(float.IsNaN(offAt) ? "never" : $"{offAt - countedAt:F1} s later")} (under the {ThreeCount} s count)");
        }

        // --- 5. SG13: red in its Load Zone ----------------------------------------------------------
        Doing = "SG13";
        Rect zone = default;
        Vector2 inZone = default;
        bool zoneFound = false;
        foreach (MatchLoadTrigger tape in Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsSortMode.None))
        {
            if (zoneFound || tape.Loader == null || tape.Loader.Alliance != Alliance.Red) continue;
            foreach (Collider c in tape.GetComponentsInChildren<Collider>())
            {
                if (zoneFound) break;
                Rect z = AiBlockTask.LoadZone(c.bounds, minX, maxX, minZ, maxZ);
                Vector2 inner = new Vector2(Mathf.Clamp(centre.x, z.xMin, z.xMax), Mathf.Clamp(centre.y, z.yMin, z.yMax));
                foreach (Vector2 p in Grid(z.xMin - 1.5f, z.xMax + 1.5f, z.yMin - 1.5f, z.yMax + 1.5f, 0.75f).OrderBy(p => (p - inner).magnitude))
                {
                    var stands = new AiBlockTask.Footprint
                    {
                        Middle = p, Forward = (centre - p).normalized, Ahead = target.Driver.FrontReach, Behind = target.Driver.RearReach,
                        Side = target.Driver.HalfWidth,
                    };
                    if (!AiBlockTask.Overlaps(stands, z) || InTheWay(target, p, centre - p).Count > 0) continue;
                    zone = z;
                    inZone = p;
                    zoneFound = true;
                    break;
                }
            }
        }
        Claim(zoneFound, $"a clear spot for red in a red Load Zone ({(zoneFound ? $"{Fmt(inZone)} in x {zone.xMin:F1}..{zone.xMax:F1}, z {zone.yMin:F1}..{zone.yMax:F1}" : "none")})");
        if (zoneFound)
        {
            int from = task.Log.Count;
            foreach (object _ in PutDown(target, inZone, centre - inZone)) yield return null;
            bool partlyIn = AiBlockTask.Overlaps(target.Footprint, zone);
            bool touchedInZone = false;
            float z0 = Time.time, nearest = float.PositiveInfinity;
            while (Time.time - z0 < RuleWatch)
            {
                Watch();
                if (Touching()) touchedInZone = true;
                nearest = Mathf.Min(nearest, AiBlockTask.Gap(follower.Footprint, target.Footprint));
                yield return null;
            }
            bool said = task.Log.Skip(from).Any(l => l.Contains("(SG13)"));
            Claim(partlyIn && !touchedInZone && said,
                $"red parked in its Load Zone at {Fmt(target.Position)} (in it: {partlyIn}) was left alone for {RuleWatch} s: touched {touchedInZone}, " +
                $"nearest gap {nearest:F2}; the task said SG13: {said}");
        }

        // --- 6. SG9: red by its own alliance goal --------------------------------------------------------
        // A spot round a red alliance goal where following would put blue by that goal: the point a nose's length
        // from red towards the goal it would be heading for (the nearest it may guard, red parked) is under 5 from
        // the red goal (SG9 leaves it alone within the task's lateWithin, 6.5).
        Doing = "SG9";
        Vector2 byGoal = default;
        GoalStack redGoal = null;
        bool[] guardable = allGoals.Select(g => AiBlockTask.MayGuard(g.name, Alliance.Red)).ToArray();
        int refused = 0;
        for (int gi = 0; gi < allGoals.Length && redGoal == null; gi++)
        {
            if (AiGoalValue.AllianceGoalOf(allGoals[gi].name) != Alliance.Red) continue;
            for (float r = 4.5f; r <= 7f && redGoal == null; r += 0.5f)
            {
                for (int a = 0; a < 360 && redGoal == null; a += 15)
                {
                    Vector2 spot = goalPoints[gi] + new Vector2(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad)) * r;
                    if (spot.x < minX + 3f || spot.x > maxX - 3f || spot.y < minZ + 3f || spot.y > maxZ - 3f) continue;
                    if ((spot - playerAt).magnitude < 7f) continue;
                    int heading = AiBlockTask.HeadingFor(spot, Vector2.zero, goalPoints, guardable, -1, 1f, 1f);
                    if (heading < 0) continue;
                    Vector2 wouldStand = spot + (goalPoints[heading] - spot).normalized * 4.6f;
                    if ((wouldStand - goalPoints[gi]).magnitude >= 5f) continue;
                    if (InTheWay(target, spot, centre - spot).Count > 0) { refused++; continue; }
                    byGoal = spot;
                    redGoal = allGoals[gi];
                }
            }
        }
        Claim(redGoal != null, $"a clear spot for red by a red alliance goal, where following would put blue by that goal " +
                               $"({(redGoal != null ? $"{Fmt(byGoal)} by {redGoal.name}" : "none")}; {refused} spots there not clear)");
        if (redGoal != null)
        {
            int from = task.Log.Count;
            foreach (object _ in PutDown(target, byGoal, centre - byGoal)) yield return null;
            bool touchedAtGoal = false;
            float g0 = Time.time, nearest = float.PositiveInfinity;
            while (Time.time - g0 < RuleWatch)
            {
                Watch();
                if (Touching()) touchedAtGoal = true;
                nearest = Mathf.Min(nearest, AiBlockTask.Gap(follower.Footprint, target.Footprint));
                yield return null;
            }
            bool said = task.Log.Skip(from).Any(l => l.Contains("(SG9)"));
            Claim(!touchedAtGoal && said,
                $"red parked by {redGoal.name} at {Fmt(target.Position)} was left alone for {RuleWatch} s: touched {touchedAtGoal}, " +
                $"nearest gap {nearest:F2}; the task said SG9: {said}");
        }

        Watch();
        Claim(!playerNamed, "all session it never went for the player's robot (red was the nearer)");
        task.Stop();
    }

    // How many pieces `robot` carries, in all its intakes.
    private static int Carried(GameObject robot)
    {
        var held = new List<Rigidbody>();
        int n = 0;
        foreach (IntakePull intake in robot.GetComponentsInChildren<IntakePull>())
        {
            intake.HeldPieces(held);
            n += held.Count;
        }
        return n;
    }

    // The points of a grid, `step` apart, over a box on the floor.
    private static IEnumerable<Vector2> Grid(float minX, float maxX, float minZ, float maxZ, float step)
    {
        for (float x = minX; x <= maxX; x += step)
            for (float z = minZ; z <= maxZ; z += step)
                yield return new Vector2(x, z);
    }

    // What `bot` would overlap besides itself, standing at `at` (its driver's middle) with its nose along `facing`: its
    // own footprint (the driver's reaches, a tenth of a unit round), from a tenth of a unit off the floor to its top.
    private static List<string> InTheWay(BlockPlay.Bot bot, Vector2 at, Vector2 facing)
    {
        const float skim = 0.1f;
        Bounds b = SolidBounds(bot.Robot);
        float bottom = b.min.y + skim, top = b.max.y;
        Vector2 f = facing.sqrMagnitude > 1e-6f ? facing.normalized : Vector2.up;
        float ahead = bot.Driver.FrontReach, behind = bot.Driver.RearReach;
        Vector2 mid = at + f * ((ahead - behind) * 0.5f);
        var centre = new Vector3(mid.x, (bottom + top) * 0.5f, mid.y);
        var half = new Vector3(bot.Driver.HalfWidth + skim, (top - bottom) * 0.5f, (ahead + behind) * 0.5f + skim);
        Quaternion turn = Quaternion.LookRotation(new Vector3(f.x, 0f, f.y), Vector3.up);
        var names = new List<string>();
        foreach (Collider hit in Physics.OverlapBox(centre, half, turn, ~0, QueryTriggerInteraction.Ignore))
        {
            AiRobot owner = hit.GetComponentInParent<AiRobot>();
            if (owner != null && owner.gameObject == bot.Robot) continue;
            names.Add(hit.name);
        }
        return names;
    }

    // The game pieces `bot` would overlap standing at `at` with its nose along `facing` (InTheWay's box), whole.
    private static List<GameObject> PiecesInTheWay(BlockPlay.Bot bot, Vector2 at, Vector2 facing)
    {
        var pieces = new List<GameObject>();
        Bounds b = SolidBounds(bot.Robot);
        float bottom = b.min.y + 0.1f, top = b.max.y;
        Vector2 f = facing.sqrMagnitude > 1e-6f ? facing.normalized : Vector2.up;
        float ahead = bot.Driver.FrontReach, behind = bot.Driver.RearReach;
        Vector2 mid = at + f * ((ahead - behind) * 0.5f);
        var centre = new Vector3(mid.x, (bottom + top) * 0.5f, mid.y);
        var half = new Vector3(bot.Driver.HalfWidth + 0.1f, (top - bottom) * 0.5f, (ahead + behind) * 0.5f + 0.1f);
        Quaternion turn = Quaternion.LookRotation(new Vector3(f.x, 0f, f.y), Vector3.up);
        foreach (Collider hit in Physics.OverlapBox(centre, half, turn, ~0, QueryTriggerInteraction.Ignore))
        {
            Rigidbody body = hit.attachedRigidbody;
            if (body == null || !GamePiece.IsPiece(body.gameObject) || pieces.Contains(body.gameObject)) continue;
            pieces.Add(body.gameObject);
        }
        return pieces;
    }

    private static bool IsPartOf(string colliderName, GameObject piece)
        => piece.GetComponentsInChildren<Collider>(true).Any(c => c.name == colliderName);

    // Moves the robot whole (an articulation root moves only by TeleportRoot): its driver's middle to `at`, its nose
    // along `facing`; and lets it settle.
    internal static IEnumerable PutDown(BlockPlay.Bot bot, Vector2 at, Vector2 facing)
    {
        bot.Driver.Stop();
        ArticulationBody root = bot.Motor.GetComponent<ArticulationBody>();
        Quaternion turn = Quaternion.AngleAxis(-Vector2.SignedAngle(bot.Forward, facing), Vector3.up);
        Vector3 rootAt = root.transform.position;
        Vector3 offset = rootAt - new Vector3(bot.Position.x, rootAt.y, bot.Position.y);
        root.TeleportRoot(new Vector3(at.x, rootAt.y + 0.05f, at.y) + turn * offset, turn * root.transform.rotation);
        root.linearVelocity = Vector3.zero;
        root.angularVelocity = Vector3.zero;
        foreach (object _ in Hold(1.5f)) yield return null;
    }

    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}
