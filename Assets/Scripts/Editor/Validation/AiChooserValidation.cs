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
using Offer = AiChooser.Offer;

// Checks the arithmetic under the chooser (slice 3g of Docs/Autonomous-Opponents.md):
//
//   - Choice:   AiChooser.Choose: the best points a second; the task being done counts keepBonus more, so a
//               task only a little better does not take over; a tie stays; an offer of nothing (no points,
//               no seconds, no way there) is never chosen.
//   - The end:  AiChooser.ShouldPark: never before it is time to set off, the drive to the Midfield plus
//               arriveWith before the buzzer (Connor 12-24: only the last 2-3 seconds); then it parks unless
//               the next trip still fits before the buzzer and is worth more. FitsBeforeParking and
//               KeepFitting: before it sets off, no trip that would not be over by then, but blocking.
//   - Parking:  AiChooser.ParkWorth, worked examples by hand from the manual (SC6: 8 a robot in the Midfield;
//               the Midfield goal's yellow is the alliance's with more robots there, a tie nobody's; a yellow
//               half is 10), never by calling ScoreGoal; and AiChooser.ParkSpotFor: inside the Midfield from
//               every side, and parkDepth from the Midfield goal.
//   - Stopping: each task's MayStopIn, state by state: what may be called off and what must finish.
//   - Wiring:   every AI robot gets a chooser, off; the test spawner can be told to play a whole match, and
//               the menu sets one way of playing at a time; the buzzer turns the chooser and the tasks off;
//               the chooser moves the robot only through AiDriver and the tasks.
//
// What the robot DOES with all this on a real field is AiChooserSessionValidation's (a Play session).
//
// Usage: Tools > RoboSim > Validate > Validate AI Chooser.
// Batch: -executeMethod AiChooserValidation.RunBatchValidate (editor closed).
public static class AiChooserValidation
{
    private const string Title = "Validate AI Chooser";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Chooser", false, 66)]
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

