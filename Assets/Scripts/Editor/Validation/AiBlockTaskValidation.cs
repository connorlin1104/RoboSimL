using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Object = UnityEngine.Object;
using Footprint = AiBlockTask.Footprint;
using HoldCount = AiBlockTask.HoldCount;

// Checks the arithmetic under the block task (slice 3f of Docs/Autonomous-Opponents.md):
//
//   - Heading:   AiBlockTask.HeadingCost and HeadingFor, the goal an opponent is heading for. Still, the
//                nearest; moving, the nearest along its way (a goal square to its way counts 3 times as
//                far, one behind it 5 times); the goal already guessed is kept until another costs under
//                stickWith of it; goals it has nothing for are never guessed.
//   - Spot:      AiBlockTask.GuardSpot, guardRadius out from the goal's axis on the line to the opponent.
//   - Touching:  AiBlockTask.Gap between two footprints, nose to nose, side by side, overlapping, and
//                one turned 45 degrees (worked by hand along each side's direction); and a square turned
//                45 degrees off another's corner, whose gap only its OWN sides show.
//   - Holding:   AiBlockTask.HoldCount, GG17 as a timeline: a count starts only on a hold, runs on through
//                a bump, ends a tile apart or a tile moved, and a hold inside the 5-count after it carries
//                the old count on; after the 5-count a hold starts a new one.
//   - Worth:     AiBlockTask.WorthTo and WorthOfLoad, what a piece (or the pieces, the bottom one first, as far
//                as each nests on the one before) an opponent carries would do for THEM on a goal, the
//                better way up for them; each value by hand from the manual's rules (a pin half 5 to its
//                colour, a yellow half 10 to its owner; the bottom pin's lower half hidden in the pocket; a
//                cup's opaque half hides the pin half inside it), never by calling ScoreGoal.
//   - Goals:     AiBlockTask.MayGuard (SG9): only the neutral goals and the Midfield goal, never the
//                opponent's alliance goal (nor ours, which it may not score on), on both field scenes.
//   - Zones:     AiBlockTask.LoadZone (SG13): each loader's tape out to the walls it stands against, on
//                both field scenes; a robot parked at the loader is in it, one in the middle is not.
//   - Pinning:   AiBlockTask.WayOutShut (GG17) against the lite field's real walls: a v3 with its tail on a
//                wall and the blocker at its nose is pinned, and nosed into one with the blocker behind
//                it; with a wall along its side, in the open, or a third of a unit off the wall, it is not.
//   - Pushed:    AiBlockTask.PushMeetsFixed (following on purpose) against the same walls: side first into a wall,
//                square or 45 degrees off, counts; pushed along it, or a third of a unit off it, does not.
//   - Choice:    Option.Rate, worth times odds over seconds; and OddsAt, the odds scaled by Aggression.
//   - Wiring:    every AI robot gets a block task, off; the test spawner can be told to block; the task
//                moves the robot only through AiDriver.
//
// What the robot DOES with all this on a real field is AiBlockTaskSessionValidation's (a Play session).
//
// Usage: Tools > RoboSim > Validate > Validate AI Block Task.
// Batch: -executeMethod AiBlockTaskValidation.RunBatchValidate (editor closed).
public static class AiBlockTaskValidation
{
    private const string Title = "Validate AI Block Task";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Block Task", false, 64)]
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
    private static StackPiece ClearDown => StackPiece.Cup(opaqueBelow: false);

