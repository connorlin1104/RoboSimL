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

// The UI factory every home-screen panel (and BuildDriveControls) builds from.
public partial class BuildHomeScene
{
    // --- UI building helpers ---

    internal static GameObject CreateUIObject(string name, Transform parent)
    {
        GameObject go = new GameObject(name, typeof(RectTransform));
        go.layer = LayerMask.NameToLayer("UI");
        if (parent != null) go.transform.SetParent(parent, false);
        return go;
    }

    // Centered panel: a rounded, opaque surface with a soft shadow around it.
    //
    // The shadow is baked into the sprite rather than being a second object. A child would draw ON
    // TOP of this object's own Image (uGUI draws a parent's graphic before its children), and a
    // sibling behind it would have to be kept in step with the panel's rect by hand — which the two
    // panels that stretch to the canvas height would immediately break. Baked in, it follows the
    // panel for free and costs no extra draw call. See HomeThemeSprites for how the tint survives.
    private static GameObject CreatePanel(string name, Transform parent, Vector2 size)
    {
        GameObject go = CreateUIObject(name, parent);
        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = size;
        Image image = go.AddComponent<Image>();
        image.sprite = HomeThemeSprites.Panel;
        image.type = Image.Type.Sliced;
        // White, with the gradient supplying the colour — UiGradient multiplies into this, so
        // tinting here as well would square the navy. Same arrangement as a primary button.
        image.color = Color.white;
        UiGradient gradient = go.AddComponent<UiGradient>();
        gradient.topColor = PanelTopColor;
        gradient.bottomColor = PanelColor;

        // Every panel arrives instead of blinking on. The controller shows and hides these with a
        // raw SetActive, which fires OnEnable — so the transition needs no cooperation from
        // HomeScreenController at all, and nothing in it has to be kept in step with this.
        go.AddComponent<CanvasGroup>();
        go.AddComponent<PanelTransition>();
        return go;
    }

    // Children get their width from the layout; heights come from each child's LayoutElement.
    private static VerticalLayoutGroup AddVerticalLayout(GameObject go, int padding, float spacing)
    {
        VerticalLayoutGroup layout = go.AddComponent<VerticalLayoutGroup>();
        layout.padding = new RectOffset(padding, padding, padding, padding);
        layout.spacing = spacing;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        return layout;
    }

    // CreatePanel assumes a 1080-tall canvas. It isn't: the CanvasScaler matches width and height
    // equally, so a 20:9 phone (2400x1080) gives a canvas only ~966 reference units tall and the
    // 980-tall settings and controller panels ran off the bottom edge. Stretching vertically instead
    // makes the height follow the canvas — sizeDelta.y is a DELTA against a stretched anchor span,
    // so -80 means "canvas height minus a 40 margin at each end".
    // A panel that IS its container, stretched to all four of its edges and inset by a margin.
    //
    // margin 0 is for a panel whose margin is already owned by what it sits in — MenuColumn carries
    // it for the whole column, and a panel taking its own as well would inset twice.
    //
    // Use this rather than StretchPanelHeight for anything meant to be near-fullscreen. A width in
    // units cannot be right on two devices: the sub-screens were authored at 1700, which is 80% of
    // a 6.5" phone's 2118-unit canvas but 37 units WIDER than a 13" iPad's 1663, so on the iPad
    // their rounded left and right edges fell off the screen entirely.
    private static void FillParent(GameObject panel, float margin = 0f)
    {
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(-margin * 2f, -margin * 2f);
    }

