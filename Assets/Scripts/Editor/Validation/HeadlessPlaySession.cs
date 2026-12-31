using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.LowLevel;
using FixedStep = UnityEngine.PlayerLoop.FixedUpdate;

// The harness under every validator that needs a REAL Play session rather than hand-stepped physics:
// the game actually running, MonoBehaviours awake, input arriving through the Input System.
//
// HOW A SESSION RUNS. Batch mode can enter Play; what it has no use for is -quit, which would end
// the editor before the session starts. So a session is run WITHOUT -quit and exits the editor
// itself:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod <Validator>.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, plus anything logged along the way
//         [-aiPlayFailFast]       stop at the first claim that does not hold, instead of going on
//                                 to the end (for mutation runs, which only ask whether anything fails)
//
// Exit code 0 only if every claim held. A validator built on this has deliberately NO menu item: the
// last thing a session does is EditorApplication.Exit, which from a menu would close the editor on
// whatever was unsaved.
//
// Entering Play reloads the domain, which drops every static and every EditorApplication.update
// hook. So which session is under way lives in SessionState, each validator REGISTERS its session
// from its own static constructor (which runs again after the reload), and the steps themselves are
// built after the reload, in Play.
//
// Every session runs with Match Timer OFF, whatever this machine has it set to, and Finish puts the
// setting back: the batch editor reads the same PlayerPrefs as the GUI editor, and a 1:45 buzzer in
// the middle of a two-minute AI session would stop every robot in it. A session that wants a clock
// starts one itself (MatchClock.StartMatch). The match-load settings (what the loaders drop, and
// Automatic Matchloading) are likewise put back to their defaults for the session and restored after,
// so a choice made on this machine never changes what a session's loaders do. And the game's own AI robots play on
// Hard, their best, unless the session asks for another level.
//
// A validator's RunBatch: RequireBatchMode, open and prepare its scene, stash what its session will
// need in SessionState, then Begin. Its session is an IEnumerator stepped once per editor update —
// `yield return null` waits a frame, and Hold waits out game time. What has to be seen on every
// physics step is measured through EachStep instead.
[InitializeOnLoad]
internal static class HeadlessPlaySession
{
    private const string Prefix = "HeadlessPlaySession.";
    private const string RunningKey = Prefix + "Running"; // the name of the session under way
    private const string StartKey = Prefix + "Start";
    private const string OutKey = Prefix + "Out";
    private const string FailFastKey = Prefix + "FailFast";
    private const string HadTimerKey = Prefix + "HadMatchTimer";
    private const string TimerKey = Prefix + "MatchTimer";
    private const string HadRobotsKey = Prefix + "HadMatchRobots";
    private const string RobotsKey = Prefix + "MatchRobots";
    private const string HadLevelKey = Prefix + "HadAiLevel";
    private const string LevelKey = Prefix + "AiLevel";
    private const string HadPreloadKey = Prefix + "HadMatchPreload";
    private const string PreloadKey = Prefix + "MatchPreload";
    private const string HadLoadKey = Prefix + "HadMatchLoadKind";
    private const string LoadKey = Prefix + "MatchLoadKind";
    private const string HadFlipKey = Prefix + "HadMatchLoadPinBottom";
    private const string FlipKey = Prefix + "MatchLoadPinBottom";
    private const string HadAutomaticKey = Prefix + "HadAutomaticMatchloading";
    private const string AutomaticKey = Prefix + "AutomaticMatchloading";

    public const float Rest = 2.5f; // seconds given to a robot to roll out and stop

    private sealed class Entry
    {
        public Func<IEnumerator> session;
        public Action restore;
        public double timeoutSeconds;
    }

    private static readonly Dictionary<string, Entry> known = new Dictionary<string, Entry>();
    private static IEnumerator routine;
    private static readonly List<string> lines = new List<string>();
    private static readonly List<string> problems = new List<string>();
    private static int claims;
    private static bool hooked;

    // What the session is doing, for the message when it times out or throws there.
    public static string Doing = "starting";

    static HeadlessPlaySession()
    {
        if (!string.IsNullOrEmpty(SessionState.GetString(RunningKey, string.Empty))) Hook();
    }

    // Called from a validator's static constructor. `restore` puts back whatever the validator
    // changed outside the scene (PlayerPrefs), and runs however the session ends. `timeoutSeconds` is
    // WALL-CLOCK for the whole session: it is waiting on game time, and under memory pressure this
    // machine's frames have taken seconds each.
    public static void Register(string name, Func<IEnumerator> session, Action restore, double timeoutSeconds)
    {
        known[name] = new Entry { session = session, restore = restore, timeoutSeconds = timeoutSeconds };
    }

