using System.Collections.Generic;
using static MatchRules;

// What one more piece on a goal is worth to one alliance: slice 3b of Docs/Autonomous-Opponents.md.
//
// Arithmetic only, no scene. The goal is scored as it is and again with the piece on top, both by
// MatchRules.ScoreGoal, the scoreboard's own sums, so there is no second copy of the rules here to
// drift. Whoever calls it reads the goal (PieceHalves.ReadGoal) and who owns its yellow, exactly as
// MatchScoreboard does. A goal with a piece on it that is not yet in its place (crooked, still
// falling) reads as the stack below that piece, so the caller must wait for the goal to settle or
// leave that goal alone.
//
// Which way up a floor piece lands goes with it, because that decides what it is worth. The flip
// map, measured in slice 3a on 654V_v3 (AiPieceProbe), is one rule: the end that is AHEAD in the
// scoring intake goes down on the goal.
//   - A piece standing on the floor goes in top first, so it always lands turned over.
//   - A piece lying on the floor lands with its FAR end down, the end away from the robot as it
//     comes in. The AI picks the end it comes in from, so it can land either way up, as long as it
//     comes in along the piece's length: from across, 3a saw the pin go one way and the cup the other.
// So a piece read along the way it will travel (up for a standing piece; from the robot towards the
// piece for a lying one) lands as TurnedOver of what was read.
//
// Where it may score (Connor, 12-09): its own alliance goal, the neutral goals and the Midfield goal,
// never the other alliance's alliance goal. The field names its goals GoalRed*, GoalBlue* and
// GoalNeutral*, the way it names pieces Cup* and Pin*.
public static class AiGoalValue
{
    // What adding a piece does, from one alliance's side.
    public struct Value
    {
        public int Ours;    // points it gains us; negative when it costs us (a cup over our yellow)
        public int Theirs;  // points it takes from them; negative when it gives them some
        public int Yellow;  // Scored yellow halves it adds, owned or not: what a Toggle could make 10 each
        public int Net => Ours + Theirs;
    }

    private static readonly List<StackPiece> WithPiece = new List<StackPiece>();
    private static readonly StackPiece[] One = new StackPiece[1];

    // The piece on top of the stack (bottom first, as PieceHalves.ReadGoal gives it), already the way
    // up it will land.
    public static Value OfAdding(IReadOnlyList<StackPiece> stack, StackPiece piece, Alliance yellowOwner, Alliance us)
    {
        One[0] = piece;
        return OfAdding(stack, One, yellowOwner, us);
    }

    // Several pieces on top, in the order they land (the first one lowest), each the way up it will
    // land: a match-load stack (slice 3e).
    public static Value OfAdding(IReadOnlyList<StackPiece> stack, IReadOnlyList<StackPiece> pieces, Alliance yellowOwner, Alliance us)
    {
        GoalScore before = ScoreGoal(stack, yellowOwner);
        WithPiece.Clear();
        for (int i = 0; i < stack.Count; i++) WithPiece.Add(stack[i]);
        for (int i = 0; i < pieces.Count; i++) WithPiece.Add(pieces[i]);
        GoalScore after = ScoreGoal(WithPiece, yellowOwner);
        return new Value
        {
            Ours = PointsOf(after, us) - PointsOf(before, us),
            Theirs = PointsOf(before, Other(us)) - PointsOf(after, Other(us)),
            Yellow = after.YellowHalves - before.YellowHalves,
        };
    }

    // What a quadrant's yellow changing owner, from `ownerNow` to `newOwner`, does: every stack in the
    // quadrant scored both ways. Setting a Toggle (slice 3d). Yellow is the Scored yellow halves at
    // stake, owned by anyone or nobody: what the Toggle decides.
    public static Value OfOwning(IReadOnlyList<IReadOnlyList<StackPiece>> stacks, Alliance ownerNow, Alliance newOwner, Alliance us)
    {
        var value = new Value();
        for (int i = 0; i < stacks.Count; i++)
        {
            GoalScore before = ScoreGoal(stacks[i], ownerNow), after = ScoreGoal(stacks[i], newOwner);
            value.Ours += PointsOf(after, us) - PointsOf(before, us);
            value.Theirs += PointsOf(before, Other(us)) - PointsOf(after, Other(us));
            value.Yellow += after.YellowHalves;
        }
        return value;
    }

    // The same piece the other way up.
    public static StackPiece TurnedOver(StackPiece piece)
        => piece.IsPin ? StackPiece.Pin(piece.Upper, piece.Lower) : StackPiece.Cup(!piece.OpaqueBelow);

    // The most a floor piece can be worth on this goal, and the way up it must land for that.
    // `read` is the piece read along any line: up for a standing piece, along its length for a lying
    // one. Standing, it can only land turned over. Lying, it lands either way, whichever is worth
    // more; on a tie, the one with more yellow showing, which a Toggle can turn into points.
    // To land a lying piece as `landsAs`, come in so the end that is LOWER in `landsAs` is the far end.
    public static Value Best(IReadOnlyList<StackPiece> stack, StackPiece read, bool lying,
        Alliance yellowOwner, Alliance us, out StackPiece landsAs)
    {
        landsAs = TurnedOver(read);
        Value best = OfAdding(stack, landsAs, yellowOwner, us);
        if (!lying) return best;
        Value other = OfAdding(stack, read, yellowOwner, us);
        if (other.Net > best.Net || (other.Net == best.Net && other.Yellow > best.Yellow))
        {
            best = other;
            landsAs = read;
        }
        return best;
    }

    // Whose alliance goal this is, by the field's name for it; None for a neutral or Midfield goal.
    public static Alliance AllianceGoalOf(string goalName)
    {
        if (goalName.StartsWith("GoalRed", System.StringComparison.Ordinal)) return Alliance.Red;
        if (goalName.StartsWith("GoalBlue", System.StringComparison.Ordinal)) return Alliance.Blue;
        return Alliance.None;
    }

    public static bool MayScoreOn(string goalName, Alliance us)
    {
        Alliance owner = AllianceGoalOf(goalName);
        return owner == Alliance.None || owner == us;
    }

    public static Alliance Other(Alliance us)
        => us == Alliance.Red ? Alliance.Blue : us == Alliance.Blue ? Alliance.Red : Alliance.None;

    private static int PointsOf(GoalScore score, Alliance alliance)
        => alliance == Alliance.Red ? score.Red : alliance == Alliance.Blue ? score.Blue : 0;
}