    private static void StretchPanelHeight(GameObject panel, float width, float verticalMargin = 40f)
    {
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = new Vector2(0.5f, 0f);
        rect.anchorMax = new Vector2(0.5f, 1f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(width, -verticalMargin * 2f);
    }

    // Width reserved down the right edge of a panel for a permanent scrollbar, plus the gap between
    // it and the content.
    private const float ScrollbarWidth = 26f;
    private const float ScrollbarGap = 8f;

    // A panel whose rows scroll. Both the settings and submit panels have more rows than fit at a
    // fixed height, and without this the layout overflows CENTERED — the lower rows (the toggles, the
    // buttons) simply end up off-screen with no scrollbar to reveal them. The viewport clips; the
    // content grows to fit. Returns the object rows should be added to.
    // topInset/bottomInset reserve room for anything pinned outside the scroll (a tab row, a Back
    // button that must never scroll away); addScrollbar adds a visible one.
    private static GameObject CreateScrollingContent(GameObject panel, string namePrefix,
        float topInset, float bottomInset, bool addScrollbar,
        out ScrollRect scroll, out Scrollbar scrollbar)
    {
        GameObject viewport = CreateUIObject(namePrefix + "Viewport", panel.transform);
        RectTransform viewportRect = (RectTransform)viewport.transform;
        viewportRect.anchorMin = Vector2.zero;
        viewportRect.anchorMax = Vector2.one;
        viewportRect.offsetMin = new Vector2(12f, bottomInset);
        viewportRect.offsetMax = new Vector2(
            addScrollbar ? -(12f + ScrollbarWidth + ScrollbarGap) : -12f, -topInset);
        // Scroll-catcher. UGUI routes a wheel event by raycasting the pointer and bubbling UP from
        // whatever graphic it hit, so with no raycast target here the only scrollable spots are the
        // rows that happen to have their own graphic — the layout padding, the gaps between rows and
        // any space past the end of the list are all dead, which reads as "I have to put my cursor on
        // a button to scroll". The panel's own image can't stand in: it's this object's PARENT, and
        // bubbling never travels back down. Transparent, so the panel fill still shows through.
        Image viewportCatcher = viewport.AddComponent<Image>();
        viewportCatcher.color = Color.clear;
        viewportCatcher.raycastTarget = true;
        viewport.AddComponent<RectMask2D>();
        scroll = viewport.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;

        scrollbar = addScrollbar
            ? CreateVerticalScrollbar(panel, namePrefix + "Scrollbar", topInset, bottomInset)
            : null;
        if (scrollbar != null)
        {
            scroll.verticalScrollbar = scrollbar;
            // Permanent, NOT AutoHideAndExpandViewport. ScrollRect only rewrites its view rect's
            // anchors in the expanding mode — and here the view rect IS the ScrollRect's own
            // RectTransform (scroll.viewport is set to itself below), so that mode would have the
            // layout system drive the rect the layout controller lives on. A permanently visible
            // bar is also the point: the complaint was that nothing showed there was more below.
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
        }

        GameObject content = CreateScrollPage(viewport.transform, namePrefix + "Content");
        scroll.viewport = viewportRect;
        scroll.content = (RectTransform)content.transform;
        return content;
    }

    // A column of rows sized to its contents, laid out for a ScrollRect to scroll.
    //
    // The settings panel builds SEVERAL of these as siblings — one per tab — and the controller
    // activates one and repoints scroll.content at it. Siblings rather than nested children on
    // purpose: a ContentSizeFitter inside a parent VerticalLayoutGroup that also controls child
    // height is a genuine conflict (both write the same height), and the usual symptom is rows
    // that jitter or collapse to zero on the frame a tab is switched.
    private static GameObject CreateScrollPage(Transform viewport, string name)
    {
        GameObject page = CreateUIObject(name, viewport);
        RectTransform rect = (RectTransform)page.transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = Vector2.zero; // width stretches to the viewport; height fits content
        AddVerticalLayout(page, 24, 20f);
        ContentSizeFitter fitter = page.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // Cross-fade between tabs. Fade ONLY: this object is the ScrollRect's content, so its
        // anchoredPosition is the scroll position and animating it would drag the page back up
        // under the player's finger. fromScale 1 + fromOffset zero is what turns that off.
        page.AddComponent<CanvasGroup>();
        PanelTransition transition = page.AddComponent<PanelTransition>();
        transition.fromScale = 1f;
        transition.fromOffset = Vector2.zero;
        return page;
    }

    // One tab's page, built alongside the scroll view's first page.
    private static GameObject CreateTabPage(GameObject firstPage, string name)
        => CreateScrollPage(firstPage.transform.parent, name);

    // The project's first scrollbar. Lives as a SIBLING of the viewport, never a child: the
    // viewport carries the RectMask2D that clips the rows, and a child would be clipped by it.
    private static Scrollbar CreateVerticalScrollbar(GameObject panel, string name,
        float topInset, float bottomInset)
    {
        var resources = new DefaultControls.Resources
        {
            standard = HomeThemeSprites.Button,
            background = HomeThemeSprites.Panel,
        };
        GameObject go = DefaultControls.CreateScrollbar(resources);
        go.name = name;
        go.transform.SetParent(panel.transform, false);
        foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");

        Scrollbar bar = go.GetComponent<Scrollbar>();
        bar.direction = Scrollbar.Direction.BottomToTop;

        RectTransform rect = (RectTransform)go.transform;
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 0.5f);
        rect.sizeDelta = new Vector2(ScrollbarWidth, -(topInset + bottomInset));
        rect.anchoredPosition = new Vector2(-12f, (bottomInset - topInset) * 0.5f);

        // DefaultControls builds a HORIZONTAL 160x20 bar, so its Sliding Area is inset 10 per side
        // on the axis we're about to make the long one. Left alone on a 26-wide vertical bar that
        // leaves a 6-unit track and a handle too thin to see, let alone grab.
        RectTransform slidingArea = (RectTransform)go.transform.Find("Sliding Area");
        if (slidingArea != null) slidingArea.sizeDelta = new Vector2(0f, -6f);

        Image track = go.GetComponent<Image>();
        if (track != null) track.color = ListColor;
        TintChildImage(go, "Sliding Area/Handle", BorderColor);
        return bar;
    }

