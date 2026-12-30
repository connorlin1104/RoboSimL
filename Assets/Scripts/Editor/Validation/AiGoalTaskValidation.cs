using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Object = UnityEngine.Object;
using Piece = AiGoalChoice.Piece;
using Goal = AiGoalChoice.Goal;
using Choice = AiGoalChoice.Choice;

// Checks the arithmetic under the goal task (slice 3c of Docs/Autonomous-Opponents.md), with no scene:
//
//   - Flood:  AiNavGrid.Flood, the route cost from one place to everywhere, on small grids built by
//             hand. Each expected cost is worked out by hand: straight and diagonal steps on open
//             floor, the way round a wall with one gap (no corner cut), a priced cell gone round,
//             a walled-in cell nothing reaches.
//   - Choice: AiGoalChoice, which piece, goal and way up is worth the most points per second. Worked
//             examples, each value from the manual's rules by hand (a pin's lower half is hidden in
//             the pocket, or in an opaque-up cup; an opaque-down cup hides the pin below's upper
//             half), never by calling ScoreGoal: rate beats points; a goal it may not use is never
//             chosen; a lying piece is brought in from the end that lands it the better way up, a
//             standing one always lands turned over; a cup is worth what it and the pin it makes
//             room for are worth; capping their pin pays on its own; a held piece lands as it is; a field
//             stack taken whole lands as it is read, and its second piece counts.
//   - Wiring: every AI robot gets a goal task, off; the test spawner can be told to play on its own;
//             and the task works the robot only through AiDriver, AiPickup, AiScore and the intakes'
//             motors.
//
// What the robot DOES with all this on a real field is AiGoalTaskSessionValidation's (a Play session).
//
// Usage: Tools > RoboSim > Validate > Validate AI Goal Task.
// Batch: -executeMethod AiGoalTaskValidation.RunBatchValidate (editor closed).
public static class AiGoalTaskValidation
{
    private const string Title = "Validate AI Goal Task";
    private const float Within = 1e-3f;

    [MenuItem("Tools/RoboSim/Validate/Validate AI Goal Task", false, 62)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private const FieldColour Y = FieldColour.Yellow, R = FieldColour.Red, B = FieldColour.Blue;
    private const Alliance Red = Alliance.Red, Blue = Alliance.Blue, Nobody = Alliance.None;
    private static readonly float Never = float.PositiveInfinity;
    private static readonly float Sqrt2 = Mathf.Sqrt(2f);
    private static StackPiece Pin(FieldColour lower, FieldColour upper) => StackPiece.Pin(lower, upper);
    private static StackPiece OpaqueDown => StackPiece.Cup(opaqueBelow: true);
    private static StackPiece OpaqueUp => StackPiece.Cup(opaqueBelow: false);
    private static readonly AiGoalChoice.Overheads Costs = new AiGoalChoice.Overheads { Pickup = 3f, Score = 9f };

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Flood(checks, table);
        Strip(checks, table);
        Choices(checks, table);
        Wiring(checks, table);
        return checks.Report(Title, table.ToString());
    }

    // ---- Flood ---------------------------------------------------------------------------------

