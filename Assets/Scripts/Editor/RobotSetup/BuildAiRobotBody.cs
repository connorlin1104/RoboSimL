using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// Bakes the light body the AI's robot is drawn as (RobotLightBody says why): Assets/RobotMeshes/AiBodies/<id>_AiBody.asset.
//
// The home stage's bake (BuildShowcasePrefabs) with one difference. A showcase is one stiff piece; this robot drives,
// so its parts are merged by the LINK they ride (the nearest ArticulationBody above them) and material, each mesh in
// its link's own space. The cull, the reduction and its look check are the showcase's own.
//
// Build Home Screen calls Ensure, which bakes only when the robot or this bake has changed. The menu item always bakes.
// Batch: -executeMethod BuildAiRobotBody.RunBatch
public static class BuildAiRobotBody
{
    private const string Title = "Build AI Robot Body";
    private const string Folder = "Assets/RobotMeshes/AiBodies";     // Git LFS: .gitattributes, Assets/RobotMeshes

    // Bump when the bake itself changes.
    private const string BakeVersion = "aibody-1";

    // Scripts that move a part no ArticulationBody moves. Merged into its link, such a part would stop moving.
    private static readonly Type[] MovesParts =
        { typeof(Dr4bFollower), typeof(Dr4bMoveFollower), typeof(PivotRotateFollower), typeof(PneumaticCylinderFollower), typeof(PneumaticSlideFollower) };

    [MenuItem("Tools/RoboSim/AI/Build AI Robot Body", false, 60)]
    private static void RunInteractive()
    {
        try
        {
            string report = Bake(RoboSimPaths.LoadRobotCatalog());
            Debug.Log(report);
            EditorUtility.DisplayDialog(Title, report, "OK");
        }
        catch (InvalidOperationException e)
        {
            EditorUtility.DisplayDialog(Title, e.Message, "OK");
        }
    }

    public static void RunBatch() => Debug.Log(Bake(RoboSimPaths.LoadRobotCatalog()));

    // Bakes it if it is missing or out of date. Never fails the caller: without one the AI's robot wears its own body,
    // and Validate AI Robot Body fails.
    public static string Ensure(RobotModelCatalog catalog)
    {
        RobotModelCatalog.Entry entry = MatchLineup.AiEntry(catalog);
        if (entry == null || entry.prefab == null) return "no AI robot to make a light body for";
        if (entry.aiBody != null && entry.aiBody.source == SourceStamp(entry.prefab)) return "AI robot body already current";
        try
        {
            return Bake(catalog);
        }
        catch (Exception e)
        {
            Debug.LogError($"{Title}: {e.Message}");
            return "AI robot body FAILED";
        }
    }

    internal static string SourceStamp(GameObject prefab) =>
        BakeVersion + "|" + BuildShowcasePrefabs.SourceStamp(prefab);

    internal static string BodyPath(string id) => $"{Folder}/{ReduceRobotMeshes.Sanitize(id)}_AiBody.asset";

