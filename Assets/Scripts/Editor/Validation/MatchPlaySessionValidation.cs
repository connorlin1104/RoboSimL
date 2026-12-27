using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.OnScreen;
using UnityEngine.UI;
using TMPro;
using static HeadlessPlaySession;
using static PlayRobot;
using Look = PieceHalves.Look;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the lite field: the live score (MatchScoreboard) and the HUD
// that shows it (MatchHud), as the game makes them.
//
// MatchValidation checks the rules, the stack reading, the Toggles and the Midfield in edit mode,
// with everything stepped by hand. This is the half that only a running game shows: the scoreboard
// made by the player's RobotSpawner, the goals read off real colliders and the Toggle's catch running by
// themselves, the player's real robot tagged red, and the numbers reaching the screen.
//
//   - Where the HUD is: the scores a gap left of Reset and right of Camera in the top row, whose three
//     buttons are icons. Laid out for a timed match, the clock centred under Home, Match Load under
//     the clock and the final panel under that; laid out for no timer, Match Load in the clock's
//     place. Either way all of it on no button or on-screen stick and inside the screen on an iPad
//     and on an iPhone 13; it takes no touch, and each panel draws just after the one it stands by
//     (so a popup over the buttons covers it too). No match is on here, so the timed layout is set
//     by hand (MatchHud.Arrange) and the clock and final panel are placed but hidden.
//     MatchClockSessionValidation runs a match.
//   - The match-load counter: in a timed match a gap left of Match Load, level with its middle, smaller than it,
//     on no control and uncovered by the open picker, its numbers fitting. With no match on it is hidden.
//     MatchLoadSupplySessionValidation checks what it counts.
//   - The score as the field changes, every expected number worked out by hand from the manual:
//       at the start                          0 - 0   the two yellow halves showing are nobody's
//       a red/blue pin on RedSouth           5 - 0   its red half shows
//       the North Toggle knocked to blue     5 - 10  north's yellow half is blue's
//       the player's robot into the Midfield 23 - 10  8 for the robot, the central yellow is red's
//       ...and back out                      5 - 10
//     After each change has come to rest, the scoreboard and the HUD must both show it within
//     ShowWithinSeconds: the score is live, not worked out once.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit — see HeadlessPlaySession, the harness under it:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod MatchPlaySessionValidation.RunBatch
//         [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). Gives the
// player the test AI robot's model for the session and puts the selection back. The field scene is
// opened and never saved; the pieces and the robot it moves are the test arranging the field.
[InitializeOnLoad]
public static class MatchPlaySessionValidation
{
    private const string Name = "MatchPlaySessionValidation";
    private const string HomeButtonName = "HomeButton";

    private const float SettleSeconds = 4f;        // a goal takes 3 s to pull its starting pin into place (MatchValidation)
    private const float ArriveSeconds = 8f;        // game time a dropped pin or a knocked Toggle gets to come to rest
    private const float ParkSeconds = 1.5f;        // ...and a robot put down somewhere new
    private const float ShowWithinSeconds = 0.6f;  // from a change at rest to the score and the HUD showing it
    // A hard flick on the Toggle. Its catch stops it one stop on: FieldFeatureValidation measured 45 rad/s as one
    // face (RollerSnap, catchOnArrival). A soft one never leaves the hook's window round its stop.
    private const float KnockRadPerSec = 45f;
    private const float InsideMidfield = 1f;       // how far inside the Midfield's corner the robot is parked
    private const float Parked = 0.2f;             // units a parked robot may settle by

    private static readonly (string name, Vector2 screen)[] Screens =
    {
        ("iPad (2732 x 2048)", new Vector2(2732f, 2048f)),
        ("iPhone 13 (2532 x 1170)", new Vector2(2532f, 1170f)),
    };

