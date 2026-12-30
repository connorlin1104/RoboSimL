using System.Collections.Generic;
using static MatchRules;

// Which piece to fetch and which goal to put it on: the way of scoring worth the most points per
// second.
//
// Slice 3c of Docs/Autonomous-Opponents.md. Pure arithmetic, no scene, like AiGoalValue under it.
// AiGoalTask reads the field into the structs below, and this ranks every way of scoring one piece.
// A way is a piece, a goal, and which way up the piece lands, by the 3a flip map (AiGoalValue.Best):
// a standing piece lands turned over; a lying one lands with its FAR end down, so the robot picks
// which way up by which end it comes in from.
//
// POINTS are AiGoalValue's Net: what it gains us plus what it takes from them.
// SECONDS are the trip: getting to the piece and picking it up, carrying it to the goal, scoring it.
// The caller works out the driving from routes; the picking up and the scoring are two measured
// overheads.
//
// A CUP IS RANKED WITH THE PIN IT MAKES ROOM FOR. A stack runs pin, cup, pin, cup, and a cup is worth
// 0 (SC3), so a goal whose top is a pin takes no more points until a cup goes on it. Ranked alone, a
// cup would never be worth a trip, and the AI would stop once every goal it may use had a pin on top.
// So a cup is also ranked as a pair: the cup, then the best pin on the floor for that goal on top of
// it, their points over both trips' seconds. Whichever of the two is higher counts.
//
// SG9: a goal the caller marks not Allowed is never chosen (AiGoalValue.MayScoreOn).
public static class AiGoalChoice
{
    // One piece, read the way AiGoalValue.Best wants it.
    public struct Piece
    {
        public StackPiece Read;         // upward if standing; along Axis if lying (the near end, coming in along Axis, is Lower)
        public bool Lying;
        public bool Held;               // already in the scoring intake: lands exactly as Read (then Then, if HasThen)
        public bool Whole;              // a field stack on the floor, taken whole: lands exactly as Read, then Then
        public bool HasThen;
        public StackPiece Then;
        public float SecondsAlong;      // to get to it and come in along Axis (lying), or any way (standing). +inf: it cannot
        public float SecondsAgainst;    // lying only: to come in against Axis. +inf: it cannot
        public float Less;              // the part of its points taken off: another robot may well have it first (AiRivals, AiPlayerGuess). 0: none
    }

    public struct Goal
    {
        public IReadOnlyList<StackPiece> Stack;     // bottom first, as PieceHalves.ReadGoal reads it
        public Alliance YellowOwner;
        public bool Allowed;
        public float Less;              // the part of its points taken off: the player may well be after it. 0: none
    }

    // Seconds a trip takes beyond the driving: lining up on the piece and taking it, and everything a
    // score is from handing over to stowing and the goal's word.
    public struct Overheads
    {
        public float Pickup;
        public float Score;
    }

    public struct Choice
    {
        public int Piece, Goal;
        public StackPiece LandsAs;
        public bool Against;            // lying: come in against Axis
        public int Points;              // Net of this piece (and Then)
        public float Seconds;           // this trip
        public int FollowPin;           // the pin a cup was ranked with, -1 = none
        public bool FollowAgainst;
        public StackPiece FollowLandsAs;
        public int FollowPoints;
        public float FollowSeconds;
        public float Rate;              // points per second: the pair's, when the pair counted; what an opponent may take is off it
        public float Expected;          // the points Rate is of: the pair's, less what is taken off
    }

    private struct Follow
    {
        public int Pin;
        public bool Against;
        public StackPiece LandsAs;
        public int Points;
        public float Expected;
        public float Seconds;
    }

    private static readonly List<StackPiece> Below = new List<StackPiece>();
    private static Follow[] follows = new Follow[0];
    private static bool[] followKnown = new bool[0];

