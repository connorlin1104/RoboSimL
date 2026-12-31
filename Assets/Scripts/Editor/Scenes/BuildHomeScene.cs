using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using Scene = UnityEngine.SceneManagement.Scene;

// One-click builder for the app's home screen.
//
// Creates Assets/Scenes/HomeScene.unity from scratch each run: a dark URP camera, an overlay
// Canvas (same scaler settings as the field scene), an EventSystem on the Input System UI
// module, and a TMP-based UI (title, Match/Skills/Settings main panel, and a settings panel where
// the player picks a robot model from the RobotModelCatalog and sizes the on-screen joysticks).
// It also:
//   - imports the TMP Essential Resources on first run (asset-only package: no scripts, so
//     no domain reload — safe to keep building in the same run),
//   - creates Assets/Settings/RobotModelCatalog.asset if missing,
//   - registers HomeScene + SampleScene in Build Settings (home first, so it boots the app),
//   - adds a "Home" button to the field scene's Canvas that loads back into HomeScene,
//   - wires ControlsAppearance on the field Canvas (via Build Drive Controls) so the control
//     size/opacity settings take effect there.
//
// Usage: Tools > RoboSim > Scenes > Build Home Screen (safe to re-run; every step skips if already done,
// except the HomeScene itself which is rebuilt). Batch: -executeMethod BuildHomeScene.RunBatch.
public partial class BuildHomeScene
{
    private const string TmpSettingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset";

    // The Input System package's built-in DefaultInputActions asset (same one the field
    // scene's EventSystem uses), resolved via GUID so a package move doesn't break us.
    private const string DefaultInputActionsGuid = "ca9f5fa95ffab41fb9a615ab714db018";

    // An empty marker object carrying this name is created in the scene and checked by
    // HomeSceneIsValid. BUMP IT ON EVERY CHANGE TO THE HOME SCREEN'S APPEARANCE.
    //
    // Why it exists: HomeSceneIsValid is entirely STRUCTURAL — it asks which objects are present
    // and which serialized refs are set. A restyle adds and removes nothing, so a new palette, a
    // different sprite, a font swap, or a component attached to every button all leave every
    // existing check passing. The rebuild is skipped and the redesign silently never ships. That
    // has already happened once on this project: see Docs/App-Store-Submission.md on the app
    // rename, where a text-only change never triggered a rebuild and the old title kept shipping.
    //
    // A version stamp turns "did I remember to add a check for this?" — a judgement call that has
    // to be made correctly every time — into a one-line bump. It is also the ONLY thing that can
    // catch a change with no object footprint at all, which an added component is.
    internal const string HomeSceneStamp = "HomeSceneStamp_v15";

    // The main card's buttons, top to bottom, all one size (MainButtonHeight, the card's full width less its
    // padding). Validate Home Stage measures them.
    internal const string MatchButtonName = "MatchButton";
    internal const string SkillsButtonName = "SkillsButton";
    internal const string SettingsButtonName = "SettingsButton";
    internal const float MainButtonHeight = 110f;
    internal const float MainButtonGap = 28f;
    internal const int MainPanelPadding = 40;
    internal const float MainPanelHeight = MainPanelPadding * 2 + MainButtonHeight * 3 + MainButtonGap * 2 + 14f;

    // The match clock's switch, which says what a match is.
    internal const string MatchTimerLabel = "Match Timer (0:15 + 1:45)";
    internal const string MatchRobotsButtonName = "MatchRobotsButton";
    internal const string AiLevelButtonName = "AiLevelButton";

    // The theme, derived from the app icon (Assets/Icons/AppIcon.png) rather than invented.
    //
    // The icon is a white chassis with navy wheels and a blue chevron on a #1D4ED8 -> #0EA5E9
    // gradient. The UI used to share nothing with it: its darks were NEUTRAL GREY (#1A1D23,
    // #262A33, #1F232B) while the brand's dark is NAVY, and its one accent (#3D7DEB) was near to
    // but not either brand blue. Shifting the greys into the navy family is most of what makes the
    // app look like its own icon, and it costs six constants.
    //
    // Internal (with the UI helpers below) so Build Drive Controls builds the field-scene buttons
    // in the same style. HomeScreenController's and ControllerConfigScreen's runtime selection
    // tints are WRITTEN from these values by the builder (see WriteRuntimeTints) rather than kept
    // in sync by hand — a comment saying "these must match" is not a mechanism.

