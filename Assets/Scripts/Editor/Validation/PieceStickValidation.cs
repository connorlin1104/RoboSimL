using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// PieceContactMass: a loose piece pinned against something fixed counts as 30x heavier in its contacts with a robot,
// so a robot pressing a cup into a wall does not get a part inside it and carry it off (Connor, 12-26). A free piece
// is left alone, so an intake still pulls it in (AiPickupSession guards that). On PieceStickProbe's presses (bare
// floor, a wall, one cup against it on the robot's line, full throttle 2.5 s, back off 3 units):
//   - A robot registers every link, and a piece registers as it wakes with every solid collider flagged; with the
//     rule off a piece is left unflagged and nothing is subscribed, so "off" in the probe is the game as it was.
//   - The rule scales a pair only when a robot is in it: nothing while the cup rests against the wall with the
//     robot 4 units off, and some once the robot presses it. Every press.
//   - Across the four robots, 16 presses each, the cup comes away with the robot at most MaxStuckAll times of 64,
//     on 360RpmDrivetrain at most MaxStuck360 of 16 and on 654V_v2 at most MaxStuckV2 (as shipped 38-49 of 64 and
//     10-12 of 16 in probe runs 1-7).
//   - Pushing a cup across open floor, nothing pins it, so nothing is scaled; and it is unchanged: each robot keeps
//     at least 90% of its speed and the cup goes at least 80% as far as with the rule off.
//   - A goal's inside never pins a piece (12-27: sitting in a goal, every piece read as pinned, and a robot scoring on
//     it met a stack 30x heavier; AiScoreSession let go 0.42 above its place). Pressed into a wall named as a goal's
//     inside pocket, no pair is scaled; into one named as a goal's outside, some are. Every goal on the full field
//     has its inside under those names, so the rule finds it there.
//
// Tools > RoboSim > Validate > Validate Pieces Sticking To Robots. Batch:
// -executeMethod PieceStickValidation.RunBatchValidate.
public static class PieceStickValidation
{
    private const string Title = "Validate Pieces Sticking To Robots";
    private const int MaxStuckAll = 22;
    private const int MaxStuck360 = 2;
    // Its claw: 2-6 of 16 over four runs of the same code (12-27; the count varies run to run, 0-3 in the 12-26 runs);
    // 9 when the pin was let go as the cup left the wall; as shipped 10-12. A limit of 5 failed once at 6.
    private const int MaxStuckV2 = 7;
    private const float KeepSpeed = 0.9f, KeepPush = 0.8f;
    private static readonly string[] Robots = { "654V_v3", "360RpmDrivetrain", "654V_v1", "654V_v2" };

    [MenuItem("Tools/RoboSim/Validate/Validate Pieces Sticking To Robots", false, 65)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        GameObject load = AssetDatabase.LoadAssetAtPath<GameObject>(RoboSimPaths.MatchLoadPrefabsFolder + "/RedPreFabNorth.prefab");
        checks.That(load != null, "Fixture: the red North match-load prefab, to take a cup from");
        if (load == null) return checks.Report(Title);

        Flags(checks, load);

        int stuckAll = 0, presses = 0;
        foreach (string name in Robots)
        {
            GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == name);
            checks.That(prefab != null, $"Fixture: the robot '{name}'");
            if (prefab == null) continue;

            int stuck = 0, restingScaled = 0, pressNotScaled = 0;
            foreach (int way in new[] { 1, -1 })
                foreach (float angle in PieceStickProbe.AngleList)
                    for (int pose = 0; pose < PieceStickProbe.PoseCount; pose++)
                    {
                        PieceStickProbe.Result r = PieceStickProbe.Press(prefab, load, way, angle, pose, 1);
                        presses++;
                        if (r.Stuck) stuck++;
                        if (r.ScaledResting > 0) restingScaled++;
                        if (r.ScaledPress == 0) pressNotScaled++;
                        table.AppendLine($"  {name,-18} {(way > 0 ? "forward" : "reverse"),-7} wall {angle,2:0} deg  " +
                                         $"{PieceStickProbe.PoseName(pose),-19}  {r.Line}");
                    }
            stuckAll += stuck;
            checks.That(restingScaled == 0 && pressNotScaled == 0,
                $"{name}: the rule scales robot-piece pairs only: none while the cup rests on the wall and floor with the robot " +
                $"4 units off, some once the robot presses it, in all 16 presses (scaled while resting in {restingScaled}, " +
                $"none scaled while pressing in {pressNotScaled})");
            if (name == "360RpmDrivetrain")
                checks.That(stuck <= MaxStuck360,
                    $"{name}: the cup comes away with the robot at most {MaxStuck360} times of 16 (it did {stuck}; as shipped 10-12)");
            if (name == "654V_v2")
                checks.That(stuck <= MaxStuckV2,
                    $"{name}: the cup comes away with the robot at most {MaxStuckV2} times of 16 (it did {stuck}; as shipped 10-12; " +
                    $"9 when a cup wedged in the open claw stopped counting heavier as it left the wall)");
            table.AppendLine($"  {name}: {stuck} of 16 stuck");

            PieceStickProbe.Result off = PieceStickProbe.Press(prefab, load, 1, 0f, 0, 0, noWall: true);
            PieceStickProbe.Result on = PieceStickProbe.Press(prefab, load, 1, 0f, 0, 1, noWall: true);
            checks.That(on.ScaledPress == 0,
                $"{name}: pushing a cup across open floor, nothing pins it, so no pair is scaled ({on.ScaledPress} were)");
            checks.That(on.Speed >= KeepSpeed * off.Speed && on.Pushed >= KeepPush * off.Pushed,
                $"{name}: pushing a cup across open floor, the robot keeps at least {KeepSpeed:P0} of its speed and the cup goes at " +
                $"least {KeepPush:P0} as far with the rule on (off {off.Speed:0.0} u/s, {off.Pushed:0.0} u; on {on.Speed:0.0} u/s, {on.Pushed:0.0} u)");
            table.AppendLine($"  {name}: open floor off {off.Push}; on {on.Push}");
        }
        checks.That(stuckAll <= MaxStuckAll,
            $"Across the four robots the cup comes away with the robot at most {MaxStuckAll} times of {presses} " +
            $"(it did {stuckAll}; as shipped 38-49 of 64)");

