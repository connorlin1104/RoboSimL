using TMPro;
using UnityEngine;
using UnityEngine.UI;

// The live score on the field screen, either side of the top row's icon buttons, and the match clock
// under Home, with Match Load moved down a line to make room for it:
//   RED | Reset | Home | Camera | BLUE
//                  1:45
//    [pin 10 cup 10] [Match Load] [load v]
// With Match Timer off there is no clock, and Match Load stays where Build Drive Controls put it, in
// the clock's place. In SKILLS (the scoreboard's MatchScoreboard.Skills) there is one score, in red's place and
// in the clock's dark colour, reading "SKILLS 45", and no blue one; its final panel adds up where that one
// total came from. The match-load picker (MatchLoadPicker) moves with it, a gap to its right, or in
// its place with Automatic Matchloading on, when there is no Match Load button.
//
// The match-load counter, a small pill a gap left of Match Load (of the picker in its place), shows the
// pins and cups left to load in a timed match (MatchLoadSupply), each by a little drawing of the piece. They
// are the alliance of the loader the robot is at, red until it is at one, as the picker's drawings are. A
// count at 0 turns amber. Free driving has no limit and no counter. It hides with the final score.
//
// Built at runtime beside the Reset and Camera buttons, under their Canvas, so no field scene has to
// be rebuilt for it. Each panel is a row's height, one button gap from its neighbours, in the
// buttons' rounded shape, and its text uses the Match Load label's font. Nothing on it takes a touch.
// A score panel goes in just after its button in the Canvas's drawing order, so anything drawn over
// the buttons (a popup) is drawn over it too.
//
// The text is only rewritten when a number changes. The scores hide while the scoreboard is off (a
// scene with no field walls to score by); the clock shows only while a timed match is on
// (MatchClock). It reads "AUTO 0:15" in the autonomous period, the driver period's 1:45 in the pause
// after it, and the time left in the driver period from then on. Through the pause a big 3, 2, 1
// stands in the middle of the screen. When the match ends, the final panel comes up under Match Load
// with each alliance's points by where they came from, and stays until Reset starts a new match.
public sealed class MatchHud : MonoBehaviour
{
    public const string ResetButtonName = "ResetButton";
    public const string CameraButtonName = "CameraViewButton";
    public const string MatchLoadButtonName = "MatchLoadButton";

    // The gap between the row's buttons (BuildDriveControls.TopButtonGap).
    public const float Gap = 12f;

    public static readonly Vector2 ScoreSize = new Vector2(240f, 64f);
    // Wide enough for the autonomous period's "AUTO 0:15" with room at each side (it needs 160).
    public static readonly Vector2 ClockSize = new Vector2(200f, 64f);
    public const float NumberSize = 40f;
    public const string WordSize = "80%";   // RED and BLUE, beside the number

    // The field's red, and a navy for blue: the field's own blue (0, 119, 200) sat in the middle of the
    // buttons' blue gradient and read as another button (Connor, 2026-12-02).
    public static readonly Color RedColour = new Color32(210, 38, 48, 255);
    public static readonly Color BlueColour = new Color32(40, 53, 147, 255);
    // Lighter tints of the two for text on the dark final panel, where the panel colours are too dark to
    // read (both about 5:1 against it).
    public static readonly Color RedTextColour = new Color32(239, 83, 80, 255);
    public static readonly Color BlueTextColour = new Color32(121, 134, 203, 255);
    public static readonly Color DarkColour = new Color32(24, 26, 32, 235);

    public static readonly Vector2 FinalSize = new Vector2(720f, 392f);   // any taller and it covers the button pads on a phone
    public const float FinalFontSize = 32f;

    // The clock's word in the autonomous period, smaller than the time beside it.
    public const string AutoWord = "AUTO";
    public const string AutoSize = "60%";

    // Skills' one score, in red's place: not an alliance's, so in the clock's colour.
    public const string SkillsWord = "SKILLS";
    public static readonly Color SkillsColour = DarkColour;

    // The pause's countdown, in the middle of the screen: a line saying what it counts to, and the number.
    public static readonly Vector2 CountdownSize = new Vector2(420f, 300f);
    public const float CountdownFontSize = 200f;
    public const string CountdownCaption = "DRIVER CONTROL IN";
    public const string CaptionSize = "16%";

