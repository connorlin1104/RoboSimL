using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// Add Test AI Robots (2v2) (Connor 12-13: "can i have it right now where its a 2v2 match, with 3 ai bots"): a red AI
// teammate beside the player and two blue AI opponents, all three playing whole matches (AddTestAiRobot.AddTwoVsTwo).
//
// EDIT MODE (RunBatchValidate), on both fields: where the tool puts the three.
//   - Three spawners, whatever was there before taken out: red, blue, blue, each playing a whole match and nothing
//     else, each driving the v3.
//   - Every spot clear of anything solid, and the four robots (the player's measured as a v3) RobotGap apart.
//   - The teammate on red's side, the side red's loaders stand on, and the blue two on the other; each alliance's two
//     at least PartnerApart apart; facing as the player does, and the other way.
//   - A crate where the teammate would stand: it is moved to a clear spot near by. A robot standing there: it is
//     moved until the two are RobotGap apart.
//   - Remove Test AI Robot takes all three out.
// A REAL PLAY SESSION (RunBatch), headless, on the FULL field: the four play together for PlaySeconds, the player's
// robot parked where it spawns.
//   - Four robots on the field, two red (the player's and the teammate) and two blue, each AI's chooser playing for
//     its own alliance.
//   - Each AI robot chose a task and drove somewhere.
//   - No AI robot ever blocked a robot of its own alliance (watched every physics step).
//   - No robot tipped over or left the field.
// Notes the score, what each did, and what asking cost each chooser (three of them share every physics step).
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiTwoVsTwoSessionValidation.RunBatchValidate -quit
//   Unity -batchmode -nographics -projectPath . -executeMethod AiTwoVsTwoSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. The Play half has no menu item, on purpose (it exits the editor). Scenes are
// opened and never saved.
[InitializeOnLoad]
public static class AiTwoVsTwoSessionValidation
{
    private const string Name = "AiTwoVsTwoSessionValidation";
    private const string Title = "Validate AI 2v2";

    private const float FacingWithin = 0.5f;  // degrees
    private const float PlaySeconds = 90f;
    private const float DroveAtLeast = 5f;    // units each AI robot travels in the session, at least
    private const float TippedPast = 30f;     // degrees off upright
    private const float OffFieldBy = 0.5f;    // units past the inside of the walls

    // ---- Edit mode -----------------------------------------------------------------------------

    [MenuItem("Tools/RoboSim/Validate/Validate AI 2v2 Spawns", false, 66)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Spots(checks, table, RoboSimPaths.MainScene);
        Spots(checks, table, RoboSimPaths.LiteScene);
        return checks.Report(Title, table.ToString());
    }

