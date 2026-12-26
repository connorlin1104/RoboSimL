using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// Drops a test AI robot into the OPEN field scene, and takes it out again.
//
// Slice 1 of Docs/Autonomous-Opponents.md needs a second 654V_v3 on the field that only code can
// drive. This adds the AiRobotSpawner that makes one at Play, opposite the player's own spawn: the
// player's spot turned half a turn about the middle of the field, facing the other way.
//
// The menu item also gives it something to do: a cup to pick up (the one standing on the floor
// nearest the middle of the field), a goal to score it on (the one nearest that cup), and
// somewhere to go afterwards — an "AI Drive Target" under the spawner, across the field and past
// the central goal. Press Play and the robot fetches the cup, puts it on the goal and drives to the
// target; drag the target about in the Scene view and it follows. (AddFresh, the call the
// validators use, gives it none of those — their robot has to stand still — and takes out first any
// test robot the scene was SAVED with, so a scene saved after watching one does not turn them red.)
//
// It marks the scene dirty and does NOT save it. Whether a field scene ships with an AI robot in it
// is a decision, not a side effect of trying one out — save the scene to keep it, or run Remove
// Test AI Robot (or just don't save) to leave the scene as it was.
//
// Add Test AI Robot (On Its Own) gives it none of those, and lets it play for points instead: it
// chooses what to fetch and where to score it for itself (AiGoalTask, slice 3c). Add Test AI Robot
// (Toggles) lets it set the Toggles to its colour instead (AiToggleTask, slice 3d). Add Test AI Robot
// (Match Loads) makes it red and lets it take match loads from its loader to the goals (AiLoadTask,
// slice 3e). Add Test AI Robots (2v2) adds three at once, each playing a whole match: a red teammate
// beside the player and two blue robots across the field (AddTwoVsTwo).
//
// Usage: open SampleScene or LiteScene, then Tools > RoboSim > AI > Add Test AI Robot, and Play.
public static class AddTestAiRobot
{
    public const string SpawnerName = "AI Robot Spawner";
    public const string DriveTargetName = "AI Drive Target";

    // The robot the AI drives. See AiRobotSpawner's prefab tooltip for why it is this one.
    public const string AiPrefabPath = RoboSimPaths.RobotsFolder + "/654V_v3.prefab";