    private static Offer O(float points, float seconds, string what = "") =>
        new Offer { Points = points, Seconds = seconds, Rate = seconds > 0f ? points / seconds : 0f, What = what };

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Choice(checks, table);
        TheEnd(checks, table);
        Parking(checks, table);
        Stopping(checks, table);
        Turns(checks, table);
        Words(checks);
        Wiring(checks, table);
        return checks.Report(Title, table.ToString());
    }

    // ---- Choice --------------------------------------------------------------------------------

    private static void Choice(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nChoice (offers in points/seconds; the task being done marked *, keepBonus 0.3):");
        Offer none = Offer.Nothing("nothing");
        Pick(checks, table, "the best rate, nothing being done", -1, 0.3f, 1, O(10, 20), O(10, 10), O(5, 10));
        Pick(checks, table, "rate, not points: 10 in 20 s against 6 in 10 s", -1, 0.3f, 1, O(10, 20), O(6, 10));
        Pick(checks, table, "nothing offers anything", -1, 0.3f, -1, none, none, none, none);
        Pick(checks, table, "the one being done offers nothing: the best of the rest", 0, 0.3f, 2, none, O(5, 10), O(8, 10));
        Pick(checks, table, "being done, 1.0 a second, against 1.2 (inside the bonus): it stays", 0, 0.3f, 0, O(10, 10), O(12, 10));
        Pick(checks, table, "being done, 1.0 a second, against 1.31 (past the bonus): it switches", 0, 0.3f, 1, O(10, 10), O(13.1f, 10));
        Pick(checks, table, "the same, with no bonus: 1.2 takes over", 0, 0f, 1, O(10, 10), O(12, 10));
        Pick(checks, table, "a tie with the one being done, no bonus: it stays", 1, 0f, 1, O(10, 10), O(10, 10));
        Pick(checks, table, "a tie between two not being done: the first", -1, 0.3f, 0, O(10, 10), O(10, 10));
        Pick(checks, table, "a bonus below zero counts as none: 1.2 takes over", 0, -0.5f, 1, O(10, 10), O(12, 10));
        Pick(checks, table, "no way there (infinite seconds) is never chosen", -1, 0.3f, 1,
             new Offer { Points = 50, Seconds = float.PositiveInfinity, Rate = 50f / float.PositiveInfinity }, O(1, 10));
        Pick(checks, table, "a rate that is not a number is never chosen", -1, 0.3f, 1,
             new Offer { Points = 50, Seconds = 10, Rate = float.NaN }, O(1, 10));
        Pick(checks, table, "no points is nothing, whatever its rate says", -1, 0.3f, 1,
             new Offer { Points = 0, Seconds = 10, Rate = 5f }, O(1, 10));
        Pick(checks, table, "worth less than nothing is nothing", -1, 0.3f, -1, O(-5, 10));
        checks.That(O(10, 20).Any && !Offer.Nothing("x").Any, "an offer of points in seconds is something, Nothing is nothing");
    }

    private static void Pick(ValidationUtil.Checks checks, StringBuilder table, string what, int doing, float bonus, int expected,
                             params Offer[] offers)
    {
        int got = AiChooser.Choose(offers, doing, bonus);
        checks.That(got == expected, $"choice: {what}: expected {Name(expected)}, got {Name(got)}");
        var shown = new StringBuilder();
        for (int i = 0; i < offers.Length; i++)
            shown.Append(i == 0 ? "" : ", ").Append(i == doing ? "*" : "").Append(offers[i].Any ? $"{offers[i].Points:0.#}/{offers[i].Seconds:0.#}" : "-");
        table.Append($"\n  {what}: [{shown}] -> {Name(got)}");
    }

    private static string Name(int i) => i < 0 ? "none" : $"#{i}";

    // ---- The end of the match ------------------------------------------------------------------

    private static void TheEnd(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nThe end (remaining s, drive to the Midfield s, park worth, next trip; margin 3, getting there with 3 left):");
        Offer none = Offer.Nothing("nothing");
        // remaining, park seconds, park points, next, expected
        Park(checks, table, "a minute left, a 20 s trip: the trip", 60, 3, 8, O(10, 20), false);
        Park(checks, table, "nothing to do, 10 s left, the Midfield 3 s away: not yet (it sets off at 3 + 3)", 10, 3, 8, none, false);
        Park(checks, table, "nothing to do, 6.5 s left, 3 s away: not yet", 6.5f, 3, 8, none, false);
        Park(checks, table, "nothing to do, 6 s left, 3 s away: now (3 + 3)", 6, 3, 8, none, true);
        Park(checks, table, "nothing to do, 4 s left: now", 4, 3, 8, none, true);
        // Connor 12-24: "they go to the middle way to early". These parked before, 25 and 20 s before the end.
        Park(checks, table, "25 s left, a 20 s trip worth 5 that does not fit before the drive: not yet, it plays on", 25, 3, 8, O(5, 20), false);
        Park(checks, table, "20 s left, a 20 s trip that does not fit at all: not yet, 14 s before it sets off", 20, 3, 8, O(30, 20), false);
        Park(checks, table, "a park worth 18 with 25 s left: still not yet", 25, 3, 18, O(10, 20), false);
        // At the time to set off: the park, unless the next trip fits before the buzzer and pays more.
        Park(checks, table, "6 s left, 3 s away, a 2 s trip worth 10 that fits before the buzzer: the trip", 6, 3, 8, O(10, 2), false);
        Park(checks, table, "the same trip worth 5: the park, 8", 6, 3, 8, O(5, 2), true);
        Park(checks, table, "the same trip worth exactly 8: the trip (the park must pay MORE)", 6, 3, 8, O(8, 2), false);
        Park(checks, table, "the park worth 18 against the trip's 10: the park", 6, 3, 18, O(10, 2), true);
        Park(checks, table, "6 s left, a 4 s trip worth 30 that does not fit (margin): the park", 6, 3, 8, O(30, 4), true);
        Park(checks, table, "a park worth nothing: never", 5, 3, 0, none, false);
        Park(checks, table, "the Midfield 10 s away with 14 s left: not yet (10 + 3)", 14, 10, 8, none, false);
        Park(checks, table, "the Midfield 10 s away with 12 s left and nothing to do: go (late is better than never)", 12, 10, 8, none, true);

        // Before it sets off, only what is over by then; blocking, which stops at any time, always.
        table.Append("\n\nBefore it sets off (remaining s, drive s, trip s; margin 3, getting there with 3 left):");
        Fits(checks, table, "30 s left, 3 s away, a 20 s trip: over at 7 s left, before it sets off at 6", 30, 3, O(5, 20), true);
        Fits(checks, table, "a 21 s trip: over exactly as it sets off", 30, 3, O(5, 21), true);
        Fits(checks, table, "a 22 s trip: not over in time", 30, 3, O(5, 22), false);
        Fits(checks, table, "15 s left, a 10 s trip: not over in time", 15, 3, O(5, 10), false);
        Fits(checks, table, "60 s left, 10 s away, a 40 s trip", 60, 10, O(5, 40), true);
        Fits(checks, table, "nothing offered: nothing fits", 60, 3, none, false);

        var offers = new[] { O(5, 20, "goal"), O(10, 15, "Toggle"), O(20, 25, "load"), O(10, 40, "block") };
        var into = new Offer[4];
        bool took = AiChooser.KeepFitting(offers, into, 30f, 3f, 3f, 3f);
        checks.That(took && into[0].Any && into[1].Any && !into[2].Any && into[AiChooser.BlockTask].Any,
            $"before it sets off: of a 20 s goal trip, a 15 s Toggle, a 25 s load and a 40 s block with 30 s left, the load is taken out and " +
            $"the block kept (took {took}: {string.Join(", ", Array.ConvertAll(into, o => o.Any ? "kept" : "out"))})");
        int bestAll = AiChooser.Choose(offers, -1, 0.3f), bestFitting = AiChooser.Choose(into, -1, 0.3f);
        checks.That(bestAll == 2 && bestFitting == 1,
            $"before it sets off: the best of what fits is taken, the Toggle, not the load worth more a second (all: {Name(bestAll)}, " +
            $"fitting: {Name(bestFitting)})");
        bool late = AiChooser.KeepFitting(offers, into, 6f, 3f, 3f, 3f);
        checks.That(!late && Array.TrueForAll(into, o => o.Any),
            $"at the time to set off nothing is taken out: ShouldPark weighs the next trip then (took {late})");
        bool none2 = AiChooser.KeepFitting(offers, into, 120f, 3f, 3f, 3f);
        checks.That(!none2 && Array.TrueForAll(into, o => o.Any), $"two minutes left, everything fits (took {none2})");

        // SG7, no defence in autonomous: blocking is not asked then; everything else is, and blocking is in every other period.
        var phases = (MatchClock.Phase[])Enum.GetValues(typeof(MatchClock.Phase));
        var wrong = new List<string>();
        foreach (MatchClock.Phase phase in phases)
            for (int task = 0; task < AiChooser.TaskNames.Length; task++)
            {
                bool expected = !(task == AiChooser.BlockTask && phase == MatchClock.Phase.Autonomous);
                if (AiChooser.MayOffer(task, phase) != expected) wrong.Add($"{AiChooser.TaskNames[task]} in {phase}");
            }
        checks.That(wrong.Count == 0 && phases.Length == 6,
            $"in autonomous every task is asked but blocking, and blocking is asked in every other period ({phases.Length} periods; " +
            $"wrong: {(wrong.Count > 0 ? string.Join(", ", wrong) : "none")})");
        table.Append("\n  of a 20 s goal trip, a 15 s Toggle, a 25 s load worth 20 and a 40 s block, 30 s left: " +
                     string.Join(", ", Array.ConvertAll(AiChooser.TaskNames, n => n)) + " -> " +
                     (AiChooser.KeepFitting(offers, into, 30f, 3f, 3f, 3f) ? string.Join(", ", Array.ConvertAll(into, o => o.Any ? "kept" : "out")) : "all kept"));
    }

    private static void Park(ValidationUtil.Checks checks, StringBuilder table, string what, float remaining, float parkSeconds,
                             float parkPoints, Offer next, bool expected)
    {
        bool got = AiChooser.ShouldPark(remaining, parkSeconds, parkPoints, next, 3f, 3f);
        checks.That(got == expected, $"the end: {what}: expected {(expected ? "park" : "not")}, got {(got ? "park" : "not")}");
        table.Append($"\n  {what}: {(got ? "PARK" : "carry on")}");
    }

    private static void Fits(ValidationUtil.Checks checks, StringBuilder table, string what, float remaining, float parkSeconds, Offer trip,
                             bool expected)
    {
        bool got = AiChooser.FitsBeforeParking(trip, remaining, parkSeconds, 3f, 3f);
        checks.That(got == expected, $"before it sets off: {what}: expected {(expected ? "fits" : "not")}, got {(got ? "fits" : "not")}");
        table.Append($"\n  {what}: {(got ? "fits" : "not")}");
    }

    // ---- Parking --------------------------------------------------------------------------------

    private static void Parking(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nParking (what one more robot in the Midfield is worth to the alliance parking it):");
        var yy = new[] { Pin(Y, Y) };                       // a yellow upper half shows: 1 yellow
        var capped = new[] { Pin(Y, Y), OpaqueDown };       // the cup hides it: none
        var ry = new[] { Pin(R, Y) };                       // 1 yellow
        var two = new[] { Pin(Y, Y), OpaqueUp, Pin(Y, Y) }; // 2 yellow showing
        var empty = new StackPiece[0];

        Worth(checks, table, "blue, nobody there, a yellow pin on the Midfield goal: 8 and the yellow, 10", yy, 0, 0, Blue, 18);
        Worth(checks, table, "blue, one red there (red owns the yellow): a tie takes it off red, 8 + 10", yy, 0, 1, Blue, 18);
        Worth(checks, table, "blue, one blue there already: blue owns it already, 8", yy, 1, 0, Blue, 8);
        Worth(checks, table, "blue, two red there: red keeps it, 8", yy, 0, 2, Blue, 8);
        Worth(checks, table, "blue, one blue and one red there: from a tie to blue, 8 + 10", yy, 1, 1, Blue, 18);
        Worth(checks, table, "red, nobody there: the same as blue, 18", yy, 0, 0, Red, 18);
        Worth(checks, table, "red, one blue there: 18", yy, 0, 1, Red, 18);
        Worth(checks, table, "the yellow hidden under an opaque cup: 8", capped, 0, 0, Blue, 8);
        Worth(checks, table, "a red and yellow pin, yellow up: its yellow, 18", ry, 0, 0, Blue, 18);
        Worth(checks, table, "two yellow halves showing, one red there: from red to nobody, 8 + 20", two, 0, 1, Blue, 28);
        Worth(checks, table, "an empty Midfield goal: 8", empty, 0, 0, Blue, 8);
        Worth(checks, table, "no Midfield goal at all: 8", null, 0, 0, Blue, 8);
        Worth(checks, table, "no alliance: nothing", yy, 0, 0, Nobody, 0);

        // Where it parks: inside the Midfield from every side, and parkDepth from the field centre.
        var centre = new Vector2(0f, 5.905f);
        const float depth = 3.5f;
        float corner = FieldLayout.MidfieldInnerHalfWidth * Mathf.Sqrt(2f);
        float worstInside = float.PositiveInfinity, worstDepth = 0f;
        for (int a = 0; a < 360; a += 15)
        {
            Vector2 robot = centre + new Vector2(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad)) * 12f;
            Vector2 spot = AiChooser.ParkSpotFor(centre, robot, depth);
            float l1 = Mathf.Abs(spot.x - centre.x) + Mathf.Abs(spot.y - centre.y);
            worstInside = Mathf.Min(worstInside, (corner - l1) / Mathf.Sqrt(2f));     // to the nearest side, square to it
            worstDepth = Mathf.Max(worstDepth, Mathf.Abs((spot - centre).magnitude - depth));
            float toward = Vector2.Dot((spot - centre).normalized, (robot - centre).normalized);
            if (toward < 0.999f) { checks.That(false, $"parking: from {a} degrees the spot is not on the robot's side of the centre"); break; }
        }
        checks.That(worstInside >= 0.5f, $"parking: from every side, the middle of the wheels stands inside the Midfield by 0.5 or more (worst {worstInside:F2})");
        checks.That(worstDepth < 1e-3f, $"parking: from every side the spot is {depth} from the Midfield goal (worst off {worstDepth:F4})");
        Vector2 still = AiChooser.ParkSpotFor(centre, centre, depth);
        checks.That(Mathf.Abs((still - centre).magnitude - depth) < 1e-3f, "parking: a robot already on the centre still gets a spot parkDepth out");
        table.Append($"\n  the spot, from 24 sides: inside the Midfield by {worstInside:F2} at worst, {depth} from its goal");
    }

    private static void Worth(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[] stack, int oursIn, int theirsIn,
                              Alliance us, int expected)
    {
        int got = AiChooser.ParkWorth(stack, oursIn, theirsIn, us);
        checks.That(got == expected, $"parking: {what}: expected {expected}, got {got}");
        table.Append($"\n  {what}: {got}");
    }

    // ---- Stopping -------------------------------------------------------------------------------

    private static void Stopping(ValidationUtil.Checks checks, StringBuilder table)
    {
        // Goal task: on its way to a piece yes, closing on it no; backing off yes, unless holding; scoring and emptying no.
        var pick = AiPickup.PickupState.Approaching;
        Stop(checks, "goal: off", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Off, AiPickup.PickupState.Idle, false), true);
        Stop(checks, "goal: waiting", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Waiting, AiPickup.PickupState.Idle, false), true);
        Stop(checks, "goal: fetching, on its way", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Fetching, pick, false), true);
        Stop(checks, "goal: fetching, closing on the piece", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Fetching, AiPickup.PickupState.Closing, false), false);
        Stop(checks, "goal: backing off, holding nothing", AiGoalTask.MayStopIn(AiGoalTask.TaskState.BackingOff, AiPickup.PickupState.Idle, false), true);
        Stop(checks, "goal: backing off to score what it holds", AiGoalTask.MayStopIn(AiGoalTask.TaskState.BackingOff, AiPickup.PickupState.Idle, true), false);
        Stop(checks, "goal: scoring", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Scoring, AiPickup.PickupState.Idle, true), false);
        Stop(checks, "goal: emptying", AiGoalTask.MayStopIn(AiGoalTask.TaskState.Emptying, AiPickup.PickupState.Idle, true), false);

        foreach (AiToggleTask.TaskState s in Enum.GetValues(typeof(AiToggleTask.TaskState)))
        {
            bool may = s == AiToggleTask.TaskState.Off || s == AiToggleTask.TaskState.Waiting || s == AiToggleTask.TaskState.Going ||
                       s == AiToggleTask.TaskState.Facing;
            Stop(checks, $"Toggle: {s}", AiToggleTask.MayStopIn(s), may);
        }
        foreach (AiLoadTask.TaskState s in Enum.GetValues(typeof(AiLoadTask.TaskState)))
        {
            bool may = s == AiLoadTask.TaskState.Off || s == AiLoadTask.TaskState.Waiting || s == AiLoadTask.TaskState.Going ||
                       s == AiLoadTask.TaskState.Facing;
            Stop(checks, $"match load: {s}, turning", AiLoadTask.MayStopIn(s, false), may);
        }
        Stop(checks, "match load: Facing, turned and about to roll in", AiLoadTask.MayStopIn(AiLoadTask.TaskState.Facing, true), false);
        foreach (AiBlockTask.TaskState s in Enum.GetValues(typeof(AiBlockTask.TaskState)))
            Stop(checks, $"block: {s}", AiBlockTask.MayStopIn(s, false), s != AiBlockTask.TaskState.BackingOff);
        Stop(checks, "block: guarding, touching a robot it pins (a count running)", AiBlockTask.MayStopIn(AiBlockTask.TaskState.Guarding, true), false);
        table.Append("\n\nStopping: goal on its way to a piece or waiting; Toggle on its way or turning; match load on its way or turning; " +
                     "block any time but pinning or backing off. Never a strike, a load, a score.");
    }

    private static void Stop(ValidationUtil.Checks checks, string what, bool got, bool expected)
        => checks.That(got == expected, $"stopping: {what}: expected {(expected ? "may stop" : "must finish")}, got {(got ? "may stop" : "must finish")}");

    // ---- Turns (AiPriceTurn, slice 4c) -----------------------------------------------------------

    // Runs `robots` robots that want their turn on every step, `perFrame` steps to a drawn frame, and says who got
    // it in each frame. A robot wants none on the steps `quiet` names.
    private static List<List<int>> TakeTurns(int robots, int frames, int perFrame, Func<int, int, bool> quiet = null)
    {
        var turn = new AiPriceTurn();
        object[] who = new object[robots];
        for (int i = 0; i < robots; i++) who[i] = new object();
        var got = new List<List<int>>();
        int step = 0;
        for (int f = 0; f < frames; f++)
        {
            got.Add(new List<int>());
            for (int s = 0; s < perFrame; s++, step++)
                for (int i = 0; i < robots; i++)
                    if ((quiet == null || !quiet(i, step)) && turn.Take(who[i], f, step * 0.01f, 0.01f)) got[f].Add(i);
        }
        return got;
    }

    // Its job in a word, for its name plate: what it is doing, not which task runs.
    private static void Words(ValidationUtil.Checks checks)
    {
        object goal = new object(), loader = new object();
        var none = default(AiAssignment.Job);
        var toGoal = new AiAssignment.Job { Goal = goal };
        void Says(string what, string got, string expected) => checks.That(got == expected, $"word: {what}: '{expected}' (got '{got}')");
        const AiChooser.Phase On = AiChooser.Phase.Choosing;
        Says("not playing, a job left over", AiChooser.WordFor(AiChooser.Phase.Off, 0, false, toGoal), "");
        Says("the goal task", AiChooser.WordFor(On, 0, false, toGoal), "Goal");
        Says("the goal task with no goal picked", AiChooser.WordFor(On, 0, false, none), "Goal");
        Says("the Toggle task", AiChooser.WordFor(On, 1, false, new AiAssignment.Job { Toggle = new object() }), "Toggle");
        Says("at the loader, its goal picked already", AiChooser.WordFor(On, 2, false, new AiAssignment.Job { Goal = goal, Loader = loader }), "Loading");
        Says("the load on its way to the goal", AiChooser.WordFor(On, 2, false, toGoal), "Goal");
        Says("the block task", AiChooser.WordFor(On, 3, false, new AiAssignment.Job { Opponent = new object() }), "Blocking");
        Says("a task with nothing on", AiChooser.WordFor(On, 1, true, none), "Waiting");
        Says("no task", AiChooser.WordFor(On, -1, true, none), "Waiting");
        Says("no task, a score still finishing", AiChooser.WordFor(On, -1, true, toGoal), "Goal");
        Says("parking", AiChooser.WordFor(AiChooser.Phase.Parking, -1, true, none), "Parking");
        Says("parked", AiChooser.WordFor(AiChooser.Phase.Parked, -1, true, none), "Parking");
    }

    private static void Turns(ValidationUtil.Checks checks, StringBuilder table)
    {
        string Said(List<List<int>> got) => string.Join(" ", got.ConvertAll(f => f.Count == 0 ? "-" : string.Join("+", f)));
        foreach (int perFrame in new[] { 1, 3, 4 })
        {
            List<List<int>> three = TakeTurns(3, 12, perFrame);
            checks.That(three.TrueForAll(f => f.Count == 1),
                $"three robots wanting to ask all the time, {perFrame} steps a frame: exactly one should in each drawn frame (got {Said(three)})");
            bool inOrder = true;
            for (int f = 3; f < three.Count; f++) inOrder &= three[f].Count == 1 && three[f - 3].Count == 1 && three[f][0] == three[f - 3][0];
            for (int f = 2; f < three.Count; f++) inOrder &= new HashSet<int> { three[f - 2][0], three[f - 1][0], three[f][0] }.Count == 3;
            checks.That(inOrder, $"...and each should get every third turn, {perFrame} steps a frame (got {Said(three)})");
        }
        List<List<int>> alone = TakeTurns(1, 6, 3);
        checks.That(alone.TrueForAll(f => f.Count == 1), $"a robot on its own should get a turn every drawn frame (got {Said(alone)})");

        // The robot next in line stops wanting its turn, from the second frame on: the others go on without it.
        List<List<int>> gone = TakeTurns(3, 10, 3, (who, step) => who == 1 && step >= 1);
        checks.That(gone.TrueForAll(f => !f.Contains(1)) && gone.TrueForAll(f => f.Count == 1),
            $"a robot that stops wanting its turn should hold nobody up (got {Said(gone)})");

        // A robot that starts wanting a turn late waits for the two before it, and no longer.
        List<List<int>> late = TakeTurns(3, 10, 1, (who, step) => who == 2 && step < 4);
        int first = late.FindIndex(f => f.Contains(2));
        checks.That(first >= 4 && first <= 6, $"a robot that joins at frame 4 should have its turn by frame 6 (got {Said(late)})");
        table.Append("\n\nTurns: one asking a drawn frame at 1, 3 and 4 steps a frame, the robots in rotation; one that stops wanting its turn holds nobody up.");
    }

    // ---- Wiring ---------------------------------------------------------------------------------

    private static readonly Regex WorksDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop|SetManualInput|AddTorque|AddForce|SetInput)\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]|\.(angularVelocity|linearVelocity|rotation|position)\s*=[^=]");

    private static void Wiring(ValidationUtil.Checks checks, StringBuilder table)
    {
        var robot = new GameObject("AiChooserValidation robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiRobot.MakeAi(robot);
            AiChooser chooser = robot.GetComponent<AiChooser>();
            checks.That(chooser != null && chooser.State == AiChooser.Phase.Off,
                $"an AI robot should get a chooser, off until told to play ({(chooser == null ? "none" : chooser.State.ToString())})");
            checks.That(robot.GetComponent<AiGoalTask>() is AiChooser.ITask && robot.GetComponent<AiToggleTask>() is AiChooser.ITask &&
                        robot.GetComponent<AiLoadTask>() is AiChooser.ITask && robot.GetComponent<AiBlockTask>() is AiChooser.ITask,
                "every one of the four tasks answers the chooser");
        }
        finally { Object.DestroyImmediate(robot); }

        var host = new GameObject("AiChooserValidation spawner") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
            SerializedProperty whole = so.FindProperty("playWholeMatch");
            checks.That(whole != null && whole.propertyType == SerializedPropertyType.Boolean && !whole.boolValue,
                "the test spawner should have a Play Whole Match switch, off unless set");
            bool oneAtATime = true;
            foreach (string mode in AddTestAiRobot.Modes)
            {
                foreach (string m in AddTestAiRobot.Modes) so.FindProperty(m).boolValue = true;
                AddTestAiRobot.OnlyMode(so, mode);
                foreach (string m in AddTestAiRobot.Modes) oneAtATime &= so.FindProperty(m).boolValue == (m == mode);
            }
            checks.That(oneAtATime && AddTestAiRobot.Modes.Length == 6,
                "each Add Test AI Robot menu sets its own way of playing and clears the other five");
        }
        finally { Object.DestroyImmediate(host); }

        // The buzzer: the chooser and every task go off with the rest of the game's drivers.
        string clock = Code("Assets/Scripts/Match/MatchClock.cs");
        int buzz = clock.IndexOf("private void Buzz()", StringComparison.Ordinal);
        string buzzer = buzz >= 0 ? clock.Substring(buzz) : "";
        bool allOff = true;
        foreach (string type in new[] { "AiChooser", "AiGoalTask", "AiToggleTask", "AiLoadTask", "AiBlockTask" })
            allOff &= Regex.IsMatch(buzzer, $@"FindObjectsByType<{type}>\(\)\)\s*\w+\.enabled\s*=\s*false");
        checks.That(buzz >= 0 && allOff, "the buzzer (MatchClock.Buzz) switches off the chooser and all four tasks");

        const string file = "Assets/Scripts/Ai/AiChooser.cs";
        string code = Code(file);
        checks.That(WorksDirectly.IsMatch("motor.SetManualInput(1f, 0f);") && WorksDirectly.IsMatch("body.angularVelocity = v;") &&
                    !WorksDirectly.IsMatch("if (a.position == b) driver.Stop();"),
            "the scan for moving things directly does not recognise what it is looking for");
        Match works = WorksDirectly.Match(code);
        checks.That(!works.Success, $"{file} moves something directly ('{(works.Success ? works.Value : "")}'); it should only ask AiDriver and the tasks");
        checks.That(code.Contains("driver.DriveTo(") && code.Contains(".Begin(forget)") && code.Contains(".Stop()"),
            $"{file} should park through AiDriver and run the tasks through Begin and Stop; the scan cannot find it doing so");
        table.Append("\n\nWiring: an AI robot has a chooser, off; the spawner can play a whole match, one way at a time; the buzzer " +
                     "switches the chooser and the tasks off; the chooser moves the robot only through AiDriver and the tasks.");
    }

    // The file's code with its comments taken out.
    private static string Code(string file) => string.Join("\n", Array.ConvertAll(File.ReadAllLines(file), line =>
    {
        int comment = line.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 ? line.Substring(0, comment) : line;
    }));
}