    // Background: the icon's gradient driven far down in value. Full-strength brand blue behind a
    // whole screen of text is unreadable, and it would fight the 3D robot the stage puts in front
    // of it; the same hue family at a fraction of the value reads as the icon without either cost.
    internal static readonly Color BackgroundTopColor = new Color32(0x0D, 0x1A, 0x3A, 0xFF);
    internal static readonly Color BackgroundBottomColor = new Color32(0x12, 0x23, 0x4A, 0xFF);

    // Surfaces. PanelColor is FULLY OPAQUE, and that is a bug fix, not a preference: it used to
    // carry alpha 0xF5, and because the title is created before the panels, "RoboSimL" ghosted
    // through every one of them at 4%. That is visible in three of the four shipped App Store
    // screenshots and reads as broken rendering rather than as style.
    internal static readonly Color PanelColor = new Color32(0x1B, 0x30, 0x60, 0xFF);
    // The top of a panel's own gentle vertical gradient. Subtle on purpose — this is what reads as
    // "raised" now that the panel sprite carries no drop shadow, and a strong ramp looks cheap.
    internal static readonly Color PanelTopColor = new Color32(0x21, 0x3A, 0x70, 0xFF);
    internal static readonly Color ListColor = new Color32(0x0A, 0x14, 0x2C, 0xFF);
    internal static readonly Color NeutralColor = new Color32(0x2A, 0x40, 0x70, 0xFF);
    internal static readonly Color BorderColor = new Color32(0x35, 0x54, 0x92, 0xFF);

    // The two ends of the primary-action gradient — the icon's own blues, at full strength. Used
    // only for the things that DO something (Drive, Back, Unlock, Submit), never for state.
    internal static readonly Color PrimaryTopColor = new Color32(0x1D, 0x4E, 0xD8, 0xFF);
    internal static readonly Color PrimaryBottomColor = new Color32(0x0E, 0xA5, 0xE9, 0xFF);

    // Selection/live state, deliberately a DIFFERENT colour from a primary action. Today they are
    // the same blue, so the selected robot row and the Drive button are indistinguishable and the
    // player cannot tell "this is chosen" from "tap this".
    internal static readonly Color SelectedColor = new Color32(0x0E, 0xA5, 0xE9, 0xFF);

    internal static readonly Color TextColor = new Color32(0xF2, 0xF6, 0xFF, 0xFF);

    // Kept as the flat stand-in for the primary gradient, for the places that need one colour
    // rather than two: Build Drive Controls' field buttons (which sit over the 3D field, not over
    // this navy, and would gain nothing from a gradient) and the section rules.
    internal static readonly Color AccentColor = PrimaryTopColor;

    // --- The split ---

    // The home screen is two columns: a stage on the left and the menu docked right.
    //
    // A FRACTION of the canvas width, not a fixed number of units. A fixed 900 was tried first and
    // is what a reader would expect here, because CreateSliderRow hard-codes its label column at
    // 340 units and a menu that narrows with the screen could crush the sliders. But 900 is 42% of
    // a 6.5" phone's canvas and 54% of a 13" iPad's, and that difference is plainly visible: the
    // same screen reads as menu-on-the-right on one device and split-down-the-middle on the other.
    //
    // 0.45 holds the proportion identical everywhere and still leaves the narrowest target — the
    // iPad's 1663-unit canvas — a 724-wide menu: 666 of interior, which is the 340 label, the 16
    // gap and 310 of slider. The phone gets 929. The stage takes the aspect difference instead,
    // 1117 against 867, which is exactly where a difference in screen shape belongs.
    //
    // What makes this cheap: the settings panel's entire interior — tab row, viewport, scrollbar,
    // Back button, layout groups — is anchored against the PANEL's rect, never the canvas. Moving
    // or resizing the panel moves all of it, so not one row, tab or scroll needs touching.
    private const float MenuFraction = 0.45f;

    // The button row pinned to the bottom of the two full-bleed sub-screens, and the clearance the
    // dark content area above it keeps. 18 was the inset before and read as none: at that height the
    // buttons touch the panel's rounded bottom edge and very nearly touch the backdrop above them.
    private const float BottomRowInset = 28f;
    private const float BottomRowHeight = 64f;
    private const float StageGutter = 24f;   // between stage and menu, and at the screen edges
    private const float StageMargin = 40f;   // top and bottom

