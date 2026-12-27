using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.UI;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

// The field screen's match-load picker: a button beside Match Load wearing a drawing of the load the
// loaders will drop, and the panel it opens with all eight (MatchLoadKind.All): the four stacks on top,
// the two pins and two cups under them. Tapping one chooses it and closes the panel; tapping the button
// again closes it too, and so does a press anywhere outside the panel (Connor, 12-26). The choice is saved
// (MatchLoadSettings), so it holds through Reset and the next session, and every loader drops it, the
// automatic ones included.
//
// The panel's switch beside its title, Cup on bottom | Pin on bottom, flips the four stacks over
// (Connor, 2026-12-07: "all the same options but have the pin on bottom and cup on top"). It redraws
// the stacks and leaves the panel open; it is saved like the choice (MatchLoadSettings.PinBottom).
//
// The panel opens hanging under Match Load's line, centred on Match Load (on this button when Match
// Load is hidden, with Automatic Matchloading on, and this button sits in its place).
//
// The pins are drawn in the colour of the loader the robot is at, red until it is at one: a red
// loader's pins are red/yellow and a blue one's blue/yellow.
//
// In a timed match each alliance has only so many pins and cups to load (MatchLoadSupply). A load that
// needs a piece that alliance has run out of is dimmed and cannot be chosen, and the button's drawing dims
// while the chosen load is one of those (Match Load itself goes grey). MatchHud's counter shows what is left.
//
// Made by Build Drive Controls (the button and its wiring); the drawings and the panel are made here at
// runtime. MatchHud places it (beside Match Load, a line lower in a timed match, in Match Load's place
// with Automatic Matchloading on) and closes it when the final score comes up.
public sealed class MatchLoadPicker : MonoBehaviour
{
    [SerializeField] private Button chip;
    [SerializeField] private Sprite fill;      // the rounded button shape: tiles, cup halves
    [SerializeField] private Sprite panel;     // the rounded panel shape
    [SerializeField] private Sprite pinHalf;   // half a pin, narrow end up
    [SerializeField] private Sprite outline;   // a rounded outline, for a cup's clear half
    [SerializeField] private Sprite chevron;   // the down arrow on the button
    [SerializeField] private TMP_FontAsset font;
    [SerializeField] private Color panelColour = new Color32(0x1B, 0x30, 0x60, 0xFF);
    [SerializeField] private Color tileColour = new Color32(0x2A, 0x40, 0x70, 0xFF);
    [SerializeField] private Color chosenColour = new Color32(0x0E, 0xA5, 0xE9, 0xFF);
    [SerializeField] private Color textColour = new Color32(0xF2, 0xF6, 0xFF, 0xFF);

    // The pieces' own colours (PieceHalves' material colours), and the cup's grey half.
    public static readonly Color PinRed = new Color32(210, 38, 48, 255);
    public static readonly Color PinBlue = new Color32(0, 119, 200, 255);
    public static readonly Color PinYellow = new Color32(206, 220, 0, 255);
    public static readonly Color CupGrey = new Color32(78, 82, 90, 255);
    public static readonly Color CupClear = new Color(1f, 1f, 1f, 0.16f);
    public static readonly Color CupClearEdge = new Color(1f, 1f, 1f, 0.85f);

    // The drawings, in pieces' units (a pin and a cup are each about 1.8 long). A stack is the cup with
    // the pin's lower half in its upper half, as the match-load prefabs hold it.
    private const float HalfLength = 0.9f, PinWidth = 0.9f, CupWidth = 1.15f, StackLength = 2.7f;

    public static readonly Vector2 TileSize = new Vector2(128f, 140f);
    public const float TileGap = 10f, Padding = 16f, TitleHeight = 44f, CaptionHeight = 40f, Gap = 12f;
    // The flip switch: two halves side by side at the right of the title line, a finger's height.
    public static readonly Vector2 SwitchHalfSize = new Vector2(150f, 44f);
    public const float SwitchGap = 4f;
    public static readonly string[] SwitchWords = { "Cup on bottom", "Pin on bottom" };
    public const float ChipArtHeight = 48f, TileArtHeight = 88f;
    // How far a load that has run out fades: the tile, its drawing and its words, and the button's drawing.
    public const float RunOutAlpha = 0.3f;