    public static void RequireBatchMode(string name)
    {
        if (!Application.isBatchMode)
            throw new InvalidOperationException(
                $"{name} ends by exiting the editor, so it only runs in batch mode (see the usage in HeadlessPlaySession).");
    }

    // The common start of an AI Play session: the player is given the test AI robot's model (so the
    // player's robot is the robot the AI drives), LiteScene opens with a fresh test AI robot in it, and
    // the player's own selection is kept under `name` for RestoreSelectedModel. Returns the spawner.
    public static AiRobotSpawner StartAiSession(string name) => StartAiSession(name, RoboSimPaths.LiteScene);

    // ...on the field scene at `scenePath`.
    public static AiRobotSpawner StartAiSession(string name, string scenePath)
    {
        RequireBatchMode(name);
        UnityEngine.SceneManagement.Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        AiRobotSpawner spawner = AddTestAiRobot.AddFresh(scene, out List<string> blockers);
        if (blockers.Count > 0)
            throw new InvalidOperationException(
                "The test AI robot's spot is not clear: it would spawn inside " + string.Join(", ", blockers));
        GiveThePlayer(name, AddTestAiRobot.AiPrefabPath);
        return spawner;
    }

    // Selects the built-in robot at `prefabPath` as the player's for the session, whatever this
    // machine has selected, and keeps that selection under `name` for RestoreSelectedModel.
    public static void GiveThePlayer(string name, string prefabPath)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        RobotModelCatalog.Entry entry = catalog != null && prefab != null
            ? catalog.models.FirstOrDefault(e => e != null && e.prefab == prefab)
            : null;
        if (entry == null)
            throw new InvalidOperationException(
                $"The catalog has no entry for {prefabPath}, so the player cannot be given that robot.");

