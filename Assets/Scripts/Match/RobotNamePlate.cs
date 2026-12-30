using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// A plate floating over a robot on the field: a team number on its alliance's colour, so teammates and
// opponents can be told apart (Connor 12-24: "give them maybe a nametag above them ... irl there would be
// name plates with colors"). A real robot carries its plates on its sides; this one floats above it and
// turns to face the camera.
//
// RobotAlliance.Set makes one in Play, one per robot. It is never part of the robot: it is an object of its
// own that follows the robot each frame, after the physics has moved it. So nothing that measures a robot
// (its colliders, its renderers, the bundle layout hash) sees it, and it is only ever made in Play, so no
// scene is saved with it.
//
// The number is made up for now (RandomTeam: 1 to 5 digits and a letter, the way 654V is), a different one
// for each robot on the field.
//
// The player's AI teammate also has its job in a word under the number (Say): AiChooser keeps it up to date. Its
// plate is taller by that line. No other robot's says anything.
//
// It stays the same size on screen however far away the camera is, once past FullSizeWithin. It is hidden
// on the robot the follow camera is following: there it would sit in the middle of the view.
public class RobotNamePlate : MonoBehaviour
{
    public const float Width = 3f;              // units: about two thirds of a v3 across
    public const float Height = 1.1f;
    public const float WordHeight = 0.6f;       // units: the line under the number, on a plate that says something
    public const float Above = 1.2f;            // units between the robot's highest point and the plate's bottom
    public const float FullSizeWithin = 30f;    // units from the camera: farther, it grows to stay as big on screen
    private const float PixelsPerUnit = 100f;
    private const float NumberWidth = 0.94f;    // of the plate's width, the most a number takes
    private const float TopEvery = 0.25f;       // seconds between readings of the robot's highest point
    private const float RiseTime = 0.15f;       // seconds for the plate to follow the top up or down

    private static readonly List<RobotNamePlate> live = new List<RobotNamePlate>();
    private static System.Random rng;

    public GameObject Robot { get; private set; }
    public Alliance Alliance { get; private set; }
    public string Team { get; private set; }
    public string Word { get; private set; } = "";
    public bool Shown => canvas != null && canvas.enabled;
    public static IReadOnlyList<RobotNamePlate> Live => live;

    private Canvas canvas;
    private Image plate;
    private TextMeshProUGUI number, wordText;
    private Collider[] solid;
    private Transform anchor;       // the robot's articulation root: what the physics moves
    private Vector3 middle;         // the robot's middle seen from above, in the anchor's frame
    private float rise;             // its highest point above the anchor, in units
    private float top, topVelocity, toppedAt = float.NegativeInfinity;
    private bool placed;

    // The plate over `robot`, made if it has none, in `alliance`'s colour. Only in Play, and never for a
    // robot that plays for nobody.
    public static RobotNamePlate For(GameObject robot, Alliance alliance)
    {
        if (robot == null || !Application.isPlaying) return null;
        RobotNamePlate plate = Find(robot);
        if (alliance == Alliance.None)
        {
            if (plate != null) Destroy(plate.gameObject);
            return null;
        }
        if (plate == null)
        {
            // No DontSave: an object flagged so outlives Play mode in the Editor. It is only ever made in Play,
            // which saves nothing.
            var go = new GameObject("Name Plate", typeof(RectTransform));
            plate = go.AddComponent<RobotNamePlate>();
            plate.Build(robot, NewTeam());
        }
        plate.Paint(alliance);
        return plate;
    }

    public static RobotNamePlate Find(GameObject robot)
    {
        foreach (RobotNamePlate p in live)
            if (p != null && p.Robot == robot) return p;
        return null;
    }

    // A team number: 1 to 5 digits, no leading 0, then a letter, A to Z. Mostly 3 to 5 digits, as real teams' are.
    private static readonly int[] DigitsWeight = { 5, 10, 25, 35, 25 };    // per cent, for 1 to 5 digits
    public static string RandomTeam(System.Random random)
    {
        int roll = random.Next(0, 100), digits = 1;
        for (int sum = DigitsWeight[0]; roll >= sum && digits < DigitsWeight.Length; sum += DigitsWeight[digits], digits++) { }
        int low = digits == 1 ? 1 : (int)System.Math.Pow(10, digits - 1), high = (int)System.Math.Pow(10, digits);
        return $"{random.Next(low, high)}{(char)('A' + random.Next(0, 26))}";
    }

    // A team number no plate on the field has yet.
    private static string NewTeam()
    {
        if (rng == null) rng = new System.Random();
        for (int tries = 0; ; tries++)
        {
            string team = RandomTeam(rng);
            if (tries > 100 || live.TrueForAll(p => p == null || p.Team != team)) return team;
        }
    }

    // The plate's colour for an alliance: the score panels' own.
    public static Color ColourOf(Alliance alliance) => alliance == Alliance.Red ? MatchHud.RedColour : MatchHud.BlueColour;

    void OnEnable() => live.Add(this);
    void OnDisable() => live.Remove(this);

