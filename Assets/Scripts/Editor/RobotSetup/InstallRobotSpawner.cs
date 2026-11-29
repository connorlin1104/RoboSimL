using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Scene = UnityEngine.SceneManagement.Scene;

// Puts a RobotSpawner in SampleScene (if it has none) and wires its asset references in BOTH field
// scenes, on every run. That second half is the point: wiring used to be applied only on the run
// that CREATED the spawner, so a reference added to the tool afterwards reached no existing scene
// and looked wired in code while being null in the scene. uploadConfig sat that way through the
// whole life of the download route. If everything is already in place, no scene is re-saved.
//
// (It once also migrated the 360 robot out of SampleScene into its prefab; that was done once,
// long ago, and the code is gone.)
//
// Usage: Tools > RoboSim > Robot > Advanced > Wire Robot Spawner.
public static class InstallRobotSpawner
{
    // The spawn pose for a scene that has no spawner yet.
    private static readonly Vector3 DefaultSpawnPosition = new Vector3(15.99f, 0.974f, 7.91f);

    [MenuItem("Tools/RoboSim/Robot/Advanced/Wire Robot Spawner", false, 7)]
    private static void BuildInteractive()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            Debug.Log("Wire Robot Spawner: cancelled at the save prompt; nothing changed.");
            return;
        }
        try
        {
            Build();
        }
        catch (System.Exception e)
        {
            EditorUtility.DisplayDialog("Wire Robot Spawner", e.Message, "OK");
            throw;
        }
    }

    // Batch entry point for -executeMethod (throws on failure -> nonzero exit).
    public static void RunBatch() => Build();

    private static void Build()
    {
        RobotModelCatalog catalog = AssetDatabase.LoadAssetAtPath<RobotModelCatalog>(RoboSimPaths.RobotModelCatalog);

        // The lite field carries a COPY of this spawner, made when it was pruned out of SampleScene,
        // so a reference fixed here is still missing there until Build Lite Field Scene is re-run —
        // and nothing prompts anyone to re-run it. Fix it in place instead. Building that scene is
        // still Build Lite Field Scene's job; this only re-wires one that already exists. Done
        // BEFORE the main scene is opened so that open doubles as putting the editor back.
        bool liteChanged = RewireLiteFieldSpawner(catalog);

        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        RobotSpawner spawner = FindSpawner(scene);
        bool changed;
        if (spawner == null)
        {
            EnsureSpawner(scene, null, catalog, DefaultSpawnPosition, Vector3.zero);
            changed = true;
        }
        else
        {
            changed = WireReferences(spawner, catalog);
        }

        if (changed)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new System.InvalidOperationException($"Failed to save {RoboSimPaths.MainScene}.");
        }

        Debug.Log(changed || liteChanged
            ? "Wire Robot Spawner: updated the field scenes' spawner" + (liteChanged ? " (including the lite field's)." : ".")
            : "Wire Robot Spawner: already set up — nothing to do.");
    }

    // Re-wires the lite field's spawner and saves that scene if anything changed. Returns whether it
    // wrote anything. A missing lite scene is not a failure — it is simply one that has not been
    // built. The caller opens SampleScene straight after, which is what puts the editor back.
    private static bool RewireLiteFieldSpawner(RobotModelCatalog catalog)
    {
        if (!File.Exists(RoboSimPaths.LiteScene)) return false;

        Scene lite = EditorSceneManager.OpenScene(RoboSimPaths.LiteScene, OpenSceneMode.Single);
        RobotSpawner spawner = FindSpawner(lite);
        if (spawner == null || !WireReferences(spawner, catalog)) return false;

        EditorSceneManager.MarkSceneDirty(lite);
        if (!EditorSceneManager.SaveScene(lite))
            throw new System.InvalidOperationException($"Failed to save {RoboSimPaths.LiteScene}.");
        return true;
    }

    // Searches children too: the spawner is a scene root in both field scenes today, but a nested
    // one would otherwise read as "no spawner here" and get a second one built alongside it.
    private static RobotSpawner FindSpawner(Scene scene)
    {
        return scene.GetRootGameObjects()
            .Select(go => go.GetComponentInChildren<RobotSpawner>(true))
            .FirstOrDefault(s => s != null);
    }

    // Create the spawner if missing (reuse the passed one if present), and wire the references +
    // pose. The pose is written HERE and not in WireReferences, because it is only ever known at
    // install time — a re-wire of an existing spawner must not overwrite the pose that scene was
    // authored with.
    private static void EnsureSpawner(Scene scene, RobotSpawner existing, RobotModelCatalog catalog,
        Vector3 spawnPosition, Vector3 spawnEuler)
    {
        RobotSpawner spawner = existing;
        if (spawner == null)
        {
            GameObject go = new GameObject("RobotSpawner");
            spawner = go.AddComponent<RobotSpawner>();
        }

        WireReferences(spawner, catalog);

        SerializedObject so = new SerializedObject(spawner);
        so.FindProperty("spawnPosition").vector3Value = spawnPosition;
        so.FindProperty("spawnEuler").vector3Value = spawnEuler;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // The assets a spawner needs to find a robot at all, wired on both a fresh spawner and one that
    // already existed. Returns whether anything actually changed, so a scene whose spawner is
    // already correct is not dirtied and re-saved on every run.
    private static bool WireReferences(RobotSpawner spawner, RobotModelCatalog catalog)
    {
        SerializedObject so = new SerializedObject(spawner);

        // Only used by robots that are downloaded rather than compiled in. Wired here rather than
        // left to be remembered: a missing config doesn't fail until someone selects a bundled
        // robot, and then it fails as "that robot didn't load", which points at the wrong thing.
        bool changed = SetIfDifferent(so, "catalog", catalog)
                       | SetIfDifferent(so, "uploadConfig", RoboSimPaths.LoadUploadConfig());

        if (changed) so.ApplyModifiedPropertiesWithoutUndo();
        return changed;
    }

    private static bool SetIfDifferent(SerializedObject so, string propertyName, Object value)
    {
        SerializedProperty property = so.FindProperty(propertyName);
        if (property == null || property.objectReferenceValue == value) return false;
        property.objectReferenceValue = value;
        return true;
    }
}