    // A row of tab buttons pinned across the top of a panel. Returns them in the order given.
    private static Button[] CreateTabRow(GameObject panel, string name, float height,
        out TabIndicator indicator, params string[] labels)
    {
        GameObject row = CreateUIObject(name, panel.transform);
        RectTransform rect = (RectTransform)row.transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.offsetMin = new Vector2(12f, 0f);
        rect.offsetMax = new Vector2(-12f, -12f);
        rect.sizeDelta = new Vector2(rect.sizeDelta.x, height);

        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(0, 0, 0, 0);
        layout.spacing = 8f;
        layout.childAlignment = TextAnchor.MiddleCenter;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = true;

        var buttons = new Button[labels.Length];
        var tabRects = new RectTransform[labels.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            buttons[i] = CreateButton("SettingsTab_" + labels[i].Replace(" ", string.Empty),
                row.transform, labels[i], 32f, NeutralColor);
            tabRects[i] = (RectTransform)buttons[i].transform;
        }

        // The sliding underline. Built AFTER the tabs so it draws over them, and given an ignored
        // LayoutElement so the HorizontalLayoutGroup above treats it as not being there — without
        // that the group would count it as a fourth tab and squeeze the real three.
        GameObject bar = CreateUIObject(name + "Indicator", row.transform);
        RectTransform barRect = (RectTransform)bar.transform;
        barRect.anchorMin = barRect.anchorMax = new Vector2(0.5f, 0f);
        barRect.pivot = new Vector2(0.5f, 0f);
        barRect.anchoredPosition = new Vector2(0f, 4f);
        barRect.sizeDelta = new Vector2(120f, 4f);
        LayoutElement barLayout = bar.AddComponent<LayoutElement>();
        barLayout.ignoreLayout = true;
        Image barImage = bar.AddComponent<Image>();
        barImage.sprite = HomeThemeSprites.Button;
        barImage.type = Image.Type.Sliced;
        barImage.color = SelectedColor;
        barImage.raycastTarget = false; // the tab under it takes the tap

        indicator = bar.AddComponent<TabIndicator>();
        SerializedObject indicatorSo = new SerializedObject(indicator);
        SerializedProperty tabsProp = indicatorSo.FindProperty("tabs");
        tabsProp.arraySize = tabRects.Length;
        for (int i = 0; i < tabRects.Length; i++)
            tabsProp.GetArrayElementAtIndex(i).objectReferenceValue = tabRects[i];
        indicatorSo.ApplyModifiedPropertiesWithoutUndo();
        return buttons;
    }

