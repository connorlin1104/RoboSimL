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

// The home scene's contents: the main menu and settings tabs, the robot stage, and each panel.
// The build steps and the palette are in BuildHomeScene.cs, the UI factory in BuildHomeScene.Ui.cs.
public partial class BuildHomeScene
{
    // --- Step 3: home scene contents ---

    private static void BuildHomeSceneContents(RobotModelCatalog catalog)
    {
        // Camera: pure UI backdrop, solid dark clear. GetUniversalAdditionalCameraData()
        // adds the URP camera data component if it doesn't exist yet.
        GameObject cameraGo = new GameObject("Main Camera");
        cameraGo.tag = "MainCamera";
        cameraGo.transform.position = new Vector3(0f, 1f, -10f);
        Camera camera = cameraGo.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        // Cleared to the TOP of the background gradient. The gradient itself is a full-screen
        // Image on the canvas (see HomeBackdrop); this only matters for the frame before the
        // canvas draws, and for any letterboxed edge.
        camera.backgroundColor = BackgroundTopColor;
        cameraGo.AddComponent<AudioListener>();
        camera.GetUniversalAdditionalCameraData();

        // The home screen's only 3D content is the stage robot, and this camera must not draw it. It
        // draws Everything by default, so it would render every one of the robot's several hundred parts
        // a second time, each frame, into a backbuffer the opaque backdrop then covers. No structural
        // check can see a culling mask; the stamp and Validate Home Stage are what guard this line.
        camera.cullingMask = ~(1 << RobotShowcase.LayerIndex);

        // The stage's 3D half — lighting, then the rig — straight after this camera, because the two
        // cameras' depths only mean anything relative to each other (see BuildRobotStage).
        ApplyStageLighting();
        RobotStage stageRig = BuildRobotStage(camera, out Camera stageCamera);

        // Canvas: mirror the field scene's setup (overlay, scale-with-screen 1920x1080).
        GameObject canvasGo = CreateUIObject("Canvas", null);
        Canvas canvas = canvasGo.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;
        canvasGo.AddComponent<GraphicRaycaster>();

        // EventSystem on the Input System UI module (the project uses the new Input System).
        GameObject eventSystemGo = new GameObject("EventSystem");
        eventSystemGo.AddComponent<EventSystem>();
        InputSystemUIInputModule uiModule = eventSystemGo.AddComponent<InputSystemUIInputModule>();
        AssignDefaultUiActions(uiModule);

        // The background gradient — the app icon's own blues, driven far down in value. Created
        // FIRST so it is the bottom-most canvas child and everything else draws over it.
        //
        // A full-screen Image rather than the camera's clear colour, because a camera can only
        // clear to one flat colour. It is also why the robot stage in front of it has to composite
        // through a RenderTexture: this canvas is ScreenSpaceOverlay, so it draws on top of every
        // camera in the scene, and a directly-rendered robot would be hidden behind it.
        GameObject backdrop = CreateUIObject("HomeBackdrop", canvasGo.transform);
        RectTransform backdropRect = (RectTransform)backdrop.transform;
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.offsetMin = Vector2.zero;
        backdropRect.offsetMax = Vector2.zero;
        Image backdropImage = backdrop.AddComponent<Image>();
        backdropImage.color = Color.white; // the gradient supplies the colour; this is its tint
        backdropImage.raycastTarget = false;
        UiGradient backdropGradient = backdrop.AddComponent<UiGradient>();
        backdropGradient.topColor = BackgroundTopColor;
        backdropGradient.bottomColor = BackgroundBottomColor;

        // Appearance version stamp — see HomeSceneStamp. An empty RectTransform with no Graphic,
        // so it renders nothing and its sibling order is irrelevant. Created here rather than last
        // because the loading overlay has to stay the top-most canvas child.
        CreateUIObject(HomeSceneStamp, canvasGo.transform);

        // Everything that is NOT the menu: the stage region and the title. One wrapper rather than
        // two canvas children because the three full-bleed screens hide all of it together, and a
        // controller holding two refs to keep in step is a worse version of holding one.
        //
        // Spans the whole canvas, so the title can be centred on the SCREEN with a plain anchor
        // while the stage inside it keeps to the left. Carries no Graphic, so it costs no draw call
        // and swallows no taps.
        GameObject homeStage = CreateUIObject("HomeStage", canvasGo.transform);
        RectTransform homeStageRect = (RectTransform)homeStage.transform;
        homeStageRect.anchorMin = Vector2.zero;
        homeStageRect.anchorMax = Vector2.one;
        homeStageRect.offsetMin = Vector2.zero;
        homeStageRect.offsetMax = Vector2.zero;

        // The stage: everything left of the menu. Empty of its own graphics — it is a region, and
        // what fills it is parented in. Stage 3 puts the robot's RenderTexture here.
        GameObject stageRegion = CreateUIObject("StageRegion", homeStage.transform);
        RectTransform stageRect = (RectTransform)stageRegion.transform;
        stageRect.anchorMin = Vector2.zero;
        stageRect.anchorMax = new Vector2(1f - MenuFraction, 1f);
        stageRect.offsetMin = new Vector2(StageGutter, StageMargin);
        stageRect.offsetMax = new Vector2(-StageGutter, -StageMargin);

        // The menu column: the right MenuFraction of the canvas, which the panels dock into.
        // offsetMin/offsetMax are insets from the anchor span, so the gutter and the top/bottom
        // margin are stated once here instead of by every panel that docks in — which is what
        // retires the per-panel StretchPanelHeight call for the settings panel below.
        GameObject menuColumn = CreateUIObject("MenuColumn", canvasGo.transform);
        RectTransform menuRect = (RectTransform)menuColumn.transform;
        menuRect.anchorMin = new Vector2(1f - MenuFraction, 0f);
        menuRect.anchorMax = new Vector2(1f, 1f);
        menuRect.pivot = new Vector2(0.5f, 0.5f);
        menuRect.offsetMin = new Vector2(0f, StageMargin);
        menuRect.offsetMax = new Vector2(-StageGutter, -StageMargin);

        // A glow and a chassis mark, standing in for the robot until the stage can render one.
        //
        // Not an empty half-screen: an empty stage would be a different composition from the one
        // being built, and judging the split against it would answer the wrong question. These are
        // created BEFORE the title so the title draws over them.
        GameObject stageGlow = CreateUIObject("StageGlow", stageRegion.transform);
        RectTransform glowRect = (RectTransform)stageGlow.transform;
        glowRect.anchorMin = glowRect.anchorMax = new Vector2(0.5f, 0.5f);
        glowRect.pivot = new Vector2(0.5f, 0.5f);
        // Dead centre, which is also where MainPanel's centre lands: the column is inset by the
        // same margin top and bottom, so both rects are centred on the canvas and the mark lines up
        // with the Match/Skills/Settings card beside it rather than sitting 70 units below it.
        glowRect.anchoredPosition = Vector2.zero;
        // 720, not larger: the iPad's stage is only 691 units wide (the phone's is 1146), and a glow
        // wider than the stage spills off the screen on one side and under the menu panel on the
        // other. At this size it still reads as a broad wash behind the 420 mark on both.
        glowRect.sizeDelta = new Vector2(720f, 720f);
        Image glowImage = stageGlow.AddComponent<Image>();
        glowImage.sprite = HomeThemeSprites.Shadow;
        glowImage.color = new Color(PrimaryBottomColor.r, PrimaryBottomColor.g, PrimaryBottomColor.b, 0.18f);
        glowImage.raycastTarget = false;

        GameObject chassisMark = CreateUIObject("StageChassisMark", stageRegion.transform);
        RectTransform markRect = (RectTransform)chassisMark.transform;
        markRect.anchorMin = markRect.anchorMax = new Vector2(0.5f, 0.5f);
        markRect.pivot = new Vector2(0.5f, 0.5f);
        markRect.anchoredPosition = Vector2.zero; // see StageGlow: level with MainPanel
        markRect.sizeDelta = new Vector2(420f, 420f);
        Image markImage = chassisMark.AddComponent<Image>();
        markImage.sprite = HomeThemeSprites.Chassis;
        markImage.color = Color.white; // the gradient supplies the colour, as on a primary button
        markImage.preserveAspect = true;
        markImage.raycastTarget = false;
        UiGradient markGradient = chassisMark.AddComponent<UiGradient>();
        markGradient.topColor = TextColor;
        markGradient.bottomColor = PrimaryBottomColor;

        // The window the robot is seen through: a RawImage showing the stage camera's render texture,
        // and the surface a finger spins it on. The chassis mark above stays as the FALLBACK — for a
        // robot delivered as a bundle, or one with no baked showcase — and RobotStageView hides it while
        // a robot is showing. Created after the mark so it draws over it, and before the title, which is
        // a later sibling of this whole region and so draws over everything here.
        GameObject stageViewGo = CreateUIObject("StageRobotView", stageRegion.transform);
        RectTransform stageViewRect = (RectTransform)stageViewGo.transform;
        stageViewRect.anchorMin = Vector2.zero;
        stageViewRect.anchorMax = Vector2.one;
        stageViewRect.offsetMin = new Vector2(0f, StageCaptionBand);
        stageViewRect.offsetMax = new Vector2(0f, -StageTitleBand);
        RawImage stageImage = stageViewGo.AddComponent<RawImage>();
        stageImage.color = Color.white;
        stageImage.raycastTarget = true; // the whole window is the drag surface, not just the robot's pixels
        // Off until the stage has drawn into it: a RawImage with no texture draws a white rectangle.
        stageImage.enabled = false;
        RobotStageView stageView = stageViewGo.AddComponent<RobotStageView>();

        // The caption band under the window: the robot's name, and a row of chips beneath it. A layout group,
        // so hiding the row for a robot that has no chips re-centres the name.
        GameObject stageCaption = CreateUIObject("StageCaption", stageRegion.transform);
        RectTransform captionRect = (RectTransform)stageCaption.transform;
        captionRect.anchorMin = Vector2.zero;
        captionRect.anchorMax = new Vector2(1f, 0f);
        captionRect.pivot = new Vector2(0.5f, 0f);
        captionRect.anchoredPosition = Vector2.zero;
        captionRect.sizeDelta = new Vector2(0f, StageCaptionBand);
        VerticalLayoutGroup captionLayout = AddVerticalLayout(stageCaption, 0, 6f);
        captionLayout.childAlignment = TextAnchor.MiddleCenter;

        TextMeshProUGUI stageName = CreateText("StageRobotName", stageCaption.transform, string.Empty, 44f);
        stageName.fontStyle = FontStyles.Bold;
        stageName.textWrappingMode = TextWrappingModes.NoWrap;
        stageName.enableAutoSizing = true;
        stageName.fontSizeMin = 30f;
        stageName.fontSizeMax = 44f;
        stageName.raycastTarget = false;
        SetLayoutHeight(stageName.gameObject, 56f);

        // The chips: the drivetrain's and the lift's watts, then a label for each mechanism worth naming. A fixed
        // row of slots, each saved switched off; RobotStageView fills in and turns on as many as the robot has.
        // Forced to the row's height, so every chip is the same height whatever its text.
        GameObject stageChips = CreateUIObject("StageRobotChips", stageCaption.transform);
        HorizontalLayoutGroup chipsLayout = stageChips.AddComponent<HorizontalLayoutGroup>();
        chipsLayout.spacing = StageChipSpacing;
        chipsLayout.childAlignment = TextAnchor.MiddleCenter;
        chipsLayout.childControlWidth = true;
        chipsLayout.childControlHeight = true;
        chipsLayout.childForceExpandWidth = false;
        chipsLayout.childForceExpandHeight = true;
        SetLayoutHeight(stageChips, StageChipHeight);
        var stageChipLabels = new TextMeshProUGUI[StageChipSlots];
        for (int slot = 0; slot < StageChipSlots; slot++)
            stageChipLabels[slot] = CreateStageChip(stageChips.transform, slot + 1);

        // Title. "RoboSimL" is 8 glyphs and fits at full size on every canvas we target, so the
        // autosize range below no longer does any work — it is kept because it costs nothing and is
        // what stops a longer name from overflowing if this string is ever changed again. The app
        // was called "Override Simulation" until the App Store rename; ProjectSettings.productName
        // and this string are now the same word, and the bundle id (…overridesim) deliberately is
        // not — it was already registered and a bundle id cannot be changed after the first upload.
        // The title is a sibling of the stage, not a child of it, because it does not stay in one
        // place: centred on the whole screen while the home menu is up, and sliding left to sit
        // over the stage as the settings panel docks in. See TitleDock at the end of this block.
        TextMeshProUGUI title = CreateText("Title", homeStage.transform, "RoboSimL", 88f);
        title.fontStyle = FontStyles.Bold;
        title.textWrappingMode = TextWrappingModes.NoWrap;
        title.enableAutoSizing = true;
        title.fontSizeMin = 52f;
        title.fontSizeMax = 96f;

        // The app's name in the app's own gradient — white at the top falling to the icon's cyan,
        // so the one piece of type nobody reads twice still says which app this is.
        //
        // TMP's OWN gradient, not the UiGradient component used everywhere else: TMP_Text builds
        // its geometry itself and never runs uGUI's mesh modifiers, so a UiGradient here would
        // attach cleanly, log nothing, and do nothing at all.
        title.enableVertexGradient = true;
        title.colorGradient = new VertexGradient(TextColor, TextColor,
            PrimaryBottomColor, PrimaryBottomColor);

        // Stretched across an anchor SPAN rather than given a width of its own, so the autosize
        // range above always has the real width to work against and TitleDock can move the title by
        // moving the span. A fixed 1400 would have overflowed the iPad's 867-wide stage outright.
        //
        // pivot 0.5 + anchoredPosition.x 0 + a negative sizeDelta.x is what makes the inset EQUAL at
        // both ends of whatever span it currently occupies: the rect centres in the span and loses
        // half the negative width at each side. So one number gives the title the same 24-unit
        // gutter centred on the screen and centred on the stage.
        RectTransform titleRect = title.rectTransform;
        titleRect.anchorMin = new Vector2(0f, 1f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.pivot = new Vector2(0.5f, 1f);
        titleRect.anchoredPosition = new Vector2(0f, -StageMargin);
        titleRect.sizeDelta = new Vector2(-StageGutter * 2f, 140f);
        // The title band crosses the settings panel's tab row. MenuColumn is a later sibling so it
        // already wins the raycast, but a label is not something anyone should be able to press.
        title.raycastTarget = false;

        // Home: centred on the screen, because with the menu closed there is nothing on the right
        // for it to be centred against and a title pinned to one half reads as misaligned.
        // Settings: docked over the stage, where it would otherwise hang half across the panel.
        TitleDock titleDock = title.gameObject.AddComponent<TitleDock>();
        titleDock.homeAnchorMaxX = 1f;
        titleDock.dockedAnchorMaxX = 1f - MenuFraction;

        // Main panel: Match / Skills / Settings (Connor 12-26: Drive became Match, with Skills the same size
        // below it). Docked into the column, and deliberately NOT stretched to fill it: a 900-wide card with
        // three buttons in it would read as a stretched dialog. It keeps its own size, centred: the padding,
        // three MainButtonHeight buttons and the two gaps, and a little over.
        GameObject mainPanel = CreatePanel("MainPanel", menuColumn.transform, new Vector2(520f, MainPanelHeight));
        AddVerticalLayout(mainPanel, MainPanelPadding, MainButtonGap);
        Button matchButton = CreateButton(MatchButtonName, mainPanel.transform, "Match", 52f, AccentColor);
        SetLayoutHeight(matchButton.gameObject, MainButtonHeight);
        Button skillsButton = CreateButton(SkillsButtonName, mainPanel.transform, "Skills", 52f, AccentColor);
        SetLayoutHeight(skillsButton.gameObject, MainButtonHeight);
        Button settingsButton = CreateButton(SettingsButtonName, mainPanel.transform, "Settings", 52f, AccentColor);
        SetLayoutHeight(settingsButton.gameObject, MainButtonHeight);

        // Settings panel. Three tab pages instead of one flat column: the old layout was a single
        // VerticalLayoutGroup ~2,300 units tall in a ~956 viewport — 2.4 screens of scrolling, with
        // no scrollbar and no grouping, so the robot picker, the joystick sliders, the team codes
        // and four sub-screen entry points all ran together and most of them were simply invisible.
        //
        // Each page is its own scroll content; the controller activates one and points the shared
        // ScrollRect at it. Separate contents rather than nested layout groups because a
        // ContentSizeFitter inside a ContentSizeFitter is a reliable source of layout thrash.
        // This one DOES fill the column — it becomes the column. That also retires its
        // StretchPanelHeight call: the column already carries the top and bottom margin, and a
        // panel that took its own as well would inset twice.
        // The size passed here is immediately replaced by FillParent — the panel IS the column.
        GameObject settingsPanel = CreatePanel("SettingsPanel", menuColumn.transform, new Vector2(900f, 980f));
        FillParent(settingsPanel);

        const float TabRowHeight = 72f;
        const float BackRowHeight = 108f;
        // Driving is gone as a tab of its own: once the wheel-type box was removed (it asked the
        // player a hardware question that changed the physics) all it held was the two sensitivity
        // sliders and the drive-direction toggle, which belong with the controls and with the robot
        // respectively. A tab with two rows in it is a worse home for them than either.
        Button[] settingsTabs = CreateTabRow(settingsPanel, "SettingsTabs", TabRowHeight,
            out TabIndicator settingsTabIndicator, "Robot", "Controls", "Account");

        // The viewport is shared; only its content changes with the tab. Insets leave the tab row
        // above and the Back button below outside the scrolling area, so Back is always reachable
        // however long a page gets.
        GameObject content = CreateScrollingContent(settingsPanel, "Settings",
            TabRowHeight + 20f, BackRowHeight, true, out ScrollRect settingsScroll, out _);

        // Back sits OUTSIDE the scroll, pinned to the panel's bottom edge.
        Button backButton = CreateButton("BackButton", settingsPanel.transform, "Back", 40f, AccentColor);
        RectTransform backRect = backButton.GetComponent<RectTransform>();
        backRect.anchorMin = backRect.anchorMax = new Vector2(0.5f, 0f);
        backRect.pivot = new Vector2(0.5f, 0f);
        backRect.anchoredPosition = new Vector2(0f, 20f);
        backRect.sizeDelta = new Vector2(300f, 80f);

        // --- Robot page ---
        // The scroll view's own content object IS the first page; the other three are built as its
        // siblings and swapped in by the controller.
        GameObject robotPage = content;
        robotPage.name = "SettingsPage_Robot";

        TextMeshProUGUI header = CreateText("HeaderLabel", robotPage.transform, "Select Robot Model", 40f);
        header.fontStyle = FontStyles.Bold;
        header.alignment = TextAlignmentOptions.MidlineLeft;
        SetLayoutHeight(header.gameObject, 56f);

        // The picker is two columns, not one list: public robots on the left, the private ones this
        // device has unlocked on the right. One undifferentiated list gave the player no way to tell
        // a robot everybody gets from one they were personally given a code for — and the private
        // column doubles as the visible proof that a code they typed in Account did something.
        //
        // Full width, split in half with a gap: same footprint as the old list, so the Match section
        // below it stays where players are used to reaching for it.
        GameObject modelSplit = CreateUIObject("ModelListSplit", robotPage.transform);
        HorizontalLayoutGroup splitLayout = modelSplit.AddComponent<HorizontalLayoutGroup>();
        splitLayout.padding = new RectOffset(0, 0, 0, 0);
        splitLayout.spacing = 16f; // the padding between the halves
        splitLayout.childAlignment = TextAnchor.UpperCenter;
        splitLayout.childControlWidth = true;
        splitLayout.childControlHeight = true;
        splitLayout.childForceExpandWidth = true;  // each column takes exactly half
        splitLayout.childForceExpandHeight = true; // and both are as tall as the taller one
        LayoutElement splitElement = modelSplit.AddComponent<LayoutElement>();
        splitElement.flexibleHeight = 0f; // inside the scroll view the split takes its natural height

        // No ContentSizeFitter on the columns: a layout group already reports its preferred height
        // up the chain, and a fitter inside the page's fitter is the layout thrash CreateScrollPage
        // warns about. The fitters INSIDE the columns are on scroll contents, which no layout group
        // controls, so they're the ordinary pattern rather than a nesting.
        Transform publicList = CreateModelColumn(modelSplit.transform, "PublicModelColumn",
            "PublicModelList", "Public", out LayoutElement publicViewport);
        Transform privateList = CreateModelColumn(modelSplit.transform, "PrivateModelColumn",
            "PrivateModelList", "Private", out LayoutElement privateViewport);

        Button template = CreateButton("ModelButtonTemplate", publicList, "Model", 34f, NeutralColor);
        SetLayoutHeight(template.gameObject, 84f);
        // Half-width rows carry names like "Krypton  (654V)". Autosize down rather than clip, with a
        // small inset so nothing sits on the button's edge — the full-width list never needed this.
        TextMeshProUGUI templateLabel = template.GetComponentInChildren<TextMeshProUGUI>(true);
        templateLabel.enableAutoSizing = true;
        templateLabel.fontSizeMin = 22f;
        templateLabel.fontSizeMax = 34f;
        templateLabel.rectTransform.offsetMin = new Vector2(10f, 6f);
        templateLabel.rectTransform.offsetMax = new Vector2(-10f, -6f);
        template.gameObject.SetActive(false); // template stays inactive; controller clones it

        // Shown in place of the private column's rows when this device holds no codes — an empty
        // half-width box next to a full one reads as a bug rather than as "you have none yet".
        TextMeshProUGUI privateEmpty = CreateText("PrivateEmptyLabel", privateList,
            "Robots someone shares with you appear here once you enter their code under Account.", 22f);
        privateEmpty.alignment = TextAlignmentOptions.Top;
        SetLayoutHeight(privateEmpty.gameObject, 120f);

        // NOTE: an "Edit Models" button used to sit under the list, turning a row tap into a delete,
        // plus a "Make My Buttons the Default" button beside it. Both are gone from the game — see
        // the note in HomeScreenController. They live in Tools > RoboSim > Robot > Model Catalog,
        // which is Editor-only by construction rather than by an #if the builder could forget.
        CreateSectionHeader(robotPage.transform, "SectionMatch", "Match");

        // Automatic matchloading: checkbox (persisted via MatchLoadSettings). When off, the field
        // scene shows a Match Load button and the loaders wait for it instead of spawning on arrival.
        Toggle autoMatchloadToggle = CreateToggle("AutomaticMatchloadToggle", robotPage.transform,
            "Automatic Matchloading", MatchLoadSettings.DefaultAutomatic);
        SetLayoutHeight(autoMatchloadToggle.gameObject, 64f);

        // Which end of the robot the sticks treat as front (persisted via ReverseDriveSettings).
        // It sits with the robot rather than with the controls because it is a fact about THIS
        // robot — which end carries the intake — not a preference about the sticks.
        Toggle reverseDriveToggle = CreateToggle("ReverseDriveToggle", robotPage.transform,
            "Swap Drive Direction", ReverseDriveSettings.DefaultReversed);
        SetLayoutHeight(reverseDriveToggle.gameObject, 64f);

        // The Lite Field switch is gone (Connor 12-26): the game always plays the full field.

        // The match clock: checkbox (persisted via MatchTimerSettings). On, Match plays a timed match (0:15 of
        // autonomous, a 3 s pause, 1:45 of driver control) that ends on a buzzer and a final score; off, free
        // drive. Skills is always timed.
        Toggle matchTimerToggle = CreateToggle("MatchTimerToggle", robotPage.transform,
            MatchTimerLabel, MatchTimerSettings.DefaultOn);
        SetLayoutHeight(matchTimerToggle.gameObject, 64f);

        // Who plays a Match: Alone, 1v1 or 2v2 (persisted via MatchRobotsSettings; Connor 12-27, "next to Match Timer").
        Button matchRobotsButton = CreateButton(MatchRobotsButtonName, robotPage.transform,
            MatchRobotsSettings.ButtonText(MatchRobotsSettings.Default), 36f, NeutralColor);
        SetLayoutHeight(matchRobotsButton.gameObject, 72f);

        // How well the blue AI robots play: Easy, Medium or Hard (persisted via AiLevelSettings; Connor 12-30, "right
        // under Match Robots").
        Button aiLevelButton = CreateButton(AiLevelButtonName, robotPage.transform,
            AiLevelSettings.ButtonText(AiLevelSettings.Default), 36f, NeutralColor);
        SetLayoutHeight(aiLevelButton.gameObject, 72f);

        // The performance readout: checkbox (persisted via PerformanceStatsSettings), acting at once through
        // PerfOverlay. A visible switch rather than a hidden gesture — App Review treats a feature hidden from the
        // reviewer as a guideline 2.3.1 problem, and the TestFlight build is the build that gets submitted.
        CreateSectionHeader(robotPage.transform, "SectionPerformance", "Performance");
        Toggle performanceStatsToggle = CreateToggle("PerformanceStatsToggle", robotPage.transform,
            "Show Performance Stats", PerformanceStatsSettings.DefaultShow);
        SetLayoutHeight(performanceStatsToggle.gameObject, 64f);

        // The home screen's robot: Turning, Still or Off (persisted via HomeStageSettings, put on the stage at once). Under
        // the performance switch because what the turning robot costs is the first thing the readout measures. Until
        // 2026-09-13 this was a button on the readout itself.
        Button homeStageButton = CreateButton("HomeStageModeButton", robotPage.transform,
            HomeStageSettings.ButtonText(HomeStageSettings.DefaultMode), 36f, NeutralColor);
        SetLayoutHeight(homeStageButton.gameObject, 72f);

        // --- Controls page ---
        GameObject controlsPage = CreateTabPage(content, "SettingsPage_Controls");

        CreateSectionHeader(controlsPage.transform, "SectionOnScreen", "On-screen controls");

        // Joystick size control: label (also the live percentage readout) + slider. The
        // controller reads/writes JoystickSettings; the field scene's ControlsAppearance applies it.
        CreateSliderRow(controlsPage.transform, "JoystickSizeRow",
            "JoystickSizeLabel", "Joystick Size", "JoystickSizeSlider",
            JoystickSettings.MinScale, JoystickSettings.MaxScale, JoystickSettings.DefaultScale,
            out TextMeshProUGUI joystickLabel, out Slider joystickSlider);

        // Controls opacity: applies to joysticks AND the on-screen controller buttons
        // (ControlsAppearance reads it in the field scene).
        CreateSliderRow(controlsPage.transform, "ControlsOpacityRow",
            "ControlsOpacityLabel", "Controls Opacity", "ControlsOpacitySlider",
            ControlsOpacitySettings.MinOpacity, ControlsOpacitySettings.MaxOpacity,
            ControlsOpacitySettings.DefaultOpacity,
            out TextMeshProUGUI opacityLabel, out Slider opacitySlider);

        CreateSectionHeader(controlsPage.transform, "SectionButtons", "Buttons and layout");

        // Entry point to the button -> mechanism mapping screen.
        Button configureButton = CreateButton("ConfigureControllerButton", controlsPage.transform,
            "Configure Controller", 36f, AccentColor);
        SetLayoutHeight(configureButton.gameObject, 80f);

        // Entry point to the drag-to-reposition control layout screen.
        Button editLayoutButton = CreateButton("EditLayoutButton", controlsPage.transform,
            "Edit Control Layout", 36f, AccentColor);
        SetLayoutHeight(editLayoutButton.gameObject, 80f);

        CreateSectionHeader(controlsPage.transform, "SectionDriveFeel", "Drive feel");

        // Drive/turn sensitivity, persisted via DriveFeelSettings and snapshotted by
        // RobotMotorController.Awake — so they take effect on the next Drive.
        //
        // There were two checkboxes here as well, Smooth Acceleration and Coast When You Let Go.
        // They are gone on purpose: a drivetrain that ramps its throttle and rolls when released
        // isn't a preference, it is what a drivetrain does, and offering the alternative meant
        // shipping a mode that was wrong. Both behaviours are now unconditional for every robot.
        CreateSliderRow(controlsPage.transform, "DriveSensitivityRow",
            "DriveSensitivityLabel", "Drive Sensitivity", "DriveSensitivitySlider",
            DriveFeelSettings.MinDriveSensitivity, DriveFeelSettings.MaxDriveSensitivity,
            DriveFeelSettings.DefaultDriveSensitivity,
            out TextMeshProUGUI driveSensitivityLabel, out Slider driveSensitivitySlider);

        CreateSliderRow(controlsPage.transform, "TurnSensitivityRow",
            "TurnSensitivityLabel", "Turn Sensitivity", "TurnSensitivitySlider",
            DriveFeelSettings.MinTurnSensitivity, DriveFeelSettings.MaxTurnSensitivity,
            DriveFeelSettings.DefaultTurnSensitivity,
            out TextMeshProUGUI turnSensitivityLabel, out Slider turnSensitivitySlider);

        // --- Account page ---
        GameObject accountPage = CreateTabPage(content, "SettingsPage_Account");

        CreateSectionHeader(accountPage.transform, "SectionRobotCode", "Enter robot code");

        // A robot code reveals private robots whose owner code matches. Private models ship inside
        // the app but stay out of the picker until someone types the code here (RobotOwnerSettings
        // keeps the entered codes in PlayerPrefs). "Robot code" rather than "team code": one code
        // can cover a whole team's robots, but what the player is holding is a code for a robot.
        TextMeshProUGUI robotCodeHint = CreateText("RobotCodeHint", accountPage.transform,
            "Enter a code to unlock a robot someone shared with you.", 24f);
        robotCodeHint.alignment = TextAlignmentOptions.TopLeft;
        SetLayoutHeight(robotCodeHint.gameObject, 44f);

        TMP_InputField robotCodeInput = CreateInputField("RobotCodeInput", accountPage.transform,
            "Enter robot code", 30f);
        SetLayoutHeight(robotCodeInput.gameObject, 66f);

        Button unlockButton = CreateButton("UnlockCodeButton", accountPage.transform, "Unlock", 32f, AccentColor);
        SetLayoutHeight(unlockButton.gameObject, 64f);

        TextMeshProUGUI robotCodeStatus = CreateText("RobotCodeStatus", accountPage.transform, string.Empty, 26f);
        robotCodeStatus.alignment = TextAlignmentOptions.Center;
        SetLayoutHeight(robotCodeStatus.gameObject, 40f);

        CreateSectionHeader(accountPage.transform, "SectionYourCodes", "Your codes");

        // The codes this device holds, spelled out. A code is a bearer token — the player is meant to
        // pass it on to a teammate — and until now the only place it existed after being typed was
        // inside PlayerPrefs, so anyone who lost the message it came in could never share it again.
        // This is also what replaces the recovery ID: a new phone re-enters these, nothing else.
        TextMeshProUGUI yourCodesLabel = CreateText("YourCodesLabel", accountPage.transform,
            "No codes entered on this device.", 26f);
        yourCodesLabel.alignment = TextAlignmentOptions.TopLeft;
        yourCodesLabel.textWrappingMode = TextWrappingModes.Normal;
        // Deliberately NOT SetLayoutHeight: this is the one row whose height depends on how many
        // codes the player holds, and a fixed preferred height would clip the fourth one. Leaving
        // preferredHeight unset lets TMP's own ILayoutElement report the wrapped text's height, so
        // the row grows with the list; minHeight only keeps the empty state from collapsing.
        LayoutElement codesElement = yourCodesLabel.gameObject.AddComponent<LayoutElement>();
        codesElement.minHeight = 44f;
        codesElement.flexibleHeight = 0f;

        Button forgetCodesButton = CreateButton("ForgetCodesButton", accountPage.transform,
            "Forget Codes", 30f, NeutralColor);
        SetLayoutHeight(forgetCodesButton.gameObject, 56f);

        // NOTE: a "Your ID" section used to sit here — the uploader id minted on the first
        // submission, shown to be written down, with Copy and a paste-it-back Restore. It is gone.
        // It was an account system nobody asked for, protecting a link (device -> submission) that
        // the player never needs to follow: the robot comes back as a CODE, and the codes are listed
        // right above. A new phone re-enters those. The id itself is still minted and still used to
        // check the inbox, it just isn't a thing the player is asked to look after.
        CreateSectionHeader(accountPage.transform, "SectionSubmit", "Submit your own robot");

        // Entry point to the upload-your-own-robot screen.
        Button submitRobotButton = CreateButton("SubmitRobotButton", accountPage.transform,
            "Submit a Robot", 36f, AccentColor);
        SetLayoutHeight(submitRobotButton.gameObject, 80f);

        // Only the first page starts visible; the controller swaps the rest in.
        controlsPage.SetActive(false);
        accountPage.SetActive(false);

        settingsPanel.SetActive(false); // controller shows it via OnSettingsPressed

        // Controller config panel (inactive; opened from Settings > Configure Controller).
        ControllerConfigParts configParts = BuildControllerConfigPanel(canvasGo.transform);

        // Control layout panel (inactive; opened from Settings > Edit Control Layout).
        ControlsLayoutParts layoutParts = BuildControlsLayoutPanel(canvasGo.transform);

        // Submit-a-robot panel (inactive; opened from Settings > Submit a Robot).
        SubmitRobotParts submitParts = BuildSubmitRobotPanel(canvasGo.transform);

        // Inbox notice (inactive; shown at launch when a robot the player submitted has come back).
        InboxNoticeParts inboxParts = BuildInboxNotice(canvasGo.transform);

        // Loading overlay: built LAST so it's the top-most canvas child, covering everything while
        // the field scene loads. Inactive until Drive is pressed.
        GameObject loadingOverlay = BuildLoadingOverlay(canvasGo.transform);

        // Controller root: wire the private serialized refs (same SerializedObject pattern
        // as the Fix Robot Drive Collider tool) and persistent onClicks so everything
        // serializes into the scene.
        GameObject homeRoot = new GameObject("HomeScreen");
        HomeScreenController controller = homeRoot.AddComponent<HomeScreenController>();
        SerializedObject so = new SerializedObject(controller);
        // Re-load rather than trusting the instance loaded before NewScene: the scene swap can
        // destroy the native object behind an already-loaded asset reference, and a destroyed
        // object silently serializes as {fileID: 0} — the shipped-dead-model-list bug.
        RobotModelCatalog freshCatalog = RoboSimPaths.LoadRobotCatalog();
        so.FindProperty("catalog").objectReferenceValue = freshCatalog != null ? freshCatalog : catalog;
        so.FindProperty("mainPanel").objectReferenceValue = mainPanel;
        so.FindProperty("settingsPanel").objectReferenceValue = settingsPanel;
        // The stage AND the title. Both menu panels dock beside them, so only the three full-bleed
        // screens turn this off — see HomeScreenController.ShowStage.
        so.FindProperty("homeStage").objectReferenceValue = homeStage;
        so.FindProperty("titleDock").objectReferenceValue = titleDock;
        so.FindProperty("loadingOverlay").objectReferenceValue = loadingOverlay;
        so.FindProperty("publicModelListParent").objectReferenceValue = publicList;
        so.FindProperty("privateModelListParent").objectReferenceValue = privateList;
        so.FindProperty("privateEmptyLabel").objectReferenceValue = privateEmpty.gameObject;
        so.FindProperty("publicListViewport").objectReferenceValue = publicViewport;
        so.FindProperty("privateListViewport").objectReferenceValue = privateViewport;
        so.FindProperty("modelButtonTemplate").objectReferenceValue = template;
        so.FindProperty("settingsScroll").objectReferenceValue = settingsScroll;
        SerializedProperty tabButtonsProp = so.FindProperty("settingsTabButtons");
        SerializedProperty tabPagesProp = so.FindProperty("settingsTabPages");
        GameObject[] tabPages = { robotPage, controlsPage, accountPage };
        tabButtonsProp.arraySize = settingsTabs.Length;
        tabPagesProp.arraySize = tabPages.Length;
        for (int i = 0; i < settingsTabs.Length; i++)
            tabButtonsProp.GetArrayElementAtIndex(i).objectReferenceValue = settingsTabs[i];
        for (int i = 0; i < tabPages.Length; i++)
            tabPagesProp.GetArrayElementAtIndex(i).objectReferenceValue = tabPages[i];
        so.FindProperty("driveSensitivitySlider").objectReferenceValue = driveSensitivitySlider;
        so.FindProperty("driveSensitivityLabel").objectReferenceValue = driveSensitivityLabel;
        so.FindProperty("turnSensitivitySlider").objectReferenceValue = turnSensitivitySlider;
        so.FindProperty("turnSensitivityLabel").objectReferenceValue = turnSensitivityLabel;
        so.FindProperty("joystickSizeSlider").objectReferenceValue = joystickSlider;
        so.FindProperty("joystickSizeLabel").objectReferenceValue = joystickLabel;
        so.FindProperty("controlsOpacitySlider").objectReferenceValue = opacitySlider;
        so.FindProperty("controlsOpacityLabel").objectReferenceValue = opacityLabel;
        so.FindProperty("automaticMatchloadToggle").objectReferenceValue = autoMatchloadToggle;
        so.FindProperty("reverseDriveToggle").objectReferenceValue = reverseDriveToggle;
        so.FindProperty("matchTimerToggle").objectReferenceValue = matchTimerToggle;
        so.FindProperty("matchRobotsButton").objectReferenceValue = matchRobotsButton;
        so.FindProperty("aiLevelButton").objectReferenceValue = aiLevelButton;
        so.FindProperty("performanceStatsToggle").objectReferenceValue = performanceStatsToggle;
        so.FindProperty("homeStageButton").objectReferenceValue = homeStageButton;
        so.FindProperty("stageView").objectReferenceValue = stageView;
        so.FindProperty("robotCodeInput").objectReferenceValue = robotCodeInput;
        so.FindProperty("robotCodeStatusLabel").objectReferenceValue = robotCodeStatus;
        so.FindProperty("yourCodesLabel").objectReferenceValue = yourCodesLabel;
        so.FindProperty("uploadConfig").objectReferenceValue = RoboSimPaths.LoadUploadConfig();
        so.FindProperty("inboxNotice").objectReferenceValue = inboxParts.overlay;
        so.FindProperty("inboxLabel").objectReferenceValue = inboxParts.label;
        so.FindProperty("inboxMessageLabel").objectReferenceValue = inboxParts.message;
        so.FindProperty("inboxMessageViewport").objectReferenceValue = inboxParts.messageViewport;
        so.FindProperty("inboxActionLabel").objectReferenceValue = inboxParts.unlockLabel;

        // Runtime selection tints, written FROM the palette rather than kept in step with it by
        // hand. These are serialized fields with C# defaults, so before this the palette and the
        // tints were two independent copies of the same colours joined only by a comment — and a
        // restyle that missed the second copy leaves the selected robot row painted in the old
        // theme's blue while every other button has moved on.
        //
        // Note selected != primary: SelectedColor marks state ("this robot is chosen"), the
        // primary gradient marks an action ("tap this"). They used to be the same blue.
        so.FindProperty("settingsTabIndicator").objectReferenceValue = settingsTabIndicator;
        so.FindProperty("selectedTint").colorValue = SelectedColor;
        so.FindProperty("normalTint").colorValue = NeutralColor;

        // Controller config screen: same root object, wired to the diagram it opens.
        ControllerConfigScreen configScreen = homeRoot.AddComponent<ControllerConfigScreen>();
        SerializedObject configSo = new SerializedObject(configScreen);
        configSo.FindProperty("catalog").objectReferenceValue = freshCatalog != null ? freshCatalog : catalog;
        configSo.FindProperty("panel").objectReferenceValue = configParts.panel;
        configSo.FindProperty("headerLabel").objectReferenceValue = configParts.header;
        configSo.FindProperty("emptyStateLabel").objectReferenceValue = configParts.emptyState;
        SerializedProperty buttonsProp = configSo.FindProperty("buttons");
        SerializedProperty labelsProp = configSo.FindProperty("assignmentLabels");
        buttonsProp.arraySize = configParts.buttons.Length;
        labelsProp.arraySize = configParts.captions.Length;
        for (int i = 0; i < configParts.buttons.Length; i++)
        {
            buttonsProp.GetArrayElementAtIndex(i).objectReferenceValue = configParts.buttons[i];
            labelsProp.GetArrayElementAtIndex(i).objectReferenceValue = configParts.captions[i];
        }
        configSo.FindProperty("assignmentPanel").objectReferenceValue = configParts.assignmentPanel;
        configSo.FindProperty("assignmentHeader").objectReferenceValue = configParts.assignmentHeader;
        configSo.FindProperty("assignmentListParent").objectReferenceValue = configParts.assignmentList;
        configSo.FindProperty("assignmentRowTemplate").objectReferenceValue = configParts.rowTemplate;
        configSo.FindProperty("clearButton").objectReferenceValue = configParts.clearButton;
        configSo.FindProperty("cancelButton").objectReferenceValue = configParts.cancelButton;
        configSo.FindProperty("controlStyleButton").objectReferenceValue = configParts.controlStyleButton;
        configSo.FindProperty("resetDefaultsButton").objectReferenceValue = configParts.resetDefaultsButton;

        // The config screen's four tints, from the same palette, for the same reason as above.
        // "A button that has something mapped" and "a popup row already on this button" both mean
        // CHOSEN, so both take SelectedColor; the popup row used to be a one-off green that
        // appeared nowhere else in the app.
        configSo.FindProperty("assignedTint").colorValue = SelectedColor;
        configSo.FindProperty("unassignedTint").colorValue = NeutralColor;
        configSo.FindProperty("selectedRowTint").colorValue = SelectedColor;
        configSo.FindProperty("rowTint").colorValue = NeutralColor;
        configSo.ApplyModifiedPropertiesWithoutUndo();

        so.FindProperty("controllerConfig").objectReferenceValue = configScreen;

        // Controls layout screen: same root object, wired to the preview it drives.
        ControlsLayoutScreen layoutScreen = homeRoot.AddComponent<ControlsLayoutScreen>();
        SerializedObject layoutSo = new SerializedObject(layoutScreen);
        layoutSo.FindProperty("panel").objectReferenceValue = layoutParts.panel;
        SerializedProperty proxiesProp = layoutSo.FindProperty("proxies");
        proxiesProp.arraySize = layoutParts.proxies.Length;
        for (int i = 0; i < layoutParts.proxies.Length; i++)
            proxiesProp.GetArrayElementAtIndex(i).objectReferenceValue = layoutParts.proxies[i];
        layoutSo.ApplyModifiedPropertiesWithoutUndo();

        so.FindProperty("controlsLayout").objectReferenceValue = layoutScreen;

        // Submit-a-robot screen: same root object, wired to its panel and the upload destination.
        SubmitRobotScreen submitScreen = homeRoot.AddComponent<SubmitRobotScreen>();
        SerializedObject submitSo = new SerializedObject(submitScreen);
        submitSo.FindProperty("panel").objectReferenceValue = submitParts.panel;
        submitSo.FindProperty("config").objectReferenceValue = RoboSimPaths.LoadUploadConfig();
        submitSo.FindProperty("teamInput").objectReferenceValue = submitParts.team;
        submitSo.FindProperty("robotInput").objectReferenceValue = submitParts.robot;
        submitSo.FindProperty("contactInput").objectReferenceValue = submitParts.contact;
        submitSo.FindProperty("notesInput").objectReferenceValue = submitParts.notes;
        submitSo.FindProperty("sharingButton").objectReferenceValue = submitParts.sharing;
        submitSo.FindProperty("chooseFileButton").objectReferenceValue = submitParts.chooseFile;
        submitSo.FindProperty("fileLabel").objectReferenceValue = submitParts.fileLabel;
        submitSo.FindProperty("sendButton").objectReferenceValue = submitParts.send;
        submitSo.FindProperty("progressBar").objectReferenceValue = submitParts.progress;
        submitSo.FindProperty("statusLabel").objectReferenceValue = submitParts.status;
        submitSo.ApplyModifiedPropertiesWithoutUndo();

        so.FindProperty("submitRobot").objectReferenceValue = submitScreen;
        so.ApplyModifiedPropertiesWithoutUndo();

        // The robot stage's window: the catalog it listens to for the selected robot (re-loaded, for the
        // same reason as the controller's above), the rig it drives, and what it fills in.
        SerializedObject viewSo = new SerializedObject(stageView);
        viewSo.FindProperty("catalog").objectReferenceValue = freshCatalog != null ? freshCatalog : catalog;
        viewSo.FindProperty("stage").objectReferenceValue = stageRig;
        viewSo.FindProperty("stageCamera").objectReferenceValue = stageCamera;
        viewSo.FindProperty("fallbackMark").objectReferenceValue = chassisMark;
        viewSo.FindProperty("nameLabel").objectReferenceValue = stageName;
        viewSo.FindProperty("chipRow").objectReferenceValue = stageChips;
        SerializedProperty chipSlots = viewSo.FindProperty("chipLabels");
        chipSlots.arraySize = stageChipLabels.Length;
        for (int slot = 0; slot < stageChipLabels.Length; slot++)
            chipSlots.GetArrayElementAtIndex(slot).objectReferenceValue = stageChipLabels[slot];
        viewSo.FindProperty("wattsColor").colorValue = SelectedColor;
        viewSo.ApplyModifiedPropertiesWithoutUndo();

        UnityEventTools.AddPersistentListener(matchButton.onClick, controller.OnMatchPressed);
        UnityEventTools.AddPersistentListener(skillsButton.onClick, controller.OnSkillsPressed);
        UnityEventTools.AddPersistentListener(settingsButton.onClick, controller.OnSettingsPressed);
        UnityEventTools.AddPersistentListener(backButton.onClick, controller.OnBackPressed);
        UnityEventTools.AddPersistentListener(configureButton.onClick, controller.OnConfigureControllerPressed);
        UnityEventTools.AddPersistentListener(settingsTabs[0].onClick, controller.OnRobotTabPressed);
        UnityEventTools.AddPersistentListener(settingsTabs[1].onClick, controller.OnControlsTabPressed);
        UnityEventTools.AddPersistentListener(settingsTabs[2].onClick, controller.OnAccountTabPressed);
        UnityEventTools.AddPersistentListener(unlockButton.onClick, controller.OnUnlockCodePressed);
        UnityEventTools.AddPersistentListener(forgetCodesButton.onClick, controller.OnForgetCodesPressed);
        UnityEventTools.AddPersistentListener(configParts.backButton.onClick, controller.OnConfigBackPressed);
        UnityEventTools.AddPersistentListener(editLayoutButton.onClick, controller.OnEditLayoutPressed);
        UnityEventTools.AddPersistentListener(layoutParts.backButton.onClick, controller.OnLayoutBackPressed);
        UnityEventTools.AddPersistentListener(layoutParts.resetButton.onClick, layoutScreen.OnResetPressed);
        UnityEventTools.AddPersistentListener(submitRobotButton.onClick, controller.OnSubmitRobotPressed);
        UnityEventTools.AddPersistentListener(submitParts.backButton.onClick, controller.OnSubmitBackPressed);
        UnityEventTools.AddPersistentListener(submitParts.chooseFile.onClick, submitScreen.OnChooseFilePressed);
        UnityEventTools.AddPersistentListener(submitParts.sharing.onClick, submitScreen.OnSharingPressed);
        UnityEventTools.AddPersistentListener(submitParts.send.onClick, submitScreen.OnSendPressed);
        UnityEventTools.AddPersistentListener(inboxParts.unlockButton.onClick, controller.OnInboxUnlockPressed);
    }

    // --- The robot stage ---

    // The home scene's lighting, which until the stage existed nothing had ever set. A new scene lights
    // itself from Unity's default procedural sky — a daylight blue that, as ambient, would light the
    // robot's shadowed side sky-blue against the navy UI. Set here, between NewScene (which resets it)
    // and the save.
    //
    // Ambient from the palette instead: the icon's navy family, lighter above, darkest below, so a
    // robot's underside reads as part of the screen rather than a hole in it. No sky and no reflection
    // source: both cameras clear to a solid colour, so a skybox would be drawn by neither and only cost
    // a reflection capture at load.
    private static void ApplyStageLighting()
    {
        RenderSettings.skybox = null;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = NeutralColor;
        RenderSettings.ambientEquatorColor = PanelColor;
        RenderSettings.ambientGroundColor = ListColor;
        RenderSettings.defaultReflectionMode = UnityEngine.Rendering.DefaultReflectionMode.Custom;
        RenderSettings.customReflectionTexture = null;
        RenderSettings.fog = false;
    }

    // The robot stage's 3D half: a camera and three lights on one turning pivot, the holder the robot
    // stands in, and an inactive staging object robots are built under. See RobotStage for why the
    // camera orbits and the robot doesn't.
    private static RobotStage BuildRobotStage(Camera mainCamera, out Camera stageCamera)
    {
        GameObject root = new GameObject("RobotStage");
        RobotStage stage = root.AddComponent<RobotStage>();

        GameObject pivot = new GameObject("StagePivot");
        pivot.transform.SetParent(root.transform, false);
        GameObject holder = new GameObject("StageRobotHolder");
        holder.transform.SetParent(root.transform, false);
        GameObject staging = new GameObject("StageStaging");
        staging.transform.SetParent(root.transform, false);
        staging.SetActive(false);

        GameObject cameraGo = new GameObject("StageCamera");
        cameraGo.transform.SetParent(pivot.transform, false);
        stageCamera = cameraGo.AddComponent<Camera>();
        stageCamera.clearFlags = CameraClearFlags.SolidColor;
        // Transparent, so the robot composites over the backdrop — but NAVY at zero alpha, not black.
        // The texture is shown slightly scaled, and bilinear filtering blends each edge pixel of the
        // robot with its transparent neighbours: black ones would outline every edge in a dark fringe
        // against the navy, navy ones blend into it.
        Color clear = Color.Lerp(BackgroundTopColor, BackgroundBottomColor, 0.5f);
        clear.a = 0f;
        stageCamera.backgroundColor = clear;
        stageCamera.cullingMask = 1 << RobotShowcase.LayerIndex;
        stageCamera.fieldOfView = StageFieldOfView;
        stageCamera.allowHDR = false;
        stageCamera.allowMSAA = false;
        stageCamera.useOcclusionCulling = false;
        // BELOW the main camera in render order, by a WHOLE number. URP draws this overlay canvas itself,
        // on whichever camera is both screen-bound and the LAST base camera; one with a target texture is
        // not screen-bound, so if it sorted last NEITHER camera would draw the UI and the whole home
        // screen would blink out on every frame the stage draws. Cameras sort on (int)depth, and a tie
        // leaves the order to an unstable sort — hence a whole number clear of the main camera's.
        stageCamera.depth = mainCamera.depth - 10f;
        // RobotStageView switches it on for the frames it draws.
        stageCamera.enabled = false;

        UniversalAdditionalCameraData stageData = stageCamera.GetUniversalAdditionalCameraData();
        stageData.renderType = CameraRenderType.Base;
        stageData.renderShadows = false;
        stageData.renderPostProcessing = false;
        stageData.requiresDepthOption = CameraOverrideOption.Off;
        stageData.requiresColorOption = CameraOverrideOption.Off;
        stageData.antialiasing = AntialiasingMode.None;
        stageData.stopNaN = false;
        stageData.dithering = false;
        stageData.volumeLayerMask = 0;

        // Three lights on the pivot, so they turn with the camera and the robot is lit the same way from
        // every angle of the turn. In pivot space the camera looks along +Z, so "front" is -Z. All three
        // shadowless: a shadowless renderer skips the shadow DRAWS, but only shadowless lights skip the
        // shadow PASS, and the phone tier has main-light shadows on.
        //
        //   key  — warm, from above, front-right
        //   fill — cool and weaker, from the front-left, lifting what the key leaves in shadow
        //   rim  — the icon's cyan, from behind and above, catching the top and back edges
        //
        // The strengths were MEASURED, not picked: five rigs rendered headlessly on three robots. The stage
        // camera has no tonemapping (nor does the field), so light much past 1.2 on this near-white aluminium
        // just clips — a 1.5 key turned 30-41% of every robot pure white, and the V5 motors from dark grey to
        // white. The fill is what tints: at 0.5 a quarter of each robot read blue, at 0.22 it is 2-4%. The rim
        // sits 10 degrees up, so it grazes the top and back edges instead of washing the tops cyan.
        Light key = CreateStageLight("KeyLight", pivot.transform, KeyLightColor, 1.2f, new Vector3(42f, -38f, 0f));
        CreateStageLight("FillLight", pivot.transform, FillLightColor, 0.22f, new Vector3(12f, 48f, 0f));
        CreateStageLight("RimLight", pivot.transform, PrimaryBottomColor, 0.9f, new Vector3(10f, 205f, 0f));
        RenderSettings.sun = key;

        SerializedObject so = new SerializedObject(stage);
        so.FindProperty("pivot").objectReferenceValue = pivot.transform;
        so.FindProperty("stageCamera").objectReferenceValue = stageCamera;
        so.FindProperty("holder").objectReferenceValue = holder.transform;
        so.FindProperty("staging").objectReferenceValue = staging.transform;
        so.ApplyModifiedPropertiesWithoutUndo();
        return stage;
    }

    // One of the stage's chips: a rounded fill, with its label padded inside it. Saved switched off.
    private static TextMeshProUGUI CreateStageChip(Transform row, int number)
    {
        GameObject chip = CreateUIObject($"StageChip{number}", row);
        Image fill = chip.AddComponent<Image>();
        fill.sprite = HomeThemeSprites.Button;
        fill.type = Image.Type.Sliced;
        fill.pixelsPerUnitMultiplier = StageChipRoundness;
        fill.color = StageChipColor;
        fill.raycastTarget = false;
        HorizontalLayoutGroup inside = chip.AddComponent<HorizontalLayoutGroup>();
        inside.padding = new RectOffset(StageChipPadding, StageChipPadding, 0, 0);
        inside.childAlignment = TextAnchor.MiddleCenter;
        inside.childControlWidth = true;
        inside.childControlHeight = true;
        inside.childForceExpandWidth = false;
        inside.childForceExpandHeight = true;

        TextMeshProUGUI label = CreateText("Label", chip.transform, string.Empty, StageChipFontSize);
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.raycastTarget = false;
        chip.SetActive(false);
        return label;
    }

    private static Light CreateStageLight(string name, Transform pivot, Color color, float intensity, Vector3 euler)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(pivot, false);
        go.transform.localRotation = Quaternion.Euler(euler);
        Light light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = color;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
        light.renderMode = LightRenderMode.ForcePixel;
        light.lightmapBakeType = LightmapBakeType.Realtime;
        // Documents intent. URP masks lights with rendering layers rather than this, but the stage is the
        // only 3D thing in the scene, so what these light is the robot either way.
        light.cullingMask = 1 << RobotShowcase.LayerIndex;
        return light;
    }