    // The robot's window keeps clear of the title above it and the caption below it by the SAME amount,
    // so the robot sits at the stage's centre — level with the glow, the chassis mark and the
    // Drive/Settings card beside it, which is the alignment Stage 2 set up. The title band is the
    // title's own height (see the Title block).
    private const float StageTitleBand = 140f;
    private const float StageCaptionBand = 140f;

    // The chips under the robot's name (RobotModelCatalog.Highlights). Five slots, which is every chip a robot
    // can have: a drivetrain, a lift and three labels. Sized so all five, carrying the widest watts, fit the
    // narrowest stage — the 13" iPad's 867 units — which Validate Home Stage measures with the real font. The
    // corner is the button sprite's over StageChipRoundness: more than a 40-unit chip can hold, so the Image
    // scales it back to fit and the ends come out nearly round. Filled with the menu card's own navy, opaque:
    // a translucent white was tried first, and blended in linear light it came out a flat grey that the cyan
    // watts read on at barely 2:1.
    internal const int StageChipSlots = 5;
    private const float StageChipHeight = 40f;
    private const float StageChipSpacing = 10f;
    private const int StageChipPadding = 16;
    private const float StageChipFontSize = 22f;
    private const float StageChipRoundness = 0.7f;
    private static readonly Color StageChipColor = PanelTopColor;

    // A long lens. A wide one exaggerates perspective, and on a CAD model of square tube and flat plate
    // that reads as a boxy fish-eye; 26 degrees flattens it toward the product-shot look.
    private const float StageFieldOfView = 26f;

    // The stage's lights (see BuildRobotStage): a warm key, a cool fill, and the icon's cyan on the rim.
    private static readonly Color KeyLightColor = new Color32(0xFF, 0xF4, 0xE6, 0xFF);
    private static readonly Color FillLightColor = new Color32(0xA9, 0xC8, 0xFF, 0xFF);

    // Muted text — section headers, column titles, hints. Was written out as
    // "new Color(TextColor.r, TextColor.g, TextColor.b, 0.62f)" at six separate call sites.
    internal static readonly Color TextMutedColor =
        new Color(TextColor.r, TextColor.g, TextColor.b, 0.62f);

    // Behind a dialog. Dimmed rather than opaque: the home screen stays recognisable behind it, so the
    // dialog reads as something on top of the app instead of a screen the app has moved to.
    private static readonly Color DimColor =
        new Color(BackgroundTopColor.r, BackgroundTopColor.g, BackgroundTopColor.b, 0.86f);

    // What a Configure Controller button drives, written beside it. Halfway between SelectedColor (the
    // tint on a button with something assigned) and TextColor, so it reads as belonging to that button
    // and stays legible at a phone's size. AccentColor, which it replaced, is a dark blue that all but
    // vanished against the diagram's ListColor.
    private static readonly Color ConfigCaptionColor = new Color32(0x80, 0xCD, 0xF4, 0xFF);

    // Skips the scene rebuild when a valid HomeScene already exists, unless you ask for it: after
    // changing the home-screen UI code, answer Rebuild.
    [MenuItem("Tools/RoboSim/Scenes/Build Home Screen", false, 1)]
    private static void BuildInteractive()
    {
        bool force = HomeSceneIsValid() && EditorUtility.DisplayDialog("Build Home Screen",
            "The home screen is already built and up to date. Rebuild it from scratch anyway " +
            "(after changing the home-screen UI code)?", "Rebuild", "Just refresh");
        Build(true, force);
    }

    // Batch entry point for -executeMethod: no dialogs, throws on failure (nonzero exit). Always
    // forces a clean rebuild so CI is deterministic from any checkout.
    public static void RunBatch()
    {
        Build(false, true);
    }

