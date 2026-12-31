using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Look = PieceHalves.Look;

// Checks the match scoring against the game manual (VEX V5 2026-27 "Override", v2.1).
//
// Rules:  MatchRules' arithmetic on hand-built stacks, no scene. Each case is a stack the manual
//         describes, and the expected points are worked out by hand from the manual's wording,
//         never by calling the rules again. The first case IS the manual's own table (the figure
//         under SC5): 3 red, 1 blue and 3 yellow halves Scored in one quadrant, worth 15 / 5 with
//         its Toggle yellow, 15 / 35 with it blue, 45 / 5 with it red.
// Pieces: every piece on both fields and in the match-load prefabs, read by PieceHalves off its
//         materials, must match what its NAME says (PinRedYellow3 = a red and a yellow half; a cup
//         = one opaque, one clear). The full field's starting pieces must match the manual's list:
//         24 cups grey side up and 12 clear side up; pins 4 red/blue, 8 red/yellow, 8 blue/yellow,
//         17 yellow/yellow.
// Goals:  on the full field, each goal reads as the manual's starting field (one yellow/yellow pin
//         on each neutral goal, alliance goals empty) straight away, with no wait for anything to
//         settle. Then two real columns are built, a cup and a red/blue pin each, stood up which way
//         round this file chooses — so which half reads as lower is checked against how the pieces
//         were really put down — and a piece falling through its place must not be counted.
// Layout: (MatchValidation.Layout.cs) which goals and Toggle each quadrant holds, on both fields,
//         and the Midfield's size measured again off the white tape.
// Toggles: (MatchValidation.Toggles.cs) each Toggle's colour on each of its stops, when it counts
//         as set (SC4), and how many robots of each alliance are in the Midfield (SC6).
// Skills: (MatchValidation.Skills.cs) Skills' one total and who owns yellow in it, worked by hand, and
//         the full field made ready for Skills: no pin on any goal, no AI robot.
//
// The result lists every case, so it can be read against the manual. A stack is written bottom
// first; a pin as lower/upper colour (B/R = blue half down, red half up); a cup by which way its
// opaque half faces. Opens the field scenes but never saves them.
//
// Usage: Tools > RoboSim > Validate > Validate Match Scoring.
// Batch: -executeMethod MatchValidation.RunBatchValidate (editor closed).
public static partial class MatchValidation
{
    private const string Title = "Validate Match Scoring";

    [MenuItem("Tools/RoboSim/Validate/Validate Match Scoring", false, 67)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Rules(checks, table);
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            Pieces(checks, table);
            Layout(checks, table);
            Toggles(checks, table);
            Goals(checks, table);
            Skills(checks, table);
        }
        finally
        {
            Physics.simulationMode = SimulationMode.FixedUpdate;
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return checks.Report(Title, table.ToString());
    }

    private const FieldColour Y = FieldColour.Yellow, R = FieldColour.Red, B = FieldColour.Blue;
    private static StackPiece Pin(FieldColour lower, FieldColour upper) => StackPiece.Pin(lower, upper);
    private static StackPiece OpaqueDown => StackPiece.Cup(opaqueBelow: true);
    private static StackPiece OpaqueUp => StackPiece.Cup(opaqueBelow: false);

    // ---- Rules ---------------------------------------------------------------------------------