    private static void Flood(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nFlood (10 x 10 cells of 1 unit, from the corner cell (0, 0)):");

        // Open floor: a straight step costs 1, a diagonal one sqrt 2.
        var open = new AiNavGrid(Vector2.zero, new Vector2(10f, 10f), 1f);
        open.Inflate(0f);
        float[] costs = new float[100];
        checks.That(open.Flood(new Vector2(0.5f, 0.5f), costs), "a flood over open floor should succeed");
        Cost(checks, table, "open floor, 9 along", open, costs, new Vector2(9.5f, 0.5f), 9f);
        Cost(checks, table, "open floor, 9 diagonal", open, costs, new Vector2(9.5f, 9.5f), 9f * Sqrt2);
        Cost(checks, table, "open floor, 5 across and 2 up", open, costs, new Vector2(5.5f, 2.5f), 3f + 2f * Sqrt2);
        Cost(checks, table, "where it starts", open, costs, new Vector2(0.5f, 0.5f), 0f);

        // A wall up column 5 with one gap, at the top. No corner may be cut: up to (4, 9) is 4 diagonal
        // and 5 straight, across the gap to (6, 9) is 2, and down to (9, 0) is 3 diagonal and 6 straight.
        var wall = new AiNavGrid(Vector2.zero, new Vector2(10f, 10f), 1f);
        for (int z = 0; z <= 8; z++) wall.SetSolid(5, z, true);
        wall.Inflate(0f);
        float[] round = new float[100];
        wall.Flood(new Vector2(0.5f, 0.5f), round);
        Cost(checks, table, "round a wall through its one gap", wall, round, new Vector2(9.5f, 0.5f), 7f * Sqrt2 + 13f);
        // Somewhere in the wall costs what the open cell nearest it does: here one beside it either side.
        float inWall = wall.CostTo(round, new Vector2(5.5f, 0.5f));
        float left = wall.CostTo(round, new Vector2(4.5f, 0.5f)), right = wall.CostTo(round, new Vector2(6.5f, 0.5f));
        checks.That(Mathf.Abs(inWall - left) < Within || Mathf.Abs(inWall - right) < Within,
            $"a point inside the wall should cost what the open cell beside it does ({left:F3} or {right:F3}); it costs {inWall:F3}");
        table.Append($"\n  inside the wall: {inWall:F3} (the cells beside it: {left:F3}, {right:F3})");

        // A priced cell on the straight line: through it, two steps cost 3 each; round it, two
        // diagonal steps cost sqrt 2 each. Round is cheaper: 9 - 2 + 2 sqrt 2.
        var priced = new AiNavGrid(Vector2.zero, new Vector2(10f, 10f), 1f);
        priced.Inflate(0f);
        priced.AddCost(new Vector2(5.5f, 0.5f), 0.4f, 4f);
        float[] pricedCosts = new float[100];
        priced.Flood(new Vector2(0.5f, 0.5f), pricedCosts);
        Cost(checks, table, "round a priced cell", priced, pricedCosts, new Vector2(9.5f, 0.5f), 7f + 2f * Sqrt2);

        // A cell walled in all round: no way there.
        var box = new AiNavGrid(Vector2.zero, new Vector2(10f, 10f), 1f);
        for (int z = 7; z <= 9; z++)
            for (int x = 7; x <= 9; x++)
                if (x != 8 || z != 8) box.SetSolid(x, z, true);
        box.Inflate(0f);
        float[] boxed = new float[100];
        box.Flood(new Vector2(0.5f, 0.5f), boxed);
        float inside = box.CostTo(boxed, new Vector2(8.5f, 8.5f));
        checks.That(float.IsPositiveInfinity(inside), $"a cell walled in all round should be out of reach (+infinity); it costs {inside:F3}");
        table.Append($"\n  walled in: {inside}");

        // A buffer of the wrong size is refused, not half filled.
        checks.That(!open.Flood(new Vector2(0.5f, 0.5f), new float[99]), "a flood into a buffer of the wrong size should be refused");
    }

    private static void Cost(ValidationUtil.Checks checks, StringBuilder table, string what, AiNavGrid grid, float[] flood, Vector2 to, float expected)
    {
        float got = grid.CostTo(flood, to);
        checks.That(Mathf.Abs(got - expected) < Within, $"flood, {what}: expected {expected:F3}, got {got:F3}");
        table.Append($"\n  {what}: {got:F3} (expected {expected:F3})");
    }

    // ---- The clear way in ----------------------------------------------------------------------