    private void Build(GameObject robot, string team)
    {
        Robot = robot;
        Team = team;
        gameObject.name = $"Name Plate {team}";
        solid = robot.GetComponentsInChildren<Collider>(true);
        ArticulationBody root = null;
        foreach (ArticulationBody b in robot.GetComponentsInChildren<ArticulationBody>(true))
            if (b.isRoot) { root = b; break; }
        anchor = root != null ? root.transform : robot.transform;

        canvas = gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        var back = new GameObject("Plate", typeof(RectTransform));
        back.transform.SetParent(transform, false);
        Stretch((RectTransform)back.transform);
        plate = back.AddComponent<Image>();
        plate.raycastTarget = false;

        number = Line("Number", Height * 0.7f);
        number.text = team;
        // Five wide digits and a W would stick out of the plate: smaller, just enough to fit.
        float wide = number.GetPreferredValues(team).x, room = Width * PixelsPerUnit * NumberWidth;
        if (wide > room) number.fontSize *= room / wide;
        wordText = Line("Job", WordHeight * 0.8f);
        Lay();
    }

    private TextMeshProUGUI Line(string name, float size)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(plate.transform, false);
        Stretch((RectTransform)go.transform);
        TextMeshProUGUI line = go.AddComponent<TextMeshProUGUI>();
        line.font = TMP_Settings.defaultFontAsset;
        line.fontSize = size * PixelsPerUnit;
        line.fontStyle = FontStyles.Bold;
        line.alignment = TextAlignmentOptions.Center;
        line.color = Color.white;
        line.raycastTarget = false;
        line.textWrappingMode = TextWrappingModes.NoWrap;
        return line;
    }

    // A word under the number; "" for none, and the plate is the number's own size again.
    public void Say(string word)
    {
        word ??= "";
        if (word == Word) return;
        Word = word;
        Lay();
    }

    private float Tall => Height + (Word == "" ? 0f : WordHeight);

    // The number fills the plate, or all of it above the word's line.
    private void Lay()
    {
        ((RectTransform)transform).sizeDelta = new Vector2(Width, Tall) * PixelsPerUnit;
        float line = Word == "" ? 0f : WordHeight / Tall;
        ((RectTransform)number.transform).anchorMin = new Vector2(0f, line);
        ((RectTransform)wordText.transform).anchorMax = new Vector2(1f, line);
        wordText.text = Word;
    }

    private void Paint(Alliance alliance)
    {
        Alliance = alliance;
        plate.color = ColourOf(alliance);
    }

    private static void Stretch(RectTransform r)
    {
        r.anchorMin = Vector2.zero;
        r.anchorMax = Vector2.one;
        r.offsetMin = r.offsetMax = Vector2.zero;
    }

    // After the physics and the cameras' own LateUpdate have moved everything for this frame.
    void LateUpdate()
    {
        if (Robot == null || anchor == null) { Destroy(gameObject); return; }

        if (Time.time - toppedAt >= TopEvery)
        {
            toppedAt = Time.time;
            Measure();
        }
        Vector3 over = anchor.TransformPoint(middle);
        float highest = anchor.position.y + rise;
        top = placed ? Mathf.SmoothDamp(top, highest, ref topVelocity, RiseTime) : highest;
        placed = true;

        Camera cam = Viewing();
        bool show = cam != null && !Following(cam);
        if (canvas.enabled != show) canvas.enabled = show;
        float grow = Grow(cam, over);
        transform.position = new Vector3(over.x, top + Above + Tall * 0.5f * grow, over.z);
        if (!show) return;
        transform.rotation = cam.transform.rotation;
        transform.localScale = Vector3.one * (grow / PixelsPerUnit);
    }

    // How much bigger than its own size it is drawn: 1 within FullSizeWithin of the camera, then in step
    // with the distance, so it stays as big on screen.
    private static float Grow(Camera cam, Vector3 at)
        => cam == null ? 1f : Mathf.Max(1f, Vector3.Distance(cam.transform.position, at) / FullSizeWithin);

    // The middle of the robot seen from above, in its root's own frame, and how far its highest point is above
    // the root: from its solid colliders' world boxes. A lift going up takes the plate up with it.
    private void Measure()
    {
        Bounds all = default;
        bool any = false;
        foreach (Collider c in solid)
        {
            if (c == null || c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy) continue;
            if (!any) { all = c.bounds; any = true; }
            else all.Encapsulate(c.bounds);
        }
        if (!any) { middle = Vector3.zero; rise = 0f; return; }
        Vector3 m = anchor.InverseTransformPoint(all.center);
        middle = new Vector3(m.x, 0f, m.z);
        rise = all.max.y - anchor.position.y;
    }

    // Whether `cam` is the follow camera, following this plate's robot.
    private bool Following(Camera cam)
    {
        RobotChaseCamera chase = cam.GetComponent<RobotChaseCamera>();
        if (chase == null || !chase.enabled || chase.Following == null) return false;
        Transform r = Robot.transform, f = chase.Following;
        return f == r || f.IsChildOf(r) || r.IsChildOf(f);
    }

    // The camera drawing the field: the deepest one that is on and draws to the screen. Once a frame.
    private static Camera viewing;
    private static int viewingFrame = -1;
    private static Camera[] cameras = new Camera[8];

    private static Camera Viewing()
    {
        if (viewingFrame == Time.frameCount) return viewing;
        viewingFrame = Time.frameCount;
        viewing = null;
        if (cameras.Length < Camera.allCamerasCount) cameras = new Camera[Camera.allCamerasCount * 2];
        int n = Camera.GetAllCameras(cameras);
        for (int i = 0; i < n; i++)
        {
            Camera c = cameras[i];
            if (c == null || c.targetTexture != null) continue;
            if (viewing == null || c.depth > viewing.depth) viewing = c;
        }
        return viewing;
    }
}