    private static void Spots(ValidationUtil.Checks checks, StringBuilder table, string scenePath)
    {
        Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        string field = scene.name;
        AddTestAiRobot.AddFresh(scene, out _);      // one already there, as after Add Test AI Robot
        AddTestAiRobot.AddTwoVsTwo(scene, out _);
        List<AiRobotSpawner> spawners = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        AiRobotSpawner[] all = AllSpawners(scene);
        checks.That(spawners.Count == 3 && all.Length == 3 && spawners.All(all.Contains),
            $"{field}: three spawners after the tool ran twice over a test robot, not {all.Length}");
        checks.That(problems.Count == 0, $"{field}: a robot has no clear spot: {string.Join("; ", problems)}");
        if (spawners.Count != 3) return;

        RobotSpawner player = AddTestAiRobot.FindPlayerSpawner(scene);
        var playerSo = new SerializedObject(player);
        Vector3 playerAt = playerSo.FindProperty("spawnPosition").vector3Value;
        Vector3 playerEuler = playerSo.FindProperty("spawnEuler").vector3Value;
        GameObject v3 = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        Alliance[] expected = { Alliance.Red, Alliance.Blue, Alliance.Blue };
        string[] names = { AddTestAiRobot.TeammateName, AddTestAiRobot.BlueOneName, AddTestAiRobot.BlueTwoName };
        var at = new Vector3[3];
        var euler = new Vector3[3];
        for (int i = 0; i < 3; i++)
        {
            var so = new SerializedObject(spawners[i]);
            at[i] = so.FindProperty("spawnPosition").vector3Value;
            euler[i] = so.FindProperty("spawnEuler").vector3Value;
            var alliance = (Alliance)so.FindProperty("alliance").enumValueIndex;
            string[] on = AddTestAiRobot.Modes.Where(m => so.FindProperty(m).boolValue).ToArray();
            checks.That(spawners[i].name == names[i] && alliance == expected[i],
                $"{field}: robot {i + 1} is '{spawners[i].name}' playing for {alliance}, not '{names[i]}' for {expected[i]}");
            checks.That(on.Length == 1 && on[0] == "playWholeMatch",
                $"{field}: '{spawners[i].name}' plays [{string.Join(", ", on)}], not a whole match alone");
            checks.That(so.FindProperty("prefab").objectReferenceValue == v3, $"{field}: '{spawners[i].name}' does not drive the v3");
            List<string> blockers = AddTestAiRobot.Blockers(v3, at[i], euler[i], player);
            checks.That(blockers.Count == 0, $"{field}: '{spawners[i].name}' would spawn inside {string.Join(", ", blockers)}");
        }
        table.Append($"\n{field}: player at {playerAt.x:F1}, {playerAt.z:F1}; " +
                     string.Join("; ", spawners.Select((s, i) => $"{s.name} at {at[i].x:F1}, {at[i].z:F1} heading {euler[i].y:F0}")));

        // Apart: the four placed footprints, the player's measured as a v3.
        Bounds[] stands = new[] { AddTestAiRobot.PlacedFootprint(v3, playerAt, playerEuler, player) }
            .Concat(at.Select((a, i) => AddTestAiRobot.PlacedFootprint(v3, a, euler[i], player))).ToArray();
        float closest = ClosestPair(stands, out string pair);
        checks.That(closest >= AddTestAiRobot.RobotGap - 0.01f,
            $"{field}: two robots start {closest:F2} apart ({pair}), less than {AddTestAiRobot.RobotGap}");

        // Sides, by red's loaders.
        Physics.SyncTransforms();
        Vector3 centre = PlayRobot.FieldCentre();
        MatchLoaderController[] redLoaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None)
            .Where(l => l.Alliance == Alliance.Red).ToArray();
        checks.That(redLoaders.Length > 0, $"{field}: no red loader to tell red's side by");
        if (redLoaders.Length > 0)
        {
            // By where each hands out its load: a field part's own transform sits at the field FBX's origin.
            Vector3 redWay = redLoaders.Aggregate(Vector3.zero, (s, l) => s + (l.SpawnAnchor != null ? l.SpawnAnchor.position : l.transform.position))
                             / redLoaders.Length - centre;
            redWay.y = 0f;
            float Side(Vector3 p) => Vector3.Dot(p - centre, redWay);
            checks.That(Side(playerAt) > 0f && Side(at[0]) > 0f && Side(at[1]) < 0f && Side(at[2]) < 0f,
                $"{field}: sides by red's loaders: player {Side(playerAt):F1}, teammate {Side(at[0]):F1} (both > 0), " +
                $"blue {Side(at[1]):F1} and {Side(at[2]):F1} (both < 0)");
        }
        float mates = Flat(playerAt - at[0]).magnitude, blues = Flat(at[1] - at[2]).magnitude;
        checks.That(mates >= AddTestAiRobot.PartnerApart && blues >= AddTestAiRobot.PartnerApart,
            $"{field}: an alliance starts bunched: red {mates:F1} apart, blue {blues:F1} apart (at least {AddTestAiRobot.PartnerApart}); the middle " +
            $"{centre.x:F1}, {centre.z:F1}, the player {playerAt.x:F1}, {playerAt.z:F1}, the three " +
            string.Join("; ", at.Select(a => $"{a.x:F1}, {a.z:F1}")));
        float redFacing = Mathf.Abs(Mathf.DeltaAngle(euler[0].y, playerEuler.y));
        float blueFacing = Mathf.Max(Mathf.Abs(Mathf.DeltaAngle(euler[1].y, playerEuler.y + 180f)),
            Mathf.Abs(Mathf.DeltaAngle(euler[2].y, playerEuler.y + 180f)));
        checks.That(redFacing <= FacingWithin && blueFacing <= FacingWithin,
            $"{field}: facing: the teammate {redFacing:F1} degrees off the player's heading, the blue two {blueFacing:F1} off its reverse");