        GoalInside(checks, load, table);
        return checks.Report(Title, table.ToString());
    }

    // A goal's inside does not pin; its outside does, as a wall does. Last: it opens the full field.
    private static void GoalInside(ValidationUtil.Checks checks, GameObject load, StringBuilder table)
    {
        GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == "360RpmDrivetrain");
        if (prefab == null) return;
        PieceStickProbe.Result inside = PieceStickProbe.Press(prefab, load, 1, 0f, 0, 1, wallName: "GoalWall_Inner_Pocket_0");
        PieceStickProbe.Result outside = PieceStickProbe.Press(prefab, load, 1, 0f, 0, 1, wallName: "GoalWall_Outer_Octagon_0");
        table.AppendLine($"  goal inside:  {inside.Line}");
        table.AppendLine($"  goal outside: {outside.Line}");
        checks.That(inside.ScaledResting == 0 && inside.ScaledPress == 0,
            $"A cup pressed into a goal's inside (GoalWall_Inner_Pocket_0) is never pinned by it: no robot-piece pair scaled " +
            $"({inside.ScaledResting} resting, {inside.ScaledPress} pressed)");
        checks.That(outside.ScaledPress > 0,
            $"...and pressed into a goal's outside (GoalWall_Outer_Octagon_0) it is, as against a wall ({outside.ScaledPress} pairs scaled)");

        string[] names = { "GoalWall_Inner_Pocket_3", "GoalFloor_Base", "GoalWall_Outer_Octagon_1", "GoalWall_Lower_Base_Octagon_0", "WallColliders" };
        bool[] want = { true, true, false, false, false };
        string read = string.Join(", ", names.Select(n => $"{n} {(PieceContactMass.IsGoalInside(n) ? "inside" : "not")}"));
        checks.That(names.Select(PieceContactMass.IsGoalInside).SequenceEqual(want),
            $"A goal's inside is its pocket walls and floor, and nothing else: {read}");

        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        string[] without = goals.Where(g => g.GetComponentsInChildren<Collider>(true).Count(c => PieceContactMass.IsGoalInside(c.name)) < 6)
                                .Select(g => g.name).ToArray();
        checks.That(goals.Length >= 9 && without.Length == 0,
            $"Every goal on the full field has its inside under those names, at least its 6 pocket walls ({goals.Length} goals; " +
            $"short: {(without.Length == 0 ? "none" : string.Join(", ", without))})");
    }

    // Registration, and that "off" really is the game before the rule.
    private static void Flags(ValidationUtil.Checks checks, GameObject load)
    {
        GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == "360RpmDrivetrain");
        if (prefab == null) return;
        bool wasOn = PieceContactMass.Enabled;
        try
        {
            foreach (bool on in new[] { true, false })
            {
                PieceContactMass.Enabled = on;
                ArticulationBody root = TestRobot.SpawnPrepared(prefab, false, out _, out _);
                var go = (GameObject)PrefabUtility.InstantiatePrefab(load, UnityEngine.SceneManagement.SceneManager.GetActiveScene());
                MatchLoadShaper.Apply(go, MatchLoadKind.All[6]);
                Rigidbody cup = go.GetComponentsInChildren<Rigidbody>().First(b => b.name.StartsWith("Cup"));
                cup.gameObject.AddComponent<MinHeightClamp>();
                TestRobot.WakePieces(go);   // the cup's Awake, as Play runs it
                Collider[] solid = cup.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger).ToArray();
                int flagged = solid.Count(c => c.hasModifiableContacts);
                int links = root.GetComponentsInChildren<ArticulationBody>(true).Length;
                if (on)
                    checks.That(PieceContactMass.IsRobot(root) && PieceContactMass.RobotLinkCount >= links && PieceContactMass.IsPiece(cup) &&
                                flagged == solid.Length && PieceContactMass.Subscribed,
                        $"With the rule on, a robot spawned registers its {links} links, and a cup woken registers and has all " +
                        $"{solid.Length} of its colliders flagged (robot {PieceContactMass.IsRobot(root)}, {PieceContactMass.RobotLinkCount} " +
                        $"links known, cup {PieceContactMass.IsPiece(cup)}, {flagged} flagged, subscribed {PieceContactMass.Subscribed})");
                else
                    checks.That(flagged == 0 && !PieceContactMass.Subscribed,
                        $"With the rule off, a cup woken has none of its colliders flagged and nothing is subscribed ({flagged} flagged, " +
                        $"subscribed {PieceContactMass.Subscribed})");
            }
        }
        finally { PieceContactMass.Enabled = wasOn; }
    }
}
