using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The live score on the field screen, as two more slots in the top row, and the match clock under
// the red one:
//   RED | Reset | Home | Camera | BLUE
//   1:45
//
// Built at runtime beside the Reset and Camera buttons, under their Canvas, so no field scene has to
// be rebuilt for it. Each panel is the size and shape of the button it stands next to, one button gap
// away, and its text uses the button label's font. Nothing on it takes a touch. A panel goes in just
// after its button in the Canvas's drawing order, so anything drawn over the buttons (a popup) is
// drawn over it too.
//
// The text is only rewritten when a number changes. The scores hide while the scoreboard is off (a
// scene with no field walls to score by); the clock shows only while a timed match is on
// (MatchClock). When the match ends, the final panel comes up under the top row with each alliance's
// points by where they came from, and stays until Reset starts a new match.
public sealed class MatchHud : MonoBehaviour
{
    public const string ResetButtonName = "ResetButton";
    public const string CameraButtonName = "CameraViewButton";

    // The gap between the row's buttons (BuildDriveControls.TopButtonGap).
    public const float Gap = 12f;

    // The field's own red and blue: the colours in the pin and Toggle material names (PieceHalves).
    public static readonly Color RedColour = new Color32(210, 38, 48, 255);
    public static readonly Color BlueColour = new Color32(0, 119, 200, 255);
    public static readonly Color DarkColour = new Color32(24, 26, 32, 235);

    // The final panel: under the Match Load button (the top row's second line), in the middle.
    public static readonly Vector2 FinalSize = new Vector2(720f, 380f);
    public const float FinalTop = 184f;

    public RectTransform RedPanel { get; private set; }
    public RectTransform BluePanel { get; private set; }
    public TMP_Text RedText { get; private set; }
    public TMP_Text BlueText { get; private set; }
    public RectTransform ClockPanel { get; private set; }
    public TMP_Text ClockText { get; private set; }
    public RectTransform FinalPanel { get; private set; }
    public TMP_Text FinalText { get; private set; }

    private MatchScoreboard board;
    private MatchClock clock;
    private int shownRed = -1, shownBlue = -1, shownSeconds = -1;

    void Start()
    {
        board = GetComponent<MatchScoreboard>();
        clock = GetComponent<MatchClock>();
        RectTransform reset = Find(ResetButtonName), camera = Find(CameraButtonName);
        if (board == null || reset == null || camera == null)
        {
            // A scene without the drive controls has nowhere to put the score.
            enabled = false;
            return;
        }
        RedText = Panel("RedScore", reset, new Vector2(-1f, 0f), RedColour);
        BlueText = Panel("BlueScore", camera, new Vector2(1f, 0f), BlueColour);
        RedPanel = (RectTransform)RedText.transform.parent;
        BluePanel = (RectTransform)BlueText.transform.parent;

        // The clock: a slot under the red score, drawn just after it.
        ClockText = Panel("MatchClock", RedPanel, new Vector2(0f, -1f), DarkColour);
        ClockPanel = (RectTransform)ClockText.transform.parent;
        ClockPanel.gameObject.SetActive(false);

        // The final panel: under the top row, drawn just after the blue score.
        FinalText = Panel("FinalScore", BluePanel, Vector2.zero, DarkColour);
        FinalPanel = (RectTransform)FinalText.transform.parent;
        FinalPanel.anchorMin = FinalPanel.anchorMax = FinalPanel.pivot = new Vector2(0.5f, 1f);
        FinalPanel.sizeDelta = FinalSize;
        FinalPanel.anchoredPosition = new Vector2(0f, -FinalTop);
        FinalText.fontStyle = FontStyles.Normal;
        FinalText.alignment = TextAlignmentOptions.Left;   // the table; the title and the last line centre themselves
        FinalText.textWrappingMode = TextWrappingModes.Normal;
        FinalText.margin = new Vector4(32f, 20f, 32f, 20f);
        FinalPanel.gameObject.SetActive(false);
    }