    // Label on the left, control on the right, in one row. Two stacked full-width rows per slider
    // was costing 112 units of vertical space each for no gain — and vertical space is exactly what
    // the settings screen was short of. The child objects keep their original names because
    // HomeScreenController finds them by serialized reference.
    private static GameObject CreateSliderRow(Transform parent, string rowName,
        string labelName, string labelText, string sliderName, float min, float max, float value,
        out TextMeshProUGUI label, out Slider slider)
    {
        GameObject row = CreateUIObject(rowName, parent);
        HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(0, 0, 0, 0);
        layout.spacing = 16f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = true;

        label = CreateText(labelName, row.transform, labelText, 32f);
        label.fontStyle = FontStyles.Bold;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        LayoutElement labelElement = label.gameObject.AddComponent<LayoutElement>();
        labelElement.preferredWidth = 340f;
        labelElement.flexibleWidth = 0f;

        slider = CreateSlider(sliderName, row.transform, min, max, value);
        LayoutElement sliderElement = slider.gameObject.AddComponent<LayoutElement>();
        sliderElement.flexibleWidth = 1f;

        SetLayoutHeight(row, 60f);
        return row;
    }

    // One half of the split model picker: a titled, dark-filled column the controller clones model
    // buttons into. Returns the LIST, not the column — the title is a sibling above it, so a title
    // can never be mistaken for a row or destroyed by a list rebuild.
    //
    // The list SCROLLS inside the column rather than growing without bound. With the picker at its
    // natural height, a player who has unlocked fifteen robots pushes Match, Field and every other
    // Robot-page row down by a screen and a half — the picker stops being one section of a page and
    // becomes the page. `viewportSize` is the window the controller sizes: a fixed three rows for
    // both halves, scrolling past that (see HomeScreenController.ResizeModelColumns).
    private static Transform CreateModelColumn(Transform parent, string columnName, string listName,
        string title, out LayoutElement viewportSize)
    {
        GameObject column = CreateUIObject(columnName, parent);
        Image fill = column.AddComponent<Image>();
        fill.sprite = HomeThemeSprites.Panel;
        fill.type = Image.Type.Sliced;
        fill.color = ListColor;
        VerticalLayoutGroup columnLayout = AddVerticalLayout(column, 12, 10f);
        columnLayout.childAlignment = TextAnchor.UpperCenter;

        TextMeshProUGUI header = CreateText(columnName + "Title", column.transform,
            title.ToUpperInvariant(), 24f);
        header.fontStyle = FontStyles.Bold;
        header.color = TextMutedColor;
        SetLayoutHeight(header.gameObject, 32f);

        GameObject viewport = CreateUIObject(columnName + "Viewport", column.transform);
        // Same scroll-catcher as CreateScrollingContent, for the same reason: a wheel or a drag is
        // routed by raycasting the pointer and bubbling UP, so without a transparent target here the
        // gaps between rows and the space past the last row are dead. The column's own fill can't
        // stand in — it is this object's PARENT, and bubbling never travels back down.
        Image catcher = viewport.AddComponent<Image>();
        catcher.color = Color.clear;
        catcher.raycastTarget = true;
        viewport.AddComponent<RectMask2D>();
        viewportSize = viewport.AddComponent<LayoutElement>();
        viewportSize.flexibleHeight = 0f;
        // Authored with a real height, not left at the -1 that means "ignored". The controller
        // overwrites this on every list build — but a LayoutElement reporting -1 makes the column
        // collapse to nothing, so if that call is ever missed the picker doesn't shrink, it VANISHES.
        viewportSize.preferredHeight = 200f;

        GameObject list = CreateUIObject(listName, column.transform);
        list.transform.SetParent(viewport.transform, false);
        RectTransform listRect = (RectTransform)list.transform;
        listRect.anchorMin = new Vector2(0f, 1f);
        listRect.anchorMax = new Vector2(1f, 1f);
        listRect.pivot = new Vector2(0.5f, 1f);
        listRect.anchoredPosition = Vector2.zero;
        listRect.sizeDelta = Vector2.zero; // width from the viewport, height from the fitter
        VerticalLayoutGroup listLayout = AddVerticalLayout(list, 0, 12f);
        listLayout.childAlignment = TextAnchor.UpperCenter;
        ContentSizeFitter listFitter = list.AddComponent<ContentSizeFitter>();
        listFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        // NestedScrollRect, not ScrollRect: this sits inside the settings page's own vertical scroll,
        // and a plain one would swallow every drag over the picker — including on the three-robot
        // device where there is nothing here to scroll at all.
        NestedScrollRect scroll = viewport.AddComponent<NestedScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 28f;
        scroll.viewport = (RectTransform)viewport.transform;
        scroll.content = listRect;

        return list.transform;
    }

