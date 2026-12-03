using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The field screen's match-load picker: a button beside Match Load wearing a drawing of the load the
// loaders will drop, and the panel it opens with all eight (MatchLoadKind.All): the four stacks on top,
// the two pins and two cups under them. Tapping one chooses it and closes the panel; tapping the button
// again closes it too. The choice is saved (MatchLoadSettings), so it holds through Reset and the next
// session, and every loader drops it, the automatic ones included.
//
// The pins are drawn in the colour of the loader the robot is at, red until it is at one: a red
// loader's pins are red/yellow and a blue one's blue/yellow.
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
    public const float TileGap = 10f, Padding = 16f, TitleHeight = 30f, CaptionHeight = 40f, Gap = 12f;
    public const float ChipArtHeight = 48f, TileArtHeight = 88f;

    public Button Chip => chip;                            // the button
    public RectTransform Choices { get; private set; }   // the panel
    public Button[] Tiles { get; private set; } = new Button[0];
    public bool IsOpen => Choices != null && Choices.gameObject.activeSelf;
    public int ShownKind { get; private set; } = -1;       // the load the button's drawing shows
    public Alliance ShownAlliance { get; private set; } = Alliance.Red;

    private RectTransform chipArt;
    private RectTransform[] tileArt = new RectTransform[0];
    private TMP_Text[] captions = new TMP_Text[0];
    private MatchLoaderController[] loaders = new MatchLoaderController[0];

    void Awake()
    {
        if (chip == null) chip = GetComponentInChildren<Button>();
        chip.onClick.AddListener(() => { if (IsOpen) Close(); else Open(); });

        chipArt = NewRect("Load", chip.transform);
        chipArt.anchoredPosition = new Vector2(-14f, 0f);
        chipArt.sizeDelta = new Vector2(ChipArtHeight, ChipArtHeight);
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

    void Update()
    {
        // The colour of the loader the robot is at; the last one it was at otherwise.
        foreach (MatchLoaderController loader in loaders)
            if (loader != null && loader.RobotOnTape && loader.Alliance != Alliance.None && loader.Alliance != ShownAlliance)
            {
                ShownAlliance = loader.Alliance;
                Redraw();
            }
    }

    public void Open()
    {
        // Centred on the screen under the button's row, wherever MatchHud has put the button.
        var self = (RectTransform)transform;
        Choices.anchoredPosition = new Vector2(-self.anchoredPosition.x, -Gap);
        Choices.gameObject.SetActive(true);
        Redraw();
    }

    public void Close()
    {
        if (Choices != null) Choices.gameObject.SetActive(false);
    }

    public void Choose(int kind)
    {
        MatchLoadSettings.KindIndex = kind;
        Close();
        Redraw();
    }

    // ---- Drawing ----

    private void Redraw()
    {
        ShownKind = MatchLoadSettings.KindIndex;
        Color colour = ShownAlliance == Alliance.Blue ? PinBlue : PinRed;
        string colourWord = ShownAlliance == Alliance.Blue ? "blue" : "red";
        Draw(chipArt, MatchLoadKind.All[ShownKind], colour);
        for (int i = 0; i < Tiles.Length; i++)
        {
            MatchLoadKind kind = MatchLoadKind.All[i];
            Draw(tileArt[i], kind, colour);
            captions[i].text = kind.Pieces == MatchLoadPieces.Stack ? $"{kind.PinWords(colourWord)}\n{kind.CupWords}"
                             : kind.Pieces == MatchLoadPieces.Pin ? kind.PinWords(colourWord) : kind.CupWords;
            Tiles[i].GetComponent<Image>().color = i == ShownKind ? chosenColour : tileColour;
        }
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
        float pinBottom = kind.Pieces == MatchLoadPieces.Stack ? HalfLength : 0f;
        if (kind.HasPin)
        {
            Color lower = kind.ColourUp ? PinYellow : colour, upper = kind.ColourUp ? colour : PinYellow;
            Piece(art, "PinLower", pinHalf, lower, unit, PinWidth, pinBottom, true);
            Piece(art, "PinUpper", pinHalf, upper, unit, PinWidth, pinBottom + HalfLength, false);
        }
        if (kind.HasCup)
        {
            // Over the pin, so a grey half hides the pin end inside it and a clear one shows it.
            CupHalf(art, "CupLower", !kind.GreyUp, unit, 0f);
            CupHalf(art, "CupUpper", kind.GreyUp, unit, HalfLength);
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

        Tiles = new Button[count];
        tileArt = new RectTransform[count];
        captions = new TMP_Text[count];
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
