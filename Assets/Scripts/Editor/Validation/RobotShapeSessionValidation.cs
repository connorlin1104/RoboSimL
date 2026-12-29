using System;
using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;

// A REAL Play session, headless, on the full field: does 654V_v2 keep its shape while it is played (Connor 12-27:
// "After a few minutes of playing, the robot start morphing")? It is driven about at random, its toggles run, and every
// frame is posed for drawing as the game does it. A headless run draws nothing and never fires onBeforeRender, which is
// how every long session before this one missed it. Before the fix the worst joint was 0.07 units apart by 15 s.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod RobotShapeSessionValidation.RunBatch [-aiPlayOut <file>]
//         [-shapeRobot 654V_v3] [-shapeSeconds 300]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). The field scene is never saved.
[InitializeOnLoad]
public static class RobotShapeSessionValidation
{
    private const string Name = "RobotShapeSessionValidation";
    private const float GapAllowed = 0.003f;     // 0.3 mm; an unposed robot reads under 0.00005
    private const float LeanSeen = 0.75f;
    private const float Driven = 60f;            // units, all told

    static RobotShapeSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 900);

    private static string Arg(string name, string otherwise)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : otherwise;
    }

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, RoboSimPaths.RobotsFolder + "/" + Arg("-shapeRobot", "654V_v2") + ".prefab");
        Begin(Name);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 60f;
        float seconds = float.Parse(Arg("-shapeSeconds", "40"), System.Globalization.CultureInfo.InvariantCulture);
        Doing = "settling";
        foreach (object _ in Hold(2f)) yield return null;
        RobotMotorController motor = UnityEngine.Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None).Single();
        MotorActuator[] toggles = motor.GetComponentsInChildren<MotorActuator>().Where(m => m.name.Contains("Toggle")).ToArray();
        var shape = new RobotShape(motor.gameObject);
        EachStep(shape.Measure);

        Doing = "driving about";
        var random = new System.Random(7);
        float start = Time.time, next = 0f, throttle = 0f, turn = 0f, lean = 0f, driven = 0f;
        Vector3 last = motor.transform.position;
        string problem = null;
        int leaned = 0, owned = 0;
        double posing = 0; int frames = 0;
        var watch = new System.Diagnostics.Stopwatch();
        while (Time.time - start < seconds)
        {
            float now = Time.time - start;
            if (now >= next)
            {
                next = now + 0.4f + (float)random.NextDouble() * 1.2f;
                throttle = random.Next(3) - 1;
                turn = random.Next(3) == 0 ? (float)random.NextDouble() * 2f - 1f : 0f;
                float run = random.Next(3) - 1;
                foreach (MotorActuator m in toggles) m.SetInput(run);
            }
            motor.SetManualInput(throttle, turn);
            lean = Mathf.Max(lean, Mathf.Abs(motor.LeanDegrees));
            driven += (motor.transform.position - last).magnitude;
            last = motor.transform.position;
            if (problem == null && Mathf.Abs(motor.LeanDegrees) > LeanSeen) problem = RobotShape.LeanedFrameProblem(motor, out leaned, out owned);
            watch.Restart();
            motor.PoseForRender();
            motor.UnposeAfterRender();
            posing += watch.Elapsed.TotalMilliseconds; frames++;
            yield return null;
        }
        StopEachStep();

        Claim(driven > Driven && lean > LeanSeen, $"Fixture: {motor.name} was driven {driven:F0} units in {seconds:F0} s (at least {Driven}) and leaned up to {lean:F1} deg (at least {LeanSeen})");
        Claim(problem == "", $"A leaned frame leans every mesh drawn ({leaned}), writes to none of the {owned} links and colliders, and puts it all back{(problem == "" ? "" : ": " + (problem ?? "never leaned"))}");
        Claim(shape.Count > 0 && shape.Worst < GapAllowed, $"Its {shape.Count} joints all held: the worst ever apart {shape.Worst:F4} units (under {GapAllowed}): {shape.Furthest}");
        Note($"posing a frame and putting it back takes {posing / Math.Max(frames, 1):F2} ms");
    }
}