    // How far above the robot's lowest point the "is this spot clear" box starts. A robot is dropped
    // from just above the floor, and the field's tape and tile seams live in that sliver; the things
    // that actually matter — pieces, goals, walls — are all far taller than this.
    private const float FloorSkim = 0.1f;

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot", false, 40)]
    private static void AddInteractive()
    {
        try
        {
            AiRobotSpawner spawner = Add(SceneManager.GetActiveScene(), out bool added, out List<string> blockers, true, true, true);
            Selection.activeGameObject = spawner.gameObject;

            // Where the robot will STAND, which for a spot beside a wall is not the Spawn Position
            // typed on the spawner: the field's rules pull a footprint in clear of the walls.
            var so = new SerializedObject(spawner);
            Vector3 euler = so.FindProperty("spawnEuler").vector3Value;
            Bounds stands = PlacedFootprint(so.FindProperty("prefab").objectReferenceValue as GameObject,
                so.FindProperty("spawnPosition").vector3Value, euler, FindPlayerSpawner(spawner.gameObject.scene));
            string where = $"standing at X {stands.center.x:F2}, Z {stands.center.z:F2}, heading {euler.y:F0} degrees";
            var fetches = so.FindProperty("pickUp").objectReferenceValue as Rigidbody;
            var goal = so.FindProperty("scoreOn").objectReferenceValue as GoalStack;
            string first = fetches == null ? "drives to"
                : goal != null ? $"picks up '{fetches.name}', scores it on '{goal.name}', then drives to"
                : $"picks up '{fetches.name}', then carries it to";
            string what = added
                ? $"Add Test AI Robot: added '{SpawnerName}' {where}. Press Play and it {first} '{DriveTargetName}' " +
                  "(a child of the spawner): drag that about in the Scene view and the robot follows. The scene is " +
                  "NOT saved — save it to keep the AI robot, or run Remove Test AI Robot to take it out."
                : $"Add Test AI Robot: this scene already has '{SpawnerName}' {where}; left as it is.";

            if (blockers.Count == 0) Debug.Log(what, spawner);
            else
                Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR — the robot would spawn inside: " +
                                 string.Join(", ", blockers) + ". Move Spawn Position on the spawner.", spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (On Its Own)", false, 40)]
    private static void AddOnItsOwnInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "playOnItsOwn");
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (On Its Own): {(added ? "added" : "found")} '{SpawnerName}', playing for " +
                          $"{(Alliance)so.FindProperty("alliance").enumValueIndex} on its own. Press Play: it chooses what to fetch and " +
                          "where to score it. Keep this spawner selected while playing (or select the AI robot) to see its choices (AiGoalTask, Log). The scene is NOT saved — " +
                          "do not save it, or run Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (On Its Own)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (Toggles)", false, 40)]
    private static void AddTogglesInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "setToggles");
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (Toggles): {(added ? "added" : "found")} '{SpawnerName}', setting the Toggles for " +
                          $"{(Alliance)so.FindProperty("alliance").enumValueIndex}. Press Play: it strikes each Toggle worth a trip " +
                          "until it shows its colour. Keep this spawner selected while playing (or select the AI robot) to see why (AiToggleTask, Log). The scene is NOT saved — " +
                          "do not save it, or run Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (Toggles)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (Match Loads)", false, 40)]
    private static void AddLoadsInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "loadMatchLoads");
            so.FindProperty("alliance").enumValueIndex = (int)Alliance.Red;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (Match Loads): {(added ? "added" : "found")} '{SpawnerName}', red, taking match loads. " +
                          "Press Play: it parks under the red loader, takes the load it chose and scores it, again and again. " +
                          "Keep this spawner selected while playing (or select the AI robot) to see why (AiLoadTask, Log). The scene is NOT saved — do not save it, or run " +
                          "Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (Match Loads)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (Blocks)", false, 40)]
    private static void AddBlocksInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "blockOpponents");
            so.FindProperty("alliance").enumValueIndex = (int)Alliance.Blue;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (Blocks): {(added ? "added" : "found")} '{SpawnerName}', blue, following you. " +
                          "Press Play: it follows your robot everywhere, carrying or not, nose to you between you and the goal " +
                          "you are heading for, and pushes you away from it all the time. It backs a tile off when you are " +
                          "pinned against something fixed (GG17), and follows a tile off in your Load Zone (SG13) or at your own " +
                          "alliance goal (SG9). Keep this spawner selected while playing to see what it is doing and why. The " +
                          "scene is NOT saved — do not save it, or run Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (Blocks)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (Whole Match)", false, 40)]
    private static void AddWholeMatchInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "playWholeMatch");
            so.FindProperty("alliance").enumValueIndex = (int)Alliance.Blue;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (Whole Match): {(added ? "added" : "found")} '{SpawnerName}', blue, playing a whole " +
                          "match. Press Play: it chooses between scoring, setting Toggles, taking match loads and blocking you, " +
                          "and with Match Timer on (Settings) parks in the Midfield at the end. Keep this spawner selected while playing (or select the AI robot) to see why " +
                          "(AiChooser, Log). The scene is NOT saved — do not save it, or run Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (Whole Match)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robot (Pins You)", false, 40)]
    private static void AddPinsInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            AiRobotSpawner spawner = Add(scene, out bool added, out List<string> blockers);
            var so = new SerializedObject(spawner);
            OnlyMode(so, "pinOpponent");
            so.FindProperty("alliance").enumValueIndex = (int)Alliance.Blue;
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
            Selection.activeGameObject = spawner.gameObject;
            string what = $"Add Test AI Robot (Pins You): {(added ? "added" : "found")} '{SpawnerName}', blue, pinning. Press Play: " +
                          $"it pushes your robot to the nearest wall, holds it there {so.FindProperty("pinSeconds").floatValue:F1} s (Pin Seconds " +
                          "on the spawner), backs a tile off, waits 5 s and comes again. Keep this spawner selected while playing (or select the AI robot) to see why (AiBlockTask, " +
                          "Log). The scene is NOT saved — do not save it, or run Remove Test AI Robot after.";
            if (blockers.Count == 0) Debug.Log(what, spawner);
            else Debug.LogWarning(what + " BUT THAT SPOT IS NOT CLEAR: " + string.Join(", ", blockers), spawner);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robot (Pins You)", e.Message, "OK");
        }
    }

    [MenuItem("Tools/RoboSim/AI/Add Test AI Robots (2v2)", false, 40)]
    private static void AddTwoVsTwoInteractive()
    {
        try
        {
            Scene scene = SceneManager.GetActiveScene();
            List<AiRobotSpawner> spawners = AddTwoVsTwo(scene, out List<string> problems);
            Selection.activeGameObject = spawners[0].gameObject;
            string where = string.Join("; ", spawners.Select(s =>
            {
                var so = new SerializedObject(s);
                Vector3 at = so.FindProperty("spawnPosition").vector3Value;
                return $"'{s.name}' at X {at.x:F1}, Z {at.z:F1}";
            }));
            string what = "Add Test AI Robots (2v2): a red AI teammate on your right and two blue AI opponents across the field, " +
                          $"all three playing a whole match (AiChooser): {where}. Press Play. Select one of them in the Hierarchy " +
                          "while playing to see what it is doing and why. With Match Timer on (Settings) they park in the Midfield " +
                          "at the end. The scene is NOT saved — do not save it, or run Remove Test AI Robot after.";
            if (problems.Count == 0) Debug.Log(what, spawners[0]);
            else Debug.LogWarning(what + " BUT NO CLEAR SPOT FOR: " + string.Join("; ", problems), spawners[0]);
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog("Add Test AI Robots (2v2)", e.Message, "OK");
        }
    }

    public const string TeammateName = "AI Robot Spawner (Red Teammate)";
    public const string BlueOneName = "AI Robot Spawner (Blue 1)";
    public const string BlueTwoName = "AI Robot Spawner (Blue 2)";

    // How far apart, in units, two robots' placed footprints must be for the 2v2 start (their boxes, edge to edge).
    internal const float RobotGap = 1f;
    // How far along red's wall from the player the teammate starts, in units (the field is 36.6 across).
    private const float TeammateAlong = 10f;
    // An alliance's two robots start at least this far apart, middle to middle, in units: a clear spot nearer
    // its partner is passed over (the main field's first clear spot was 5 from the player, 12-13).
    internal const float PartnerApart = 8f;
    // The search for a clear spot: a grid this fine, out to this far from the spot asked for.
    private const float SearchStep = 0.5f;
    internal const float SearchReach = 12f;   // the main field's red wall is crowded near the West goal (12-13)

    // A 2v2 with the player (Connor 12-13): a red AI teammate and two blue AI opponents, all three playing whole
    // matches (Play Whole Match). Whatever AI robots the scene had are taken out first. Where they start:
    //   - the teammate on the player's side: TeammateAlong further along the wall the player starts by, to the
    //     driver's RIGHT as seen standing behind that wall looking in (Connor 12-26: "to my right of my starting
    //     position is supposed to be a red robot"), facing the way the player does;
    //   - the two blue robots in those two spots turned half a turn about the middle of the field, facing the
    //     other way, so blue's second robot is on its own driver's right too. On both fields red's loaders stand by
    //     the wall the player starts at.
    // A spot something solid stands on, with any part in a Load Zone, or too near a robot already placed, moves to
    // the nearest clear one (ClearSpot). On both fields red's South Load Zone takes the wall on the player's right
    // from 9.7 along, closer than PartnerApart allows, so the teammate stands a little in from the wall. The player's
    // robot is measured as a v3: its own model is only chosen at Play. `problems` names any robot left with no clear
    // spot. Not saved. Returns the teammate, then the blue two.
    public static List<AiRobotSpawner> AddTwoVsTwo(Scene scene, out List<string> problems)
    {
        RobotSpawner playerSpawner = FindPlayerSpawner(scene);
        if (playerSpawner == null)
            throw new InvalidOperationException(
                $"'{scene.name}' has no RobotSpawner, so it is not a field scene. Open SampleScene or LiteScene first.");
        if (!TryGetFieldCentre(scene, out Vector3 centre))
            throw new InvalidOperationException($"'{scene.name}' has no Perimeter/WallColliders, so there is no middle of the field.");
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AiPrefabPath);
        if (prefab == null) throw new InvalidOperationException($"The AI's robot is missing: no prefab at {AiPrefabPath}.");
        Remove(scene);

        var player = new SerializedObject(playerSpawner);
        Vector3 p = player.FindProperty("spawnPosition").vector3Value;
        Vector3 facing = player.FindProperty("spawnEuler").vector3Value;
        Vector3 away = facing + new Vector3(0f, 180f, 0f);
        Vector3 off = p - centre;
        bool byAnXWall = Mathf.Abs(off.x) >= Mathf.Abs(off.z);
        // Looking in from the player's wall, and the driver's right along it (+Z on red's +X wall).
        Vector3 inward = byAnXWall ? new Vector3(-Mathf.Sign(off.x), 0f, 0f) : new Vector3(0f, 0f, -Mathf.Sign(off.z));
        Vector3 right = Vector3.Cross(Vector3.up, inward);
        Vector3 mate = p + right * TeammateAlong;
        Physics.SyncTransforms();   // the tapes' bounds are only as fresh as the last sync in edit mode
        List<Rect> zones = LoadZones();
        Vector3 Turned(Vector3 v) => new Vector3(2f * centre.x - v.x, v.y, 2f * centre.z - v.z);
        var placedAt = new List<Vector3>();
        // Each with the alliance partner placed before it, if any, to keep PartnerApart from. Blue's second is asked
        // for where the teammate ended up, turned: two searches from mirrored spots can break ties differently.
        var plan = new (string name, Alliance alliance, Func<Vector3> at, Vector3 euler, int partner)[]
        {
            (TeammateName, Alliance.Red, () => mate, facing, -1),
            (BlueOneName, Alliance.Blue, () => Turned(p), away, -2),
            (BlueTwoName, Alliance.Blue, () => Turned(placedAt[0]), away, 1),
        };

        var taken = new List<Bounds> { PlacedFootprint(prefab, p, facing, playerSpawner) };
        var spawners = new List<AiRobotSpawner>();
        problems = new List<string>();
        foreach (var robot in plan)
        {
            // -1: the player; -2: nobody; else the AI robot placed that many before.
            Vector3? partner = robot.partner == -1 ? p : robot.partner >= 0 ? placedAt[robot.partner] : (Vector3?)null;
            Vector3 at = ClearSpot(prefab, robot.at(), robot.euler, playerSpawner, taken, out Bounds stands, out string problem,
                partner, PartnerApart, zones);
            placedAt.Add(at);
            if (problem != null) problems.Add($"{robot.name}: {problem}");
            taken.Add(stands);

            var host = new GameObject(robot.name);
            if (host.scene != scene) SceneManager.MoveGameObjectToScene(host, scene);
            Undo.RegisterCreatedObjectUndo(host, "Add Test AI Robots (2v2)");
            AiRobotSpawner spawner = host.AddComponent<AiRobotSpawner>();
            var so = new SerializedObject(spawner);
            so.FindProperty("prefab").objectReferenceValue = prefab;
            so.FindProperty("spawnPosition").vector3Value = at;
            so.FindProperty("spawnEuler").vector3Value = robot.euler;
            so.FindProperty("alliance").enumValueIndex = (int)robot.alliance;
            OnlyMode(so, "playWholeMatch");
            so.ApplyModifiedPropertiesWithoutUndo();
            spawners.Add(spawner);
        }
        EditorSceneManager.MarkSceneDirty(scene);
        return spawners;
    }

    // The clear spot nearest `at` for a robot heading `euler`: nothing solid inside where it would stand (Blockers'
    // test), at least RobotGap from every footprint in `taken`, at least `atLeast` from `keepFrom` (middle to
    // middle) when there is one, and no part in any of `keepOut` (world x, z) when given. A SearchStep grid out to
    // SearchReach, nearest first. `stands` is where it would stand there. `at` itself when nothing is clear,
    // `problem` saying why.
    internal static Vector3 ClearSpot(GameObject prefab, Vector3 at, Vector3 euler, RobotSpawner fieldRules, List<Bounds> taken,
        out Bounds stands, out string problem, Vector3? keepFrom = null, float atLeast = 0f, IReadOnlyList<Rect> keepOut = null)
    {
        // Where it stands told `at`, before the field's rules move it: a robot told another spot is this box
        // moved by the difference, which the rules then move again.
        Bounds raw = UnplacedFootprint(prefab, at, euler);
        Bounds placed = raw;
        placed.center += fieldRules.PlacementMove(raw, at);
        problem = null;

        int steps = Mathf.RoundToInt(SearchReach / SearchStep);
        var tries = new List<Vector3>();
        for (int i = -steps; i <= steps; i++)
            for (int j = -steps; j <= steps; j++)
                tries.Add(new Vector3(i * SearchStep, 0f, j * SearchStep));
        foreach (Vector3 shift in tries.OrderBy(s => s.sqrMagnitude).ThenBy(s => s.x).ThenBy(s => s.z))
        {
            Vector3 spot = at + shift;
            if (keepFrom.HasValue && new Vector2(spot.x - keepFrom.Value.x, spot.z - keepFrom.Value.z).magnitude < atLeast) continue;
            Bounds moved = raw;
            moved.center += shift;
            moved.center += fieldRules.PlacementMove(moved, spot);
            if (BlockersIn(moved).Count > 0 || taken.Any(t => Apart(t, moved) < RobotGap) || InAZone(moved, keepOut)) continue;
            stands = moved;
            return spot;
        }
        stands = placed;
        List<string> blockers = BlockersIn(placed);
        problem = blockers.Count > 0 ? "it would spawn inside " + string.Join(", ", blockers)
            : "it would spawn too near another robot or its partner, or in a Load Zone";
        return at;
    }

    // Every Load Zone on the open field (AiLoadZones), world x across and z up.
    private static List<Rect> LoadZones()
    {
        var areas = new List<AiLoadZones.Area>();
        AiLoadZones.Read(areas);
        return areas.Select(a => a.Zone).ToList();
    }

    // Whether any part of a footprint (as PlacedFootprint gives) is in any of `zones` (world x, z; null: none).
    private static bool InAZone(Bounds footprint, IReadOnlyList<Rect> zones)
    {
        if (zones == null || footprint.size == Vector3.zero) return false;
        var flat = Rect.MinMaxRect(footprint.min.x, footprint.min.z, footprint.max.x, footprint.max.z);
        return zones.Any(z => z.Overlaps(flat));
    }

    // Edge to edge, in the floor plane: 0 when the boxes touch or overlap.
    internal static float Apart(Bounds a, Bounds b)
    {
        float dx = Mathf.Max(0f, Mathf.Abs(a.center.x - b.center.x) - a.extents.x - b.extents.x);
        float dz = Mathf.Max(0f, Mathf.Abs(a.center.z - b.center.z) - a.extents.z - b.extents.z);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // The spawner's ways of playing, one at a time: `mode` on, every other off (null: all off).
    internal static readonly string[] Modes = { "playWholeMatch", "playOnItsOwn", "setToggles", "loadMatchLoads", "blockOpponents", "pinOpponent" };

    internal static void OnlyMode(SerializedObject spawner, string mode)
    {
        foreach (string m in Modes) spawner.FindProperty(m).boolValue = m == mode;
    }

    [MenuItem("Tools/RoboSim/AI/Remove Test AI Robot", false, 41)]
    private static void RemoveInteractive()
    {
        int removed = Remove(SceneManager.GetActiveScene());
        Debug.Log(removed > 0
            ? $"Remove Test AI Robot: removed {removed} '{SpawnerName}' from the open scene (not saved)."
            : "Remove Test AI Robot: the open scene has no AI robot spawner — nothing to do.");
    }

    // Adds the spawner to `scene`, or finds the one already there. `added` says which.
    //
    // An existing spawner's pose is left ALONE: the default below is only a first guess at a clear
    // spot, and re-running the tool must not undo wherever it was moved to since.
    //
    // `blockers` names everything solid a robot spawned there would start inside — empty when the
    // spot is clear. Reported rather than refused, so the spawner can still be added and then moved.
    //
    // `withDriveTarget` also gives the spawner somewhere to send its robot, if it has nowhere yet,
    // `withPickUp` a cup for it to fetch first, if it has nothing to fetch yet, and `withGoal` a
    // goal to score what it fetches on, if it has none yet. All off by default: a robot the
    // validators put on the field has to stay where it is put.
    public static AiRobotSpawner Add(Scene scene, out bool added, out List<string> blockers,
        bool withDriveTarget = false, bool withPickUp = false, bool withGoal = false)
    {
        RobotSpawner playerSpawner = FindPlayerSpawner(scene);
        if (playerSpawner == null)
            throw new InvalidOperationException(
                $"'{scene.name}' has no RobotSpawner, so it is not a field scene. Open SampleScene or " +
                "LiteScene first.");

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AiPrefabPath);
        if (prefab == null)
            throw new InvalidOperationException($"The AI's robot is missing: no prefab at {AiPrefabPath}.");

        var player = new SerializedObject(playerSpawner);

        AiRobotSpawner spawner = Find(scene);
        added = spawner == null;
        if (added)
        {
            if (!TryGetFieldCentre(scene, out Vector3 centre))
                throw new InvalidOperationException(
                    $"'{scene.name}' has no Perimeter/WallColliders, so there is no telling where the " +
                    "middle of the field is and nowhere sensible to put the AI robot.");

            Vector3 playerPosition = player.FindProperty("spawnPosition").vector3Value;
            Vector3 playerEuler = player.FindProperty("spawnEuler").vector3Value;

            var host = new GameObject(SpawnerName);
            // A new GameObject lands in the ACTIVE scene, which need not be the one asked for.
            if (host.scene != scene) SceneManager.MoveGameObjectToScene(host, scene);
            Undo.RegisterCreatedObjectUndo(host, "Add Test AI Robot");
            spawner = host.AddComponent<AiRobotSpawner>();

            var so = new SerializedObject(spawner);
            so.FindProperty("prefab").objectReferenceValue = prefab;
            so.FindProperty("spawnPosition").vector3Value = new Vector3(
                2f * centre.x - playerPosition.x, playerPosition.y, 2f * centre.z - playerPosition.z);
            so.FindProperty("spawnEuler").vector3Value = playerEuler + new Vector3(0f, 180f, 0f);
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.MarkSceneDirty(scene);
        }

        // Asked of whatever robot the spawner holds, which on an existing one need not be the default.
        var placed = new SerializedObject(spawner);
        if (withDriveTarget && placed.FindProperty("driveTarget").objectReferenceValue == null &&
            TryGetFieldCentre(scene, out Vector3 middle))
        {
            // Straight across the field from the robot and half as far past the middle as it starts
            // short of it. The straight line there passes too close to the central goal to drive, so
            // the route the robot takes has to bend round it.
            Vector3 from = placed.FindProperty("spawnPosition").vector3Value;
            var target = new GameObject(DriveTargetName);
            target.transform.SetParent(spawner.transform, false);
            target.transform.position = new Vector3(middle.x + (middle.x - from.x) * 0.5f, from.y, from.z);
            Undo.RegisterCreatedObjectUndo(target, "Add Test AI Robot");
            placed.FindProperty("driveTarget").objectReferenceValue = target.transform;
            placed.ApplyModifiedPropertiesWithoutUndo();
            EditorSceneManager.MarkSceneDirty(scene);
        }
        if (withPickUp && placed.FindProperty("pickUp").objectReferenceValue == null &&
            TryGetFieldCentre(scene, out Vector3 fieldMiddle))
        {
            Rigidbody cup = CupToFetch(scene, fieldMiddle);
            if (cup != null)
            {
                placed.FindProperty("pickUp").objectReferenceValue = cup;
                placed.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
            }
        }
        if (withGoal && placed.FindProperty("scoreOn").objectReferenceValue == null)
        {
            // By where the piece it fetches stands — or, with nothing to fetch, where the robot does.
            var fetches = placed.FindProperty("pickUp").objectReferenceValue as Rigidbody;
            Physics.SyncTransforms();
            // A cup with a pin standing in it comes in WITH the pin, and the pin lands first (IntakePull, 12-13),
            // so the goal is one that takes the pin.
            Rigidbody landsFirst = fetches != null ? StandingIn(scene, fetches) ?? fetches : null;
            GoalStack goal = GoalToScoreOn(scene,
                fetches != null ? fetches.worldCenterOfMass : placed.FindProperty("spawnPosition").vector3Value, landsFirst);
            if (goal != null)
            {
                placed.FindProperty("scoreOn").objectReferenceValue = goal;
                placed.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
            }
        }
        blockers = Blockers(placed.FindProperty("prefab").objectReferenceValue as GameObject,
            placed.FindProperty("spawnPosition").vector3Value,
            placed.FindProperty("spawnEuler").vector3Value, playerSpawner);
        return spawner;
    }

    // The loose piece standing in its place on `piece` (a pin in a cup), or null.
    private static Rigidbody StandingIn(Scene scene, Rigidbody piece) =>
        scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<Rigidbody>())
            .FirstOrDefault(o => o != piece && !o.isKinematic && GamePiece.IsPiece(o.gameObject) && GoalStack.InPlaceOn(o, piece));

    // The goal for the test robot to score on: the one nearest `from` on the floor that has a place
    // for `piece` (a cup needs a pin on top to go over; an empty goal takes only a pin). Null if the
    // scene has no such goal. No piece = any goal.
    public static GoalStack GoalToScoreOn(Scene scene, Vector3 from, Rigidbody piece = null)
    {
        return scene.GetRootGameObjects()
            .SelectMany(go => go.GetComponentsInChildren<GoalStack>())
            .Where(goal => goal.stackAnchor != null && (piece == null || goal.TryGetSeat(piece, out _)))
            .OrderBy(goal => new Vector2(goal.stackAnchor.position.x - from.x, goal.stackAnchor.position.z - from.z).sqrMagnitude)
            .FirstOrDefault();
    }

    // A test AI robot for a validator: the tool's own default, standing still, with nowhere to go,
    // nothing to fetch and no goal to score on. Whatever AI robot the scene already holds is taken out first — one saved into
    // it after watching the robot by hand would otherwise be the one found, errands and all, and
    // every validator whose robot has to stay where it is put would be checking a robot that leaves.
    // Not saved, like everything else here.
    public static AiRobotSpawner AddFresh(Scene scene, out List<string> blockers)
    {
        Remove(scene);
        return Add(scene, out _, out blockers);
    }

    // The cup for the test robot to fetch: of the loose cups standing on the floor, the one nearest
    // the middle of the field — the likeliest to have clear floor all round it. Not one perched on
    // a goal or on another piece, which no intake at the floor can reach. Null if there is none.
    public static Rigidbody CupToFetch(Scene scene, Vector3 middle)
    {
        Physics.SyncTransforms();
        var cups = new List<(Rigidbody body, Bounds bounds)>();
        foreach (Rigidbody body in scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<Rigidbody>()))
        {
            if (body.isKinematic || !body.name.StartsWith("Cup", StringComparison.Ordinal)) continue;
            Collider[] solid = body.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).ToArray();
            if (solid.Length == 0) continue;
            Bounds bounds = solid[0].bounds;
            foreach (Collider c in solid) bounds.Encapsulate(c.bounds);
            cups.Add((body, bounds));
        }
        if (cups.Count == 0) return null;

        // The floor is wherever the lowest cup stands. A cup on something else is its own height up.
        float floor = cups.Min(c => c.bounds.min.y);
        return cups.Where(c => c.bounds.min.y < floor + OnTheFloor)
            .OrderBy(c => new Vector2(c.bounds.center.x - middle.x, c.bounds.center.z - middle.z).sqrMagnitude)
            .First().body;
    }

    // How far above the lowest cup's foot a cup's own foot may be and still be standing on the floor.
    private const float OnTheFloor = 0.3f;

    // The field's own spawner — the one that puts the player's robot on it.
    public static RobotSpawner FindPlayerSpawner(Scene scene) =>
        scene.GetRootGameObjects()
            .Select(go => go.GetComponentInChildren<RobotSpawner>(true))
            .FirstOrDefault(s => s != null);

    // Removes every AI robot spawner from `scene`. Returns how many there were.
    public static int Remove(Scene scene)
    {
        AiRobotSpawner[] spawners = scene.GetRootGameObjects()
            .SelectMany(go => go.GetComponentsInChildren<AiRobotSpawner>(true))
            .ToArray();
        foreach (AiRobotSpawner spawner in spawners) Undo.DestroyObjectImmediate(spawner.gameObject);
        if (spawners.Length > 0) EditorSceneManager.MarkSceneDirty(scene);
        return spawners.Length;
    }

    public static AiRobotSpawner Find(Scene scene) =>
        scene.GetRootGameObjects()
            .Select(go => go.GetComponentInChildren<AiRobotSpawner>(true))
            .FirstOrDefault(s => s != null);

    // The middle of the field: the mean of the perimeter wall boxes, the same walls RobotSpawner
    // clamps a footprint inside. From the transforms rather than Collider.bounds, which in edit mode
    // is only as fresh as the last Physics.SyncTransforms.
    private static bool TryGetFieldCentre(Scene scene, out Vector3 centre)
    {
        centre = Vector3.zero;
        Transform wallHost = scene.GetRootGameObjects()
            .SelectMany(go => go.GetComponentsInChildren<Transform>(true))
            .FirstOrDefault(t => t.name == "WallColliders" && t.parent != null && t.parent.name == "Perimeter");
        if (wallHost == null) return false;

        BoxCollider[] walls = wallHost.GetComponentsInChildren<BoxCollider>();
        if (walls.Length == 0) return false;
        foreach (BoxCollider wall in walls) centre += wall.transform.TransformPoint(wall.center);
        centre /= walls.Length;
        return true;
    }

    // Where a robot told to spawn at `position` would stand, as the world bounds of its collision
    // footprint — BY THE FIELD'S OWN RULES. A throwaway copy of the robot gives the footprint, and the
    // field's spawner says how far that moves (RobotSpawner.PlacementMove: centred on the spot, dropped
    // to the floor, pulled in clear of the walls), which is the same call the real placement makes.
    // An empty Bounds if the robot has nothing to measure.
    public static Bounds PlacedFootprint(GameObject prefab, Vector3 position, Vector3 euler, RobotSpawner fieldRules)
    {
        if (prefab == null || fieldRules == null) return new Bounds();
        Bounds footprint = UnplacedFootprint(prefab, position, euler);
        if (footprint.size == Vector3.zero) return footprint;
        footprint.center += fieldRules.PlacementMove(footprint, position);
        return footprint;
    }

    // The robot's collision footprint as instantiated at `position`, before the field's rules move it. An
    // empty Bounds if it has nothing to measure.
    private static Bounds UnplacedFootprint(GameObject prefab, Vector3 position, Vector3 euler)
    {
        if (prefab == null) return new Bounds();
        GameObject probe = Object.Instantiate(prefab, position, RobotSpawner.SpawnRotation(euler, prefab));
        probe.hideFlags = HideFlags.HideAndDontSave;
        try
        {
            Physics.SyncTransforms();
            return RobotSpawner.TryGetWorldFootprint(probe, out Bounds footprint) ? footprint : new Bounds();
        }
        finally
        {
            Object.DestroyImmediate(probe);
            // Or the probe's own colliders are still in the physics scene for whoever queries it next.
            Physics.SyncTransforms();
        }
    }

    // Everything solid that a robot told to spawn at `position` would start inside.
    //
    // The box asked is the placed footprint's axis-aligned bounds, so it errs towards reporting a
    // near miss — the right way round for a robot that would otherwise be launched by whatever it
    // spawned inside.
    public static List<string> Blockers(GameObject prefab, Vector3 position, Vector3 euler, RobotSpawner fieldRules)
    {
        return BlockersIn(PlacedFootprint(prefab, position, euler, fieldRules));
    }

    // ...for a robot standing in `footprint` (a placed footprint, as PlacedFootprint gives).
    private static List<string> BlockersIn(Bounds footprint)
    {
        if (footprint.size == Vector3.zero) return new List<string>();
        footprint.min = new Vector3(footprint.min.x, footprint.min.y + FloorSkim, footprint.min.z);

        var names = new SortedSet<string>();
        foreach (Collider hit in Physics.OverlapBox(footprint.center, footprint.extents, Quaternion.identity,
                     ~0, QueryTriggerInteraction.Ignore))
        {
            Transform t = hit.transform;
            names.Add(t.parent != null ? $"{t.parent.name}/{t.name}" : t.name);
        }
        return names.ToList();
    }
}