    // AiGoalTask.StripMeetsBox: the path a mouth sweeps against another piece's footprint.
    private static void Strip(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nThe way in (a strip 1 either side of a line, against a box):");
        Meets(checks, table, "along x, a box reaching 0.5 from the line", new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(4f, 0.5f), new Vector2(5f, 1.5f), true);
        Meets(checks, table, "along x, a box from 1.2 out", new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(4f, 1.2f), new Vector2(5f, 2f), false);
        Meets(checks, table, "along x, a box past the end", new Vector2(0f, 0f), new Vector2(10f, 0f), new Vector2(10.5f, -0.5f), new Vector2(11f, 0.5f), false);
        // Diagonal: the box's corner (5, 6) is 1/sqrt 2 = 0.71 from the line; (3, 6) is 3/sqrt 2 = 2.12.
        Meets(checks, table, "diagonal, a corner 0.71 from the line", new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(5f, 6f), new Vector2(5.5f, 6.5f), true);
        Meets(checks, table, "diagonal, a corner 2.12 from the line", new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(2f, 6f), new Vector2(3f, 7f), false);
    }

    private static void Meets(ValidationUtil.Checks checks, StringBuilder table, string what, Vector2 a, Vector2 b, Vector2 min, Vector2 max, bool expected)
    {
        bool got = AiGoalTask.StripMeetsBox(a, b, 1f, min, max);
        checks.That(got == expected, $"the way in, {what}: expected {(expected ? "in the way" : "clear")}, got {(got ? "in the way" : "clear")}");
        table.Append($"\n  {what}: {(got ? "in the way" : "clear")}");
    }

    // ---- Choice --------------------------------------------------------------------------------

    private static Piece Standing(StackPiece read, float seconds) =>
        new Piece { Read = read, SecondsAlong = seconds, SecondsAgainst = Never };

    private static Piece Lying(StackPiece read, float along, float against) =>
        new Piece { Read = read, Lying = true, SecondsAlong = along, SecondsAgainst = against };

    private static Piece HeldAs(StackPiece lands) => new Piece { Read = lands, Held = true, SecondsAlong = 0f, SecondsAgainst = Never };

    private static Goal G(Alliance owner, bool allowed, params StackPiece[] stack) =>
        new Goal { Stack = new List<StackPiece>(stack), YellowOwner = owner, Allowed = allowed };