    // The best way to score one of `pieces` on one of `goals`. `toGoal[i, j]`: seconds to drive between
    // piece i and goal j (+inf: no way). `only` >= 0: that piece only, the one it holds (every floor pin
    // may still follow a cup); `only` < 0: any piece not Held.
    //
    // False when no way is worth more than 0 points. With `takeZero`, a way worth exactly 0 will do
    // when there is nothing better (the quickest of them): for a piece already held, which has to go
    // somewhere.
    public static bool Choose(IReadOnlyList<Piece> pieces, IReadOnlyList<Goal> goals, float[,] toGoal,
        Overheads costs, Alliance us, int only, bool takeZero, out Choice best)
    {
        best = new Choice { Piece = -1, Goal = -1, FollowPin = -1 };
        int bestTier = -1;
        ForgetFollows(goals.Count);

        for (int j = 0; j < goals.Count; j++)
        {
            Goal goal = goals[j];
            if (!goal.Allowed || goal.Stack == null) continue;
            for (int i = 0; i < pieces.Count; i++)
            {
                Piece p = pieces[i];
                if (only >= 0 ? i != only : p.Held) continue;
                for (int way = 0; way < Ways(p); way++)
                {
                    int tier = Look(pieces, goals, toGoal, costs, us, i, j, way, takeZero, out Choice c);
                    if (tier == 0) continue;
                    bool better = tier > bestTier
                        || (tier == bestTier && tier == 2 && (c.Rate > best.Rate || (c.Rate == best.Rate && c.Seconds < best.Seconds)))
                        || (tier == bestTier && tier == 1 && c.Seconds < best.Seconds);
                    if (!better) continue;
                    bestTier = tier;
                    best = c;
                }
            }
        }
        return bestTier > 0;
    }

