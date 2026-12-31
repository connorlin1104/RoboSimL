using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// A REAL Play session, headless, on the full field: the AI robots the GAME puts in a Match (MatchLineup, slice 4a),
// with no Editor tool adding any.
//
//   - 2v2 (what a new player gets), Match Timer off: four robots, two red and two blue; the three AI ones where the
//     Editor's 2v2 tool puts them, upright, clear of each other, each holding its preload, each playing a whole match;
//     one player's robot, the only one with the player's buttons and tag.
//   - Reset: the same four again, in the same places.
//   - 1v1: the player and blue's first, in its 2v2 place. Alone: the player.
//   - Skills, with 2v2 chosen: the player alone.
//   - 2v2 with Match Timer on: four, playing in the autonomous period.
//   - A field that already has a test AI robot's spawner: that robot and the player's, no line-up.
//   - AI Difficulty (slice 7c), on each of these: blue's robots play at the level chosen, the teammate and a test robot
//     at their best. A level chosen during a match lands on the next field, not on the robots already out.
//   - The AI Difficulty button (slice 7d), on the real Home screen: it says the level chosen, a tap steps it, and blue
//     plays the next Match at the new one.
// Each field is loaded the way the game loads it: Home's Match and Skills handlers, the field's Reset button.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod MatchLineupSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). The scene is never saved.
[InitializeOnLoad]
public static class MatchLineupSessionValidation
{
    private const string Name = "MatchLineupSessionValidation";
    private const string SpotsKey = Name + ".Spots";
    private const string StagesKey = Name + ".Stages";
    private const float SettleSeconds = 1.5f;   // a spawner waits 1 s before its robot plays
    private const float LoadSeconds = 30f;
    private const float SpotWithin = 0.01f;     // units between the game's spot and the Editor tool's
    private const float StandsWithin = 0.5f;    // units a robot's body may be off where the placement rules stand it, just placed
    private const float UprightWithin = 5f;     // degrees

    private static readonly string[] Names = { MatchLineup.TeammateName, MatchLineup.BlueOneName, MatchLineup.BlueTwoName };

