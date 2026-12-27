using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// The light body an AI robot is drawn as (RobotLightBody, BuildAiRobotBody): slice 4 of Docs/Autonomous-Opponents.md.
//
//   - Baked:   the catalog names one, made from the robot as it is now, and it is a lot cheaper to draw.
//   - Worn:    the light parts are all that is drawn, and nothing but drawing changed: the same links, colliders,
//              masses and scripts as a robot without it.
//   - Follows: with every link turned and moved a different way, each kept part of the real robot still has the light
//              body's surface round it. A part merged into the wrong link is left behind.
//   - Refused: a body made for another robot is not put on, and leaves the robot as it was.
//
// That it LOOKS the same is not claimed here: RobotCostProbe.RunBatchDraw saves the pictures.
//
// Usage: Tools > RoboSim > Validate > Validate AI Robot Body, or headless
//   Unity -batchmode -quit -projectPath . -executeMethod AiRobotBodyValidation.RunBatchValidate
public static class AiRobotBodyValidation
{
    private const string Title = "Validate AI Robot Body";

    // Most a light body may draw. Measured at the bake: see the plan doc. The robot's own is 769 draws, 2.36 million.
    private const int MostDraws = 100;
    private const int MostTriangles = 1_200_000;
    // How far a kept part's box may stick out of the light mesh meant to hold it, in units (a robot is about 4.4
    // across). The reduction may move a surface by this little.
    private const float SticksOut = 0.05f;

    [MenuItem("Tools/RoboSim/Validate/Validate AI Robot Body", false, 59)]
    private static void RunInteractive() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        RobotModelCatalog.Entry entry = MatchLineup.AiEntry(RoboSimPaths.LoadRobotCatalog());
        ValidationUtil.Assert(entry?.prefab != null, $"the catalog has no built-in robot '{MatchLineup.AiRobotId}'.");
        RobotLightBody body = entry.aiBody;
        ValidationUtil.Assert(body != null, "the AI's robot has no light body. Run Tools > RoboSim > AI > Build AI Robot Body.");
        ValidationUtil.Assert(body.source == BuildAiRobotBody.SourceStamp(entry.prefab),
            "the AI robot's light body is out of date with its robot. Run Tools > RoboSim > AI > Build AI Robot Body.");
        int triangles = body.parts.Sum(p => MeshDecimator.TriangleCount(p.mesh));
        ValidationUtil.Assert(body.parts.Length <= MostDraws && triangles <= MostTriangles,
            $"the light body draws {body.parts.Length} parts and {triangles:N0} triangles: more than {MostDraws} or {MostTriangles:N0}.");