    private static string Bake(RobotModelCatalog catalog)
    {
        RobotModelCatalog.Entry entry = MatchLineup.AiEntry(catalog);
        if (entry == null || entry.prefab == null)
            throw new InvalidOperationException($"{Title}: the catalog has no built-in robot '{MatchLineup.AiRobotId}'.");

        var stats = new BuildShowcasePrefabs.Stats();
        RobotLightBody body = Make(entry.prefab, stats);
        string path = BodyPath(entry.id);
        EditorUtil.EnsureFolder(Folder);
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(body, path);
        foreach (RobotLightBody.Part part in body.parts)
        {
            AssetDatabase.AddObjectToAsset(part.mesh, path);
            // Nothing reads it at runtime, so the phone keeps only the GPU's copy.
            var so = new SerializedObject(part.mesh);
            so.FindProperty("m_IsReadable").boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
        EditorUtility.SetDirty(body);
        entry.aiBody = body;
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        string guid = AssetDatabase.AssetPathToGUID(path);
        if (!System.IO.File.ReadAllText(RoboSimPaths.RobotModelCatalog).Contains(guid))
            throw new InvalidOperationException($"{Title}: the catalog on disk does not name {path}.");

        return $"{Title}: {entry.displayName}: {stats.renderersBefore} -> {stats.partsKept} parts ({stats.fasteners} fastener, {stats.hidden} hidden) -> " +
               $"{body.parts.Length} draws on {body.parts.Select(p => p.link).Distinct().Count()} links, " +
               $"{stats.trianglesBeforeStage:N0} -> {stats.triangles:N0} triangles, {new System.IO.FileInfo(path).Length / 1e6:F0} MB" +
               (stats.warnings.Count > 0 ? "\n  " + string.Join("\n  ", stats.warnings) : "");
    }

    private static RobotLightBody Make(GameObject prefab, BuildShowcasePrefabs.Stats stats)
    {
        foreach (Type type in MovesParts)
            if (prefab.GetComponentInChildren(type, true) != null)
                throw new InvalidOperationException($"{Title}: '{prefab.name}' has a {type.Name}, which moves a part that is no " +
                    "ArticulationBody. This bake would freeze it: teach it to keep that part apart first.");

        var reduced = new List<Mesh>();
        UnityEngine.SceneManagement.Scene preview = EditorSceneManager.NewPreviewScene();
        try
        {
            // Inactive, so nothing on the copy wakes. See RobotShowcase.StripToRenderers.
            var holder = new GameObject("AiBodyBake");
            SceneManager.MoveGameObjectToScene(holder, preview);
            holder.SetActive(false);
            GameObject copy = Object.Instantiate(prefab, holder.transform);
            stats.renderersBefore = copy.GetComponentsInChildren<MeshRenderer>(true).Length;

            // The links, in the order RobotLightBody.PutOn counts them, before the strip takes them off.
            List<Transform> links = copy.GetComponentsInChildren<ArticulationBody>(true).Select(b => b.transform).ToList();
            RobotShowcase.StripToRenderers(copy);
            BuildShowcasePrefabs.CullParts(copy.transform, stats);
            BuildShowcasePrefabs.CheckDrawable(copy, stats);
            BuildShowcasePrefabs.ReduceForStage(copy, stats, reduced);

            var groups = new Dictionary<(int link, Material material), List<CombineInstance>>();
            foreach (MeshRenderer renderer in copy.GetComponentsInChildren<MeshRenderer>(true))
            {
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;     // CheckDrawable has reported it
                stats.partsKept++;
                Transform rides = renderer.transform;
                while (rides != copy.transform && !links.Contains(rides)) rides = rides.parent;
                int link = links.IndexOf(rides);    // RobotItself (-1) when no link carries it
                Matrix4x4 place = rides.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                if (place.determinant <= 0f)
                    throw new InvalidOperationException($"{Title}: '{renderer.name}' is mirrored; merged, it would be drawn inside out.");
                Material[] materials = renderer.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    Material material = sub < materials.Length ? materials[sub] : null;
                    if (material == null) continue;
                    if (!groups.TryGetValue((link, material), out List<CombineInstance> group))
                        groups[(link, material)] = group = new List<CombineInstance>();
                    group.Add(new CombineInstance { mesh = mesh, subMeshIndex = sub, transform = place });
                }
            }

            var body = ScriptableObject.CreateInstance<RobotLightBody>();
            body.source = SourceStamp(prefab);
            body.links = links.Count;
            body.parts = groups.OrderBy(g => g.Key.link).ThenBy(g => g.Key.material.name, StringComparer.Ordinal).Select(g =>
            {
                string linkName = g.Key.link < 0 ? "the robot itself" : links[g.Key.link].name;
                Mesh mesh = BuildShowcasePrefabs.Combine($"{linkName} {g.Key.material.name}", g.Value);
                // Nothing on a robot samples a texture.
                mesh.uv = null;
                mesh.uv2 = null;
                mesh.tangents = null;
                stats.triangles += MeshDecimator.TriangleCount(mesh);
                return new RobotLightBody.Part { link = g.Key.link, linkName = linkName, mesh = mesh, material = g.Key.material };
            }).ToArray();
            return body;
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(preview);
            foreach (Mesh mesh in reduced) Object.DestroyImmediate(mesh);
        }
    }
}