    // 654V_v3's footprint about the middle of its wheels (AiDriver, measured): 2.58 ahead, 2.84 behind, 1.79 each side.
    private static Footprint V3(Vector2 middle, Vector2 forward)
        => new Footprint { Middle = middle, Forward = forward.normalized, Ahead = 2.58f, Behind = 2.84f, Side = 1.79f };

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Heading(checks, table);
        Spot(checks, table);
        Touching(checks, table);
        Holding(checks, table);
        Worth(checks, table);
        Choice(checks, table);
        Scenes(checks, table);
        Wiring(checks, table);
        return checks.Report(Title, table.ToString());
    }

    private static bool Near(float a, float b, float within = 0.001f) => Mathf.Abs(a - b) <= within;

    // ---- Heading -------------------------------------------------------------------------------

    private static void Heading(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("Heading (an opponent at (0, 0); moving means 1 unit/s or more):");
        var east = new Vector2(10f, 0f);   // 10 away, straight along +x
        var north = new Vector2(0f, 6f);   // 6 away, square to +x

        CostIs(checks, table, "still, a goal 10 away", Vector2.zero, new Vector2(0.5f, 0f), east, 10f);
        CostIs(checks, table, "moving straight at a goal 10 away", Vector2.zero, new Vector2(3f, 0f), east, 10f);
        CostIs(checks, table, "moving square to a goal 6 away", Vector2.zero, new Vector2(3f, 0f), north, 18f);   // 6 x (1 + 2)
        CostIs(checks, table, "moving straight away from a goal 10 away", Vector2.zero, new Vector2(-3f, 0f), east, 50f);   // 10 x (1 + 4)
        CostIs(checks, table, "at exactly 1 unit/s (moving), square to a goal 10 away", Vector2.zero, new Vector2(0f, 1f), east, 30f);   // 10 x (1 + 2)

        var both = new[] { east, north };
        var all = new[] { true, true };
        GuessIs(checks, table, "still: the nearer goal", both, all, new Vector2(0.5f, 0f), -1, 1);
        GuessIs(checks, table, "moving along +x: the goal ahead, though farther", both, all, new Vector2(3f, 0f), -1, 0);
        GuessIs(checks, table, "moving along -x: the goal square to it, not the one behind", both, all, new Vector2(-3f, 0f), -1, 1);
        GuessIs(checks, table, "a goal it has nothing for is never guessed", both, new[] { false, true }, new Vector2(3f, 0f), -1, 1);
        GuessIs(checks, table, "nothing for any goal: none", both, new[] { false, false }, new Vector2(3f, 0f), -1, -1);

        // Stickiness: goals 5 and 6 away, still; the 6 is the current guess. 5 >= 0.8 x 6 = 4.8: kept.
        var close = new[] { new Vector2(5f, 0f), new Vector2(0f, 6f) };
        GuessIs(checks, table, "the current guess is kept when the other is not clearly nearer (5 against 6)", close, all, Vector2.zero, 1, 1);
        var closer = new[] { new Vector2(4f, 0f), new Vector2(0f, 6f) };
        GuessIs(checks, table, "...and given up when it is (4 against 6, under 4.8)", closer, all, Vector2.zero, 1, 0);
        GuessIs(checks, table, "a current guess it now has nothing for is given up", close, new[] { true, false }, Vector2.zero, 1, 0);
    }

    private static void CostIs(ValidationUtil.Checks checks, StringBuilder table, string what, Vector2 at, Vector2 velocity, Vector2 goal, float expected)
    {
        float got = AiBlockTask.HeadingCost(at, velocity, goal, 1f);
        checks.That(Near(got, expected), $"Heading: {what} should cost {expected:F2} (got {got:F2})");
        table.Append($"\n  {what,-60} cost {got,6:F2}");
    }

    private static void GuessIs(ValidationUtil.Checks checks, StringBuilder table, string what, Vector2[] goals, bool[] candidate,
        Vector2 velocity, int current, int expected)
    {
        int got = AiBlockTask.HeadingFor(Vector2.zero, velocity, goals, candidate, current, 1f, 0.8f);
        checks.That(got == expected, $"Heading: {what}: should guess goal {expected} (got {got})");
        table.Append($"\n  {what,-80} goal {got}");
    }

    // ---- Spot ----------------------------------------------------------------------------------

    private static void Spot(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nSpot (the goal at (6, -6), 4.5 out):");
        var goal = new Vector2(6f, -6f);
        SpotIs(checks, table, "the opponent straight up the field", goal, new Vector2(6f, 4f), new Vector2(6f, -1.5f));
        SpotIs(checks, table, "the opponent off to the side", goal, new Vector2(-2f, -6f), new Vector2(1.5f, -6f));
        SpotIs(checks, table, "the opponent on a diagonal", goal, new Vector2(9f, -2f), new Vector2(6f + 2.7f, -6f + 3.6f));   // 3-4-5 x 0.9
        SpotIs(checks, table, "the opponent on the goal: somewhere 4.5 out, not NaN", goal, goal, new Vector2(10.5f, -6f));
    }

    private static void SpotIs(ValidationUtil.Checks checks, StringBuilder table, string what, Vector2 goal, Vector2 opponent, Vector2 expected)
    {
        Vector2 got = AiBlockTask.GuardSpot(goal, opponent, 4.5f);
        checks.That((got - expected).magnitude < 0.001f, $"Spot: {what} should be {expected} (got {got})");
        table.Append($"\n  {what,-56} ({got.x:F2}, {got.y:F2})");
    }

    // ---- Touching ------------------------------------------------------------------------------

    private static void Touching(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nTouching (two v3 footprints, 2.58 ahead, 2.84 behind, 1.79 each side):");
        GapIs(checks, table, "nose to nose, middles 8 apart", V3(Vector2.zero, Vector2.right), V3(new Vector2(8f, 0f), Vector2.left), 8f - 2.58f - 2.58f);
        GapIs(checks, table, "side by side, middles 5 apart", V3(Vector2.zero, Vector2.right), V3(new Vector2(0f, 5f), Vector2.right), 5f - 3.58f);
        GapIs(checks, table, "nose to tail, middles 5 apart", V3(Vector2.zero, Vector2.right), V3(new Vector2(5f, 0f), Vector2.right), 5f - 2.58f - 2.84f);
        // Turned 45 degrees, 10 along x: its corners reach x = 10 - (2.84 + 1.79) / sqrt 2 = 6.726, against 2.58.
        GapIs(checks, table, "one turned 45 degrees, middles 10 apart along x", V3(Vector2.zero, Vector2.right),
            V3(new Vector2(10f, 0f), new Vector2(1f, 1f)), 10f - (2.84f + 1.79f) / Mathf.Sqrt(2f) - 2.58f);
        float a = AiBlockTask.Gap(V3(Vector2.zero, Vector2.right), V3(new Vector2(8f, 0f), Vector2.left));
        float b = AiBlockTask.Gap(V3(new Vector2(8f, 0f), Vector2.left), V3(Vector2.zero, Vector2.right));
        checks.That(Near(a, b), $"Touching: the gap should be the same either way round ({a:F3}, {b:F3})");
        // Two 2 x 2 squares, the second turned 45 degrees, its middle at (2.2, 2.2), off the first's corner.
        // Along the first's sides they overlap by 0.21; along the second's they are 1.2 sqrt 2 - 1 = 0.697 apart.
        var square = new Footprint { Middle = Vector2.zero, Forward = Vector2.up, Ahead = 1f, Behind = 1f, Side = 1f };
        var diamond = new Footprint { Middle = new Vector2(2.2f, 2.2f), Forward = new Vector2(1f, 1f).normalized, Ahead = 1f, Behind = 1f, Side = 1f };
        GapIs(checks, table, "a square turned 45 deg off another's corner", square, diamond, 1.2f * Mathf.Sqrt(2f) - 1f);
        GapIs(checks, table, "...the other way round", diamond, square, 1.2f * Mathf.Sqrt(2f) - 1f);
    }

    private static void GapIs(ValidationUtil.Checks checks, StringBuilder table, string what, Footprint x, Footprint y, float expected)
    {
        float got = AiBlockTask.Gap(x, y);
        checks.That(Near(got, expected, 0.002f), $"Touching: {what}: the gap should be {expected:F3} (got {got:F3})");
        table.Append($"\n  {what,-52} gap {got,7:F3}");
    }

    // ---- Holding -------------------------------------------------------------------------------

    private static void Holding(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nHolding (GG17, a tile = 6.1, a 5-count after each count):");
        const float tile = 6.1f, off = 5f;
        Vector2 us = Vector2.zero, them = new Vector2(5f, 0f);
        var count = new HoldCount();

        count.Step(0f, false, 0.05f, us, them, tile, off);
        Is(checks, table, "touching but nothing held (they can back away): no count", count, false, 0f);
        count.Step(1f, true, 0.05f, us, them, tile, off);
        Is(checks, table, "a hold at 1 s starts a count", count, true, 0f);
        count.Step(2f, true, 0.05f, us, them, tile, off);
        Is(checks, table, "...1 s of it at 2 s", count, true, 1f);
        count.Step(3f, false, 0.5f, us, them, tile, off);
        Is(checks, table, "a bump apart (0.5) at 3 s: the count runs on", count, true, 2f);
        count.Step(3.5f, false, 6.2f, us, them, tile, off);
        Is(checks, table, "a tile apart at 3.5 s: the count ends where it was", count, false, 2f);
        checks.That(Near(count.HandsOffUntil, 8.5f), $"Holding: the 5-count should run to 8.5 s (got {count.HandsOffUntil:F2})");
        count.Step(5f, true, 0.05f, us, them, tile, off);
        Is(checks, table, "a hold at 5 s, inside the 5-count: the old count carries on", count, true, 2f);
        count.Step(6f, true, 0.05f, us, them, tile, off);
        Is(checks, table, "...to 3 s at 6 s", count, true, 3f);
        count.Step(6.5f, true, 0.05f, us, new Vector2(5f, 6.2f), tile, off);
        Is(checks, table, "they moved a tile from where the count began, at 6.5 s: it ends", count, false, 3f);
        count.Step(12f, true, 0.05f, us, them, tile, off);
        Is(checks, table, "a hold at 12 s, after the 5-count: a new count", count, true, 0f);
        count.Step(13f, true, 0.05f, new Vector2(-6.2f, 0f), them, tile, off);
        Is(checks, table, "this robot moved a tile at 13 s: it ends", count, false, 0f);
    }

    private static void Is(ValidationUtil.Checks checks, StringBuilder table, string what, HoldCount count, bool counting, float elapsed)
    {
        checks.That(count.Counting == counting && Near(count.Elapsed, elapsed),
            $"Holding: {what}: counting {counting}, {elapsed:F1} s (got {count.Counting}, {count.Elapsed:F2} s)");
        table.Append($"\n  {what,-72} {(count.Counting ? "counting" : "not counting")} {count.Elapsed:F1} s");
    }

    // ---- Worth ---------------------------------------------------------------------------------

    private static void Worth(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nWorth (to the opponent, the better way up for it):");
        var empty = new StackPiece[0];
        // A red/yellow pin alone into the empty pocket: its lower half hidden there, its upper half shows.
        WorthIs(checks, table, "red holds a red/yellow pin, empty goal, nobody's yellow: red up", empty, Pin(R, Y), Nobody, Red, 5);
        WorthIs(checks, table, "...red's yellow: yellow up", empty, Pin(R, Y), Red, Red, 10);
        WorthIs(checks, table, "...blue's yellow: red up (yellow up would give blue 10)", empty, Pin(R, Y), Blue, Red, 5);
        WorthIs(checks, table, "blue holds a blue/yellow pin, empty goal, blue's yellow", empty, Pin(B, Y), Blue, Blue, 10);
        WorthIs(checks, table, "a pin onto a pin does not go: nothing", new[] { Pin(Y, Y) }, Pin(R, Y), Red, Red, 0);
        WorthIs(checks, table, "a cup onto the empty pocket does not go: nothing", empty, OpaqueDown, Red, Red, 0);
        // A cup onto a pin showing blue: opaque down hides the blue half, taking 5 from blue; clear down hides nothing.
        WorthIs(checks, table, "red holds a cup, onto a pin showing blue: opaque down takes blue's 5", new[] { Pin(Y, B) }, ClearDown, Nobody, Red, 5);
        // A pin into a cup whose upper half is opaque (clear down): its lower half hidden there, its upper half shows.
        WorthIs(checks, table, "blue holds a blue/yellow pin, into a cup over a red pin: blue up", new[] { Pin(Y, R), ClearDown }, Pin(B, Y), Nobody, Blue, 5);

        // The whole load (Connor 12-12): every neutral goal starts with a yellow pin on it, so the first piece alone was
        // never worth anything. A cup onto the yellow pin hides nothing anybody owns; the pin onto the cup shows its red
        // half (into a cup whose opaque half is up, its lower half hidden; into one whose clear half is up, its red half
        // lower and seen through it): 5 either way, never 10 (one red half).
        var yellowPin = new[] { Pin(Y, Y) };
        LoadIs(checks, table, "red carries a cup then a red/yellow pin, onto a yellow pin, nobody's yellow: the pin counts", yellowPin,
            new[] { ClearDown, Pin(R, Y) }, Nobody, Red, 5);
        LoadIs(checks, table, "...the same two the other way round: the pin first does not go, so nothing", yellowPin,
            new[] { Pin(R, Y), ClearDown }, Nobody, Red, 0);
        // Two pins into a cup: the first goes in (red up, 5); the second would land on a pin, which does not go.
        LoadIs(checks, table, "red carries two red/yellow pins, onto a cup over a yellow pin: only the first lands", new[] { Pin(Y, Y), ClearDown },
            new[] { Pin(R, Y), Pin(R, Y) }, Nobody, Red, 5);
        // Pin, cup, pin into the empty pocket: the first pin red up 5; the cup opaque down over it would hide that red, so
        // clear down (its opaque half up); the second pin into it, red up, 5 more.
        LoadIs(checks, table, "red carries pin, cup, pin, into the empty pocket: both pins count", empty,
            new[] { Pin(R, Y), ClearDown, Pin(R, Y) }, Nobody, Red, 10);
        LoadIs(checks, table, "...the same one piece only: the first pin", empty, new[] { Pin(R, Y) }, Nobody, Red, 5);
    }

    private static void LoadIs(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[] stack, StackPiece[] load,
        Alliance owner, Alliance them, int expected)
    {
        int got = AiBlockTask.WorthOfLoad(stack, load, owner, them);
        checks.That(got == expected, $"Worth: {what} should be {expected} (got {got})");
        table.Append($"\n  {what,-84} {got,3}");
    }

    private static void WorthIs(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[] stack, StackPiece piece,
        Alliance owner, Alliance them, int expected)
    {
        int got = AiBlockTask.WorthTo(stack, piece, owner, them);
        checks.That(got == expected, $"Worth: {what} should be {expected} (got {got})");
        table.Append($"\n  {what,-84} {got,3}");
    }

    // ---- Choice --------------------------------------------------------------------------------

    private static void Choice(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nChoice:");
        var a = new AiBlockTask.Option { Worth = 10, Seconds = 12f, Odds = 0.5f };
        var b = new AiBlockTask.Option { Worth = 5, Seconds = 4f, Odds = 0.5f };
        var none = new AiBlockTask.Option { Worth = 10, Seconds = 0f, Odds = 0.5f };
        checks.That(Near(a.Rate, 10f * 0.5f / 12f) && Near(b.Rate, 5f * 0.5f / 4f) && b.Rate > a.Rate,
            $"Choice: worth times odds over seconds: 10 in 12 s at even odds {a.Rate:F3}, 5 in 4 s {b.Rate:F3}, the second better");
        checks.That(none.Rate == 0f, $"Choice: no seconds is worth nothing a second, not infinity ({none.Rate})");
        table.Append($"\n  10 in 12 s: {a.Rate:F3}/s; 5 in 4 s: {b.Rate:F3}/s");

        // At 1 the very same number, not a near one: Hard is the AI as it was before the knob.
        float full = AiBlockTask.OddsAt(0.3f, 1f), half = AiBlockTask.OddsAt(0.3f, 0.5f), none0 = AiBlockTask.OddsAt(0.3f, 0f);
        checks.That(full == 0.3f && Near(half, 0.15f) && none0 == 0f,
            $"Choice: odds of 0.3 should count 0.3 at Aggression 1, 0.15 at 0.5 and 0 at 0 ({full}, {half}, {none0})");
        checks.That(AiBlockTask.OddsAt(0.3f, 2f) == 0.3f && AiBlockTask.OddsAt(0.3f, -1f) == 0f,
            "Choice: an Aggression past either end should count as that end");
        table.Append($"\n  odds 0.3 at Aggression 1, 0.5, 0: {full}, {half}, {none0}");
    }

    // ---- Scenes: the goals it may guard, and the Load Zones -------------------------------------

    private static void Scenes(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nGoals it may guard, and Load Zones:");
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            foreach ((string path, int goalsGuarded, int redZones, int blueZones) in
                     new[] { (RoboSimPaths.MainScene, 5, 2, 2), (RoboSimPaths.LiteScene, 2, 1, 0) })
            {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                Physics.SyncTransforms();
                string scene = Path.GetFileNameWithoutExtension(path);
                GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
                foreach (Alliance them in new[] { Red, Blue })
                {
                    string[] guarded = goals.Where(g => AiBlockTask.MayGuard(g.name, them)).Select(g => g.name).OrderBy(n => n).ToArray();
                    bool onlyNeutral = guarded.All(n => n.StartsWith("GoalNeutral", StringComparison.Ordinal));
                    checks.That(guarded.Length == goalsGuarded && onlyNeutral,
                        $"Goals: {scene}, against {them}: {goalsGuarded} goals, all neutral or Midfield (got {guarded.Length}: {string.Join(", ", guarded)})");
                    string[] theirs = goals.Where(g => AiGoalValue.AllianceGoalOf(g.name) == them).Select(g => g.name).ToArray();
                    checks.That(theirs.All(n => !AiBlockTask.MayGuard(n, them)),
                        $"Goals: {scene}: never {them}'s own alliance goal against {them} (SG9): {string.Join(", ", theirs)}");
                    table.Append($"\n  {scene,-12} against {them,-4}: {string.Join(", ", guarded)}");
                }

                checks.That(RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ), $"Zones: {scene}: the field's walls");
                int reds = 0, blues = 0;
                foreach (MatchLoadTrigger tape in Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsSortMode.None))
                {
                    MatchLoaderController loader = tape.Loader;
                    Collider c = tape.GetComponent<Collider>();
                    if (loader == null || c == null || loader.SpawnAnchor == null) { checks.That(false, $"Zones: {scene}: {tape.name} has no loader or collider"); continue; }
                    if (loader.Alliance == Red) reds++; else if (loader.Alliance == Blue) blues++;
                    Rect zone = AiBlockTask.LoadZone(c.bounds, minX, maxX, minZ, maxZ);
                    Vector3 s = loader.SpawnAnchor.position;
                    bool walls = Near(zone.xMin, minX) || Near(zone.xMax, maxX) || Near(zone.yMin, minZ) || Near(zone.yMax, maxZ);
                    float area = zone.width * zone.height;
                    checks.That(zone.Contains(new Vector2(s.x, s.z)) && walls && area > 10f && area < 30f,
                        $"Zones: {scene}: {loader.name}'s zone ({zone.xMin:F2}..{zone.xMax:F2}, {zone.yMin:F2}..{zone.yMax:F2}) should hold its spawn point " +
                        $"({s.x:F2}, {s.z:F2}), reach a wall ({walls}) and be about a tile by three ({area:F1})");
                    // A robot parked nose-in at the loader (3 units in from the spawn point, as AiLoadTask parks) is in it; one in the middle is not.
                    Vector2 inward = Mathf.Abs(s.x) > Mathf.Abs(s.z - (minZ + maxZ) * 0.5f) ? new Vector2(-Mathf.Sign(s.x), 0f) : new Vector2(0f, -Mathf.Sign(s.z));
                    Footprint parked = V3(new Vector2(s.x, s.z) + inward * 3.5f, -inward);
                    Footprint middle = V3(new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f), Vector2.right);
                    checks.That(AiBlockTask.Overlaps(parked, zone) && !AiBlockTask.Overlaps(middle, zone),
                        $"Zones: {scene}: a v3 parked at {loader.name} should be in its zone ({AiBlockTask.Overlaps(parked, zone)}), one in the middle of the field not ({AiBlockTask.Overlaps(middle, zone)})");
                    table.Append($"\n  {scene,-12} {loader.name,-22} {loader.Alliance,-4} zone x {zone.xMin:F2}..{zone.xMax:F2}, z {zone.yMin:F2}..{zone.yMax:F2} ({area:F1})");
                }
                checks.That(reds == redZones && blues == blueZones, $"Zones: {scene} should have {redZones} red and {blueZones} blue Load Zones (got {reds}, {blues})");
                if (path == RoboSimPaths.LiteScene) Pinning(checks, table, minX, maxX, minZ, maxZ);
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
        }
    }

    // ---- Pinning -------------------------------------------------------------------------------

    // A v3 is 2.71 each way along about the middle of its footprint, 1.79 across; its body from 0.3 above the
    // floor (as the task reads it) to 2.5. Each case on open stretches of the lite field's walls.
    private static void Pinning(ValidationUtil.Checks checks, StringBuilder table, float minX, float maxX, float minZ, float maxZ)
    {
        const float along = 2.71f, across = 1.79f, touching = 0.15f;
        table.Append("\n\nPinning (GG17: its way out, the end away from the blocker, shut by something fixed):");
        void Case(string what, Vector2 middle, Vector2 forward, Vector2 blocker, bool pinned)
        {
            float floor = BlockPlay.FloorUnder(middle);
            bool got = AiBlockTask.WayOutShut(middle, forward, along, across, floor + 0.3f, floor + 2.5f, blocker, touching, out Collider by);
            checks.That(got == pinned, $"Pinning: {what}: should be {(pinned ? "pinned" : "not pinned")} (got {got}{(by != null ? ", by " + by.name : "")})");
            table.Append($"\n  {what,-66} {(got ? "pinned by " + by.name : "not pinned")}");
        }
        var tailOnEast = new Vector2(maxX - along - 0.02f, -5.5f);
        Case("tail on the east wall, the blocker at its nose", tailOnEast, Vector2.left, tailOnEast + Vector2.left * 6f, true);
        var tailOffEast = new Vector2(maxX - along - 0.35f, -5.5f);
        Case("tail a third of a unit off the east wall, the blocker at its nose", tailOffEast, Vector2.left, tailOffEast + Vector2.left * 6f, false);
        var sideOnSouth = new Vector2(-4f, minZ + across + 0.02f);
        Case("its side along the south wall, driving east into the blocker", sideOnSouth, Vector2.right, sideOnSouth + Vector2.right * 6f, false);
        var noseOnSouth = new Vector2(-4f, minZ + along + 0.02f);
        Case("nosed into the south wall, the blocker behind it", noseOnSouth, Vector2.down, noseOnSouth + Vector2.up * 6f, true);
        var open = new Vector2(-4f, -1f);
        Case("in the open, the blocker at its nose", open, Vector2.right, open + Vector2.right * 6f, false);

        // Following on purpose counts more (AiBlockTask.PushMeetsFixed): anything fixed on the face the push meets, end or
        // side, so a robot pushed side first into a goal or a wall is not pushed on there. Pushed along a wall, it is not.
        table.Append("\n\nPushed into something fixed (following on purpose: the face the push meets, end or side):");
        void Push(string what, Vector2 middle, Vector2 forward, Vector2 pusher, bool pinned)
        {
            float floor = BlockPlay.FloorUnder(middle);
            bool got = AiBlockTask.PushMeetsFixed(middle, forward, along, across, floor + 0.3f, floor + 2.5f, pusher, touching, out Collider by);
            checks.That(got == pinned, $"Pushed: {what}: should be {(pinned ? "against something fixed" : "free")} (got {got}{(by != null ? ", by " + by.name : "")})");
            table.Append($"\n  {what,-66} {(got ? "against " + by.name : "free")}");
        }
        Push("its side on the south wall, pushed square into it", sideOnSouth, Vector2.right, sideOnSouth + Vector2.up * 6f, true);
        Push("its side on the south wall, pushed into it 45 degrees off square", sideOnSouth, Vector2.right,
            sideOnSouth + new Vector2(1f, 1f).normalized * 6f, true);
        Push("its side on the south wall, pushed along it from its tail", sideOnSouth, Vector2.right, sideOnSouth + Vector2.left * 6f, false);
        var sideOffSouth = new Vector2(-4f, minZ + across + 0.35f);
        Push("its side a third of a unit off the south wall, pushed square into it", sideOffSouth, Vector2.right, sideOffSouth + Vector2.up * 6f, false);
        Push("tail on the east wall, pushed from its nose", tailOnEast, Vector2.left, tailOnEast + Vector2.left * 6f, true);
        Push("in the open, pushed from its side", open, Vector2.right, open + Vector2.up * 6f, false);
    }

    // ---- Wiring --------------------------------------------------------------------------------

    // Things that move the robot or a piece directly, or work a mechanism: the block task does neither.
    private static readonly Regex WorksDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop|SetManualInput|SetInput|AddTorque|AddForce|TeleportRoot)\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]|\.(angularVelocity|linearVelocity|velocity|rotation|position)\s*=[^=]");

    private static void Wiring(ValidationUtil.Checks checks, StringBuilder table)
    {
        var robot = new GameObject("AiBlockTaskValidation robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiRobot.MakeAi(robot);
            AiBlockTask task = robot.GetComponent<AiBlockTask>();
            checks.That(task != null && task.State == AiBlockTask.TaskState.Off,
                $"an AI robot should get a block task, off until told to play ({(task == null ? "none" : task.State.ToString())})");
            checks.That(task != null && task.aggression == 1f,
                $"an AI robot should start with Aggression at 1, all of it ({(task == null ? "no task" : task.aggression.ToString())})");
        }
        finally { Object.DestroyImmediate(robot); }

        var host = new GameObject("AiBlockTaskValidation spawner") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
            SerializedProperty blocks = so.FindProperty("blockOpponents");
            checks.That(blocks != null && blocks.propertyType == SerializedPropertyType.Boolean && !blocks.boolValue,
                "the test spawner should have a Block Opponents switch, off unless set");
        }
        finally { Object.DestroyImmediate(host); }

        const string file = "Assets/Scripts/Ai/AiBlockTask.cs";
        string code = string.Join("\n", Array.ConvertAll(File.ReadAllLines(file), line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line.Substring(0, comment) : line;
        }));
        checks.That(WorksDirectly.IsMatch("motor.SetManualInput(1f, 0f);") && WorksDirectly.IsMatch("body.angularVelocity = v;") &&
                    WorksDirectly.IsMatch("intake.intakeMotor.SetInput(1f);") && WorksDirectly.IsMatch("root.TeleportRoot(p, q);") &&
                    !WorksDirectly.IsMatch("if (a.position == b) driver.Stop();") && !WorksDirectly.IsMatch("Vector3 p = root.transform.position;"),
            "the scan for moving things directly does not recognise what it is looking for");
        Match works = WorksDirectly.Match(code);
        checks.That(!works.Success, $"{file} moves something directly ('{(works.Success ? works.Value : "")}'); it should only ask AiDriver");
        checks.That(code.Contains("driver.DriveTo(") && code.Contains("driver.Swing(") && code.Contains("driver.Reach("),
            $"{file} should drive to the guard spot, close on it, face the opponent and push through AiDriver; the scan cannot find it doing so");
        table.Append("\n\nWiring: an AI robot has a block task, off; the spawner can block; the task moves the robot only through AiDriver.");
    }
}
