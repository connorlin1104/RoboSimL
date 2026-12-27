using System;
using System.Collections;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;

// The field scene's three camera views (Connor 12-26): free, follow and the driver's view, "a fixed view from
// [where the driver stands] that rotates only to follow the robot".
//
// EDIT MODE (RunBatchValidate):
//   - Where the driver stands (DriverViewCamera.Place), worked by hand for a start by each of the four walls:
//     BehindWall out from the nearest wall's inner face, level with the start along it, EyeHeight over the floor.
//   - The saved view: nothing saved is Free; an old "follow the robot" on carries over as Follow, off as Free;
//     a saved view reads back; a number that is no view reads as Free. The button's order: Free, Follow, Driver,
//     Free. The real PlayerPrefs keys, put back after.
//   - On both fields, as built: the camera button wired to all three cameras, the driver's camera off and
//     tagged MainCamera, with its controller and no AudioListener, saved where the driver stands for the
//     spawner's spot: behind red's wall, looking at the spot.
// A REAL PLAY SESSION (RunBatch), headless, on the full field, the player driving a v3 by SetManualInput:
//   - The camera button steps Free -> Follow -> Driver -> Free, each press one camera and its controller on, the
//     others off, and the choice saved.
//   - The robot is driven away from its start first, in the follow view. Switched to the driver's view, the
//     camera stands behind red's wall level with the robot's START, not where the robot is now.
//   - Driven about in the driver's view: the camera never moves, it turns, and the robot never leaves the view;
//     once the robot stops, it is in the middle of the view.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod CameraViewSessionValidation.RunBatchValidate -quit
//   Unity -batchmode -nographics -projectPath . -executeMethod CameraViewSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. The Play half has no menu item, on purpose (it exits the editor). Scenes
// are opened and never saved.
[InitializeOnLoad]
public static class CameraViewSessionValidation
{
    private const string Name = "CameraViewSessionValidation";
    private const string Title = "Validate Camera Views";
    private const float Near = 0.01f;            // units
    private const float Centred = 0.01f;         // of the view's width or height, from its middle
    private const float TurnedAtLeast = 5f;      // degrees the driver's camera turns while the robot is driven about
    private const float AwayAtLeast = 4f;        // units the robot is driven from its start before the switch

    // ---- Edit mode -----------------------------------------------------------------------------