        SessionState.SetBool(name + ".HadModel", PlayerPrefs.HasKey(RobotModelCatalog.SelectedModelPrefKey));
        SessionState.SetString(name + ".Model", PlayerPrefs.GetString(RobotModelCatalog.SelectedModelPrefKey, string.Empty));
        PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, entry.id);
        PlayerPrefs.Save();
    }

    public static void RestoreSelectedModel(string name)
    {
        if (SessionState.GetBool(name + ".HadModel", false))
            PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, SessionState.GetString(name + ".Model", string.Empty));
        else PlayerPrefs.DeleteKey(RobotModelCatalog.SelectedModelPrefKey);
        PlayerPrefs.Save();
    }

    // Enters Play and runs the session registered as `name`. The last call of a RunBatch. Each robot starts
    // holding its pin (MatchPreload) only with `preload`: the sessions written before it start empty. The game puts AI
    // robots of its own on the field only with `robots`: a session's robots are the ones it adds.
    public static void Begin(string name, bool preload = false, MatchRobots robots = MatchRobots.Alone, AiLevel level = AiLevel.Hard)
    {
        RequireBatchMode(name);
        string[] args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, "-aiPlayOut");
        SessionState.SetString(OutKey, at >= 0 && at + 1 < args.Length ? args[at + 1] : string.Empty);
        SessionState.SetBool(FailFastKey, Array.IndexOf(args, "-aiPlayFailFast") >= 0);
        SessionState.SetString(RunningKey, name);
        SessionState.SetFloat(StartKey, (float)EditorApplication.timeSinceStartup);
        SessionState.SetBool(HadTimerKey, PlayerPrefs.HasKey(MatchTimerSettings.PrefKey));
        SessionState.SetBool(TimerKey, MatchTimerSettings.On);
        MatchTimerSettings.On = false;
        SessionState.SetBool(HadRobotsKey, PlayerPrefs.HasKey(MatchRobotsSettings.PrefKey));
        SessionState.SetString(RobotsKey, MatchRobotsSettings.Robots.ToString());
        MatchRobotsSettings.Robots = robots;
        SessionState.SetBool(HadLevelKey, PlayerPrefs.HasKey(AiLevelSettings.PrefKey));
        SessionState.SetString(LevelKey, AiLevelSettings.Level.ToString());
        AiLevelSettings.Level = level;
        SessionState.SetBool(HadPreloadKey, PlayerPrefs.HasKey(MatchPreloadSettings.PrefKey));
        SessionState.SetBool(PreloadKey, MatchPreloadSettings.On);
        MatchPreloadSettings.On = preload;
        SessionState.SetBool(HadLoadKey, PlayerPrefs.HasKey(MatchLoadSettings.KindPrefKey));
        SessionState.SetInt(LoadKey, PlayerPrefs.GetInt(MatchLoadSettings.KindPrefKey, 0));
        MatchLoadSettings.KindIndex = 0;
        SessionState.SetBool(HadFlipKey, PlayerPrefs.HasKey(MatchLoadSettings.PinBottomPrefKey));
        SessionState.SetBool(FlipKey, MatchLoadSettings.PinBottom);
        MatchLoadSettings.PinBottom = false;
        SessionState.SetBool(HadAutomaticKey, PlayerPrefs.HasKey(MatchLoadSettings.AutomaticPrefKey));
        SessionState.SetBool(AutomaticKey, MatchLoadSettings.Automatic);
        MatchLoadSettings.Automatic = MatchLoadSettings.DefaultAutomatic;
        // Hooked here as well as in the static constructor: with domain reload switched off in the
        // Enter Play Mode options, that constructor never runs again.
        Hook();
        EditorApplication.EnterPlaymode();
    }

    private static void Hook()
    {
        if (hooked) return;
        hooked = true;
        EditorApplication.update += Tick;
        Application.logMessageReceived += OnLog;
    }

    private static void Tick()
    {
        known.TryGetValue(SessionState.GetString(RunningKey, string.Empty), out Entry entry);
        double timeout = entry != null ? entry.timeoutSeconds : 360;
        if (EditorApplication.timeSinceStartup - SessionState.GetFloat(StartKey, 0f) > timeout)
        {
            problems.Add($"timed out during '{Doing}'");
            Finish(entry);
            return;
        }
        if (!EditorApplication.isPlaying) return; // still on the way in
        if (entry == null)
        {
            problems.Add($"no session is registered as '{SessionState.GetString(RunningKey, string.Empty)}'");
            Finish(null);
            return;
        }
        if (routine == null) routine = entry.session();
        try
        {
            if (!routine.MoveNext() || (problems.Count > 0 && SessionState.GetBool(FailFastKey, false))) Finish(entry);
        }
        catch (Exception e)
        {
            problems.Add($"the session threw during '{Doing}': {e}");
            Finish(entry);
        }
    }

    // An exception anywhere in the game during the session fails it. Errors and warnings are kept
    // for the output file and not judged: what matters about them is which stage they came from.
    private static void OnLog(string message, string stackTrace, LogType type)
    {
        if (message.StartsWith("PLAY", StringComparison.Ordinal)) return;
        if (type == LogType.Exception)
        {
            problems.Add($"an exception during '{Doing}': {message}");
            lines.Add($"EXCEPTION during '{Doing}': {message}\n{stackTrace}");
        }
        else if (type == LogType.Error || type == LogType.Assert) lines.Add($"error during '{Doing}': {message}");
        else if (type == LogType.Warning) lines.Add($"warning during '{Doing}': {message}");
    }

    private static void Finish(Entry entry)
    {
        EditorApplication.update -= Tick;
        stepped = null;
        SetStepper(false);
        SessionState.EraseString(RunningKey);

        try { entry?.restore?.Invoke(); }
        catch (Exception e) { problems.Add($"putting things back threw: {e}"); }
        if (SessionState.GetBool(HadTimerKey, false)) MatchTimerSettings.On = SessionState.GetBool(TimerKey, false);
        else PlayerPrefs.DeleteKey(MatchTimerSettings.PrefKey);
        if (SessionState.GetBool(HadRobotsKey, false)) MatchRobotsSettings.Robots = MatchRobotsSettings.Parse(SessionState.GetString(RobotsKey, string.Empty));
        else PlayerPrefs.DeleteKey(MatchRobotsSettings.PrefKey);
        if (SessionState.GetBool(HadLevelKey, false)) AiLevelSettings.Level = AiLevelSettings.Parse(SessionState.GetString(LevelKey, string.Empty));
        else PlayerPrefs.DeleteKey(AiLevelSettings.PrefKey);
        if (SessionState.GetBool(HadPreloadKey, false)) MatchPreloadSettings.On = SessionState.GetBool(PreloadKey, MatchPreloadSettings.DefaultOn);
        else PlayerPrefs.DeleteKey(MatchPreloadSettings.PrefKey);
        if (SessionState.GetBool(HadLoadKey, false)) PlayerPrefs.SetInt(MatchLoadSettings.KindPrefKey, SessionState.GetInt(LoadKey, 0));
        else PlayerPrefs.DeleteKey(MatchLoadSettings.KindPrefKey);
        if (SessionState.GetBool(HadFlipKey, false)) MatchLoadSettings.PinBottom = SessionState.GetBool(FlipKey, false);
        else PlayerPrefs.DeleteKey(MatchLoadSettings.PinBottomPrefKey);
        if (SessionState.GetBool(HadAutomaticKey, false)) MatchLoadSettings.Automatic = SessionState.GetBool(AutomaticKey, false);
        else PlayerPrefs.DeleteKey(MatchLoadSettings.AutomaticPrefKey);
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

    // --- What a session says --------------------------------------------------------------------

    public static void Claim(bool holds, string what)
    {
        claims++;
        lines.Add((holds ? "ok    " : "FAIL  ") + what);
        Debug.Log("PLAY " + (holds ? "ok: " : "FAIL: ") + what);
        if (!holds) problems.Add(what);
    }

    public static void Note(string what)
    {
        lines.Add("note  " + what);
        Debug.Log("PLAY note: " + what);
    }

    // --- Time and the game ----------------------------------------------------------------------

    // Waits out `seconds` of GAME time, one editor update at a time, doing `each` on every one — a
    // held stick is re-sent every frame rather than trusted to still be held.
    public static IEnumerable Hold(float seconds, Action each = null)
    {
        float until = Time.time + seconds;
        while (Time.time < until)
        {
            each?.Invoke();
            yield return null;
        }
    }

    // An editor update is not a physics step. One update can hold no step or a dozen: measured 12-02
    // in AiScoreSession, 4 to 15 updates a step on average, and single updates of 90 to 320 ms holding
    // 9 to 32 steps. So what the game does for ONE step (an intake run backwards for the step it lets
    // go in) can start and end inside one update and never be seen from the session, and a change taken
    // between two updates can span any number of steps. What has to be seen every step is measured in
    // `each`: it runs once a physics step, at the end of the step (after every FixedUpdate and the
    // simulation), so it sees what the game's code set that step and where the step left everything,
    // with Time.time the step's own time. One at a time, until StopEachStep or the end of the session.
    public static void EachStep(Action each)
    {
        stepped = each;
        SetStepper(true);
    }

    public static void StopEachStep() => stepped = null;

    private static Action stepped;
    private struct Stepper { }   // names the system in the player loop

    private static void Step()
    {
        if (stepped == null) return;
        try { stepped(); }
        catch (Exception e)
        {
            stepped = null;
            problems.Add($"the session's per-step measuring threw during '{Doing}': {e}");
        }
    }

    // Puts Step at the end of the player loop's FixedUpdate (on), or takes it out (off).
    private static void SetStepper(bool on)
    {
        PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
        for (int i = 0; i < loop.subSystemList.Length; i++)
        {
            if (loop.subSystemList[i].type != typeof(FixedStep)) continue;
            PlayerLoopSystem fixedStep = loop.subSystemList[i];
            List<PlayerLoopSystem> systems = fixedStep.subSystemList.Where(s => s.type != typeof(Stepper)).ToList();
            if (on) systems.Add(new PlayerLoopSystem { type = typeof(Stepper), updateDelegate = Step });
            fixedStep.subSystemList = systems.ToArray();
            loop.subSystemList[i] = fixedStep;
        }
        PlayerLoop.SetPlayerLoop(loop);
    }

    // Three precautions against the session being treated as a game nobody is looking at. This
    // project has Run In Background off, and in the windowed editor that stops the game the moment
    // Unity is not the front app. A batch editor has no window and no Game view to hold focus at
    // all, and the Input System can discard device input that arrives without it.
    public static void KeepTheGameRunning()
    {
        Application.runInBackground = true;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode =
            InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
    }
}