    private static void Choices(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nChoice (pickup 3 s, score 9 s; us = Blue unless said):");

        // RATE BEATS POINTS. Piece 0 stands blue up (read yellow lower, blue upper), so it lands turned
        // over, yellow up: 10 on goal A (our yellow), 0 on goal B. Piece 1 stands yellow up, so it lands
        // blue up: 5 on either. Goal A is 60 s away, B 2 s.
        //   0 on A: 10 in 5 + 3 + 60 + 9 = 77 s, 0.130/s.   1 on B: 5 in 5 + 3 + 2 + 9 = 19 s, 0.263/s.
        var pieces = new List<Piece> { Standing(Pin(Y, B), 5f), Standing(Pin(B, Y), 5f) };
        var goals = new List<Goal> { G(Blue, true), G(Nobody, true) };
        float[,] far = { { 60f, 2f }, { 60f, 2f } };
        Expect(checks, table, "rate beats points", pieces, goals, far, Blue, -1, false, 1, 1, Pin(Y, B), false, 5, 19f, 5f / 19f);
        // ...but points still count: goal A 10 s away, piece 0 there is 10 in 27 s, 0.370/s.
        float[,] near = { { 10f, 2f }, { 10f, 2f } };
        Expect(checks, table, "more points, when they are near enough", pieces, goals, near, Blue, -1, false, 0, 0, Pin(B, Y), false, 10, 27f, 10f / 27f);
        // SG9: the same, with goal A one it may not use.
        var notA = new List<Goal> { G(Blue, false), G(Nobody, true) };
        Expect(checks, table, "never a goal it may not use", pieces, notA, near, Blue, -1, false, 1, 1, Pin(Y, B), false, 5, 19f, 5f / 19f);
        var neither = new List<Goal> { G(Blue, false), G(Nobody, false) };
        Nothing(checks, table, "no goal it may use", pieces, neither, near, Blue, -1, false);
        // No way to the goal is no choice.
        float[,] cutOff = { { Never, Never }, { Never, Never } };
        Nothing(checks, table, "no way to any goal", pieces, goals, cutOff, Blue, -1, false);
        // A tie in rate goes to the quicker trip: piece 1 on B is 5 in 19 s; piece 0 on A is 10 in 38 s.
        float[,] tie = { { 21f, 2f }, { Never, 2f } };
        Expect(checks, table, "a tie goes to the quicker trip", pieces, goals, tie, Blue, -1, false, 1, 1, Pin(Y, B), false, 5, 19f, 5f / 19f);

        // AN OPPONENT GETS THERE FIRST (5c): half off piece 0's 10 on A is 5 in 27 s, 0.185, under piece 1's 5 in 19 s.
        // What it lands as and scores is unchanged; only what it is ranked by.
        Piece Half(Piece p) { p.Less = 0.5f; return p; }
        var rival = new List<Piece> { Half(pieces[0]), pieces[1] };
        Expect(checks, table, "a piece an opponent is nearer counts half", rival, goals, near, Blue, -1, false, 1, 1, Pin(Y, B), false, 5, 19f, 5f / 19f);
        // ...a discount, not a ban: with nothing else, it still goes, for 10 ranked as 5.
        Choice still = Expect(checks, table, "but it is still worth going for alone", new List<Piece> { Half(pieces[0]) }, goals, near, Blue, -1, false,
            0, 0, Pin(B, Y), false, 10, 27f, 5f / 27f);
        checks.That(Mathf.Abs(still.Expected - 5f) < Within, $"what it is ranked by should be 5 points; it is {still.Expected:F2}");

        // THE PLAYER MAY BE AFTER THE GOAL (6b): half off goal A brings piece 0 there under piece 1 on B, the same way; and
        // half off both the piece and the goal is a quarter left.
        Goal maybe = goals[0];
        maybe.Less = 0.5f;
        Expect(checks, table, "a goal the player may be after counts half", pieces, new List<Goal> { maybe, goals[1] }, near, Blue, -1, false, 1, 1, Pin(Y, B), false, 5, 19f, 5f / 19f);
        still = Expect(checks, table, "both the piece and the goal", new List<Piece> { Half(pieces[0]) }, new List<Goal> { maybe, goals[1] }, near, Blue, -1, false,
            0, 0, Pin(B, Y), false, 10, 27f, 2.5f / 27f);
        checks.That(Mathf.Abs(still.Expected - 2.5f) < Within, $"half off twice should leave 2.5 of 10 points; it leaves {still.Expected:F2}");

        // THE WAY UP. An empty goal, nobody's yellow: only a pin's upper half shows.
        var empty = new List<Goal> { G(Nobody, true) };
        float[,] one = { { 2f } };
        // Lying, read along its axis blue at the near end: come in along it, the far (yellow) end
        // lands down, blue up: 5. Against it, blue lands down: 0.
        Expect(checks, table, "lying, the near end is blue: come in along it", new List<Piece> { Lying(Pin(B, Y), 5f, 5f) }, empty, one, Blue, -1, false,
            0, 0, Pin(Y, B), false, 5, 19f, 5f / 19f);
        // The same piece read the other way round: come in against its axis.
        Expect(checks, table, "lying, the near end is yellow: come in against it", new List<Piece> { Lying(Pin(Y, B), 5f, 5f) }, empty, one, Blue, -1, false,
            0, 0, Pin(Y, B), true, 5, 19f, 5f / 19f);
        // ...and if it cannot come in that way, the only way left is worth 0.
        Nothing(checks, table, "lying, the good end cannot be reached", new List<Piece> { Lying(Pin(Y, B), 5f, Never) }, empty, one, Blue, -1, false);
        // Standing: always turned over. Yellow up lands blue up: 5. Blue up lands yellow up: 0.
        Expect(checks, table, "standing yellow up: lands blue up", new List<Piece> { Standing(Pin(B, Y), 5f) }, empty, one, Blue, -1, false,
            0, 0, Pin(Y, B), false, 5, 19f, 5f / 19f);
        Nothing(checks, table, "standing blue up: lands yellow up, worth 0", new List<Piece> { Standing(Pin(Y, B), 5f) }, empty, one, Blue, -1, false);

        // A CUP AND THE PIN IT MAKES ROOM FOR. A goal with a yellow pin on it, nobody's yellow. The cup
        // stands opaque down, so lands opaque up: it hides nothing below, 0. Then the lying pin (yellow
        // at its near end) goes in it; an opaque-up cup hides a pin's lower half, so come in against
        // it, blue up: 5. The cup's trip 5 + 3 + 6 + 9 = 23 s; the pin's, from the goal and back,
        // 4 + 3 + 4 + 9 = 20 s. 5 points in 43 s.
        var withPin = new List<Goal> { G(Nobody, true, Pin(Y, Y)) };
        var cupAndPin = new List<Piece> { Standing(OpaqueDown, 5f), Lying(Pin(Y, B), 4f, 4f) };
        float[,] cupTrips = { { 6f }, { 4f } };
        Choice pair = Expect(checks, table, "a cup, for the pin it makes room for", cupAndPin, withPin, cupTrips, Blue, -1, false,
            0, 0, OpaqueUp, false, 0, 23f, 5f / 43f);
        checks.That(pair.FollowPin == 1 && pair.FollowAgainst && pair.FollowPoints == 5 && Mathf.Abs(pair.FollowSeconds - 20f) < Within &&
                    Same(pair.FollowLandsAs, Pin(Y, B)),
            $"the cup should be ranked with pin 1, coming in against it, landing blue up, 5 points in 20 s; it was ranked with pin {pair.FollowPin}" +
            $" ({(pair.FollowAgainst ? "against" : "along")}, {AiGoalTask.Describe(pair.FollowLandsAs)}, {pair.FollowPoints} in {pair.FollowSeconds:F1} s)");
        // An opponent nearer the pin takes half off its 5; nearer the cup, half off the pair; both, a quarter is left.
        for (int which = 1; which <= 3; which++)
        {
            var some = new List<Piece> { (which & 1) != 0 ? Half(cupAndPin[0]) : cupAndPin[0], (which & 2) != 0 ? Half(cupAndPin[1]) : cupAndPin[1] };
            float left = which == 3 ? 1.25f : 2.5f;
            Choice c = Expect(checks, table, $"the pair, an opponent nearer the {(which == 1 ? "cup" : which == 2 ? "pin" : "cup and the pin")}", some, withPin, cupTrips, Blue, -1, false,
                0, 0, OpaqueUp, false, 0, 23f, left / 43f);
            checks.That(Mathf.Abs(c.Expected - left) < Within && c.FollowPoints == 5, $"that pair should be ranked by {left} points, the pin still worth 5; {c.Expected:F2} and {c.FollowPoints}");
        }
        // A pin cannot go straight on that goal (a pin on a pin), and a cup alone is worth nothing.
        Nothing(checks, table, "the cup alone, with no pin to follow", new List<Piece> { Standing(OpaqueDown, 5f) }, withPin, new float[,] { { 6f } }, Blue, -1, false);
        Nothing(checks, table, "the pin alone, on a pin", new List<Piece> { Lying(Pin(Y, B), 4f, 4f) }, withPin, new float[,] { { 4f } }, Blue, -1, false);

        // CAPPING THEIR PIN. Their red half shows on the goal. A cup standing opaque up lands opaque down
        // and hides it: 5 taken from them, in 23 s, with no pin to follow.
        var theirs = new List<Goal> { G(Nobody, true, Pin(Y, R)) };
        Choice cap = Expect(checks, table, "capping their pin", new List<Piece> { Standing(OpaqueUp, 5f) }, theirs, new float[,] { { 6f } }, Blue, -1, false,
            0, 0, OpaqueDown, false, 5, 23f, 5f / 23f);
        checks.That(cap.FollowPin == -1, $"capping their pin is worth it alone; nothing should follow (ranked with pin {cap.FollowPin})");
        // The same goal and cup to Red: it hides their own 5.
        Nothing(checks, table, "Red capping its own pin", new List<Piece> { Standing(OpaqueUp, 5f) }, theirs, new float[,] { { 6f } }, Red, -1, false);

        // HELD. It lands exactly as read: a pin blue up on an empty goal, 5 (turned over it would be 0).
        // No pickup: 0 + 2 + 9 = 11 s. And it is the only piece chosen even with a better one on the floor.
        var heldPin = new List<Piece> { HeldAs(Pin(Y, B)), Standing(Pin(B, Y), 1f) };
        Expect(checks, table, "held: lands as it is", heldPin, empty, new float[,] { { 2f }, { 1f } }, Blue, 0, false,
            0, 0, Pin(Y, B), false, 5, 11f, 5f / 11f);
        // A held cup that hides nobody's yellow is worth 0: it will do when it must go somewhere...
        var heldCup = new List<Piece> { HeldAs(OpaqueDown) };
        Expect(checks, table, "held cup worth 0, when 0 will do", heldCup, withPin, new float[,] { { 2f } }, Blue, 0, true,
            0, 0, OpaqueDown, false, 0, 11f, 0f);
        Nothing(checks, table, "held cup worth 0, when 0 will not do", heldCup, withPin, new float[,] { { 2f } }, Blue, 0, false);
        // ...but not where it hides OUR yellow (-10), and not on an empty goal, where a cup does not go.
        var ourYellow = new List<Goal> { G(Blue, true, Pin(Y, Y)), G(Nobody, true) };
        Nothing(checks, table, "held cup on our yellow, or an empty goal", heldCup, ourYellow, new float[,] { { 2f, 1f } }, Blue, 0, true);
        // Two held: a pin blue up, then an opaque-down cup over it that hides the blue: 0 in all.
        var heldTwo = new List<Piece> { new Piece { Read = Pin(Y, B), Held = true, HasThen = true, Then = OpaqueDown, SecondsAlong = 0f, SecondsAgainst = Never } };
        Expect(checks, table, "held pin and cup, the cup hiding the pin", heldTwo, empty, new float[,] { { 2f } }, Blue, 0, true,
            0, 0, Pin(Y, B), false, 0, 11f, 0f);

        // A FIELD STACK on the floor, taken whole (12-13): it lands exactly as read (AiGoalTask reads it already turned
        // over, as AiPieceProbe measured), then its second piece. A pin blue down, yellow up, then an opaque-up cup, on an
        // empty goal whose yellow is ours: the blue half in the pocket, the yellow seen through the cup's clear half, 10,
        // in 5 + 3 + 2 + 9 = 19 s. (Turned over, it would be the blue up: 5.)
        var ours = new List<Goal> { G(Blue, true) };
        var stackShowing = new List<Piece> { new Piece { Read = Pin(B, Y), Whole = true, HasThen = true, Then = OpaqueUp, SecondsAlong = 5f, SecondsAgainst = Never } };
        Expect(checks, table, "a field stack lands as it is read", stackShowing, ours, new float[,] { { 2f } }, Blue, -1, false,
            0, 0, Pin(B, Y), false, 10, 19f, 10f / 19f);
        // ...and its second piece counts: the same pin, then an opaque-DOWN cup, which hides our yellow: 10 - 10 = 0, not
        // worth a trip (the pin alone would be 10).
        var stackHiding = new List<Piece> { new Piece { Read = Pin(B, Y), Whole = true, HasThen = true, Then = OpaqueDown, SecondsAlong = 5f, SecondsAgainst = Never } };
        Nothing(checks, table, "a field stack whose cup hides our yellow", stackHiding, ours, new float[,] { { 2f } }, Blue, -1, false);
    }