    private static void Build(bool interactive, bool force)
    {
        // 1) TMP essential resources (fonts/shaders/settings) must exist before we create
        //    any TextMeshProUGUI, or the labels have no default font.
        bool tmpImported;
        if (!EnsureTmpEssentials(interactive, out tmpImported)) return;

        // 1b) The UI's generated sprites and font assets. Before the scene is built, because every
        //     panel, button and label in it loads one, and both generators throw rather than
        //     quietly falling back to the builtin skin. Each skips whatever already exists, so
        //     this costs nothing on a re-run.
        HomeThemeSprites.EnsureAll();
        HomeThemeFonts.EnsureAll();

        // 1c) The layer the stage robot is drawn on. Before anything that uses it — the showcase bake
        //     and the stage camera's culling mask — so the name exists in the project's layer list.
        BuildShowcasePrefabs.EnsureStageLayer();

        // 2) The model catalog the home screen lists, and the (initially blank) submissions
        //    destination the Submit a Robot screen posts to.
        bool catalogCreated;
        RobotModelCatalog catalog = EnsureCatalog(out catalogCreated);
        EnsureUploadConfig(out bool uploadConfigCreated);

        // 2b) The stripped robots the home stage turns. After the catalog, whose entries they are written
        //     into; before the scene, which reads them. Re-bakes only a robot that has changed since its
        //     last bake, so this costs nothing on a re-run.
        string showcaseStatus = BuildShowcasePrefabs.EnsureAll(catalog);
        // And the light body the AI's robot wears on the field, on the same terms.
        showcaseStatus += "; " + BuildAiRobotBody.Ensure(catalog);

        // 2c) What the stage's chips can learn from each robot's rig — its lift, a Floating Intake, a claw —
        //     written into the catalog the scene reads at runtime. Saved only when a robot has changed.
        string chipsStatus = RobotHighlightDetection.Refresh(catalog);

        string previousScenePath = SceneManager.GetActiveScene().path;
        if (interactive && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            Debug.Log("Build Home Scene: cancelled at the save prompt; nothing changed.");
            return;
        }

        // 3) Rebuild the home scene ONLY when needed: a full teardown+rebuild is skipped when a
        //    valid HomeScene already exists (fast, no scene churn). Force (or a missing/broken
        //    scene) does the from-scratch rebuild. The field-scene edits below run either way and
        //    are idempotent.
        string rebuildStatus;
        if (!force && HomeSceneIsValid())
        {
            rebuildStatus = "skipped (already built; answer Rebuild to regenerate)";
        }
        else
        {
            Scene homeScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            BuildHomeSceneContents(catalog);
            EditorSceneManager.SaveScene(homeScene, RoboSimPaths.HomeScene);

            // Cross-asset references can fail to persist when the referenced asset was created in
            // the same batch as the scene save (the shipped scene once carried catalog: {fileID: 0}
            // and the model list was silently dead on device). Reload from disk and prove the
            // catalog reference survived.
            if (!VerifySavedWiring(interactive)) return;
            rebuildStatus = force ? "rebuilt (forced)" : "rebuilt (was missing or invalid)";
        }

        // 4) Build settings: home screen boots the app at index 0, the field scene follows.
        //    Scenes this tool doesn't know about are preserved (re-running must not clobber
        //    scenes added later). LiteScene is taken out: it is the checks' field only (Connor 12-26),
        //    and the checks open it in the Editor, which needs no build entry.
        var buildScenes = new List<EditorBuildSettingsScene>
        {
            new EditorBuildSettingsScene(RoboSimPaths.HomeScene, true),
            new EditorBuildSettingsScene(RoboSimPaths.MainScene, true),
        };
        foreach (EditorBuildSettingsScene existing in EditorBuildSettings.scenes)
        {
            if (existing.path != RoboSimPaths.HomeScene && existing.path != RoboSimPaths.MainScene &&
                existing.path != RoboSimPaths.LiteScene)
                buildScenes.Add(existing);
        }
        EditorBuildSettings.scenes = buildScenes.ToArray();

        // 5) Field scene edits: a way back to the home screen, and the ControlsAppearance that
        //    applies the home screen's control size/opacity settings to the on-screen controls.
        Scene sampleScene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        string homeButtonStatus = EnsureFieldHomeButton(sampleScene, interactive, out bool homeButtonAdded);
        string appearanceStatus = BuildDriveControls.EnsureControlsAppearance(sampleScene, out bool appearanceChanged);
        if (homeButtonAdded || appearanceChanged) EditorSceneManager.SaveScene(sampleScene);

        // Interactive runs put the user back where they were; batch leaves SampleScene open.
        if (interactive && !string.IsNullOrEmpty(previousScenePath) && previousScenePath != RoboSimPaths.MainScene)
            EditorSceneManager.OpenScene(previousScenePath, OpenSceneMode.Single);

        Debug.Log($"Build Home Scene: TMP essentials {(tmpImported ? "imported" : "already present")}, " +
                  $"catalog {(catalogCreated ? "created at " + RoboSimPaths.RobotModelCatalog : "found")}, " +
                  $"upload config {(uploadConfigCreated ? "created at " + RoboSimPaths.RobotUploadConfig + " (fill in the Firebase bucket + key to switch submissions on)" : "found")}, " +
                  $"showcases {showcaseStatus}, chips {chipsStatus}, HomeScene {rebuildStatus}, build settings = [HomeScene, SampleScene], " +
                  $"field Home button {homeButtonStatus}, controls appearance {appearanceStatus}.");
    }