    [MenuItem("Tools/RoboSim/Validate/Validate Camera Views", false, 67)]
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
        Places(checks);
        SavedView(checks);
        Built(checks, table, RoboSimPaths.MainScene);
        Built(checks, table, RoboSimPaths.LiteScene);
        return checks.Report(Title, table.ToString());
    }

    // By hand, on the main field's walls (inner faces x -17.8 to 17.8, z -11.9 to 23.7); the floor 0.72, so the
    // eyes at 16.72; 6 behind the wall.
    private static void Places(ValidationUtil.Checks checks)
    {
        var cases = new (string wall, Vector3 start, Vector3 expected)[]
        {
            ("+X (red's, the player's spawn)", new Vector3(15.99f, 0.97f, 7.91f), new Vector3(23.8f, 16.72f, 7.91f)),
            ("-X", new Vector3(-15f, 0.97f, -2f), new Vector3(-23.8f, 16.72f, -2f)),
            ("-Z", new Vector3(3f, 0.97f, -10f), new Vector3(3f, 16.72f, -17.9f)),
            ("+Z", new Vector3(-4f, 0.97f, 21f), new Vector3(-4f, 16.72f, 29.7f)),
        };
        foreach (var c in cases)
        {
            Vector3 at = DriverViewCamera.Place(c.start, -17.8f, 17.8f, -11.9f, 23.7f);
            checks.That((at - c.expected).magnitude <= Near,
                $"place: a start by the {c.wall} wall puts the driver at {Show(at)}, not {Show(c.expected)}");
        }
    }

    private static void SavedView(ValidationUtil.Checks checks)
    {
        string[] keys = { CameraViewSettings.ViewPrefKey, CameraViewSettings.FollowRobotPrefKey };
        var had = keys.ToDictionary(k => k, PlayerPrefs.HasKey);
        var was = keys.ToDictionary(k => k, k => PlayerPrefs.GetInt(k, 0));
        try
        {
            void Set(int? view, int? follow)
            {
                if (view.HasValue) PlayerPrefs.SetInt(keys[0], view.Value); else PlayerPrefs.DeleteKey(keys[0]);
                if (follow.HasValue) PlayerPrefs.SetInt(keys[1], follow.Value); else PlayerPrefs.DeleteKey(keys[1]);
            }
            var cases = new (string what, int? view, int? follow, CameraView expected)[]
            {
                ("nothing saved", null, null, CameraView.Free),
                ("only the old follow on", null, 1, CameraView.Follow),
                ("only the old follow off", null, 0, CameraView.Free),
                ("Driver saved, the old follow on", 2, 1, CameraView.Driver),
                ("Free saved, the old follow on", 0, 1, CameraView.Free),
                ("7 saved, no view", 7, null, CameraView.Free),
            };
            foreach (var c in cases)
            {
                Set(c.view, c.follow);
                CameraView read = CameraViewSettings.View;
                checks.That(read == c.expected, $"saved view: {c.what} reads as {read}, not {c.expected}");
            }
            Set(null, 1);
            CameraViewSettings.View = CameraView.Driver;
            checks.That(CameraViewSettings.View == CameraView.Driver && PlayerPrefs.GetInt(keys[0], -1) == (int)CameraView.Driver,
                $"saved view: setting Driver saves it under {keys[0]} and reads back ({CameraViewSettings.View})");
            CameraView[] order = { CameraView.Free, CameraView.Follow, CameraView.Driver, CameraView.Free };
            checks.That(Enumerable.Range(0, 3).All(i => CameraViewSettings.Next(order[i]) == order[i + 1]),
                "saved view: the button goes Free, Follow, Driver, then Free again");
        }
        finally
        {
            foreach (string k in keys)
                if (had[k]) PlayerPrefs.SetInt(k, was[k]); else PlayerPrefs.DeleteKey(k);
            PlayerPrefs.Save();
        }
    }

    private static void Built(ValidationUtil.Checks checks, StringBuilder table, string scenePath)
    {
        EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        string field = System.IO.Path.GetFileNameWithoutExtension(scenePath);
        CameraViewToggle toggle = Object.FindAnyObjectByType<CameraViewToggle>(FindObjectsInactive.Include);
        checks.That(toggle != null, $"{field}: no camera button");
        if (toggle == null) return;
        var so = new SerializedObject(toggle);
        Camera free = so.FindProperty("freeCamera").objectReferenceValue as Camera;
        Camera chase = so.FindProperty("chaseCamera").objectReferenceValue as Camera;
        Camera driver = so.FindProperty("driverCamera").objectReferenceValue as Camera;
        checks.That(free != null && free.GetComponent<TouchCameraController>() != null &&
                    chase != null && chase.GetComponent<RobotChaseCamera>() != null &&
                    driver != null && driver.GetComponent<DriverViewCamera>() != null && driver != free && driver != chase,
            $"{field}: the camera button is wired to the free, follow and driver's cameras ({Named(free)}, {Named(chase)}, {Named(driver)})");
        if (driver == null) return;
        checks.That(!driver.enabled && driver.CompareTag("MainCamera") && driver.GetComponent<AudioListener>() == null,
            $"{field}: the driver's camera is saved off ({!driver.enabled}), tagged MainCamera ({driver.tag}), with no AudioListener");

        RobotSpawner spawner = Object.FindAnyObjectByType<RobotSpawner>();
        Physics.SyncTransforms();
        bool walls = RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);
        checks.That(spawner != null && walls, $"{field}: Fixture: a RobotSpawner ({spawner != null}) and the walls ({walls})");
        if (spawner == null || !walls) return;
        Vector3 start = spawner.SpawnPosition, at = driver.transform.position;
        // Red's wall by the loaders, not by the spawner, so a camera behind the wrong wall cannot pass.
        Vector3 redWay = RedWay();
        bool behindRed = redWay.x > 0f ? at.x >= maxX + DriverViewCamera.BehindWall - Near : at.x <= minX - DriverViewCamera.BehindWall + Near;
        Vector3 toStart = (start - at).normalized;
        checks.That(behindRed && Mathf.Abs(at.z - start.z) <= Near && Mathf.Abs(at.y - (DriverViewCamera.FloorY + DriverViewCamera.EyeHeight)) <= Near &&
                    Vector3.Angle(driver.transform.forward, toStart) <= 0.5f,
            $"{field}: the driver's camera is saved at {Show(at)}, behind red's wall ({behindRed}) level with the spawn {Show(start)}, " +
            $"{DriverViewCamera.EyeHeight} over the floor, {Vector3.Angle(driver.transform.forward, toStart):F1} degrees off looking at the spawn");
        table.Append($"\n{field}: the driver stands at {Show(at)} for a spawn at {Show(start)}");
    }

    // Which way red's side is from the middle: towards its loaders' spawn points (a field part's own transform
    // sits at the field FBX's origin).
    private static Vector3 RedWay()
    {
        MatchLoaderController[] red = Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None)
            .Where(l => l.Alliance == Alliance.Red).ToArray();
        if (red.Length == 0) return Vector3.zero;
        Vector3 mean = red.Aggregate(Vector3.zero, (s, l) => s + (l.SpawnAnchor != null ? l.SpawnAnchor.position : l.transform.position)) / red.Length;
        Vector3 way = mean - PlayRobot.FieldCentre();
        way.y = 0f;
        return way;
    }

    private static string Named(Object o) => o != null ? o.name : "none";
    private static string Show(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";

    // ---- The Play session ----------------------------------------------------------------------

    private const string HadViewKey = Name + ".HadView";
    private const string ViewKey = Name + ".View";

    static CameraViewSessionValidation() => Register(Name, Session, Restore, 300);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        SessionState.SetBool(HadViewKey, PlayerPrefs.HasKey(CameraViewSettings.ViewPrefKey));
        SessionState.SetInt(ViewKey, PlayerPrefs.GetInt(CameraViewSettings.ViewPrefKey, 0));
        CameraViewSettings.View = CameraView.Free;
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name);
    }

    private static void Restore()
    {
        RestoreSelectedModel(Name);
        if (SessionState.GetBool(HadViewKey, false)) PlayerPrefs.SetInt(CameraViewSettings.ViewPrefKey, SessionState.GetInt(ViewKey, 0));
        else PlayerPrefs.DeleteKey(CameraViewSettings.ViewPrefKey);
        PlayerPrefs.Save();
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "letting the robot land";
        foreach (object _ in Hold(Rest)) yield return null;

        CameraViewToggle toggle = Object.FindAnyObjectByType<CameraViewToggle>();
        var so = toggle != null ? new SerializedObject(toggle) : null;
        Camera free = so?.FindProperty("freeCamera").objectReferenceValue as Camera;
        Camera chase = so?.FindProperty("chaseCamera").objectReferenceValue as Camera;
        Camera driver = so?.FindProperty("driverCamera").objectReferenceValue as Camera;
        DriverViewCamera driverView = driver != null ? driver.GetComponent<DriverViewCamera>() : null;
        RobotSpawner spawner = Object.FindObjectsByType<RobotSpawner>(FindObjectsSortMode.None).FirstOrDefault(s => s.SpawnedRobot != null);
        GameObject robot = spawner != null ? spawner.SpawnedRobot : null;
        RobotMotorController motor = robot != null ? robot.GetComponentInChildren<RobotMotorController>() : null;
        bool walls = RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);
        Claim(toggle != null && free != null && chase != null && driverView != null && motor != null && walls,
            $"Fixture: the camera button and its three cameras, the player's robot and its drivetrain, the walls " +
            $"({toggle != null}, {Named(free)}, {Named(chase)}, {Named(driver)}, {(robot != null ? robot.name : "no robot")}, {walls})");
        if (toggle == null || free == null || chase == null || driverView == null || motor == null || !walls) yield break;
        ArticulationBody[] bodies = robot.GetComponentsInChildren<ArticulationBody>();
        Button button = toggle.GetComponent<Button>();

        string On() => $"free {free.enabled}/{free.GetComponent<TouchCameraController>().enabled}, " +
                       $"follow {chase.enabled}/{chase.GetComponent<RobotChaseCamera>().enabled}, driver {driver.enabled}/{driverView.enabled}";
        bool Only(Camera cam, Behaviour controller) =>
            new[] { free, chase, driver }.All(c => c.enabled == (c == cam)) &&
            new Behaviour[] { free.GetComponent<TouchCameraController>(), chase.GetComponent<RobotChaseCamera>(), driverView }
                .All(b => b.enabled == (b == controller));
        Claim(toggle.Showing == CameraView.Free && Only(free, free.GetComponent<TouchCameraController>()),
            $"with Free saved, the field starts in the free view, only its camera and controller on ({On()})");

        Doing = "pressing the camera button to the follow view";
        button.onClick.Invoke();
        foreach (object _ in Hold(0.2f)) yield return null;
        Claim(toggle.Showing == CameraView.Follow && CameraViewSettings.View == CameraView.Follow && Only(chase, chase.GetComponent<RobotChaseCamera>()),
            $"one press: the follow view, only its camera and controller on, and saved ({toggle.Showing}, saved {CameraViewSettings.View}; {On()})");

        // Away from the start, so a driver's camera placed from where the robot is now cannot pass for one placed
        // from its start.
        Doing = "driving away from the start";
        Vector3 inward = PlayRobot.FieldCentre() - robot.transform.position;
        float ahead = Vector3.Dot(motor.DriveForwardWorld, inward) >= 0f ? 1f : -1f;
        foreach (object _ in Hold(1.5f, () => motor.SetManualInput(0.7f * ahead, 0f))) yield return null;
        foreach (object _ in Hold(Rest, () => motor.SetManualInput(0f, 0f))) yield return null;
        Vector3 start = spawner.SpawnPosition;
        float away = PlayRobot.Planar(start, Middle(bodies, robot));
        Claim(away >= AwayAtLeast, $"Fixture: the robot was driven {away:F1} from its start before the switch (at least {AwayAtLeast})");

        Doing = "pressing the camera button to the driver's view";
        button.onClick.Invoke();
        foreach (object _ in Hold(0.6f)) yield return null;
        Claim(toggle.Showing == CameraView.Driver && CameraViewSettings.View == CameraView.Driver && Only(driver, driverView),
            $"two presses: the driver's view, only its camera and controller on, and saved ({toggle.Showing}, saved {CameraViewSettings.View}; {On()})");
        Vector3 stands = driver.transform.position;
        float eyes = DriverViewCamera.FloorY + DriverViewCamera.EyeHeight;
        Vector3 redWay = RedWay();
        bool behindRed = redWay.x > 0f ? stands.x >= maxX + DriverViewCamera.BehindWall - Near : stands.x <= minX - DriverViewCamera.BehindWall + Near;
        Claim(driverView.Following != null && behindRed && Mathf.Abs(stands.z - start.z) <= Near && Mathf.Abs(stands.y - eyes) <= Near,
            $"the driver's camera stands behind red's wall ({behindRed}), {DriverViewCamera.BehindWall} out, level with the robot's START " +
            $"(z {stands.z:F2}; the start {start.z:F2}, the robot now {Middle(bodies, robot).z:F2}) at {eyes:F2} high: {Show(stands)}");

        Doing = "driving about in the driver's view";
        Quaternion lookedAt = driver.transform.rotation;
        float moved = 0f, turned = 0f, worst = 0f;
        string left = null;
        void Watch()
        {
            moved = Mathf.Max(moved, (driver.transform.position - stands).magnitude);
            turned = Mathf.Max(turned, Quaternion.Angle(lookedAt, driver.transform.rotation));
            Vector3 v = driver.WorldToViewportPoint(Middle(bodies, robot));
            worst = Mathf.Max(worst, Mathf.Max(Mathf.Abs(v.x - 0.5f), Mathf.Abs(v.y - 0.5f)));
            if (left == null && (v.z <= 0f || v.x < 0f || v.x > 1f || v.y < 0f || v.y > 1f)) left = $"at {Time.time:F1} s: {v.x:F2}, {v.y:F2}, {v.z:F1} deep";
        }
        Vector3 before = Middle(bodies, robot);
        foreach (object _ in Hold(2f, () => { motor.SetManualInput(0.6f * ahead, 0.4f); Watch(); })) yield return null;
        foreach (object _ in Hold(1.5f, () => { motor.SetManualInput(-0.5f * ahead, -0.3f); Watch(); })) yield return null;
        foreach (object _ in Hold(Rest, () => { motor.SetManualInput(0f, 0f); Watch(); })) yield return null;
        float drove = PlayRobot.Planar(before, Middle(bodies, robot));
        Vector3 rest = driver.WorldToViewportPoint(Middle(bodies, robot));
        float offCentre = Mathf.Max(Mathf.Abs(rest.x - 0.5f), Mathf.Abs(rest.y - 0.5f));
        Claim(moved <= Near, $"the driver's camera never moved while the robot was driven {drove:F1} about ({moved:F3} at most)");
        Claim(turned >= TurnedAtLeast, $"...it turned to follow the robot ({turned:F1} degrees at most from where it first looked; at least {TurnedAtLeast})");
        Claim(left == null, $"...the robot never left its view ({left ?? "it did not"}; {worst:F2} off the middle at most)");
        Claim(rest.z > 0f && offCentre <= Centred,
            $"...and once the robot stopped it was in the middle of the view: {offCentre:F3} off (at most {Centred}), {rest.z:F1} away");

        Doing = "pressing the camera button back to the free view";
        button.onClick.Invoke();
        foreach (object _ in Hold(0.2f)) yield return null;
        Claim(toggle.Showing == CameraView.Free && CameraViewSettings.View == CameraView.Free && Only(free, free.GetComponent<TouchCameraController>()),
            $"three presses: back to the free view, only its camera and controller on, and saved ({toggle.Showing}, saved {CameraViewSettings.View}; {On()})");
    }

    // The robot's centre of mass, as the driver's camera aims at it.
    private static Vector3 Middle(ArticulationBody[] bodies, GameObject robot) =>
        DrivetrainTuning.TryMeasureCompositeCom(bodies, out Vector3 centre) ? centre : robot.transform.position;
}