    private static Choice Expect(ValidationUtil.Checks checks, StringBuilder table, string what, List<Piece> pieces, List<Goal> goals, float[,] toGoal,
        Alliance us, int only, bool takeZero, int piece, int goal, StackPiece lands, bool against, int points, float seconds, float rate)
    {
        bool found = AiGoalChoice.Choose(pieces, goals, toGoal, Costs, us, only, takeZero, out Choice c);
        bool right = found && c.Piece == piece && c.Goal == goal && Same(c.LandsAs, lands) && c.Against == against && c.Points == points &&
                     Mathf.Abs(c.Seconds - seconds) < Within && Mathf.Abs(c.Rate - rate) < 1e-5f;
        checks.That(right, $"choice, {what}: expected piece {piece} on goal {goal}, {AiGoalTask.Describe(lands)}{(against ? ", against" : "")}, " +
                           $"{points} points in {seconds:F1} s ({rate:F4}/s); got {Said(found, c)}");
        table.Append($"\n  {what}: {Said(found, c)}");
        return c;
    }

    private static void Nothing(ValidationUtil.Checks checks, StringBuilder table, string what, List<Piece> pieces, List<Goal> goals, float[,] toGoal,
        Alliance us, int only, bool takeZero)
    {
        bool found = AiGoalChoice.Choose(pieces, goals, toGoal, Costs, us, only, takeZero, out Choice c);
        checks.That(!found, $"choice, {what}: expected nothing worth choosing; got {Said(found, c)}");
        table.Append($"\n  {what}: {Said(found, c)}");
    }