    static MatchPlaySessionValidation() => Register(Name, Session, Restore, 300);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        EditorSceneManager.OpenScene(RoboSimPaths.LiteScene, OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "letting the field settle";
        foreach (object _ in Hold(SettleSeconds)) yield return null;

        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        MatchHud hud = board != null ? board.GetComponent<MatchHud>() : null;
        Claim(board != null && board.enabled && board.Layout != null,
            "the player's RobotSpawner made a scoreboard, and it found the field");
        Claim(hud != null && hud.enabled && hud.RedText != null && hud.BlueText != null, "...and the HUD that shows it");
        if (board == null || board.Layout == null || hud == null || hud.RedText == null) yield break;

        Doing = "checking where the HUD is";
        HudPlacement(hud);

        Doing = "reading the field at the start";
        FieldLayout layout = board.Layout;
        FieldLayout.Quadrant north = layout.Quadrants.FirstOrDefault(q => q.Name == "North");
        FieldLayout.Quadrant south = layout.Quadrants.FirstOrDefault(q => q.Name == "South");
        GoalStack central = layout.MidfieldGoal;
        GoalStack northGoal = north?.Goals.FirstOrDefault(g => g.name == "GoalNeutralNorth");
        GoalStack redSouth = south?.Goals.FirstOrDefault(g => g.name == "GoalRedSouth");
        RollerSnap toggle = north?.Toggle;
        RobotSpawner spawner = Object.FindObjectsByType<RobotSpawner>(FindObjectsInactive.Exclude)
            .FirstOrDefault(s => s.SpawnedRobot != null && RobotAlliance.Of(s.SpawnedRobot.transform) == Alliance.Red);
        GameObject robot = spawner != null ? spawner.SpawnedRobot : null;
        Claim(central != null && central.name == "GoalNeutralCentral" && northGoal != null && toggle != null && redSouth != null,
            $"Fixture: the lite field as this test knows it: GoalNeutralCentral in the Midfield ({(central != null ? central.name : "none")}), " +
            $"GoalNeutralNorth and a Toggle in the North quadrant, GoalRedSouth in the South");
        Claim(robot != null && robot.GetComponent<ArticulationBody>() != null,
            $"Fixture: the player's robot is on the field and plays for red ({(robot != null ? robot.name : "none found")})");
        if (central == null || northGoal == null || toggle == null || redSouth == null || robot == null) yield break;

        // The live score on this field never tells a goal scored with another quadrant's Toggle from its
        // own (only the north quadrant has one), so the pairing is checked as it is.
        Claim(board.Goals.Count == 3 && board.Goals.All(g => g.Quadrant < 0
                ? g.Goal == central
                : g.Quadrant < layout.Quadrants.Count && layout.Quadrants[g.Quadrant].Goals.Contains(g.Goal)),
            "The scoreboard scores each of the 3 goals with its own quadrant's owner, the central goal with the Midfield's (" +
            string.Join(", ", board.Goals.Select(g => $"{g.Goal.name}: {(g.Quadrant < 0 ? "Midfield" : layout.Quadrants[g.Quadrant].Name)}")) + ")");

        string centralStart = StackOf(central), northStart = StackOf(northGoal), southStart = StackOf(redSouth);
        Claim(centralStart == "goal > pin Y/Y" && northStart == "goal > pin Y/Y" && southStart == "goal",
            $"Fixture: the goals start as the manual's field has them: central '{centralStart}', north '{northStart}', " +
            $"RedSouth '{southStart}' (expected a yellow pin on each neutral goal and RedSouth empty)");

        foreach (object _ in Expect(board, hud, 0, 0,
            "At the start, 0 - 0: the yellow halves showing on the central and north goals are nobody's (the North " +
            "Toggle is yellow, and no robot is in the Midfield)")) yield return null;

        // ---- A pin on RedSouth ----
        Doing = "scoring a pin on GoalRedSouth";
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).OrderBy(rb => rb.name).FirstOrDefault(rb =>
            rb.name.StartsWith("PinRedBlue") && MatchValidation.IsLoose(rb));
        Claim(pin != null, "Fixture: a loose red/blue pin to score");
        if (pin == null) yield break;
        MatchValidation.Drop(redSouth, pin, Look.Blue, 0.5f);
        float dropped = Time.time;
        while (!redSouth.IsSeated(pin) && Time.time - dropped < ArriveSeconds) yield return null;
        Claim(redSouth.IsSeated(pin) && StackOf(redSouth) == "goal > pin B/R",
            $"Fixture: {pin.name} came to rest on GoalRedSouth blue half down ('{StackOf(redSouth)}', {Time.time - dropped:0.0} s)");
        foreach (object _ in Expect(board, hud, 5, 0,
            "A red/blue pin on RedSouth, blue half down, 5 - 0: the blue half is inside the goal and the red half shows")) yield return null;

        // ---- The North Toggle knocked one stop on ----
        Doing = "knocking the North Toggle";
        Rigidbody toggleBody = toggle.GetComponent<Rigidbody>();
        FieldColour before = ToggleReading.Showing(toggle, -north.Direction);
        toggleBody.angularVelocity = MatchValidation.AxisOf(toggle) * KnockRadPerSec;
        float knocked = Time.time;
        yield return null;
        while (!(toggle.Seated && ToggleReading.Showing(toggle, -north.Direction) != before) && Time.time - knocked < ArriveSeconds)
            yield return null;
        FieldColour after = ToggleReading.Showing(toggle, -north.Direction);
        Claim(before == FieldColour.Yellow && after == FieldColour.Blue && toggle.Seated,
            $"Fixture: the knock turned the North Toggle one stop on, from yellow to blue (MatchValidation's table: Yellow > " +
            $"Blue > Red), and it came to rest (from {before} to {after}, seated {toggle.Seated}, {Time.time - knocked:0.0} s)");
        foreach (object _ in Expect(board, hud, 5, 10,
            "The North Toggle set to blue, 5 - 10: the yellow half showing on the north goal is blue's")) yield return null;

        // ---- The player's robot into the Midfield, and out again ----
        Doing = "parking the player's robot in the Midfield";
        ArticulationBody root = robot.GetComponent<ArticulationBody>();
        Vector3 home = root.transform.position;
        Quaternion homeRotation = root.transform.rotation;
        Bounds solid = SolidBounds(robot);
        // The Midfield is turned 45 degrees: a point is inside when |dx| + |dz| from the centre is at most
        // its half-diagonal. The robot's box comes nearest at its corner toward the centre; slide it
        // straight along X until that corner is InsideMidfield inside, measured along X.
        Vector2 centre = layout.Centre;
        float halfDiagonal = FieldLayout.MidfieldInnerHalfWidth * Mathf.Sqrt(2f);
        float dz = solid.min.z > centre.y ? solid.min.z - centre.y : solid.max.z < centre.y ? centre.y - solid.max.z : 0f;
        float reach = solid.min.x - centre.x + dz;
        Claim(solid.min.x > centre.x && reach > halfDiagonal,
            $"Fixture: the player's robot starts outside the Midfield, on its +X side (x {solid.min.x:0.00} to {solid.max.x:0.00}, " +
            $"z {solid.min.z:0.00} to {solid.max.z:0.00}: its nearest corner is {reach - halfDiagonal:0.00} outside)");
        Vector3 parkAt = home + Vector3.right * (halfDiagonal - InsideMidfield - reach);
        foreach (object _ in Park(root, parkAt, homeRotation)) yield return null;
        float settled = Planar(parkAt, root.transform.position);
        Claim(settled < Parked, $"Fixture: the robot stays where it was parked in the Midfield ({settled:0.000} units off)");
        foreach (object _ in Expect(board, hud, 23, 10,
            "The player's red robot in the Midfield, 23 - 10: 8 for the robot, and the yellow half showing on the central " +
            "goal is now red's (1 robot to 0), 10 more")) yield return null;

