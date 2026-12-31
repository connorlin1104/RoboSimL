using System.Collections.Generic;

// The game's scoring rules as plain arithmetic: VEX V5 2026-27 "Override", game manual v2.1,
// rules SC2 (Placed), SC3 (Scored), SC5 (who owns yellow) and SC6 (the Midfield).
//
// No scene in here. Whatever reads the field (goal stacks, Toggles, robots in the Midfield) turns
// it into a StackPiece list and an owner, and asks this class for the points. That split is what
// lets MatchValidation check every rule against the manual's own examples without a field.
//
// The rules, as they apply to one goal's stack, read bottom first:
//   - A PIN is Placed if it sits in the goal, or in a cup that is itself Placed. A pin standing on
//     a pin is not nested in anything, so it is not Placed (a goal or cup half holds one pin half).
//   - A CUP is Placed only if it sits on a Placed pin. So a cup on an EMPTY goal is not Placed, and
//     nothing above it is either: the stack is goal > pin > cup > pin > cup ...
//   - Everything above the first piece that is not Placed is not Placed either: each rule is
//     "nested with a Placed piece", so one break cuts off the rest of the column.
//   - Each VISIBLE half of a Placed pin is Scored. A half is hidden when it is inside the goal (the
//     bottom pin's lower half, always) or inside the OPAQUE half of a cup. Every cup has one opaque
//     and one clear half, so a cup hides the half of the pin below it (opaque half down) or the
//     half of the pin above it (opaque half up) — that is why which way up things are matters.
//   - A red half is 5 to red, a blue half 5 to blue. A yellow half is 10 to whoever OWNS it, and 0
//     when nobody does: in a quadrant goal the owner is the colour that quadrant's Toggle is set to;
//     on the Midfield goal it is the alliance with more robots in the Midfield (a tie owns nothing).
//   - Every robot ending in the Midfield is 8 to its alliance.
//   - AUTONOMOUS BONUS (Connor 12-31): as the autonomous period ends, the alliance with the higher score gets 12;
//     a tie gives each 6 (AutonomousBonus). Skills has no autonomous period, so no bonus.
//
// SKILLS (Connor 12-26) is one total, the two alliances' points added: every red and blue half scores 5 as
// above, and the Midfield goal and its robot work as in a match. Only who owns a quadrant's yellow changes
// (SkillsOwnerOf): the alliance whose alliance goal is in that quadrant, and only while its Toggle shows that
// alliance's colour. So in the 2 quadrants with a red alliance goal, yellow counts when their Toggle is red;
// in the 2 with a blue one, when theirs is blue. A Toggle of the other colour owns it for nobody.
public enum Alliance { None, Red, Blue }

// The three colours the field paints things: pin halves and Toggle faces.
public enum FieldColour { Yellow, Red, Blue }

public static class MatchRules
{
    public const int AlliancePinHalfPoints = 5;
    public const int YellowPinHalfPoints = 10;
    public const int MidfieldRobotPoints = 8;
    public const int AutonomousBonusPoints = 12;

    // One piece of a goal's stack. A pin's halves are named by where they are NOW, lower and upper,
    // because a pin turned over swaps them. A cup only needs to say which of its halves is opaque.
    public struct StackPiece
    {
        public bool IsPin;
        public FieldColour Lower, Upper; // a pin's halves
        public bool OpaqueBelow;          // a cup: true when its opaque half is the lower one

        public static StackPiece Pin(FieldColour lower, FieldColour upper)
            => new StackPiece { IsPin = true, Lower = lower, Upper = upper };

        public static StackPiece Cup(bool opaqueBelow)
            => new StackPiece { IsPin = false, OpaqueBelow = opaqueBelow };
    }

    // What one goal is worth. The half counts are Scored halves (visible halves of Placed pins);
    // yellow halves are counted even when nobody owns them, so a display can say what is at stake.
    public struct GoalScore
    {
        public int RedHalves, BlueHalves, YellowHalves;
        public int Placed;    // pieces Placed, counted up from the goal
        public Alliance YellowOwner;
        public int Red, Blue; // points
    }