        UnityEngine.SceneManagement.Scene preview = EditorSceneManager.NewPreviewScene();
        try
        {
            var holder = new GameObject("AiRobotBodyValidation");
            SceneManager.MoveGameObjectToScene(holder, preview);
            holder.SetActive(false);
            GameObject own = Object.Instantiate(entry.prefab, holder.transform);
            GameObject light = Object.Instantiate(entry.prefab, holder.transform);
            own.name = light.name = entry.prefab.name + " (AI)";   // as AiRobot.Spawn names it, and as no bake ever does

            RefusesAnotherRobots(body, light);
            int renderersBefore = light.GetComponentsInChildren<Renderer>(true).Length;
            ValidationUtil.Assert(body.PutOn(light, out string why), $"the light body does not fit its robot: {why}.");
            Worn(body, own, light, renderersBefore);
            int parts = Follows(own, light);
            return $"{Title}: PASSED. {body.parts.Length} draws, {triangles:N0} triangles; {parts} parts followed over {body.links} links.";
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(preview);
        }
    }

    private static void RefusesAnotherRobots(RobotLightBody body, GameObject robot)
    {
        string before = Physics(robot);
        int drawn = Drawn(robot).Count;
        void Refused(string what, Action<RobotLightBody> spoil)
        {
            RobotLightBody wrong = Object.Instantiate(body);
            spoil(wrong);
            bool worn = wrong.PutOn(robot, out string why);
            Object.DestroyImmediate(wrong);
            ValidationUtil.Assert(!worn && !string.IsNullOrEmpty(why), $"a light body with {what} was put on.");
            ValidationUtil.Assert(Drawn(robot).Count == drawn && Physics(robot) == before, $"refusing a light body with {what} changed the robot.");
        }
        int last = body.parts.Length - 1;
        Refused("another number of links", b => b.links++);
        Refused("a link of another name", b => b.parts[last].linkName += "x");
        Refused("a part with no mesh", b => b.parts[last].mesh = null);
        Refused("no parts", b => b.parts = Array.Empty<RobotLightBody.Part>());
    }

    private static void Worn(RobotLightBody body, GameObject own, GameObject light, int renderersBefore)
    {
        List<MeshRenderer> drawn = Drawn(light);
        ValidationUtil.Assert(drawn.Count == body.parts.Length && drawn.All(r => r.name == RobotLightBody.PartName),
            $"a robot in its light body draws {drawn.Count} parts, not the body's {body.parts.Length} alone.");
        ValidationUtil.Assert(light.GetComponentsInChildren<Renderer>(true).Length == renderersBefore + body.parts.Length,
            "the robot's own meshes were taken away, not switched off.");
        ValidationUtil.Assert(Physics(own) == Physics(light), "the light body changed the robot's links, colliders or scripts.");
    }

    // Every link, collider and script, in order, with what physics takes from it.
    private static string Physics(GameObject robot) => string.Join("\n", robot.GetComponentsInChildren<Component>(true)
        .Where(c => c is ArticulationBody || c is Collider || c is MonoBehaviour)
        .Select(c => c is ArticulationBody b ? $"{b.name} {b.mass} {b.jointType} {b.automaticCenterOfMass} {b.automaticInertiaTensor}"
            : c is Collider k ? $"{k.name} {k.GetType().Name} {k.enabled} {k.isTrigger} {k.transform.localToWorldMatrix}"
            : $"{c.name} {c.GetType().Name} {((MonoBehaviour)c).enabled}"));

    // Both robots' links are put in the same scattered pose; then each kept part's box must lie inside the light mesh of
    // its own material that carries it. Which one that is comes from the pose, not from the names: any mesh will do.
    private static int Follows(GameObject own, GameObject light)
    {
        Scatter(own);
        Scatter(light);
        List<MeshRenderer> drawn = Drawn(light);
        int parts = 0;
        foreach (MeshRenderer part in Drawn(own))
        {
            if (BuildShowcasePrefabs.IsFastenerPart(part.transform, own.transform)) continue;
            Mesh mesh = part.GetComponent<MeshFilter>()?.sharedMesh;
            if (mesh == null) continue;
            float best = float.PositiveInfinity;
            foreach (MeshRenderer r in drawn.Where(r => part.sharedMaterials.Contains(r.sharedMaterial)))
            {
                Bounds holds = r.GetComponent<MeshFilter>().sharedMesh.bounds;
                float scale = r.transform.lossyScale.x;
                float outside = 0f;
                foreach (Vector3 corner in Extremes(mesh))
                {
                    Vector3 at = r.transform.InverseTransformPoint(part.transform.TransformPoint(corner));
                    outside = Mathf.Max(outside, (at - holds.ClosestPoint(at)).magnitude * Mathf.Abs(scale));
                }
                best = Mathf.Min(best, outside);
            }
            ValidationUtil.Assert(best <= SticksOut,
                $"with the links moved, '{part.transform.parent?.name}/{part.name}' is {best:F2} units outside every light part: it was left behind.");
            parts++;
        }
        ValidationUtil.Assert(parts > 500, $"only {parts} parts were looked at.");
        return parts;
    }

    // The mesh's own furthest vertices each way: its box's corners stick out of a turned box round the same part.
    private static readonly Dictionary<Mesh, Vector3[]> extremes = new Dictionary<Mesh, Vector3[]>();
    private static Vector3[] Extremes(Mesh mesh)
    {
        if (extremes.TryGetValue(mesh, out Vector3[] found)) return found;
        using Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(mesh);
        using var all = new Unity.Collections.NativeArray<Vector3>(data[0].vertexCount, Unity.Collections.Allocator.TempJob);
        data[0].GetVertices(all);
        var most = new Vector3[6];
        for (int i = 0; i < 6; i++)
        {
            int axis = i / 2, sign = i % 2 == 0 ? 1 : -1;
            float top = float.NegativeInfinity;
            foreach (Vector3 v in all)
                if (v[axis] * sign > top) { top = v[axis] * sign; most[i] = v; }
        }
        return extremes[mesh] = most;
    }

    // Each link a different, repeatable way: far enough apart that no link's parts are inside another's box.
    private static void Scatter(GameObject robot)
    {
        Transform[] links = robot.GetComponentsInChildren<ArticulationBody>(true).Select(b => b.transform).ToArray();
        for (int i = 0; i < links.Length; i++)
            links[i].SetPositionAndRotation(new Vector3(20f * (i + 1), 3f * i, -7f * i), Quaternion.Euler(17f * i, 31f * i, 11f * i));
    }

    private static List<MeshRenderer> Drawn(GameObject robot) =>
        robot.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.enabled).ToList();
}