        Doing = "taking the robot back out";
        foreach (object _ in Park(root, home, homeRotation)) yield return null;
        foreach (object _ in Expect(board, hud, 5, 10,
            "The robot back where it started, 5 - 10: the Midfield's 8 and the central yellow's 10 are gone again")) yield return null;

        foreach (object _ in LoadPicker(hud, robot, root, home, homeRotation)) yield return null;

        Doing = "timing a look at the field";
        const int looks = 50;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < looks; i++) board.Look();
        watch.Stop();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Note($"one look at the field took {watch.Elapsed.TotalMilliseconds / looks:0.000} ms in the editor and allocated " +
             $"{bytes / looks} bytes (mean of {looks}); it looks every {MatchScoreboard.LookEverySeconds} s");
    }

    // ---- The match-load picker, and the loader dropping what it chose ----

    private static IEnumerable LoadPicker(MatchHud hud, GameObject robot, ArticulationBody root, Vector3 home, Quaternion homeRotation)
    {
        Doing = "choosing a match load";
        MatchLoadPicker picker = hud.Picker;
        Claim(picker != null && picker.Chip != null && picker.Tiles.Length == MatchLoadKind.All.Length,
            $"Fixture: the match-load picker, with a tile for each of the {MatchLoadKind.All.Length} loads");
        if (picker == null || picker.Chip == null) yield break;
        Claim(!picker.IsOpen && picker.ShownKind == 0 && MatchLoadSettings.KindIndex == 0,
            $"The picker starts closed, its button showing the default load, the prefab's stack (open {picker.IsOpen}, showing " +
            $"{picker.ShownKind}, saved {MatchLoadSettings.KindIndex})");

        picker.Chip.onClick.Invoke();
        yield return null;
        // A tile is marked when it alone is filled differently from the rest, which all match.
        Color Fill(int i) => picker.Tiles[i].GetComponent<Image>().color;
        bool Marked(int tile) => Enumerable.Range(0, picker.Tiles.Length).Where(i => i != tile).All(i => Fill(i) != Fill(tile)) &&
                                 Enumerable.Range(0, picker.Tiles.Length).Where(i => i != tile).Select(Fill).Distinct().Count() == 1;
        string MarkedTiles() => string.Join(" ", Enumerable.Range(0, picker.Tiles.Length).Where(Marked));
        Claim(picker.IsOpen && Marked(0), $"Tapping it opens the panel, with the chosen load's tile marked (open {picker.IsOpen}, marked " +
                                          $"'{MarkedTiles()}', wanted 0)");

        int yellowPin = Array.FindIndex(MatchLoadKind.All, k => k.Pieces == MatchLoadPieces.Pin && !k.ColourUp);
        picker.Tiles[yellowPin].onClick.Invoke();
        yield return null;
        Claim(!picker.IsOpen && MatchLoadSettings.KindIndex == yellowPin && picker.ShownKind == yellowPin,
            $"Tapping 'Pin: yellow up' chooses it: the panel closes, the choice is saved and the button shows it (open " +
            $"{picker.IsOpen}, saved {MatchLoadSettings.KindIndex}, showing {picker.ShownKind}, wanted {yellowPin})");
        picker.Chip.onClick.Invoke();
        picker.Chip.onClick.Invoke();
        Claim(!picker.IsOpen && Marked(yellowPin),
            $"...and the button opens and closes the panel, which marks the new choice (marked '{MarkedTiles()}', wanted {yellowPin})");

        // The flip switch (Connor, 12-07): "Pin on bottom" turns the four stacks over, is saved, and leaves
        // the panel open; a pin alone is untouched. A switch half is marked in the chosen tile's colour.
        picker.Chip.onClick.Invoke();
        yield return null;
        int stackTile = Array.FindIndex(MatchLoadKind.All, k => k.Pieces == MatchLoadPieces.Stack);
        Color chosen = Fill(yellowPin), plain = Fill(stackTile);
        Color Half(int i) => picker.Switch[i].GetComponent<Image>().color;
        string Caption(int tile) => picker.Tiles[tile].GetComponentInChildren<TMP_Text>(true).text;
        float Y(int tile, string part) => picker.Tiles[tile].transform.Find("Load")?.Find(part) is RectTransform r ? r.anchoredPosition.y : float.NaN;
        string Drawn(int tile) => $"pin halves at {Y(tile, "PinLower"):0}/{Y(tile, "PinUpper"):0}, cup halves at {Y(tile, "CupLower"):0}/{Y(tile, "CupUpper"):0}";
        Claim(picker.Switch.Length == 2 && !picker.ShownPinBottom && Half(0) == chosen && Half(1) == plain &&
              Caption(stackTile).StartsWith("Pin:") && Y(stackTile, "PinLower") > Y(stackTile, "CupLower"),
            $"The panel has the flip switch, on 'Cup on bottom' to start, and a stack tile shows the pin over the cup ({picker.Switch.Length} " +
            $"halves, pin at the bottom {picker.ShownPinBottom}, caption '{Caption(stackTile).Replace("\n", " / ")}', {Drawn(stackTile)})");
        string pinCaption = Caption(yellowPin);
        picker.Switch[1].onClick.Invoke();
        yield return null;
        Claim(picker.IsOpen && MatchLoadSettings.PinBottom && picker.ShownPinBottom && Half(1) == chosen && Half(0) == plain &&
              Caption(stackTile).StartsWith("Cup:") && Y(stackTile, "PinLower") < Y(stackTile, "CupLower") &&
              Caption(yellowPin) == pinCaption && MatchLoadSettings.KindIndex == yellowPin,
            $"Tapping 'Pin on bottom' flips the stacks, the cup now over the pin, saves it and keeps the panel open; the chosen pin " +
            $"alone is untouched (open {picker.IsOpen}, saved {MatchLoadSettings.PinBottom}, caption " +
            $"'{Caption(stackTile).Replace("\n", " / ")}', {Drawn(stackTile)}, pin tile '{Caption(yellowPin)}')");
        picker.Switch[0].onClick.Invoke();
        yield return null;
        Claim(picker.IsOpen && !MatchLoadSettings.PinBottom && Half(0) == chosen && Caption(stackTile).StartsWith("Pin:") &&
              Y(stackTile, "PinLower") > Y(stackTile, "CupLower"),
            $"...and 'Cup on bottom' turns them back (saved {MatchLoadSettings.PinBottom}, caption '{Caption(stackTile).Replace("\n", " / ")}', " +
            $"{Drawn(stackTile)})");
        foreach (object _ in PressesOutside(picker)) yield return null;
        picker.Close();

        Doing = "match loading at RedSouth";
        MatchLoaderController loader = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
            .FirstOrDefault(l => l.name.EndsWith("RedSouth"));
        Collider tape = Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsInactive.Exclude)
            .Select(t => t.GetComponent<Collider>()).FirstOrDefault(c => c != null && c.enabled);
        Button matchLoad = hud.MatchLoad != null ? hud.MatchLoad.GetComponent<Button>() : null;
        Claim(loader != null && tape != null && matchLoad != null, "Fixture: RedSouth's loader, its tape and the Match Load button");
        if (loader == null || tape == null || matchLoad == null) yield break;
        Keyboard keys = InputSystem.AddDevice<Keyboard>("MatchPlaySessionKeys");
        keys.MakeCurrent();
        var lying = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude));
        foreach (object _ in PressR(keys)) yield return null;
        Rigidbody[] early = NewPieces(lying);
        Claim(!matchLoad.interactable && early.Length == 0,
            $"R does nothing while Match Load is grey, the robot on no loader's tape (Match Load live {matchLoad.interactable}, " +
            $"{early.Length} pieces dropped)");

        Vector3 shift = tape.bounds.center - SolidBounds(robot).center;
        foreach (object _ in Park(root, home + new Vector3(shift.x, 0f, shift.z), homeRotation)) yield return null;
        Claim(loader.CanManualSpawn, $"Fixture: the robot parked on the tape, and the loader ready to drop (robot on the tape {loader.RobotOnTape})");

        var before = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude));
        matchLoad.onClick.Invoke();
        Rigidbody[] dropped = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(b => !before.Contains(b) && GamePiece.IsPiece(b.gameObject)).ToArray();
        string reads = string.Join(", ", dropped.Select(b => PieceHalves.TryRead(b, Vector3.up, out Look lower, out Look upper)
            ? $"{b.name} {lower}/{upper}" : $"{b.name} ?"));
        Claim(dropped.Length == 1 && dropped[0].name.StartsWith("Pin") && reads.EndsWith("Red/Yellow"),
            $"Match Load at RedSouth drops what was chosen, a red/yellow pin alone with its yellow end up (dropped: {reads})");

        // Unity saves a piece's collision mode but not its solver iterations: MinHeightClamp.Awake sets those,
        // on the field's pieces as Play starts and on a match load as it spawns (GamePiece.ApplySolver).
        Rigidbody[] pieces = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(b => GamePiece.IsPiece(b.gameObject) && !b.isKinematic).ToArray();
        Rigidbody unlike = pieces.FirstOrDefault(b => b.collisionDetectionMode != GamePiece.CollisionMode ||
            b.solverIterations != GamePiece.SolverIterations || b.solverVelocityIterations != GamePiece.SolverVelocityIterations);
        Claim(dropped.Length == 1 && pieces.Contains(dropped[0]) && unlike == null,
            $"Every loose piece in Play, the match load included, runs {GamePiece.CollisionMode} with {GamePiece.SolverIterations}/" +
            $"{GamePiece.SolverVelocityIterations} solver iterations ({pieces.Length} pieces" +
            (unlike != null ? $"; {unlike.name} runs {unlike.collisionDetectionMode}, {unlike.solverIterations}/{unlike.solverVelocityIterations})" : ")"));

        // R is Match Load (Connor, 12-26). The load just dropped is taken away, so the loader is ready again.
        Doing = "pressing R at RedSouth";
        foreach (Rigidbody b in dropped) Object.Destroy(b.transform.root.gameObject);
        foreach (object _ in Frames(InputFrames)) yield return null;
        bool ready = matchLoad.interactable;
        lying = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude));
        foreach (object _ in PressR(keys)) yield return null;
        Rigidbody[] byKey = NewPieces(lying);
        string keyReads = string.Join(", ", byKey.Select(b => PieceHalves.TryRead(b, Vector3.up, out Look lower, out Look upper)
            ? $"{b.name} {lower}/{upper}" : $"{b.name} ?"));
        Claim(ready && byKey.Length == 1 && byKey[0].name.StartsWith("Pin") && keyReads.EndsWith("Red/Yellow"),
            $"Pressing R at the ready loader drops the chosen load, as tapping Match Load does (Match Load live before {ready}; " +
            $"dropped: {keyReads})");
        InputSystem.RemoveDevice(keys);

        foreach (object _ in Park(root, home, homeRotation)) yield return null;
    }

    // ---- Presses outside the picker; R (Connor, 12-26) ----

    private const int InputFrames = 5;   // editor updates for a queued press or release to reach the game

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    private static Rigidbody[] NewPieces(HashSet<Rigidbody> before) =>
        Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).Where(b => !before.Contains(b) && GamePiece.IsPiece(b.gameObject)).ToArray();

    private static IEnumerable PressR(Keyboard keys)
    {
        InputSystem.QueueStateEvent(keys, new KeyboardState(Key.R));
        foreach (object _ in Frames(InputFrames)) yield return null;
        InputSystem.QueueStateEvent(keys, new KeyboardState());
        foreach (object _ in Frames(InputFrames)) yield return null;
    }

    // A left-button press at `at`, held InputFrames; `held` reads the game while it is down. Then let go.
    private static IEnumerable Click(Mouse mouse, Vector2 at, Action held)
    {
        InputSystem.QueueStateEvent(mouse, new MouseState { position = at }.WithButton(MouseButton.Left));
        foreach (object _ in Frames(InputFrames)) yield return null;
        held();
        InputSystem.QueueStateEvent(mouse, new MouseState { position = at });
        foreach (object _ in Frames(InputFrames)) yield return null;
    }

    // With the panel open: a press on its title leaves it open; one on its button does not close it as it
    // comes down (the button's click does that); one on the field view closes it, by mouse and by finger.
    private static IEnumerable PressesOutside(MatchLoadPicker picker)
    {
        Doing = "pressing in and outside the match-load picker";
        Mouse mouse = InputSystem.AddDevice<Mouse>("MatchPlaySessionMouse");
        Touchscreen screen = InputSystem.AddDevice<Touchscreen>("MatchPlaySessionTouch");
        mouse.MakeCurrent();
        Canvas root = picker.GetComponentInParent<Canvas>().rootCanvas;
        Camera eye = root.renderMode == RenderMode.ScreenSpaceOverlay ? null : root.worldCamera;
        RectTransform panel = picker.Choices, chip = (RectTransform)picker.Chip.transform;
        Vector2 OnScreen(RectTransform rect, Vector2 local) => RectTransformUtility.WorldToScreenPoint(eye, rect.TransformPoint(local));
        Vector2 title = OnScreen(panel, new Vector2(panel.rect.xMin + MatchLoadPicker.Padding + 20f,
                                                    panel.rect.yMax - MatchLoadPicker.Padding - MatchLoadPicker.TitleHeight / 2f));
        Vector2 button = OnScreen(chip, chip.rect.center);
        Vector2? field = NoUiAt();
        Claim(picker.IsOpen && field.HasValue && UiAt(title) == panel.gameObject && UiAt(button) != null,
            $"Fixture: the panel open; a point on its title hits the panel, one on its button hits the button, and a point on " +
            $"the field view has no UI ({Screen.width}x{Screen.height}; title {title} hits {UiAt(title)?.name}, button {button} hits " +
            $"{UiAt(button)?.name}, field {field})");
        if (!picker.IsOpen || !field.HasValue)
        {
            InputSystem.RemoveDevice(mouse);
            InputSystem.RemoveDevice(screen);
            yield break;
        }

        bool open = false;
        foreach (object _ in Click(mouse, title, () => open = picker.IsOpen)) yield return null;
        Claim(open && picker.IsOpen, $"A press on the panel's title leaves it open (open while pressed {open}, after {picker.IsOpen})");

        // The press reaches the button through the event system, as on the field screen: its click on letting go closes the panel.
        foreach (object _ in Click(mouse, button, () => open = picker.IsOpen)) yield return null;
        Claim(open && !picker.IsOpen, $"A press on its button is left to the button: still open while pressed, then its click closes " +
                                      $"it (closing it on the press as well would let that click open it again; open while pressed " +
                                      $"{open}, after {picker.IsOpen})");

        picker.Open();
        foreach (object _ in Click(mouse, field.Value, () => open = picker.IsOpen)) yield return null;
        Claim(!open && !picker.IsOpen, $"A mouse press on the field view, outside the panel and its button, closes it (at {field.Value}; " +
                                       $"open while pressed {open})");

        picker.Open();
        InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Began, position = field.Value });
        foreach (object _ in Frames(InputFrames)) yield return null;
        open = picker.IsOpen;
        InputSystem.QueueStateEvent(screen, new TouchState { touchId = 1, phase = UnityEngine.InputSystem.TouchPhase.Ended, position = field.Value });
        foreach (object _ in Frames(InputFrames)) yield return null;
        Claim(!open, $"...and so does a finger coming down there (open while touched {open})");

        InputSystem.RemoveDevice(mouse);
        InputSystem.RemoveDevice(screen);
    }

    // The top UI object under a screen point, as the event system sees it; null if none.
    private static GameObject UiAt(Vector2 at)
    {
        EventSystem events = EventSystem.current;
        if (events == null) return null;
        var hits = new List<RaycastResult>();
        events.RaycastAll(new PointerEventData(events) { position = at }, hits);
        return hits.Count > 0 ? hits[0].gameObject : null;
    }

    // A point on the field view with no UI under it, from a grid over the screen.
    private static Vector2? NoUiAt()
    {
        if (EventSystem.current == null) return null;
        for (int y = 5; y >= 1; y--)
            for (int x = 1; x < 10; x++)
            {
                var at = new Vector2(Screen.width * x / 10f, Screen.height * y / 10f);
                if (UiAt(at) == null) return at;
            }
        return null;
    }

    // Waits up to ShowWithinSeconds for the scoreboard AND the HUD to show red - blue, then says so.
    private static IEnumerable Expect(MatchScoreboard board, MatchHud hud, int red, int blue, string what)
    {
        float from = Time.time;
        while (!(board.Red == red && board.Blue == blue && Shows(hud.RedText.text, "RED", red) && Shows(hud.BlueText.text, "BLUE", blue))
               && Time.time - from < ShowWithinSeconds)
            yield return null;
        Claim(board.Red == red && board.Blue == blue,
            $"{what}. Scoreboard: red {board.Red}, blue {board.Blue}; Midfield robots red {board.RedRobotsInMidfield}, " +
            $"blue {board.BlueRobotsInMidfield}; {string.Join(", ", board.Goals.Select(g => $"{g.Goal.name} {g.Score.Red}/{g.Score.Blue}"))}");
        Claim(Shows(hud.RedText.text, "RED", red) && Shows(hud.BlueText.text, "BLUE", blue),
            $"...and the HUD shows it within {ShowWithinSeconds} s (red panel '{hud.RedText.text}', blue panel " +
            $"'{hud.BlueText.text}', after {Time.time - from:0.00} s)");
    }

    private static bool Shows(string text, string alliance, int points)
    {
        Match number = Regex.Match(text ?? string.Empty, @"(\d+)\s*$");
        return text != null && text.Contains(alliance) && number.Success && int.Parse(number.Groups[1].Value) == points;
    }

    private static string StackOf(GoalStack goal)
    {
        var stack = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, stack);
        return MatchValidation.Describe(stack);
    }

    // Moves the robot whole (an articulation root moves only by TeleportRoot) and waits for it to settle.
    private static IEnumerable Park(ArticulationBody root, Vector3 at, Quaternion rotation)
    {
        root.TeleportRoot(at, rotation);
        root.linearVelocity = Vector3.zero;
        root.angularVelocity = Vector3.zero;
        foreach (object _ in Hold(ParkSeconds)) yield return null;
    }

    // ---- Where the HUD is ----

    private static void HudPlacement(MatchHud hud)
    {
        RectTransform reset = GameObject.Find(MatchHud.ResetButtonName)?.transform as RectTransform;
        RectTransform home = GameObject.Find(HomeButtonName)?.transform as RectTransform;
        RectTransform camera = GameObject.Find(MatchHud.CameraButtonName)?.transform as RectTransform;
        Canvas canvas = hud.RedPanel.GetComponentInParent<Canvas>()?.rootCanvas;
        CanvasScaler scaler = canvas != null ? canvas.GetComponent<CanvasScaler>() : null;
        bool scales = scaler != null && scaler.uiScaleMode == CanvasScaler.ScaleMode.ScaleWithScreenSize &&
                      scaler.screenMatchMode == CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        Claim(reset != null && home != null && camera != null && hud.MatchLoad != null && hud.Picker != null && scales,
            "Fixture: the field has its Reset, Home, Camera and Match Load buttons and the match-load picker, on a Canvas that " +
            "scales with the screen (width and height matched)");
        if (reset == null || home == null || camera == null || hud.MatchLoad == null || hud.Picker == null || !scales) return;
        var picker = (RectTransform)hud.Picker.transform;
        Transform choices = hud.Picker.Choices;
        var canvasRect = (RectTransform)canvas.transform;
        Rect On(RectTransform rect) => RectOn(rect, canvasRect, scaler.referenceResolution);

        // The row: the two scores either side of the three icon buttons.
        Rect redOn = On(hud.RedPanel), resetOn = On(reset), homeOn = On(home), cameraOn = On(camera), blueOn = On(hud.BluePanel);
        Claim(Near(resetOn.xMin - redOn.xMax, MatchHud.Gap) && Near(redOn.yMin, resetOn.yMin) && Near(redOn.yMax, resetOn.yMax) &&
              Near(redOn.width, MatchHud.ScoreSize.x),
            $"The red score is {MatchHud.Gap} left of Reset, in its row, {MatchHud.ScoreSize.x} wide (red {Show(redOn)}, Reset {Show(resetOn)})");
        Claim(Near(blueOn.xMin - cameraOn.xMax, MatchHud.Gap) && Near(blueOn.yMin, cameraOn.yMin) && Near(blueOn.yMax, cameraOn.yMax) &&
              Near(blueOn.width, MatchHud.ScoreSize.x),
            $"The blue score is {MatchHud.Gap} right of Camera, in its row, {MatchHud.ScoreSize.x} wide (blue {Show(blueOn)}, Camera {Show(cameraOn)})");
        RectTransform[] icons = { reset, home, camera };
        Claim(icons.All(b => b.GetComponentInChildren<TMP_Text>(true) == null && b.Find("Icon")?.GetComponent<Image>()?.sprite != null),
            "Reset, Home and Camera are icons: no words on them, a picture in the middle (" +
            string.Join(", ", icons.Select(b => $"{b.name}: '{b.GetComponentInChildren<TMP_Text>(true)?.text}', icon " +
                                                 $"{(b.Find("Icon")?.GetComponent<Image>()?.sprite != null ? "yes" : "no")}")) + ")");

        // A timed match: the clock under Home, Match Load under the clock, the final panel under that.
        hud.Arrange(true);
        Rect clockOn = On(hud.ClockPanel), loadOn = On(hud.MatchLoad), finalOn = On(hud.FinalPanel);
        Claim(Near(homeOn.yMin - clockOn.yMax, MatchHud.Gap) && Near(clockOn.center.x, homeOn.center.x) &&
              Near(clockOn.width, MatchHud.ClockSize.x) && Near(clockOn.height, MatchHud.ClockSize.y),
            $"With the timer on, the clock is centred {MatchHud.Gap} under Home (clock {Show(clockOn)}, Home {Show(homeOn)})");
        Claim(Near(clockOn.yMin - loadOn.yMax, MatchHud.Gap) && Near(loadOn.center.x, homeOn.center.x),
            $"...Match Load is centred {MatchHud.Gap} under the clock (Match Load {Show(loadOn)})");
        Claim(Near(loadOn.yMin - finalOn.yMax, MatchHud.Gap) && Near(finalOn.center.x, homeOn.center.x),
            $"...and the final panel is centred {MatchHud.Gap} under Match Load (final {Show(finalOn)})");
        Rect pickerOn = On(picker);
        Claim(Near(pickerOn.xMin - loadOn.xMax, MatchHud.Gap) && Near(pickerOn.yMin, loadOn.yMin) && Near(pickerOn.yMax, loadOn.yMax),
            $"...the match-load picker is {MatchHud.Gap} right of Match Load, in its line (picker {Show(pickerOn)})");
        Rect counterOn = hud.LoadCounter != null ? On(hud.LoadCounter) : default;
        Claim(hud.LoadCounter != null && Near(loadOn.xMin - counterOn.xMax, MatchHud.Gap) && Near(counterOn.center.y, loadOn.center.y) &&
              Near(counterOn.width, MatchHud.CounterSize.x) && Near(counterOn.height, MatchHud.CounterSize.y) &&
              counterOn.height < loadOn.height,
            $"...the match-load counter is {MatchHud.Gap} left of Match Load, level with its middle, {MatchHud.CounterSize.x} by " +
            $"{MatchHud.CounterSize.y}, lower than the button (counter {Show(counterOn)}, Match Load {Show(loadOn)})");
        if (hud.LoadCounter == null) return;
        Clashes(canvas, canvasRect, scaler, "timer on", choices, hud.RedPanel, hud.BluePanel, hud.ClockPanel, hud.FinalPanel, hud.LoadCounter);
        hud.Picker.Open();
        Rect choicesOn = On(hud.Picker.Choices);
        Claim(Near(loadOn.yMin - choicesOn.yMax, MatchHud.Gap) && Near(choicesOn.center.x, loadOn.center.x),
            $"...and the picker's panel opens centred on Match Load, {MatchHud.Gap} under its line (panel {Show(choicesOn)})");
        Claim(!choicesOn.Overlaps(counterOn), $"...leaving the counter uncovered (counter {Show(counterOn)}, panel {Show(choicesOn)})");
        Clashes(canvas, canvasRect, scaler, "timer on and the picker open", choices, hud.Picker.Choices);
        hud.Picker.Close();

        // No timer: no clock, and Match Load in its place.
        hud.Arrange(false);
        Rect loadOff = On(hud.MatchLoad);
        Claim(!hud.ClockPanel.gameObject.activeSelf && Near(loadOff.yMax, clockOn.yMax) && Near(loadOff.center.x, clockOn.center.x),
            $"With the timer off the clock is hidden and Match Load is in its place (Match Load {Show(loadOff)}, the clock's place " +
            $"{Show(clockOn)})");
        Rect pickerOff = On(picker);
        Claim(Near(pickerOff.xMin - loadOff.xMax, MatchHud.Gap) && Near(pickerOff.yMin, loadOff.yMin) && Near(pickerOff.yMax, loadOff.yMax),
            $"...and the picker is still {MatchHud.Gap} right of Match Load, in its line (picker {Show(pickerOff)})");
        Clashes(canvas, canvasRect, scaler, "timer off", choices, hud.RedPanel, hud.BluePanel);
        hud.Picker.Open();
        Clashes(canvas, canvasRect, scaler, "timer off and the picker open", choices, hud.Picker.Choices);
        hud.Picker.Close();

        // The pause's countdown: in the middle of the screen, on nothing a finger is meant for.
        Rect countdownOn = On(hud.CountdownPanel);
        Vector2 middle = scaler.referenceResolution / 2f;
        Claim(Near(countdownOn.center.x, middle.x) && Near(countdownOn.center.y, middle.y) &&
              Near(countdownOn.width, MatchHud.CountdownSize.x) && Near(countdownOn.height, MatchHud.CountdownSize.y),
            $"The pause's countdown is {MatchHud.CountdownSize.x} by {MatchHud.CountdownSize.y}, in the middle of the screen " +
            $"(countdown {Show(countdownOn)}, the middle {middle.x:0}, {middle.y:0})");
        Clashes(canvas, canvasRect, scaler, "pause", choices, hud.CountdownPanel);

        // Their words fit: the clock's longest reading, in autonomous, and the countdown's.
        TMP_Text clockText = hud.ClockText, countdownText = hud.CountdownText;
        string autoLabel = MatchHud.ClockLabel(MatchClock.Phase.Autonomous, MatchTimerSettings.AutonomousSeconds, MatchTimerSettings.DriverSeconds);
        Vector2 autoNeeds = clockText.GetPreferredValues(autoLabel);
        Vector2 countdownNeeds = countdownText.GetPreferredValues(MatchHud.CountdownLabel(MatchTimerSettings.PauseSeconds));
        Claim(autoNeeds.x <= MatchHud.ClockSize.x - 2f * TextInset && autoNeeds.y <= MatchHud.ClockSize.y &&
              countdownNeeds.x <= MatchHud.CountdownSize.x - 2f * TextInset && countdownNeeds.y <= MatchHud.CountdownSize.y,
            $"The words fit their panels, {TextInset} in from each side: '{autoLabel}' needs {autoNeeds.x:0} by {autoNeeds.y:0} of the " +
            $"clock's {MatchHud.ClockSize.x} by {MatchHud.ClockSize.y}, the countdown {countdownNeeds.x:0} by {countdownNeeds.y:0} of " +
            $"{MatchHud.CountdownSize.x} by {MatchHud.CountdownSize.y}");
        // The counter's widest number, the 10 of a full supply, in the room each half leaves it.
        string most = MatchLoadSupply.MatchPins.ToString();
        Vector2 numberNeeds = hud.PinsLeftText.GetPreferredValues(most);
        float numberRoom = hud.PinsLeftText.rectTransform.rect.width;
        Claim(numberNeeds.x <= numberRoom && numberNeeds.y <= MatchHud.CounterSize.y &&
              Near(numberRoom, MatchHud.CounterSize.x / 2f - MatchHud.CounterNumberAt),
            $"...and the counter's '{most}' needs {numberNeeds.x:0} by {numberNeeds.y:0} of the {numberRoom:0} by {MatchHud.CounterSize.y} " +
            "beside each drawing");

        RectTransform[] panels = { hud.RedPanel, hud.BluePanel, hud.ClockPanel, hud.FinalPanel, hud.CountdownPanel, hud.LoadCounter };
        Graphic[] graphics = panels.SelectMany(p => p.GetComponentsInChildren<Graphic>(true)).ToArray();
        Claim(graphics.Length >= 10 && graphics.All(g => !g.raycastTarget),
            $"Nothing on the scores, the clock, the final panel, the countdown or the counter takes a touch ({graphics.Count(g => g.raycastTarget)} of " +
            $"{graphics.Length} graphics would)");
        Claim(hud.RedPanel.GetSiblingIndex() == reset.GetSiblingIndex() + 1 && hud.BluePanel.GetSiblingIndex() == camera.GetSiblingIndex() + 1 &&
              hud.ClockPanel.GetSiblingIndex() == hud.BluePanel.GetSiblingIndex() + 1 &&
              hud.FinalPanel.GetSiblingIndex() == hud.ClockPanel.GetSiblingIndex() + 1 &&
              hud.CountdownPanel.GetSiblingIndex() == hud.FinalPanel.GetSiblingIndex() + 1 &&
              hud.LoadCounter.GetSiblingIndex() == hud.MatchLoad.GetSiblingIndex() + 1 &&
              panels.All(p => p.parent == reset.parent) && camera.parent == reset.parent,
            "Each score is drawn just after its button, the clock just after the blue score, the final panel just after the " +
            "clock, the countdown just after that and the counter just after Match Load, so whatever covers the buttons covers them too");
        Claim(!hud.LoadCounter.gameObject.activeSelf,
            "With no match on (free driving: no limit on match loads) the counter is hidden");
    }

    // Whether any of `panels` is off the screen or on a button or stick, on each of Screens. The picker's
    // panel (`popup`) opens over the field where the final panel goes and is closed when that comes up,
    // so its own tiles are not counted as buttons to keep clear of; the panel itself is checked as one of
    // `panels`, against everything else.
    private static void Clashes(Canvas canvas, RectTransform canvasRect, CanvasScaler scaler, string when, Transform popup,
        params RectTransform[] panels)
    {
        // Everything on the screen a finger can be meant for: the buttons, and the sticks.
        RectTransform[] controls = canvas.GetComponentsInChildren<Selectable>(true).Select(c => (RectTransform)c.transform)
            .Concat(canvas.GetComponentsInChildren<OnScreenControl>(true).Select(c => (RectTransform)c.transform))
            .Where(c => popup == null || !c.IsChildOf(popup))
            .Distinct().ToArray();
        foreach ((string name, Vector2 screen) in Screens)
        {
            float logWidth = Mathf.Log(screen.x / scaler.referenceResolution.x, 2f);
            float logHeight = Mathf.Log(screen.y / scaler.referenceResolution.y, 2f);
            Vector2 size = screen / Mathf.Pow(2f, Mathf.Lerp(logWidth, logHeight, scaler.matchWidthOrHeight));
            var whole = new Rect(Vector2.zero, size);
            var clashes = new List<string>();
            foreach (RectTransform panel in panels)
            {
                Rect on = RectOn(panel, canvasRect, size);
                if (!(whole.Contains(on.min) && whole.Contains(on.max))) clashes.Add($"{panel.name} off the screen at {Show(on)}");
                foreach (RectTransform control in controls)
                {
                    Rect other = RectOn(control, canvasRect, size);
                    if (on.Overlaps(other)) clashes.Add($"{panel.name} on {control.name} ({Show(on)} / {Show(other)})");
                }
            }
            Claim(clashes.Count == 0,
                $"With the {when}, on an {name} screen ({size.x:0} x {size.y:0} on the Canvas), {string.Join(", ", panels.Select(p => p.name))} " +
                $"are inside the screen and on none of its {controls.Length} buttons and sticks" +
                (clashes.Count > 0 ? ": " + string.Join("; ", clashes) : string.Empty));
        }
    }

    // Where `rect` is on a Canvas of `canvasSize`, from its anchors and offsets up through its parents,
    // without the Canvas having to be that size now.
    private static Rect RectOn(RectTransform rect, RectTransform canvas, Vector2 canvasSize)
    {
        if (rect == canvas || rect.parent == null) return new Rect(Vector2.zero, canvasSize);
        Rect parent = RectOn((RectTransform)rect.parent, canvas, canvasSize);
        Vector2 min = parent.min + Vector2.Scale(parent.size, rect.anchorMin) + rect.offsetMin;
        Vector2 max = parent.min + Vector2.Scale(parent.size, rect.anchorMax) + rect.offsetMax;
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private static bool Near(float a, float b) => Mathf.Abs(a - b) < 0.5f;

    private const float TextInset = 8f;   // canvas units of room a panel's words leave at each side

    private static string Show(Rect r) => $"x {r.xMin:0} to {r.xMax:0}, y {r.yMin:0} to {r.yMax:0}";
}
