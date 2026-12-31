using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// How the three AI Difficulty levels PLAY (slice 7c): a measurement, not in validate-all.
//
// Whole timed 2v2 matches as the game plays them, on the full field: 0:15, the pause, 1:45, the buzzer, the final score.
// The player's robot stays parked; the red AI teammate plays its best at every level, so what changes is blue. From each
// start, one match a level, so the levels are compared over the same starts. A start moves and turns the whole line-up
// (all but the player's robot): two runs of the same start play much the same match and would count once.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiDifficultyProbe.RunBatch [-aiPlayOut <file>]
//         [-starts 0,1,2]          some of the starts (there are 0 to 11; without it, 0 to 5)
//         [-try 0/0/0.3,1/1/1]     these knob values (Communication/Aggression/Driving) in place of the three levels
[InitializeOnLoad]
public static class AiDifficultyProbe
{
    private const string Name = "AiDifficultyProbe";
    private const float LoadSeconds = 120f;

    // How the line-up is shifted (x: in from the player's wall when below 0; z: along it) and turned, in degrees.
    private static readonly Vector3[] Starts =
    {
        new Vector3(0f, 0f, 0f), new Vector3(-1f, 1.5f, 10f), new Vector3(-1.5f, -1f, -10f),
        new Vector3(0f, 2f, -15f), new Vector3(-2f, 0f, 15f), new Vector3(-1f, -2f, 5f),
        new Vector3(-0.5f, 1f, -5f), new Vector3(-1.5f, 2f, 0f), new Vector3(0f, -1.5f, 12f),
        new Vector3(-2f, -1.5f, -12f), new Vector3(-1f, 0.5f, -8f), new Vector3(-0.5f, -0.5f, 8f),
    };

    static AiDifficultyProbe() => Register(Name, Session, () => RestoreSelectedModel(Name), 5400);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true, robots: MatchRobots.TwoVsTwo);
    }

    private static string Arg(string name, string none)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : none;
    }

    private static float Number(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;   // a frame is 1/30 s of game however quick this machine is: quicker than real time
        MatchTimerSettings.On = true;
        int[] starts = Arg("-starts", "0,1,2,3,4,5").Split(',').Select(int.Parse).ToArray();
        string tries = Arg("-try", "");
        var plays = new List<(string name, AiLevel level, AiDifficulty? knobs)>();
        if (tries == "") foreach (AiLevel l in Enum.GetValues(typeof(AiLevel))) plays.Add((l.ToString(), l, null));
        else foreach (string t in tries.Split(','))
        {
            float[] n = t.Split('/').Select(Number).ToArray();
            plays.Add((t, AiLevel.Hard, new AiDifficulty(n[0], n[1], n[2])));
        }
        var blueBy = plays.ToDictionary(p => p.name, _ => new List<int>());
        var redBy = plays.ToDictionary(p => p.name, _ => new List<int>());

        foreach (int start in starts)
            foreach ((string name, AiLevel level, AiDifficulty? knobs) in plays)
            {
                Doing = $"start {start}, {name}";
                var wall = Stopwatch.StartNew();
                AiLevelSettings.Level = level;
                // After the field's Awakes (the player's robot is out) and before its Starts (the line-up is not).
                void Shift(Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
                {
                    var so = new SerializedObject(AddTestAiRobot.FindPlayerSpawner(scene));
                    so.FindProperty("spawnPosition").vector3Value += new Vector3(Starts[start].x, 0f, Starts[start].y);
                    so.FindProperty("spawnEuler").vector3Value += new Vector3(0f, Starts[start].z, 0f);
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                MatchClock old = Object.FindAnyObjectByType<MatchClock>();
                SceneManager.sceneLoaded += Shift;
                GameObject.Find(MatchHud.ResetButtonName).GetComponent<Button>().onClick.Invoke();
                MatchClock clock = null;
                while (wall.Elapsed.TotalSeconds < LoadSeconds)
                {
                    yield return null;
                    clock = Object.FindAnyObjectByType<MatchClock>();
                    if (clock != null && clock != old) break;
                }
                SceneManager.sceneLoaded -= Shift;
                foreach (object _ in Hold(0.5f)) yield return null;

                AiRobotSpawner[] all = Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None).Where(s => s.SpawnedRobot != null)
                    .OrderBy(s => s.name, StringComparer.Ordinal).ToArray();
                GameObject[] blue = all.Where(s => s.name != MatchLineup.TeammateName).Select(s => s.SpawnedRobot).ToArray();
                if (knobs.HasValue) foreach (GameObject b in blue) knobs.Value.Apply(b);
                AiDifficulty wanted = knobs ?? AiDifficulty.Of(level);
                Claim(clock != old && clock.State == MatchClock.Phase.Autonomous && all.Length == 3 && blue.Length == 2 &&
                      blue.All(b => AiDifficulty.On(b).Equals(wanted)), $"{Doing}: a timed 2v2, blue at {wanted} ({all.Length} AI robots, {clock.State})");
                Vector3 from = blue[0].transform.position;

                // Seconds blue's two spend at each task, both together, while the clock counts.
                var seconds = new float[AiChooser.TaskNames.Length + 1];
                AiChooser[] choosers = blue.Select(b => b.GetComponent<AiChooser>()).ToArray();
                while (clock.State != MatchClock.Phase.Final)
                {
                    if (clock.Counting && clock.State != MatchClock.Phase.Pause)
                        foreach (AiChooser c in choosers) seconds[c.Doing >= 0 ? c.Doing : seconds.Length - 1] += Time.deltaTime;
                    yield return null;
                }
                yield return null;
                MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
                blueBy[name].Add(board.Blue);
                redBy[name].Add(board.Red);
                string Has(Alliance a)
                {
                    MatchScoreboard.Tally t = board.TallyFor(a);
                    return $"{a} has {t.PinHalves} pin halves, {t.YellowHalves} yellow, {t.Robots} parked";
                }
                string toggles = string.Join(" ", board.Layout.Quadrants.Select(q => q.Toggle == null ? "-" : ToggleReading.Showing(q.Toggle, -q.Direction).ToString()));
                Note($"start {start} | {name} | blue {board.Blue} | red {board.Red} | {Has(Alliance.Blue)} | {Has(Alliance.Red)} | Toggles {toggles} | " +
                     $"blue's seconds: " + string.Join(", ", seconds.Select((s, i) =>
                         $"{(i < AiChooser.TaskNames.Length ? AiChooser.TaskNames[i] : "none or Midfield")} {s:F0}")) +
                     $" | blue 1 from {from.x:F1}, {from.z:F1} | {wall.Elapsed.TotalSeconds:F0} s to play");
            }
        foreach ((string name, _, _) in plays)
            Note($"{name}: blue {blueBy[name].Average():F1} on average ({string.Join(", ", blueBy[name])}), red {redBy[name].Average():F1} ({string.Join(", ", redBy[name])})");
        Time.captureDeltaTime = 0f;
    }
}