    static MatchLineupSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 1500);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        // Where the Editor's tool puts the three, for the game's to be held to. Then the scene as it is saved.
        List<AiRobotSpawner> tool = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        // ...each with where its body stands there, once the field's rules have pulled it in from the wall.
        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        SessionState.SetString(SpotsKey, string.Join(";", tool.Select(s =>
        {
            var so = new SerializedObject(s);
            Vector3 at = so.FindProperty("spawnPosition").vector3Value;
            Vector3 stands = AddTestAiRobot.PlacedFootprint(so.FindProperty("prefab").objectReferenceValue as GameObject, at,
                so.FindProperty("spawnEuler").vector3Value, player).center;
            return string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R},{3:R}", at.x, at.z, stands.x, stands.z);
        })));
        string[] args = Environment.GetCommandLineArgs();
        int only = Array.IndexOf(args, "-lineupStages");
        SessionState.SetString(StagesKey, only >= 0 && only + 1 < args.Length ? args[only + 1] : "");
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true, robots: MatchRobotsSettings.Default);
    }

    private sealed class Loaded { public MatchClock Clock; }

    private static Vector2[] spots, stands;

    // Every stage, or those named after -lineupStages (reset,1v1,alone,skills,timer,test,home): a quicker look at one.
    private static bool Runs(string stage)
    {
        string only = SessionState.GetString(StagesKey, "");
        return only == "" || only.Split(',').Contains(stage);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        float[][] told = SessionState.GetString(SpotsKey, "").Split(';')
            .Select(s => s.Split(',').Select(n => float.Parse(n, CultureInfo.InvariantCulture)).ToArray()).ToArray();
        spots = told.Select(n => new Vector2(n[0], n[1])).ToArray();
        stands = told.Select(n => new Vector2(n[2], n[3])).ToArray();
        var at = new Loaded { Clock = Object.FindAnyObjectByType<MatchClock>() };

        Doing = "2v2";
        Claim(MatchRobotsSettings.Robots == MatchRobots.TwoVsTwo, $"A player who chose nothing plays 2v2 ({MatchRobotsSettings.Robots})");
        yield return null;
        yield return null;
        PlacedWhereTheToolSays("2v2");
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        FieldHolds("2v2, Match Timer off", Names);
        Claim(AiLevelSettings.Level == AiLevel.Hard, $"A session's AI robots play on Hard, whatever this machine is set to ({AiLevelSettings.Level})");
        PlaysAt("2v2 on Hard", AiDifficulty.Hard);
        AiLevelSettings.Level = AiLevel.Easy;
        foreach (object _ in Hold(0.5f)) yield return null;
        PlaysAt("Easy chosen in the middle of it", AiDifficulty.Hard);
        Claim(MatchClock.Current != null && MatchClock.Current.State == MatchClock.Phase.Off, $"...with no clock running ({MatchClock.Current?.State})");

        if (Runs("reset"))
        {
            Doing = "Reset";
            Button reset = GameObject.Find(MatchHud.ResetButtonName)?.GetComponent<Button>();
            Claim(reset != null, "Fixture: the Reset button");
            if (reset == null) yield break;
            reset.onClick.Invoke();
            foreach (object _ in NewField(at)) yield return null;
            PlacedWhereTheToolSays("Reset");
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("After Reset", Names);
            PlaysAt("After Reset, on Easy", AiDifficulty.Easy);
        }

        if (Runs("1v1"))
        {
            Doing = "1v1";
            MatchRobotsSettings.Robots = MatchRobots.OneVsOne;
            AiLevelSettings.Level = AiLevel.Medium;
            foreach (object _ in PressHome(nameof(HomeScreenController.OnMatchPressed), at)) yield return null;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("1v1", MatchLineup.BlueOneName);
            PlaysAt("1v1 on Medium", AiDifficulty.Medium);
        }

        if (Runs("alone"))
        {
            Doing = "alone";
            MatchRobotsSettings.Robots = MatchRobots.Alone;
            foreach (object _ in PressHome(nameof(HomeScreenController.OnMatchPressed), at)) yield return null;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("Alone");
        }

        if (Runs("skills"))
        {
            Doing = "Skills";
            MatchRobotsSettings.Robots = MatchRobots.TwoVsTwo;
            foreach (object _ in PressHome(nameof(HomeScreenController.OnSkillsPressed), at)) yield return null;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("Skills, with 2v2 chosen");
        }

        if (Runs("timer"))
        {
            Doing = "2v2 on the clock";
            MatchTimerSettings.On = true;
            AiLevelSettings.Level = AiLevel.Medium;
            foreach (object _ in PressHome(nameof(HomeScreenController.OnMatchPressed), at)) yield return null;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("2v2, Match Timer on", Names);
            Claim(MatchClock.Current != null && MatchClock.Current.State == MatchClock.Phase.Autonomous,
                $"...in the autonomous period ({MatchClock.Current?.State})");
            PlaysAt("2v2 on the clock, on Medium", AiDifficulty.Medium);
            MatchTimerSettings.On = false;
        }

        if (Runs("test"))
        {
            Doing = "a field with a test AI robot";
            // sceneLoaded fires with the scene's Awakes run and no Start yet: as for a spawner saved in the scene.
            const string test = AddTestAiRobot.SpawnerName;
            AiLevelSettings.Level = AiLevel.Easy;
            GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
            void AddOne(Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) => AiRobotSpawner.Make(v3, AddTestAiRobot.LightBody(),
                new MatchLineup.Spot { Name = test, Alliance = Alliance.Blue, At = new Vector3(spots[1].x, 1f, spots[1].y), Euler = new Vector3(0f, 180f, 0f) }, scene);
            SceneManager.sceneLoaded += AddOne;
            foreach (object _ in PressHome(nameof(HomeScreenController.OnMatchPressed), at)) yield return null;
            SceneManager.sceneLoaded -= AddOne;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("2v2 on a field with a test AI robot's spawner", test);
            PlaysAt("The test AI robot, with Easy chosen", AiDifficulty.Hard);
        }

        if (Runs("home"))
        {
            Doing = "the AI Difficulty button on Home";
            AiLevelSettings.Level = AiLevel.Hard;
            // Its Start is still to run, so it never asks the network for robots or messages.
            void Offline(Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode) => typeof(HomeScreenController)
                .GetField("uploadConfig", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(Object.FindAnyObjectByType<HomeScreenController>(), null);
            SceneManager.sceneLoaded += Offline;
            SceneManager.LoadScene(System.IO.Path.GetFileNameWithoutExtension(RoboSimPaths.HomeScene));
            for (int i = 0; i < 5; i++) yield return null;
            SceneManager.sceneLoaded -= Offline;
            HomeScreenController home = Object.FindAnyObjectByType<HomeScreenController>();
            Button level = Object.FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .FirstOrDefault(b => b.name == BuildHomeScene.AiLevelButtonName);
            Claim(home != null && level != null, "Fixture: Home, with its AI Difficulty button");
            if (home == null || level == null) yield break;
            TMPro.TMP_Text says = level.GetComponentInChildren<TMPro.TMP_Text>(true);
            Claim(says.text == "AI Difficulty:  Hard", $"Home opens on the level chosen before ('{says.text}')");
            level.onClick.Invoke();
            Claim(says.text == "AI Difficulty:  Easy" && AiLevelSettings.Level == AiLevel.Easy,
                $"...a tap steps it to Easy ('{says.text}', {AiLevelSettings.Level})");
            home.OnMatchPressed();
            foreach (object _ in NewField(at)) yield return null;
            foreach (object _ in Hold(SettleSeconds)) yield return null;
            FieldHolds("2v2 from Home", Names);
            PlaysAt("Easy tapped on Home, then Match", AiDifficulty.Easy);
        }
    }

    // The spawners on the field stand where the Editor's tool put its own, and each robot stands there too.
    private static void PlacedWhereTheToolSays(string when)
    {
        AiRobotSpawner[] all = Spawners();
        float spawnerOff = 0f, robotOff = 0f, lean = 0f;
        for (int i = 0; i < Names.Length; i++)
        {
            AiRobotSpawner s = all.FirstOrDefault(x => x.name == Names[i]);
            if (s == null || s.SpawnedRobot == null) { spawnerOff = robotOff = float.PositiveInfinity; continue; }
            Vector3 asked = new SerializedObject(s).FindProperty("spawnPosition").vector3Value;
            spawnerOff = Mathf.Max(spawnerOff, (new Vector2(asked.x, asked.z) - spots[i]).magnitude);
            Bounds body = PlayRobot.SolidBounds(s.SpawnedRobot);
            robotOff = Mathf.Max(robotOff, (new Vector2(body.center.x, body.center.z) - stands[i]).magnitude);
            lean = Mathf.Max(lean, Vector3.Angle(s.SpawnedRobot.transform.up, v3Up()));
        }
        Claim(spawnerOff <= SpotWithin && robotOff <= StandsWithin && lean <= UprightWithin,
            $"{when}: the three AI robots start where Add Test AI Robots (2v2) puts them: asked {spawnerOff:F3} off at most, " +
            $"standing {robotOff:F2} off where the field's rules put it there, {lean:F1} degrees off upright");
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>();
        Bounds[] boxes = robots.Select(r => PlayRobot.SolidBounds(r.transform.root.gameObject)).ToArray();
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < boxes.Length; i++)
            for (int j = i + 1; j < boxes.Length; j++) nearest = Mathf.Min(nearest, MatchLineup.Apart(boxes[i], boxes[j]));
        Claim(robots.Length == 4 && nearest > 0.5f, $"...no two of the {robots.Length} robots nearer than 0.5 ({nearest:F2})");

        // The start rule, on the robots themselves: the player's, then Names in order.
        GameObject mine = robots.Select(r => r.transform.root.gameObject).FirstOrDefault(r => r.GetComponent<AiRobot>() == null);
        string[] starts = new[] { mine }.Concat(Names.Select(n => all.FirstOrDefault(s => s.name == n)?.SpawnedRobot))
            .Select(r => r != null ? AiTwoVsTwoSessionValidation.StartsIn(PlayRobot.SolidBounds(r)) : "nowhere").ToArray();
        Claim(starts.SequenceEqual(new[] { "West", "South", "East", "North" }),
            $"...each touching its own wall, whole in its own quadrant (player, teammate, blue 1, blue 2: {string.Join("; ", starts)})");
        Note("facing: " + string.Join("; ", robots.Select(r => $"{r.transform.root.name} at {PlayRobot.At(r):F1} drives toward {r.DriveForwardWorld:F2}")));

        static Vector3 v3Up() => AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath).transform.up;
    }

    // The line-up's blue robots play at `blue`, and every other AI robot at its best.
    private static void PlaysAt(string when, AiDifficulty blue)
    {
        AiRobotSpawner[] all = Spawners().Where(s => s.SpawnedRobot != null).OrderBy(s => s.name, StringComparer.Ordinal).ToArray();
        bool Right(AiRobotSpawner s) => AiDifficulty.On(s.SpawnedRobot)
            .Equals(s.name == MatchLineup.BlueOneName || s.name == MatchLineup.BlueTwoName ? blue : new AiDifficulty(1f, 1f, 1f));
        Claim(all.Length > 0 && all.All(Right), $"{when}: blue plays at {blue}, every other AI robot at 1/1/1 (" +
            string.Join(", ", all.Select(s => $"{s.name} {AiDifficulty.On(s.SpawnedRobot)}")) + ")");
    }

    // The field holds the player's robot, and an AI robot for each of `ai` and no other, each playing a whole match.
    private static void FieldHolds(string when, params string[] ai)
    {
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>();
        AiRobot[] marked = Object.FindObjectsByType<AiRobot>(FindObjectsSortMode.None);
        string[] has = Spawners().Where(s => s.SpawnedRobot != null).Select(s => s.name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Claim(robots.Length == ai.Length + 1 && marked.Length == ai.Length && has.SequenceEqual(ai.OrderBy(n => n, StringComparer.Ordinal)),
            $"{when}: {ai.Length + 1} robot(s) on the field, {ai.Length} of them AI ({robots.Length}, {marked.Length}: {string.Join(", ", has)})");

        GameObject[] mine = robots.Select(r => r.transform.root.gameObject).Where(r => r.GetComponent<AiRobot>() == null).ToArray();
        bool onlyMine = Object.FindObjectsByType<ButtonRouter>().All(b => mine.Contains(b.transform.root.gameObject)) &&
                        GameObject.FindGameObjectsWithTag(AiRobot.PlayerTag).All(g => mine.Contains(g.transform.root.gameObject));
        int red = robots.Count(r => RobotAlliance.Of(r) == Alliance.Red), blue = robots.Count(r => RobotAlliance.Of(r) == Alliance.Blue);
        int expectRed = 1 + ai.Count(n => n == MatchLineup.TeammateName);
        Claim(mine.Length == 1 && RobotAlliance.Of(mine[0].transform) == Alliance.Red && onlyMine && red == expectRed && blue == ai.Length + 1 - expectRed,
            $"...one the player's, red, alone with the player's buttons and tag ({mine.Length}; alone {onlyMine}); {red} red and {blue} blue");

        // What each robot is drawn as: the light body's parts and nothing else for the AI's, its own meshes for the player's.
        int lightParts = AddTestAiRobot.LightBody()?.parts.Length ?? 0;
        bool Light(Renderer r) => r.name == RobotLightBody.PartName;
        Renderer[] Drawn(GameObject robot) => robot.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && r.gameObject.activeInHierarchy).ToArray();
        int wearing = marked.Count(r => { Renderer[] d = Drawn(r.gameObject); return lightParts > 0 && d.Length == lightParts && d.All(Light); });
        Renderer[] own = mine.Length == 1 ? Drawn(mine[0]) : Array.Empty<Renderer>();
        Claim(wearing == ai.Length && own.Length > lightParts && !own.Any(Light),
            $"...every AI robot drawn as its light body alone ({wearing} of {ai.Length}, {lightParts} parts), the player's as itself ({own.Length} meshes)");

        MatchPreload[] loads = Object.FindObjectsByType<MatchPreload>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int holding = loads.Count(l => l.Pin != null);
        int playing = marked.Count(r => { AiChooser c = r.GetComponent<AiChooser>(); return c != null && c.State != AiChooser.Phase.Off; });
        Claim(playing == ai.Length && holding == ai.Length + 1,
            $"...every AI robot playing the whole match ({playing} of {ai.Length}), every robot given its preload ({holding} of {ai.Length + 1})");
    }

    private static AiRobotSpawner[] Spawners() => Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None);

    // The Home screen's own button handler, with no Home screen to build: disabled, its Start never runs.
    private static IEnumerable<object> PressHome(string press, Loaded at)
    {
        var host = new GameObject("MatchLineupSessionHome");
        HomeScreenController home = host.AddComponent<HomeScreenController>();
        home.enabled = false;
        typeof(HomeScreenController).GetMethod(press).Invoke(home, null);
        return NewField(at);
    }

    // Until the field has loaded again and its Starts have run.
    private static IEnumerable<object> NewField(Loaded at)
    {
        MatchClock old = at.Clock;
        float from = Time.realtimeSinceStartup;
        while (Time.realtimeSinceStartup - from < LoadSeconds * 4f)
        {
            yield return null;
            MatchClock found = Object.FindAnyObjectByType<MatchClock>();
            if (found == null || found == old) continue;
            at.Clock = found;
            yield return null;
            yield return null;
            yield break;
        }
        Claim(false, "Fixture: the field loaded again");
    }
}