        // A crate where the teammate stands: moved to a clear spot near by.
        GameObject crate = ValidationUtil.MakeBox(null, "AiTwoVsTwo Crate", new Vector3(at[0].x, 1.5f, at[0].z), new Vector3(3f, 3f, 3f));
        try
        {
            Physics.SyncTransforms();
            List<AiRobotSpawner> moved = AddTestAiRobot.AddTwoVsTwo(scene, out List<string> crateProblems);
            Vector3 mateAt = new SerializedObject(moved[0]).FindProperty("spawnPosition").vector3Value;
            List<string> blockers = AddTestAiRobot.Blockers(v3, mateAt, euler[0], player);
            float shifted = Flat(mateAt - at[0]).magnitude;
            checks.That(crateProblems.Count == 0 && blockers.Count == 0 && shifted > 0.1f && shifted <= AddTestAiRobot.SearchReach * Mathf.Sqrt(2f) + 0.01f,
                $"{field}: a crate on the teammate's spot: moved {shifted:F1} to {mateAt.x:F1}, {mateAt.z:F1}, inside " +
                $"[{string.Join(", ", blockers)}] ({string.Join("; ", crateProblems)})");
            table.Append($"\n{field}: a crate on the teammate's spot moved it {shifted:F1}");
        }
        finally
        {
            Object.DestroyImmediate(crate);
            Physics.SyncTransforms();
        }

        // A robot already standing on the spot asked for: the spot moves until the two are RobotGap apart.
        Bounds there = AddTestAiRobot.PlacedFootprint(v3, at[0], euler[0], player);
        Vector3 spot = AddTestAiRobot.ClearSpot(v3, at[0], euler[0], player, new List<Bounds> { there }, out Bounds stood, out string clash);
        float gap = AddTestAiRobot.Apart(there, stood);
        checks.That(clash == null && gap >= AddTestAiRobot.RobotGap - 0.01f && AddTestAiRobot.Blockers(v3, spot, euler[0], player).Count == 0,
            $"{field}: a robot on the teammate's spot: moved to {spot.x:F1}, {spot.z:F1}, {gap:F2} from it (at least {AddTestAiRobot.RobotGap}; {clash})");
        table.Append($"\n{field}: a robot on the teammate's spot moved it {Flat(spot - at[0]).magnitude:F1}, {gap:F2} clear");