    // What the current builder makes. The appearance stamp goes first: a restyle changes how the
    // screen LOOKS, which every structural check below passes (see HomeSceneStamp). The rest are
    // objects with no serialized ref of their own, so a scene built before them would otherwise
    // still read as valid. Rects unless listed as Transforms (FindDescendantRect cannot see a plain
    // Transform: the stage's camera, lights and holders).
    private static readonly string[] BuiltRects =
    {
        HomeSceneStamp,
        "HomeBackdrop", "SettingsTabsIndicator", "HomeStage", "StageRegion", "MenuColumn",
        "ConfigDiagramArea", "LayoutPreviewArea", "StageRobotView", "StageCaption", "StageRobotChips",
        "SettingsTabs", "SettingsScrollbar", "ConfigBottomRow", "AssignmentOverlay", MatchButtonName, SkillsButtonName,
        ControllerConfigScreen.RowDetailName, "ModelListSplit", "PublicModelColumnViewport",
        "PrivateModelColumnViewport", "InboxMessageViewport", "InboxPanel", "SubmitFormatHint",
    };
    private static readonly string[] BuiltTransforms = { "RobotStage", "StagePivot", "StageCamera", "StageRobotHolder" };

    // What only an OLDER build had. While one of these is still in the committed scene it is stale,
    // however well-wired the rest looks: catalog authoring moved into the Model Catalog window, the
    // settings redesign dropped the single list / wheel-type box / Driving tab / Your ID section, the
    // drive-feel hint went (2026-09-01), chips replaced the mechanisms line (2026-09-12), and Match and Skills
    // replaced Drive and the Lite Field switch went (2026-12-26).
    private static readonly string[] RemovedRects =
    {
        "EditModelsButton", "SaveDefaultBindingsButton", "SmoothAccelerationToggle", "CoastOnReleaseToggle",
        "ModelList", "TractionWheelsToggle", "SettingsPage_Driving", "RecoveryIdLabel", "RecoveryIdInput",
        "TeamCodeInput", "DriveFeelHint", "StageRobotMechanisms", "DriveButton", "LiteFieldToggle",
    };

    // The serialized refs each built component must have wired; an array counts only when every
    // slot is filled.
    private static readonly string[] StageViewRefs = { "catalog", "stage", "stageCamera", "fallbackMark", "nameLabel", "chipRow" };
    private static readonly string[] StageViewArrays = { "chipLabels" };
    private static readonly string[] ControllerRefs =
    {
        "catalog", "controllerConfig", "controlsLayout", "loadingOverlay", "homeStage", "titleDock",
        "publicModelListParent", "privateModelListParent", "privateEmptyLabel", "modelButtonTemplate",
        "publicListViewport", "privateListViewport", "automaticMatchloadToggle", "matchTimerToggle", "matchRobotsButton", "aiLevelButton",
        "reverseDriveToggle", "performanceStatsToggle", "homeStageButton", "stageView", "robotCodeInput",
        "robotCodeStatusLabel", "yourCodesLabel", "submitRobot", "uploadConfig", "inboxNotice", "inboxLabel",
        "inboxMessageLabel", "inboxMessageViewport", "inboxActionLabel", "settingsScroll",
        "settingsTabIndicator", "driveSensitivitySlider", "turnSensitivitySlider",
    };
    private static readonly string[] ControllerArrays = { "settingsTabButtons", "settingsTabPages" };
    private static readonly string[] ConfigScreenRefs = { "controlStyleButton", "resetDefaultsButton" };

