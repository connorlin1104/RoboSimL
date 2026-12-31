using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// Add Test AI Robots (2v2) (Connor 12-13: "can i have it right now where its a 2v2 match, with 3 ai bots"): a red AI
// teammate beside the player and two blue AI opponents, all three playing whole matches (AddTestAiRobot.AddTwoVsTwo).
//
// EDIT MODE (RunBatchValidate), on both fields: where the tool puts the three.
//   - Three spawners, whatever was there before taken out: red, blue, blue, each playing a whole match and nothing
//     else, each driving the v3.
//   - Every spot clear of anything solid, and the four robots (the player's measured as a v3) RobotGap apart.
//   - The teammate on red's side, the side red's loaders stand on, and the blue two on the other; each alliance's two
//     at least PartnerApart apart; facing as the player does, and the other way.
//   - The teammate on the driver's right, as seen standing behind red's wall looking in (Connor 12-26), and blue's
//     second robot on its own driver's right the same way. No AI robot in a Load Zone (the teammate's first spot is
//     in red's South one on both fields).
//   - A crate where the teammate would stand: it is moved to a clear spot near by. A robot standing there: it is
//     moved until the two are RobotGap apart.
//   - Remove Test AI Robot takes all three out.
// A REAL PLAY SESSION (RunBatch), headless, on the FULL field: the four play together for PlaySeconds on the match
// clock, the player's robot parked where it spawns: in the Load Zone of the red loader nearest its usual spot, as if
// matchloading (Connor 12-24).
//   - Four robots on the field, two red (the player's and the teammate) and two blue, each AI's chooser playing for
//     its own alliance.
//   - Each robot has a name plate over it: its alliance's colour, a team number no other has, facing the camera, not
//     part of the robot, hidden only on the robot the follow camera follows. At the start and at the end.
//   - Each AI robot chose a task and drove somewhere.
//   - Watched every physics step: no AI robot ever blocked a robot of its own alliance, nor one at its own alliance
//     goal (SG9); none picked up a piece lying in the other alliance's Load Zone (SG13) or in the player's; none stayed
//     in the other alliance's Load Zone longer than passing through; the red teammate never took a load from the
//     player's loader.
//   - No AI robot set off for the Midfield before its drive there plus arriveWith (Connor 12-24: only the last 2-3 s).
//   - Blue's two are never on the same job, watched every physics step; what a task offers is the best of the ways it
//     lists; nobody puts down a piece worth something, or stands idle with a job free for it (slice 5).
//   - No robot tipped over or left the field.
// Notes the score, what each did, and what asking cost each chooser (three of them share every physics step).
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiTwoVsTwoSessionValidation.RunBatchValidate -quit
//   Unity -batchmode -nographics -projectPath . -executeMethod AiTwoVsTwoSessionValidation.RunBatch [-aiPlayOut <file>]
//         (or .RunBatchAtGoal: the player at a red goal, which its teammate keeps off;
//          .RunBatchRivals: an opponent driving at a piece, and one at a Toggle, make them count for less;
//          .RunBatchTalk: blue's two on made-up tasks, at each Communication level)
//         [-aiTalk <0 to 1>]     RunBatch at a lower Communication: the same job for both is then noted, not claimed
//
// Exit code 0 only if every claim held. The Play half has no menu item, on purpose (it exits the editor). Scenes are
// opened and never saved.
[InitializeOnLoad]
public static class AiTwoVsTwoSessionValidation
{
    private const string Name = "AiTwoVsTwoSessionValidation";
    private const string Title = "Validate AI 2v2";

    private const float FacingWithin = 0.5f;  // degrees
    private const float PlaySeconds = 90f;
    private const float DroveAtLeast = 5f;    // units each AI robot travels in the session, at least
    private const float TippedPast = 30f;     // degrees off upright
    private const float OffFieldBy = 0.5f;    // units past the inside of the walls
    private const float PassingThrough = 5f;  // seconds in the other alliance's Load Zone that are still passing through (SG13b)
    private const float AtTheirGoalFor = 0.1f;    // seconds a block may go on once its opponent is at its own alliance goal: a step or two
    private const float SetsOffSlack = 0.6f;  // seconds: one look (0.5) and a step
    // Units: the task reads a robot's middle from its footprint, this from its colliders' world box; they differ a little.
    private const float MiddleSlack = 0.5f;
    private const float PlateAbove = 0.5f;    // units the plate's bottom must clear the robot's highest point by, at least
    private const float PlateOver = 1.5f;     // units the plate's middle may be off the robot's middle, seen from above
    private const float PlateFacing = 1f;     // degrees off the camera's own turn
    private static float startedAt;
    private const int AskedAtLeast = 10;        // a chooser that is never held off asks 3.5 times a second
    private const float IdleAtMost = 3f;        // seconds: a look (2) and its turns to ask
    private const float WaitedAtMost = 1.5f;    // three turns, in frames as long as this machine's slowest (0.33 s)

    // ---- Edit mode -----------------------------------------------------------------------------

    [MenuItem("Tools/RoboSim/Validate/Validate AI 2v2 Spawns", false, 66)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Spots(checks, table, RoboSimPaths.MainScene);
        Spots(checks, table, RoboSimPaths.LiteScene);
        PlateNumbers(checks, table);
        Shipped(checks);
        return checks.Report(Title, table.ToString());
    }

    // The fields as saved: one RobotSpawner, the player's, which MatchLineup and the tools look up, and no AI robot's
    // spawner, which would ship its robot in the game. And the robot the game gives the AI is the one the tools do.
    private static void Shipped(ValidationUtil.Checks checks)
    {
        foreach (string path in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            int spawners = scene.GetRootGameObjects().Sum(g => g.GetComponentsInChildren<RobotSpawner>(true).Length);
            checks.That(spawners == 1, $"{scene.name} is saved with {spawners} RobotSpawners, not one");
            checks.That(AllSpawners(scene).Length == 0, $"{scene.name} is saved with an AI robot's spawner: it would ship in the game");
        }
        GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        checks.That(MatchLineup.AiPrefab(RoboSimPaths.LoadRobotCatalog()) == v3, $"the catalog's '{MatchLineup.AiRobotId}' is not {AddTestAiRobot.AiPrefabPath}");
    }