    // --- Robot inbox notice ---

    private class InboxNoticeParts
    {
        public GameObject overlay;
        public TextMeshProUGUI label;
        public TextMeshProUGUI message;
        public LayoutElement messageViewport;
        public Button unlockButton;
        public TextMeshProUGUI unlockLabel;
    }

    // Whatever came back about a submitted robot: that it has arrived, with a button that enters the
    // owner code — or that it couldn't be set up, and what to change so it can be.
    //
    // A DIALOG, not the banner this used to be. The banner was sized for one bold line and sat in the
    // gap above the main panel; a real message ("the arm came in as one solid piece, so nothing can
    // pivot — re-export with the arm as its own component") is four or five lines, and a panel that
    // grows to fit one either walks up into the title or down over the Drive button. Neither is a
    // layout that can be tuned into working, because the developer writing the message decides its
    // length. So: centred, dimmed behind, message capped and scrolling, one button out.
    //
    // Built before the loading overlay so the overlay stays the top-most canvas child.
    private static InboxNoticeParts BuildInboxNotice(Transform canvas)
    {
        var parts = new InboxNoticeParts();

        GameObject overlay = CreateUIObject("InboxNotice", canvas);
        RectTransform overlayRect = (RectTransform)overlay.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        overlayRect.offsetMin = Vector2.zero;
        overlayRect.offsetMax = Vector2.zero;
        // Dimmed rather than opaque: the home screen stays recognisable behind it, so this reads as
        // something on top of the app instead of a screen the app has moved to. raycastTarget stays
        // true, which is what stops a tap landing on Drive through the dim.
        Image scrim = overlay.AddComponent<Image>();
        scrim.color = DimColor;
        scrim.raycastTarget = true;
        parts.overlay = overlay;

        GameObject panel = CreatePanel("InboxPanel", overlay.transform, new Vector2(800f, 200f));
        AddVerticalLayout(panel, 24, 18f);
        ContentSizeFitter panelFitter = panel.AddComponent<ContentSizeFitter>();
        panelFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        parts.label = CreateText("InboxLabel", panel.transform, "Your robot is ready.", 34f);
        parts.label.fontStyle = FontStyles.Bold;
        SetLayoutHeight(parts.label.gameObject, 56f);

        // The message scrolls inside a capped viewport. Its height is set at runtime from the text's
        // own preferred height (HomeScreenController.ShowInboxNotice), so a one-line aside takes one
        // line and a set of re-export instructions takes the cap and scrolls.
        GameObject messageViewport = CreateUIObject("InboxMessageViewport", panel.transform);
        Image messageCatcher = messageViewport.AddComponent<Image>();
        messageCatcher.color = Color.clear;
        messageCatcher.raycastTarget = true; // else the gaps between lines can't be dragged
        messageViewport.AddComponent<RectMask2D>();
        parts.messageViewport = messageViewport.AddComponent<LayoutElement>();
        parts.messageViewport.flexibleHeight = 0f;
        parts.messageViewport.preferredHeight = 120f; // authored default; the controller overwrites it

        parts.message = CreateText("InboxMessage", messageViewport.transform, string.Empty, 26f);
        parts.message.alignment = TextAlignmentOptions.TopLeft;
        parts.message.color = new Color(TextColor.r, TextColor.g, TextColor.b, 0.88f);
        RectTransform messageRect = parts.message.rectTransform;
        messageRect.anchorMin = new Vector2(0f, 1f);
        messageRect.anchorMax = new Vector2(1f, 1f);
        messageRect.pivot = new Vector2(0.5f, 1f);
        messageRect.anchoredPosition = Vector2.zero;
        messageRect.sizeDelta = Vector2.zero;
        ContentSizeFitter messageFitter = parts.message.gameObject.AddComponent<ContentSizeFitter>();
        messageFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // A plain ScrollRect here, not a NestedScrollRect: this dialog has no scroll view above it to
        // hand a drag back to.
        ScrollRect messageScroll = messageViewport.AddComponent<ScrollRect>();
        messageScroll.horizontal = false;
        messageScroll.vertical = true;
        messageScroll.movementType = ScrollRect.MovementType.Clamped;
        messageScroll.scrollSensitivity = 28f;
        messageScroll.viewport = (RectTransform)messageViewport.transform;
        messageScroll.content = messageRect;

        messageViewport.SetActive(false); // shown only when there is something to say

        parts.unlockButton = CreateButton("InboxUnlockButton", panel.transform,
            "Add it to my list", 32f, AccentColor);
        SetLayoutHeight(parts.unlockButton.gameObject, 64f);
        // The same button dismisses a note that has no code to add, so its caption is set at runtime.
        parts.unlockLabel = parts.unlockButton.GetComponentInChildren<TextMeshProUGUI>(true);

        overlay.SetActive(false); // shown only when the inbox actually has something waiting
        return parts;
    }