    public Button Chip => chip;                            // the button
    public RectTransform Choices { get; private set; }   // the panel
    public Button[] Tiles { get; private set; } = new Button[0];
    public Button[] Switch { get; private set; } = new Button[0];   // [0] cup on bottom, [1] pin on bottom
    public bool IsOpen => Choices != null && Choices.gameObject.activeSelf;
    public int ShownKind { get; private set; } = -1;       // the load the button's drawing shows
    public Alliance ShownAlliance { get; private set; } = Alliance.Red;
    public bool ShownPinBottom { get; private set; }       // which way up the stacks are drawn
    // Whether the shown alliance can have each tile's load now (MatchLoadSupply), as last drawn.
    public bool[] Available { get; private set; } = new bool[0];
    // How bright the button's drawing is: 1, or RunOutAlpha while the chosen load has run out.
    public float ChipArtAlpha => chipFade != null ? chipFade.alpha : 1f;

    private RectTransform chipArt;
    private RectTransform[] tileArt = new RectTransform[0];
    private TMP_Text[] captions = new TMP_Text[0];
    private MatchLoaderController[] loaders = new MatchLoaderController[0];
    private CanvasGroup[] tileFade = new CanvasGroup[0];
    private CanvasGroup chipFade;
    private int shownPins = -1, shownCups = -1;   // the supply last drawn for, -1 for none

    void Awake()
    {
        if (chip == null) chip = GetComponentInChildren<Button>();
        chip.onClick.AddListener(() => { if (IsOpen) Close(); else Open(); });

        chipArt = NewRect("Load", chip.transform);
        chipArt.anchoredPosition = new Vector2(-14f, 0f);
        chipArt.sizeDelta = new Vector2(ChipArtHeight, ChipArtHeight);
        chipFade = chipArt.gameObject.AddComponent<CanvasGroup>();
        chipFade.blocksRaycasts = false;
        Image arrow = NewImage("Chevron", chip.transform, chevron, textColour);
        arrow.rectTransform.anchoredPosition = new Vector2(28f, 0f);
        arrow.rectTransform.sizeDelta = new Vector2(16f, 16f);

        BuildChoices();
        Close();
    }