    private static string Said(bool found, Choice c) => !found ? "nothing" :
        $"piece {c.Piece} on goal {c.Goal}, {AiGoalTask.Describe(c.LandsAs)}{(c.Against ? ", against" : "")}, {c.Points} points in {c.Seconds:F1} s, " +
        $"{c.Rate:F4}/s{(c.FollowPin >= 0 ? $", then pin {c.FollowPin} for {c.FollowPoints}" : "")}";

    private static bool Same(StackPiece a, StackPiece b) =>
        a.IsPin == b.IsPin && (a.IsPin ? a.Lower == b.Lower && a.Upper == b.Upper : a.OpaqueBelow == b.OpaqueBelow);

    // ---- Wiring --------------------------------------------------------------------------------

    // Taking hold of a piece, or letting go of one, other than by running an intake's motor (as
    // AiNavigationValidation holds AiPickup and AiScore to).
    private static readonly Regex GrabsDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop|SetManualInput)\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]");

    private static void Wiring(ValidationUtil.Checks checks, StringBuilder table)
    {
        var robot = new GameObject("AiGoalTaskValidation robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiRobot.MakeAi(robot);
            AiGoalTask task = robot.GetComponent<AiGoalTask>();
            checks.That(task != null && task.State == AiGoalTask.TaskState.Off,
                $"an AI robot should get a goal task, off until told to play ({(task == null ? "none" : task.State.ToString())})");
        }
        finally { Object.DestroyImmediate(robot); }

        var host = new GameObject("AiGoalTaskValidation spawner") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
            SerializedProperty own = so.FindProperty("playOnItsOwn");
            checks.That(own != null && own.propertyType == SerializedPropertyType.Boolean && !own.boolValue,
                "the test spawner should have a Play On Its Own switch, off unless set");
        }
        finally { Object.DestroyImmediate(host); }

        const string file = "Assets/Scripts/Ai/AiGoalTask.cs";
        string code = string.Join("\n", Array.ConvertAll(File.ReadAllLines(file), line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line.Substring(0, comment) : line;
        }));
        checks.That(GrabsDirectly.IsMatch("motor.SetManualInput(1f, 0f);") && GrabsDirectly.IsMatch("intake.ScoreDrop();") &&
                    !GrabsDirectly.IsMatch("intake.intakeMotor.SetInput(-1f);"),
            "the scan for working the robot directly does not recognise what it is looking for");
        Match grabs = GrabsDirectly.Match(code);
        checks.That(!grabs.Success, $"{file} works the robot directly ('{(grabs.Success ? grabs.Value : "")}'); it should only ask AiDriver, AiPickup, AiScore and the intakes' motors");
        checks.That(code.Contains("picker.PickUp(") && code.Contains("scorer.ScoreOn(") && code.Contains("driver.Reach(") && code.Contains("intakeMotor.SetInput("),
            $"{file} should fetch through AiPickup, score through AiScore, back off through AiDriver and empty through the intakes' motors; the scan cannot find it doing so");
        table.Append("\n\nWiring: an AI robot has a goal task, off; the spawner can play on its own; the task works the robot only through the AI's own controllers.");
    }
}
