using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;

// Puts a GoalStack (+ its GoalStackAnchor child) on every goal in the open field scene, so the score
// can read what is stacked on it. A "goal" is any object named Goal* that carries a generated
// GoalFloor_Base child (built by RebuildGoalCollidersWindow): the anchor sits on top of that floor,
// aimed along the goal's up axis.
//
// It also clears the components the deleted stack magnets left behind on goals and pieces (12-06,
// the magnets were replaced by real colliders): a script that no longer exists shows as "Missing" and
// warns on every load. Only objects named Goal*/Cup*/Pin* are touched.
//
// Idempotent: re-running re-aims existing anchors in place.
//   Batch (both field scenes and the match-load prefabs, saved): -executeMethod AddGoalStacks.RunBatch
public static class AddGoalStacks
{
    private const string Title = "Add Goal Stacks";
    private const string AnchorName = "GoalStackAnchor";
    private const string FloorName = "GoalFloor_Base";

    // The generated goal floor box is 0.02 thick with its local forward along the goal's up
    // (RebuildGoalCollidersWindow builds it at rotation = correctedOrientation, upAxis = correctedOrientation *
    // Vector3.forward), so the stack base sits half its thickness above its center.
    private const float FloorHalfThickness = 0.01f;

    [MenuItem("Tools/RoboSim/Field & Pieces/Add Goal Stacks", false, 11)]
    private static void ApplyInteractive()
    {
        int touched = Apply(useUndo: true, out int cleared);
        EditorUtility.DisplayDialog(Title,
            touched > 0
                ? $"Goal stacks ensured on {touched} goal(s); {cleared} missing script(s) removed. Save the scene to keep them."
                : $"No goals found — this needs objects named Goal* with a {FloorName} child (run Rebuild Goal Colliders first).",
            "OK");
    }

    // Batch entry point for -executeMethod: throws on failure (nonzero exit).
    public static void RunBatch()
    {
        var report = new StringBuilder();
        foreach (string path in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            int touched = Apply(useUndo: false, out int cleared);
            if (touched == 0)
                throw new System.InvalidOperationException($"{Title}: no goals with a {FloorName} child found in {path}.");
            if (!EditorSceneManager.SaveScene(scene))
                throw new System.InvalidOperationException($"{Title}: failed to save {path}.");
            report.AppendLine($"  {path}: {touched} goal(s), {cleared} missing script(s) removed");
        }
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { RoboSimPaths.MatchLoadPrefabsFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                int cleared = ClearMissing(root.GetComponentsInChildren<Transform>(true), useUndo: false);
                if (cleared > 0) PrefabUtility.SaveAsPrefabAsset(root, path);
                report.AppendLine($"  {path}: {cleared} missing script(s) removed");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        Debug.Log($"{Title}: scenes and match-load prefabs saved.\n{report}");
    }

    private static int Apply(bool useUndo, out int cleared)
    {
        int touched = 0;
        var all = new List<Transform>();
        foreach (GameObject root in EditorSceneManager.GetActiveScene().GetRootGameObjects())
            all.AddRange(root.GetComponentsInChildren<Transform>(true));

        foreach (Transform t in all)
        {
            if (!t.name.StartsWith("Goal")) continue;
            Transform floor = t.Find(FloorName);
            if (floor == null) continue; // the Goals/GoalsNeutral folders etc. have no floor child

            if (useUndo) Undo.RegisterFullObjectHierarchyUndo(t.gameObject, Title);

            // Goal up axis from the generated floor's orientation; guard the sign so a flipped
            // import can't aim the stack downward.
            Vector3 up = floor.rotation * Vector3.forward;
            if (Vector3.Dot(up, Vector3.up) < 0f) up = -up;

            Transform anchor = t.Find(AnchorName);
            if (anchor == null)
            {
                var anchorGo = new GameObject(AnchorName);
                if (useUndo) Undo.RegisterCreatedObjectUndo(anchorGo, Title);
                anchor = anchorGo.transform;
                anchor.SetParent(t, false);
            }
            anchor.SetPositionAndRotation(floor.position + up * FloorHalfThickness, Quaternion.FromToRotation(Vector3.up, up));

            GoalStack stack = t.GetComponent<GoalStack>();
            if (stack == null)
                stack = useUndo ? Undo.AddComponent<GoalStack>(t.gameObject) : t.gameObject.AddComponent<GoalStack>();
            stack.stackAnchor = anchor;
            EditorUtility.SetDirty(stack);   // also drops the old magnet's fields from the saved scene
            EditorSceneManager.MarkSceneDirty(t.gameObject.scene);
            touched++;
        }

        cleared = ClearMissing(all, useUndo);
        if (cleared > 0) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        return touched;
    }

    // Removes scripts that no longer exist from goals and pieces. Returns how many.
    private static int ClearMissing(IEnumerable<Transform> objects, bool useUndo)
    {
        int cleared = 0;
        foreach (Transform t in objects)
        {
            string n = t.name;
            if (!n.StartsWith("Goal") && !n.StartsWith("Cup") && !n.StartsWith("Pin")) continue;
            if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) == 0) continue;
            if (useUndo) Undo.RegisterCompleteObjectUndo(t.gameObject, Title);
            cleared += GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
        }
        return cleared;
    }
}
