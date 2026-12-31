using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.OnScreen;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using Scene = UnityEngine.SceneManagement.Scene;

// One-click builder for the field scene's on-screen controller: the full VEX V5 button set
// laid out around the two existing joysticks, plus the Reset / Home / Camera row at the top center.
//
//   - L1/L2 stacked at the top-left, R1/R2 at the top-right (shoulder/trigger positions)
//   - two four-button diamonds between the joysticks along the bottom center:
//     arrows (Up/Down/Left/Right) on the left, X/B/A/Y on the right (VEX arrangement:
//     X top, B right, A bottom, Y left)
//   - Home (relocated from the top-left corner, which the shoulders now occupy) and a new
//     Reset button that reloads the scene.
//   - a camera button under them that steps through the three views, plus the ChaseCamera
//     object (the robot follow view) and the DriverCamera object (the driver's view from behind
//     the wall) it switches between.
//
// Every button is an OnScreenButton writing a synthetic <Gamepad> control (leftShoulder,
// buttonNorth, dpad/up, ...), the same mechanism the OnScreenSticks already use. The button
// actions live in Assets/RobotControls.inputactions; ButtonRouter routes them to robot mechanisms.
//
// Incremental / idempotent: objects are found-or-created and updated IN PLACE (never destroyed
// and recreated), so re-running only touches what changed, preserves object identities that
// ControlsAppearance references, and produces a byte-identical scene when nothing changed.
//
// Usage: Tools > RoboSim > Scenes > Build Drive Controls. Batch: -executeMethod BuildDriveControls.RunBatch.
public static class BuildDriveControls
{
    // Cluster + control-path layout, all at the 1920x1080 canvas reference resolution.
    private const string ShoulderLeftName = "ShoulderButtonsLeft";
    private const string ShoulderRightName = "ShoulderButtonsRight";
    private const string PadLeftName = "ButtonPadLeft";
    private const string PadRightName = "ButtonPadRight";

    private const string ChaseCameraName = "ChaseCamera";
    public const string DriverCameraName = "DriverCamera";

    // Authored framing for the chase camera, WRITTEN ON EVERY RUN.
    //
    // These live as serialized values on the camera object, so editing the field defaults in
    // RobotChaseCamera.cs reaches a fresh camera and nothing else — a scene that already has one keeps
    // whatever was serialized the day it was created. That is why two rounds of framing changes
    // appeared to do nothing. Setting them here makes re-running this tool the way to apply a change,
    // which is what every other number in this file already does.
    //
    // The trade: hand-tuning these in the Inspector is overwritten by a re-run. Tune them here
    // instead. The knobs the tool doesn't author (pitch, zoom range) are left alone.
    private const float ChaseCameraDistance = 10f;   // ~1 m back, about three robot-widths
    private const float ChaseCameraStartYaw = 0f;    // straight behind the robot's measured drive-forward

    // Smoothing, and why it is small. Mathf.SmoothDampAngle needs roughly 2.5x its smoothTime to
    // settle, so the old 0.25 s heading damp kept the WORLD rotating for ~0.63 s after the robot
    // had physically stopped. Drivers read that as the robot still turning: tapping a turn key for
    // 100 ms looked like half a second of movement, and most of the tail was this, not the
    // drivetrain. 0.12 s settles in ~0.30 s, which still damps a fast pivot without pretending
    // motion continues after it has ended.
    private const float ChaseCameraFollowSmooth = 0.09f;
    private const float ChaseCameraHeadingSmooth = 0.12f;

    // How far above the robot's centre of mass the camera aims, as a fraction of the robot's own
    // height. A fraction, not the absolute 1.5 units this used to be: mass sits low in a robot, so
    // an absolute rise that framed a bare drivetrain landed on a lifted robot's roof. 0.25 puts
    // the aim just above the chassis's geometric centre, so the bot sits slightly low in frame and
    // you can see where it is driving.
    private const float ChaseCameraFocusHeightFraction = 0.25f;

    // The three top-of-screen buttons — Reset | Home | Camera View — laid out as one evenly spaced
    // row centred on the top edge. Each is anchored AND pivoted at top-centre and offset by a whole
    // pitch, so the row stays centred and evenly gapped at any canvas width; the earlier layout
    // pivoted the pair against the centre line and hung the camera button off the end, which read as
    // two buttons plus an afterthought.
    //
    // Icons, not words (Connor, 2026-12-02): a circular arrow, a house and a camera, which leaves the
    // room either side of the row to the match score (MatchHud).
    private const float TopButtonY = -24f;
    private const float TopButtonGap = 12f;
    private static readonly Vector2 TopButtonSize = new Vector2(96f, 64f);
    private static readonly float TopButtonPitch = TopButtonSize.x + TopButtonGap;
    private static readonly Vector2 TopIconSize = new Vector2(40f, 40f);