    // For each goal, the best way worth more than 0 and the best with a different piece, into `into`. With one
    // teammate, that is all a robot can need: the teammate's trip uses up one goal and one piece.
    public static void List(IReadOnlyList<Piece> pieces, IReadOnlyList<Goal> goals, float[,] toGoal,
        Overheads costs, Alliance us, int only, List<Choice> into)
    {
        into.Clear();
        ForgetFollows(goals.Count);
        for (int j = 0; j < goals.Count; j++)
        {
            if (!goals[j].Allowed || goals[j].Stack == null) continue;
            Choice first = new Choice { Piece = -1 }, second = first;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (only >= 0 ? i != only : pieces[i].Held) continue;
                Choice mine = new Choice { Piece = -1 };
                for (int way = 0; way < Ways(pieces[i]); way++)
                    if (Look(pieces, goals, toGoal, costs, us, i, j, way, false, out Choice c) == 2 && Beats(c, mine)) mine = c;
                if (mine.Piece < 0) continue;
                if (Beats(mine, first)) { second = first; first = mine; }
                else if (Beats(mine, second)) second = mine;
            }
            if (first.Piece >= 0) into.Add(first);
            if (second.Piece >= 0) into.Add(second);
        }
    }

    private static bool Beats(Choice a, Choice b) => b.Piece < 0 || a.Rate > b.Rate || (a.Rate == b.Rate && a.Seconds < b.Seconds);

    private static void ForgetFollows(int goals)
    {
        int pairs = goals * 2;
        if (follows.Length < pairs) { follows = new Follow[pairs]; followKnown = new bool[pairs]; }
        System.Array.Clear(followKnown, 0, pairs);
    }

    // Piece i on goal j, brought way `way`. 2: worth more than 0 points. 1: worth exactly 0, and `takeZero`. 0: no.
    private static int Look(IReadOnlyList<Piece> pieces, IReadOnlyList<Goal> goals, float[,] toGoal, Overheads costs, Alliance us,
        int i, int j, int way, bool takeZero, out Choice c)
    {
        c = default;
        Piece p = pieces[i];
        Goal goal = goals[j];
        Landing(p, way, out StackPiece lands, out float to, out bool against);
        float drive = toGoal[i, j];
        if (float.IsInfinity(to) || float.IsInfinity(drive) || !Fits(lands, goal.Stack)) return 0;

        int points = AiGoalValue.OfAdding(goal.Stack, lands, goal.YellowOwner, us).Net;
        if (p.HasThen) points += OfThen(goal, lands, p.Then, us);
        float seconds = to + (p.Held ? 0f : costs.Pickup) + drive + costs.Score;
        float less = AiChooser.Both(p.Less, goal.Less), expected = Allowing(points, less);
        float rate = expected / seconds;

        Follow follow = default;
        bool paired = false;
        if (!lands.IsPin && !p.HasThen && FollowFor(pieces, goals, toGoal, costs, us, j, lands, out follow))
        {
            float both = Allowing(points + follow.Expected, less), pairRate = both / (seconds + follow.Seconds);
            if (pairRate > rate) { rate = pairRate; expected = both; paired = true; }
        }

        c = new Choice
        {
            Piece = i, Goal = j, LandsAs = lands, Against = against, Points = points, Seconds = seconds,
            FollowPin = paired ? follow.Pin : -1, FollowAgainst = paired && follow.Against,
            FollowLandsAs = paired ? follow.LandsAs : default,
            FollowPoints = paired ? follow.Points : 0, FollowSeconds = paired ? follow.Seconds : 0f,
            Rate = rate, Expected = expected,
        };
        return rate > 0f ? 2 : takeZero && points >= 0 ? 1 : 0;
    }

    // `points` with the part `less` taken off.
    private static float Allowing(float points, float less) => points * (1f - less);

    // How many ways up a piece can be brought: a lying one either way, by which end the robot comes
    // in from; a standing one only turned over; a held one only as it is.
    public static int Ways(Piece p) => p.Held || p.Whole || !p.Lying ? 1 : 2;

    // Way `way` of bringing `p`: how it lands, the seconds to get to it that way, and whether that is
    // coming in against its Axis.
    public static void Landing(Piece p, int way, out StackPiece lands, out float seconds, out bool against)
    {
        against = way == 1;
        if (p.Held || p.Whole) { lands = p.Read; seconds = p.SecondsAlong; return; }
        lands = against ? p.Read : AiGoalValue.TurnedOver(p.Read);
        seconds = against ? p.SecondsAgainst : p.SecondsAlong;
    }

    // Does `piece` go on top of `stack`: a pin into the empty pocket or a cup, a cup over a pin
    // (GoalStack.Nests, SC2). Anything else does not stay where it is put.
    public static bool Fits(StackPiece piece, IReadOnlyList<StackPiece> stack)
    {
        GoalStack.Kind top = stack.Count == 0 ? GoalStack.Kind.None : stack[stack.Count - 1].IsPin ? GoalStack.Kind.Pin : GoalStack.Kind.Cup;
        return GoalStack.Nests(piece.IsPin ? GoalStack.Kind.Pin : GoalStack.Kind.Cup, top);
    }

    // The points of `then` going on after `first`.
    private static int OfThen(Goal goal, StackPiece first, StackPiece then, Alliance us)
    {
        Below.Clear();
        for (int k = 0; k < goal.Stack.Count; k++) Below.Add(goal.Stack[k]);
        Below.Add(first);
        return AiGoalValue.OfAdding(Below, then, goal.YellowOwner, us).Net;
    }

    // The best pin on the floor to go on goal `j` once `cup` is on it, by its own points per second:
    // fetched from the goal and brought back to it. False if no pin there is worth more than 0.
    private static bool FollowFor(IReadOnlyList<Piece> pieces, IReadOnlyList<Goal> goals, float[,] toGoal,
        Overheads costs, Alliance us, int j, StackPiece cup, out Follow follow)
    {
        int slot = j * 2 + (cup.OpaqueBelow ? 1 : 0);
        if (followKnown[slot]) { follow = follows[slot]; return follow.Pin >= 0; }

        Goal goal = goals[j];
        var withCup = new List<StackPiece>(goal.Stack.Count + 1);
        for (int k = 0; k < goal.Stack.Count; k++) withCup.Add(goal.Stack[k]);
        withCup.Add(cup);

        follow = new Follow { Pin = -1 };
        float bestRate = 0f;
        for (int q = 0; q < pieces.Count; q++)
        {
            Piece pin = pieces[q];
            if (pin.Held || pin.Whole || !pin.Read.IsPin || float.IsInfinity(toGoal[q, j])) continue;
            float seconds = 2f * toGoal[q, j] + costs.Pickup + costs.Score;
            for (int way = 0; way < Ways(pin); way++)
            {
                Landing(pin, way, out StackPiece lands, out float to, out bool against);
                if (float.IsInfinity(to)) continue;
                int points = AiGoalValue.OfAdding(withCup, lands, goal.YellowOwner, us).Net;
                float expected = Allowing(points, pin.Less), rate = expected / seconds;
                if (points <= 0 || rate <= bestRate) continue;
                bestRate = rate;
                follow = new Follow { Pin = q, Against = against, LandsAs = lands, Points = points, Expected = expected, Seconds = seconds };
            }
        }
        follows[slot] = follow;
        followKnown[slot] = true;
        return follow.Pin >= 0;
    }
}