    // The match-load counter: small, so it takes little of the field. Each half is a piece's drawing and its number.
    public static readonly Vector2 CounterSize = new Vector2(128f, 40f);
    public const float CounterFontSize = 24f;
    public const float CounterArtHeight = 42f;    // the drawing's box: a pin or a cup alone is two thirds of it
    public const float CounterArtAt = 16f;        // the drawing's middle, in from its half's left edge
    public const float CounterNumberAt = 28f;     // the number's left edge, likewise
    public static readonly Color RunOutColour = new Color32(255, 183, 77, 255);   // amber: none left
    public static readonly MatchLoadKind CounterPin = MatchLoadKind.All[4];   // a pin alone, its colour up
    public static readonly MatchLoadKind CounterCup = MatchLoadKind.All[7];   // a cup alone, grey up

    public RectTransform RedPanel { get; private set; }
    public RectTransform BluePanel { get; private set; }
    public TMP_Text RedText { get; private set; }
    public TMP_Text BlueText { get; private set; }
    public RectTransform ClockPanel { get; private set; }
    public TMP_Text ClockText { get; private set; }
    public RectTransform FinalPanel { get; private set; }
    public TMP_Text FinalText { get; private set; }
    public RectTransform CountdownPanel { get; private set; }
    public TMP_Text CountdownText { get; private set; }
    public RectTransform MatchLoad { get; private set; }   // null in a scene without one
    public MatchLoadPicker Picker { get; private set; }     // likewise
    public RectTransform LoadCounter { get; private set; }  // null in a scene without the picker
    public TMP_Text PinsLeftText { get; private set; }
    public TMP_Text CupsLeftText { get; private set; }
    public Alliance CounterAlliance { get; private set; } = Alliance.None;   // whose loads it shows, as last drawn

    private MatchScoreboard board;
    private MatchClock clock;
    private TMP_FontAsset font;
    private Vector2 matchLoadAt;   // where Build Drive Controls put it: the clock's place
    private Vector2 pickerAt;
    private int shownRed = -1, shownBlue = -1, shownClock = -1, shownPins = -1, shownCups = -1;
    private bool? shownSkills;
    private Image redBack;
    private RectTransform counterPin, counterCup;
    private bool? arrangedTimed;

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
        // Looked up among Reset's siblings, inactive ones too: with Automatic Matchloading on, Match Load
        // switches itself off in its own Start, which may run before this one, and GameObject.Find skips
        // an inactive object, so whether the picker took its place used to depend on which Start ran first.
        MatchLoad = reset.parent != null ? reset.parent.Find(MatchLoadButtonName) as RectTransform : null;
        TMP_Text fontFrom = MatchLoad != null ? MatchLoad.GetComponentInChildren<TMP_Text>(true) : null;
        if (fontFrom == null) fontFrom = reset.parent.GetComponentInChildren<TMP_Text>(true);
        font = fontFrom != null ? fontFrom.font : TMP_Settings.defaultFontAsset;
        Image shape = reset.GetComponent<Image>();

        // The scores: a gap out from Reset's left edge and Camera's right one, in their row.
        float row = reset.anchoredPosition.y;
        RedText = Panel("RedScore", reset, shape, new Vector2(Left(reset) - Gap - ScoreSize.x / 2f, row), ScoreSize, RedColour);
        BlueText = Panel("BlueScore", camera, shape, new Vector2(Right(camera) + Gap + ScoreSize.x / 2f, row), ScoreSize, BlueColour);
        RedPanel = (RectTransform)RedText.transform.parent;
        BluePanel = (RectTransform)BlueText.transform.parent;
        redBack = RedPanel.GetComponent<Image>();

        // The clock: centred under the row, drawn just after the blue score.
        float under = row - reset.sizeDelta.y - Gap;
        float middle = (reset.anchoredPosition.x + camera.anchoredPosition.x) / 2f;
        ClockText = Panel("MatchClock", BluePanel, shape, new Vector2(middle, under), ClockSize, DarkColour);
        ClockPanel = (RectTransform)ClockText.transform.parent;
        ClockPanel.gameObject.SetActive(false);
        if (MatchLoad != null) matchLoadAt = MatchLoad.anchoredPosition;
        Picker = FindAnyObjectByType<MatchLoadPicker>(FindObjectsInactive.Exclude);
        if (Picker != null)
        {
            var pickerRect = (RectTransform)Picker.transform;
            if (MatchLoadSettings.Automatic && MatchLoad != null) PressFeedback.Place(pickerRect, matchLoadAt);
            pickerAt = pickerRect.anchoredPosition;
        }