    // The name plates' made-up team numbers (Connor 12-24: "jsut generate random numbers and letters", like 654V): 1 to 5
    // digits, no leading 0, then a capital letter; every length and every letter turns up. Each alliance's own colour.
    // And never a plate outside Play: the Play session checks the plates themselves.
    private static void PlateNumbers(ValidationUtil.Checks checks, StringBuilder table)
    {
        var rng = new System.Random(654);
        var lengths = new HashSet<int>();
        var letters = new HashSet<char>();
        string bad = "";
        var some = new List<string>();
        for (int i = 0; i < 20000; i++)
        {
            string team = RobotNamePlate.RandomTeam(rng);
            if (!TeamNumber.IsMatch(team) && bad == "") bad = team;
            lengths.Add(team.Length - 1);
            letters.Add(team[team.Length - 1]);
            if (i < 6) some.Add(team);
        }
        checks.That(bad == "", $"plates: every team number is 1 to 5 digits and a capital letter ({(bad == "" ? "so" : "not " + bad)})");
        checks.That(lengths.SetEquals(new[] { 1, 2, 3, 4, 5 }) && letters.Count == 26,
            $"plates: every length of number turns up ({string.Join(", ", lengths.OrderBy(n => n))}) and every letter ({letters.Count} of 26)");
        checks.That(RobotNamePlate.ColourOf(Alliance.Red) == MatchHud.RedColour && RobotNamePlate.ColourOf(Alliance.Blue) == MatchHud.BlueColour,
            "plates: red's plates are the red score's colour, blue's the blue score's");
        // Searched for in the scene, not with RobotNamePlate.Find: outside Play no OnEnable runs, so Find never sees one.
        var robot = new GameObject("Plate test robot") { hideFlags = HideFlags.HideAndDontSave };
        int before = Object.FindObjectsByType<RobotNamePlate>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length, after = -1;
        try
        {
            RobotAlliance.Set(robot, Alliance.Red);
            after = Object.FindObjectsByType<RobotNamePlate>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length;
            checks.That(after == before, $"plates: none is made outside Play, nothing a scene could be saved with ({before} before, {after} after)");
        }
        finally
        {
            Object.DestroyImmediate(robot);
            foreach (RobotNamePlate stray in Object.FindObjectsByType<RobotNamePlate>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (stray.Robot == null) Object.DestroyImmediate(stray.gameObject);
        }
        table.Append($"\nPlates: some numbers drawn: {string.Join(", ", some)}");
    }

    private static void Spots(ValidationUtil.Checks checks, StringBuilder table, string scenePath)
    {
        Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        string field = scene.name;
        AddTestAiRobot.AddFresh(scene, out _);      // one already there, as after Add Test AI Robot
        AddTestAiRobot.AddTwoVsTwo(scene, out _);
        List<AiRobotSpawner> spawners = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        AiRobotSpawner[] all = AllSpawners(scene);
        checks.That(spawners.Count == 3 && all.Length == 3 && spawners.All(all.Contains),
            $"{field}: three spawners after the tool ran twice over a test robot, not {all.Length}");
        checks.That(problems.Count == 0, $"{field}: a robot has no clear spot: {string.Join("; ", problems)}");
        if (spawners.Count != 3) return;

        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        var playerSo = new SerializedObject(player);
        Vector3 playerAt = playerSo.FindProperty("spawnPosition").vector3Value;
        Vector3 playerEuler = playerSo.FindProperty("spawnEuler").vector3Value;
        GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        Alliance[] expected = { Alliance.Red, Alliance.Blue, Alliance.Blue };
        string[] names = { MatchLineup.TeammateName, MatchLineup.BlueOneName, MatchLineup.BlueTwoName };
        var at = new Vector3[3];
        var euler = new Vector3[3];
        for (int i = 0; i < 3; i++)
        {
            var so = new SerializedObject(spawners[i]);
            at[i] = so.FindProperty("spawnPosition").vector3Value;
            euler[i] = so.FindProperty("spawnEuler").vector3Value;
            var alliance = (Alliance)so.FindProperty("alliance").enumValueIndex;
            string[] on = AddTestAiRobot.Modes.Where(m => so.FindProperty(m).boolValue).ToArray();
            checks.That(spawners[i].name == names[i] && alliance == expected[i],
                $"{field}: robot {i + 1} is '{spawners[i].name}' playing for {alliance}, not '{names[i]}' for {expected[i]}");
            checks.That(on.Length == 1 && on[0] == "playWholeMatch",
                $"{field}: '{spawners[i].name}' plays [{string.Join(", ", on)}], not a whole match alone");
            checks.That(so.FindProperty("prefab").objectReferenceValue == v3, $"{field}: '{spawners[i].name}' does not drive the v3");
            List<string> blockers = AddTestAiRobot.Blockers(v3, at[i], euler[i], player);
            checks.That(blockers.Count == 0, $"{field}: '{spawners[i].name}' would spawn inside {string.Join(", ", blockers)}");
        }
        table.Append($"\n{field}: player at {playerAt.x:F1}, {playerAt.z:F1}; " +
                     string.Join("; ", spawners.Select((s, i) => $"{s.name} at {at[i].x:F1}, {at[i].z:F1} heading {euler[i].y:F0}")));

        // The size the line-up counts a robot as, read off the prefab, against a real copy's: never smaller, hardly bigger.
        Vector3 sized = MatchLineup.SizeOf(v3, euler[0]), real = AddTestAiRobot.PlacedFootprint(v3, playerAt, playerEuler, player).size;
        Vector3 over = sized - real;
        checks.That(Mathf.Min(over.x, over.y, over.z) >= -0.01f && Mathf.Max(over.x, over.z) <= 0.5f,
            $"{field}: the line-up counts a v3 as {sized.x:F2} x {sized.y:F2} x {sized.z:F2}; a real one is {real.x:F2} x {real.y:F2} x {real.z:F2}");
        table.Append($"\n{field}: a v3 counted {sized.x:F2} x {sized.y:F2} x {sized.z:F2}, really {real.x:F2} x {real.y:F2} x {real.z:F2}");

        // Apart: the four placed footprints, the player's measured as a v3.
        Bounds[] stands = new[] { AddTestAiRobot.PlacedFootprint(v3, playerAt, playerEuler, player) }
            .Concat(at.Select((a, i) => AddTestAiRobot.PlacedFootprint(v3, a, euler[i], player))).ToArray();
        float closest = ClosestPair(stands, out string pair);
        checks.That(closest >= MatchLineup.RobotGap - 0.01f,
            $"{field}: two robots start {closest:F2} apart ({pair}), less than {MatchLineup.RobotGap}");

        // The start rule (Connor 12-31): every robot against a wall, whole in a quadrant of its own.
        checks.That(Mathf.Abs(Mathf.DeltaAngle(playerEuler.y, 180f)) <= FacingWithin,
            $"{field}: the player's robot starts turned 180 from its prefab, not {playerEuler.y:F0}");
        Physics.SyncTransforms();
        string[] who = { "the player", "the teammate", "blue 1", "blue 2" };
        string[] starts = stands.Select(StartsIn).ToArray();
        checks.That(starts.SequenceEqual(new[] { "West", "South", "East", "North" }),
            $"{field}: each robot starts touching the wall of its own quadrant, whole inside it: " +
            string.Join("; ", starts.Select((s, i) => $"{who[i]} {s}")));
        table.Append($"\n{field}: " + string.Join("; ", starts.Select((s, i) => $"{who[i]} starts in {s}, {stands[i].center.x:F2}, {stands[i].center.z:F2}")));
        foreach (RobotModelCatalog.Entry entry in RoboSimPaths.LoadRobotCatalog().models.Where(e => e?.prefab != null))
        {
            Bounds its = AddTestAiRobot.PlacedFootprint(entry.prefab, playerAt, playerEuler, player);
            string inside = string.Join(", ", AddTestAiRobot.Blockers(entry.prefab, playerAt, playerEuler, player));
            checks.That(StartsIn(its) == "West" && inside == "",
                $"{field}: the player's {entry.prefab.name} starts in {StartsIn(its)}, not touching the West wall, or inside [{inside}]");
        }

        // Sides, by red's loaders.
        Physics.SyncTransforms();
        Vector3 centre = PlayRobot.FieldCentre();
        MatchLoaderController[] redLoaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None)
            .Where(l => l.Alliance == Alliance.Red).ToArray();
        checks.That(redLoaders.Length > 0, $"{field}: no red loader to tell red's side by");
        if (redLoaders.Length > 0)
        {
            // By where each hands out its load: a field part's own transform sits at the field FBX's origin.
            Vector3 redWay = redLoaders.Aggregate(Vector3.zero, (s, l) => s + (l.SpawnAnchor != null ? l.SpawnAnchor.position : l.transform.position))
                             / redLoaders.Length - centre;
            redWay.y = 0f;
            float Side(Vector3 p) => Vector3.Dot(p - centre, redWay);
            checks.That(Side(playerAt) > 0f && Side(at[0]) > 0f && Side(at[1]) < 0f && Side(at[2]) < 0f,
                $"{field}: sides by red's loaders: player {Side(playerAt):F1}, teammate {Side(at[0]):F1} (both > 0), " +
                $"blue {Side(at[1]):F1} and {Side(at[2]):F1} (both < 0)");

            // Right as each driver sees it, standing behind their own wall looking in: red looks away from red's
            // loaders, blue towards them.
            Vector3 redRight = Vector3.Cross(Vector3.up, -redWay.normalized), blueRight = -redRight;
            float mateRight = Vector3.Dot(at[0] - playerAt, redRight), blueTwoRight = Vector3.Dot(at[2] - at[1], blueRight);
            checks.That(mateRight > 0f && blueTwoRight > 0f,
                $"{field}: the teammate is {mateRight:F1} to the player's right as seen from behind red's wall looking in, and blue's " +
                $"second robot {blueTwoRight:F1} to the first's right as seen from behind blue's (both > 0)");
            table.Append($"\n{field}: the teammate {mateRight:F1} to the player's right, blue's second {blueTwoRight:F1} to the first's");

            Physics.SyncTransforms();
            var zones = new List<AiLoadZones.Area>();
            AiLoadZones.Read(zones);
            string InZones(Bounds b) => string.Join(", ", zones.Where(z => z.Zone.Overlaps(Rect.MinMaxRect(b.min.x, b.min.z, b.max.x, b.max.z)))
                .Select(z => z.Loader.name));
            string inZone = string.Join("; ", Enumerable.Range(0, 3).Where(i => InZones(stands[i + 1]) != "")
                .Select(i => $"{names[i]} in {InZones(stands[i + 1])}"));
            checks.That(zones.Count > 0 && inZone == "",
                $"{field}: no AI robot starts in a Load Zone ({zones.Count} zones; {(inZone == "" ? "none does" : inZone)})");
            table.Append($"\n{field}: Load Zones " + string.Join("; ", zones.Select(z =>
                             $"{z.Loader.name} x {z.Zone.xMin:F1} to {z.Zone.xMax:F1}, z {z.Zone.yMin:F1} to {z.Zone.yMax:F1}")) +
                         $"; the player's spawn in [{InZones(stands[0])}]");
        }
        float mates = Flat(playerAt - at[0]).magnitude, blues = Flat(at[1] - at[2]).magnitude;
        checks.That(mates >= MatchLineup.PartnerApart && blues >= MatchLineup.PartnerApart,
            $"{field}: an alliance starts bunched: red {mates:F1} apart, blue {blues:F1} apart (at least {MatchLineup.PartnerApart}); the middle " +
            $"{centre.x:F1}, {centre.z:F1}, the player {playerAt.x:F1}, {playerAt.z:F1}, the three " +
            string.Join("; ", at.Select(a => $"{a.x:F1}, {a.z:F1}")));
        // The main field is the same turned half a turn about its middle, so the blue two stand where the red two do,
        // turned. (Lite is not: one of each structure.)
        if (scenePath == RoboSimPaths.MainScene)
        {
            Vector3 Turned(Vector3 v) => new Vector3(2f * centre.x - v.x, v.y, 2f * centre.z - v.z);
            float offMirror = Mathf.Max(Flat(stands[2].center - Turned(stands[0].center)).magnitude,
                                        Flat(stands[3].center - Turned(stands[1].center)).magnitude);
            checks.That(offMirror <= 0.05f,
                $"{field}: the blue two stand where the player and the teammate do, turned about the middle: {offMirror:F2} off at most (0.05)");
        }
        float redFacing = Mathf.Abs(Mathf.DeltaAngle(euler[0].y, playerEuler.y));
        float blueFacing = Mathf.Max(Mathf.Abs(Mathf.DeltaAngle(euler[1].y, playerEuler.y + 180f)),
            Mathf.Abs(Mathf.DeltaAngle(euler[2].y, playerEuler.y + 180f)));
        checks.That(redFacing <= FacingWithin && blueFacing <= FacingWithin,
            $"{field}: facing: the teammate {redFacing:F1} degrees off the player's heading, the blue two {blueFacing:F1} off its reverse");

        // A crate where the teammate stands: moved to a clear spot near by.
        GameObject crate = ValidationUtil.MakeBox(null, "AiTwoVsTwo Crate", new Vector3(at[0].x, 1.5f, at[0].z), new Vector3(3f, 3f, 3f));
        try
        {
            Physics.SyncTransforms();
            List<AiRobotSpawner> moved = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> crateProblems);
            Vector3 mateAt = new SerializedObject(moved[0]).FindProperty("spawnPosition").vector3Value;
            List<string> blockers = AddTestAiRobot.Blockers(v3, mateAt, euler[0], player);
            float shifted = Flat(mateAt - at[0]).magnitude;
            checks.That(crateProblems.Count == 0 && blockers.Count == 0 && shifted > 0.1f && shifted <= MatchLineup.SearchReach * Mathf.Sqrt(2f) + 0.01f,
                $"{field}: a crate on the teammate's spot: moved {shifted:F1} to {mateAt.x:F1}, {mateAt.z:F1}, inside " +
                $"[{string.Join(", ", blockers)}] ({string.Join("; ", crateProblems)})");
            table.Append($"\n{field}: a crate on the teammate's spot moved it {shifted:F1}");
        }
        finally
        {
            Object.DestroyImmediate(crate);
            Physics.SyncTransforms();
        }

        // A robot already standing on the spot asked for: the spot moves until the two are RobotGap apart.
        Bounds there = AddTestAiRobot.PlacedFootprint(v3, at[0], euler[0], player);
        Vector3 spot = MatchLineup.ClearSpot(MatchLineup.SizeOf(v3, euler[0]), at[0], player, new List<Bounds> { there }, out Bounds stood, out string clash);
        float gap = MatchLineup.Apart(there, stood);
        checks.That(clash == null && gap >= MatchLineup.RobotGap - 0.01f && AddTestAiRobot.Blockers(v3, spot, euler[0], player).Count == 0,
            $"{field}: a robot on the teammate's spot: moved to {spot.x:F1}, {spot.z:F1}, {gap:F2} from it (at least {MatchLineup.RobotGap}; {clash})");
        table.Append($"\n{field}: a robot on the teammate's spot moved it {Flat(spot - at[0]).magnitude:F1}, {gap:F2} clear");