// What a Play session measures on a robot, and the allowances a robot nobody is driving still gets.
internal static class PlayRobot
{
    public const float Still = 0.1f;        // world units that still count as "it did not move"
    // What a robot that is NOT being driven may still show, over a whole window. Neither is zero,
    // because a parked robot is not perfectly still: a wheel carrying little of the weight creeps
    // round under the parking hold (0.04 rad in 10 s on one run, 0.04 in 3 s on another, with the
    // chassis going nowhere), so "its joints did not move at all" fails on a robot nobody touched.
    // Both sit far under what a real input does — a half-second push turns the wheels 15 rad, one
    // button press moves a mechanism 0.5 to 4.
    public const float WheelCreep = 0.3f;
    public const float MechanismCreep = 0.1f;
    // And a parked robot DRIFTS, steadily, so over a long enough watch it crosses any fixed
    // allowance. A 654V_v3 nobody is driving moves 0.0011 units every second (0.027 in 24 s, 0.078
    // in 70, 0.096 in 85, 0.100 in 89) while its wheels creep round at 0.0031 rad/s. So the two
    // allowances for "it was not driven" grow by about twice that for every second the robot was
    // watched. A minute and a half of it comes to a third of a unit; one half-second push is twelve.
    public const float DriftPerSecond = 0.0025f;
    public const float WheelDriftPerSecond = 0.006f;