        // The final panel: under where Match Load goes in a timed match, drawn just after the clock.
        float matchLoadHeight = MatchLoad != null ? MatchLoad.sizeDelta.y : 0f;
        FinalText = Panel("FinalScore", ClockPanel, shape, new Vector2(middle, under - ClockSize.y - Gap - matchLoadHeight - Gap),
            FinalSize, DarkColour);
        FinalPanel = (RectTransform)FinalText.transform.parent;
        FinalText.fontSize = FinalFontSize;
        FinalText.fontStyle = FontStyles.Normal;
        FinalText.alignment = TextAlignmentOptions.Left;   // the table; the title and the last line centre themselves
        FinalText.textWrappingMode = TextWrappingModes.Normal;
        FinalText.margin = new Vector4(32f, 20f, 32f, 20f);
        FinalPanel.gameObject.SetActive(false);

        // The countdown: in the middle of the screen, drawn just after the final panel, over everything else here.
        CountdownText = Panel("Countdown", FinalPanel, shape, Vector2.zero, CountdownSize, DarkColour);
        CountdownPanel = (RectTransform)CountdownText.transform.parent;
        CountdownPanel.anchorMin = CountdownPanel.anchorMax = CountdownPanel.pivot = new Vector2(0.5f, 0.5f);
        CountdownPanel.anchoredPosition = Vector2.zero;
        CountdownText.fontSize = CountdownFontSize;
        CountdownPanel.gameObject.SetActive(false);

