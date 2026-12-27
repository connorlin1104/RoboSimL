using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine.Rendering;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;

// Slice 4 of Docs/Autonomous-Opponents.md: what three more robots cost a frame, and where it goes.
// A PROBE. It measures and claims nothing. Not in validate-all.
//
// The game's own field, Alone or 2v2, the player parked. Every drawn frame is exactly 1/30 s long, as on a phone held
// to 30 fps, so each holds 3 or 4 physics steps. Main-thread time of physics and of the scripts, ms a frame.
//
// RunBatchDraw is the drawing: the 2v2 field stopped, at the phone's quality level and resolution, drawn over and over
// with the AI robots changed one way at a time. Needs a graphics device: no -nographics.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod RobotCostProbe.RunBatchAlone [-aiPlayOut <file>]
//   Unity -batchmode -nographics -projectPath . -executeMethod RobotCostProbe.RunBatchFour  [-aiPlayOut <file>]
//   Unity -batchmode -projectPath . -executeMethod RobotCostProbe.RunBatchDraw  [-aiPlayOut <file>]
//
// The field scene is opened and never saved.
[InitializeOnLoad]
public static class RobotCostProbe
{
    private const string Name = "RobotCostProbe";
    private const float SettleSeconds = 4f;
    private const float MeasureSeconds = 20f;

    private const string DrawName = "RobotCostProbe drawing";
    private const int DrawRounds = 6, DrawsARound = 15;