    // A quiet section heading with a rule under it, so related settings read as a group instead of
    // one undifferentiated column.
    private static void CreateSectionHeader(Transform parent, string name, string text)
    {
        TextMeshProUGUI label = CreateText(name, parent, text.ToUpperInvariant(), 28f);
        label.fontStyle = FontStyles.Bold;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.color = TextMutedColor;
        SetLayoutHeight(label.gameObject, 40f);

        GameObject rule = CreateUIObject(name + "Rule", parent);
        Image ruleImage = rule.AddComponent<Image>();
        ruleImage.color = new Color(AccentColor.r, AccentColor.g, AccentColor.b, 0.55f);
        SetLayoutHeight(rule, 2f);
    }

    private static void SetLayoutHeight(GameObject go, float height)
    {
        LayoutElement element = go.AddComponent<LayoutElement>();
        element.minHeight = height;
        element.preferredHeight = height;
        element.flexibleHeight = 0f;
    }

    internal static TextMeshProUGUI CreateText(string name, Transform parent, string text, float fontSize)
    {
        GameObject go = CreateUIObject(name, parent);
        TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
        // Assigned explicitly rather than by changing TMP_Settings.defaultFontAsset: this covers
        // every label BOTH scene builders make (Build Drive Controls calls through here too),
        // without reaching into a global setting that also governs objects these tools don't own.
        //
        // Only the regular face is set. Labels that want bold keep saying fontStyle = Bold, and
        // HomeThemeFonts.LinkBoldWeight has made that resolve to the real SemiBold face.
        tmp.font = HomeThemeFonts.Regular;
        tmp.text = text;
        tmp.fontSize = fontSize;
        tmp.color = TextColor;
        tmp.alignment = TextAlignmentOptions.Center;
        return tmp;
    }

    internal static Button CreateButton(string name, Transform parent, string label, float fontSize, Color color)
    {
        GameObject go = CreateUIObject(name, parent);
        Button button = go.AddComponent<Button>();
        ApplyButtonTheme(go, color);
        button.targetGraphic = go.GetComponent<Image>();

        TextMeshProUGUI text = CreateText("Label", go.transform, label, fontSize);
        text.raycastTarget = false; // clicks belong to the button, not the label
        RectTransform textRect = text.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;
        return button;
    }