    // --- Controller config panel ---

    private class ControllerConfigParts
    {
        public GameObject panel;
        public TextMeshProUGUI header;
        public GameObject emptyState;
        public Button[] buttons = new Button[ControllerMapSettings.ButtonCount];
        public TextMeshProUGUI[] captions = new TextMeshProUGUI[ControllerMapSettings.ButtonCount];
        public GameObject assignmentPanel; // the dim with the popup on it: what the screen shows and hides
        public TextMeshProUGUI assignmentHeader;
        public Transform assignmentList;
        public Button rowTemplate;
        public Button clearButton;
        public Button cancelButton;
        public Button controlStyleButton;
        public Button resetDefaultsButton;
        public Button backButton;
    }

    // Near-fullscreen panel showing a stylized controller: 12 tappable buttons laid out like a V5
    // controller (shoulders in the top corners, the sticks between them, the arrow and XBAY
    // diamonds below), each with a caption beside it naming what it drives.
    // Tapping a button opens the assignment popup; ControllerConfigScreen drives the logic.
    private static ControllerConfigParts BuildControllerConfigPanel(Transform canvas)
    {
        var parts = new ControllerConfigParts();

        // The size passed here is replaced by FillParent; the panel takes the canvas less a margin.
        GameObject panel = CreatePanel("ControllerConfigPanel", canvas, new Vector2(1700f, 980f));
        FillParent(panel, StageMargin);
        parts.panel = panel;

        parts.header = CreateText("ConfigHeader", panel.transform, "Controller", 48f);
        parts.header.fontStyle = FontStyles.Bold;
        NeverWrap(parts.header, 32f); // a long robot name shrinks the title instead of wrapping it
        RectTransform headerRect = parts.header.rectTransform;
        headerRect.anchorMin = headerRect.anchorMax = new Vector2(0.5f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = new Vector2(0f, -20f);
        headerRect.sizeDelta = new Vector2(1200f, 60f);

        TextMeshProUGUI emptyState = CreateText("EmptyStateLabel", panel.transform,
            "This robot has no mechanisms to control. Import a URDF robot with arm or piston " +
            "joints, then map its buttons here.", 28f);
        RectTransform emptyRect = emptyState.rectTransform;
        emptyRect.anchorMin = emptyRect.anchorMax = new Vector2(0.5f, 1f);
        emptyRect.pivot = new Vector2(0.5f, 1f);
        emptyRect.anchoredPosition = new Vector2(0f, -84f);
        emptyRect.sizeDelta = new Vector2(1500f, 76f);
        parts.emptyState = emptyState.gameObject;

        // The room the diagram may use: from under the empty-state label down to a clear gap above
        // the button row. Stretched, so it shrinks with the panel — a 6.5" phone's panel is ~899
        // units tall against ~1167 on a 13" iPad, and at the phone's height a fixed 700-tall diagram
        // left the Back row 12 units off the dark backdrop, reading as no padding at all.
        GameObject diagramArea = CreateUIObject("ConfigDiagramArea", panel.transform);
        RectTransform diagramAreaRect = (RectTransform)diagramArea.transform;
        diagramAreaRect.anchorMin = Vector2.zero;
        diagramAreaRect.anchorMax = Vector2.one;
        // The panel now fits the canvas, so this inset is just the gap between the dark content
        // area and the panel's own edge — the same StageGutter used between stage and menu.
        diagramAreaRect.offsetMin = new Vector2(StageGutter, BottomRowInset + BottomRowHeight + 24f);
        diagramAreaRect.offsetMax = new Vector2(-StageGutter, -176f); // clear of the header and empty state

        GameObject diagram = CreateUIObject("ControllerDiagram", diagramArea.transform);
        RectTransform diagramRect = (RectTransform)diagram.transform;
        diagramRect.anchorMin = diagramRect.anchorMax = new Vector2(0.5f, 0.5f);
        diagramRect.pivot = new Vector2(0.5f, 0.5f);
        diagramRect.anchoredPosition = Vector2.zero;
        diagramRect.sizeDelta = new Vector2(1560f, 700f);
        // Scaled rather than resized: the twelve pills sit at absolute offsets from the diagram's
        // centre, so resizing would slide the backdrop out from under them.
        ScaleToFitParent diagramFit = diagramArea.AddComponent<ScaleToFitParent>();
        diagramFit.target = diagramRect;
        Image diagramImage = diagram.AddComponent<Image>();
        diagramImage.sprite = HomeThemeSprites.Panel;
        diagramImage.type = Image.Type.Sliced;
        diagramImage.color = ListColor;

        // The sticks sit between the shoulder buttons, above the two diamonds, as they do on a V5
        // controller. Decorative: the drive is always on them.
        AddDecorativeStick(diagram.transform, "LeftStickMarker", new Vector2(-150f, 260f));
        AddDecorativeStick(diagram.transform, "RightStickMarker", new Vector2(150f, 260f));

        // Every button's caption has a box of its own that no other button or caption reaches into, so
        // what a button drives is never drawn under the next button. Every caption used to hang BELOW
        // its button, and that is exactly what happened: R1's second line went under R2, and a two-line
        // caption under Up ran into Left and Right.
        //   Shoulders: beside the pill, on the side facing the middle, where the diagram is empty.
        //   Diamonds: on the side facing AWAY from the diamond's centre (Up above, Down below, Left to
        //   the left, Right to the right), which is empty by construction. The two diamonds sit far
        //   enough apart that Right's caption and Y's, which both face the gap between them, fit side
        //   by side.
        // ControllerConfigLayoutValidation holds all of it at both store sizes.
        // ControllerButton order: L1 L2 R1 R2 | Up Down Left Right | X B A Y.
        Vector2 pillSize = new Vector2(170f, 70f);
        parts.buttons[0] = CreateConfigButton(diagram.transform, "CfgL1", "L1", new Vector2(-620f, 300f),
            pillSize, false, CaptionSide.Right, out parts.captions[0]);
        parts.buttons[1] = CreateConfigButton(diagram.transform, "CfgL2", "L2", new Vector2(-620f, 200f),
            pillSize, false, CaptionSide.Right, out parts.captions[1]);
        parts.buttons[2] = CreateConfigButton(diagram.transform, "CfgR1", "R1", new Vector2(620f, 300f),
            pillSize, false, CaptionSide.Left, out parts.captions[2]);
        parts.buttons[3] = CreateConfigButton(diagram.transform, "CfgR2", "R2", new Vector2(620f, 200f),
            pillSize, false, CaptionSide.Left, out parts.captions[3]);

        // The d-pad draws the field's arrow glyph rather than the words, which filled its circles
        // ("Down" took 81% of one). The glyph points down, so Up is a half turn.
        Vector2 roundSize = new Vector2(76f, 76f);
        Vector2 dPad = new Vector2(-384f, -100f), face = new Vector2(384f, -100f);
        const float spread = 110f;
        parts.buttons[4] = CreateConfigButton(diagram.transform, "CfgUp", null, dPad + new Vector2(0f, spread),
            roundSize, true, CaptionSide.Above, out parts.captions[4], 180f);
        parts.buttons[5] = CreateConfigButton(diagram.transform, "CfgDown", null, dPad + new Vector2(0f, -spread),
            roundSize, true, CaptionSide.Below, out parts.captions[5], 0f);
        parts.buttons[6] = CreateConfigButton(diagram.transform, "CfgLeft", null, dPad + new Vector2(-spread, 0f),
            roundSize, true, CaptionSide.Left, out parts.captions[6], -90f);
        parts.buttons[7] = CreateConfigButton(diagram.transform, "CfgRight", null, dPad + new Vector2(spread, 0f),
            roundSize, true, CaptionSide.Right, out parts.captions[7], 90f);

        parts.buttons[8] = CreateConfigButton(diagram.transform, "CfgX", "X", face + new Vector2(0f, spread),
            roundSize, true, CaptionSide.Above, out parts.captions[8]);
        parts.buttons[9] = CreateConfigButton(diagram.transform, "CfgB", "B", face + new Vector2(spread, 0f),
            roundSize, true, CaptionSide.Right, out parts.captions[9]);
        parts.buttons[10] = CreateConfigButton(diagram.transform, "CfgA", "A", face + new Vector2(0f, -spread),
            roundSize, true, CaptionSide.Below, out parts.captions[10]);
        parts.buttons[11] = CreateConfigButton(diagram.transform, "CfgY", "Y", face + new Vector2(-spread, 0f),
            roundSize, true, CaptionSide.Left, out parts.captions[11]);

        // Bottom row: Back | Control Style | Reset to Default, inside a layout group.
        //
        // The group is the point. Two of the three are hidden per robot — Control Style needs at
        // least one mechanism, Reset to Default needs the robot to actually ship a default layout —
        // so the row was authored at fixed x = -330 / 0 / +330 and then lost buttons at runtime,
        // leaving whatever survived stranded at its absolute slot. On a bare drivetrain that meant
        // a lone Back button sitting 330 units left of centre, which is what "the Back button is
        // un-centered" is. A HorizontalLayoutGroup lays out only ACTIVE children, so the row
        // re-centres itself for any subset, including combinations nobody enumerated.
        //
        // Created before AssignmentPanel below so the popup stays the last sibling and keeps
        // drawing on top of these.
        GameObject bottomRow = CreateUIObject("ConfigBottomRow", panel.transform);
        RectTransform rowRect = (RectTransform)bottomRow.transform;
        rowRect.anchorMin = new Vector2(0f, 0f);
        rowRect.anchorMax = new Vector2(1f, 0f);
        rowRect.pivot = new Vector2(0.5f, 0f);
        rowRect.offsetMin = new Vector2(12f, BottomRowInset);
        rowRect.offsetMax = new Vector2(-12f, BottomRowInset + BottomRowHeight);
        HorizontalLayoutGroup rowLayout = bottomRow.AddComponent<HorizontalLayoutGroup>();
        rowLayout.spacing = 40f;
        rowLayout.childAlignment = TextAnchor.MiddleCenter;
        // Both false, and both load-bearing: childControlWidth would discard the per-button widths
        // below, and childForceExpandWidth would make the children fill the row so MiddleCenter
        // had nothing left to centre.
        rowLayout.childControlWidth = false;
        rowLayout.childControlHeight = false;
        rowLayout.childForceExpandWidth = false;
        rowLayout.childForceExpandHeight = false;

        // The layout group drives each child's anchors and x position, so only the size is set
        // here — authoring anchors as well would bake dead values that read as authoritative.
        parts.backButton = CreateButton("ConfigBackButton", bottomRow.transform, "Back", 36f, AccentColor);
        ((RectTransform)parts.backButton.transform).sizeDelta = new Vector2(240f, 64f);

        // Switches a mechanism between one- and two-button control (ControllerConfigScreen reuses
        // the assignment popup for it).
        parts.controlStyleButton = CreateButton("ControlStyleButton", bottomRow.transform,
            "Control Style", 36f, NeutralColor);
        ((RectTransform)parts.controlStyleButton.transform).sizeDelta = new Vector2(300f, 64f);

        // Puts this robot's shipped layout back. ControllerConfigScreen hides it for a robot that
        // ships without one, so it never offers to restore something that doesn't exist.
        parts.resetDefaultsButton = CreateButton("ResetDefaultsButton", bottomRow.transform,
            "Reset to Default", 32f, NeutralColor);
        ((RectTransform)parts.resetDefaultsButton.transform).sizeDelta = new Vector2(300f, 64f);

        // Assignment popup: header + scrollable option list + Clear/Done. Scrolls because a
        // many-motor robot yields two rows per motor.
        //
        // It sits on a dim that covers the whole screen, and the DIM is what the screen shows and hides
        // (the assignmentPanel ref), so the two can't be out of step. The dim also takes every tap
        // outside the popup: one landing on the diagram behind would open another button's popup
        // underneath this one.
        GameObject overlay = CreateUIObject("AssignmentOverlay", panel.transform);
        RectTransform overlayRect = (RectTransform)overlay.transform;
        overlayRect.anchorMin = Vector2.zero;
        overlayRect.anchorMax = Vector2.one;
        // The panel is inset StageMargin from the canvas (FillParent above); reaching back out by the
        // same amount covers the canvas.
        overlayRect.offsetMin = new Vector2(-StageMargin, -StageMargin);
        overlayRect.offsetMax = new Vector2(StageMargin, StageMargin);
        Image dim = overlay.AddComponent<Image>();
        dim.color = DimColor;
        dim.raycastTarget = true;
        parts.assignmentPanel = overlay;

        // The popup lives in the band between the title and the bottom row and is never taller than it.
        // At a fixed 780 it was taller than a 6.5" phone leaves (the canvas there is 979 units, the
        // panel 899), so it cut through the title and the Back / Control Style / Reset row showed
        // half-hidden beneath it. The band's layout group gives it min(780, the band), centred.
        float headerBottom = -headerRect.anchoredPosition.y + headerRect.sizeDelta.y;
        GameObject band = CreateUIObject("AssignmentBand", overlay.transform);
        RectTransform bandRect = (RectTransform)band.transform;
        bandRect.anchorMin = Vector2.zero;
        bandRect.anchorMax = Vector2.one;
        bandRect.offsetMin = new Vector2(0f, StageMargin + BottomRowInset + BottomRowHeight + PopupGap);
        bandRect.offsetMax = new Vector2(0f, -(StageMargin + headerBottom + PopupGap));
        VerticalLayoutGroup bandLayout = band.AddComponent<VerticalLayoutGroup>();
        bandLayout.childAlignment = TextAnchor.MiddleCenter;
        bandLayout.childControlWidth = false; // the popup keeps its own width...
        bandLayout.childControlHeight = true; // ...and takes its height from the LayoutElement below
        bandLayout.childForceExpandWidth = false;
        bandLayout.childForceExpandHeight = false;

        GameObject assignmentPanel = CreatePanel("AssignmentPanel", band.transform, new Vector2(720f, 780f));
        LayoutElement popupHeight = assignmentPanel.AddComponent<LayoutElement>();
        popupHeight.minHeight = 0f;
        popupHeight.preferredHeight = 780f;
        popupHeight.flexibleHeight = 0f;
        AddVerticalLayout(assignmentPanel, 28, 14f);

        parts.assignmentHeader = CreateText("AssignmentHeader", assignmentPanel.transform, "Assign", 40f);
        parts.assignmentHeader.fontStyle = FontStyles.Bold;
        SetLayoutHeight(parts.assignmentHeader.gameObject, 52f);

        GameObject scroll = CreateUIObject("AssignmentScroll", assignmentPanel.transform);
        Image scrollImage = scroll.AddComponent<Image>(); // list backdrop + drag-catcher
        scrollImage.sprite = HomeThemeSprites.Panel;
        scrollImage.type = Image.Type.Sliced;
        scrollImage.color = ListColor;
        scroll.AddComponent<RectMask2D>();
        ScrollRect scrollRect = scroll.AddComponent<ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.scrollSensitivity = 28f; // the default 1 crawls; match the settings list
        LayoutElement scrollElement = scroll.AddComponent<LayoutElement>();
        scrollElement.flexibleHeight = 1f; // the list absorbs the leftover popup height

        GameObject list = CreateUIObject("AssignmentList", scroll.transform);
        RectTransform listRect = (RectTransform)list.transform;
        listRect.anchorMin = new Vector2(0f, 1f);
        listRect.anchorMax = new Vector2(1f, 1f);
        listRect.pivot = new Vector2(0.5f, 1f);
        listRect.anchoredPosition = Vector2.zero;
        listRect.sizeDelta = Vector2.zero;
        VerticalLayoutGroup listLayout = AddVerticalLayout(list, 16, 12f);
        listLayout.childAlignment = TextAnchor.UpperCenter;
        ContentSizeFitter fitter = list.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        scrollRect.content = listRect;
        scrollRect.viewport = (RectTransform)scroll.transform;
        parts.assignmentList = list.transform;

        // One line for an assignment row ("Cascade Lift — Forward (hold)"), two for a control-style
        // row: the mechanism, then the choice in smaller, muted text beneath it. A layout group sizes
        // the row from the lines that are showing, so a row is never told how tall to be. Neither line
        // wraps: a name too long for the row shrinks, then ends in an ellipsis, instead of spilling out
        // of it, which is what the one-line style rows did ("Scoring Intake — 2 buttons (hold fwd /
        // rev)" wrapped to two lines in a row with room for one).
        parts.rowTemplate = CreateButton("AssignmentRowTemplate", list.transform,
            "Mechanism — Forward", 32f, NeutralColor);
        VerticalLayoutGroup rowLines = parts.rowTemplate.gameObject.AddComponent<VerticalLayoutGroup>();
        rowLines.padding = new RectOffset(16, 16, 8, 8);
        rowLines.childAlignment = TextAnchor.MiddleCenter;
        rowLines.childControlWidth = true;
        rowLines.childControlHeight = true;
        rowLines.childForceExpandWidth = true;
        rowLines.childForceExpandHeight = false;
        TextMeshProUGUI rowLabel = parts.rowTemplate.GetComponentInChildren<TextMeshProUGUI>(true);
        NeverWrap(rowLabel, 22f);
        SetLayoutHeight(rowLabel.gameObject, 48f);
        TextMeshProUGUI rowDetail = CreateText(ControllerConfigScreen.RowDetailName, parts.rowTemplate.transform,
            "2 buttons (hold fwd / rev)", 24f);
        rowDetail.color = TextMutedColor;
        rowDetail.raycastTarget = false;
        NeverWrap(rowDetail, 18f);
        SetLayoutHeight(rowDetail.gameObject, 30f);
        parts.rowTemplate.gameObject.SetActive(false); // template stays inactive; screen clones it

        parts.clearButton = CreateButton("ClearButton", assignmentPanel.transform,
            "Clear Assignment", 36f, NeutralColor);
        SetLayoutHeight(parts.clearButton.gameObject, 64f);
        // "Done", not "Cancel": every tap in the popup saves at once, so this only closes it, and
        // "Cancel" read as "throw my changes away". (ControllerConfigScreen.Awake still relabels a scene
        // built before this.)
        parts.cancelButton = CreateButton("CancelButton", assignmentPanel.transform, "Done", 36f, AccentColor);
        SetLayoutHeight(parts.cancelButton.gameObject, 64f);

        overlay.SetActive(false);
        panel.SetActive(false); // ControllerConfigScreen.Open shows it
        return parts;
    }

    // Where a diagram button's caption goes, relative to the button.
    private enum CaptionSide { Above, Below, Left, Right }

    // A caption's box: three lines at CaptionSize (ControllerConfigScreen.MaxCaptionLines; past that they
    // fold into "+N"), wide enough for a two-word mechanism name and its mode tag.
    private const float CaptionSize = 22f;
    private const float CaptionMinSize = 16f;
    private const float CaptionBoxHeight = 86f;
    private const float ShoulderCaptionWidth = 230f;
    private const float DiamondCaptionWidth = 220f;
    private const float CaptionGap = 10f;
    private const float ArrowGlyphSize = 36f;

    // Between the assignment popup and the title above it, and the bottom row below it.
    private const float PopupGap = 16f;

    // Diagram button + the caption naming what it drives (a sibling, so button tints don't dim it), in a
    // box on the given side. A null label draws the d-pad's arrow glyph instead, rolled by arrowRoll
    // degrees (the glyph points down).
    private static Button CreateConfigButton(Transform parent, string name, string label, Vector2 position,
        Vector2 size, bool round, CaptionSide side, out TextMeshProUGUI caption, float arrowRoll = 0f)
    {
        GameObject go = CreateUIObject(name, parent);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = size;

        Image image = go.AddComponent<Image>();
        if (round)
        {
            image.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        }
        else
        {
            image.sprite = HomeThemeSprites.Button;
            image.type = Image.Type.Sliced;
        }
        image.color = NeutralColor;
        Button button = go.AddComponent<Button>();
        button.targetGraphic = image;

        if (label != null)
        {
            TextMeshProUGUI text = CreateText("Label", go.transform, label, round ? 22f : 32f);
            text.fontStyle = FontStyles.Bold;
            text.raycastTarget = false;
            RectTransform textRect = text.rectTransform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;
        }
        else
        {
            // The white arrow the field's d-pad draws (BuildDriveControls.EnsureArrowGlyph), so the two
            // screens show the same control the same way.
            GameObject glyph = CreateUIObject("Arrow", go.transform);
            RectTransform glyphRect = (RectTransform)glyph.transform;
            glyphRect.anchorMin = glyphRect.anchorMax = new Vector2(0.5f, 0.5f);
            glyphRect.pivot = new Vector2(0.5f, 0.5f);
            glyphRect.anchoredPosition = Vector2.zero;
            glyphRect.sizeDelta = new Vector2(ArrowGlyphSize, ArrowGlyphSize);
            glyphRect.localRotation = Quaternion.Euler(0f, 0f, arrowRoll);
            Image arrow = glyph.AddComponent<Image>();
            arrow.sprite = HomeThemeSprites.Arrow;
            arrow.color = TextColor;
            arrow.raycastTarget = false;
        }

        // One function per line, hugging the button on its side. Lines never wrap: one too long for the
        // box shrinks the caption (down to CaptionMinSize), and past that ends in an ellipsis.
        caption = CreateText(name + "_Assign", parent, string.Empty, CaptionSize);
        caption.color = ConfigCaptionColor;
        caption.raycastTarget = false;
        NeverWrap(caption, CaptionMinSize);
        RectTransform captionRect = caption.rectTransform;
        captionRect.anchorMin = captionRect.anchorMax = new Vector2(0.5f, 0.5f);
        Vector2 half = size * 0.5f;
        switch (side)
        {
            case CaptionSide.Above:
                captionRect.pivot = new Vector2(0.5f, 0f);
                captionRect.anchoredPosition = position + new Vector2(0f, half.y + CaptionGap);
                caption.alignment = TextAlignmentOptions.Bottom;
                break;
            case CaptionSide.Below:
                captionRect.pivot = new Vector2(0.5f, 1f);
                captionRect.anchoredPosition = position - new Vector2(0f, half.y + CaptionGap);
                caption.alignment = TextAlignmentOptions.Top;
                break;
            case CaptionSide.Left:
                captionRect.pivot = new Vector2(1f, 0.5f);
                captionRect.anchoredPosition = position - new Vector2(half.x + CaptionGap, 0f);
                caption.alignment = TextAlignmentOptions.Right;
                break;
            default:
                captionRect.pivot = new Vector2(0f, 0.5f);
                captionRect.anchoredPosition = position + new Vector2(half.x + CaptionGap, 0f);
                caption.alignment = TextAlignmentOptions.Left;
                break;
        }
        captionRect.sizeDelta = new Vector2(round ? DiamondCaptionWidth : ShoulderCaptionWidth, CaptionBoxHeight);
        return button;
    }

    // Lines never wrap: text too big for its box shrinks down to minSize, and past that ends in an
    // ellipsis, rather than wrapping onto a line the box has no room for.
    private static void NeverWrap(TextMeshProUGUI text, float minSize)
    {
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.enableAutoSizing = true;
        text.fontSizeMin = minSize;
        text.fontSizeMax = text.fontSize;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }

    private static void AddDecorativeStick(Transform parent, string name, Vector2 position)
    {
        GameObject stick = CreateUIObject(name, parent);
        RectTransform rect = (RectTransform)stick.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(140f, 140f);
        Image image = stick.AddComponent<Image>();
        image.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");
        image.color = NeutralColor;
        image.raycastTarget = false;

        TextMeshProUGUI caption = CreateText(name + "_Caption", parent, "Drive (fixed)", 22f);
        caption.raycastTarget = false;
        RectTransform captionRect = caption.rectTransform;
        captionRect.anchorMin = captionRect.anchorMax = new Vector2(0.5f, 0.5f);
        captionRect.pivot = new Vector2(0.5f, 0.5f);
        captionRect.anchoredPosition = new Vector2(position.x, position.y - 92f);
        captionRect.sizeDelta = new Vector2(240f, 28f);
    }

    // --- Submit a Robot panel ---

    private class SubmitRobotParts
    {
        public GameObject panel;
        public TMP_InputField team;
        public TMP_InputField robot;
        public TMP_InputField contact;
        public TMP_InputField notes;
        public Button sharing;
        public Button chooseFile;
        public TextMeshProUGUI fileLabel;
        public Button send;
        public Slider progress;
        public TextMeshProUGUI status;
        public Button backButton;
    }

    // Where a player sends their own robot in. The screen is deliberately plain-spoken: the file goes
    // to the developer and comes back set up in an update, because every step of robot setup
    // (collider generation, the drivetrain rig, mechanism joints, prefab saving) is Editor-only and
    // cannot run in the shipped app.
    private static SubmitRobotParts BuildSubmitRobotPanel(Transform canvas)
    {
        var parts = new SubmitRobotParts();

        GameObject panel = CreatePanel("SubmitRobotPanel", canvas, new Vector2(760f, 980f));
        StretchPanelHeight(panel, 760f); // see ControllerConfigPanel
        parts.panel = panel;
        // Scrollbar here too: this panel's eleven rows fit at 1080 but not on a shorter canvas, and
        // the same "nothing tells you there's more below" complaint applies.
        GameObject content = CreateScrollingContent(panel, "Submit", 12f, 12f, true, out _, out _);

        TextMeshProUGUI header = CreateText("SubmitHeader", content.transform, "Submit a Robot", 48f);
        header.fontStyle = FontStyles.Bold;
        SetLayoutHeight(header.gameObject, 66f);

        // Two facts, and only two: it takes days, and nobody has to keep checking. This used to
        // spell out that the finished robot ships inside the next version of the app — true when it
        // was written, and no longer: a published robot now arrives over the air (RobotCatalogSync
        // at launch, and the inbox notice for one submitted from this device), so the update caveat
        // would now be the misleading half.
        TextMeshProUGUI hint = CreateText("SubmitHint", content.transform,
            "Send your robot to get set up. Will take a few days to process, you will be " +
            "notified when it gets complete.", 26f);
        SetLayoutHeight(hint.gameObject, 96f);

        parts.team = CreateInputField("TeamInput", content.transform, "Team (e.g. 654V)", 32f);
        SetLayoutHeight(parts.team.gameObject, 68f);
        // Optional because Select() fills it in from the file name — the field exists for the player
        // who wants a nicer name than "654V_v3_final.fbx", not as a thing to demand.
        parts.robot = CreateInputField("RobotNameInput", content.transform,
            "Robot name (optional)", 32f);
        SetLayoutHeight(parts.robot.gameObject, 68f);
        // Email only. Discord was offered and shouldn't have been: replying there means a shared
        // server or a DM request, neither of which exists as part of this flow.
        parts.contact = CreateInputField("ContactInput", content.transform, "Your email", 32f);
        SetLayoutHeight(parts.contact.gameObject, 68f);
        parts.notes = CreateInputField("NotesInput", content.transform,
            "Any specific instructions? (optional)", 32f);
        SetLayoutHeight(parts.notes.gameObject, 68f);

        // Who may use the robot afterwards — the uploader's call, since it decides whether the finished
        // catalog entry ships Public or Private. Cycles through RobotUploadService.SharingOptions.
        parts.sharing = CreateButton("SharingButton", content.transform,
            "Who can use it:  " + RobotUploadService.SharingOptions[0], 28f, NeutralColor);
        SetLayoutHeight(parts.sharing.gameObject, 72f);

        // Which format to send, said immediately above the button that picks one — the only moment
        // the advice can still change what someone exports.
        TextMeshProUGUI formatHint = CreateText("SubmitFormatHint", content.transform,
            RobotFilePicker.FormatAdvice, 24f);
        formatHint.fontStyle = FontStyles.Italic;
        // A fixed height does not grow with the text, so check the character count against this
        // before editing FormatAdvice. Measured at 24pt across this panel: ~35 characters to the
        // line, so up to 70 fits two lines at 60, up to 112 fits three at 90, and 120 needs four.
        // The current advice is 106 — deliberately kept under 112 so adding the Files path cost no
        // height at all.
        SetLayoutHeight(formatHint.gameObject, 90f);

        parts.chooseFile = CreateButton("ChooseFileButton", content.transform, "Choose File", 36f, NeutralColor);
        SetLayoutHeight(parts.chooseFile.gameObject, 72f);

        parts.fileLabel = CreateText("SubmitFileLabel", content.transform, "No file chosen", 28f);
        SetLayoutHeight(parts.fileLabel.gameObject, 44f);

        parts.progress = CreateSlider("SubmitProgress", content.transform, 0f, 1f, 0f);
        SetLayoutHeight(parts.progress.gameObject, 30f);
        parts.progress.interactable = false; // a read-out, not a control
        parts.progress.gameObject.SetActive(false);

        parts.send = CreateButton("SendRobotButton", content.transform, "Send", 40f, AccentColor);
        SetLayoutHeight(parts.send.gameObject, 84f);
        parts.send.interactable = false; // nothing to send until a file is chosen

        // No SetLayoutHeight, deliberately. This label is EMPTY until a send is attempted, and a
        // fixed 90 reserved a blank the height of a button between Send and Back for the whole life
        // of the screen — which is why Back read as being stranded far below the thing it follows.
        // With no LayoutElement the vertical layout group asks TMP for its preferred height, which
        // is nothing while there is no text and grows to fit the message when there is one.
        parts.status = CreateText("SubmitStatus", content.transform, string.Empty, 28f);

        parts.backButton = CreateButton("SubmitBackButton", content.transform, "Back", 36f, AccentColor);
        SetLayoutHeight(parts.backButton.gameObject, 76f);

        panel.SetActive(false); // opened from Settings > Submit a Robot
        return parts;
    }

    // The submissions destination asset. Created empty on purpose — it needs a Firebase bucket and
    // web API key that only the project owner can supply, and the submit screen says so until it has
    // them rather than failing halfway through an upload.
    private static RobotUploadConfig EnsureUploadConfig(out bool created)
    {
        RobotUploadConfig config = RoboSimPaths.LoadUploadConfig();
        created = false;
        if (config != null) return config;

        if (!AssetDatabase.IsValidFolder("Assets/Settings")) AssetDatabase.CreateFolder("Assets", "Settings");
        config = ScriptableObject.CreateInstance<RobotUploadConfig>();
        AssetDatabase.CreateAsset(config, RoboSimPaths.RobotUploadConfig);
        AssetDatabase.SaveAssets();
        created = true;
        return config;
    }

    // --- Control layout panel ---

    private class ControlsLayoutParts
    {
        public GameObject panel;
        public DraggableControlProxy[] proxies;
        public Button resetButton;
        public Button backButton;
    }

    // Near-fullscreen panel for repositioning the on-screen controls: a scaled 1920x1080 preview
    // of the field with one draggable proxy tile per control group (joysticks, shoulder pairs,
    // arrow diamond, XYAB diamond). The preview's LOCAL space is the 1920x1080 reference (a
    // localScale shrinks it to fit), so a proxy's anchoredPosition is in reference pixels and the
    // drag delta transfers 1:1 to the real control. DraggableControlProxy saves the deltas;
    // ControlsAppearance applies them in the field scene.
    private static ControlsLayoutParts BuildControlsLayoutPanel(Transform canvas)
    {
        var parts = new ControlsLayoutParts();

        // The size passed here is replaced by FillParent; see ControllerConfigPanel.
        GameObject panel = CreatePanel("ControlsLayoutPanel", canvas, new Vector2(1700f, 980f));
        FillParent(panel, StageMargin);
        parts.panel = panel;

        TextMeshProUGUI header = CreateText("LayoutHeader", panel.transform, "Edit Control Layout", 48f);
        header.fontStyle = FontStyles.Bold;
        RectTransform headerRect = header.rectTransform;
        headerRect.anchorMin = headerRect.anchorMax = new Vector2(0.5f, 1f);
        headerRect.pivot = new Vector2(0.5f, 1f);
        headerRect.anchoredPosition = new Vector2(0f, -20f);
        headerRect.sizeDelta = new Vector2(1200f, 60f);

        TextMeshProUGUI hint = CreateText("LayoutHint", panel.transform,
            "Drag each control to reposition it. Arrows and X/Y/A/B each move as one group.", 26f);
        RectTransform hintRect = hint.rectTransform;
        hintRect.anchorMin = hintRect.anchorMax = new Vector2(0.5f, 1f);
        hintRect.pivot = new Vector2(0.5f, 1f);
        hintRect.anchoredPosition = new Vector2(0f, -82f);
        hintRect.sizeDelta = new Vector2(1500f, 40f);

        // The room the preview may use: under the hint, clear of the buttons. See ConfigDiagramArea
        // — the authored 0.7 scale this replaces was measured against a 1080-tall canvas, and on a
        // ~899-tall one it put the preview 30 units ON TOP of the Back button.
        GameObject previewArea = CreateUIObject("LayoutPreviewArea", panel.transform);
        RectTransform previewAreaRect = (RectTransform)previewArea.transform;
        previewAreaRect.anchorMin = Vector2.zero;
        previewAreaRect.anchorMax = Vector2.one;
        // The panel now fits the canvas, so this inset is just the gap between the dark content
        // area and the panel's own edge — the same StageGutter used between stage and menu.
        previewAreaRect.offsetMin = new Vector2(StageGutter, BottomRowInset + BottomRowHeight + 24f);
        previewAreaRect.offsetMax = new Vector2(-StageGutter, -138f); // clear of the header and hint

        // The preview: local space = 1920x1080 reference, scaled to fit the area above.
        GameObject preview = CreateUIObject("LayoutPreview", previewArea.transform);
        RectTransform previewRect = (RectTransform)preview.transform;
        previewRect.anchorMin = previewRect.anchorMax = new Vector2(0.5f, 0.5f);
        previewRect.pivot = new Vector2(0.5f, 0.5f);
        previewRect.anchoredPosition = Vector2.zero;
        previewRect.sizeDelta = new Vector2(1920f, 1080f);
        // Scale, never size: a proxy's anchoredPosition IS the control's position in 1920x1080
        // reference pixels, and DraggableControlProxy clamps against dragArea.rect — the UNSCALED
        // rect — so the reference space has to stay exactly 1920x1080 whatever it is drawn at.
        ScaleToFitParent previewFit = previewArea.AddComponent<ScaleToFitParent>();
        previewFit.target = previewRect;
        Image previewImage = preview.AddComponent<Image>();
        previewImage.sprite = HomeThemeSprites.Panel;
        previewImage.type = Image.Type.Sliced;
        previewImage.color = ListColor;
        previewImage.raycastTarget = false; // drags belong to the proxies, not the backdrop

        parts.proxies = new DraggableControlProxy[ControlsLayout.Controls.Length];
        for (int i = 0; i < ControlsLayout.Controls.Length; i++)
            parts.proxies[i] = BuildLayoutProxy(previewRect, ControlsLayout.Controls[i]);

        parts.resetButton = CreateButton("LayoutResetButton", panel.transform, "Reset", 34f, NeutralColor);
        RectTransform resetRect = (RectTransform)parts.resetButton.transform;
        resetRect.anchorMin = resetRect.anchorMax = new Vector2(0.5f, 0f);
        resetRect.pivot = new Vector2(1f, 0f);
        resetRect.anchoredPosition = new Vector2(-12f, BottomRowInset);
        resetRect.sizeDelta = new Vector2(240f, BottomRowHeight);

        parts.backButton = CreateButton("LayoutBackButton", panel.transform, "Back", 34f, AccentColor);
        RectTransform backRect = (RectTransform)parts.backButton.transform;
        backRect.anchorMin = backRect.anchorMax = new Vector2(0.5f, 0f);
        backRect.pivot = new Vector2(0f, 0f);
        backRect.anchoredPosition = new Vector2(12f, BottomRowInset);
        backRect.sizeDelta = new Vector2(240f, BottomRowHeight);

        panel.SetActive(false); // ControlsLayoutScreen.Open shows it
        return parts;
    }

    // One draggable proxy tile (label + image) inside the preview, standing in for a field control.
    private static DraggableControlProxy BuildLayoutProxy(RectTransform previewRect, ControlsLayout.ControlInfo info)
    {
        GameObject go = CreateUIObject(info.name + "Proxy", previewRect);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = info.previewCenter;
        rect.sizeDelta = info.previewSize;

        Image image = go.AddComponent<Image>();
        image.sprite = HomeThemeSprites.Button;
        image.type = Image.Type.Sliced;
        image.color = AccentColor;
        // raycastTarget stays true: the image is the drag handle.

        TextMeshProUGUI label = CreateText("Label", go.transform, info.label, 30f);
        label.fontStyle = FontStyles.Bold;
        label.raycastTarget = false;
        RectTransform labelRect = label.rectTransform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;

        DraggableControlProxy proxy = go.AddComponent<DraggableControlProxy>();
        proxy.controlName = info.name;
        proxy.dragArea = previewRect;
        proxy.basePosition = info.previewCenter;
        return proxy;
    }

    // --- Loading overlay ---

    // Full-screen overlay shown while the field scene loads: a dim, click-blocking backdrop with a
    // spinning arc and a "Loading…" label. The backdrop's raycastTarget swallows taps so Drive
    // can't be spammed. Starts inactive; HomeScreenController activates it on Drive.
    private static GameObject BuildLoadingOverlay(Transform canvas)
    {
        GameObject overlay = CreateUIObject("LoadingOverlay", canvas);
        RectTransform rect = (RectTransform)overlay.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        // Near-opaque dim backdrop; raycastTarget stays true so it blocks input to everything below.
        Image scrim = overlay.AddComponent<Image>();
        scrim.color = new Color(BackgroundTopColor.r, BackgroundTopColor.g, BackgroundTopColor.b, 0.92f);

        // Spinner: a quarter-arc cut from the generated ring, rotated by LoadingSpinner.
        GameObject spinner = CreateUIObject("Spinner", overlay.transform);
        RectTransform spinnerRect = (RectTransform)spinner.transform;
        spinnerRect.anchorMin = spinnerRect.anchorMax = new Vector2(0.5f, 0.5f);
        spinnerRect.pivot = new Vector2(0.5f, 0.5f);
        spinnerRect.anchoredPosition = new Vector2(0f, 50f);
        spinnerRect.sizeDelta = new Vector2(120f, 120f);
        Image spinnerImage = spinner.AddComponent<Image>();
        spinnerImage.sprite = HomeThemeSprites.Spinner;
        spinnerImage.color = Color.white; // white so the gradient below isn't tinted on the way out
        spinnerImage.type = Image.Type.Filled;
        spinnerImage.fillMethod = Image.FillMethod.Radial360;
        spinnerImage.fillAmount = 0.25f; // a spinning quarter-arc reads as "busy"
        spinnerImage.raycastTarget = false;

        // The app's gradient, across the arc. UiGradient works in the graphic's own local space, so
        // the colours turn WITH the spinner instead of staying pinned to the screen — the bright end
        // chases the dark one around the circle, which is the whole point of putting it here.
        UiGradient spinnerGradient = spinner.AddComponent<UiGradient>();
        spinnerGradient.topColor = PrimaryTopColor;
        spinnerGradient.bottomColor = PrimaryBottomColor;
        spinner.AddComponent<LoadingSpinner>();

        TextMeshProUGUI label = CreateText("LoadingLabel", overlay.transform, "Loading…", 44f);
        label.fontStyle = FontStyles.Bold;
        label.raycastTarget = false;
        RectTransform labelRect = label.rectTransform;
        labelRect.anchorMin = labelRect.anchorMax = new Vector2(0.5f, 0.5f);
        labelRect.pivot = new Vector2(0.5f, 0.5f);
        labelRect.anchoredPosition = new Vector2(0f, -70f);
        labelRect.sizeDelta = new Vector2(600f, 80f);

        overlay.SetActive(false); // HomeScreenController shows it on Drive
        return overlay;
    }

    // Point the UI module at the package's DefaultInputActions asset (what the field scene's
    // EventSystem uses) and at its imported action sub-assets, so the scene serializes
    // asset-backed references. Written via SerializedObject — the C# property setters hook
    // action callbacks as a side effect, which we don't want in edit mode. If the asset can't
    // be found we leave everything null; the module assigns runtime defaults in OnEnable.
    private static void AssignDefaultUiActions(InputSystemUIInputModule uiModule)
    {
        string path = AssetDatabase.GUIDToAssetPath(DefaultInputActionsGuid);
        InputActionAsset actions = string.IsNullOrEmpty(path)
            ? null
            : AssetDatabase.LoadAssetAtPath<InputActionAsset>(path);
        if (actions == null)
        {
            Debug.LogWarning("Build Home Scene: DefaultInputActions asset not found; the UI input " +
                             "module will self-initialize at runtime.");
            return;
        }

        SerializedObject so = new SerializedObject(uiModule);
        so.FindProperty("m_ActionsAsset").objectReferenceValue = actions;
        foreach (UnityEngine.Object sub in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
        {
            InputActionReference reference = sub as InputActionReference;
            if (reference == null || reference.action == null) continue;
            string field = null;
            switch (reference.action.name)
            {
                case "Point": field = "m_PointAction"; break;
                case "Click": field = "m_LeftClickAction"; break;
                case "RightClick": field = "m_RightClickAction"; break;
                case "MiddleClick": field = "m_MiddleClickAction"; break;
                case "ScrollWheel": field = "m_ScrollWheelAction"; break;
                case "Navigate": field = "m_MoveAction"; break;
                case "Submit": field = "m_SubmitAction"; break;
                case "Cancel": field = "m_CancelAction"; break;
                case "TrackedDevicePosition": field = "m_TrackedDevicePositionAction"; break;
                case "TrackedDeviceOrientation": field = "m_TrackedDeviceOrientationAction"; break;
            }
            if (field != null) so.FindProperty(field).objectReferenceValue = reference;
        }
        so.ApplyModifiedPropertiesWithoutUndo();
    }
}