    public static GoalScore ScoreGoal(IReadOnlyList<StackPiece> stack, Alliance yellowOwner)
    {
        var score = new GoalScore { YellowOwner = yellowOwner };
        for (int i = 0; i < stack.Count; i++)
        {
            StackPiece piece = stack[i];
            bool onGoal = i == 0;
            if (!piece.IsPin)
            {
                // A cup is Placed only on a Placed pin (and reaching here means the one below is).
                if (onGoal || !stack[i - 1].IsPin) break;
                score.Placed++;
                continue;
            }

            // A pin is Placed in the goal or in the cup below it. A pin on a pin is in nothing.
            if (!onGoal && stack[i - 1].IsPin) break;
            score.Placed++;

            // Its lower half is in the goal, or in the cup below's UPPER half (opaque when that
            // cup's opaque half is not the lower one). Its upper half is in the cup above's LOWER
            // half, if a cup is there.
            bool lowerHidden = onGoal || !stack[i - 1].OpaqueBelow;
            bool cupAbove = i + 1 < stack.Count && !stack[i + 1].IsPin;
            bool upperHidden = cupAbove && stack[i + 1].OpaqueBelow;
            if (!lowerHidden) CountHalf(ref score, piece.Lower);
            if (!upperHidden) CountHalf(ref score, piece.Upper);
        }

        score.Red = score.RedHalves * AlliancePinHalfPoints;
        score.Blue = score.BlueHalves * AlliancePinHalfPoints;
        int yellowPoints = score.YellowHalves * YellowPinHalfPoints;
        if (yellowOwner == Alliance.Red) score.Red += yellowPoints;
        else if (yellowOwner == Alliance.Blue) score.Blue += yellowPoints;
        return score;
    }

    // Who owns the yellow on the Midfield goal: the alliance with MORE robots in the Midfield.
    public static Alliance MidfieldOwner(int redRobots, int blueRobots)
    {
        if (redRobots > blueRobots) return Alliance.Red;
        if (blueRobots > redRobots) return Alliance.Blue;
        return Alliance.None;
    }

    // Who owns the yellow in a quadrant: the colour its Toggle is set to. Yellow (or a Toggle that is
    // not set, which counts as yellow) owns nothing.
    public static Alliance OwnerOf(FieldColour toggle)
    {
        if (toggle == FieldColour.Red) return Alliance.Red;
        if (toggle == FieldColour.Blue) return Alliance.Blue;
        return Alliance.None;
    }

    // Skills: who owns the yellow in a quadrant whose alliance goal is `allianceGoal`'s, with its Toggle set to
    // `toggle`: that alliance when the Toggle shows its colour, else nobody (and nobody in a quadrant with no
    // alliance goal).
    public static Alliance SkillsOwnerOf(Alliance allianceGoal, FieldColour toggle)
        => allianceGoal != Alliance.None && OwnerOf(toggle) == allianceGoal ? allianceGoal : Alliance.None;

    // Skills' one score: both alliances' points.
    public static int SkillsTotal(int red, int blue) => red + blue;

    // Whose alliance goal this is, by the field's name for it (GoalRed*, GoalBlue*); None for a neutral or
    // Midfield goal (GoalNeutral*).
    public static Alliance AllianceGoalOf(string goalName)
    {
        if (goalName.StartsWith("GoalRed", System.StringComparison.Ordinal)) return Alliance.Red;
        if (goalName.StartsWith("GoalBlue", System.StringComparison.Ordinal)) return Alliance.Blue;
        return Alliance.None;
    }

    // What each alliance gets for the autonomous period, by the scores as it ends.
    public static void AutonomousBonus(int redScore, int blueScore, out int red, out int blue)
    {
        red = redScore > blueScore ? AutonomousBonusPoints : redScore == blueScore ? AutonomousBonusPoints / 2 : 0;
        blue = AutonomousBonusPoints - red;
    }

    public static int MidfieldPoints(int robots) => robots * MidfieldRobotPoints;

    private static void CountHalf(ref GoalScore score, FieldColour colour)
    {
        if (colour == FieldColour.Red) score.RedHalves++;
        else if (colour == FieldColour.Blue) score.BlueHalves++;
        else score.YellowHalves++;
    }
}