    // Everything about how a button LOOKS: sprite, fill, and press behaviour.
    //
    // Split out of CreateButton because one button in the app is created once and only ever found
    // afterwards — the field scene's Home button, which EnsureFieldHomeButton returns early for when
    // it already exists. With the theme inlined in CreateButton there was no way to re-apply it, so
    // Home stayed the single square grey control in a field of rounded ones, which is exactly how it
    // was spotted.
    //
    // Find-or-add throughout, so re-running over a button that already has these components
    // re-themes it instead of stacking a second copy.
    internal static void ApplyButtonTheme(GameObject go, Color color)
    {
        Image image = go.GetComponent<Image>() ?? go.AddComponent<Image>();
        image.sprite = HomeThemeSprites.Button;
        image.type = Image.Type.Sliced;

        // A button asking for the accent colour IS a primary action — that has been this file's
        // convention since it was written, and every call site already follows it. So the gradient
        // keys off the colour rather than off a new parameter threaded through a dozen callers.
        //
        // The Image's own colour stays WHITE for a gradient button and the gradient supplies the
        // colour, because UiGradient multiplies into it. Tinting both would square the blue.
        bool primary = color == AccentColor;
        UiGradient gradient = go.GetComponent<UiGradient>();
        if (primary)
        {
            image.color = Color.white;
            if (gradient == null) gradient = go.AddComponent<UiGradient>();
            gradient.topColor = PrimaryTopColor;
            gradient.bottomColor = PrimaryBottomColor;
        }
        else
        {
            image.color = color;
            // A button that USED to be primary would otherwise keep multiplying the old gradient
            // over its new flat colour.
            if (gradient != null) UnityEngine.Object.DestroyImmediate(gradient);
        }
        AddPressFeedback(go, primary);
    }

    // Gives a button the same press feel the field-scene controls have had all along: it sinks in,
    // shrinks slightly, and shifts colour while held. The home screen had NONE of this — every one
    // of its buttons relied on the stock ColorTint transition, a ~0.78 multiply that is close to
    // invisible on the accent blue, so tapping Drive gave no acknowledgement at all.
    //
    // The Button's own transition goes to None, because PressFeedback drives the colour and the two
    // would otherwise fight over the same Image. That has a consequence worth knowing: a
    // non-interactable button no longer greys itself out for free. Anything that sets
    // `interactable` must paint its own disabled state, and must do it through
    // PressFeedback.BaseColor — see SubmitRobotScreen, and MatchLoadButton for the pattern.
    private static void AddPressFeedback(GameObject go, bool primary)
    {
        Button button = go.GetComponent<Button>();
        if (button != null) button.transition = Selectable.Transition.None;
        PressFeedback feedback = go.GetComponent<PressFeedback>() ?? go.AddComponent<PressFeedback>();

        // PressFeedback MULTIPLIES its pressed colour into the graphic, so which way a press reads
        // depends on what the graphic's base colour is:
        //   - a neutral button is a dark flat fill, so a near-white pressed colour brightens it;
        //   - a primary button is WHITE with the gradient supplying the colour (multiply can't go
        //     above white), so the same value would do nothing. It gets a darkening instead, which
        //     is the conventional direction for a press anyway.
        feedback.pressedColor = primary ? new Color(0.74f, 0.78f, 0.86f, 1f)
                                        : new Color(0.85f, 0.90f, 1.00f, 1f);
    }

    // Horizontal slider built from Unity's DefaultControls (same structure as GameObject > UI >
    // Slider) so the Background/Fill/Handle wiring is correct, then themed to match the panel.
    private static Slider CreateSlider(string name, Transform parent, float min, float max, float value)
    {
        var resources = new DefaultControls.Resources
        {
            standard = HomeThemeSprites.Button,
            background = HomeThemeSprites.Panel,
            knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd"),
        };

        GameObject go = DefaultControls.CreateSlider(resources);
        go.name = name;
        go.transform.SetParent(parent, false);
        foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");

        // Theme the parts to match the dark panel: dark track, accent fill, light knob.
        TintChildImage(go, "Background", ListColor);
        TintChildImage(go, "Fill Area/Fill", AccentColor);
        TintChildImage(go, "Handle Slide Area/Handle", TextColor);

        Slider slider = go.GetComponent<Slider>();
        slider.wholeNumbers = false;
        slider.minValue = min;
        slider.maxValue = max;
        slider.value = value;
        return slider;
    }

