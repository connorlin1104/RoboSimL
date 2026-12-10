using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Value = AiGoalValue.Value;

// Checks AiGoalValue (slice 3b of Docs/Autonomous-Opponents.md): what one more piece on a goal is
// worth to the AI, the way up it lands, and where it may score.
//
//   - Worth:   hand-built stacks, no scene. Each expected value is worked out by hand from the
//              manual's rules (see MatchValidation for the rules themselves), never by calling
//              ScoreGoal again: a yellow-up pin under our own Toggle is +10, a cup opaque-down on it
//              is -10, a pin on a pin is 0, a cup over THEIR pin takes 5 from them, and so on.
//   - Landing: the 3a flip map (AiPieceProbe). A standing piece lands turned over; a lying one lands
//              whichever way up is worth more, and the answer says which end goes down.
//   - Where:   never the other alliance's alliance goal (Connor, 12-09). And on both field scenes,
//              every goal's name says which kind it is, so the name rule is reading real names:
//              the full field has 2 red, 2 blue and 5 neutral goals (the Midfield one among them).
//
// Opens the field scenes and never saves them.
//
// Usage: Tools > RoboSim > Validate > Validate AI Goal Value.
// Batch: -executeMethod AiGoalValueValidation.RunBatchValidate (editor closed).
public static class AiGoalValueValidation
{
    private const string Title = "Validate AI Goal Value";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Goal Value", false, 61)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private const FieldColour Y = FieldColour.Yellow, R = FieldColour.Red, B = FieldColour.Blue;
    private const Alliance Red = Alliance.Red, Blue = Alliance.Blue, Nobody = Alliance.None;
    private static StackPiece Pin(FieldColour lower, FieldColour upper) => StackPiece.Pin(lower, upper);
    private static StackPiece OpaqueDown => StackPiece.Cup(opaqueBelow: true);
    private static StackPiece OpaqueUp => StackPiece.Cup(opaqueBelow: false);
    private static List<StackPiece> Goal(params StackPiece[] pieces) => new List<StackPiece>(pieces);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Worth(checks, table);
        Landing(checks, table);
        Where(checks, table);
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            FieldNames(checks, table, "Assets/Scenes/SampleScene.unity", red: 2, blue: 2, neutral: 5);
            FieldNames(checks, table, "Assets/Scenes/LiteScene.unity", red: 1, blue: 0, neutral: 2);
        }
        finally
        {
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return checks.Report(Title, table.ToString());
    }

    // ---- Worth ---------------------------------------------------------------------------------

    private static void Worth(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nWorth (stack bottom first, + the piece as it lands; ours / theirs / yellow halves):");

        // The plan's three. A pin's lower half is in the goal; its upper half shows.
        Adding(checks, table, "yellow-up pin, our Toggle", Goal(), Pin(R, Y), Red, Red, 10, 0, 1);
        // An opaque-down cup hides the half of the pin below it: our 10 goes.
        Adding(checks, table, "opaque-down cup on our yellow", Goal(Pin(R, Y)), OpaqueDown, Red, Red, -10, 0, -1);
        // A pin on a pin is in nothing, so it is not Placed and nothing of it shows.
        Adding(checks, table, "pin on a pin", Goal(Pin(Y, Y)), Pin(R, R), Red, Red, 0, 0, 0);

        // Their colour up gives them 5: it costs them -5 taken, i.e. -5 net.
        Adding(checks, table, "red-up pin, scored by blue", Goal(), Pin(B, R), Nobody, Blue, 0, -5, 0);
        // The same cup over THEIR pin takes their 5 away.
        Adding(checks, table, "opaque-down cup on their red", Goal(Pin(Y, R)), OpaqueDown, Nobody, Blue, 0, 5, 0);
        // ...and over their owned yellow on the Midfield goal, their 10.
        Adding(checks, table, "opaque-down cup on their yellow", Goal(Pin(Y, Y)), OpaqueDown, Blue, Red, 0, 10, -1);
        // Opaque half up: the pin below still shows through the clear half, so nothing changes yet.
        Adding(checks, table, "opaque-up cup on our red", Goal(Pin(Y, R)), OpaqueUp, Nobody, Red, 0, 0, 0);
        // A pin in an opaque-up cup: its lower half is hidden, its upper half shows.
        Adding(checks, table, "pin in an opaque-up cup", Goal(Pin(Y, R), OpaqueUp), Pin(B, R), Nobody, Red, 5, 0, 0);
        // A pin in an opaque-down cup: both its halves show, one each.
        Adding(checks, table, "pin in an opaque-down cup", Goal(Pin(Y, Y), OpaqueDown), Pin(B, R), Nobody, Red, 5, -5, 0);
        // Yellow nobody owns is worth nothing now, but it is counted, for a Toggle to make 10.
        Adding(checks, table, "yellow-up pin, Toggle unset", Goal(), Pin(B, Y), Nobody, Red, 0, 0, 1);
        // A cup on an empty goal is not Placed (a pin goes first).
        Adding(checks, table, "cup on an empty goal", Goal(), OpaqueUp, Nobody, Red, 0, 0, 0);
        // On a column already cut off (a pin on a pin), nothing added counts.
        Adding(checks, table, "cup above a pin on a pin", Goal(Pin(Y, R), Pin(R, R)), OpaqueDown, Nobody, Red, 0, 0, 0);

        // The stack handed in is read, not changed.
        List<StackPiece> stack = Goal(Pin(Y, R));
        AiGoalValue.OfAdding(stack, OpaqueDown, Nobody, Red);
        checks.That(stack.Count == 1, $"OfAdding changed the stack it was given: {stack.Count} pieces, was 1.");
    }

    private static void Adding(ValidationUtil.Checks checks, StringBuilder table, string name, List<StackPiece> stack,
        StackPiece piece, Alliance owner, Alliance us, int ours, int theirs, int yellow)
    {
        Value v = AiGoalValue.OfAdding(stack, piece, owner, us);
        table.Append($"\n  {name}: {Describe(stack)} + {Describe(piece)}, yellow {OwnerText(owner)}, for {us}" +
                     $"  ->  {v.Ours} / {v.Theirs} / {v.Yellow} (net {v.Net})");
        checks.That(v.Ours == ours && v.Theirs == theirs && v.Yellow == yellow,
            $"'{name}': expected ours {ours} / theirs {theirs} / yellow {yellow}, got {v.Ours} / {v.Theirs} / {v.Yellow}.");
        checks.That(v.Net == ours + theirs, $"'{name}': net should be {ours + theirs}, got {v.Net}.");
    }

    // ---- Landing -------------------------------------------------------------------------------

    private static void Landing(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nLanding (3a flip map: the end ahead in the scoring intake goes down):");

        // TurnedOver swaps a pin's halves and turns a cup's opaque half the other way.
        StackPiece over = AiGoalValue.TurnedOver(Pin(R, Y));
        checks.That(over.IsPin && over.Lower == Y && over.Upper == R, $"A R/Y pin turned over should be Y/R, got {Describe(over)}.");
        StackPiece cupOver = AiGoalValue.TurnedOver(OpaqueUp);
        checks.That(!cupOver.IsPin && cupOver.OpaqueBelow, "An opaque-up cup turned over should be opaque-down.");
        checks.That(!AiGoalValue.TurnedOver(OpaqueDown).OpaqueBelow, "An opaque-down cup turned over should be opaque-up.");

        // Standing, yellow up: it lands yellow DOWN, red showing (3a's first row: red 5). Only one way.
        Lands(checks, table, "standing R/Y pin, our Toggle", Goal(), Pin(R, Y), lying: false, Red, Red, Pin(Y, R), 5);
        // Standing, yellow down: lands yellow UP. Our Toggle: 10.
        Lands(checks, table, "standing Y/R pin, our Toggle", Goal(), Pin(Y, R), lying: false, Red, Red, Pin(R, Y), 10);
        // Lying, our Toggle: it can come in from the red end, so yellow lands up: 10.
        Lands(checks, table, "lying R/Y pin, our Toggle", Goal(), Pin(Y, R), lying: true, Red, Red, Pin(R, Y), 10);
        // Lying, Toggle unset: red up is 5 now, yellow up 0, so red up.
        Lands(checks, table, "lying R/Y pin, Toggle unset", Goal(), Pin(R, Y), lying: true, Nobody, Red, Pin(Y, R), 5);
        // Lying, their Toggle: yellow up would give them 10, so red up.
        Lands(checks, table, "lying R/Y pin, their Toggle", Goal(), Pin(R, Y), lying: true, Blue, Red, Pin(Y, R), 5);
        // Lying, for blue, Toggle unset: red up gives red 5 (net -5); yellow up is 0 now, 10 later.
        Lands(checks, table, "lying R/Y pin, blue, unset", Goal(), Pin(Y, R), lying: true, Nobody, Blue, Pin(R, Y), 0);
        // A standing cup opaque-up lands opaque-DOWN: on our yellow pin that hides it.
        Lands(checks, table, "standing cup opaque-up on our yellow", Goal(Pin(R, Y)), OpaqueUp, lying: false, Red, Red,
            OpaqueDown, -10);
        // Lying, the same cup lands opaque-up instead, hiding nothing.
        Lands(checks, table, "lying cup on our yellow", Goal(Pin(R, Y)), OpaqueUp, lying: true, Red, Red, OpaqueUp, 0);
        // Lying, over THEIR yellow: opaque-down, taking their 10.
        Lands(checks, table, "lying cup on their yellow", Goal(Pin(R, Y)), OpaqueUp, lying: true, Blue, Red, OpaqueDown, 10);
        // A tie on points goes to the way with more yellow showing, which a Toggle can make 10: on a
        // pin with unowned yellow up, a lying cup is 0 either way, so opaque-up, leaving it showing.
        Lands(checks, table, "lying cup on unowned yellow", Goal(Pin(R, Y)), OpaqueUp, lying: true, Nobody, Red,
            OpaqueUp, 0);
        // For red, a lying B/Y pin with the Toggle unset: blue up gives blue 5 (net -5), so yellow up.
        Lands(checks, table, "lying B/Y pin, red, unset", Goal(), Pin(Y, B), lying: true, Nobody, Red, Pin(B, Y), 0);
        // A Y/Y pin's two ways up are the same.
        Lands(checks, table, "lying Y/Y pin, our Toggle", Goal(), Pin(Y, Y), lying: true, Red, Red, Pin(Y, Y), 10);
    }

    private static void Lands(ValidationUtil.Checks checks, StringBuilder table, string name, List<StackPiece> stack,
        StackPiece read, bool lying, Alliance owner, Alliance us, StackPiece expectLands, int expectNet)
    {
        Value v = AiGoalValue.Best(stack, read, lying, owner, us, out StackPiece landsAs);
        table.Append($"\n  {name}: read {Describe(read)}, yellow {OwnerText(owner)}, for {us}" +
                     $"  ->  lands {Describe(landsAs)}, net {v.Net}");
        checks.That(Same(landsAs, expectLands), $"'{name}': should land {Describe(expectLands)}, got {Describe(landsAs)}.");
        checks.That(v.Net == expectNet, $"'{name}': should be worth {expectNet} net, got {v.Net}.");
    }

    // ---- Where ---------------------------------------------------------------------------------

    private static void Where(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nWhere it may score:");
        May(checks, table, "GoalRedSouth", Red, true);
        May(checks, table, "GoalRedWest", Blue, false);
        May(checks, table, "GoalBlueEast", Blue, true);
        May(checks, table, "GoalBlueNorth", Red, false);
        May(checks, table, "GoalNeutralNorth", Red, true);
        May(checks, table, "GoalNeutralNorth", Blue, true);
        May(checks, table, "GoalNeutralCentral", Blue, true);
    }

    private static void May(ValidationUtil.Checks checks, StringBuilder table, string goal, Alliance us, bool expected)
    {
        bool may = AiGoalValue.MayScoreOn(goal, us);
        table.Append($"\n  {us} on {goal}: {(may ? "yes" : "no")}");
        checks.That(may == expected, $"{us} on {goal}: expected {(expected ? "may" : "may not")} score, got the opposite.");
    }

    private static void FieldNames(ValidationUtil.Checks checks, StringBuilder table, string scene, int red, int blue, int neutral)
    {
        EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
        int r = 0, b = 0, n = 0;
        var names = new List<string>();
        foreach (GoalStack goal in Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude))
        {
            string name = goal.gameObject.name;
            names.Add(name);
            Alliance kind = AiGoalValue.AllianceGoalOf(name);
            if (kind == Alliance.Red) r++;
            else if (kind == Alliance.Blue) b++;
            else if (name.StartsWith("GoalNeutral", System.StringComparison.Ordinal)) n++;
            else checks.That(false, $"{scene}: goal '{name}' is not named GoalRed*, GoalBlue* or GoalNeutral*.");
        }
        names.Sort();
        table.Append($"\n  {System.IO.Path.GetFileNameWithoutExtension(scene)}: {r} red, {b} blue, {n} neutral ({string.Join(", ", names)})");
        checks.That(r == red && b == blue && n == neutral,
            $"{scene}: expected {red} red, {blue} blue, {neutral} neutral goals, got {r} / {b} / {n}.");
    }

    // ---- Shared --------------------------------------------------------------------------------

    private static bool Same(StackPiece a, StackPiece b)
        => a.IsPin == b.IsPin && (a.IsPin ? a.Lower == b.Lower && a.Upper == b.Upper : a.OpaqueBelow == b.OpaqueBelow);

    private static string Describe(List<StackPiece> stack) => MatchValidation.Describe(stack);

    private static string Describe(StackPiece p)
        => p.IsPin ? $"pin {Letter(p.Lower)}/{Letter(p.Upper)}" : p.OpaqueBelow ? "cup opaque-down" : "cup opaque-up";

    private static string Letter(FieldColour c) => c == FieldColour.Red ? "R" : c == FieldColour.Blue ? "B" : "Y";

    private static string OwnerText(Alliance owner) => owner == Alliance.None ? "nobody's" : owner + "'s";
}
