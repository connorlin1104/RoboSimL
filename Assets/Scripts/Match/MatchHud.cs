using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The live score on the field screen, as two more slots in the top row:
//   RED | Reset | Home | Camera | BLUE
//
// Built at runtime beside the Reset and Camera buttons, under their Canvas, so no field scene has to
// be rebuilt for it. Each panel is the size and shape of the button it stands next to, one button gap
// away, in its alliance's colour, and its text uses the button label's font. Nothing on it takes a
// touch. A panel goes in just after its button in the Canvas's drawing order, so anything drawn over
// the buttons (a popup) is drawn over the score too.
//
// The text is only rewritten when a number changes. The panels hide while the scoreboard is off (a
// scene with no field walls to score by).
public sealed class MatchHud : MonoBehaviour
{
    public const string ResetButtonName = "ResetButton";
    public const string CameraButtonName = "CameraViewButton";

    // The gap between the row's buttons (BuildDriveControls.TopButtonGap).
    public const float Gap = 12f;

    // The field's own red and blue: the colours in the pin and Toggle material names (PieceHalves).
    public static readonly Color RedColour = new Color32(210, 38, 48, 255);
    public static readonly Color BlueColour = new Color32(0, 119, 200, 255);

    public RectTransform RedPanel { get; private set; }
    public RectTransform BluePanel { get; private set; }
    public TMP_Text RedText { get; private set; }
    public TMP_Text BlueText { get; private set; }

    private MatchScoreboard board;
    private int shownRed = -1, shownBlue = -1;

    void Start()
    {
        board = GetComponent<MatchScoreboard>();
        RectTransform reset = Find(ResetButtonName), camera = Find(CameraButtonName);
        if (board == null || reset == null || camera == null)
        {
            // A scene without the drive controls has nowhere to put the score.
            enabled = false;
            return;
        }
        RedText = Panel("RedScore", reset, -1f, RedColour);
        BlueText = Panel("BlueScore", camera, 1f, BlueColour);
        RedPanel = (RectTransform)RedText.transform.parent;
        BluePanel = (RectTransform)BlueText.transform.parent;
    }

    void Update()
    {
        bool show = board.enabled;
        if (RedPanel.gameObject.activeSelf != show)
        {
            RedPanel.gameObject.SetActive(show);
            BluePanel.gameObject.SetActive(show);
        }
        if (!show) return;
        if (board.Red != shownRed) RedText.text = Label("RED", shownRed = board.Red);
        if (board.Blue != shownBlue) BlueText.text = Label("BLUE", shownBlue = board.Blue);
    }

    public static string Label(string alliance, int points) => $"<size=60%>{alliance}</size> {points}";

    private static RectTransform Find(string name)
    {
        GameObject found = GameObject.Find(name);
        return found != null ? found.transform as RectTransform : null;
    }

    // A panel the size of `button`, one slot to its left (side -1) or right (+1).
    private static TMP_Text Panel(string name, RectTransform button, float side, Color colour)
    {
        RectTransform rect = NewRect(name, button.parent, button.gameObject.layer);
        rect.SetSiblingIndex(button.GetSiblingIndex() + 1);
        rect.anchorMin = button.anchorMin;
        rect.anchorMax = button.anchorMax;
        rect.pivot = button.pivot;
        rect.sizeDelta = button.sizeDelta;
        rect.anchoredPosition = button.anchoredPosition + new Vector2(side * (button.rect.width + Gap), 0f);

        Image back = rect.gameObject.AddComponent<Image>();
        Image shape = button.GetComponent<Image>();
        if (shape != null)
        {
            back.sprite = shape.sprite;
            back.type = shape.type;
            back.pixelsPerUnitMultiplier = shape.pixelsPerUnitMultiplier;
        }
        back.color = colour;
        back.raycastTarget = false;

        RectTransform textRect = NewRect("Text", rect, rect.gameObject.layer);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        TextMeshProUGUI text = textRect.gameObject.AddComponent<TextMeshProUGUI>();
        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
        text.font = label != null ? label.font : TMP_Settings.defaultFontAsset;
        text.fontSize = label != null ? label.fontSize : 32f;
        text.fontStyle = FontStyles.Bold;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.raycastTarget = false;
        return text;
    }

    private static RectTransform NewRect(string name, Transform parent, int layer)
    {
        var go = new GameObject(name, typeof(RectTransform)) { layer = layer };
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }
}