    // Checkbox row built from Unity's DefaultControls toggle (correct Background/Checkmark/Toggle
    // wiring), then restyled to match the panel: a 44px box on the left, accent checkmark, and the
    // legacy Text label replaced with a left-aligned TMP label like the rest of the settings rows.
    private static Toggle CreateToggle(string name, Transform parent, string label, bool isOn)
    {
        var resources = new DefaultControls.Resources
        {
            standard = HomeThemeSprites.Button,
            background = HomeThemeSprites.Panel,
            checkmark = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Checkmark.psd"),
        };

        GameObject go = DefaultControls.CreateToggle(resources);
        go.name = name;
        go.transform.SetParent(parent, false);
        foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");

        // The checkbox: middle-left of the row, a LIGHT box so it's clearly visible against the
        // dark panel (a panel-dark box on the panel was effectively invisible), accent checkmark.
        RectTransform background = (RectTransform)go.transform.Find("Background");
        background.anchorMin = background.anchorMax = new Vector2(0f, 0.5f);
        background.pivot = new Vector2(0f, 0.5f);
        background.anchoredPosition = new Vector2(8f, 0f);
        background.sizeDelta = new Vector2(48f, 48f);
        background.GetComponent<Image>().color = new Color32(0xD8, 0xE3, 0xF7, 0xFF);
        RectTransform checkmark = (RectTransform)background.Find("Checkmark");
        checkmark.anchorMin = Vector2.zero;
        checkmark.anchorMax = Vector2.one;
        checkmark.anchoredPosition = Vector2.zero;
        checkmark.sizeDelta = Vector2.zero;
        checkmark.GetComponent<Image>().color = AccentColor;

        // Replace the legacy Text label with the panel's TMP style, left-aligned beside the box.
        Transform legacyLabel = go.transform.Find("Label");
        if (legacyLabel != null) UnityEngine.Object.DestroyImmediate(legacyLabel.gameObject);
        TextMeshProUGUI text = CreateText("Label", go.transform, label, 40f);
        text.fontStyle = FontStyles.Bold;
        text.alignment = TextAlignmentOptions.MidlineLeft;
        text.raycastTarget = false; // taps belong to the toggle, not the label
        RectTransform textRect = text.rectTransform;
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(68f, 0f);
        textRect.offsetMax = Vector2.zero;

        Toggle toggle = go.GetComponent<Toggle>();
        toggle.isOn = isOn;
        return toggle;
    }

    // Text box built from TMP's own default control (correct Text Area / Text / Placeholder wiring,
    // which is fiddly to hand-roll), then themed to match the panel. Same approach as the slider and
    // toggle helpers above.
    private static TMP_InputField CreateInputField(string name, Transform parent, string placeholder,
        float fontSize)
    {
        var resources = new TMP_DefaultControls.Resources
        {
            standard = HomeThemeSprites.Button,
            inputField = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"),
        };

        GameObject go = TMP_DefaultControls.CreateInputField(resources);
        go.name = name;
        go.transform.SetParent(parent, false);
        foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
            child.gameObject.layer = LayerMask.NameToLayer("UI");

        Image background = go.GetComponent<Image>();
        if (background != null) background.color = ListColor;

        TMP_InputField field = go.GetComponent<TMP_InputField>();
        if (field.textComponent != null)
        {
            field.textComponent.color = TextColor;
            field.textComponent.fontSize = fontSize;
            field.textComponent.alignment = TextAlignmentOptions.MidlineLeft;
        }
        if (field.placeholder is TextMeshProUGUI placeholderText)
        {
            placeholderText.text = placeholder;
            placeholderText.color = new Color(TextColor.r, TextColor.g, TextColor.b, 0.45f);
            placeholderText.fontSize = fontSize;
            placeholderText.alignment = TextAlignmentOptions.MidlineLeft;
        }
        field.pointSize = fontSize;
        // Owner codes are short tags like "654V-8213"; uppercase keeps them readable and matches how
        // RobotOwnerSettings normalizes them before comparing.
        field.characterValidation = TMP_InputField.CharacterValidation.None;
        field.lineType = TMP_InputField.LineType.SingleLine;
        return field;
    }

    private static void TintChildImage(GameObject root, string path, Color color)
    {
        Transform child = root.transform.Find(path);
        Image image = child != null ? child.GetComponent<Image>() : null;
        if (image != null) image.color = color;
    }
}