    private static void Rules(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nRules (stacks bottom first):");

        // The manual's table. Two goals in one quadrant.
        //   Goal A: B/R, opaque-up cup, Y/R, opaque-up cup, Y/R, opaque-down cup, B/R.
        //     Visible: R (under a clear half), R, B (over a clear half), R (on top) = 3 red, 1 blue.
        //     Hidden: B in the goal; Y and Y in the opaque upper halves; the 3rd pin's R under the
        //     opaque-down cup.
        //   Goal B: Y/Y, opaque-up cup, B/Y, opaque-up cup, R/Y.
        //     Visible: the three upper yellows. Hidden: Y in the goal, B and R in opaque halves.
        var goalA = new List<StackPiece> { Pin(B, R), OpaqueUp, Pin(Y, R), OpaqueUp, Pin(Y, R), OpaqueDown, Pin(B, R) };
        var goalB = new List<StackPiece> { Pin(Y, Y), OpaqueUp, Pin(B, Y), OpaqueUp, Pin(R, Y) };
        Quadrant(checks, table, "Toggle yellow", goalA, goalB, Y, 15, 5);
        Quadrant(checks, table, "Toggle blue", goalA, goalB, B, 15, 35);
        Quadrant(checks, table, "Toggle red", goalA, goalB, R, 45, 5);

        // SC3: the bottom pin's lower half is in the goal, so it never scores.
        Goal(checks, table, "bottom half is in the goal", new List<StackPiece> { Pin(R, B) }, Alliance.None, 0, 5, placed: 1);

        // SC3: an opaque half hides the pin half inside it; a clear half does not.
        Goal(checks, table, "opaque half down hides the pin below",
            new List<StackPiece> { Pin(Y, R), OpaqueDown }, Alliance.None, 0, 0, placed: 2);
        Goal(checks, table, "clear half down shows the pin below",
            new List<StackPiece> { Pin(Y, R), OpaqueUp }, Alliance.None, 5, 0, placed: 2);
        Goal(checks, table, "opaque half up hides the pin above",
            new List<StackPiece> { Pin(Y, B), OpaqueUp, Pin(R, B) }, Alliance.None, 0, 10, placed: 3);
        Goal(checks, table, "clear half up shows the pin above",
            new List<StackPiece> { Pin(Y, B), OpaqueDown, Pin(R, B) }, Alliance.None, 5, 5, placed: 3);

        // SC2: one pin half per goal or cup half, so a pin standing on a pin is not Placed.
        Goal(checks, table, "pin on a pin: the top one is not Placed",
            new List<StackPiece> { Pin(Y, R), Pin(R, R) }, Alliance.None, 5, 0, placed: 1);
        // SC2: a cup is Placed only on a Placed pin, so on an empty goal nothing counts.
        Goal(checks, table, "cup on an empty goal: nothing is Placed",
            new List<StackPiece> { OpaqueUp, Pin(R, R) }, Alliance.None, 0, 0, placed: 0);
        // ...and a cup on a cup is not on a pin: it and everything above it are cut off.
        Goal(checks, table, "cup on a cup: cut off from there up",
            new List<StackPiece> { Pin(Y, R), OpaqueUp, OpaqueUp, Pin(B, B) }, Alliance.None, 5, 0, placed: 2);
        Goal(checks, table, "empty goal", new List<StackPiece>(), Alliance.None, 0, 0, placed: 0);

        // SC5: yellow scores 10, and only for its owner.
        var yellowTop = new List<StackPiece> { Pin(Y, Y) };
        Goal(checks, table, "yellow, owned by red", yellowTop, Alliance.Red, 10, 0, placed: 1);
        Goal(checks, table, "yellow, owned by blue", yellowTop, Alliance.Blue, 0, 10, placed: 1);
        GoalScore unowned = Goal(checks, table, "yellow, owned by nobody", yellowTop, Alliance.None, 0, 0, placed: 1);
        checks.That(unowned.YellowHalves == 1,
            $"An unowned yellow half should still be counted as Scored (1 at stake), got {unowned.YellowHalves}.");

        // SC5b: the Midfield goal's yellow goes to the alliance with MORE robots there; a tie owns it for nobody.
        Owner(checks, table, "Midfield 2 red v 1 blue", MidfieldOwner(2, 1), Alliance.Red);
        Owner(checks, table, "Midfield 1 red v 2 blue", MidfieldOwner(1, 2), Alliance.Blue);
        Owner(checks, table, "Midfield 1 red v 0 blue", MidfieldOwner(1, 0), Alliance.Red);
        Owner(checks, table, "Midfield 2 v 2 (tie)", MidfieldOwner(2, 2), Alliance.None);
        Owner(checks, table, "Midfield 0 v 0", MidfieldOwner(0, 0), Alliance.None);

        // SC6: 8 for each robot ending in the Midfield.
        checks.That(MidfieldPoints(2) == 16, $"Two robots in the Midfield should be 16 points, got {MidfieldPoints(2)}.");
        checks.That(MidfieldPoints(0) == 0, $"No robots in the Midfield should be 0 points, got {MidfieldPoints(0)}.");

        // The Autonomous Bonus (Connor 12-31): 12 to the higher score, 6 each on a tie, 0 - 0 too.
        foreach ((int red, int blue, int redGets, int blueGets) in new[] { (30, 20, 12, 0), (15, 20, 0, 12), (15, 15, 6, 6), (0, 0, 6, 6) })
        {
            AutonomousBonus(red, blue, out int r, out int b);
            checks.That(r == redGets && b == blueGets,
                $"An autonomous period ending {red} - {blue} should give a bonus of {redGets} and {blueGets}, got {r} and {b}.");
        }
        table.Append($"\n  Midfield robots: 2 -> {MidfieldPoints(2)} points");
    }