    // Is there already a valid HomeScene so a full rebuild can be skipped? Opens the scene to inspect
    // it — the caller has already offered to save the current one.
    //
    // Whenever a NEW serialized ref or structural object is added to a panel, add it to the lists
    // above: the committed HomeScene.unity has no such thing, and without a check this reports
    // "valid", the rebuild is skipped, and the new control silently never appears. The rule runs BOTH
    // ways: a REMOVED control goes into RemovedRects, or the old scene keeps shipping it.
    internal static bool HomeSceneIsValid()
    {
        if (!File.Exists(RoboSimPaths.HomeScene)) return false;
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.HomeScene, OpenSceneMode.Single);
        HomeScreenController controller = null;
        ControllerConfigScreen configScreen = null;
        RobotStageView stageView = null;
        foreach (GameObject rootGo in scene.GetRootGameObjects())
        {
            if (controller == null) controller = rootGo.GetComponentInChildren<HomeScreenController>(true);
            if (configScreen == null) configScreen = rootGo.GetComponentInChildren<ControllerConfigScreen>(true);
            if (stageView == null) stageView = rootGo.GetComponentInChildren<RobotStageView>(true);
        }
        if (controller == null || configScreen == null || stageView == null) return false;

        foreach (string name in BuiltRects) if (FindDescendantRect(scene, name) == null) return false;
        foreach (string name in BuiltTransforms) if (FindDescendantTransform(scene, name) == null) return false;
        foreach (string name in RemovedRects) if (FindDescendantRect(scene, name) != null) return false;

