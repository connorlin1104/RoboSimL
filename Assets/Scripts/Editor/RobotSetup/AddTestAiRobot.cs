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
// The menu item also gives it somewhere to go: an "AI Drive Target" under the spawner, across the
// field and past the central goal. Press Play and the robot drives there; drag the target about in
// the Scene view and it follows. (Add, the call the validators use, makes none unless asked — their
// robot has to stand still.)
//
// It marks the scene dirty and does NOT save it. Whether a field scene ships with an AI robot in it
// is a decision, not a side effect of trying one out — save the scene to keep it, or run Remove
// Test AI Robot (or just don't save) to leave the scene as it was.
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
            AiRobotSpawner spawner = Add(SceneManager.GetActiveScene(), out bool added, out List<string> blockers, true);
            Selection.activeGameObject = spawner.gameObject;

            // Where the robot will STAND, which for a spot beside a wall is not the Spawn Position
            // typed on the spawner: the field's rules pull a footprint in clear of the walls.
            var so = new SerializedObject(spawner);
            Vector3 euler = so.FindProperty("spawnEuler").vector3Value;
            Bounds stands = PlacedFootprint(so.FindProperty("prefab").objectReferenceValue as GameObject,
                so.FindProperty("spawnPosition").vector3Value, euler, FindPlayerSpawner(spawner.gameObject.scene));
            string where = $"standing at X {stands.center.x:F2}, Z {stands.center.z:F2}, heading {euler.y:F0} degrees";
            string what = added
                ? $"Add Test AI Robot: added '{SpawnerName}' {where}. Press Play and it drives to '{DriveTargetName}' " +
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
    // `withDriveTarget` also gives the spawner somewhere to send its robot, if it has nowhere yet.
    // Off by default: a robot the validators put on the field has to stay where it is put.
    public static AiRobotSpawner Add(Scene scene, out bool added, out List<string> blockers, bool withDriveTarget = false)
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
        blockers = Blockers(placed.FindProperty("prefab").objectReferenceValue as GameObject,
            placed.FindProperty("spawnPosition").vector3Value,
            placed.FindProperty("spawnEuler").vector3Value, playerSpawner);
        return spawner;
    }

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

        GameObject probe = Object.Instantiate(prefab, position, RobotSpawner.SpawnRotation(euler, prefab));
        probe.hideFlags = HideFlags.HideAndDontSave;
        try
        {
            Physics.SyncTransforms();
            if (!RobotSpawner.TryGetWorldFootprint(probe, out Bounds footprint)) return new Bounds();
            footprint.center += fieldRules.PlacementMove(footprint, position);
            return footprint;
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
        Bounds footprint = PlacedFootprint(prefab, position, euler, fieldRules);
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
