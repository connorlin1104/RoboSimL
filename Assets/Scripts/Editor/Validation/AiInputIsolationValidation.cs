using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// Headless checks that an AI robot is out of the player's hands (slice 1a of
// Docs/Autonomous-Opponents.md).
//
// Worth pinning because every way this breaks is silent until two robots are on a field together:
// the AI robot drives off with the player's stick, or stops an intake the AI just started, or — the
// nasty one — is removed and takes the player's controls with it.
//
//   - Cut:      AiRobot.MakeAi leaves NO Input System reference anywhere on a robot, found by
//               reflection rather than by naming the four components that have one today.
//   - Devices:  no script that sits on a robot reads a device directly, the one route a reference
//               scan cannot see.
//   - Reverse:  Reverse Drive flips the player's sticks and nothing else; a command sent through
//               SetManualInput drives the same way whatever the player's settings say.
//   - Fixture:  Add Test AI Robot puts the robot on a clear spot in both field scenes, adds no
//               second RobotSpawner, and the robot is placed THERE and comes to rest there.
//
// What this cannot see is a Play session: nothing wakes in edit mode, so "the player presses every
// button and the AI robot sits still" is still a thing to do by hand. The cut check is the same
// claim made structurally — with no reference left, there is nothing for a button to reach.
//
// Touches the Reverse Drive pref and puts it back. Opens the field scenes and never saves them.
//
// Usage: Tools > RoboSim > Validate > Validate AI Input Isolation, or headless
//   Unity -batchmode -quit -projectPath . -executeMethod AiInputIsolationValidation.RunBatchValidate
public static class AiInputIsolationValidation
{
    private const string MenuTitle = "Validate AI Input Isolation";

    private const int SettleSteps = 200;        // 2 s
    private const float MaxSpotError = 1f;      // world units the settled footprint may sit off its spot
    private const float MaxTiltDeg = 10f;       // how far a settled robot may be from its spawn heading
    private const float ParkHeight = 3f;        // how far above the drop height the robot waits to be placed