        return AllWired(new SerializedObject(stageView), StageViewRefs, StageViewArrays)
               && AllWired(new SerializedObject(controller), ControllerRefs, ControllerArrays)
               && AllWired(new SerializedObject(configScreen), ConfigScreenRefs, new string[0]);
    }

    private static bool AllWired(SerializedObject so, string[] refs, string[] arrays)
    {
        foreach (string name in refs) if (!EditorUtil.IsRefSet(so, name)) return false;
        foreach (string name in arrays) if (!IsArrayFilled(so, name)) return false;
        return true;
    }

    // A serialized array counts as wired only when it's non-empty AND every slot is filled — a
    // half-populated tab list would leave a tab that does nothing.
    private static bool IsArrayFilled(SerializedObject so, string propertyName)
    {
        SerializedProperty property = so.FindProperty(propertyName);
        if (property == null || !property.isArray || property.arraySize == 0) return false;
        for (int i = 0; i < property.arraySize; i++)
        {
            if (property.GetArrayElementAtIndex(i).objectReferenceValue == null) return false;
        }
        return true;
    }

    // Reloads the just-saved HomeScene from disk and proves the critical cross-asset references
    // survived the save. Returns false (after logging + a dialog in interactive mode) when a
    // reference was lost; throws in batch mode so -executeMethod exits nonzero.
    private static bool VerifySavedWiring(bool interactive)
    {
        Scene reloaded = EditorSceneManager.OpenScene(RoboSimPaths.HomeScene, OpenSceneMode.Single);
        HomeScreenController saved = null;
        foreach (GameObject rootGo in reloaded.GetRootGameObjects())
        {
            saved = rootGo.GetComponentInChildren<HomeScreenController>(true);
            if (saved != null) break;
        }
        SerializedProperty savedCatalog = saved != null
            ? new SerializedObject(saved).FindProperty("catalog") : null;
        if (savedCatalog == null || savedCatalog.objectReferenceValue == null)
        {
            const string msg = "Build Home Scene: the saved HomeScene lost its RobotModelCatalog " +
                               "reference — the model list would never build at runtime.";
            Debug.LogError(msg);
            if (!interactive) throw new InvalidOperationException(msg);
            EditorUtility.DisplayDialog("Build Home Scene", msg, "OK");
            return false;
        }

        ControllerConfigScreen savedConfig = null;
        foreach (GameObject rootGo in reloaded.GetRootGameObjects())
        {
            savedConfig = rootGo.GetComponentInChildren<ControllerConfigScreen>(true);
            if (savedConfig != null) break;
        }
        SerializedProperty savedConfigCatalog = savedConfig != null
            ? new SerializedObject(savedConfig).FindProperty("catalog") : null;
        if (savedConfigCatalog == null || savedConfigCatalog.objectReferenceValue == null)
        {
            const string msg = "Build Home Scene: the saved HomeScene lost the ControllerConfigScreen's " +
                               "RobotModelCatalog reference — the mapping screen would show no mechanisms.";
            Debug.LogError(msg);
            if (!interactive) throw new InvalidOperationException(msg);
            EditorUtility.DisplayDialog("Build Home Scene", msg, "OK");
            return false;
        }

        // The stage view listens to the same catalog for the selected robot. Same failure, same check:
        // without it the stage would sit on the chassis mark forever.
        RobotStageView savedView = null;
        foreach (GameObject rootGo in reloaded.GetRootGameObjects())
        {
            savedView = rootGo.GetComponentInChildren<RobotStageView>(true);
            if (savedView != null) break;
        }
        SerializedProperty savedViewCatalog = savedView != null
            ? new SerializedObject(savedView).FindProperty("catalog") : null;
        if (savedViewCatalog == null || savedViewCatalog.objectReferenceValue == null)
        {
            const string msg = "Build Home Scene: the saved HomeScene lost the robot stage's RobotModelCatalog " +
                               "reference — the stage would never show a robot.";
            Debug.LogError(msg);
            if (!interactive) throw new InvalidOperationException(msg);
            EditorUtility.DisplayDialog("Build Home Scene", msg, "OK");
            return false;
        }
        return true;
    }

    // --- Step 1: TMP essentials ---

    private static bool EnsureTmpEssentials(bool interactive, out bool imported)
    {
        imported = false;
        if (File.Exists(TmpSettingsPath)) return true;

        // Asset-only package (fonts/shaders/materials — no .cs), so importing it triggers no
        // domain reload. NOTE: AssetDatabase.ImportPackage queues asynchronously even in batch
        // mode, so a headless first run can still come up empty — in that case bootstrap by
        // extracting the unitypackage (a tar.gz of guid/asset+meta entries) into Assets first.
        TMP_PackageResourceImporter.ImportResources(true, false, false);
        AssetDatabase.Refresh();

        if (File.Exists(TmpSettingsPath))
        {
            imported = true;
            return true;
        }

        // In the interactive editor the package import can complete asynchronously, after
        // this method returns — tell the user to simply run the tool again.
        if (interactive)
        {
            EditorUtility.DisplayDialog("Build Home Scene",
                "TMP Essential Resources are still importing. Wait for the import to finish, " +
                "then run Tools > RoboSim > Scenes > Build Home Screen again.", "OK");
            return false;
        }
        Debug.LogError("Build Home Scene: TMP Essential Resources missing after import.");
        throw new InvalidOperationException("TMP Essential Resources missing after import.");
    }

    // --- Step 2: model catalog asset ---

    private static RobotModelCatalog EnsureCatalog(out bool created)
    {
        created = false;
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        if (catalog != null) return catalog;

        if (!AssetDatabase.IsValidFolder("Assets/Settings"))
            AssetDatabase.CreateFolder("Assets", "Settings");

        catalog = ScriptableObject.CreateInstance<RobotModelCatalog>();
        catalog.models.Add(new RobotModelCatalog.Entry
        {
            id = "360rpm-drivetrain",
            displayName = "360 RPM Drivetrain",
        });
        AssetDatabase.CreateAsset(catalog, RoboSimPaths.RobotModelCatalog);
        AssetDatabase.SaveAssets();
        created = true;
        return catalog;
    }

    // --- Step 5: field scene Home button ---

    private static string EnsureFieldHomeButton(Scene sampleScene, bool interactive, out bool added)
    {
        added = false;
        GameObject canvasGo = null;
        foreach (GameObject root in sampleScene.GetRootGameObjects())
        {
            if (root.name == "Canvas" && root.GetComponent<Canvas>() != null)
            {
                canvasGo = root;
                break;
            }
        }
        if (canvasGo == null)
        {
            if (interactive)
            {
                EditorUtility.DisplayDialog("Build Home Scene",
                    "SampleScene has no root 'Canvas' object; the Home button was not added.", "OK");
                return "skipped (no root Canvas found)";
            }
            Debug.LogError("Build Home Scene: SampleScene has no root 'Canvas' object.");
            throw new InvalidOperationException("SampleScene has no root 'Canvas' object.");
        }

        // Idempotency: never add a second button (and never touch the joystick objects). The
        // position IS re-asserted, and the comparison is made against what PlaceInTopRow actually
        // produces rather than against constants copied from it — see PositionHomeButton.
        Transform existingHome = canvasGo.transform.Find("HomeButton");
        if (existingHome != null)
        {
            RectTransform existingRect = (RectTransform)existingHome;
            Vector2 wasPivot = existingRect.pivot;
            Vector2 wasAnchoredPosition = existingRect.anchoredPosition;
            Vector2 wasSize = existingRect.sizeDelta;

            // Re-apply the CURRENT skin. This button is the one control the builders create once and
            // only ever find again, so a restyle reached every other button in the app and left this
            // one behind — a square grey Home sitting in a row of rounded gradient buttons.
            Image wasImage = existingHome.GetComponent<Image>();
            TextMeshProUGUI homeLabel = existingHome.GetComponentInChildren<TextMeshProUGUI>(true);
            bool themeChanged = wasImage == null || wasImage.sprite != HomeThemeSprites.Button ||
                                (homeLabel != null && homeLabel.font != HomeThemeFonts.Regular);

            Undo.RecordObject(existingRect, "Move Home Button");
            ApplyButtonTheme(existingHome.gameObject, AccentColor);
            if (homeLabel != null)
            {
                homeLabel.font = HomeThemeFonts.Regular;
                homeLabel.color = TextColor;
            }
            PositionHomeButton(existingRect);

            if (!themeChanged && existingRect.pivot == wasPivot &&
                existingRect.anchoredPosition == wasAnchoredPosition && existingRect.sizeDelta == wasSize)
                return "already present";

            EditorSceneManager.MarkSceneDirty(sampleScene);
            added = true; // reuse the flag so the caller saves the scene
            return themeChanged ? "re-themed to the current skin" : "re-positioned to the top center";
        }

        Button homeButton = CreateButton("HomeButton", canvasGo.transform, "Home", 32f, AccentColor);
        PositionHomeButton((RectTransform)homeButton.transform);

        SceneNavButton nav = homeButton.gameObject.AddComponent<SceneNavButton>();
        nav.sceneName = "HomeScene";
        UnityEventTools.AddPersistentListener(homeButton.onClick, nav.Load);

        Undo.RegisterCreatedObjectUndo(homeButton.gameObject, "Add Home Button");
        EditorSceneManager.MarkSceneDirty(sampleScene);
        added = true;
        return "added";
    }

    // Home is the MIDDLE slot of the field HUD's top row, with Reset to its left and the camera
    // toggle to its right.
    //
    // Delegated rather than duplicated, because duplicating it is exactly how it broke. This tool
    // used to carry its own copy of the geometry from back when Home and Reset were a pair pivoted
    // against the centre line; Build Drive Controls then grew a three-slot row and moved on, and
    // because step 5 here writes SampleScene unconditionally — even on runs where the HomeScene
    // rebuild is skipped — whichever tool ran last won. Running Build Home Screen after Build Drive
    // Controls silently shoved Home 92 px left, half of it underneath Reset, while logging that it
    // had "re-positioned to the top center". One authority now, so they cannot drift again.
    private static void PositionHomeButton(RectTransform rect) =>
        BuildDriveControls.PlaceInTopRow(rect, 0f);

    internal static RectTransform FindDescendantRect(Scene scene, string name)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (RectTransform rect in root.GetComponentsInChildren<RectTransform>(true))
            {
                if (rect.name == name) return rect;
            }
        }
        return null;
    }

    // The same search over plain Transforms, for the scene's NON-UI objects.
    //
    // FindDescendantRect above walks RectTransforms, so it is blind to anything that isn't a UI
    // element — a camera, a light, the inactive holder the showcase robot is built under. Gating a
    // rebuild on one of those with the Rect version silently never matches, which reads exactly
    // like the check passing.
    internal static Transform FindDescendantTransform(Scene scene, string name)
    {
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == name) return child;
            }
        }
        return null;
    }
}