    // Match Load, the row's second line, centred under Home. With Match Timer on, MatchHud puts the
    // clock here and moves this down a line.
    private static readonly Vector2 MatchLoadButtonSize = new Vector2(180f, 64f);
    private static readonly float MatchLoadButtonY = TopButtonY - TopButtonSize.y - TopButtonGap;

    private static readonly Vector2 ShoulderButtonSize = new Vector2(180f, 72f);
    private static readonly Vector2 PadButtonSize = new Vector2(90f, 90f);
    private static readonly Vector2 PadClusterSize = new Vector2(300f, 300f);
    private const float PadClusterCenterOffsetX = 230f; // pad centers sit this far from screen center
    private const float PadClusterBottomY = 30f;
    private const float PadButtonSpread = 105f;         // diamond arm length from the cluster center

    [MenuItem("Tools/RoboSim/Scenes/Build Drive Controls", false, 3)]
    private static void BuildInteractive()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            Debug.Log("Build Drive Controls: cancelled at the save prompt; nothing changed.");
            return;
        }
        Build();
    }

    // Batch entry point for -executeMethod: throws on failure (nonzero exit).
    public static void RunBatch()
    {
        Build();
    }

    private static void Build()
    {
        // The generated sprites and fonts this tool draws the controls from. Build Home Screen has
        // always made these and this tool has always assumed it ran first, which held right up until
        // a NEW sprite was added — the d-pad's arrow — and Build Drive Controls on its own set every
        // arrow Image to a null sprite. A control that renders as nothing is the quiet kind of
        // failure, and both calls are no-ops once the assets exist.
        HomeThemeSprites.EnsureAll();
        HomeThemeFonts.EnsureAll();

        // Where the user was, so they can be put back. Without this the tool left MainScene open,
        // and since Play starts in whatever scene is open, running it silently changed which field
        // you land in — which looks like the app changed its mind about the lite field.
        string previousScenePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;

        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GameObject canvasGo = FindRootCanvas(scene);
        if (canvasGo == null)
            throw new System.InvalidOperationException(
                $"Build Drive Controls: no root 'Canvas' object in {RoboSimPaths.MainScene}.");

        EnsureTopBarButtons(canvasGo);
        EnsureMatchLoadButton(canvasGo);
        EnsureMatchLoadPicker(canvasGo);
        Camera chaseCamera = EnsureChaseCamera(scene, out Camera freeCamera);
        Camera driverCamera = EnsureDriverCamera(scene, freeCamera);
        EnsureCameraViewButton(canvasGo, freeCamera, chaseCamera, driverCamera);
        BuildShoulderClusters(canvasGo);
        BuildDiamondPads(canvasGo);
        string appearanceStatus = EnsureControlsAppearance(scene, out _);

        EditorSceneManager.MarkSceneDirty(scene);
        if (!EditorSceneManager.SaveScene(scene))
            throw new System.InvalidOperationException($"Build Drive Controls: failed to save {RoboSimPaths.MainScene}.");

        // LiteScene is DERIVED from this scene, so it is now behind — its controls are whatever
        // they were the last time it was built. The setting that picks it is a checkbox in the app,
        // so the stale copy is what a player with "Lite Field" on actually drives in; the symptom is
        // controls that revert to the old look the moment you press Drive.
        string liteStatus = System.IO.File.Exists(RoboSimPaths.LiteScene)
            ? " LiteScene is derived from this scene and is now out of date — run " +
              "Tools > RoboSim > Scenes > Build Lite Field Scene to bring it along."
            : string.Empty;

        // Interactive runs put the user back where they were, like the other two scene builders.
        if (!string.IsNullOrEmpty(previousScenePath) && previousScenePath != RoboSimPaths.MainScene)
            EditorSceneManager.OpenScene(previousScenePath, OpenSceneMode.Single);

        Debug.Log("Build Drive Controls: Reset | Home | Camera row at top center, L1/L2 + R1/R2 shoulders, " +
                  $"arrow + XBAY diamonds updated in place in {RoboSimPaths.MainScene}; controls appearance {appearanceStatus}; " +
                  $"{ChaseCameraName} + {DriverCameraName} + camera view button wired. Scene saved.{liteStatus}");
    }

    // --- Home + Reset -------------------------------------------------------------------------

    // Home sits in the MIDDLE of the top row with Reset to its left and the camera toggle to its
    // right. Home is created by Build Home Screen; Reset is created here. Both are reused in place —
    // never destroyed — so re-running keeps their wiring and identities.
    private static void EnsureTopBarButtons(GameObject canvasGo)
    {
        Transform home = canvasGo.transform.Find("HomeButton");
        if (home != null)
        {
            PlaceInTopRow((RectTransform)home, 0f);
            // Re-themed here as well as in Build Home Screen so neither tool has to have run first
            // for the row to come out consistent. ApplyButtonTheme is find-or-add, so this is free.
            BuildHomeScene.ApplyButtonTheme(home.gameObject, BuildHomeScene.AccentColor);
            EnsureIcon(home.gameObject, HomeThemeSprites.HomeIconSprite);
        }
        else
        {
            Debug.LogWarning("Build Drive Controls: no HomeButton on the Canvas — run " +
                             "Tools > RoboSim > Scenes > Build Home Screen first to create it.");
        }

        bool created = canvasGo.transform.Find("ResetButton") == null;
        Button resetButton = EnsureThemedButton(canvasGo.transform, "ResetButton", BuildHomeScene.AccentColor);
        EnsureIcon(resetButton.gameObject, HomeThemeSprites.ResetIconSprite);
        PlaceInTopRow((RectTransform)resetButton.transform, -TopButtonPitch);

        // Reloading the active scene IS the reset. Wire the nav listener only when the button is
        // first created, so re-runs don't stack duplicate persistent listeners.
        SceneNavButton nav = resetButton.GetComponent<SceneNavButton>();
        if (nav == null) nav = resetButton.gameObject.AddComponent<SceneNavButton>();
        nav.sceneName = "SampleScene";
        if (created)
            UnityEventTools.AddPersistentListener(resetButton.onClick, nav.Load);
        WireResetKey(resetButton.gameObject);
    }

    // Tab presses Reset (ResetKey, the Restart action).
    private static void WireResetKey(GameObject resetButton)
    {
        ResetKey key = EnsureComponent<ResetKey>(resetButton);
        var so = new SerializedObject(key);
        SerializedProperty restart = so.FindProperty("restart");
        InputActionReference action = UrdfPostProcessor.LoadActionReference("Restart");
        if (action == null) throw new System.InvalidOperationException("Build Drive Controls: RobotControls has no Restart action.");
        restart.objectReferenceValue = action;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // Batch: only the Reset key and the driver's camera (behind the player's start), on both field scenes as they are,
    // with nothing else rebuilt.
    public static void RunBatchResetKeyAndCamera()
    {
        foreach (string path in new[] { RoboSimPaths.LiteScene, RoboSimPaths.MainScene })
        {
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            Transform reset = FindRootCanvas(scene)?.transform.Find("ResetButton");
            if (reset == null) throw new System.InvalidOperationException($"Build Drive Controls: no ResetButton in {path}.");
            WireResetKey(reset.gameObject);
            EnsureDriverCamera(scene, null);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new System.InvalidOperationException($"Failed to save {path}.");
        }
    }

    // Slot one button into the top row, `slot` pitches either side of the centre line.
    //
    // internal because Build Home Screen creates the Home button and must place it identically —
    // it is the single authority for the row's geometry, and BuildHomeScene.PositionHomeButton
    // calls straight through to it rather than keeping a second copy of these numbers.
    internal static void PlaceInTopRow(RectTransform rect, float slotOffsetX)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(slotOffsetX, TopButtonY);
        rect.sizeDelta = TopButtonSize;
    }

    // Manual match-load trigger, centred directly under the top row. MatchLoadButton
    // hides it at runtime while Automatic Matchloading (Settings) is on, wires its own onClick,
    // and enables it only while a loader can actually spawn — nothing to wire here.
    private static void EnsureMatchLoadButton(GameObject canvasGo)
    {
        Button button = EnsureButton(canvasGo.transform, "MatchLoadButton", "Match Load", 28f, BuildHomeScene.AccentColor);
        RectTransform rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, MatchLoadButtonY);
        rect.sizeDelta = MatchLoadButtonSize;
        EnsureComponent<MatchLoadButton>(button.gameObject);
    }

    // The match-load picker, the size of a top-row button, a gap right of Match Load: the button wearing
    // the load the loaders drop, which opens the panel of all eight (MatchLoadPicker builds the drawings
    // and the panel at runtime from what is wired here). MatchHud moves it with Match Load.
    private static void EnsureMatchLoadPicker(GameObject canvasGo)
    {
        GameObject root = EnsureChild(canvasGo.transform, "MatchLoadPicker");
        RectTransform rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(MatchLoadButtonSize.x / 2f + TopButtonGap + TopButtonSize.x / 2f, MatchLoadButtonY);
        rect.sizeDelta = TopButtonSize;

        Button chip = EnsureThemedButton(root.transform, "Chip", BuildHomeScene.AccentColor);
        RectTransform chipRect = (RectTransform)chip.transform;
        chipRect.anchorMin = Vector2.zero;
        chipRect.anchorMax = Vector2.one;
        chipRect.offsetMin = chipRect.offsetMax = Vector2.zero;

        MatchLoadPicker picker = EnsureComponent<MatchLoadPicker>(root);
        SerializedObject so = new SerializedObject(picker);
        so.FindProperty("chip").objectReferenceValue = chip;
        so.FindProperty("fill").objectReferenceValue = HomeThemeSprites.Button;
        so.FindProperty("panel").objectReferenceValue = HomeThemeSprites.Panel;
        so.FindProperty("pinHalf").objectReferenceValue = HomeThemeSprites.PinHalfSprite;
        so.FindProperty("outline").objectReferenceValue = HomeThemeSprites.OutlineSprite;
        so.FindProperty("chevron").objectReferenceValue = HomeThemeSprites.Arrow;
        so.FindProperty("font").objectReferenceValue = HomeThemeFonts.Regular;
        so.FindProperty("panelColour").colorValue = BuildHomeScene.PanelColor;
        so.FindProperty("tileColour").colorValue = BuildHomeScene.NeutralColor;
        so.FindProperty("chosenColour").colorValue = BuildHomeScene.SelectedColor;
        so.FindProperty("textColour").colorValue = BuildHomeScene.TextColor;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // --- Camera views -----------------------------------------------------------------------

    // The robot follow view is a SECOND camera rather than another mode bolted onto the main one,
    // so each view keeps its own pose and lens: switching back to the free camera returns you
    // exactly where you left it, with no state to reconstruct.
    //
    // It deliberately gets NO AudioListener — a scene may only have one, and the main camera keeps
    // it — and no UniversalAdditionalCameraData, which URP adds itself, with base-camera defaults,
    // the first time it renders a camera that lacks one.
    //
    // Reused in place like everything else here, so re-running never duplicates the camera and
    // never resets settings tuned by hand in the Inspector.
    private static Camera EnsureChaseCamera(Scene scene, out Camera freeCamera)
    {
        freeCamera = FindFreeCamera(scene);
        if (freeCamera == null)
            Debug.LogWarning($"Build Drive Controls: no camera with a TouchCameraController in {RoboSimPaths.MainScene} — " +
                             "the camera view button will be created but left unwired.");

        GameObject go = FindRootObject(scene, ChaseCameraName);
        bool created = go == null;
        if (created) go = new GameObject(ChaseCameraName); // OpenScene(Single) made this the active scene

        Camera cam = EnsureComponent<Camera>(go);
        RobotChaseCamera chase = EnsureComponent<RobotChaseCamera>(go);

        // Re-apply the authored framing every run — see ChaseCameraDistance for why the field
        // defaults alone can't reach a camera that already exists.
        SerializedObject chaseSo = new SerializedObject(chase);
        chaseSo.FindProperty("distance").floatValue = ChaseCameraDistance;
        chaseSo.FindProperty("startYawOffset").floatValue = ChaseCameraStartYaw;
        chaseSo.FindProperty("followSmoothTime").floatValue = ChaseCameraFollowSmooth;
        chaseSo.FindProperty("headingSmoothTime").floatValue = ChaseCameraHeadingSmooth;
        chaseSo.FindProperty("focusHeightFraction").floatValue = ChaseCameraFocusHeightFraction;
        chaseSo.ApplyModifiedPropertiesWithoutUndo();

        // Tagged MainCamera so Camera.main keeps resolving while the free camera is switched off.
        // Only ever one of the two is enabled, so the shared tag is never ambiguous.
        go.tag = "MainCamera";

        // Only on creation: match the main camera's lens and start from its pose, so the very first
        // frame — before the follow camera anchors onto the robot — looks like the scene the user
        // already knows. Re-runs leave both alone.
        if (created && freeCamera != null)
        {
            cam.fieldOfView = freeCamera.fieldOfView;
            cam.nearClipPlane = freeCamera.nearClipPlane;
            cam.farClipPlane = freeCamera.farClipPlane;
            cam.clearFlags = freeCamera.clearFlags;
            cam.backgroundColor = freeCamera.backgroundColor;
            cam.cullingMask = freeCamera.cullingMask;
            go.transform.SetPositionAndRotation(freeCamera.transform.position, freeCamera.transform.rotation);
        }

        // The scene is always SAVED in the free view; CameraViewToggle applies the player's saved
        // choice in Awake, before the first frame renders.
        cam.enabled = false;
        return cam;
    }

    // The driver's view (Connor 12-26): a THIRD camera, for the same reason the follow view is a second
    // one. Like it, no AudioListener and tagged MainCamera, enabled only by CameraViewToggle. DriverViewCamera
    // places it at Play from the robot's start; the pose saved here is that place for the spawner's spot, so
    // the Scene view shows where the driver stands. Re-derived every run, not hand-tuned.
    private static Camera EnsureDriverCamera(Scene scene, Camera freeCamera)
    {
        GameObject go = FindRootObject(scene, DriverCameraName);
        bool created = go == null;
        if (created) go = new GameObject(DriverCameraName);

        Camera cam = EnsureComponent<Camera>(go);
        EnsureComponent<DriverViewCamera>(go);
        go.tag = "MainCamera";
        if (created && freeCamera != null)
        {
            cam.fieldOfView = freeCamera.fieldOfView;
            cam.nearClipPlane = freeCamera.nearClipPlane;
            cam.farClipPlane = freeCamera.farClipPlane;
            cam.clearFlags = freeCamera.clearFlags;
            cam.backgroundColor = freeCamera.backgroundColor;
            cam.cullingMask = freeCamera.cullingMask;
        }

        RobotSpawner spawner = Object.FindAnyObjectByType<RobotSpawner>();
        Physics.SyncTransforms(); // the walls' bounds, in edit mode
        if (spawner != null && RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
        {
            Vector3 start = spawner.SpawnPosition;
            Vector3 at = DriverViewCamera.Place(start, minX, maxX, minZ, maxZ);
            go.transform.SetPositionAndRotation(at, Quaternion.LookRotation(start - at, Vector3.up));
        }
        else Debug.LogWarning($"Build Drive Controls: no RobotSpawner or no field walls in {RoboSimPaths.MainScene}, so " +
                              $"{DriverCameraName} is left where it was; it still places itself at Play if they turn up.");

        cam.enabled = false;
        return cam;
    }

    // Camera view switch — the right-hand slot of the top row, opposite Reset.
    private static void EnsureCameraViewButton(GameObject canvasGo, Camera freeCamera, Camera chaseCamera, Camera driverCamera)
    {
        Button button = EnsureThemedButton(canvasGo.transform, "CameraViewButton", BuildHomeScene.AccentColor);
        EnsureIcon(button.gameObject, HomeThemeSprites.CameraIconSprite);
        PlaceInTopRow((RectTransform)button.transform, TopButtonPitch);

        CameraViewToggle toggle = EnsureComponent<CameraViewToggle>(button.gameObject);
        SerializedObject so = new SerializedObject(toggle);
        so.FindProperty("freeCamera").objectReferenceValue = freeCamera;
        so.FindProperty("chaseCamera").objectReferenceValue = chaseCamera;
        so.FindProperty("driverCamera").objectReferenceValue = driverCamera;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // The free-look camera is whichever camera carries the TouchCameraController — that component
    // defines the view, so this keeps working if the object is ever renamed.
    private static Camera FindFreeCamera(Scene scene)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            TouchCameraController controller = root.GetComponentInChildren<TouchCameraController>(true);
            if (controller != null) return controller.GetComponent<Camera>();
        }
        return null;
    }

    private static GameObject FindRootObject(Scene scene, string name)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.name == name) return root;
        }
        return null;
    }

    // --- Shoulder buttons ---------------------------------------------------------------------

    private static void BuildShoulderClusters(GameObject canvasGo)
    {
        // Left: anchored to the top-left corner, L1 above L2 (VEX shoulder stack).
        GameObject left = EnsureClusterRoot(canvasGo.transform, ShoulderLeftName,
            new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -40f),
            new Vector2(ShoulderButtonSize.x, ShoulderButtonSize.y * 2f + 20f));
        EnsureShoulderButton(left.transform, "ButtonL1", "L1", new Vector2(0f, 1f), Vector2.zero,
            "<Gamepad>/leftShoulder");
        EnsureShoulderButton(left.transform, "ButtonL2", "L2", new Vector2(0f, 1f),
            new Vector2(0f, -(ShoulderButtonSize.y + 20f)), "<Gamepad>/leftTrigger");

        GameObject right = EnsureClusterRoot(canvasGo.transform, ShoulderRightName,
            new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-40f, -40f),
            new Vector2(ShoulderButtonSize.x, ShoulderButtonSize.y * 2f + 20f));
        EnsureShoulderButton(right.transform, "ButtonR1", "R1", new Vector2(1f, 1f), Vector2.zero,
            "<Gamepad>/rightShoulder");
        EnsureShoulderButton(right.transform, "ButtonR2", "R2", new Vector2(1f, 1f),
            new Vector2(0f, -(ShoulderButtonSize.y + 20f)), "<Gamepad>/rightTrigger");
    }

    private static void EnsureShoulderButton(Transform parent, string name, string label,
        Vector2 anchorAndPivot, Vector2 position, string controlPath)
    {
        Button button = EnsureButton(parent, name, label, 36f, BuildHomeScene.NeutralColor);
        RectTransform rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = anchorAndPivot;
        rect.pivot = anchorAndPivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = ShoulderButtonSize;
        EnsureOnScreenButton(button.gameObject, controlPath);
    }

    // --- Diamond pads ---------------------------------------------------------------------

    private static void BuildDiamondPads(GameObject canvasGo)
    {
        // Left diamond: the four arrows.
        GameObject padLeft = EnsureClusterRoot(canvasGo.transform, PadLeftName,
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(-PadClusterCenterOffsetX, PadClusterBottomY), PadClusterSize);
        EnsureArrowGlyph(EnsurePadButton(padLeft.transform, "PadUp", new Vector2(0f, PadButtonSpread),
            null, "<Gamepad>/dpad/up"), 180f);
        EnsureArrowGlyph(EnsurePadButton(padLeft.transform, "PadDown", new Vector2(0f, -PadButtonSpread),
            null, "<Gamepad>/dpad/down"), 0f);
        EnsureArrowGlyph(EnsurePadButton(padLeft.transform, "PadLeft", new Vector2(-PadButtonSpread, 0f),
            null, "<Gamepad>/dpad/left"), -90f);
        EnsureArrowGlyph(EnsurePadButton(padLeft.transform, "PadRight", new Vector2(PadButtonSpread, 0f),
            null, "<Gamepad>/dpad/right"), 90f);

        // Right diamond: X top, B right, A bottom, Y left — the VEX V5 arrangement.
        GameObject padRight = EnsureClusterRoot(canvasGo.transform, PadRightName,
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(PadClusterCenterOffsetX, PadClusterBottomY), PadClusterSize);
        EnsurePadButton(padRight.transform, "ButtonX", new Vector2(0f, PadButtonSpread), "X",
            "<Gamepad>/buttonNorth");
        EnsurePadButton(padRight.transform, "ButtonB", new Vector2(PadButtonSpread, 0f), "B",
            "<Gamepad>/buttonEast");
        EnsurePadButton(padRight.transform, "ButtonA", new Vector2(0f, -PadButtonSpread), "A",
            "<Gamepad>/buttonSouth");
        EnsurePadButton(padRight.transform, "ButtonY", new Vector2(-PadButtonSpread, 0f), "Y",
            "<Gamepad>/buttonWest");
    }

    // Round pad button (Knob sprite), reused in place. label may be null (arrows use a glyph child).
    private static GameObject EnsurePadButton(Transform parent, string name, Vector2 position,
        string label, string controlPath)
    {
        GameObject go = EnsureChild(parent, name);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = PadButtonSize;

        Image image = EnsureComponent<Image>(go);
        image.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        image.type = Image.Type.Simple;
        image.color = BuildHomeScene.NeutralColor;

        Button button = EnsureComponent<Button>(go);
        button.targetGraphic = image;

        if (!string.IsNullOrEmpty(label))
        {
            TextMeshProUGUI text = EnsureLabel(go.transform, label, 40f);
            text.fontStyle = FontStyles.Bold;
        }

        EnsureOnScreenButton(go, controlPath);
        EnsurePressFeedback(go);
        return go;
    }

    // Arrow glyph for the d-pad, reused in place. The glyph points DOWN, so Up is a 180-degree roll
    // and Left/Right are -90/+90 (positive z rotation is counter-clockwise).
    private static GameObject EnsureArrowGlyph(GameObject padButton, float zRotationDegrees)
    {
        GameObject glyph = EnsureChild(padButton.transform, "Arrow");
        RectTransform rect = (RectTransform)glyph.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(44f, 44f);
        rect.localRotation = Quaternion.Euler(0f, 0f, zRotationDegrees);

        // The generated white arrow, not Unity's builtin UI/Skin/DropdownArrow. That one is a DARK
        // glyph drawn for the light default skin, and an Image tint multiplies into the sprite — so
        // the TextColor set here has been producing a BLACK arrow ever since these were built, while
        // the shoulder and X/B/A/Y buttons beside them draw their labels as white text.
        Image image = EnsureComponent<Image>(glyph);
        image.sprite = HomeThemeSprites.Arrow;
        image.color = BuildHomeScene.TextColor;
        image.raycastTarget = false; // touches belong to the pad button
        return padButton;
    }

    // Empty container carrying the cluster's CanvasGroup (opacity), reused in place.
    private static GameObject EnsureClusterRoot(Transform canvas, string name, Vector2 anchor,
        Vector2 pivot, Vector2 position, Vector2 size)
    {
        GameObject root = EnsureChild(canvas, name);
        RectTransform rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        EnsureComponent<CanvasGroup>(root);
        return root;
    }

    private static void EnsureOnScreenButton(GameObject go, string controlPath)
    {
        OnScreenButton onScreen = EnsureComponent<OnScreenButton>(go);
        SerializedObject so = new SerializedObject(onScreen);
        so.FindProperty("m_ControlPath").stringValue = controlPath;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    // --- Idempotent UI helpers ----------------------------------------------------------------

    private static GameObject EnsureChild(Transform parent, string name)
    {
        Transform existing = parent.Find(name);
        if (existing != null) return existing.gameObject;
        return BuildHomeScene.CreateUIObject(name, parent);
    }

    private static T EnsureComponent<T>(GameObject go) where T : Component
    {
        T component = go.GetComponent<T>();
        return component != null ? component : go.AddComponent<T>();
    }

    // Adds obvious press feedback (sink-in indent + shrink + brighten) to a control button and
    // turns OFF the Button's own ColorTint transition so it doesn't fight the color the feedback
    // writes. Idempotent — find-or-add, safe on re-runs.
    private static void EnsurePressFeedback(GameObject go)
    {
        Button button = go.GetComponent<Button>();
        if (button != null) button.transition = Selectable.Transition.None;
        EnsureComponent<PressFeedback>(go);
    }

    // Find-or-create a labelled Button under parent (Image + Button + "Label" TMP child), reusing
    // and re-theming an existing one rather than duplicating components.
    private static Button EnsureButton(Transform parent, string name, string label, float fontSize, Color color)
    {
        Button button = EnsureThemedButton(parent, name, color);
        EnsureLabel(button.transform, label, fontSize);
        return button;
    }

    // Find-or-create a Button with the app's look and nothing on it yet.
    private static Button EnsureThemedButton(Transform parent, string name, Color color)
    {
        GameObject go = EnsureChild(parent, name);
        // The Button goes on first: ApplyButtonTheme switches its transition off and tunes the press
        // colour to whether the fill is a gradient, so it has to find one already there.
        Button button = EnsureComponent<Button>(go);

        // Handed to the home-screen builder rather than re-implemented here. This factory used to set
        // the sprite and a flat fill itself, so an accent button came out flat navy next to the menu's
        // accent buttons — and next to the Home button sitting in the same row, which IS themed there.
        // Sharing the one function is what keeps the top row reading as one row.
        BuildHomeScene.ApplyButtonTheme(go, color);
        button.targetGraphic = go.GetComponent<Image>();
        return button;
    }

    // Turns a button into an icon button: its "Label" text, if it has one (Build Home Screen makes
    // Home with the word on it), comes off, and an "Icon" image in the label's colour goes in its
    // middle. Find-or-create, so a re-run changes nothing.
    private static void EnsureIcon(GameObject button, Sprite icon)
    {
        Transform label = button.transform.Find("Label");
        if (label != null) Object.DestroyImmediate(label.gameObject);

        GameObject go = EnsureChild(button.transform, "Icon");
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = TopIconSize;

        Image image = EnsureComponent<Image>(go);
        image.sprite = icon;
        image.type = Image.Type.Simple;
        image.preserveAspect = true;
        image.color = BuildHomeScene.TextColor;
        image.raycastTarget = false; // touches belong to the button
    }

    // Find-or-create the "Label" TMP child that fills its parent button.
    private static TextMeshProUGUI EnsureLabel(Transform parent, string label, float fontSize)
    {
        GameObject go = EnsureChild(parent, "Label");
        TextMeshProUGUI text = EnsureComponent<TextMeshProUGUI>(go);
        // The same typeface the home screen uses. This is a second implementation of what
        // BuildHomeScene.CreateText does — the two builders share sprites and palette but not their
        // label factories — so a font set only there would leave the field buttons in LiberationSans
        // beside a menu in Inter.
        text.font = HomeThemeFonts.Regular;
        text.text = label;
        text.fontSize = fontSize;
        text.color = BuildHomeScene.TextColor;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false; // clicks belong to the button, not the label
        RectTransform rect = text.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        return text;
    }

    // --- ControlsAppearance wiring --------------------------------------------------------------

    // (Re)wires the ControlsAppearance component on the field Canvas: joystick + cluster scale
    // targets and the CanvasGroups that carry the opacity setting. Shared with Build Home Screen.
    internal static string EnsureControlsAppearance(Scene sampleScene, out bool changed)
    {
        changed = false;

        GameObject canvasGo = FindRootCanvas(sampleScene);
        if (canvasGo == null) return "skipped (no root Canvas found)";
        RectTransform left = BuildHomeScene.FindDescendantRect(sampleScene, "LeftJoystick_BG");
        RectTransform right = BuildHomeScene.FindDescendantRect(sampleScene, "RightJoystick_BG");
        if (left == null || right == null) return "skipped (joystick objects not found)";

        // CanvasGroups carry the opacity; the authored image alphas must be normalized to 1 so
        // the group value is the single opacity authority (they multiply otherwise).
        var groups = new System.Collections.Generic.List<CanvasGroup>();
        foreach (RectTransform stick in new[] { left, right })
        {
            CanvasGroup group = stick.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = stick.gameObject.AddComponent<CanvasGroup>();
                changed = true;
            }
            groups.Add(group);
            foreach (Image image in stick.GetComponentsInChildren<Image>(true))
            {
                if (Mathf.Approximately(image.color.a, 1f)) continue;
                Color color = image.color;
                color.a = 1f;
                image.color = color;
                changed = true;
            }
        }

        var clusters = new System.Collections.Generic.List<RectTransform>();
        foreach (string name in new[] { ShoulderLeftName, ShoulderRightName, PadLeftName, PadRightName })
        {
            Transform cluster = canvasGo.transform.Find(name);
            if (cluster == null) continue; // Build Drive Controls hasn't run yet
            clusters.Add((RectTransform)cluster);
            CanvasGroup group = cluster.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = cluster.gameObject.AddComponent<CanvasGroup>();
                changed = true;
            }
            groups.Add(group);
        }

        ControlsAppearance appearance = canvasGo.GetComponent<ControlsAppearance>();
        if (appearance == null)
        {
            appearance = canvasGo.AddComponent<ControlsAppearance>();
            changed = true;
        }

        SerializedObject so = new SerializedObject(appearance);
        SerializedProperty joysticksProp = so.FindProperty("joysticks");
        joysticksProp.arraySize = 2;
        joysticksProp.GetArrayElementAtIndex(0).objectReferenceValue = left;
        joysticksProp.GetArrayElementAtIndex(1).objectReferenceValue = right;
        SerializedProperty clustersProp = so.FindProperty("buttonClusters");
        clustersProp.arraySize = clusters.Count;
        for (int i = 0; i < clusters.Count; i++)
            clustersProp.GetArrayElementAtIndex(i).objectReferenceValue = clusters[i];
        SerializedProperty groupsProp = so.FindProperty("opacityGroups");
        groupsProp.arraySize = groups.Count;
        for (int i = 0; i < groups.Count; i++)
            groupsProp.GetArrayElementAtIndex(i).objectReferenceValue = groups[i];
        if (so.ApplyModifiedPropertiesWithoutUndo()) changed = true;

        if (changed) EditorSceneManager.MarkSceneDirty(sampleScene);
        return changed ? "wired" : "already present";
    }

    private static GameObject FindRootCanvas(Scene scene)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.name == "Canvas" && root.GetComponent<Canvas>() != null) return root;
        }
        return null;
    }
}