    public enum Which { All, Wheels, Mechanisms }

    public static Vector3 At(RobotMotorController robot) => robot.transform.position;

    public static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // Where a robot is and which way it points, worked out by the session — the middle of its drive
    // wheels and the drivetrain's own forward — and not asked of the code under test.
    public static Vector3 WheelMiddle(RobotMotorController robot)
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (ArticulationBody wheel in robot.leftWheels.Concat(robot.rightWheels)) { sum += wheel.transform.position; count++; }
        return sum / count;
    }

    public static Vector2 FacingOf(RobotMotorController robot) => Flat(robot.DriveForwardWorld).normalized;

    // Where a piece is: where its intake is carrying it, or else its own centre of mass. Never its
    // transform, which on the field's pieces is 9 to 15 units from the piece.
    public static Vector3 At(Rigidbody piece)
    {
        if (piece == null) return Vector3.zero; // destroyed
        IntakePull carrier = IntakePull.CarrierOf(piece);
        return carrier != null ? carrier.CarriedCenter(piece) : piece.worldCenterOfMass;
    }

    // The world box round everything solid and enabled on `thing`.
    public static Bounds SolidBounds(GameObject thing)
    {
        Collider[] colliders = thing.GetComponentsInChildren<Collider>().Where(k => !k.isTrigger && k.enabled).ToArray();
        if (colliders.Length == 0) return new Bounds(thing.transform.position, Vector3.zero);
        Bounds bounds = colliders[0].bounds;
        foreach (Collider k in colliders) bounds.Encapsulate(k.bounds);
        return bounds;
    }

    // Puts a loose piece somewhere, at rest: its centre of mass at `at` on the floor and `height`
    // up, turned to `rotation`. By its centre of mass, because its transform is nowhere near it.
    public static void PutAtRest(Rigidbody piece, Vector2 at, float height, Quaternion rotation)
    {
        piece.linearVelocity = Vector3.zero;
        piece.angularVelocity = Vector3.zero;
        piece.rotation = rotation;
        piece.transform.rotation = rotation;
        Physics.SyncTransforms();
        piece.position += new Vector3(at.x, height, at.y) - piece.worldCenterOfMass;
        piece.transform.position = piece.position;
        Physics.SyncTransforms();
    }

    public static float Planar(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return d.magnitude;
    }

    // Signed distance travelled along `direction`, on the floor.
    public static float Along(Vector3 from, Vector3 to, Vector3 direction)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return Vector3.Dot(d, direction.normalized);
    }

    // The middle of the field, off the perimeter walls — the same walls RobotSpawner clamps inside.
    public static Vector3 FieldCentre()
    {
        GameObject perimeter = GameObject.Find("Perimeter");
        Transform wallHost = perimeter != null ? perimeter.transform.Find("WallColliders") : null;
        BoxCollider[] walls = wallHost != null ? wallHost.GetComponentsInChildren<BoxCollider>() : new BoxCollider[0];
        if (walls.Length == 0) return Vector3.zero;
        Vector3 sum = Vector3.zero;
        foreach (BoxCollider wall in walls) sum += wall.bounds.center;
        return sum / walls.Length;
    }

    public static ArticulationBody[] Bodies(RobotMotorController robot, Which which)
    {
        var wheels = new HashSet<ArticulationBody>(robot.leftWheels.Concat(robot.rightWheels));
        return robot.GetComponentsInChildren<ArticulationBody>()
            .Where(b => b.dofCount > 0 && (which == Which.All || wheels.Contains(b) == (which == Which.Wheels)))
            .ToArray();
    }

    // A robot at one moment, to be asked later how far it and the furthest of its joints have gone.
    public sealed class Snapshot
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
            float still = Still + DriftPerSecond * Seconds, creep = WheelCreep + WheelDriftPerSecond * Seconds;
            detail = $"{Distance:F3} units in {Seconds:F1} s, most wheel travel {wheel:F3} rad on '{wheelName}'; a parked robot is allowed {still:F2} and {creep:F2} in that time";
            return Distance < still && wheel < creep;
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
}