        int removed = AddTestAiRobot.Remove(scene);
        checks.That(removed == 3 && AllSpawners(scene).Length == 0, $"{field}: Remove Test AI Robot took out {removed}, not all three");
    }

    // The quadrant whose wall `b` touches, with all four of its corners in that quadrant; or what is wrong. Worked out
    // from the walls and FieldLayout's triangles, not from the line-up's own rule.
    internal const float Touching = 0.05f;   // half a centimetre
    internal static string StartsIn(Bounds b)
    {
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ) || !FieldLayout.TryBuild(out FieldLayout layout))
            return "no field";
        string wall = maxX - b.max.x <= Touching ? "West" : b.min.x - minX <= Touching ? "East"
            : maxZ - b.max.z <= Touching ? "South" : b.min.z - minZ <= Touching ? "North" : null;
        if (wall == null) return $"no wall ({Mathf.Min(maxX - b.max.x, b.min.x - minX, maxZ - b.max.z, b.min.z - minZ):F2} off the nearest)";
        string[] corners = new[] { (b.min.x, b.min.z), (b.min.x, b.max.z), (b.max.x, b.min.z), (b.max.x, b.max.z) }
            .Select(c => layout.QuadrantAt(new Vector3(c.Item1, 0f, c.Item2)).Name).Distinct().ToArray();
        return corners.Length == 1 && corners[0] == wall ? wall : $"{wall}'s wall but across {string.Join(" and ", corners)}";
    }

    private static AiRobotSpawner[] AllSpawners(Scene scene) =>
        scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AiRobotSpawner>(true)).ToArray();

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // The two footprints nearest each other, edge to edge (0 = the player's, then the three AI robots').
    private static float ClosestPair(Bounds[] stands, out string pair)
    {
        float closest = float.PositiveInfinity;
        pair = "";
        for (int i = 0; i < stands.Length; i++)
            for (int j = i + 1; j < stands.Length; j++)
            {
                float apart = MatchLineup.Apart(stands[i], stands[j]);
                if (apart >= closest) continue;
                closest = apart;
                pair = $"{(i == 0 ? "player" : "AI " + i)} and AI {j}";
            }
        return closest;
    }

    // ---- The Play session ----------------------------------------------------------------------

    static AiTwoVsTwoSessionValidation()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 2700);
        Register(AtGoalName, AtGoalSession, () => RestoreSelectedModel(AtGoalName), 2700);
        Register(RivalsName, RivalsSession, () => RestoreSelectedModel(RivalsName), 2700);
        Register(TalkName, TalkSession, () => RestoreSelectedModel(TalkName), 2700);
    }

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        List<AiRobotSpawner> spawners = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        PlayerIntoLoadZone(scene, spawners);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true);
    }

    // A SECOND SESSION: the player's robot parked at a red goal, holding its pin, as if about to score. The red teammate
    // is offered that goal and never goes for it (slice 5, Connor 12-28: "keep off your goal"). First, set up by the
    // test, what a match seldom brings about: a pin worth something only on a goal that is taken, and a goal task
    // choosing for itself while its teammate is on its way to score.
    private const string AtGoalName = "AiTeammateSessionValidation";
    private const string PlayersGoal = "GoalRedSouth";
    private const float AtGoalSeconds = 60f, StandsOff = 5.5f;   // v3 lines up to score 5.3 out
    public static void RunBatchAtGoal()
    {
        RequireBatchMode(AtGoalName);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        List<AiRobotSpawner> spawners = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        var so = new SerializedObject(player);
        Vector3 was = so.FindProperty("spawnPosition").vector3Value, euler = so.FindProperty("spawnEuler").vector3Value;
        GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        GoalStack goal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).First(g => g.name == PlayersGoal);
        Vector3 goalAt = FieldLayout.PositionOf(goal), away = PlayRobot.FieldCentre() - goalAt;
        away.y = 0f;
        var taken = spawners.Select(sp =>
        {
            var o = new SerializedObject(sp);
            return AddTestAiRobot.PlacedFootprint(v3, o.FindProperty("spawnPosition").vector3Value, o.FindProperty("spawnEuler").vector3Value, player);
        }).ToList();
        Vector3 ask = goalAt + away.normalized * StandsOff;
        Vector3 at = MatchLineup.ClearSpot(MatchLineup.SizeOf(v3, euler), new Vector3(ask.x, was.y, ask.z), player, taken, out _, out string problem);
        if (problem != null) throw new InvalidOperationException($"No clear spot for the player by {PlayersGoal}: {problem}");
        so.FindProperty("spawnPosition").vector3Value = at;
        so.ApplyModifiedPropertiesWithoutUndo();
        GiveThePlayer(AtGoalName, AddTestAiRobot.AiPrefabPath);
        Begin(AtGoalName, preload: true);
    }

    // A chooser that counts as playing, so its tasks may ask it what is taken, and never asks or switches them itself.
    internal static void Quiet(AiChooser chooser)
    {
        chooser.Begin();
        var pricedAt = (float[])typeof(AiChooser).GetField("pricedAt", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(chooser);
        for (int i = 0; i < pricedAt.Length; i++) pricedAt[i] = float.PositiveInfinity;
    }

    internal static MethodInfo Private(Type type, string method) => type.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);

    // Turns a quadrant's Toggle on, a face at a time as a strike does, until it is set to `colour`.
    internal static IEnumerable Turn(FieldLayout.Quadrant quadrant, FieldColour colour)
    {
        Rigidbody body = quadrant.Toggle.GetComponent<Rigidbody>();
        Vector3 axis = (quadrant.Toggle.transform.rotation * quadrant.Toggle.GetComponent<HingeJoint>().axis).normalized;
        for (int n = 0; n < 3 && quadrant.ToggleColour != colour; n++)
        {
            body.WakeUp();
            body.angularVelocity = axis * 30f;      // rad/s: the catch stops it one face on (RollerSnap)
            float from = Time.time;
            while ((Time.time - from < 0.3f || !quadrant.Toggle.Seated) && Time.time - from < 3f) yield return null;
        }
    }

    // A THIRD SESSION: what a blue robot's prices make of an opponent (AiRivals, slice 5c), the red teammate driven by the
    // test: at a piece with room for it, parked, at it again holding all it can, and at a Toggle and then parked there.
    private const string RivalsName = "AiRivalsSessionValidation";
    public static void RunBatchRivals()
    {
        RequireBatchMode(RivalsName);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(RivalsName, AddTestAiRobot.AiPrefabPath);
        Begin(RivalsName, preload: true);
    }

    internal static T Field<T>(object of, string name) => (T)of.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(of);

    private static IEnumerator RivalsSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser rival = AllChoosers().FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        AiChooser us = AllChoosers().Where(c => RobotAlliance.Of(c) == Alliance.Blue).OrderBy(c => c.name).FirstOrDefault();
        Claim(rival != null && us != null, "a red AI robot and a blue one");
        if (rival == null || us == null) yield break;
        foreach (AiChooser c in AllChoosers()) c.Stop();
        AiDriver theirs = rival.GetComponent<AiDriver>(), ours = us.GetComponent<AiDriver>();
        AiGoalTask goalTask = us.GetComponent<AiGoalTask>();
        AiToggleTask toggleTask = us.GetComponent<AiToggleTask>();

        // Ours puts its pin down, so its goal task prices the floor.
        Doing = "putting its pin down";
        Quiet(us);
        goalTask.Price();
        Private(typeof(AiGoalTask), "StartEmptying").Invoke(goalTask, new object[] { "for the test" });
        float from = Time.time;
        while (us.GetComponentsInChildren<IntakePull>(true).Any(i => i.HeldCount > 0) && Time.time - from < 3f) yield return null;
        Private(typeof(AiGoalTask), "RunIntakes").Invoke(goalTask, new object[] { 0f });
        goalTask.Stop();
        foreach (object _ in Hold(4f)) yield return null;

        // The part taken off a piece where it is priced: the goal task's own reading. NaN: it did not price that piece.
        float PricedLess(Rigidbody piece)
        {
            goalTask.Price();
            int i = Field<List<Rigidbody>>(goalTask, "candidates").IndexOf(piece);
            return i >= 0 ? Field<List<AiGoalChoice.Piece>>(goalTask, "pieceData")[i].Less : float.NaN;
        }
        goalTask.Price();
        List<Rigidbody> floor = Field<List<Rigidbody>>(goalTask, "candidates").Where(c => c != null).ToList();
        int off = Field<List<AiGoalChoice.Piece>>(goalTask, "pieceData").Count(p => p.Less > 0f);
        Claim(floor.Count > 5 && off == 0, $"every robot standing still, none of the {floor.Count} pieces priced counts for less ({off} do)");

        // The piece: the furthest from us of those priced. The rival starts RunAt from it, toward the middle of the field.
        const float RunAt = 12f;
        Rigidbody first = floor.OrderByDescending(p => (Flat(AiPickup.Where(p)) - ours.Position).magnitude).First();
        Vector2 firstAt = Flat(AiPickup.Where(first));
        Vector2 home = firstAt + (Flat(PlayRobot.FieldCentre()) - firstAt).normalized * RunAt;
        IEnumerable GoHome()
        {
            theirs.DriveTo(new Vector3(home.x, 0f, home.y));
            float began = Time.time;
            while (theirs.State == AiDriver.DriveState.Driving && Time.time - began < 12f) yield return null;
            theirs.Stop();
            foreach (object _ in Hold(0.5f)) yield return null;
        }
        Doing = "an opponent driving at a piece";
        foreach (object _ in GoHome()) yield return null;
        float ourWay = (firstAt - ours.Position).magnitude, theirWay = (firstAt - theirs.Position).magnitude;
        Claim(theirWay > 6f && theirWay < ourWay - 2f, $"{first.name} lies {ourWay:F1} from us and {theirWay:F1} from the red robot");

        // Drives the rival at a piece, looking every step until it is there; then how it is priced with the rival stood still.
        float most = 0f, priced = float.NaN;
        string words = "";
        IEnumerable DriveAt(Rigidbody target)
        {
            most = 0f; priced = float.NaN; words = "";
            Vector2 to = Flat(AiPickup.Where(target));
            theirs.DriveTo(new Vector3(to.x, 0f, to.y));
            EachStep(() =>
            {
                float less = us.LessForPiece(to);
                most = Mathf.Max(most, less);
                if (!float.IsNaN(priced) || less <= 0f) return;
                priced = PricedLess(target);
                words = goalTask.Ways.Select(w => w.What).FirstOrDefault(w => w.Contains("may be there first")) ?? "";
            });
            float began = Time.time;
            while (theirs.State == AiDriver.DriveState.Driving && Time.time - began < 12f) yield return null;
            StopEachStep();
            theirs.Stop();
        }

        foreach (object _ in DriveAt(first)) yield return null;
        Claim(Mathf.Approximately(most, us.lessForPiece) && Mathf.Approximately(priced, us.lessForPiece),
            $"an opponent driving at {first.name}, nearer than us: it counts {us.lessForPiece * 100f:F0}% less, and is priced so ({most:F2} off, priced with {priced:F2} off; \"{words}\")");
        foreach (object _ in Hold(1.5f)) yield return null;
        off = 0;
        goalTask.Price();
        off = Field<List<AiGoalChoice.Piece>>(goalTask, "pieceData").Count(p => p.Less > 0f);
        Claim(off == 0 && us.LessForPiece(firstAt) == 0f, $"parked {(theirs.Position - firstAt).magnitude:F1} from it, it takes nothing off any piece ({off} count for less)");

        // Back where it began, and the same drive again holding a second piece.
        Doing = "an opponent with its hands full";
        foreach (object _ in GoHome()) yield return null;
        IntakePull[] hands = rival.GetComponentsInChildren<IntakePull>(true);
        Rigidbody extra = floor.First(p => p != first && IntakePull.CarrierOf(p) == null);
        hands.First(i => i.HeldCount > 0).TryCapture(extra);
        yield return null;
        int holds = hands.Sum(i => i.HeldCount);
        Vector2 set = theirs.Position;
        foreach (object _ in DriveAt(first)) yield return null;
        float drove = (theirs.Position - set).magnitude;
        Claim(holds == 2 && drove > 6f && most == 0f, $"the same drive ({drove:F1} units) holding {holds} pieces, all it can: nothing off ({most:F2})");

        Doing = "an opponent at a Toggle";
        FieldLayout.TryBuild(out FieldLayout layout);
        // The Toggle nearest it, and the next if something keeps it from getting to that one.
        FieldLayout.Quadrant quadrant = null;
        int slot = -1;
        float before = 0f, away = float.PositiveInfinity;
        float ToggleLess() { toggleTask.Price(); return Field<List<AiToggleTask.Option>>(toggleTask, "options")[slot].Less; }
        foreach (FieldLayout.Quadrant q in layout.Quadrants.Where(q => q.Toggle != null)
                     .OrderBy(q => (Flat(FieldLayout.AxleOf(q.Toggle)) - theirs.Position).magnitude - (Flat(FieldLayout.AxleOf(q.Toggle)) - ours.Position).magnitude).ToArray())
        {
            quadrant = q;
            toggleTask.Price();
            slot = Field<List<FieldLayout.Quadrant>>(toggleTask, "quadrants").FindIndex(o => o.Toggle == q.Toggle);
            before = ToggleLess();
            Vector2 middle = (Vector2)Private(typeof(AiToggleTask), "MiddleOf").Invoke(toggleTask, new object[] { q.Toggle });
            Vector2 spot = middle - q.Direction * 5.5f;
            theirs.DriveTo(new Vector3(spot.x, 0f, spot.y));
            from = Time.time;
            while (theirs.State == AiDriver.DriveState.Driving && Time.time - from < 15f) yield return null;
            theirs.Stop();
            away = (MiddleOf(rival.gameObject) - middle).magnitude;
            if (away <= AiRivals.ToggleWithin - 0.5f) break;
        }
        foreach (object _ in Hold(1f)) yield return null;
        float at = ToggleLess();
        foreach (object _ in Hold(AiRivals.MovedWithin + 0.5f)) yield return null;
        float parked = ToggleLess();
        Claim(before == 0f && Mathf.Approximately(at, us.lessForToggle),
            $"an opponent at the {quadrant.Name} Toggle, {away:F1} from it: it counts {us.lessForToggle * 100f:F0}% less ({before:F2} off before, {at:F2} then)");
        Claim(parked == 0f, $"stood there {AiRivals.MovedWithin + 1.5f:F1} s, it is parked, and takes nothing off ({parked:F2})");
    }

    private static float TalkLevel()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-aiTalk");
        return i >= 0 ? float.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture) : 1f;
    }

    // A FOURTH SESSION: blue's two choosers at each Communication level (slice 5d), on made-up tasks, so what each is
    // offered is known. Both want X most; the pair is worth the most with the first on X and the second on Y.
    private const string TalkName = "AiTalkSessionValidation";
    public static void RunBatchTalk()
    {
        RequireBatchMode(TalkName);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(TalkName, AddTestAiRobot.AiPrefabPath);
        Begin(TalkName, preload: true);
    }

    // A task with fixed ways that, like the real ones, asks its chooser what is taken before it settles on one.
    private class MadeUp : AiChooser.ITask
    {
        private readonly AiChooser chooser;
        private readonly List<AiChooser.Offer> ways;
        public MadeUp(AiChooser chooser, params (object goal, float rate)[] ways)
        {
            this.chooser = chooser;
            this.ways = ways.Select(w => new AiChooser.Offer { Rate = w.rate, Points = 10f * w.rate, Seconds = 10f, What = (string)w.goal, Job = new AiAssignment.Job { Goal = w.goal } }).ToList();
        }
        public bool Begin(bool forget) { Job = ways.Where(w => !chooser.Taken(w.Job.Goal)).OrderByDescending(w => w.Rate).Select(w => w.Job).FirstOrDefault(); return true; }
        public void Stop() => Job = default;
        public AiChooser.Offer Price() => ways.OrderByDescending(w => w.Rate).First();
        public IReadOnlyList<AiChooser.Offer> Ways => ways;
        public AiAssignment.Job Job { get; set; }
        public bool Idle => !Job.Any;
        public bool MayStop => true;
    }

    private static IEnumerator TalkSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] blues = AllChoosers().Where(c => RobotAlliance.Of(c) == Alliance.Blue).OrderBy(c => c.name).ToArray();
        Claim(blues.Length == 2, "two blue AI robots");
        if (blues.Length != 2) yield break;
        Claim(AllChoosers().All(c => c.communication == 1f), "every AI robot starts with Communication at 1");
        AiChooser one = blues[0], two = blues[1];
        const string X = "X", Y = "Y", W = "W";

        // The seeds whose first two jobs are heard of, and whose first is missed, at a half.
        int hears = Enumerable.Range(1, 100).First(s => { var r = new System.Random(s); return r.NextDouble() > 0.6 && r.NextDouble() > 0.6; }), misses = Enumerable.Range(1, 100).First(s => new System.Random(s).NextDouble() < 0.4);
        void Give(AiChooser c, float level, int seed, params (object, float)[] ways)
        {
            c.communication = level;
            c.talkSeed = seed;
            c.Begin();
            typeof(AiChooser).GetField("tasks", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(c, new AiChooser.ITask[] { new MadeUp(c, ways), null, null, null });
        }

        // The first starts, the second half a second later. The seconds both were on X, whether at the end, and where each ended.
        float together = 0f;
        string ended = "";
        bool offersOpen = true, moved = false;
        IEnumerable Trial(float first, float second, int seed)
        {
            foreach (AiChooser c in AllChoosers()) c.Stop();
            int[] said = blues.Select(c => c.Log.Count).ToArray();
            together = 0f;
            offersOpen = true;
            Give(one, first, seed, (X, 3.5f), (Y, 0.5f));
            foreach (object _ in Hold(0.5f)) yield return null;
            Give(two, second, seed, (X, 5f), (Y, 4f));
            EachStep(() =>
            {
                if (one.Job.Clashes(two.Job)) together += Time.fixedDeltaTime;
                foreach (AiChooser c in blues) for (int t = 0; t < 4; t++) offersOpen &= c.Open[t].Rate == c.Offers[t].Rate || c.Prices == 0;
            });
            foreach (object _ in Hold(7f)) yield return null;
            StopEachStep();
            ended = $"{one.Job.Goal ?? "nothing"} and {two.Job.Goal ?? "nothing"}";
            moved = blues.Where((c, i) => c.Log.Skip(said[i]).Any(l => l.Contains("better done by its teammate") || l.Contains("another robot of ours has"))).Any();
        }

        Doing = "Communication 1";
        foreach (object _ in Trial(1f, 1f, misses)) yield return null;
        Claim(together == 0f && ended == "X and Y", $"at 1: never on one job, and the best pair ({ended}; together {together:F2} s)");
        Doing = "Communication 0.5, heard";
        foreach (object _ in Trial(0.5f, 0.5f, hears)) yield return null;
        // The second hears 2 s after the first began, 1.5 s after it began itself; then one look (0.5 s) and its turn to ask.
        Claim(together > 1.2f && together < 2.6f && ended == "X and Y", $"at 0.5, the job heard of late: both on X for {together:F2} s, then the best pair ({ended})");
        Doing = "Communication 0.5, missed";
        foreach (object _ in Trial(0.5f, 0.5f, misses)) yield return null;
        Claim(together > 6f && ended == "X and X" && !moved, $"at 0.5, both jobs missed: both stay on X ({ended}, {together:F2} s)");
        Doing = "Communication 0";
        foreach (object _ in Trial(0f, 0f, hears)) yield return null;
        Claim(together > 6f && ended == "X and X" && offersOpen && !moved, $"at 0: each takes its own best offer, both on X, and neither gives way ({ended}, {together:F2} s, {(offersOpen ? "every offer open" : "an offer HELD BACK")})");
        // The first between jobs, and asking for none, for longer than any news takes: knowing that, the second would leave X
        // for it, the best pair.
        var firstAsks = Field<float[]>(one, "pricedAt");
        for (int i = 0; i < firstAsks.Length; i++) firstAsks[i] = float.PositiveInfinity;
        ((MadeUp)Field<AiChooser.ITask[]>(one, "tasks")[0]).Job = default;
        foreach (object _ in Hold(AiTeamTalk.LatestNews + 1.5f)) yield return null;
        Claim(one.Offers[0].Any && !one.Job.Any && ReferenceEquals(two.Job.Goal, X), $"at 0, its teammate between jobs for {AiTeamTalk.LatestNews + 1.5f} s: it stays on its own best ({two.Job.Goal})");
        Doing = "Communication 1 and 0";
        foreach (object _ in Trial(1f, 0f, hears)) yield return null;
        float oneWay = together;
        foreach (object _ in Trial(0f, 1f, hears)) yield return null;
        Claim(oneWay > 6f && together > 6f && !moved, $"one at 1 with one at 0, either way round: as at 0 (together {oneWay:F2} and {together:F2} s)");

        // What a task is told is taken, as its teammate moves from X to W. The one asking chooses nothing itself.
        Doing = "Taken";
        IEnumerable Move(float level, float after)
        {
            foreach (AiChooser c in blues) c.Stop();
            Give(one, level, hears, (X, 3f));
            Give(two, level, hears, (Y, 1f));
            foreach (AiChooser c in blues)
            {
                var pricedAt = Field<float[]>(c, "pricedAt");
                for (int i = 0; i < pricedAt.Length; i++) pricedAt[i] = float.PositiveInfinity;
            }
            var task = (MadeUp)Field<AiChooser.ITask[]>(one, "tasks")[0];
            task.Job = new AiAssignment.Job { Goal = X };
            foreach (object _ in Hold(3f)) yield return null;
            task.Job = new AiAssignment.Job { Goal = W };
            foreach (object _ in Hold(after)) yield return null;
        }
        string TakenNow() => string.Join(" ", new[] { X, Y, W }.Where(g => two.Taken(g)));
        // Both on X, and it has heard so: neither drops it for that.
        foreach (object _ in Move(0.5f, 2.5f)) yield return null;
        AiAssignment.Job own = two.Job;
        bool wasTaken = two.Taken(W);
        ((MadeUp)Field<AiChooser.ITask[]>(two, "tasks")[0]).Job = new AiAssignment.Job { Goal = W };
        Claim(!own.Any && wasTaken && !two.Taken(W), $"at 0.5, W is taken while it has nothing on ({wasTaken}), and not once it is on W itself ({!two.Taken(W)})");
        foreach (object _ in Move(1f, 0.1f)) yield return null;
        string atOne = TakenNow();
        foreach (object _ in Move(0.5f, 1.5f)) yield return null;
        string before = TakenNow();
        foreach (object _ in Hold(1f)) yield return null;
        string later = TakenNow();
        foreach (object _ in Move(0f, 0.1f)) yield return null;
        string atNone = TakenNow();
        Claim(atOne == W && before == X && later == W && atNone == "",
            $"its teammate moving from X to W, what is taken: at 1 [{atOne}] at once (W); at 0.5 [{before}] 1.5 s later (X), [{later}] 2.5 s later (W); at 0 [{atNone}] (nothing)");
        foreach (AiChooser c in blues) c.Stop();
    }

    private static IEnumerator AtGoalSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser mate = AllChoosers().FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        RobotAlliance player = Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None).FirstOrDefault(r => r.Alliance == Alliance.Red && r.GetComponentInChildren<AiRobot>() == null);
        GoalStack goal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == PlayersGoal);
        Claim(mate != null && player != null && goal != null, "a red teammate, the player's robot and " + PlayersGoal);
        if (mate == null || player == null || goal == null) yield break;
        float off = (MiddleOf(player.gameObject) - Flat(FieldLayout.PositionOf(goal))).magnitude;

        // --- Set up by the test: that goal's Toggle red, blue's nearest goal's Toggle blue, so each pin is worth something there.
        foreach (AiChooser c in AllChoosers()) c.Stop();
        FieldLayout.TryBuild(out FieldLayout layout);
        GoalStack blueGoal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).FirstOrDefault(g => g.name == "GoalBlueEast");
        foreach (object _ in Turn(layout.QuadrantAt(FieldLayout.PositionOf(goal)), FieldColour.Red)) yield return null;
        foreach (object _ in Turn(layout.QuadrantAt(FieldLayout.PositionOf(blueGoal)), FieldColour.Blue)) yield return null;
        Claim(layout.YellowOwner(goal) == Alliance.Red && layout.YellowOwner(blueGoal) == Alliance.Blue,
            $"the test set the Toggles: {PlayersGoal}'s yellow is {layout.YellowOwner(goal)}'s, {blueGoal.name}'s {layout.YellowOwner(blueGoal)}'s");

        // Its goal task alone, no other goal open to it that its pin scores on: it keeps hold of the pin and waits.
        Doing = "keeping hold";
        AiGoalTask mateGoal = mate.GetComponent<AiGoalTask>();
        Quiet(mate);
        mateGoal.forgetSeconds = 1000f;
        foreach (GoalStack g in layout.QuadrantAt(FieldLayout.PositionOf(goal)).Goals)
            if (g != goal) Private(typeof(AiGoalTask), "LeaveAlone").Invoke(mateGoal, new object[] { g, FieldLayout.PositionOf(g) });
        mateGoal.Begin(false);
        float asked = Time.time;
        bool atIt = false, putDown = false;
        EachStep(() =>
        {
            atIt |= ReferenceEquals(mateGoal.Job.Goal, goal);
            putDown |= mateGoal.State == AiGoalTask.TaskState.Emptying;
        });
        while (mateGoal.State != AiGoalTask.TaskState.Waiting && !putDown && Time.time - asked < 15f) yield return null;
        StopEachStep();
        Rigidbody pin = mate.GetComponentInParent<MatchPreload>()?.Pin;
        Claim(mateGoal.State == AiGoalTask.TaskState.Waiting && !putDown && !atIt && HoldsAnywhere(mate.gameObject, pin),
            $"its pin worth something only on the player's goal, the teammate keeps hold of it and waits ({mateGoal.State}, " +
            $"{(HoldsAnywhere(mate.gameObject, pin) ? "holding it" : "NOT holding it")}{(atIt ? ", WENT there" : "")}: {mateGoal.Log.LastOrDefault()})");
        mateGoal.Stop();
        mate.Stop();

        // One blue robot going to score; the other's goal task, choosing for itself, takes no goal the first is on.
        Doing = "one goal each";
        AiChooser[] blues = AllChoosers().Where(c => RobotAlliance.Of(c) == Alliance.Blue).ToArray();
        blues[0].Begin();
        asked = Time.time;
        while (blues[0].Job.Goal == null && Time.time - asked < 5f) yield return null;
        string first = (blues[0].Job.Goal as GoalStack)?.name;
        AiGoalTask second = blues[1].GetComponent<AiGoalTask>();
        Quiet(blues[1]);
        string both = "";
        EachStep(() =>
        {
            if (both == "" && blues[0].Job.Clashes(second.Job)) both = $"{Time.time - asked:F1} s: {(second.Job.Goal as GoalStack)?.name}";
        });
        second.Begin(false);
        asked = Time.time;
        string[] went2 = { "" };
        while (blues[0].Job.Goal != null && Time.time - asked < 12f)
        {
            if (second.Job.Goal is GoalStack to && !went2[0].Contains(to.name)) went2[0] += to.name + " ";
            yield return null;
        }
        StopEachStep();
        Claim(first != null && both == "",
            $"one blue robot on its way to score on {first ?? "nothing"}, the other never took its job ({(both == "" ? $"it went for {went2[0]}then {second.State}" : both)})");
        second.Stop();
        blues[1].Stop();
        foreach (AiChooser c in AllChoosers()) { c.Stop(); c.Begin(); }

        Doing = "the player at a goal";
        Object.FindAnyObjectByType<MatchClock>()?.StartMatch(AtGoalSeconds);
        AiChooser.ITask[] tasks = { mate.GetComponent<AiGoalTask>(), mate.GetComponent<AiToggleTask>(), mate.GetComponent<AiLoadTask>(), mate.GetComponent<AiBlockTask>() };
        string went = "";
        int offered = 0, priced = 0, otherGoals = 0;
        object lastGoal = null;
        float started = Time.time;
        EachStep(() =>
        {
            object bound = mate.Job.Goal;
            if (ReferenceEquals(bound, goal) && went == "") went = $"{Time.time - started:F1} s, {mate.DoingName}";
            if (bound != null && !ReferenceEquals(bound, lastGoal) && !ReferenceEquals(bound, goal)) otherGoals++;
            lastGoal = bound;
            if (mate.Prices == priced) return;
            priced = mate.Prices;
            if (tasks.Any(t => t.Ways.Any(w => w.Any && ReferenceEquals(w.Job.Goal, goal)))) offered++;
        });
        while (Time.time - started < AtGoalSeconds - 1f) yield return null;
        StopEachStep();
        Claim(offered > 0, $"the player stands {off:F1} from {PlayersGoal}, and that goal is worth something to its teammate (at {offered} askings of {priced})");
        Claim(went == "", $"the teammate never went for the goal the player is at ({(went == "" ? "it did not" : went)}); it went for another {otherGoals} times");
        foreach (string line in mate.Log) Note(line);
    }

    // The player's robot starts in front of the red loader nearest it, in that loader's Load Zone, as if matchloading
    // there (Connor 12-24: a teammate at the player's loader "shouldn't get in my way and do something else"). The
    // nearest clear spot to InFrontBy out from the loader's spawn point, away from the wall it stands by. Not saved.
    private const float InFrontBy = 4.5f;
    private static void PlayerIntoLoadZone(Scene scene, List<AiRobotSpawner> spawners)
    {
        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        var playerSo = new SerializedObject(player);
        Vector3 was = playerSo.FindProperty("spawnPosition").vector3Value;
        Vector3 euler = playerSo.FindProperty("spawnEuler").vector3Value;
        GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
            throw new InvalidOperationException("The field has no walls to measure a Load Zone from.");
        var zones = new List<AiLoadZones.Area>();
        AiLoadZones.Read(zones);
        AiLoadZones.Area zone = zones.Where(z => z.Alliance == Alliance.Red && z.Loader.SpawnAnchor != null)
            .OrderBy(z => (Flat(z.Loader.SpawnAnchor.position) - Flat(was)).sqrMagnitude).FirstOrDefault();
        if (zone.Loader == null) throw new InvalidOperationException("The field has no red Load Zone.");
        Vector3 spawnAt = zone.Loader.SpawnAnchor.position;
        float[] toWall = { spawnAt.x - minX, maxX - spawnAt.x, spawnAt.z - minZ, maxZ - spawnAt.z };
        int wall = Array.IndexOf(toWall, toWall.Min());
        Vector3 inward = wall == 0 ? Vector3.right : wall == 1 ? Vector3.left : wall == 2 ? Vector3.forward : Vector3.back;
        var taken = spawners.Select(sp =>
        {
            var so = new SerializedObject(sp);
            return AddTestAiRobot.PlacedFootprint(v3, so.FindProperty("spawnPosition").vector3Value, so.FindProperty("spawnEuler").vector3Value, player);
        }).ToList();
        Vector3 ask = new Vector3(spawnAt.x, was.y, spawnAt.z) + inward * InFrontBy;
        Vector3 at = MatchLineup.ClearSpot(MatchLineup.SizeOf(v3, euler), ask, player, taken, out Bounds stands, out string problem);
        if (problem != null) throw new InvalidOperationException($"No clear spot for the player in {zone.Loader.name}'s Load Zone: {problem}");
        if (!zone.Zone.Overlaps(new Rect(stands.min.x, stands.min.z, stands.size.x, stands.size.z)))
            throw new InvalidOperationException($"The player's spot ({at.x:F1}, {at.z:F1}) is not in {zone.Loader.name}'s Load Zone {zone.Zone}.");
        playerSo.FindProperty("spawnPosition").vector3Value = at;
        playerSo.ApplyModifiedPropertiesWithoutUndo();
    }

    // One AI robot as the session watches it.
    private sealed class Ai
    {
        public string Name;
        public Alliance Alliance;
        public GameObject Robot;
        public AiChooser Chooser;
        public AiBlockTask Block;
        public AiGoalTask Goal;
        public AiToggleTask Toggle;
        public AiLoadTask Load;
        public AiPickup Picker;
        public AiChooser.ITask[] Tasks;     // in TaskNames' order
        public float Travelled;
        public Vector2 Was;
        public bool Chose;
        public int Noted;
        public readonly HashSet<string> GoalNoted = new HashSet<string>();
    }

    // The middle of a robot seen from above: its solid colliders' world box.
    internal static Vector2 MiddleOf(GameObject robot)
    {
        Bounds all = default;
        bool any = false;
        foreach (Collider c in robot.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !c.enabled) continue;
            if (!any) { all = c.bounds; any = true; } else all.Encapsulate(c.bounds);
        }
        return any ? Flat(all.center) : Flat(robot.transform.position);
    }

    private static readonly System.Text.RegularExpressions.Regex TeamNumber = new System.Text.RegularExpressions.Regex("^[1-9][0-9]{0,4}[A-Z]$");

    // Every robot has one plate: its alliance's colour, a team number no other plate has, floating clear above it, facing
    // the camera, and not part of the robot. Hidden only on the robot the follow camera follows, when that camera is the
    // one drawing.
    private static bool Plates(RobotAlliance[] robots, out string said)
    {
        var problems = new List<string>();
        var parts = new List<string>();
        var teams = new HashSet<string>();
        Camera cam = Camera.allCameras.Where(c => c.targetTexture == null).OrderByDescending(c => c.depth).FirstOrDefault();
        RobotChaseCamera chase = cam != null ? cam.GetComponent<RobotChaseCamera>() : null;
        foreach (RobotAlliance r in robots)
        {
            RobotNamePlate[] mine = RobotNamePlate.Live.Where(p => p != null && p.Robot == r.gameObject).ToArray();
            if (mine.Length != 1) { problems.Add($"{r.name} has {mine.Length} plates"); continue; }
            RobotNamePlate p = mine[0];
            Image back = p.GetComponentInChildren<Image>();
            if (back == null || back.color != RobotNamePlate.ColourOf(r.Alliance)) problems.Add($"{r.name}'s plate is not {r.Alliance}'s colour");
            if (p.Alliance != r.Alliance) problems.Add($"{r.name}'s plate says {p.Alliance}");
            if (!TeamNumber.IsMatch(p.Team ?? "")) problems.Add($"{r.name}'s team number '{p.Team}' is not digits and a letter");
            if (!teams.Add(p.Team)) problems.Add($"{p.Team} is on two plates");
            if (p.transform.parent != null || p.GetComponentInChildren<Collider>() != null) problems.Add($"{r.name}'s plate is part of something, or solid");
            float top = r.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger && c.enabled).Select(c => c.bounds.max.y).DefaultIfEmpty(0f).Max();
            var rect = (RectTransform)p.transform;
            float bottom = p.transform.position.y - rect.sizeDelta.y * 0.5f * p.transform.lossyScale.y;
            float over = (Flat(p.transform.position) - MiddleOf(r.gameObject)).magnitude;
            if (bottom < top + PlateAbove) problems.Add($"{r.name}'s plate's bottom {bottom:F2} is not clear of its top {top:F2}");
            if (over > PlateOver) problems.Add($"{r.name}'s plate is {over:F2} off its middle");
            bool followed = chase != null && chase.enabled && chase.Following != null &&
                            (chase.Following == r.transform || chase.Following.IsChildOf(r.transform) || r.transform.IsChildOf(chase.Following));
            if (p.Shown == followed) problems.Add($"{r.name}'s plate is {(p.Shown ? "shown" : "hidden")}{(followed ? ", the follow camera on it" : "")}");
            if (p.Shown && cam != null && Quaternion.Angle(p.transform.rotation, cam.transform.rotation) > PlateFacing)
                problems.Add($"{r.name}'s plate is {Quaternion.Angle(p.transform.rotation, cam.transform.rotation):F1} degrees off facing the camera");
            parts.Add($"{r.name} {p.Team} {p.Alliance}{(p.Shown ? "" : " (hidden: followed)")}, {bottom - top:F2} over its top");
        }
        said = string.Join("; ", parts) + (cam != null ? $"; drawn by {cam.name}" : "; no camera") + (problems.Count > 0 ? " -- " + string.Join("; ", problems) : "");
        return problems.Count == 0 && robots.Length > 0;
    }

    // One robot, AI or not, for the tipping and the field.
    private sealed class Body
    {
        public string Name;
        public Transform Root;
        public Vector3 LocalUp;     // the robot's own axis that pointed up once it had landed
    }

    // Is `piece` in any of `robot`'s intakes?
    private static bool HoldsAnywhere(GameObject robot, Rigidbody piece)
    {
        if (piece == null) return false;
        var held = new List<Rigidbody>();
        foreach (IntakePull intake in robot.GetComponentsInChildren<IntakePull>())
        {
            held.Clear();
            intake.HeldPieces(held);
            if (held.Contains(piece)) return true;
        }
        return false;
    }

    // Reads each robot's preload once MatchPreload has run (it switches itself off): "" when right.
    private static void SeePreloads(Dictionary<GameObject, string> seen)
    {
        foreach (RobotAlliance r in Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (seen.ContainsKey(r.gameObject)) continue;
            MatchPreload p = r.GetComponent<MatchPreload>();
            if (p == null || p.enabled) continue;
            seen[r.gameObject] = PreloadProblem(r, p);
        }
    }

    private static string PreloadProblem(RobotAlliance r, MatchPreload p)
    {
        if (p.Pin == null) return $"no pin ({p.Why})";
        IntakePull floor = AiPickup.FloorIntake(r.gameObject);
        var held = new List<Rigidbody>();
        floor.HeldPieces(held);
        if (held.Count != 1 || held[0] != p.Pin)
            return $"its floor intake holds {held.Count} ({string.Join(", ", held.Select(h => h.name))}), not its pin alone";
        PieceHalves.Look colour = r.Alliance == Alliance.Red ? PieceHalves.Look.Red : PieceHalves.Look.Blue;
        Vector3 away = (p.Pin.worldCenterOfMass - floor.MouthCentre).normalized;
        if (!PieceHalves.TryRead(p.Pin, away, out PieceHalves.Look near, out PieceHalves.Look far)) return "its halves cannot be read";
        if (near != colour || far != PieceHalves.Look.Yellow) return $"its {near} half toward the mouth and its {far} half away (wanted {colour}, then yellow)";
        float off = Vector3.Angle(GoalStack.StandingAxis(p.Pin, floor.SlotUp(0)), floor.SlotUp(0));
        return off <= 10f ? "" : $"{off:F0} degrees off the line of the intake's slots";
    }

    private static AiChooser[] allChoosers = new AiChooser[0];
    private static AiChooser[] AllChoosers()
    {
        if (allChoosers.Length < 3 || allChoosers.Any(c => c == null)) allChoosers = Object.FindObjectsByType<AiChooser>(FindObjectsSortMode.None);
        return allChoosers;
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        // Each robot's preload, read the step it is given (MatchPreload gives it on the robot's first physics step):
        // "" when it is right.
        var preloads = new Dictionary<GameObject, string>();
        // How many times the AI robots ask their tasks in one drawn frame (slice 4c: one at a time between them), from
        // the step they all start on.
        int mostPrices = 0, framePrices = 0, frame = -1;
        var pricesWere = new Dictionary<AiChooser, int>();
        string crowded = "";
        void CountPrices()
        {
            if (Time.frameCount != frame) { frame = Time.frameCount; framePrices = 0; }
            foreach (AiChooser c in AllChoosers())
            {
                pricesWere.TryGetValue(c, out int had);
                framePrices += c.Prices >= had ? c.Prices - had : c.Prices;     // Begin counts from 0 again
                pricesWere[c] = c.Prices;
            }
            if (framePrices > mostPrices) { mostPrices = framePrices; crowded = $"{Time.time:F2} s"; }
        }
        float level = TalkLevel();
        EachStep(() => { foreach (AiChooser c in AllChoosers()) c.communication = level; SeePreloads(preloads); CountPrices(); });
        foreach (object _ in Hold(Rest)) yield return null;
        StopEachStep();

        // --- Who is on the field ------------------------------------------------------------------
        Doing = "the field";
        var ais = new List<Ai>();
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None).OrderBy(s => s.name))
        {
            if (s.SpawnedRobot == null) continue;
            GameObject r = s.SpawnedRobot;
            ais.Add(new Ai
            {
                Name = s.name, Alliance = RobotAlliance.Of(r.transform), Robot = r, Chooser = r.GetComponent<AiChooser>(),
                Block = r.GetComponent<AiBlockTask>(), Goal = r.GetComponent<AiGoalTask>(), Toggle = r.GetComponent<AiToggleTask>(),
                Load = r.GetComponent<AiLoadTask>(), Picker = r.GetComponent<AiPickup>(),
                Was = Flat(r.transform.position),
                Tasks = new AiChooser.ITask[] { r.GetComponent<AiGoalTask>(), r.GetComponent<AiToggleTask>(), r.GetComponent<AiLoadTask>(), r.GetComponent<AiBlockTask>() },
            });
        }
        RobotAlliance[] robots = Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None);
        int red = robots.Count(r => r.Alliance == Alliance.Red), blue = robots.Count(r => r.Alliance == Alliance.Blue);
        bool playerRed = robots.Any(r => r.Alliance == Alliance.Red && ais.All(a => a.Robot != r.gameObject));
        Claim(ais.Count == 3 && robots.Length == 4 && red == 2 && blue == 2 && playerRed &&
              ais.Count(a => a.Alliance == Alliance.Red) == 1,
            $"four robots on the field: {robots.Length} ({red} red, {blue} blue), the player's red ({playerRed}), and three AI robots: " +
            string.Join(", ", ais.Select(a => $"{a.Name} {a.Alliance}")));
        Claim(ais.Count == 3 && ais.All(a => a.Chooser != null && a.Chooser.State == AiChooser.Phase.Choosing &&
                                             a.Chooser.Log.Any(l => l.Contains("playing the match for " + a.Alliance))),
            "each AI robot's chooser is playing the match for its own alliance: " +
            string.Join("; ", ais.Select(a => $"{a.Name} {(a.Chooser != null ? a.Chooser.State + " " + a.Chooser.Log.FirstOrDefault() : "no chooser")}")));
        string preloadWrong = string.Join("; ", robots.Select(r => (r, why: preloads.TryGetValue(r.gameObject, out string w) ? w : "never given"))
                                                        .Where(x => x.why != "").Select(x => $"{x.r.name}: {x.why}"));
        Claim(preloadWrong == "",
            $"each of the {robots.Length} robots started holding its alliance's pin alone in its floor intake, lying along the slots, yellow end " +
            $"away from the mouth{(preloadWrong == "" ? "" : ": " + preloadWrong)}");
        if (ais.Count != 3 || ais.Any(a => a.Chooser == null)) yield break;
        GameObject player = robots.First(r => ais.All(a => a.Robot != r.gameObject)).gameObject;
        Rigidbody playerPin = player.GetComponent<MatchPreload>()?.Pin;
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        var preloadCounted = new Dictionary<Ai, float>();
        float nextLook = 0f;

        var bodies = robots.Select(r => new Body
        {
            Name = ais.FirstOrDefault(a => a.Robot == r.gameObject)?.Name ?? "the player's robot",
            Root = r.transform,
            LocalUp = Quaternion.Inverse(r.transform.rotation) * Vector3.up,
        }).ToList();
        Physics.SyncTransforms();
        bool walls = RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);

        // --- Name plates (Connor 12-24) -------------------------------------------------------------------
        Doing = "name plates";
        Claim(Plates(robots, out string plates), "each robot has a name plate floating over it in its alliance's colour: " + plates);

        // --- The player in its Load Zone -------------------------------------------------------------------
        Doing = "the player's Load Zone";
        var zones = new List<AiLoadZones.Area>();
        AiLoadZones.Read(zones);
        RobotAlliance playerTag = player.GetComponent<RobotAlliance>();
        var found = new List<RobotAlliance>();
        int playerZone = zones.FindIndex(z => { AiLoadZones.RobotsIn(z, found); return z.Alliance == Alliance.Red && found.Contains(playerTag); });
        MatchLoaderController playerLoader = playerZone >= 0 ? zones[playerZone].Loader : null;
        Claim(playerLoader != null, $"the player's robot stands in red's Load Zone at {(playerLoader != null ? playerLoader.name : "no loader")}, as if matchloading");

        // --- Play ---------------------------------------------------------------------------------------
        Doing = "playing";
        MatchClock clock = Object.FindAnyObjectByType<MatchClock>();
        if (clock != null) clock.StartMatch(PlaySeconds);
        string ownBlocked = "", tipped = "", offField = "", playersLoader = "", tookFromZone = "", atTheirGoal = "";
        float worstTilt = 0f, longestInTheirZone = 0f;
        string longestInTheirZoneWho = "";
        int blockSteps = 0;
        var inTheirZoneSince = new Dictionary<Ai, float>();
        var atTheirGoalSince = new Dictionary<Ai, float>();
        var seenClosing = new HashSet<Rigidbody>();
        var goalAreas = goals.Where(g => AiGoalValue.AllianceGoalOf(g.name) != Alliance.None)
                             .Select(g => (alliance: AiGoalValue.AllianceGoalOf(g.name), at: Flat(FieldLayout.PositionOf(g)), name: g.name)).ToList();
        var inZone = zones.Select(_ => new List<RobotAlliance>()).ToList();
        Ai[] blues = ais.Where(a => a.Alliance == Alliance.Blue).ToArray();
        Ai mate = ais.First(a => a.Alliance == Alliance.Red);
        int clashSteps = 0, atPlayersGoalSteps = 0;
        string firstClash = "", spatWorth = "", listWrong = "", atPlayersGoal = "";
        bool clashing = false;
        int clashes = 0;
        var idleSince = new Dictionary<Ai, float>();
        var longestIdle = ais.ToDictionary(a => a, _ => 0f);
        var spat = ais.ToDictionary(a => a, _ => 0);
        var wasEmptying = new HashSet<Ai>();
        var pricesRead = new Dictionary<Ai, int>();
        var lessPieces = ais.ToDictionary(a => a, _ => 0);
        var lessToggles = ais.ToDictionary(a => a, _ => 0);
        FieldLayout.TryBuild(out FieldLayout worthLayout);
        // Where what the robot holds would score as it lies in the scoring intake, by the scoreboard's sums, whoever is on
        // that goal: "" for nowhere. Never the task's own Price: asking it changes what its chooser reads.
        string WorthPuttingOn(Ai a)
        {
            var driver = a.Robot.GetComponent<AiDriver>();
            var holds = new List<Rigidbody>();
            AiScore.ScoringIntake(a.Robot).HeldPieces(holds);
            if (holds.Count == 0) return "";
            Vector3 down = -new Vector3(driver.Forward.x, 0f, driver.Forward.y);
            var lands = new List<MatchRules.StackPiece>();
            foreach (Rigidbody p in holds) if (PieceHalves.TryStackPiece(p, down, out MatchRules.StackPiece read)) lands.Add(read);
            var stack = new List<MatchRules.StackPiece>();
            foreach (GoalStack g in goals)
            {
                if (!AiGoalValue.MayScoreOn(g.name, a.Alliance) || a.Goal.IsLeftAlone(g, FieldLayout.PositionOf(g)) || !g.TryGetSeat(holds[0], out _)) continue;
                PieceHalves.ReadGoal(g, stack);
                int net = AiGoalValue.OfAdding(stack, lands, worthLayout.YellowOwner(g), a.Alliance).Net;
                if (net > 0) return $"{Time.time - startedAt:F1} s: {a.Name}, {holds[0].name} worth {net} on {g.name}";
            }
            return "";
        }
        AiAssignment.Job JobOf(Ai a) => a.Chooser.Doing >= 0 ? a.Tasks[a.Chooser.Doing].Job : default;
        string Named(AiAssignment.Job j) => string.Join(", ", new[] { j.Goal, j.Piece, j.Also, j.Toggle, j.Loader, j.Opponent }
            .OfType<Object>().Where(o => o != null).Select(o => o.name));
        void SeeJobs()
        {
            // Two robots of one alliance on the same job.
            AiAssignment.Job one = JobOf(blues[0]), two = JobOf(blues[1]);
            bool clash = one.Clashes(two);
            if (clash)
            {
                clashSteps++;
                if (!clashing) clashes++;
                if (firstClash == "") firstClash = $"{Time.time - startedAt:F1} s: {blues[0].Name} [{Named(one)}], {blues[1].Name} [{Named(two)}]";
            }
            clashing = clash;
            // The teammate going to the goal the player stands at.
            if (JobOf(mate).Goal is GoalStack g && g != null && (Flat(FieldLayout.PositionOf(g)) - MiddleOf(player)).magnitude < 6.5f)
            {
                atPlayersGoalSteps++;
                if (atPlayersGoal == "") atPlayersGoal = $"{Time.time - startedAt:F1} s: {g.name}";
            }
            foreach (Ai a in ais)
            {
                // Standing with nothing on while some task offers something.
                bool idle = a.Chooser.State == AiChooser.Phase.Choosing && !a.Chooser.Readying && !JobOf(a).Any && a.Chooser.Open.Any(o => o.Any);
                if (!idle) idleSince.Remove(a);
                else
                {
                    if (!idleSince.ContainsKey(a)) idleSince[a] = Time.time;
                    longestIdle[a] = Mathf.Max(longestIdle[a], Time.time - idleSince[a]);
                }
                bool emptying = a.Goal.State == AiGoalTask.TaskState.Emptying;
                if (emptying && wasEmptying.Add(a))
                {
                    spat[a]++;
                    if (spatWorth == "") spatWorth = WorthPuttingOn(a);
                }
                if (!emptying) wasEmptying.Remove(a);
                // What a task offers is the best of the ways it lists, each with a job.
                pricesRead.TryGetValue(a, out int had);
                if (a.Chooser.Prices == had) continue;
                pricesRead[a] = a.Chooser.Prices;
                if (a.Chooser.Offers[0].What?.Contains("may be there first") == true) lessPieces[a]++;
                if (a.Chooser.Offers[1].What?.Contains("may be there first") == true) lessToggles[a]++;
                for (int t = 0; t < a.Tasks.Length; t++)
                {
                    AiChooser.Offer o = a.Chooser.Offers[t];
                    float top = a.Tasks[t].Ways.Select(w => w.Rate).DefaultIfEmpty(0f).Max();
                    if (listWrong == "" && (Mathf.Abs(top - (o.Any ? o.Rate : 0f)) > 1e-5f || a.Tasks[t].Ways.Any(w => !w.Any || !w.Job.Any)))
                        listWrong = $"{Time.time - startedAt:F1} s: {a.Name}, {AiChooser.TaskNames[t]} offers {o}, the best of its {a.Tasks[t].Ways.Count} ways {top:F3}";
                }
            }
        }
        EachStep(() =>
        {
            CountPrices();
            SeeJobs();
            for (int z = 0; z < zones.Count; z++) AiLoadZones.RobotsIn(zones[z], inZone[z]);
            foreach (Ai a in ais)
            {
                // The red teammate never takes a load from the loader the player stands at.
                if (a.Load != null && a.Load.Loader == playerLoader && playersLoader == "" &&
                    (a.Load.State == AiLoadTask.TaskState.Parking || a.Load.State == AiLoadTask.TaskState.Loading))
                    playersLoader = $"{Time.time - startedAt:F1} s: {a.Name} {a.Load.State} at {playerLoader.name}, the player in its Load Zone";
                // Nobody picks up a piece from the other alliance's Load Zone, nor from one of its own another of its robots is in.
                Rigidbody target = a.Picker != null && a.Picker.State == AiPickup.PickupState.Closing ? a.Picker.Target : null;
                if (target != null && seenClosing.Add(target) && tookFromZone == "")
                {
                    RobotAlliance self = a.Robot.GetComponent<RobotAlliance>();
                    var oursIn = new List<RobotAlliance>();
                    AiLoadZones.OursIn(zones, self, a.Alliance, oursIn);
                    if (!AiLoadZones.MayFetchAt(Flat(AiPickup.Where(target)), a.Alliance, zones, oursIn, out string why))
                        tookFromZone = $"{Time.time - startedAt:F1} s: {a.Name} ({a.Alliance}) picking up {target.name}: {why}";
                }
                // In the other alliance's Load Zone: only passing through (SG13b).
                RobotAlliance tag = a.Robot.GetComponent<RobotAlliance>();
                bool inTheirs = false;
                for (int z = 0; z < zones.Count && !inTheirs; z++) inTheirs = zones[z].Alliance != a.Alliance && inZone[z].Contains(tag);
                if (!inTheirs) inTheirZoneSince.Remove(a);
                else
                {
                    if (!inTheirZoneSince.ContainsKey(a)) inTheirZoneSince[a] = Time.time;
                    float stayed = Time.time - inTheirZoneSince[a];
                    if (stayed > longestInTheirZone) { longestInTheirZone = stayed; longestInTheirZoneWho = a.Name; }
                }
                // Never blocking a robot at its own alliance goal (SG9, Connor 12-24).
                GameObject opp = a.Block != null ? a.Block.Opponent : null;
                bool blocking = opp != null && (a.Block.State == AiBlockTask.TaskState.Going || a.Block.State == AiBlockTask.TaskState.Guarding ||
                                                a.Block.State == AiBlockTask.TaskState.Pushing);
                if (blocking) blockSteps++;
                Alliance oppAlliance = opp != null ? RobotAlliance.Of(opp.transform) : Alliance.None;
                Vector2 oppAt = opp != null ? MiddleOf(opp) : Vector2.zero;
                var near = blocking ? goalAreas.Where(g => g.alliance == oppAlliance && (oppAt - g.at).magnitude < a.Block.allianceGoalArea - MiddleSlack).ToList() : null;
                if (near == null || near.Count == 0) atTheirGoalSince.Remove(a);
                else
                {
                    if (!atTheirGoalSince.ContainsKey(a)) atTheirGoalSince[a] = Time.time;
                    if (Time.time - atTheirGoalSince[a] > AtTheirGoalFor && atTheirGoal == "")
                        atTheirGoal = $"{Time.time - startedAt:F1} s: {a.Name} {a.Block.State} {opp.name}, {(oppAt - near[0].at).magnitude:F1} from {near[0].name}";
                }
            }
            foreach (Ai a in ais)
            {
                if (a.Chooser.Doing >= 0) a.Chose = true;
                Vector2 now = Flat(a.Robot.transform.position);
                a.Travelled += (now - a.Was).magnitude;
                a.Was = now;
                GameObject target = a.Block != null ? a.Block.Opponent : null;
                if (target != null && ownBlocked == "" && RobotAlliance.Of(target.transform) == a.Alliance)
                    ownBlocked = $"{Time.time:F1} s: {a.Name} ({a.Alliance}) blocking {target.name} ({RobotAlliance.Of(target.transform)})";
            }
            if (Time.time >= nextLook)
            {
                nextLook = Time.time + 0.25f;
                foreach (Ai a in ais)
                {
                    Rigidbody pin = a.Robot.GetComponent<MatchPreload>()?.Pin;
                    if (pin != null && !preloadCounted.ContainsKey(a) && goals.Any(g => g.IsSeated(pin))) preloadCounted[a] = Time.time;
                }
            }
            foreach (Body b in bodies)
            {
                float tilt = Vector3.Angle(b.Root.rotation * b.LocalUp, Vector3.up);
                worstTilt = Mathf.Max(worstTilt, tilt);
                if (tilt > TippedPast && tipped == "") tipped = $"{Time.time:F1} s: {b.Name} {tilt:F0} degrees off upright";
                Vector3 p = b.Root.position;
                if (walls && offField == "" && (p.x < minX - OffFieldBy || p.x > maxX + OffFieldBy || p.z < minZ - OffFieldBy || p.z > maxZ + OffFieldBy))
                    offField = $"{Time.time:F1} s: {b.Name} at {p.x:F1}, {p.z:F1}";
            }
        });
        float started = startedAt = Time.time;
        while (Time.time - started < PlaySeconds)
        {
            foreach (Ai a in ais)
            {
                for (; a.Noted < a.Chooser.Log.Count; a.Noted++) Note($"{a.Name}: {a.Chooser.Log[a.Noted]}");
                // The goal task's say on scoring, missing and changing its mind (its log is kept short, so by text).
                foreach (string line in a.Goal.Log)
                    if ((line.Contains("scored ") || line.Contains("on the way there") || line.Contains("Missed") || line.Contains("OffTarget") ||
                         line.Contains("putting down") || line.Contains("it will land") || line.Contains("another robot of ours")) &&
                        a.GoalNoted.Add(line))
                        Note($"{a.Name}, goal task: {line}");
            }
            yield return null;
        }
        StopEachStep();

        Claim(ais.All(a => a.Chose && a.Travelled >= DroveAtLeast),
            $"each AI robot chose a task and drove at least {DroveAtLeast} units in {PlaySeconds} s: " +
            string.Join("; ", ais.Select(a => $"{a.Name} {(a.Chose ? "chose" : "never chose")}, {a.Travelled:F1} units")));
        // --- Three AI robots thinking at once (slice 4c) ---
        Claim(mostPrices == 1, $"never two askings of a task in one drawn frame between the AI robots (the most was {mostPrices}, at {crowded})");
        float longestWait = ais.Max(a => a.Chooser.LongestWait);
        Claim(ais.All(a => a.Chooser.Prices >= AskedAtLeast) && longestWait <= WaitedAtMost,
            $"each AI robot went on asking its tasks, at least {AskedAtLeast} times, and waited no more than {WaitedAtMost} s for its turn: " +
            string.Join("; ", ais.Select(a => $"{a.Name} {a.Chooser.Prices} times, {a.Chooser.LongestWait:F2} s")));
        AiNavGrid[] grids = ais.Select(a => a.Robot.GetComponent<AiDriver>().PricedGrid()).ToArray();
        Claim(grids.All(g => g != null && g.SharesFieldWith(grids[0])) && grids.Distinct().Count() == 3 && AiNavGrid.FieldsBuilt == 1,
            $"the three plan on grids of their own that share one set of fixed obstacles, found once (found {AiNavGrid.FieldsBuilt} times)");
        // --- Sharing the jobs out (slice 5) ---
        Claim(listWrong == "", $"what each task offers is the best of the ways it lists, each with its job ({(listWrong == "" ? "always" : listWrong)})");
        if (level >= 1f) Claim(clashSteps == 0,
            $"blue's two were never on the same job: a goal, a piece, a Toggle, a loader or an opponent ({(clashSteps == 0 ? "watched every step" : $"{clashes} times, first {firstClash}")})");
        Claim(spatWorth == "", $"no AI robot put down a piece worth something on some goal ({(spatWorth == "" ? $"{spat.Values.Sum()} put down in all" : spatWorth)})");
        Claim(longestIdle.Values.Max() <= IdleAtMost, $"no AI robot stood idle for more than {IdleAtMost} s with a job free for it: " +
            string.Join(", ", ais.Select(a => $"{a.Name} {longestIdle[a]:F1} s")));
        Note($"MEASURED talk at {level}: " + string.Join(", ", blues.Select(a => $"{a.Name} missed {a.Chooser.Talk.Misses} of its teammate's {a.Chooser.Talk.NewJobs} jobs")));
        Note($"MEASURED jobs: blue's two on the same job {clashes} times, {clashSteps * Time.fixedDeltaTime:F1} s in all (first {firstClash}); the teammate bound for " +
             $"the player's goal {atPlayersGoalSteps * Time.fixedDeltaTime:F1} s ({atPlayersGoal}); longest idle with something on offer " +
             string.Join(", ", ais.Select(a => $"{a.Name} {longestIdle[a]:F1} s")) + "; put down what it held " +
             string.Join(", ", ais.Select(a => $"{a.Name} {spat[a]}")));
        Note("MEASURED opponents: looks at which the best piece, and the best Toggle, counted for less: " +
             string.Join(", ", ais.Select(a => $"{a.Name} {lessPieces[a]} and {lessToggles[a]} of {a.Chooser.Prices}")));
        Claim(ownBlocked == "", $"no AI robot blocked a robot of its own alliance ({(ownBlocked == "" ? "none did" : ownBlocked)})");
        // Scoring the preload is a choice, not a must: v3 lands it yellow end up with its alliance half hidden in the goal
        // (SC3), and a yellow half is worth 10 only to the alliance whose colour that quadrant's Toggle shows (SC5), so at
        // the start it is worth 0 until that Toggle is its colour. What must hold: each AI robot prices the pin it holds
        // from its first choice, and never loses it: at the end it still holds it, or a goal counts it.
        string notPriced = string.Join("; ", ais.Where(a => !(a.Chooser.Log.FirstOrDefault(l => l.Contains("Offers:")) ?? "").Contains("it holds"))
                                                .Select(a => $"{a.Name}: {a.Chooser.Log.FirstOrDefault(l => l.Contains("Offers:")) ?? "no choice"}"));
        Claim(notPriced == "", $"each AI robot's first choice priced scoring the pin it holds{(notPriced == "" ? "" : ": " + notPriced)}");
        string lost = string.Join("; ", ais.Where(a => !preloadCounted.ContainsKey(a) && !HoldsAnywhere(a.Robot, a.Robot.GetComponent<MatchPreload>()?.Pin))
                                           .Select(a => $"{a.Name}: its {a.Robot.GetComponent<MatchPreload>()?.Pin?.name ?? "pin"} is neither held nor counted"));
        Claim(lost == "",
            "no AI robot lost its preload: " + string.Join("; ", ais.Select(a => preloadCounted.TryGetValue(a, out float t)
                ? $"{a.Name} scored it at {t - started:F1} s" : $"{a.Name} {(HoldsAnywhere(a.Robot, a.Robot.GetComponent<MatchPreload>()?.Pin) ? "still holds it" : "LOST it")}")));
        var playerHeld = new List<Rigidbody>();
        AiPickup.FloorIntake(player)?.HeldPieces(playerHeld);
        Claim(playerPin != null && playerHeld.Contains(playerPin),
            $"the player's robot, left alone, still holds its pin at the end (it holds: {string.Join(", ", playerHeld.Select(h => h.name))})");
        Claim(tipped == "" && offField == "",
            $"no robot tipped over or left the field (the most any tilted: {worstTilt:F0} degrees; {tipped}{(tipped != "" && offField != "" ? "; " : "")}{offField})");
        Claim(playersLoader == "",
            $"the red teammate never took a load from {(playerLoader != null ? playerLoader.name : "the loader")}, the player in its Load Zone " +
            $"({(playersLoader == "" ? "it did not" : playersLoader)}); its matchload choices: " +
            string.Join("; ", ais.Where(a => a.Alliance == Alliance.Red && a.Load != null).SelectMany(a => a.Load.Log.Where(l => l.Contains("chose") || l.Contains("Load Zone")))
                               .Take(6)));
        Claim(tookFromZone == "",
            $"no AI robot picked up a piece lying in the other alliance's Load Zone, nor in the one the player stands in " +
            $"({(tookFromZone == "" ? $"none did, of {seenClosing.Count} pickups" : tookFromZone)})");
        Claim(longestInTheirZone <= PassingThrough,
            $"no AI robot stayed in the other alliance's Load Zone: the longest {longestInTheirZone:F1} s ({(longestInTheirZoneWho == "" ? "none went in" : longestInTheirZoneWho)}; " +
            $"at most {PassingThrough}, passing through, SG13b)");
        Claim(atTheirGoal == "",
            $"no AI robot blocked a robot at its own alliance goal ({(atTheirGoal == "" ? "none did" : atTheirGoal)}; {blockSteps} steps of blocking in all)");
        foreach (object _ in Hold(1f)) yield return null;     // a lift still moving at the buzzer, and the plate rising after it
        Claim(Plates(robots, out string platesAfter), "the name plates still float over their robots at the end: " + platesAfter);
        foreach (Ai a in ais)
        {
            string park = a.Chooser.ParkStartedWith > 0f
                ? $"set off for the Midfield with {a.Chooser.ParkStartedWith:F1} s left, its drive reckoned {a.Chooser.ParkSecondsEstimate:F1} s"
                : "never set off for the Midfield";
            Note($"{a.Name} at the end: {park}; doing {a.Chooser.DoingName}");
        }
        string early = string.Join("; ", ais.Where(a => a.Chooser.ParkStartedWith > a.Chooser.ParkSecondsEstimate + a.Chooser.arriveWith + SetsOffSlack)
                                           .Select(a => $"{a.Name} with {a.Chooser.ParkStartedWith:F1} s left (due {a.Chooser.ParkSecondsEstimate + a.Chooser.arriveWith:F1})"));
        Claim(clock != null && early == "",
            $"on the match clock, no AI robot set off for the Midfield before its drive there plus arriveWith ({(early == "" ? "none did" : early)})");

        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        foreach (Ai a in ais)
        {
            IReadOnlyList<AiChooser.Switch> switches = a.Chooser.Switches;
            Note($"{a.Name}: {a.Goal?.Scores ?? 0} scored by the goal task, {a.Toggle?.Sets.Count ?? 0} Toggles set; tasks: " +
                 string.Join(", ", switches.Select(s => $"{s.Time - started:F0} s {(s.To >= 0 ? AiChooser.TaskNames[s.To] : "none")}")) +
                 $"; asking {a.Chooser.Prices} prices, {a.Chooser.TotalPriceMs / Mathf.Max(a.Chooser.Prices, 1):F1} ms on average, " +
                 $"the longest step {a.Chooser.LongestStepMs:F1} ms");
        }
        if (board != null) Note($"score: red {board.Red}, blue {board.Blue}");
    }
}