    // ---- Pieces --------------------------------------------------------------------------------

    private static void Pieces(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nPieces (halves read off their materials, checked against each piece's name):");
        foreach (string scene in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
            var pins = new SortedDictionary<string, int>();
            int greyUp = 0, clearUp = 0;
            foreach (Rigidbody piece in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude))
            {
                if (!GamePiece.IsPiece(piece.gameObject)) continue;
                if (!HalvesMatchName(checks, scene, piece, out Look upper)) continue;
                if (piece.name.StartsWith("Cup")) { if (upper == Look.Opaque) greyUp++; else clearUp++; }
                else
                {
                    string kind = piece.name.Substring(3).TrimEnd("0123456789".ToCharArray());
                    pins[kind] = pins.TryGetValue(kind, out int n) ? n + 1 : 1;
                }
            }
            string pinText = string.Join(", ", pins.Select(p => $"{p.Value} {p.Key}"));
            table.Append($"\n  {System.IO.Path.GetFileNameWithoutExtension(scene)}: cups {greyUp} grey side up, " +
                         $"{clearUp} clear side up; pins {pinText}");
            if (scene != RoboSimPaths.MainScene) continue;

            // The manual's starting field (Section 2, Field Overview).
            checks.That(greyUp == 24 && clearUp == 12,
                $"The full field starts with {greyUp} cups grey side up and {clearUp} clear side up; the manual says 24 and 12.");
            var manual = new Dictionary<string, int> { { "RedBlue", 4 }, { "RedYellow", 8 }, { "BlueYellow", 8 }, { "YellowYellow", 17 } };
            foreach (var kind in manual)
            {
                int got = pins.TryGetValue(kind.Key, out int n) ? n : 0;
                checks.That(got == kind.Value, $"The full field starts with {got} {kind.Key} pins; the manual says {kind.Value}.");
            }
            checks.That(pins.Keys.All(manual.ContainsKey), $"The full field has a pin kind the manual does not list ({pinText}).");
        }

        // The match loads: each prefab is a cup and a pin, the pin red/yellow or blue/yellow.
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/Models/MatchLoadPreFabs" }))
        {
            GameObject made = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)));
            int read = 0;
            foreach (Rigidbody piece in made.GetComponentsInChildren<Rigidbody>())
                if (GamePiece.IsPiece(piece.gameObject) && HalvesMatchName(checks, "a match-load prefab", piece, out _)) read++;
            checks.That(read == 2, $"Match-load prefab {made.name} should hold a cup and a pin that both read, found {read}.");
            Object.DestroyImmediate(made);
        }
    }

    // What the NAME says the halves are, against what PieceHalves reads off the materials. A cup is one
    // opaque and one clear half. A pin's name spells its two colours (PinRedYellow3); a match-load pin
    // names only its alliance colour (PinRedPreFab), and its other half is yellow (manual: match-load
    // pins are red/yellow and blue/yellow).
    private static bool HalvesMatchName(ValidationUtil.Checks checks, string where, Rigidbody piece, out Look upper)
    {
        bool read = PieceHalves.TryRead(piece, Vector3.up, out Look lower, out upper);
        checks.That(read, $"{where}: {piece.name} does not read as two known halves (each half's material must be " +
                          "one of the field FBX's red / blue / yellow / dark grey, or the cup's clear Glazing).");
        if (!read) return false;

        var named = new List<Look>();
        if (piece.name.StartsWith("Cup")) named.AddRange(new[] { Look.Opaque, Look.Clear });
        else
        {
            for (int i = 3; i < piece.name.Length; i++)
            {
                string rest = piece.name.Substring(i);
                if (rest.StartsWith("Red")) named.Add(Look.Red);
                else if (rest.StartsWith("Blue")) named.Add(Look.Blue);
                else if (rest.StartsWith("Yellow")) named.Add(Look.Yellow);
            }
            if (named.Count == 1) named.Add(Look.Yellow);
        }
        var halves = new List<Look> { lower, upper };
        bool same = named.Count == 2 && named.OrderBy(l => l).SequenceEqual(halves.OrderBy(l => l));
        checks.That(same, $"{where}: {piece.name} reads as {lower} + {upper}, but its name says {string.Join(" + ", named)}.");
        return same;
    }

    // ---- Goals ---------------------------------------------------------------------------------

    private static GoalStack[] goals;

    private static void Goals(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nGoals (full field, real colliders, read off where the pieces are):");
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        goals = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude);
        Physics.simulationMode = SimulationMode.Script;

        // Half a second for the freshly loaded field to settle: on its first steps the starting pins
        // are still being nudged apart (up to 1.4 rad/s, by how the scenes were loaded before), and
        // the goal counts nothing moving. By 50 steps they are still. (The old goal magnets took 3 s
        // to count them, measured 11-30.)
        Step(50);
        var stack = new List<StackPiece>();
        foreach (GoalStack goal in goals.OrderBy(g => g.name))
        {
            PieceHalves.ReadGoal(goal, stack);
            string expected = goal.name.Contains("Neutral") ? "goal > pin Y/Y" : "goal";
            table.Append($"\n  {goal.name} at the start: {Describe(stack)}");
            checks.That(Describe(stack) == expected,
                $"{goal.name} starts as '{Describe(stack)}'; the manual's field has '{expected}' (in place: {goal.DescribeStack()}).");
        }

        // goal > yellow pin > cup opaque half down > red/blue pin blue half down:
        //   the yellow's upper half is in the cup's opaque half; the blue half sits in its clear half.
        Column(checks, table, "GoalNeutralNorth", cupDown: Look.Opaque, pinDown: Look.Blue,
            "goal > pin Y/Y > cup opaque-down > pin B/R", red: 5, blue: 5);
        // goal > yellow pin > cup opaque half up > red/blue pin red half down:
        //   the yellow's upper half shows through the clear half; the red half is in the opaque one.
        GoalStack south = Column(checks, table, "GoalNeutralSouth", cupDown: Look.Clear, pinDown: Look.Red,
            "goal > pin Y/Y > cup opaque-up > pin R/B", red: 0, blue: 5);

        // A piece the reader cannot make out ends the stack there: nothing above it can be judged. Its
        // cup is given a material the reader does not know, for one read, then put back.
        if (south == null) return;
        var seated = new List<Rigidbody>();
        south.SeatedPieces(seated);
        MeshRenderer half = seated.Count == 3 ? seated[1].GetComponentInChildren<MeshRenderer>() : null;
        checks.That(half != null, "Fixture: the south column does not have its cup in the middle to make unreadable.");
        if (half == null) return;
        Material kept = half.sharedMaterial;
        half.sharedMaterial = new Material(kept) { name = "NotAFieldMaterial" };
        PieceHalves.ReadGoal(south, stack);
        Object.DestroyImmediate(half.sharedMaterial);
        half.sharedMaterial = kept;
        table.Append($"\n  GoalNeutralSouth with its cup unreadable: {Describe(stack)}");
        checks.That(Describe(stack) == "goal > pin Y/Y",
            $"With its cup unreadable, GoalNeutralSouth should read only up to that cup ('goal > pin Y/Y'), got '{Describe(stack)}'.");
    }

    private static GoalStack Column(ValidationUtil.Checks checks, StringBuilder table, string goalName,
        Look cupDown, Look pinDown, string expected, int red, int blue)
    {
        GoalStack goal = goals.FirstOrDefault(g => g.name == goalName);
        checks.That(goal != null, $"No goal named {goalName} on the full field.");
        if (goal == null) return null;

        Rigidbody cup = Loose("Cup");
        bool goesOn = goal.TryGetSeat(cup, out _);
        checks.That(goesOn, $"Fixture: {cup.name} has no place on {goalName} ({goal.DescribeStack()}): a cup goes over its starting pin.");
        if (!goesOn) return null;
        Drop(goal, cup, cupDown, 0.5f);
        Step(400);
        checks.That(goal.IsSeated(cup), $"Fixture: {cup.name} did not settle on {goalName} ({goal.DescribeStack()}).");

        // A piece falling through its place, at the height it will rest at but still moving fast, is
        // not counted yet: it may bounce out.
        Rigidbody pin = Loose("PinRedBlue");
        goal.TryGetSeat(pin, out Vector3 pinSeat);
        Drop(goal, pin, pinDown, 1.0f);
        // (What it lands in may be jostled for that step and not counted either: the goal counts
        // nothing moving. The claim is about the falling pin.)
        var stack = new List<StackPiece>();
        bool passing = false, countedFalling = false;
        for (int waited = 0; waited < 200 && !passing; waited++)
        {
            Step(1);
            passing = Mathf.Abs(pin.worldCenterOfMass.y - pinSeat.y) <= GoalStack.HeightWithin &&
                      pin.linearVelocity.magnitude > GoalStack.MaxSpeed;
            if (passing) { PieceHalves.ReadGoal(goal, stack); countedFalling = goal.IsSeated(pin); }
        }
        checks.That(passing, $"Fixture: {pin.name} was never seen at its height on {goalName} and still falling, " +
                             "so the not-yet-in-place cut cannot be checked.");
        checks.That(!passing || (!countedFalling && stack.Count <= 2),
            $"{goalName}: {pin.name} is still falling at {pin.linearVelocity.magnitude:0.0} u/s, but the goal already counts it ({Describe(stack)}).");

        Step(400);
        PieceHalves.ReadGoal(goal, stack);
        GoalScore s = ScoreGoal(stack, Alliance.None);
        table.Append($"\n  {goalName}, built: {Describe(stack)}  ->  red {s.Red}, blue {s.Blue}");
        checks.That(Describe(stack) == expected,
            $"{goalName}: built as '{expected}' but reads '{Describe(stack)}' (in place: {goal.DescribeStack()}).");
        checks.That(s.Red == red && s.Blue == blue,
            $"{goalName}: '{Describe(stack)}' should score red {red} / blue {blue}, got red {s.Red} / blue {s.Blue}.");
        return goal;
    }

    // Stand `piece` up with its half of look `down` at the bottom, at rest `above` units over the
    // goal's next place. Which way up is worked out HERE, from the half meshes' own offsets — never by
    // asking PieceHalves which half is lower, since that is what is being checked.
    internal static void Drop(GoalStack goal, Rigidbody piece, Look down, float above)
    {
        Vector3 axis = piece.rotation * PieceGeometry.MeasureUpAxis(piece);
        Quaternion upright = Quaternion.FromToRotation(axis, Vector3.up) * piece.rotation;
        float downHeight = 0f, otherHeight = 0f;
        foreach (MeshRenderer r in piece.GetComponentsInChildren<MeshRenderer>())
        {
            Look look = PieceHalves.Classify(r.sharedMaterial);
            if (look == Look.Unknown) continue;
            Vector3 local = Quaternion.Inverse(piece.rotation) * (r.bounds.center - piece.worldCenterOfMass);
            if (look == down) downHeight = (upright * local).y; else otherHeight = (upright * local).y;
        }
        Quaternion rotation = downHeight <= otherHeight ? upright : Quaternion.AngleAxis(180f, Vector3.right) * upright;
        if (!goal.TryGetSeat(piece, out Vector3 seat))
            throw new System.InvalidOperationException($"Fixture: {piece.name} does not go on {goal.name} ({goal.DescribeStack()}).");
        PlayRobot.PutAtRest(piece, new Vector2(seat.x, seat.z), seat.y + above, rotation);
    }

    private static Rigidbody Loose(string prefix)
        => Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).OrderBy(rb => rb.name).First(rb =>
            rb.name.StartsWith(prefix) && IsLoose(rb));

    // A piece that can be picked up without disturbing anything: not carried, not on a goal, and
    // nothing standing on it. A pin standing in a cup on the floor IS loose (lifting it out leaves the
    // cup as it was); the cup under it is not. The field starts with its red/blue pins in cups.
    internal static bool IsLoose(Rigidbody piece)
    {
        if (piece == null || piece.isKinematic || !GamePiece.IsPiece(piece.gameObject) || IntakePull.CarrierOf(piece) != null) return false;
        foreach (Rigidbody other in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude))
            if (other != piece && GamePiece.IsPiece(other.gameObject) && GoalStack.InPlaceOn(other, piece)) return false;
        return !GoalStack.IsOnAnyGoal(piece);
    }

    // Edit-mode simulation runs no MonoBehaviours; the goals hold nothing, so the world is all there is.
    private static void Step(int steps)
    {
        for (int i = 0; i < steps; i++) Physics.Simulate(ValidationUtil.StepSeconds);
    }

    // ---- Shared --------------------------------------------------------------------------------

    private static void Quadrant(ValidationUtil.Checks checks, StringBuilder table, string name,
        List<StackPiece> goalA, List<StackPiece> goalB, FieldColour toggle, int red, int blue)
    {
        Alliance owner = OwnerOf(toggle);
        GoalScore a = ScoreGoal(goalA, owner), b = ScoreGoal(goalB, owner);
        int gotRed = a.Red + b.Red, gotBlue = a.Blue + b.Blue;
        table.Append($"\n  Manual's table, {name}: {Describe(goalA)}  +  {Describe(goalB)}" +
                     $"  ->  red {gotRed}, blue {gotBlue} (manual: {red} / {blue})");
        checks.That(gotRed == red && gotBlue == blue,
            $"Manual's table, {name}: expected red {red} / blue {blue}, got red {gotRed} / blue {gotBlue} " +
            $"(halves A {a.RedHalves}R {a.BlueHalves}B {a.YellowHalves}Y, B {b.RedHalves}R {b.BlueHalves}B {b.YellowHalves}Y).");
    }

    private static GoalScore Goal(ValidationUtil.Checks checks, StringBuilder table, string name,
        List<StackPiece> stack, Alliance owner, int red, int blue, int placed)
    {
        GoalScore s = ScoreGoal(stack, owner);
        string ownerText = owner == Alliance.None ? "" : $", yellow owned by {owner}";
        table.Append($"\n  {name}: {Describe(stack)}{ownerText}  ->  red {s.Red}, blue {s.Blue}, {s.Placed} Placed");
        checks.That(s.Red == red && s.Blue == blue,
            $"'{name}' ({Describe(stack)}): expected red {red} / blue {blue}, got red {s.Red} / blue {s.Blue}.");
        checks.That(s.Placed == placed,
            $"'{name}' ({Describe(stack)}): expected {placed} pieces Placed, got {s.Placed}.");
        return s;
    }

    private static void Owner(ValidationUtil.Checks checks, StringBuilder table, string name, Alliance got, Alliance expected)
    {
        table.Append($"\n  {name}: yellow owned by {got}");
        checks.That(got == expected, $"{name}: the Midfield goal's yellow should be owned by {expected}, got {got}.");
    }

    internal static string Describe(List<StackPiece> stack)
    {
        var parts = new List<string> { "goal" };
        foreach (StackPiece p in stack)
            parts.Add(p.IsPin ? $"pin {Letter(p.Lower)}/{Letter(p.Upper)}" : p.OpaqueBelow ? "cup opaque-down" : "cup opaque-up");
        return string.Join(" > ", parts);
    }

    private static string Letter(FieldColour c) => c == FieldColour.Red ? "R" : c == FieldColour.Blue ? "B" : "Y";
}