        // The match-load counter, drawn just after what it stands beside. It draws its pieces with the picker.
        if (Picker != null)
        {
            RectTransform beside = CounterBeside(out _);
            PinsLeftText = Panel("MatchLoadsLeft", beside, shape, Vector2.zero, CounterSize, DarkColour);
            LoadCounter = (RectTransform)PinsLeftText.transform.parent;
            CupsLeftText = NewText("CupsLeft", LoadCounter);
            PinsLeftText.name = "PinsLeft";
            counterPin = CounterHalf(PinsLeftText, 0);
            counterCup = CounterHalf(CupsLeftText, 1);
            LoadCounter.gameObject.SetActive(false);
        }
    }

    void Update()
    {
        bool show = board.enabled, skills = board.Skills;
        if (RedPanel.gameObject.activeSelf != show) RedPanel.gameObject.SetActive(show);
        if (BluePanel.gameObject.activeSelf != (show && !skills)) BluePanel.gameObject.SetActive(show && !skills);
        if (show)
        {
            // Skills: one score in red's place.
            if (skills != shownSkills)
            {
                shownSkills = skills;
                redBack.color = skills ? SkillsColour : RedColour;
                shownRed = -1;
            }
            int left = skills ? board.Total : board.Red;
            if (left != shownRed) RedText.text = Label(skills ? SkillsWord : "RED", shownRed = left);
            if (!skills && board.Blue != shownBlue) BlueText.text = Label("BLUE", shownBlue = board.Blue);
        }
        if (clock == null) return;

        bool timed = clock.State != MatchClock.Phase.Off;
        if (arrangedTimed != timed) Arrange(timed);
        int shown = Mathf.CeilToInt(clock.PhaseRemaining) * 8 + (int)clock.State;   // the period's second and the period
        if (timed && shown != shownClock)
        {
            shownClock = shown;
            ClockText.text = ClockLabel(clock.State, clock.PhaseRemaining, clock.DriverSeconds);
            bool pause = clock.State == MatchClock.Phase.Pause;
            if (pause) CountdownText.text = CountdownLabel(clock.PhaseRemaining);
            if (CountdownPanel.gameObject.activeSelf != pause) CountdownPanel.gameObject.SetActive(pause);
        }

        bool final = clock.State == MatchClock.Phase.Final;
        if (LoadCounter != null)
        {
            MatchLoadSupply supply = clock.Supply;
            bool counting = supply != null && !final;
            if (LoadCounter.gameObject.activeSelf != counting) LoadCounter.gameObject.SetActive(counting);
            if (counting) ShowLoadsLeft(supply, Picker.ShownAlliance);
        }
        if (final && !FinalPanel.gameObject.activeSelf)
        {
            if (Picker != null) Picker.Close();   // its panel opens where the final panel goes
            MatchScoreboard.Tally red = board.TallyFor(Alliance.Red), blue = board.TallyFor(Alliance.Blue);
            FinalText.text = board.Skills ? SkillsFinal(red, blue) : Final(red, blue);
            FinalPanel.gameObject.SetActive(true);
        }
    }

    // The second line under the row: the clock with Match Load and the picker a line under it in a timed
    // match, Match Load and the picker alone otherwise. Public so the validator can lay out both and look at each.
    // Moved through PressFeedback.Place: Match Load's press feedback springs it back to wherever it rested
    // when the scene loaded, so a plain write lasted one frame and left it on top of the clock.
    public void Arrange(bool timed)
    {
        arrangedTimed = timed;
        ClockPanel.gameObject.SetActive(timed);
        var down = new Vector2(0f, timed ? -(ClockSize.y + Gap) : 0f);
        if (MatchLoad != null) PressFeedback.Place(MatchLoad, matchLoadAt + down);
        if (Picker != null) PressFeedback.Place((RectTransform)Picker.transform, pickerAt + down);

        // The counter: a gap left of what it stands beside, level with its middle.
        if (LoadCounter != null)
        {
            RectTransform beside = CounterBeside(out Vector2 at);
            at += down;
            float left = at.x - beside.sizeDelta.x * beside.pivot.x;
            float middle = at.y + beside.sizeDelta.y * (0.5f - beside.pivot.y);
            LoadCounter.anchoredPosition = new Vector2(left - Gap - CounterSize.x * (1f - LoadCounter.pivot.x),
                                                       middle - CounterSize.y * (0.5f - LoadCounter.pivot.y));
        }
    }

    // What the counter stands beside, and where that rests with no clock: Match Load, or the picker in its place
    // with Automatic Matchloading on.
    private RectTransform CounterBeside(out Vector2 at)
    {
        bool load = MatchLoad != null && !MatchLoadSettings.Automatic;
        at = load ? matchLoadAt : pickerAt;
        return load ? MatchLoad : (RectTransform)Picker.transform;
    }

    // The counter's numbers and drawings, rewritten only when they change.
    private void ShowLoadsLeft(MatchLoadSupply supply, Alliance alliance)
    {
        if (alliance != CounterAlliance)
        {
            CounterAlliance = alliance;
            Picker.DrawInto(counterPin, CounterPin, alliance);
            Picker.DrawInto(counterCup, CounterCup, alliance);
            shownPins = shownCups = -1;
        }
        int pins = supply.PinsLeft(alliance), cups = supply.CupsLeft(alliance);
        if (pins != shownPins)
        {
            PinsLeftText.text = (shownPins = pins).ToString();
            PinsLeftText.color = pins > 0 ? Color.white : RunOutColour;
        }
        if (cups != shownCups)
        {
            CupsLeftText.text = (shownCups = cups).ToString();
            CupsLeftText.color = cups > 0 ? Color.white : RunOutColour;
        }
    }

    // Half `half` of the counter (0 the pin's, 1 the cup's): `number` placed in it, and the box its drawing goes in.
    private RectTransform CounterHalf(TMP_Text number, int half)
    {
        float from = half * CounterSize.x / 2f;
        RectTransform rect = number.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.sizeDelta = new Vector2(CounterSize.x / 2f - CounterNumberAt, CounterSize.y);
        rect.anchoredPosition = new Vector2(from + CounterNumberAt, 0f);
        number.fontSize = CounterFontSize;
        number.alignment = TextAlignmentOptions.Left;

        RectTransform art = NewRect(half == 0 ? "Pin" : "Cup", LoadCounter, LoadCounter.gameObject.layer);
        art.anchorMin = art.anchorMax = new Vector2(0f, 0.5f);
        art.pivot = new Vector2(0.5f, 0f);
        art.sizeDelta = new Vector2(CounterNumberAt, CounterArtHeight);
        // A piece alone stands two of the box's three halves tall from its bottom: centred, it starts a third down.
        art.anchoredPosition = new Vector2(from + CounterArtAt, -CounterArtHeight / 3f);
        return art;
    }

    public static string Label(string alliance, int points) => $"<size={WordSize}>{alliance}</size> {points}";

    // What the clock slot reads in `phase`, with `phaseRemaining` left in it and a `driverSeconds` driver period:
    // AUTO and the time in autonomous, the driver period to come in the pause, the time left after.
    public static string ClockLabel(MatchClock.Phase phase, float phaseRemaining, float driverSeconds) =>
        phase == MatchClock.Phase.Autonomous ? $"<size={AutoSize}>{AutoWord}</size> {MatchClock.Show(phaseRemaining)}"
        : phase == MatchClock.Phase.Pause ? MatchClock.Show(driverSeconds)
        : MatchClock.Show(phaseRemaining);

    // The countdown with `phaseRemaining` of the pause left: 3, 2, 1, never 0.
    public static string CountdownLabel(float phaseRemaining) =>
        $"<size={CaptionSize}>{CountdownCaption}</size>\n{Mathf.Max(1, Mathf.CeilToInt(phaseRemaining))}";

    // The final panel's text: the score, then each alliance's points by where they came from.
    public static string Final(MatchScoreboard.Tally red, MatchScoreboard.Tally blue)
    {
        string r = ColorUtility.ToHtmlStringRGB(RedTextColour), b = ColorUtility.ToHtmlStringRGB(BlueTextColour);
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
               Row("Autonomous Bonus", red.Bonus, blue.Bonus) +
               "</size>\n<align=center><size=70%>Press Reset to play again</size></align>";
    }

    private static string Row(string what, int red, int blue) => $"{what}<pos=62%>{red}<pos=84%>{blue}\n";

    // Skills' final panel: the one total, then where it came from. Each alliance's points are worked out as in a
    // match (with Skills' owners for yellow), so the rows add up to MatchRules.SkillsTotal of the two.
    public static string SkillsFinal(MatchScoreboard.Tally red, MatchScoreboard.Tally blue)
    {
        string r = ColorUtility.ToHtmlStringRGB(RedTextColour), b = ColorUtility.ToHtmlStringRGB(BlueTextColour);
        return "<align=center><size=70%>SKILLS SCORE</size>\n" +
               $"<size=150%><b>{MatchRules.SkillsTotal(red.Points, blue.Points)}</b></size></align>\n" +
               "<size=75%>" +
               Row($"<color=#{r}>Red</color> halves ({MatchRules.AlliancePinHalfPoints} each)", red.PinHalves * MatchRules.AlliancePinHalfPoints) +
               Row($"<color=#{b}>Blue</color> halves ({MatchRules.AlliancePinHalfPoints} each)", blue.PinHalves * MatchRules.AlliancePinHalfPoints) +
               Row($"Yellow halves ({MatchRules.YellowPinHalfPoints} each)",
                   (red.YellowHalves + blue.YellowHalves) * MatchRules.YellowPinHalfPoints) +
               Row($"Robot in the Midfield ({MatchRules.MidfieldRobotPoints})", (red.Robots + blue.Robots) * MatchRules.MidfieldRobotPoints) +
               "</size>\n<align=center><size=70%>Press Reset to play again</size></align>";
    }

    private static string Row(string what, int points) => $"{what}<pos=84%>{points}\n";

    private static RectTransform Find(string name)
    {
        GameObject found = GameObject.Find(name);
        return found != null ? found.transform as RectTransform : null;
    }

    // A top-centre-pivoted button's left and right edges, in its anchored x.
    private static float Left(RectTransform button) => button.anchoredPosition.x - button.sizeDelta.x * button.pivot.x;
    private static float Right(RectTransform button) => button.anchoredPosition.x + button.sizeDelta.x * (1f - button.pivot.x);

    // A `size` panel at `at` in `after`'s anchors and pivot, drawn just after it, in `shape`'s sprite.
    private TMP_Text Panel(string name, RectTransform after, Image shape, Vector2 at, Vector2 size, Color colour)
    {
        RectTransform rect = NewRect(name, after.parent, after.gameObject.layer);
        rect.SetSiblingIndex(after.GetSiblingIndex() + 1);
        rect.anchorMin = after.anchorMin;
        rect.anchorMax = after.anchorMax;
        rect.pivot = after.pivot;
        rect.sizeDelta = size;
        rect.anchoredPosition = at;

        Image back = rect.gameObject.AddComponent<Image>();
        if (shape != null)
        {
            back.sprite = shape.sprite;
            back.type = shape.type;
            back.pixelsPerUnitMultiplier = shape.pixelsPerUnitMultiplier;
        }
        back.color = colour;
        back.raycastTarget = false;
        return NewText("Text", rect);
    }

    // White bold words filling `parent`, in the HUD's font, taking no touch.
    private TMP_Text NewText(string name, RectTransform parent)
    {
        RectTransform textRect = NewRect(name, parent, parent.gameObject.layer);
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        TextMeshProUGUI text = textRect.gameObject.AddComponent<TextMeshProUGUI>();
        text.font = font;
        text.fontSize = NumberSize;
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
