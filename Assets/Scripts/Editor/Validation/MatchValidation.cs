using System.Collections.Generic;
using System.Text;
using UnityEditor;
using static MatchRules;

// Checks the match scoring against the game manual (VEX V5 2026-27 "Override", v2.1).
//
// Rules: MatchRules' arithmetic on hand-built stacks, no scene. Each case is a stack the manual
//        describes, and the expected points are worked out by hand from the manual's wording,
//        never by calling the rules again. The first case IS the manual's own table (the figure
//        under SC5): 3 red, 1 blue and 3 yellow halves Scored in one quadrant, worth 15 / 5 with
//        its Toggle yellow, 15 / 35 with it blue, 45 / 5 with it red.
//
// The result lists every case with its stack and points, so it can be read against the manual.
// A stack is written bottom first; a pin as lower/upper colour (B/R = blue half down, red half up);
// a cup by which way its opaque half faces.
//
// Usage: Tools > RoboSim > Validate > Validate Match Scoring.
// Batch: -executeMethod MatchValidation.RunBatchValidate (editor closed).
public static class MatchValidation
{
    private const string Title = "Validate Match Scoring";

    [MenuItem("Tools/RoboSim/Validate/Validate Match Scoring", false, 67)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Rules(checks, table);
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
        table.Append($"\n  Midfield robots: 2 -> {MidfieldPoints(2)} points");
    }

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

    private static string Describe(List<StackPiece> stack)
    {
        var parts = new List<string> { "goal" };
        foreach (StackPiece p in stack)
            parts.Add(p.IsPin ? $"pin {Letter(p.Lower)}/{Letter(p.Upper)}" : p.OpaqueBelow ? "cup opaque-down" : "cup opaque-up");
        return string.Join(" > ", parts);
    }

    private static string Letter(FieldColour c) => c == FieldColour.Red ? "R" : c == FieldColour.Blue ? "B" : "Y";
}
