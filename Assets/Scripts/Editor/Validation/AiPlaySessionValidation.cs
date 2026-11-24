using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// A REAL Play session, headless: the player's robot and the test AI robot on the lite field, the
// player's driven through a virtual gamepad and the AI's through SetManualInput, with slice 1a of
// Docs/Autonomous-Opponents.md checked on what the two robots actually did.
//
// AiInputIsolationValidation makes the same claims structurally, in edit mode, where nothing wakes.
// This is the half it cannot reach — the acceptance test from the plan, run rather than argued:
//
//   - the player drives, turns and presses every button, and the AI robot does not move;
//   - code drives the AI robot, and the player's does not move;
//   - Reverse Drive flips the player's stick and leaves the AI robot's command alone;
//   - the AI robot is destroyed, and the player still has their controls.
//
// And then THE CONTROL: the same thing with a second robot that was NOT cut. It drives off with the
// player's stick, and destroying it switches the player's controls off. Those two are what the cut
// exists to prevent, so if either stops being true this session has stopped showing anything.
//
// HOW IT RUNS. Batch mode can enter Play; what it has no use for is -quit, which would end the
// editor before the session starts. So this is run WITHOUT -quit and exits the editor itself:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPlaySessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, plus anything logged along the way
//
// Exit code 0 only if every claim held. About 90 s. There is deliberately NO menu item: the last
// thing this does is EditorApplication.Exit, which from a menu would close the editor on whatever
// was unsaved.
//
// Entering Play reloads the domain, which drops every static and every EditorApplication.update
// hook. The fact that a session is under way lives in SessionState, the static constructor re-hooks
// on the way back up, and the steps are built after the reload, in Play.
//
// Sets the selected robot and the Reverse Drive pref for the session and puts both back. The field
// scene is opened and never saved.
[InitializeOnLoad]
public static class AiPlaySessionValidation
{
    private const string Prefix = "AiPlaySessionValidation.";
    private const string RunningKey = Prefix + "Running";
    private const string StartKey = Prefix + "Start";
    private const string OutKey = Prefix + "Out";
    private const string SpotXKey = Prefix + "SpotX";
    private const string SpotZKey = Prefix + "SpotZ";
    private const string ModelKey = Prefix + "Model";
    private const string HadModelKey = Prefix + "HadModel";
    private const string ReverseKey = Prefix + "Reverse";
    private const string HadReverseKey = Prefix + "HadReverse";

    // Wall-clock budget for the whole session. It is waiting on game time, and under memory
    // pressure this machine's frames have taken seconds each.
    private const double TimeoutSeconds = 360;

    private const float Push = 0.5f;        // seconds a stick or a command is held
    private const float Rest = 2.5f;        // seconds given to roll out and stop afterwards
    private const float Press = 0.4f;       // seconds a button is held, and then released
    private const float Moved = 0.5f;       // world units that count as "it drove"
    private const float Still = 0.1f;       // world units that still count as "it did not"
    private const float JointMoved = 0.02f; // joint travel (rad, or units on a slide) that counts as a mechanism moving
    private const float WheelsTurned = 1f;  // rad of wheel travel that counts as "the stick reached the drive"
    // What a robot that is NOT being driven may still show, over a whole window. Neither is zero,
    // because a parked robot is not perfectly still: a wheel carrying little of the weight creeps
    // round under the parking hold (0.04 rad in 10 s on one run, 0.04 in 3 s on another, with the
    // chassis going nowhere), so "its joints did not move at all" fails on a robot nobody touched.
    // Both sit far under what a real input does — a half-second push turns the wheels 15 rad, one
    // button press moves a mechanism 0.5 to 4.
    private const float WheelCreep = 0.3f;
    private const float MechanismCreep = 0.1f;

    private static IEnumerator routine;
    private static readonly List<string> lines = new List<string>();
    private static readonly List<string> problems = new List<string>();
    private static int claims;
    private static string stage = "starting";
    private static Gamepad pad;

    static AiPlaySessionValidation()
    {
        if (!SessionState.GetBool(RunningKey, false)) return;
        EditorApplication.update += Tick;
        Application.logMessageReceived += OnLog;
    }

    public static void RunBatch()
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException(
                "AiPlaySessionValidation ends by exiting the editor, so it only runs in batch mode " +
                "(see the usage in its header).");