    [MenuItem("Tools/RoboSim/Validate/Validate AI Input Isolation", false, 59)]
    private static void RunInteractive()
    {
        // The fixture check opens both field scenes and reopens this one from disk afterwards, so
        // give the standard save-or-cancel prompt before touching anything.
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(MenuTitle, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(MenuTitle, Run);

    private static string Run()
    {
        int checks = 0;
        checks += CutLeavesNoWayIn(out int robots);
        checks += RobotScriptsReadNoDevice(out int scripts);
        checks += ReverseDriveIsTheSticksOnly();
        checks += FixtureSpawnsClear(out int scenes);
        return $"{MenuTitle}: PASSED ({checks} checks). {robots} robot(s) cut clean, {scripts} robot " +
               $"script(s) read no device, and the test AI robot stands clear in {scenes} field scene(s).";
    }

    // --- The cut -------------------------------------------------------------------------------

    // Every robot, not only the one the AI drives today: MakeAi is not written against a model, and
    // the robot that breaks this will be whichever one gets a new mechanism first.
    private static int CutLeavesNoWayIn(out int robots)
    {
        int checks = 0;
        robots = 0;
        foreach (GameObject prefab in RoboSimPaths.RobotPrefabs())
        {
            if (prefab.GetComponent<RobotMotorController>() == null) continue; // not a driveable robot
            robots++;

            // A plain copy: nothing wakes in edit mode, which is exactly the state Spawn holds a
            // robot in while it is cut.
            GameObject robot = Object.Instantiate(prefab);
            robot.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                // No shipped robot assigns PneumaticActuator.toggleAction — every piston is fired
                // through the router — so left to the prefabs, that half of the cut is never watched
                // doing anything (a MakeAi that skipped it passed all of this). Give every copy a
                // piston that does use it, on a reference borrowed from the drive.
                var piston = new GameObject("ArmedPiston");
                piston.transform.SetParent(robot.transform, false);
                piston.AddComponent<PneumaticActuator>().toggleAction =
                    robot.GetComponent<RobotMotorController>().leftJoystickAction;

                // THE CONTROL. Straight off the prefab a robot IS wired to the player's controls. If
                // the scan cannot see that, it cannot see a leak either, and every "none left"
                // below would pass on a robot that was never cut.
                List<string> before = InputRoutes(robot);
                ValidationUtil.Assert(before.Count > 0,
                    $"{prefab.name}: the scan found no input reference on an UNCUT robot, so it would " +
                    "not notice one left behind after the cut either");
                ValidationUtil.Assert(Tagged(robot) > 0,
                    $"{prefab.name}: nothing on the robot is tagged '{AiRobot.PlayerTag}' to begin with, " +
                    "so 'untagged after the cut' proves nothing");

                AiRobot.MakeAi(robot);

                List<string> after = InputRoutes(robot);
                ValidationUtil.Assert(after.Count == 0,
                    $"{prefab.name}: an AI robot still has a way in from the player's controls — " +
                    string.Join(", ", after) + ". AiRobot.MakeAi has to cut it");
                ValidationUtil.Assert(robot.GetComponentsInChildren<ButtonRouter>(true).Length == 0,
                    $"{prefab.name}: an AI robot still has a ButtonRouter, which would write its own " +
                    "(empty) button sum over whatever the AI commands a motor to do");
                ValidationUtil.Assert(Tagged(robot) == 0,
                    $"{prefab.name}: an AI robot is still tagged '{AiRobot.PlayerTag}' somewhere, so the " +
                    "follow camera and the match loaders can take it for the player's");
                ValidationUtil.Assert(robot.GetComponent<AiRobot>() != null,
                    $"{prefab.name}: an AI robot must carry the AiRobot marker on its root");
                checks += 6;
            }
            finally { Object.DestroyImmediate(robot); }
        }

        ValidationUtil.Assert(robots > 0,
            $"no driveable robot prefab under {RoboSimPaths.RobotsFolder} — nothing was checked");
        return checks;
    }

    private static int Tagged(GameObject robot) =>
        robot.GetComponentsInChildren<Transform>(true).Count(t => t.CompareTag(AiRobot.PlayerTag));

    // Every way the Input System reaches into `robot`: a field of an Input System type — or an
    // array or List of one — that holds something, on any component, declared at any level of its
    // class, public or not. Plus any component that IS an Input System type (a PlayerInput).
    private static List<string> InputRoutes(GameObject robot)
    {
        const BindingFlags Declared =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var routes = new List<string>();
        foreach (MonoBehaviour component in robot.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (component == null) continue; // a missing script
            if (IsInputType(component.GetType()))
            {
                routes.Add($"{component.name}: a {component.GetType().Name} component");
                continue;
            }
            for (Type type = component.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                foreach (FieldInfo field in type.GetFields(Declared))
                    if (Holds(field.FieldType, field.GetValue(component)))
                        routes.Add($"{component.name}: {type.Name}.{field.Name}");
        }
        return routes;
    }

    private static bool IsInputType(Type type) =>
        type != null && !type.IsEnum && type.Namespace != null &&
        type.Namespace.StartsWith("UnityEngine.InputSystem", StringComparison.Ordinal);

    private static bool Holds(Type fieldType, object value)
    {
        if (value == null) return false;
        if (IsInputType(fieldType)) return IsSet(value);

        Type element = fieldType.IsArray ? fieldType.GetElementType()
            : fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>)
                ? fieldType.GetGenericArguments()[0]
                : null;
        if (!IsInputType(element)) return false;
        foreach (object item in (IEnumerable)value)
            if (IsSet(item)) return true;
        return false;
    }

    // Through Unity's own null test when it is a Unity object: a reference to something destroyed or
    // never assigned is not C#-null, and it is not a route either.
    private static bool IsSet(object value) => value is Object unityObject ? unityObject != null : value != null;

    // --- Device reads --------------------------------------------------------------------------

    private static readonly Regex DeviceRead = new Regex(
        @"\b(Gamepad|Keyboard|Mouse|Joystick|Touchscreen|Pointer|Pen)\.(current|all)\b" +
        @"|\bInputSystem\.(devices|onEvent|onAnyButtonPress)\b" +
        @"|\bInput\.(Get|touch|mousePosition|anyKey)");

    // A script that asks for Gamepad.current holds no reference to cut — it would keep answering to
    // the player's controller on an AI robot, and the reflection scan above would call the robot
    // clean. No robot script does that today; this is what says so when one starts.
    private static int RobotScriptsReadNoDevice(out int scripts)
    {
        // The guard, watched rejecting something: a pattern that matches nothing passes every file.
        ValidationUtil.Assert(DeviceRead.IsMatch("float x = Gamepad.current.leftStick.x.ReadValue();"),
            "the device-read pattern no longer matches a plain Gamepad.current read");
        ValidationUtil.Assert(DeviceRead.IsMatch("if (Input.GetKey(KeyCode.W)) Go();"),
            "the device-read pattern no longer matches a legacy Input.GetKey read");
        ValidationUtil.Assert(!DeviceRead.IsMatch(StripComments("x = 1; // not Gamepad.current, on purpose")),
            "a device read mentioned only in a comment must not count");

        var paths = new SortedSet<string>();
        foreach (GameObject prefab in RoboSimPaths.RobotPrefabs())
            foreach (MonoBehaviour component in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null) continue;
                string path = AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(component));
                // Project scripts only: a package component is not ours to scan, and the reflection
                // check already refuses an Input System one outright.
                if (!string.IsNullOrEmpty(path) && path.StartsWith("Assets/", StringComparison.Ordinal)) paths.Add(path);
            }