        int removed = AddTestAiRobot.Remove(scene);
        checks.That(removed == 3 && AllSpawners(scene).Length == 0, $"{field}: Remove Test AI Robot took out {removed}, not all three");
    }

    private static AiRobotSpawner[] AllSpawners(Scene scene) =>
        scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AiRobotSpawner>(true)).ToArray();

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // The two footprints nearest each other, edge to edge (0 = the player's, then the three AI robots').
    private static float ClosestPair(Bounds[] stands, out string pair)
    {
        float closest = float.PositiveInfinity;
        pair = "";
        for (int i = 0; i < stands.Length; i++)
            for (int j = i + 1; j < stands.Length; j++)
            {
                float apart = AddTestAiRobot.Apart(stands[i], stands[j]);
                if (apart >= closest) continue;
                closest = apart;
                pair = $"{(i == 0 ? "player" : "AI " + i)} and AI {j}";
            }
        return closest;
    }

    // ---- The Play session ----------------------------------------------------------------------

    static AiTwoVsTwoSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 2700);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true);
    }

    // One AI robot as the session watches it.
    private sealed class Ai
    {
        public string Name;
        public Alliance Alliance;
        public GameObject Robot;
        public AiChooser Chooser;
        public AiBlockTask Block;
        public AiGoalTask Goal;
        public AiToggleTask Toggle;
        public float Travelled;
        public Vector2 Was;
        public bool Chose;
        public int Noted;
    }

    // One robot, AI or not, for the tipping and the field.
    private sealed class Body
    {
        public string Name;
        public Transform Root;
        public Vector3 LocalUp;     // the robot's own axis that pointed up once it had landed
    }

    // Is `piece` in any of `robot`'s intakes?
    private static bool HoldsAnywhere(GameObject robot, Rigidbody piece)
    {
        if (piece == null) return false;
        var held = new List<Rigidbody>();
        foreach (IntakePull intake in robot.GetComponentsInChildren<IntakePull>())
        {
            held.Clear();
            intake.HeldPieces(held);
            if (held.Contains(piece)) return true;
        }
        return false;
    }

    // Reads each robot's preload once MatchPreload has run (it switches itself off): "" when right.
    private static void SeePreloads(Dictionary<GameObject, string> seen)
    {
        foreach (RobotAlliance r in Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (seen.ContainsKey(r.gameObject)) continue;
            MatchPreload p = r.GetComponent<MatchPreload>();
            if (p == null || p.enabled) continue;
            seen[r.gameObject] = PreloadProblem(r, p);
        }
    }

    private static string PreloadProblem(RobotAlliance r, MatchPreload p)
    {
        if (p.Pin == null) return $"no pin ({p.Why})";
        IntakePull floor = AiPickup.FloorIntake(r.gameObject);
        var held = new List<Rigidbody>();
        floor.HeldPieces(held);
        if (held.Count != 1 || held[0] != p.Pin)
            return $"its floor intake holds {held.Count} ({string.Join(", ", held.Select(h => h.name))}), not its pin alone";
        PieceHalves.Look colour = r.Alliance == Alliance.Red ? PieceHalves.Look.Red : PieceHalves.Look.Blue;
        Vector3 away = (p.Pin.worldCenterOfMass - floor.MouthCentre).normalized;
        if (!PieceHalves.TryRead(p.Pin, away, out PieceHalves.Look near, out PieceHalves.Look far)) return "its halves cannot be read";
        if (near != colour || far != PieceHalves.Look.Yellow) return $"its {near} half toward the mouth and its {far} half away (wanted {colour}, then yellow)";
        float off = Vector3.Angle(GoalStack.StandingAxis(p.Pin, floor.SlotUp(0)), floor.SlotUp(0));
        return off <= 10f ? "" : $"{off:F0} degrees off the line of the intake's slots";
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        // Each robot's preload, read the step it is given (MatchPreload gives it on the robot's first physics step):
        // "" when it is right.
        var preloads = new Dictionary<GameObject, string>();
        EachStep(() => SeePreloads(preloads));
        foreach (object _ in Hold(Rest)) yield return null;
        StopEachStep();

        // --- Who is on the field ------------------------------------------------------------------
        Doing = "the field";
        var ais = new List<Ai>();
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None).OrderBy(s => s.name))
        {
            if (s.SpawnedRobot == null) continue;
            GameObject r = s.SpawnedRobot;
            ais.Add(new Ai
            {
                Name = s.name, Alliance = RobotAlliance.Of(r.transform), Robot = r, Chooser = r.GetComponent<AiChooser>(),
                Block = r.GetComponent<AiBlockTask>(), Goal = r.GetComponent<AiGoalTask>(), Toggle = r.GetComponent<AiToggleTask>(),
                Was = Flat(r.transform.position),
            });
        }
        RobotAlliance[] robots = Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None);
        int red = robots.Count(r => r.Alliance == Alliance.Red), blue = robots.Count(r => r.Alliance == Alliance.Blue);
        bool playerRed = robots.Any(r => r.Alliance == Alliance.Red && ais.All(a => a.Robot != r.gameObject));
        Claim(ais.Count == 3 && robots.Length == 4 && red == 2 && blue == 2 && playerRed &&
              ais.Count(a => a.Alliance == Alliance.Red) == 1,
            $"four robots on the field: {robots.Length} ({red} red, {blue} blue), the player's red ({playerRed}), and three AI robots: " +
            string.Join(", ", ais.Select(a => $"{a.Name} {a.Alliance}")));
        Claim(ais.Count == 3 && ais.All(a => a.Chooser != null && a.Chooser.State == AiChooser.Phase.Choosing &&
                                             a.Chooser.Log.Any(l => l.Contains("playing the match for " + a.Alliance))),
            "each AI robot's chooser is playing the match for its own alliance: " +
            string.Join("; ", ais.Select(a => $"{a.Name} {(a.Chooser != null ? a.Chooser.State + " " + a.Chooser.Log.FirstOrDefault() : "no chooser")}")));
        string preloadWrong = string.Join("; ", robots.Select(r => (r, why: preloads.TryGetValue(r.gameObject, out string w) ? w : "never given"))
                                                        .Where(x => x.why != "").Select(x => $"{x.r.name}: {x.why}"));
        Claim(preloadWrong == "",
            $"each of the {robots.Length} robots started holding its alliance's pin alone in its floor intake, lying along the slots, yellow end " +
            $"away from the mouth{(preloadWrong == "" ? "" : ": " + preloadWrong)}");
        if (ais.Count != 3 || ais.Any(a => a.Chooser == null)) yield break;
        GameObject player = robots.First(r => ais.All(a => a.Robot != r.gameObject)).gameObject;
        Rigidbody playerPin = player.GetComponent<MatchPreload>()?.Pin;
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        var preloadCounted = new Dictionary<Ai, float>();
        float nextLook = 0f;

        var bodies = robots.Select(r => new Body
        {
            Name = ais.FirstOrDefault(a => a.Robot == r.gameObject)?.Name ?? "the player's robot",
            Root = r.transform,
            LocalUp = Quaternion.Inverse(r.transform.rotation) * Vector3.up,
        }).ToList();
        Physics.SyncTransforms();
        bool walls = RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);

        // --- Play ---------------------------------------------------------------------------------------
        Doing = "playing";
        string ownBlocked = "", tipped = "", offField = "";
        float worstTilt = 0f;
        EachStep(() =>
        {
            foreach (Ai a in ais)
            {
                if (a.Chooser.Doing >= 0) a.Chose = true;
                Vector2 now = Flat(a.Robot.transform.position);
                a.Travelled += (now - a.Was).magnitude;
                a.Was = now;
                GameObject target = a.Block != null ? a.Block.Opponent : null;
                if (target != null && ownBlocked == "" && RobotAlliance.Of(target.transform) == a.Alliance)
                    ownBlocked = $"{Time.time:F1} s: {a.Name} ({a.Alliance}) blocking {target.name} ({RobotAlliance.Of(target.transform)})";
            }
            if (Time.time >= nextLook)
            {
                nextLook = Time.time + 0.25f;
                foreach (Ai a in ais)
                {
                    Rigidbody pin = a.Robot.GetComponent<MatchPreload>()?.Pin;
                    if (pin != null && !preloadCounted.ContainsKey(a) && goals.Any(g => g.IsSeated(pin))) preloadCounted[a] = Time.time;
                }
            }
            foreach (Body b in bodies)
            {
                float tilt = Vector3.Angle(b.Root.rotation * b.LocalUp, Vector3.up);
                worstTilt = Mathf.Max(worstTilt, tilt);
                if (tilt > TippedPast && tipped == "") tipped = $"{Time.time:F1} s: {b.Name} {tilt:F0} degrees off upright";
                Vector3 p = b.Root.position;
                if (walls && offField == "" && (p.x < minX - OffFieldBy || p.x > maxX + OffFieldBy || p.z < minZ - OffFieldBy || p.z > maxZ + OffFieldBy))
                    offField = $"{Time.time:F1} s: {b.Name} at {p.x:F1}, {p.z:F1}";
            }
        });
        float started = Time.time;
        while (Time.time - started < PlaySeconds)
        {
            foreach (Ai a in ais)
                for (; a.Noted < a.Chooser.Log.Count; a.Noted++) Note($"{a.Name}: {a.Chooser.Log[a.Noted]}");
            yield return null;
        }
        StopEachStep();

        Claim(ais.All(a => a.Chose && a.Travelled >= DroveAtLeast),
            $"each AI robot chose a task and drove at least {DroveAtLeast} units in {PlaySeconds} s: " +
            string.Join("; ", ais.Select(a => $"{a.Name} {(a.Chose ? "chose" : "never chose")}, {a.Travelled:F1} units")));
        Claim(ownBlocked == "", $"no AI robot blocked a robot of its own alliance ({(ownBlocked == "" ? "none did" : ownBlocked)})");
        // Scoring the preload is a choice, not a must: v3 lands it yellow end up with its alliance half hidden in the goal
        // (SC3), and a yellow half is worth 10 only to the alliance whose colour that quadrant's Toggle shows (SC5), so at
        // the start it is worth 0 and turning a Toggle comes first. What must hold: each AI robot prices the pin it holds
        // from its first choice, and never loses it: at the end it still holds it, or a goal counts it.
        string notPriced = string.Join("; ", ais.Where(a => !(a.Chooser.Log.FirstOrDefault(l => l.Contains("Offers:")) ?? "").Contains("it holds"))
                                                .Select(a => $"{a.Name}: {a.Chooser.Log.FirstOrDefault(l => l.Contains("Offers:")) ?? "no choice"}"));
        Claim(notPriced == "", $"each AI robot's first choice priced scoring the pin it holds{(notPriced == "" ? "" : ": " + notPriced)}");
        string lost = string.Join("; ", ais.Where(a => !preloadCounted.ContainsKey(a) && !HoldsAnywhere(a.Robot, a.Robot.GetComponent<MatchPreload>()?.Pin))
                                           .Select(a => $"{a.Name}: its {a.Robot.GetComponent<MatchPreload>()?.Pin?.name ?? "pin"} is neither held nor counted"));
        Claim(lost == "",
            "no AI robot lost its preload: " + string.Join("; ", ais.Select(a => preloadCounted.TryGetValue(a, out float t)
                ? $"{a.Name} scored it at {t - started:F1} s" : $"{a.Name} {(HoldsAnywhere(a.Robot, a.Robot.GetComponent<MatchPreload>()?.Pin) ? "still holds it" : "LOST it")}")));
        var playerHeld = new List<Rigidbody>();
        AiPickup.FloorIntake(player)?.HeldPieces(playerHeld);
        Claim(playerPin != null && playerHeld.Contains(playerPin),
            $"the player's robot, left alone, still holds its pin at the end (it holds: {string.Join(", ", playerHeld.Select(h => h.name))})");
        Claim(tipped == "" && offField == "",
            $"no robot tipped over or left the field (the most any tilted: {worstTilt:F0} degrees; {tipped}{(tipped != "" && offField != "" ? "; " : "")}{offField})");

        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        foreach (Ai a in ais)
        {
            IReadOnlyList<AiChooser.Switch> switches = a.Chooser.Switches;
            Note($"{a.Name}: {a.Goal?.Scores ?? 0} scored by the goal task, {a.Toggle?.Strikes ?? 0} Toggle strikes; tasks: " +
                 string.Join(", ", switches.Select(s => $"{s.Time - started:F0} s {(s.To >= 0 ? AiChooser.TaskNames[s.To] : "none")}")) +
                 $"; asking {a.Chooser.Prices} prices, {a.Chooser.TotalPriceMs / Mathf.Max(a.Chooser.Prices, 1):F1} ms on average, " +
                 $"the longest step {a.Chooser.LongestStepMs:F1} ms");
        }
        if (board != null) Note($"score: red {board.Red}, blue {board.Blue}");
    }
}