        string[] args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "-aiPlayOut");
        SessionState.SetString(OutKey, at >= 0 && at + 1 < args.Length ? args[at + 1] : string.Empty);

        // The player drives the robot the AI drives, so "every button" has mechanisms to move.
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        RobotModelCatalog.Entry entry = catalog != null && prefab != null
            ? catalog.models.FirstOrDefault(e => e != null && e.prefab == prefab)
            : null;
        if (entry == null)
            throw new InvalidOperationException(
                $"The catalog has no entry for {AddTestAiRobot.AiPrefabPath}, so the player cannot be given that robot.");

        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.LiteScene, OpenSceneMode.Single);
        AiRobotSpawner spawner = AddTestAiRobot.Add(scene, out _, out List<string> blockers);
        if (blockers.Count > 0)
            throw new InvalidOperationException(
                "The test AI robot's spot is not clear: it would spawn inside " + string.Join(", ", blockers));

        // Where the AI robot is going to stand, worked out here because the tool that knows is an
        // editor tool and the session reads it back in Play.
        var so = new SerializedObject(spawner);
        Bounds stands = AddTestAiRobot.PlacedFootprint(prefab, so.FindProperty("spawnPosition").vector3Value,
            so.FindProperty("spawnEuler").vector3Value, AddTestAiRobot.FindPlayerSpawner(scene));
        SessionState.SetFloat(SpotXKey, stands.center.x);
        SessionState.SetFloat(SpotZKey, stands.center.z);

        SessionState.SetBool(HadModelKey, PlayerPrefs.HasKey(RobotModelCatalog.SelectedModelPrefKey));
        SessionState.SetString(ModelKey, PlayerPrefs.GetString(RobotModelCatalog.SelectedModelPrefKey, string.Empty));
        SessionState.SetBool(HadReverseKey, PlayerPrefs.HasKey(ReverseDriveSettings.ReversedPrefKey));
        SessionState.SetInt(ReverseKey, PlayerPrefs.GetInt(ReverseDriveSettings.ReversedPrefKey, 0));
        PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, entry.id);
        PlayerPrefs.SetInt(ReverseDriveSettings.ReversedPrefKey, 0);
        PlayerPrefs.Save();

        SessionState.SetBool(RunningKey, true);
        SessionState.SetFloat(StartKey, (float)EditorApplication.timeSinceStartup);
        // Hooked here as well as in the static constructor: with domain reload switched off in the
        // Enter Play Mode options, that constructor never runs again.
        EditorApplication.update += Tick;
        Application.logMessageReceived += OnLog;
        EditorApplication.EnterPlaymode();
    }

    // --- The harness ---------------------------------------------------------------------------

    private static void Tick()
    {
        if (EditorApplication.timeSinceStartup - SessionState.GetFloat(StartKey, 0f) > TimeoutSeconds)
        {
            problems.Add($"timed out during '{stage}'");
            Finish();
            return;
        }
        if (!EditorApplication.isPlaying) return; // still on the way in
        if (routine == null) routine = Session();
        try
        {
            if (!routine.MoveNext()) Finish();
        }
        catch (Exception e)
        {
            problems.Add($"the session threw during '{stage}': {e}");
            Finish();
        }
    }

    // An exception anywhere in the game during the session fails it. Errors and warnings are kept
    // for the output file and not judged: what matters about them is which stage they came from.
    private static void OnLog(string message, string stackTrace, LogType type)
    {
        if (message.StartsWith("PLAY", StringComparison.Ordinal)) return;
        if (type == LogType.Exception)
        {
            problems.Add($"an exception during '{stage}': {message}");
            lines.Add($"EXCEPTION during '{stage}': {message}\n{stackTrace}");
        }
        else if (type == LogType.Error || type == LogType.Assert) lines.Add($"error during '{stage}': {message}");
        else if (type == LogType.Warning) lines.Add($"warning during '{stage}': {message}");
    }

    private static void Finish()
    {
        EditorApplication.update -= Tick;
        SessionState.EraseBool(RunningKey);

        if (SessionState.GetBool(HadModelKey, false))
            PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, SessionState.GetString(ModelKey, string.Empty));
        else PlayerPrefs.DeleteKey(RobotModelCatalog.SelectedModelPrefKey);
        if (SessionState.GetBool(HadReverseKey, false))
            PlayerPrefs.SetInt(ReverseDriveSettings.ReversedPrefKey, SessionState.GetInt(ReverseKey, 0));
        else PlayerPrefs.DeleteKey(ReverseDriveSettings.ReversedPrefKey);
        PlayerPrefs.Save();

        string verdict = problems.Count == 0
            ? $"PLAY RESULT: PASSED ({claims} claims)"
            : $"PLAY RESULT: FAILED ({problems.Count} of {claims} claims)\n  " + string.Join("\n  ", problems);
        lines.Add(verdict);
        Debug.Log(verdict);

        string outPath = SessionState.GetString(OutKey, string.Empty);
        if (!string.IsNullOrEmpty(outPath)) File.WriteAllLines(outPath, lines);
        EditorApplication.Exit(problems.Count == 0 ? 0 : 1);
    }

    private static void Claim(bool holds, string what)
    {
        claims++;
        lines.Add((holds ? "ok    " : "FAIL  ") + what);
        Debug.Log("PLAY " + (holds ? "ok: " : "FAIL: ") + what);
        if (!holds) problems.Add(what);
    }

    private static void Note(string what)
    {
        lines.Add("note  " + what);
        Debug.Log("PLAY note: " + what);
    }

    // Waits out `seconds` of GAME time, one editor update at a time, doing `each` on every one — a
    // held stick is re-sent every frame rather than trusted to still be held.
    private static IEnumerable Hold(float seconds, Action each = null)
    {
        float until = Time.time + seconds;
        while (Time.time < until)
        {
            each?.Invoke();
            yield return null;
        }
    }

    private static void Sticks(float throttle, float turn) =>
        InputSystem.QueueStateEvent(pad,
            new GamepadState { leftStick = new Vector2(0f, throttle), rightStick = new Vector2(turn, 0f) });

    // --- Measuring -----------------------------------------------------------------------------

    private static Vector3 At(RobotMotorController robot) => robot.transform.position;

    private static float Planar(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return d.magnitude;
    }

    // Signed distance travelled along `direction`, on the floor.
    private static float Along(Vector3 from, Vector3 to, Vector3 direction)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return Vector3.Dot(d, direction.normalized);
    }

    // +1 or -1: the throttle that drives this robot towards the middle of the field, where the room is.
    private static float Inward(RobotMotorController robot, Vector3 fieldCentre)
    {
        Vector3 to = fieldCentre - At(robot);
        to.y = 0f;
        return Vector3.Dot(robot.DriveForwardWorld, to) >= 0f ? 1f : -1f;
    }

    private enum Which { All, Wheels, Mechanisms }

    private static ArticulationBody[] Bodies(RobotMotorController robot, Which which)
    {
        var wheels = new HashSet<ArticulationBody>(robot.leftWheels.Concat(robot.rightWheels));
        return robot.GetComponentsInChildren<ArticulationBody>()
            .Where(b => b.dofCount > 0 && (which == Which.All || wheels.Contains(b) == (which == Which.Wheels)))
            .ToArray();
    }

    // A robot at one moment, to be asked later how far it and the furthest of its joints have gone.
    private sealed class Snapshot
    {
        private readonly RobotMotorController robot;
        private readonly ArticulationBody[] bodies;
        private readonly HashSet<ArticulationBody> wheels;
        private readonly float[] joints;
        private readonly float time;

        public Snapshot(RobotMotorController robot)
        {
            this.robot = robot;
            bodies = Bodies(robot, Which.All);
            wheels = new HashSet<ArticulationBody>(Bodies(robot, Which.Wheels));
            joints = bodies.Select(b => b.jointPosition[0]).ToArray();
            From = At(robot);
            time = Time.time;
        }

        public Vector3 From { get; }
        public float Seconds => Time.time - time;
        public float Distance => Planar(From, At(robot));

        public float JointTravel(Which which, out string joint)
        {
            float most = 0f;
            joint = "none";
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i] == null) continue;
                if (which != Which.All && wheels.Contains(bodies[i]) != (which == Which.Wheels)) continue;
                float travel = Mathf.Abs(bodies[i].jointPosition[0] - joints[i]);
                if (travel <= most) continue;
                most = travel;
                joint = bodies[i].name;
            }
            return most;
        }

        // "It was not driven": the chassis is where it was and the wheels have done no more than creep.
        public bool DriveStayedPut(out string detail)
        {
            float wheel = JointTravel(Which.Wheels, out string wheelName);
            detail = $"{Distance:F3} units in {Seconds:F1} s, most wheel travel {wheel:F3} rad on '{wheelName}'";
            return Distance < Still && wheel < WheelCreep;
        }

        // "Nothing on it moved": that, and no mechanism joint went anywhere either.
        public bool StayedPut(out string detail)
        {
            bool drive = DriveStayedPut(out detail);
            float mechanism = JointTravel(Which.Mechanisms, out string mechanismName);
            detail += $", most mechanism travel {mechanism:F3} on '{mechanismName}'";
            return drive && mechanism < MechanismCreep;
        }
    }

    // --- The session ---------------------------------------------------------------------------

    private static IEnumerator Session()
    {
        // Three precautions against the session being treated as a game nobody is looking at. This
        // project has Run In Background off, and in the windowed editor that stops the game the moment
        // Unity is not the front app. A batch editor has no window and no Game view to hold focus at
        // all, and the Input System can discard device input that arrives without it.
        Application.runInBackground = true;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode =
            InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        // The robot's actions bind <Gamepad> paths with no control scheme, so any pad drives them —
        // the same way the on-screen controls' own virtual pad does.
        pad = InputSystem.AddDevice<Gamepad>("AiPlaySessionPad");

        stage = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        // --- Who is on the field -------------------------------------------------------------
        stage = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        RobotMotorController ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        Claim(robots.Length == 2 && ai != null && player != null,
            $"two robots are on the field, the player's and an AI one (found {robots.Length})");
        if (ai == null || player == null) yield break;

        Vector3 fieldCentre = FieldCentre();
        Note($"player '{player.name}' at {At(player)} driving along {player.DriveForwardWorld}; " +
             $"AI '{ai.name}' at {At(ai)} driving along {ai.DriveForwardWorld}; field centre {fieldCentre}");

        var spot = new Vector3(SessionState.GetFloat(SpotXKey, 0f), 0f, SessionState.GetFloat(SpotZKey, 0f));
        RobotSpawner.TryGetWorldFootprint(ai.gameObject, out Bounds aiStands);
        Claim(Planar(spot, aiStands.center) < 0.5f,
            $"the AI robot stands where Add Test AI Robot said it would ({Planar(spot, aiStands.center):F2} units off)");
        float aiLean = Vector3.Angle(ai.transform.up, Vector3.up), playerLean = Vector3.Angle(player.transform.up, Vector3.up);
        Claim(aiLean < 10f && playerLean < 10f, $"both robots are upright (AI {aiLean:F1}, player {playerLean:F1} degrees off vertical)");
        AiRobotSpawner aiSpawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        Claim(aiSpawner != null && aiSpawner.SpawnedRobot == ai.gameObject, "the AI robot is the one AiRobotSpawner reports");

        GameObject tagged = GameObject.FindGameObjectWithTag(AiRobot.PlayerTag);
        Claim(tagged != null && tagged.GetComponentInParent<RobotMotorController>() == player &&
              ai.GetComponentsInChildren<Transform>(true).All(t => !t.CompareTag(AiRobot.PlayerTag)),
            "'the robot' by tag, which is how the follow camera and the match loaders find one, is the player's — nothing on the AI robot carries the tag");
        Claim(ai.leftJoystickAction == null && ai.rightJoystickAction == null &&
              ai.GetComponentInChildren<ButtonRouter>(true) == null,
            "the AI robot woke with no stick actions and no ButtonRouter");
        ButtonRouter router = player.GetComponentInChildren<ButtonRouter>(true);
        Claim(player.leftJoystickAction.action.enabled && player.rightJoystickAction.action.enabled &&
              router != null && router.buttonActions.All(r => r != null && r.action.enabled),
            "the player's stick and button actions are enabled with an AI robot on the field");
        if (router == null) yield break;

        // --- The player drives; the AI robot must not ----------------------------------------
        stage = "the player drives";
        float inward = Inward(player, fieldCentre);
        Vector3 pushed = player.DriveForwardWorld * inward;
        var playerWas = new Snapshot(player);
        var aiWas = new Snapshot(ai);
        foreach (object _ in Hold(Push, () => Sticks(inward, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        float drove = Along(playerWas.From, At(player), pushed);
        Claim(drove > Moved, $"the stick drives the player's robot ({drove:F2} units the way it was pushed)");
        Claim(aiWas.StayedPut(out string detail), $"...and the AI robot does not move ({detail})");

        stage = "the player turns";
        aiWas = new Snapshot(ai);
        float heading = player.transform.eulerAngles.y;
        foreach (object _ in Hold(Push, () => Sticks(0f, 1f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        float turned = Mathf.Abs(Mathf.DeltaAngle(heading, player.transform.eulerAngles.y));
        Claim(turned > 10f, $"the turn stick turns the player's robot ({turned:F0} degrees)");
        Claim(aiWas.StayedPut(out detail), $"...and the AI robot does not move ({detail})");

        // --- Every button, one at a time -----------------------------------------------------
        // One at a time because two buttons on the same motor cancel: held together, every pair
        // would read as "nothing happened" on the player's robot and prove nothing about the AI's.
        stage = "the buttons";
        var presses = new (string name, GamepadState state)[]
        {
            ("L1", new GamepadState(GamepadButton.LeftShoulder)), ("L2", new GamepadState { leftTrigger = 1f }),
            ("R1", new GamepadState(GamepadButton.RightShoulder)), ("R2", new GamepadState { rightTrigger = 1f }),
            ("Up", new GamepadState(GamepadButton.DpadUp)), ("Down", new GamepadState(GamepadButton.DpadDown)),
            ("Left", new GamepadState(GamepadButton.DpadLeft)), ("Right", new GamepadState(GamepadButton.DpadRight)),
            ("X", new GamepadState(GamepadButton.North)), ("B", new GamepadState(GamepadButton.East)),
            ("A", new GamepadState(GamepadButton.South)), ("Y", new GamepadState(GamepadButton.West)),
        };
        aiWas = new Snapshot(ai);
        var worked = new List<string>();
        foreach ((string name, GamepadState state) in presses)
        {
            var mechanismsWere = new Snapshot(player);
            GamepadState held = state;
            foreach (object _ in Hold(Press, () => InputSystem.QueueStateEvent(pad, held))) yield return null;
            foreach (object _ in Hold(Press, () => InputSystem.QueueStateEvent(pad, new GamepadState()))) yield return null;
            float travel = mechanismsWere.JointTravel(Which.Mechanisms, out string joint);
            if (travel > JointMoved) worked.Add($"{name}: '{joint}' {travel:F2}");
        }
        // "During", not "because of": a motor latched on by one press is still turning through the next.
        Claim(worked.Count > 0,
            $"the buttons move the player's mechanisms (a joint moved during {worked.Count} of {presses.Length} presses — {string.Join(", ", worked)})");
        Claim(aiWas.StayedPut(out detail), $"...and through all {presses.Length} presses nothing on the AI robot moves ({detail})");

        // --- Code drives the AI robot; the player's must not move -----------------------------
        stage = "the AI robot is commanded";
        foreach (object _ in Hold(Rest)) yield return null;
        float aiInward = Inward(ai, fieldCentre);
        Vector3 commanded = ai.DriveForwardWorld * aiInward;
        // The player's DRIVE is what is watched: its mechanisms are still doing whatever the button
        // presses above left them doing (a one-button motor stays latched on), which is the player's
        // own input and nothing the AI robot's command could have caused.
        playerWas = new Snapshot(player);
        aiWas = new Snapshot(ai);
        foreach (object _ in Hold(Push, () => ai.SetManualInput(aiInward * 0.6f, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => ai.SetManualInput(0f, 0f))) yield return null;
        float aiDrove = Along(aiWas.From, At(ai), commanded);
        Claim(aiDrove > Moved, $"SetManualInput drives the AI robot ({aiDrove:F2} units the way it was commanded)");
        Claim(playerWas.DriveStayedPut(out detail), $"...and the player's robot does not drive ({detail})");

        // --- Reverse Drive: the player's stick flips, the AI robot's command does not ---------
        stage = "reverse drive";
        ReverseDriveSettings.Reversed = true;
        aiWas = new Snapshot(ai);
        foreach (object _ in Hold(Push, () => ai.SetManualInput(aiInward * 0.6f, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => ai.SetManualInput(0f, 0f))) yield return null;
        float aiDroveReversed = Along(aiWas.From, At(ai), commanded);
        Claim(aiDroveReversed > Moved,
            $"with Reverse Drive ON the same command drives the AI robot the same way ({aiDroveReversed:F2} units; {aiDrove:F2} with it off)");

        // The stick that would drive the player's robot OUT towards the wall has to bring it inward
        // now. (Worked out afresh: the robot has turned since its first push.)
        float outward = -Inward(player, fieldCentre);
        pushed = player.DriveForwardWorld * outward;
        playerWas = new Snapshot(player);
        foreach (object _ in Hold(Push, () => Sticks(outward, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        drove = Along(playerWas.From, At(player), pushed);
        Claim(drove < -Moved,
            $"...while the player's stick is flipped by it ({drove:F2} units along the way that stick drives with it off)");
        ReverseDriveSettings.Reversed = false;

        // --- The AI robot goes; the player's controls must not go with it ---------------------
        stage = "the AI robot is destroyed";
        Object.Destroy(ai.gameObject);
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(player.leftJoystickAction.action.enabled && player.rightJoystickAction.action.enabled &&
              router.buttonActions.All(r => r.action.enabled),
            "with the AI robot destroyed, the player's stick and button actions are still enabled");
        // Judged on the wheels, not the distance: by now the player's robot is wherever the earlier
        // pushes left it, which may be up against something.
        inward = Inward(player, fieldCentre);
        var wheelsWere = new Snapshot(player);
        foreach (object _ in Hold(Push, () => Sticks(inward, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        float spun = wheelsWere.JointTravel(Which.Wheels, out _);
        Claim(spun > WheelsTurned,
            $"...and the stick still drives the player's robot (wheels turned {spun:F1} rad, robot moved {wheelsWere.Distance:F2} units)");

        // --- THE CONTROL: the same session with a robot that was NOT cut ----------------------
        stage = "control: an uncut robot";
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        var uncutSpot = new Vector3(spot.x, At(player).y, spot.z);
        GameObject uncut = Object.Instantiate(prefab, uncutSpot,
            RobotSpawner.SpawnRotation(new Vector3(0f, 180f, 0f), prefab));
        RobotSpawner.Watching(uncut, uncutSpot, Object.FindAnyObjectByType<RobotSpawner>(), null);
        RobotMotorController uncutMotor = uncut.GetComponent<RobotMotorController>();
        foreach (object _ in Hold(Rest)) yield return null;

        var uncutWas = new Snapshot(uncutMotor);
        float uncutInward = Inward(uncutMotor, fieldCentre);
        foreach (object _ in Hold(Push, () => Sticks(uncutInward, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        Claim(uncutWas.Distance > Moved,
            $"CONTROL: a second robot that was NOT cut drives off with the player's stick ({uncutWas.Distance:F2} units)");

        Object.Destroy(uncut);
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(!player.leftJoystickAction.action.enabled,
            "CONTROL: destroying that uncut robot switches the player's stick action off");
        inward = Inward(player, fieldCentre);
        wheelsWere = new Snapshot(player);
        foreach (object _ in Hold(Push, () => Sticks(inward, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => Sticks(0f, 0f))) yield return null;
        spun = wheelsWere.JointTravel(Which.Wheels, out _);
        Claim(spun < WheelCreep,
            $"CONTROL: ...and the player's robot no longer answers the stick (wheels turned {spun:F2} rad)");
    }

    // The middle of the field, off the perimeter walls — the same walls RobotSpawner clamps inside.
    private static Vector3 FieldCentre()
    {
        GameObject perimeter = GameObject.Find("Perimeter");
        Transform wallHost = perimeter != null ? perimeter.transform.Find("WallColliders") : null;
        BoxCollider[] walls = wallHost != null ? wallHost.GetComponentsInChildren<BoxCollider>() : new BoxCollider[0];
        if (walls.Length == 0) return Vector3.zero;
        Vector3 sum = Vector3.zero;
        foreach (BoxCollider wall in walls) sum += wall.bounds.center;
        return sum / walls.Length;
    }
}