    void Start()
    {
        loaders = FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude);
        Redraw();
    }

    // For the fingers (Touch.activeTouches). Counted, so the cameras turning it on and off leave it on.
    void OnEnable() => EnhancedTouchSupport.Enable();
    void OnDisable() => EnhancedTouchSupport.Disable();

    void Update()
    {
        if (IsOpen && PressedOutside()) Close();

        // The colour of the loader the robot is at; the last one it was at otherwise.
        foreach (MatchLoaderController loader in loaders)
            if (loader != null && loader.RobotOnTape && loader.Alliance != Alliance.None && loader.Alliance != ShownAlliance)
            {
                ShownAlliance = loader.Alliance;
                Redraw();
            }

        // What that alliance has left to load, drawn again when it changes.
        MatchLoadSupply supply = MatchLoadSupply.Current;
        int pins = supply != null ? supply.PinsLeft(ShownAlliance) : -1, cups = supply != null ? supply.CupsLeft(ShownAlliance) : -1;
        if (pins != shownPins || cups != shownCups) Redraw();
    }

    public void Open()
    {
        // A gap under the button's line, centred on Match Load, wherever MatchHud has put the two.
        var self = (RectTransform)transform;
        Transform matchLoad = self.parent != null ? self.parent.Find(MatchHud.MatchLoadButtonName) : null;
        float x = matchLoad != null && matchLoad.gameObject.activeInHierarchy
            ? ((RectTransform)matchLoad).anchoredPosition.x - self.anchoredPosition.x : 0f;
        Choices.anchoredPosition = new Vector2(x, -Gap);
        Choices.gameObject.SetActive(true);
        Redraw();
    }

    public void Close()
    {
        if (Choices != null) Choices.gameObject.SetActive(false);
    }

    // A mouse button or a finger coming down this frame outside the panel and outside the button. The press
    // is not used up: it still reaches what is under it, a drive control or the field view. One on the button
    // is the button's own: its click closes the panel (closing it here as well would let that click open it
    // again).
    private bool PressedOutside()
    {
        Mouse mouse = Mouse.current;
        if (mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) &&
            Outside(mouse.position.ReadValue()))
            return true;
        if (EnhancedTouchSupport.enabled)
            foreach (Touch touch in Touch.activeTouches)
                if (touch.phase == TouchPhase.Began && Outside(touch.screenPosition)) return true;
        return false;
    }

    // True if `screenPoint` is outside both the panel and the button.
    public bool Outside(Vector2 screenPoint)
    {
        Canvas root = GetComponentInParent<Canvas>() is Canvas c ? c.rootCanvas : null;
        Camera eye = root == null || root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        return !RectTransformUtility.RectangleContainsScreenPoint(Choices, screenPoint, eye) &&
               !RectTransformUtility.RectangleContainsScreenPoint((RectTransform)chip.transform, screenPoint, eye);
    }

    // A load that has run out is not taken (its tile cannot be pressed either).
    public void Choose(int kind)
    {
        if (kind >= 0 && kind < Available.Length && !Available[kind]) return;
        MatchLoadSettings.KindIndex = kind;
        Close();
        Redraw();
    }

    // `kind` drawn into `art` as the button and the tiles draw it, its pin in `alliance`'s colour: MatchHud's
    // counter draws its pin and its cup with it.
    public void DrawInto(RectTransform art, MatchLoadKind kind, Alliance alliance) =>
        Draw(art, kind, alliance == Alliance.Blue ? PinBlue : PinRed);

    // The flip switch: every stack the pin-at-the-bottom way, or back. The panel stays open on it.
    public void Flip(bool pinBottom)
    {
        MatchLoadSettings.PinBottom = pinBottom;
        Redraw();
    }

    // ---- Drawing ----

    private void Redraw()
    {
        ShownKind = MatchLoadSettings.KindIndex;
        ShownPinBottom = MatchLoadSettings.PinBottom;
        MatchLoadSupply supply = MatchLoadSupply.Current;
        shownPins = supply != null ? supply.PinsLeft(ShownAlliance) : -1;
        shownCups = supply != null ? supply.CupsLeft(ShownAlliance) : -1;
        Color colour = ShownAlliance == Alliance.Blue ? PinBlue : PinRed;
        string colourWord = ShownAlliance == Alliance.Blue ? "blue" : "red";
        Draw(chipArt, MatchLoadSettings.Kind, colour);
        chipFade.alpha = MatchLoadSupply.Allows(ShownAlliance, MatchLoadSettings.Kind) ? 1f : RunOutAlpha;
        if (Available.Length != Tiles.Length) Available = new bool[Tiles.Length];
        for (int i = 0; i < Tiles.Length; i++)
        {
            MatchLoadKind kind = MatchLoadKind.All[i].WithPinBottom(ShownPinBottom);
            Draw(tileArt[i], kind, colour);
            captions[i].text = kind.Pieces == MatchLoadPieces.Stack ? kind.StackWords(colourWord)
                             : kind.Pieces == MatchLoadPieces.Pin ? kind.PinWords(colourWord) : kind.CupWords;
            Tiles[i].GetComponent<Image>().color = i == ShownKind ? chosenColour : tileColour;
            Available[i] = MatchLoadSupply.Allows(ShownAlliance, kind);
            Tiles[i].interactable = Available[i];
            tileFade[i].alpha = Available[i] ? 1f : RunOutAlpha;
        }
        for (int i = 0; i < Switch.Length; i++)
            Switch[i].GetComponent<Image>().color = (i == 1) == ShownPinBottom ? chosenColour : tileColour;
    }

    // The load as pieces of colour in `art`, bottom-centred, at one scale for every load so a pin alone
    // is as long as the pin in a stack.
    private void Draw(RectTransform art, MatchLoadKind kind, Color colour)
    {
        for (int i = art.childCount - 1; i >= 0; i--)
        {
            GameObject old = art.GetChild(i).gameObject;
            if (Application.isPlaying) Destroy(old);
            else DestroyImmediate(old);
        }
        float unit = art.sizeDelta.y / StackLength;
        bool stack = kind.Pieces == MatchLoadPieces.Stack;
        float pinBottom = stack && !kind.PinBottom ? HalfLength : 0f;   // in the cup's upper half
        float cupBottom = stack && kind.PinBottom ? HalfLength : 0f;    // on the pin's upper half
        if (kind.HasPin)
        {
            Color lower = kind.ColourUp ? PinYellow : colour, upper = kind.ColourUp ? colour : PinYellow;
            Piece(art, "PinLower", pinHalf, lower, unit, PinWidth, pinBottom, true);
            Piece(art, "PinUpper", pinHalf, upper, unit, PinWidth, pinBottom + HalfLength, false);
        }
        if (kind.HasCup)
        {
            // Over the pin, so a grey half hides the pin end inside it and a clear one shows it.
            CupHalf(art, "CupLower", !kind.GreyUp, unit, cupBottom);
            CupHalf(art, "CupUpper", kind.GreyUp, unit, cupBottom + HalfLength);
        }
    }

    private void CupHalf(RectTransform art, string name, bool grey, float unit, float bottom)
    {
        Piece(art, name, fill, grey ? CupGrey : CupClear, unit, CupWidth, bottom, false);
        if (!grey) Piece(art, name + "Edge", outline, CupClearEdge, unit, CupWidth, bottom, false);
    }

    // One half, `width` wide and HalfLength long, its bottom `bottom` up from the art's bottom.
    private void Piece(RectTransform art, string name, Sprite sprite, Color colour, float unit, float width, float bottom, bool turned)
    {
        Image image = NewImage(name, art, sprite, colour);
        RectTransform rect = image.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(width * unit, HalfLength * unit);
        rect.anchoredPosition = new Vector2(0f, (bottom + HalfLength / 2f) * unit);
        if (turned) rect.localRotation = Quaternion.Euler(0f, 0f, 180f);
        if (sprite == fill || sprite == outline) image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = sprite == fill || sprite == outline ? 3f : 1f;   // corners to suit a small half
    }

    // ---- The panel ----

    private void BuildChoices()
    {
        int count = MatchLoadKind.All.Length, perRow = 4, rows = (count + perRow - 1) / perRow;
        var size = new Vector2(Padding * 2f + perRow * TileSize.x + (perRow - 1) * TileGap,
                               Padding * 2f + TitleHeight + rows * TileSize.y + (rows - 1) * TileGap + TileGap);
        Choices = NewRect("Choices", transform);
        Choices.anchorMin = Choices.anchorMax = new Vector2(0.5f, 0f);
        Choices.pivot = new Vector2(0.5f, 1f);
        Choices.sizeDelta = size;
        Image back = Choices.gameObject.AddComponent<Image>();
        back.sprite = panel;
        back.type = Image.Type.Sliced;
        back.color = panelColour;
        // Drawn over the rest of the screen (the score panels are made later and would draw over it), and
        // taking its own touches.
        Canvas own = Choices.gameObject.AddComponent<Canvas>();
        own.overrideSorting = true;
        own.sortingOrder = 50;
        Choices.gameObject.AddComponent<GraphicRaycaster>();

        TMP_Text title = NewText("Title", Choices, "Match load", 22f, TextAlignmentOptions.Left);
        title.rectTransform.anchorMin = new Vector2(0f, 1f);
        title.rectTransform.anchorMax = new Vector2(1f, 1f);
        title.rectTransform.pivot = new Vector2(0.5f, 1f);
        title.rectTransform.offsetMin = new Vector2(Padding + 4f, -Padding - TitleHeight);
        title.rectTransform.offsetMax = new Vector2(-Padding, -Padding);
        title.color = new Color(textColour.r, textColour.g, textColour.b, 0.62f);
        title.verticalAlignment = VerticalAlignmentOptions.Middle;

        // The flip switch, right of the title.
        Switch = new Button[SwitchWords.Length];
        for (int i = 0; i < SwitchWords.Length; i++)
        {
            RectTransform half = NewRect(i == 0 ? "CupOnBottom" : "PinOnBottom", Choices);
            half.anchorMin = half.anchorMax = half.pivot = new Vector2(1f, 1f);
            half.sizeDelta = SwitchHalfSize;
            half.anchoredPosition = new Vector2(-Padding - (SwitchWords.Length - 1 - i) * (SwitchHalfSize.x + SwitchGap), -Padding);
            Image halfBack = half.gameObject.AddComponent<Image>();
            halfBack.sprite = fill;
            halfBack.type = Image.Type.Sliced;
            halfBack.color = tileColour;
            Button button = half.gameObject.AddComponent<Button>();
            button.targetGraphic = halfBack;
            bool pinBottom = i == 1;
            button.onClick.AddListener(() => Flip(pinBottom));
            Switch[i] = button;

            TMP_Text words = NewText("Label", half, SwitchWords[i], 17f, TextAlignmentOptions.Center);
            words.rectTransform.anchorMin = Vector2.zero;
            words.rectTransform.anchorMax = Vector2.one;
            words.rectTransform.offsetMin = words.rectTransform.offsetMax = Vector2.zero;
        }

        Tiles = new Button[count];
        tileArt = new RectTransform[count];
        captions = new TMP_Text[count];
        tileFade = new CanvasGroup[count];
        for (int i = 0; i < count; i++)
        {
            int row = i / perRow, column = i % perRow;
            RectTransform tile = NewRect($"Tile{i}", Choices);
            tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 1f);
            tile.sizeDelta = TileSize;
            tile.anchoredPosition = new Vector2(Padding + column * (TileSize.x + TileGap),
                                                -(Padding + TitleHeight + TileGap + row * (TileSize.y + TileGap)));
            Image tileBack = tile.gameObject.AddComponent<Image>();
            tileBack.sprite = fill;
            tileBack.type = Image.Type.Sliced;
            tileBack.color = tileColour;
            Button button = tile.gameObject.AddComponent<Button>();
            button.targetGraphic = tileBack;
            // A load run out fades as a whole (tileFade); the tint's own disabled grey would fade its back twice.
            ColorBlock tints = button.colors;
            tints.disabledColor = Color.white;
            button.colors = tints;
            tileFade[i] = tile.gameObject.AddComponent<CanvasGroup>();
            int kind = i;
            button.onClick.AddListener(() => Choose(kind));
            Tiles[i] = button;

            tileArt[i] = NewRect("Load", tile);
            tileArt[i].anchorMin = tileArt[i].anchorMax = new Vector2(0.5f, 1f);
            tileArt[i].pivot = new Vector2(0.5f, 1f);
            tileArt[i].sizeDelta = new Vector2(TileSize.x, TileArtHeight);
            tileArt[i].anchoredPosition = new Vector2(0f, -8f);

            captions[i] = NewText("Caption", tile, "", 17f, TextAlignmentOptions.Center);
            RectTransform caption = captions[i].rectTransform;
            caption.anchorMin = new Vector2(0f, 0f);
            caption.anchorMax = new Vector2(1f, 0f);
            caption.pivot = new Vector2(0.5f, 0f);
            caption.offsetMin = new Vector2(4f, 6f);
            caption.offsetMax = new Vector2(-4f, 6f + CaptionHeight);
            captions[i].enableAutoSizing = true;
            captions[i].fontSizeMin = 12f;
            captions[i].fontSizeMax = 17f;
        }
    }

    private TMP_Text NewText(string name, Transform parent, string text, float size, TextAlignmentOptions alignment)
    {
        TextMeshProUGUI label = NewRect(name, parent).gameObject.AddComponent<TextMeshProUGUI>();
        if (font != null) label.font = font;
        label.text = text;
        label.fontSize = size;
        label.color = textColour;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.raycastTarget = false;
        return label;
    }

    private static Image NewImage(string name, Transform parent, Sprite sprite, Color colour)
    {
        Image image = NewRect(name, parent).gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.color = colour;
        image.raycastTarget = false;
        return image;
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }
}