        var offenders = new List<string>();
        foreach (string path in paths)
        {
            Match match = DeviceRead.Match(StripComments(File.ReadAllText(path)));
            if (match.Success) offenders.Add($"{path} ({match.Value})");
        }

        scripts = paths.Count;
        ValidationUtil.Assert(scripts > 0, "found no project script on any robot prefab — nothing was scanned");
        ValidationUtil.Assert(offenders.Count == 0,
            "a script that sits on a robot reads an input device directly, so an AI robot carrying it " +
            "would still answer to the player's controller: " + string.Join(", ", offenders) +
            ". Route it through an InputActionReference (which AiRobot.MakeAi can cut) instead");
        return 5;
    }

    private static string StripComments(string source) => Regex.Replace(source, @"//.*", string.Empty);

    // --- Reverse Drive -------------------------------------------------------------------------

    // Reverse Drive is the player saying which end of THEIR robot is the front. It used to be applied
    // after the manual-input branch, so turning it on drove every scripted robot backwards too.
    //
    // Both halves are asserted, with the setting really on: a command is untouched by it, and the
    // sticks are still flipped by it. The second is the mutation half — "manual input ignores the
    // setting" is also true of a controller that has simply lost the setting.
    private static int ReverseDriveIsTheSticksOnly()
    {
        FieldInfo leftStick = StickField("leftStickInput"), rightStick = StickField("rightStickInput");

        bool had = PlayerPrefs.HasKey(ReverseDriveSettings.ReversedPrefKey);
        int saved = PlayerPrefs.GetInt(ReverseDriveSettings.ReversedPrefKey, 0);
        int checks = 0;
        try
        {
            foreach ((float throttle, float turn, string what) in new[]
                     {
                         (1f, 0f, "full throttle"),
                         (0f, 1f, "a full pivot"),
                     })
            {
                Vector2 commandPlain = Drive(false, true, throttle, turn, leftStick, rightStick);
                Vector2 commandReversed = Drive(true, true, throttle, turn, leftStick, rightStick);
                Vector2 stickPlain = Drive(false, false, throttle, turn, leftStick, rightStick);
                Vector2 stickReversed = Drive(true, false, throttle, turn, leftStick, rightStick);

                ValidationUtil.Assert(Mathf.Abs(commandPlain.x) > 0.1f && Mathf.Abs(stickPlain.x) > 0.1f,
                    $"{what} commanded nothing ({commandPlain} by command, {stickPlain} by stick), so " +
                    "there is no direction here for Reverse Drive to have flipped or not");

                ValidationUtil.Near(commandReversed.x, commandPlain.x, 1e-4f,
                    $"Reverse Drive must not touch a COMMAND ({what}, left side) — an AI robot would " +
                    "drive backwards whenever the player flipped their own controls");
                ValidationUtil.Near(commandReversed.y, commandPlain.y, 1e-4f,
                    $"Reverse Drive must not touch a COMMAND ({what}, right side)");

                ValidationUtil.Near(stickReversed.x, -stickPlain.x, 1e-4f,
                    $"Reverse Drive must still flip the player's STICKS ({what}, left side) — the " +
                    "setting has stopped doing anything");
                ValidationUtil.Near(stickReversed.y, -stickPlain.y, 1e-4f,
                    $"Reverse Drive must still flip the player's STICKS ({what}, right side)");
                checks += 5;
            }
        }
        finally
        {
            if (had) PlayerPrefs.SetInt(ReverseDriveSettings.ReversedPrefKey, saved);
            else PlayerPrefs.DeleteKey(ReverseDriveSettings.ReversedPrefKey);
            PlayerPrefs.Save();
        }
        return checks;
    }

    // The per-side command (x = left, y = right) the REAL ApplyStep settles on. A controller with no
    // wheels still runs the whole command path — the trick DriveFeelValidation.DriveAppliesTheBlend
    // uses. There is no device behind a validator, so the stick case writes where FixedUpdate would
    // have put the stick read.
    private static Vector2 Drive(bool reversed, bool byCommand, float throttle, float turn,
        FieldInfo leftStick, FieldInfo rightStick)
    {
        ReverseDriveSettings.Reversed = reversed;
        var go = new GameObject("ReverseDriveRig");
        try
        {
            RobotMotorController motor = go.AddComponent<RobotMotorController>();
            if (!byCommand)
            {
                leftStick.SetValue(motor, new Vector2(0f, throttle));
                rightStick.SetValue(motor, new Vector2(turn, 0f));
            }
            // Long enough for both slews to reach a full stick, held so the command settles.
            for (int i = 0; i < 100; i++)
            {
                if (byCommand) motor.SetManualInput(throttle, turn);
                motor.ApplyStep(ValidationUtil.StepSeconds);
            }
            return new Vector2(motor.LeftCommand, motor.RightCommand);
        }
        finally { Object.DestroyImmediate(go); }
    }

    private static FieldInfo StickField(string name) =>
        typeof(RobotMotorController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException(
            $"RobotMotorController has no private field '{name}' any more. The Reverse Drive check " +
            "drives the stick path by writing it; point this at wherever the stick read lives now");

    // --- The fixture ---------------------------------------------------------------------------

    private static int FixtureSpawnsClear(out int scenes)
    {
        int checks = 0;
        scenes = 0;
        string restoreTo = SceneManager.GetActiveScene().path;
        SimulationMode previous = Physics.simulationMode;
        try
        {
            foreach (string scenePath in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
            {
                // A lite field that has not been generated yet is not a failure.
                if (!File.Exists(scenePath)) continue;
                checks += FixtureOn(EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single));
                scenes++;
            }
            ValidationUtil.Assert(scenes > 0, "no field scene exists to try the test AI robot in");
        }
        finally
        {
            Physics.simulationMode = previous;
            // Throw away the spawner this added and every simulated pose — a field scene is never
            // saved from here — and do not leave a menu run looking at a different scene.
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return checks;
    }

    private static int FixtureOn(Scene scene)
    {
        string name = scene.name;
        RobotSpawner playerSpawner = AddTestAiRobot.FindPlayerSpawner(scene);
        int spawnersBefore = RobotSpawners(scene);

        // A scene saved WITH the test robot in it is allowed; then this checks the one that is there.
        bool had = AddTestAiRobot.Find(scene) != null;
        AiRobotSpawner spawner = AddTestAiRobot.Add(scene, out bool added, out List<string> blockers);
        ValidationUtil.Assert(added == !had, $"{name}: Add Test AI Robot must add a spawner exactly when there is none");
        ValidationUtil.Assert(blockers.Count == 0,
            $"{name}: the test AI robot's spot is not clear — it would spawn inside {string.Join(", ", blockers)}");
        ValidationUtil.Assert(had || scene.isDirty,
            $"{name}: Add Test AI Robot must leave the scene dirty and UNSAVED — whether a field ships " +
            "with an AI robot in it is not the tool's call");

        var so = new SerializedObject(spawner);
        Vector3 position = so.FindProperty("spawnPosition").vector3Value;
        Vector3 euler = so.FindProperty("spawnEuler").vector3Value;
        GameObject prefab = so.FindProperty("prefab").objectReferenceValue as GameObject;
        ValidationUtil.Assert(prefab != null && prefab.GetComponent<RobotMotorController>() != null,
            $"{name}: the AI robot spawner has no driveable robot prefab, so nothing would spawn");

        // Running it again changes nothing: the spot may have been moved by hand since.
        AiRobotSpawner again = AddTestAiRobot.Add(scene, out bool addedAgain, out _);
        var soAgain = new SerializedObject(again);
        ValidationUtil.Assert(again == spawner && !addedAgain &&
                              soAgain.FindProperty("spawnPosition").vector3Value == position,
            $"{name}: a second Add Test AI Robot must find the first spawner and leave its pose alone");
        ValidationUtil.Assert(RobotSpawners(scene) == spawnersBefore && spawnersBefore == 1,
            $"{name}: the scene must still have exactly one RobotSpawner (it has {RobotSpawners(scene)}) — " +
            "Build Lite Field Scene, Build Robot Prefabs & Spawner and half the validators look up " +
            "'the' spawner of a field scene");

        // Where the robot will stand, which beside a wall is not the spot it was told: the field's
        // rules pull a footprint in clear of the walls, and the player's own spawn relies on that.
        Bounds stands = AddTestAiRobot.PlacedFootprint(prefab, position, euler, playerSpawner);
        ValidationUtil.Assert(stands.size != Vector3.zero, $"{name}: the AI robot has no colliders to stand on");

        // THE CONTROL for "the spot is clear": something put where the robot will stand must be reported.
        GameObject crate = ValidationUtil.MakeBox(null, "AiSpawnCrate", stands.center, Vector3.one * 0.5f);
        try
        {
            List<string> withCrate = AddTestAiRobot.Blockers(prefab, position, euler, playerSpawner);
            ValidationUtil.Assert(withCrate.Contains("AiSpawnCrate"),
                $"{name}: a crate in the middle of where the AI robot will stand was not reported as in " +
                "the way, so 'the spot is clear' above means nothing");
        }
        finally { Object.DestroyImmediate(crate); }

        PlacedWhereTold(name, prefab, position, euler, playerSpawner, stands);
        return 13;
    }

    private static int RobotSpawners(Scene scene) =>
        scene.GetRootGameObjects().Sum(go => go.GetComponentsInChildren<RobotSpawner>(true).Length);

    // The AI robot ends up standing on ITS spot — not the player's, which is where a watch that
    // forgot its own position would put it, and not wherever something it spawned inside threw it.
    // `stands` is where the tool said the robot would stand; the real placement has to agree.
    private static void PlacedWhereTold(string name, GameObject prefab, Vector3 position, Vector3 euler,
        RobotSpawner playerSpawner, Bounds stands)
    {
        Quaternion rotation = RobotSpawner.SpawnRotation(euler, prefab);

        // Instantiated HIGH over the spot, then one step so PhysX BUILDS the articulation: TeleportRoot,
        // which is how the spawner places a robot, only moves a built one. High, so that a placement
        // which did nothing leaves the robot up here instead of sitting, by luck, where it was meant to
        // be put.
        //
        // The height has to be in the Instantiate. Moving the robot up afterwards did NOT work: with
        // a SyncTransforms already run, a write to the articulation root's transform was dropped — the
        // transform read as moved, the colliders never followed, and the next Simulate snapped the
        // transform back. That made this very check vacuous until a mutant got past it.
        GameObject robot = Object.Instantiate(prefab, position + Vector3.up * ParkHeight, rotation);
        AiRobot.MakeAi(robot);
        Physics.SyncTransforms();
        RobotSpawner.TryGetWorldFootprint(robot, out Bounds parked);
        ValidationUtil.Assert(parked.min.y > stands.min.y + ParkHeight * 0.5f,
            $"{name}: the AI robot was not parked above its spot to begin with (lowest point Y {parked.min.y:F2}, " +
            $"drop height {stands.min.y:F2}), so 'the placement brought it down' below would prove nothing");
        Physics.simulationMode = SimulationMode.Script;
        RobotPhysicsValidation.Step(1);

        RobotSpawner watch = RobotSpawner.Watching(robot, position, playerSpawner, null);
        RobotPhysicsValidation.Step(1);
        RobotSpawner.TryGetWorldFootprint(robot, out Bounds placed);
        ValidationUtil.Assert(placed.min.y < stands.min.y + ParkHeight * 0.5f,
            $"{name}: after the spawner placed it the AI robot's lowest point is still at Y {placed.min.y:F2}, " +
            $"up where it was parked, not down at the drop height {stands.min.y:F2} — the placement did not take effect");

        RobotPhysicsValidation.Step(SettleSteps);

        RobotSpawner.TryGetWorldFootprint(robot, out Bounds settled);
        float off = Vector2.Distance(new Vector2(settled.center.x, settled.center.z),
            new Vector2(stands.center.x, stands.center.z));
        ValidationUtil.Assert(off < MaxSpotError,
            $"{name}: the AI robot came to rest {off:F2} units from where it was to stand {stands.center} " +
            $"(at {settled.center}) — it was placed somewhere else, or thrown by something it spawned inside");
        float tilt = Quaternion.Angle(robot.transform.rotation, rotation);
        ValidationUtil.Assert(tilt < MaxTiltDeg,
            $"{name}: the AI robot came to rest {tilt:F1} degrees off its spawn heading — it was knocked " +
            "over or spun by something it spawned inside");
        ValidationUtil.Assert(robot.transform.position.y > watch.FallThresholdY && !watch.ShouldReset(0f),
            $"{name}: a settled AI robot reads as fallen (Y {robot.transform.position.y:F2} against a fall " +
            $"line of {watch.FallThresholdY:F2}) — it would be reset forever");

        Debug.Log($"AiInputIsolationValidation fixture: {name}: AI robot told {position}, heading {euler.y:F0}, " +
                  $"stands at X {stands.center.x:F2} Z {stands.center.z:F2}; settled {off:F3} units off that " +
                  $"and {tilt:F2} degrees off its heading.");
    }
}