    void Update()
    {
        bool show = board.enabled;
        if (RedPanel.gameObject.activeSelf != show)
        {
            RedPanel.gameObject.SetActive(show);
            BluePanel.gameObject.SetActive(show);
        }
        if (show)
        {
            if (board.Red != shownRed) RedText.text = Label("RED", shownRed = board.Red);
            if (board.Blue != shownBlue) BlueText.text = Label("BLUE", shownBlue = board.Blue);
        }
        if (clock == null) return;

        bool timed = clock.State != MatchClock.Phase.Off;
        if (ClockPanel.gameObject.activeSelf != timed) ClockPanel.gameObject.SetActive(timed);
        int seconds = Mathf.CeilToInt(clock.Remaining);
        if (timed && seconds != shownSeconds) ClockText.text = MatchClock.Show(shownSeconds = seconds);

        bool final = clock.State == MatchClock.Phase.Final;
        if (final && !FinalPanel.gameObject.activeSelf)
        {
            FinalText.text = Final(board.TallyFor(Alliance.Red), board.TallyFor(Alliance.Blue));
            FinalPanel.gameObject.SetActive(true);
        }
    }

    public static string Label(string alliance, int points) => $"<size=60%>{alliance}</size> {points}";

    // The final panel's text: the score, then each alliance's points by where they came from.
    public static string Final(MatchScoreboard.Tally red, MatchScoreboard.Tally blue)
    {
        string r = ColorUtility.ToHtmlStringRGB(RedColour), b = ColorUtility.ToHtmlStringRGB(BlueColour);
        return "<align=center><size=70%>FINAL SCORE</size>\n" +
               $"<size=150%><b><color=#{r}>RED {red.Points}</color>   <color=#{b}>BLUE {blue.Points}</color></b></size></align>\n" +
               "<size=75%>" +
               $"<pos=62%><color=#{r}>RED</color><pos=84%><color=#{b}>BLUE</color>\n" +
               Row($"Pin halves ({MatchRules.AlliancePinHalfPoints} each)", red.PinHalves * MatchRules.AlliancePinHalfPoints,
                   blue.PinHalves * MatchRules.AlliancePinHalfPoints) +
               Row($"Yellow halves ({MatchRules.YellowPinHalfPoints} each)", red.YellowHalves * MatchRules.YellowPinHalfPoints,
                   blue.YellowHalves * MatchRules.YellowPinHalfPoints) +
               Row($"Robots in the Midfield ({MatchRules.MidfieldRobotPoints} each)", red.Robots * MatchRules.MidfieldRobotPoints,
                   blue.Robots * MatchRules.MidfieldRobotPoints) +
               "</size>\n<align=center><size=70%>Press Reset to play again</size></align>";
    }

    private static string Row(string what, int red, int blue) => $"{what}<pos=62%>{red}<pos=84%>{blue}\n";

    private static RectTransform Find(string name)
    {
        GameObject found = GameObject.Find(name);
        return found != null ? found.transform as RectTransform : null;
    }

    // A panel the size of `button`, one slot away from it in the direction of `slot` (-1, 0 is the
    // slot to its left; 0, -1 the one under it), drawn just after it.
    private static TMP_Text Panel(string name, RectTransform button, Vector2 slot, Color colour)
    {
        RectTransform rect = NewRect(name, button.parent, button.gameObject.layer);
        rect.SetSiblingIndex(button.GetSiblingIndex() + 1);
        rect.anchorMin = button.anchorMin;
        rect.anchorMax = button.anchorMax;
        rect.pivot = button.pivot;
        rect.sizeDelta = button.sizeDelta;
        rect.anchoredPosition = button.anchoredPosition + Vector2.Scale(slot, button.rect.size + new Vector2(Gap, Gap));

        Image back = rect.gameObject.AddComponent<Image>();
        // The shape (sprite) of the button it stands by; the score panels lend theirs on.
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
        TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);   // a score panel's own text, for the clock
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