    static RobotCostProbe()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 600);
        Register(DrawName, DrawSession, () => RestoreSelectedModel(DrawName), 600);
    }

    public static void RunBatchAlone() => Run(Name, MatchRobots.Alone);
    public static void RunBatchFour() => Run(Name, MatchRobots.TwoVsTwo);
    public static void RunBatchDraw() => Run(DrawName, MatchRobots.TwoVsTwo);

    private static void Run(string Name, MatchRobots robots)
    {
        RequireBatchMode(Name);
        UnityEditor.SceneManagement.EditorSceneManager.OpenScene(RoboSimPaths.MainScene, UnityEditor.SceneManagement.OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, true, robots);
    }

    private struct Before { }
    private struct After { }

    // The main-thread time of one player-loop system, added up over a frame.
    private sealed class Timed
    {
        public readonly string What;
        public readonly List<float> FrameMs = new List<float>();
        private readonly Stopwatch watch = new Stopwatch();

        public Timed(string what, System.Type phase, System.Type system)
        {
            What = what;
            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != phase) continue;
                List<PlayerLoopSystem> systems = loop.subSystemList[i].subSystemList.ToList();
                int at = systems.FindIndex(x => x.type == system);
                if (at < 0) { Note($"no {system.Name} in the player loop"); continue; }
                systems.Insert(at + 1, new PlayerLoopSystem { type = typeof(After), updateDelegate = () => watch.Stop() });
                systems.Insert(at, new PlayerLoopSystem { type = typeof(Before), updateDelegate = () => watch.Start() });
                loop.subSystemList[i].subSystemList = systems.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
        }

        public void EndFrame(bool keep)
        {
            if (keep) FrameMs.Add((float)watch.Elapsed.TotalMilliseconds);
            watch.Reset();
        }

        public override string ToString()
        {
            List<float> s = FrameMs.OrderBy(x => x).ToList();
            return $"{What}: mean {s.Average():F2}, median {s[s.Count / 2]:F2}, 95% {s[(int)(0.95f * (s.Count - 1))]:F2}, worst {s[s.Count - 1]:F2} ms a frame";
        }
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;
        var timed = new[]
        {
            new Timed("scripts' FixedUpdate", typeof(UnityEngine.PlayerLoop.FixedUpdate), typeof(UnityEngine.PlayerLoop.FixedUpdate.ScriptRunBehaviourFixedUpdate)),
            new Timed("physics", typeof(UnityEngine.PlayerLoop.FixedUpdate), typeof(UnityEngine.PlayerLoop.FixedUpdate.PhysicsFixedUpdate)),
            new Timed("scripts' Update", typeof(UnityEngine.PlayerLoop.Update), typeof(UnityEngine.PlayerLoop.Update.ScriptRunBehaviourUpdate)),
            new Timed("scripts' LateUpdate", typeof(UnityEngine.PlayerLoop.PreLateUpdate), typeof(UnityEngine.PlayerLoop.PreLateUpdate.ScriptRunBehaviourLateUpdate)),
        };

        Doing = "settling";
        float until = Time.time + SettleSeconds;
        while (Time.time < until) yield return null;

        Doing = "measuring";
        foreach (Timed t in timed) t.EndFrame(false);
        int frames = 0;
        var clock = Stopwatch.StartNew();
        until = Time.time + MeasureSeconds;
        while (Time.time < until)
        {
            yield return null;
            foreach (Timed t in timed) t.EndFrame(true);
            frames++;
        }
        Time.captureDeltaTime = 0f;

        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        Rigidbody[] pieces = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None);
        Note($"{robots.Length} robots; {frames} frames of game in {clock.Elapsed.TotalSeconds:F1} s; {pieces.Count(p => !p.IsSleeping())} of {pieces.Length} rigidbodies awake at the end");
        foreach (Timed t in timed) Note(t.ToString());
        Note($"the four together: mean {timed.Sum(t => t.FrameMs.Average()):F2} ms a frame");
        Claim(true, "measured");
    }

    // --- Drawing ----------------------------------------------------------------------------------

    private static IEnumerator DrawSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        int mobile = System.Array.IndexOf(QualitySettings.names, "Mobile");
        Claim(mobile >= 0 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, $"a Mobile quality level and a graphics device ({SystemInfo.graphicsDeviceName})");
        if (mobile < 0 || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) yield break;
        int was = QualitySettings.GetQualityLevel();
        QualitySettings.SetQualityLevel(mobile, true);
        Time.timeScale = 0f;
        yield return null;

        Doing = "drawing";
        List<GameObject> ai = Object.FindObjectsByType<AiRobot>(FindObjectsSortMode.None).Select(r => r.gameObject).ToList();
        List<Renderer> own = ai.SelectMany(r => r.GetComponentsInChildren<Renderer>()).Where(r => r.enabled).ToList();
        var merged = new List<Renderer>();
        foreach (GameObject robot in ai) merged.AddRange(Merged(robot));
        var light = new List<Renderer>();
        var showcase = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/UI/Showcase/ryan-cascaderobot_Showcase.prefab");
        foreach (GameObject robot in ai)
        {
            GameObject copy = Object.Instantiate(showcase, robot.transform.position, robot.transform.rotation);
            foreach (Renderer r in copy.GetComponentsInChildren<Renderer>())
            {
                r.gameObject.layer = 0;
                r.shadowCastingMode = ShadowCastingMode.On;
                light.Add(r);
            }
        }
        Note($"{ai.Count} AI robots: as they are {Size(own)}; merged by link and material {Size(merged)}; the home screen's {Size(light)}");

        var variants = new (string name, List<Renderer> on, bool shadows)[]
        {
            ("as they are", own, true), ("not drawn", new List<Renderer>(), true), ("as they are, no shadows", own, false),
            ("merged by link", merged, true), ("the home screen's, merged", light, true),
        };
        Camera camera = Camera.main;
        var target = new RenderTexture(2532, 1170, 24);
        var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        camera.targetTexture = target;
        Vector3 centre = PlayRobot.FieldCentre();
        Vector3 at = camera.transform.position;
        Quaternion looking = camera.transform.rotation;
        foreach ((string view, Vector3 from, Quaternion look) in new[]
                 {
                     ("the player's camera", at, looking),
                     ("the whole field", centre + new Vector3(0f, 30f, -38f), Quaternion.LookRotation(new Vector3(0f, -30f, 38f))),
                 })
        {
            camera.transform.SetPositionAndRotation(from, look);
            var cpu = variants.Select(_ => new List<float>()).ToArray();
            var all = variants.Select(_ => new List<float>()).ToArray();
            var watch = new Stopwatch();
            // Round after round, so the Mac warming up or swapping falls on every variant alike.
            for (int round = 0; round < DrawRounds; round++)
                for (int v = 0; v < variants.Length; v++)
                {
                    foreach (Renderer r in own.Concat(merged).Concat(light)) r.enabled = false;
                    foreach (Renderer r in variants[v].on)
                    {
                        r.enabled = true;
                        r.shadowCastingMode = variants[v].shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                    }
                    for (int k = -2; k < DrawsARound; k++)
                    {
                        watch.Restart();
                        camera.Render();
                        float submitted = (float)watch.Elapsed.TotalMilliseconds;
                        RenderTexture.active = target;
                        pixel.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);   // waits for the GPU
                        if (k < 0) continue;
                        cpu[v].Add(submitted);
                        all[v].Add((float)watch.Elapsed.TotalMilliseconds);
                    }
                    if (round == 0) Save(target, $"{view} {variants[v].name}");
                    yield return null;
                }
            float Mid(List<float> x) => x.OrderBy(y => y).ElementAt(x.Count / 2);
            for (int v = 0; v < variants.Length; v++)
                Note($"{view}, AI robots {variants[v].name}: {Mid(all[v]):F2} ms a draw until the GPU is done, {Mid(cpu[v]):F2} of it handing the draw over");
        }
        camera.targetTexture = null;
        QualitySettings.SetQualityLevel(was, true);
        Time.timeScale = 1f;
    }

    // One mesh for every link and material of `robot`, hung on the link.
    private static IEnumerable<Renderer> Merged(GameObject robot)
    {
        var parts = new Dictionary<(Transform, Material), List<CombineInstance>>();
        foreach (MeshRenderer r in robot.GetComponentsInChildren<MeshRenderer>())
        {
            Mesh mesh = r.GetComponent<MeshFilter>()?.sharedMesh;
            if (!r.enabled || mesh == null) continue;
            ArticulationBody body = r.GetComponentInParent<ArticulationBody>();
            Transform link = body != null ? body.transform : robot.transform;
            for (int i = 0; i < mesh.subMeshCount; i++)
            {
                (Transform, Material) key = (link, r.sharedMaterials[Mathf.Min(i, r.sharedMaterials.Length - 1)]);
                if (!parts.TryGetValue(key, out List<CombineInstance> list)) parts[key] = list = new List<CombineInstance>();
                list.Add(new CombineInstance { mesh = mesh, subMeshIndex = i, transform = link.worldToLocalMatrix * r.transform.localToWorldMatrix });
            }
        }
        foreach (KeyValuePair<(Transform, Material), List<CombineInstance>> part in parts)
        {
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.CombineMeshes(part.Value.ToArray(), true, true);
            var made = new GameObject("Merged", typeof(MeshFilter), typeof(MeshRenderer));
            made.transform.SetParent(part.Key.Item1, false);
            made.GetComponent<MeshFilter>().sharedMesh = mesh;
            made.GetComponent<MeshRenderer>().sharedMaterial = part.Key.Item2;
            yield return made.GetComponent<MeshRenderer>();
        }
    }

    private static string Size(List<Renderer> all) =>
        $"{all.Count} draws, {all.Sum(r => { Mesh m = r.GetComponent<MeshFilter>()?.sharedMesh; return m == null ? 0L : Enumerable.Range(0, m.subMeshCount).Sum(i => (long)m.GetIndexCount(i) / 3); }):N0} triangles";

    private static void Save(RenderTexture from, string name)
    {
        string[] args = System.Environment.GetCommandLineArgs();
        int at = System.Array.IndexOf(args, "-aiPlayOut");
        if (at < 0 || at + 1 >= args.Length) return;
        var whole = new Texture2D(from.width, from.height, TextureFormat.RGB24, false);
        RenderTexture.active = from;
        whole.ReadPixels(new Rect(0, 0, from.width, from.height), 0, 0);
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(args[at + 1]), "draw " + name + ".png"), whole.EncodeToPNG());
        Object.Destroy(whole);
    }
}
