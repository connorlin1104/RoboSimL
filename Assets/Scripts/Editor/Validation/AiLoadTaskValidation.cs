using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Object = UnityEngine.Object;
using Option = AiLoadTask.Option;

// Checks the arithmetic under the match-load task (slice 3e of Docs/Autonomous-Opponents.md):
//
//   - Landing:    AiLoadTask.Lands, the pieces of each of the twelve loads (the eight, and the four
//                 stacks with the pin at the bottom) in the order they land and the way up each lands.
//                 Every expected landing written out by hand from what AiMatchLoadProbe saw hang over
//                 the goal: the load turns over, top piece first, each top half down.
//   - Goes:       AiLoadTask.Goes, the first piece to land on the goal's top: a pin into the empty pocket
//                 or a cup, a cup onto a pin, nothing else.
//   - Candidates: the loads it may choose: pins and cups alone, and stacks with the pin at the bottom,
//                 never a stack with the cup at the bottom (0 of 9 scored).
//   - Worth:      AiGoalValue.OfAdding with several pieces, landing in order. Worked examples, each value
//                 from the manual's rules by hand (a pin half is 5 to its colour, a yellow half 10 to its
//                 owner; the bottom pin's lower half is hidden in the pocket; a cup's opaque half hides the
//                 pin half inside it), never by calling ScoreGoal.
//   - Misses:     AiLoadTask.MissesOf, how often a landing falls off, measured: a pin into the empty
//                 pocket 3 in 11, a stack onto a pin 3 in 30, a cup alone or a pin onto a cup never.
//   - Choice:     AiLoadTask.Choose: points a second beats points, allowing for misses; worth nothing,
//                 left alone, or no way there, and it is not chosen.
//   - Loaders:    every loader on both field scenes is red or blue, its spawn point just off a wall, with
//                 a tape that tells it a robot is there, and a Load Zone of its own alliance (AiLoadZones).
//   - Zones:      AiLoadZones.MayFetchAt: never a piece in the other alliance's Load Zone (SG13), nor in one
//                 of its own another of its robots is in (Connor 12-24); anywhere else, yes.
//   - Wiring:     every AI robot gets a match-load task, off; the test spawner can be told to take match
//                 loads; the task moves the robot only through AiDriver and works its intakes only
//                 through their motors.
//
// What the robot DOES with all this on a real field is AiLoadTaskSessionValidation's (a Play session).
//
// Usage: Tools > RoboSim > Validate > Validate AI Load Task.
// Batch: -executeMethod AiLoadTaskValidation.RunBatchValidate (editor closed).
public static class AiLoadTaskValidation
{
    private const string Title = "Validate AI Load Task";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Load Task", false, 63)]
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

    private static MatchLoadKind K(int i) => MatchLoadKind.All[i];
    private static MatchLoadKind PinBottom(int i) => MatchLoadKind.All[i].WithPinBottom(true);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Landing(checks, table);
        Goes(checks, table);
        Candidates(checks, table);
        Worth(checks, table);
        Choice(checks, table);
        Loaders(checks, table);
        ZoneRules(checks, table);
        Wiring(checks, table);
        return checks.Report(Title, table.ToString());
    }

    // ---- Landing -------------------------------------------------------------------------------

    private static void Landing(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nLanding (a red loader's load, in the order it lands, each piece lower/upper):");
        // In the loader "colour up" is the pin's red end up, "grey up" the cup's opaque end up. Turned over,
        // the top piece lands first with its top half down.
        Expect(checks, table, K(0), R, Pin(R, Y), ClearDown);          // pin red up, cup clear up, cup at the bottom
        Expect(checks, table, K(1), R, Pin(R, Y), OpaqueDown);         // ...cup grey up
        Expect(checks, table, K(2), R, Pin(Y, R), ClearDown);          // pin yellow up, cup clear up
        Expect(checks, table, K(3), R, Pin(Y, R), OpaqueDown);         // pin yellow up, cup grey up
        Expect(checks, table, K(4), R, Pin(R, Y));                     // a pin alone, red up
        Expect(checks, table, K(5), R, Pin(Y, R));                     // a pin alone, yellow up
        Expect(checks, table, K(6), R, ClearDown);                     // a cup alone, clear up
        Expect(checks, table, K(7), R, OpaqueDown);                    // a cup alone, grey up
        Expect(checks, table, PinBottom(0), R, ClearDown, Pin(R, Y));  // pin at the bottom: the cup lands first
        Expect(checks, table, PinBottom(1), R, OpaqueDown, Pin(R, Y));
        Expect(checks, table, PinBottom(2), R, ClearDown, Pin(Y, R));
        Expect(checks, table, PinBottom(3), R, OpaqueDown, Pin(Y, R));
        Expect(checks, table, K(4), B, Pin(B, Y));                     // a blue loader's pin, blue up
        Expect(checks, table, PinBottom(2), B, ClearDown, Pin(Y, B));
    }

    private static void Expect(ValidationUtil.Checks checks, StringBuilder table, MatchLoadKind kind, FieldColour colour, params StackPiece[] expected)
    {
        var got = new List<StackPiece>();
        AiLoadTask.Lands(kind, colour, got);
        bool same = got.Count == expected.Length && got.Zip(expected, Same).All(x => x);
        string name = $"'{kind}' from a {colour} loader";
        checks.That(same, $"{name} should land as {AiLoadTask.Describe(expected)}, not {AiLoadTask.Describe(got)}");
        table.Append($"\n  {name,-62} lands {AiLoadTask.Describe(got)}");
    }

    private static bool Same(StackPiece a, StackPiece b)
        => a.IsPin == b.IsPin && (a.IsPin ? a.Lower == b.Lower && a.Upper == b.Upper : a.OpaqueBelow == b.OpaqueBelow);

    // ---- Goes ----------------------------------------------------------------------------------

    private static void Goes(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nGoes (the first piece to land, on the goal's top):");
        var empty = new StackPiece[0];
        var pinTop = new[] { Pin(Y, Y) };
        var cupTop = new[] { Pin(Y, Y), ClearDown };
        GoesIs(checks, table, "a pin into the empty pocket", new[] { Pin(R, Y) }, empty, true);
        GoesIs(checks, table, "a pin onto a cup", new[] { Pin(R, Y) }, cupTop, true);
        GoesIs(checks, table, "a pin onto a pin", new[] { Pin(R, Y) }, pinTop, false);
        GoesIs(checks, table, "a cup onto a pin", new[] { OpaqueDown }, pinTop, true);
        GoesIs(checks, table, "a cup into the empty pocket", new[] { OpaqueDown }, empty, false);
        GoesIs(checks, table, "a cup onto a cup", new[] { OpaqueDown }, cupTop, false);
        GoesIs(checks, table, "a stack landing its cup first, onto a pin", new[] { ClearDown, Pin(R, Y) }, pinTop, true);
        GoesIs(checks, table, "a stack landing its cup first, into the empty pocket", new[] { ClearDown, Pin(R, Y) }, empty, false);
        GoesIs(checks, table, "nothing at all", empty, empty, false);

        table.Append("\n\nMisses (how often it falls off, measured):");
        MissesIs(checks, table, "a pin into the empty pocket", new[] { Pin(R, Y) }, empty, 3f / 11f);
        MissesIs(checks, table, "a pin onto a cup", new[] { Pin(R, Y) }, cupTop, 0f);
        MissesIs(checks, table, "a cup onto a pin", new[] { OpaqueDown }, pinTop, 0f);
        MissesIs(checks, table, "a stack landing its cup first, onto a pin", new[] { ClearDown, Pin(R, Y) }, pinTop, 3f / 30f);
        MissesIs(checks, table, "two pieces landing the pin first (never chosen)", new[] { Pin(R, Y), ClearDown }, cupTop, 0f);
    }

    private static void MissesIs(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[] landing, StackPiece[] stack, float expected)
    {
        float got = AiLoadTask.MissesOf(landing, stack);
        checks.That(Mathf.Abs(got - expected) < 1e-4f, $"Misses: {what} should fall off {expected:F2} of the time (got {got:F2})");
        table.Append($"\n  {what,-56} {got:F2}");
    }

    private static void GoesIs(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[] landing, StackPiece[] stack, bool expected)
    {
        bool got = AiLoadTask.Goes(landing, stack);
        checks.That(got == expected, $"Goes: {what} should be {(expected ? "allowed" : "refused")}");
        table.Append($"\n  {what,-56} {(got ? "goes" : "does not")}");
    }

    // ---- Candidates ----------------------------------------------------------------------------

    private static void Candidates(ValidationUtil.Checks checks, StringBuilder table)
    {
        MatchLoadKind[] c = AiLoadTask.Candidates;
        int pins = c.Count(k => k.Pieces == MatchLoadPieces.Pin), cups = c.Count(k => k.Pieces == MatchLoadPieces.Cup);
        int pinBottom = c.Count(k => k.Pieces == MatchLoadPieces.Stack && k.PinBottom);
        int cupBottom = c.Count(k => k.Pieces == MatchLoadPieces.Stack && !k.PinBottom);
        checks.That(pins == 2 && c.Where(k => k.Pieces == MatchLoadPieces.Pin).Select(k => k.ColourUp).Distinct().Count() == 2,
            $"the candidates should hold a pin alone each way up (found {pins})");
        checks.That(cups == 2 && c.Where(k => k.Pieces == MatchLoadPieces.Cup).Select(k => k.GreyUp).Distinct().Count() == 2,
            $"the candidates should hold a cup alone each way up (found {cups})");
        checks.That(pinBottom == 4 && c.Where(k => k.Pieces == MatchLoadPieces.Stack).Select(k => (k.ColourUp, k.GreyUp)).Distinct().Count() == 4,
            $"the candidates should hold all four stacks with the pin at the bottom (found {pinBottom})");
        checks.That(cupBottom == 0, $"the candidates should hold no stack with the cup at the bottom: 0 of 9 scored (found {cupBottom})");
        table.Append($"\n\nCandidates: {pins} pins, {cups} cups, {pinBottom} stacks pin at the bottom, {cupBottom} cup at the bottom.");
    }

    // ---- Worth ---------------------------------------------------------------------------------

    private static void Worth(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nWorth (what a red load adds, to red; a pin or cup alone named as it LANDS, a stack as it is loaded):");
        var empty = new StackPiece[0];
        var yy = new[] { Pin(Y, Y) };                       // a neutral goal at the start: its upper half shows
        var redUp = new[] { Pin(Y, R) };
        var blueUp = new[] { Pin(Y, B) };
        var yyClear = new[] { Pin(Y, Y), ClearDown };       // the cup's upper half is opaque
        var yyOpaque = new[] { Pin(Y, Y), OpaqueDown };     // the cup's upper half is clear

        // A pin alone into the empty pocket: its lower half is hidden there, its upper half shows.
        WorthIs(checks, table, "a pin landing red up into an empty goal", empty, Lands(K(5)), Nobody, ours: 5, theirs: 0);
        WorthIs(checks, table, "a pin landing yellow up into an empty goal, nobody's yellow", empty, Lands(K(4)), Nobody, ours: 0, theirs: 0);
        WorthIs(checks, table, "a pin landing yellow up into an empty goal, red's yellow", empty, Lands(K(4)), Red, ours: 10, theirs: 0);
        WorthIs(checks, table, "a pin landing yellow up into an empty goal, blue's yellow", empty, Lands(K(4)), Blue, ours: 0, theirs: -10);
        // Pin at the bottom onto a yellow pin: the cup lands on it, then the pin into the cup.
        //   opaque down: hides the yellow pin's upper half; the new pin's lower half shows through the cup's clear upper half.
        WorthIs(checks, table, "stack (cup grey up, pin yellow up, pin at the bottom) onto a yellow pin, red's yellow",
            yy, Lands(PinBottom(3)), Red, ours: 5, theirs: 0);                      // -10 +10 yellow, +5 red
        WorthIs(checks, table, "stack (cup grey up, pin red up, pin at the bottom) onto a yellow pin, red's yellow",
            yy, Lands(PinBottom(1)), Red, ours: 5, theirs: 0);                      // -10 yellow, +5 red, +10 yellow
        //   clear down: the yellow pin stays; the cup's opaque upper half hides the new pin's lower half.
        WorthIs(checks, table, "stack (cup clear up, pin red up, pin at the bottom) onto a yellow pin, red's yellow",
            yy, Lands(PinBottom(0)), Red, ours: 10, theirs: 0);                     // the new pin's yellow upper half
        WorthIs(checks, table, "the same, nobody's yellow", yy, Lands(PinBottom(0)), Nobody, ours: 0, theirs: 0);
        WorthIs(checks, table, "the same, blue's yellow", yy, Lands(PinBottom(0)), Blue, ours: 0, theirs: -10);
        WorthIs(checks, table, "stack (cup clear up, pin yellow up, pin at the bottom) onto a yellow pin",
            yy, Lands(PinBottom(2)), Nobody, ours: 5, theirs: 0);                   // its red upper half
        // A cup alone, opaque down, onto a pin hides that pin's upper half.
        WorthIs(checks, table, "a cup landing opaque down onto a red-up pin", redUp, Lands(K(7)), Nobody, ours: -5, theirs: 0);
        WorthIs(checks, table, "a cup landing opaque down onto a blue-up pin", blueUp, Lands(K(7)), Nobody, ours: 0, theirs: 5);
        WorthIs(checks, table, "a cup landing opaque down onto a yellow pin, blue's yellow", yy, Lands(K(7)), Blue, ours: 0, theirs: 10);
        WorthIs(checks, table, "a cup landing clear down onto a yellow pin", yy, Lands(K(6)), Red, ours: 0, theirs: 0);
        // A pin alone into a cup: its lower half shows only through a clear upper half.
        WorthIs(checks, table, "a pin landing red up into a clear-down cup (opaque upper half)", yyClear, Lands(K(5)), Red, ours: 5, theirs: 0);
        WorthIs(checks, table, "a pin landing yellow up into an opaque-down cup (clear upper half), red's yellow",
            yyOpaque, Lands(K(4)), Red, ours: 15, theirs: 0);                       // red lower half + yellow upper half
    }

    private static List<StackPiece> Lands(MatchLoadKind kind)
    {
        var into = new List<StackPiece>();
        AiLoadTask.Lands(kind, R, into);
        return into;
    }

    private static void WorthIs(ValidationUtil.Checks checks, StringBuilder table, string what, IReadOnlyList<StackPiece> stack,
        IReadOnlyList<StackPiece> pieces, Alliance owner, int ours, int theirs)
    {
        AiGoalValue.Value v = AiGoalValue.OfAdding(stack, pieces, owner, Red);
        checks.That(v.Ours == ours && v.Theirs == theirs,
            $"Worth: {what} should be ours {ours:+0;-0;0}, theirs {theirs:+0;-0;0} (got {v.Ours:+0;-0;0}, {v.Theirs:+0;-0;0})");
        table.Append($"\n  {what,-100} ours {v.Ours,3}, theirs {v.Theirs,3}");
    }

    // ---- Choice --------------------------------------------------------------------------------

    private static void Choice(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nChoice:");
        ChooseIs(checks, table, "points a second beats points", 1,
            new Option { Net = 10, Seconds = 30f }, new Option { Net = 5, Seconds = 10f });
        ChooseIs(checks, table, "worth nothing is never chosen", 1,
            new Option { Net = 0, Seconds = 1f }, new Option { Net = 5, Seconds = 30f });
        ChooseIs(checks, table, "worth less than nothing is never chosen", -1,
            new Option { Net = -5, Seconds = 1f });
        ChooseIs(checks, table, "a loader or goal left alone is never chosen", 1,
            new Option { Net = 10, Seconds = 5f, LeftAlone = true }, new Option { Net = 5, Seconds = 30f });
        ChooseIs(checks, table, "no way there, when it is the only one", -1,
            new Option { Net = 10, Seconds = float.PositiveInfinity });
        ChooseIs(checks, table, "nothing to choose from", -1);
        ChooseIs(checks, table, "a likely miss loses to a sure thing, same points", 1,
            new Option { Net = 5, Seconds = 10f, Misses = 3f / 11f }, new Option { Net = 5, Seconds = 12f });
        ChooseIs(checks, table, "...but not to a sure thing far away", 0,
            new Option { Net = 5, Seconds = 10f, Misses = 3f / 11f }, new Option { Net = 5, Seconds = 15f });
    }

    private static void ChooseIs(ValidationUtil.Checks checks, StringBuilder table, string what, int expected, params Option[] options)
    {
        int got = AiLoadTask.Choose(options);
        checks.That(got == expected, $"Choose: {what} (expected {expected}, got {got})");
        table.Append($"\n  {what,-46} {got}");
    }

    // ---- Loaders -------------------------------------------------------------------------------

    private static void Loaders(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nLoaders:");
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            foreach ((string path, int count) in new[] { (RoboSimPaths.MainScene, 4), (RoboSimPaths.LiteScene, 1) })
            {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                Physics.SyncTransforms();
                MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude);
                checks.That(loaders.Length == count, $"{path} should have {count} loader{(count == 1 ? "" : "s")} (found {loaders.Length})");
                checks.That(RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ), $"{path}: the field's walls");
                MatchLoadTrigger[] tapes = Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsInactive.Exclude);
                foreach (MatchLoaderController l in loaders)
                {
                    Vector3 s = l.SpawnAnchor != null ? l.SpawnAnchor.position : new Vector3(float.NaN, 0f, float.NaN);
                    float wall = Mathf.Min(Mathf.Min(s.x - minX, maxX - s.x), Mathf.Min(s.z - minZ, maxZ - s.z));
                    bool taped = tapes.Any(t => new SerializedObject(t).FindProperty("mainController").objectReferenceValue == l &&
                                                t.GetComponent<Collider>() != null && t.GetComponent<Collider>().isTrigger);
                    checks.That(l.Alliance != Alliance.None && wall > 0.3f && wall < 1.2f && taped,
                        $"{path}: {l.name} should be red or blue ({l.Alliance}), its spawn point just off a wall ({wall:F2}), with a tape ({taped})");
                    table.Append($"\n  {System.IO.Path.GetFileNameWithoutExtension(path),-12} {l.name,-24} {l.Alliance,-5} spawn {wall:F2} off the wall, tape {taped}");
                }

                // Its Load Zones, as every task reads them (AiLoadZones): each loader's, its alliance's, its spawn point
                // inside, and no two loaders' zones overlapping.
                var zones = new List<AiLoadZones.Area>();
                AiLoadZones.Read(zones);
                foreach (MatchLoaderController l in loaders)
                {
                    var own = zones.Where(z => z.Loader == l).ToList();
                    Vector3 s = l.SpawnAnchor != null ? l.SpawnAnchor.position : Vector3.zero;
                    checks.That(own.Count > 0 && own.All(z => z.Alliance == l.Alliance) && own.Any(z => z.Zone.Contains(new Vector2(s.x, s.z))),
                        $"{path}: {l.name} should have a Load Zone of its alliance with its spawn point in it ({own.Count}: " +
                        $"{string.Join(", ", own.Select(z => $"{z.Alliance} {z.Zone}"))})");
                    table.Append($"\n  {System.IO.Path.GetFileNameWithoutExtension(path),-12} {l.name,-24} Load Zone {string.Join(", ", own.Select(z => z.Zone.ToString("F1")))}");
                }
                bool apart = true;
                for (int i = 0; i < zones.Count; i++)
                    for (int j = i + 1; j < zones.Count; j++)
                        if (zones[i].Loader != zones[j].Loader && zones[i].Zone.Overlaps(zones[j].Zone)) apart = false;
                checks.That(apart, $"{path}: no two loaders' Load Zones overlap");
            }
        }
        finally
        {
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
        }
    }

    // ---- What it may fetch from a Load Zone ----------------------------------------------------------

    // AiLoadZones.MayFetchAt on two made-up zones, a red one and a blue one: never from the other alliance's (SG13), and
    // not from one of its own another of its robots is in (Connor 12-24: a teammate at its loader "shouldn't get in my
    // way and do something else"); anywhere else, yes.
    private static void ZoneRules(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nFetching from a Load Zone (a red zone x 0..4, z 0..4; a blue one x 10..14):");
        var zones = new List<AiLoadZones.Area>
        {
            new AiLoadZones.Area { Alliance = Alliance.Red, Zone = Rect.MinMaxRect(0f, 0f, 4f, 4f) },
            new AiLoadZones.Area { Alliance = Alliance.Blue, Zone = Rect.MinMaxRect(10f, 0f, 14f, 4f) },
        };
        var mate = new GameObject("Teammate (test)");
        mate.hideFlags = HideFlags.HideAndDontSave;
        RobotAlliance.Set(mate, Alliance.Red);
        RobotAlliance teammate = mate.GetComponent<RobotAlliance>();
        try
        {
            var nobody = new List<RobotAlliance> { null, null };
            var mateInRed = new List<RobotAlliance> { teammate, null };
            Fetch(checks, table, "red, in the blue zone: no (SG13)", new Vector2(12f, 2f), Alliance.Red, zones, nobody, false, "Blue's Load Zone");
            Fetch(checks, table, "blue, in the red zone: no (SG13)", new Vector2(2f, 2f), Alliance.Blue, zones, nobody, false, "Red's Load Zone");
            Fetch(checks, table, "red, in its own zone, nobody else there: yes", new Vector2(2f, 2f), Alliance.Red, zones, nobody, true, null);
            Fetch(checks, table, "red, in its own zone with a teammate in it: no", new Vector2(2f, 2f), Alliance.Red, zones, mateInRed, false, teammate.name);
            Fetch(checks, table, "red, outside both, a teammate in its zone: yes", new Vector2(7f, 2f), Alliance.Red, zones, mateInRed, true, null);
            Fetch(checks, table, "blue, in the blue zone, a red robot in red's: yes", new Vector2(12f, 2f), Alliance.Blue, zones, mateInRed, true, null);
            Fetch(checks, table, "red, just inside the red zone's edge, a teammate there: no", new Vector2(3.95f, 2f), Alliance.Red, zones, mateInRed, false, teammate.name);
            Fetch(checks, table, "red, just past the blue zone's edge: yes", new Vector2(9.9f, 2f), Alliance.Red, zones, nobody, true, null);
        }
        finally
        {
            Object.DestroyImmediate(mate);
        }
    }

    private static void Fetch(ValidationUtil.Checks checks, StringBuilder table, string what, Vector2 at, Alliance us, List<AiLoadZones.Area> zones,
                              List<RobotAlliance> oursIn, bool expected, string whySays)
    {
        bool got = AiLoadZones.MayFetchAt(at, us, zones, oursIn, out string why);
        checks.That(got == expected && (whySays == null ? why == null : why != null && why.Contains(whySays)),
            $"fetching: {what}: expected {(expected ? "may" : "may not")}, got {(got ? "may" : "may not")} ({why ?? "no reason"})");
        table.Append($"\n  {what}: {(got ? "may" : "may not")}{(why != null ? $" ({why})" : "")}");
    }

    // ---- Wiring --------------------------------------------------------------------------------

    // Things that move the robot or a piece directly, or work a mechanism other than through a motor.
    // SetInput is allowed only on an intake's motor.
    private static readonly Regex WorksDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop|SetManualInput|AddTorque|AddForce)\s*\(|(?<!intakeMotor)\.SetInput\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]|\.(angularVelocity|linearVelocity|rotation|position)\s*=[^=]");

    private static void Wiring(ValidationUtil.Checks checks, StringBuilder table)
    {
        var robot = new GameObject("AiLoadTaskValidation robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiRobot.MakeAi(robot);
            AiLoadTask task = robot.GetComponent<AiLoadTask>();
            checks.That(task != null && task.State == AiLoadTask.TaskState.Off,
                $"an AI robot should get a match-load task, off until told to play ({(task == null ? "none" : task.State.ToString())})");
        }
        finally { Object.DestroyImmediate(robot); }

        var host = new GameObject("AiLoadTaskValidation spawner") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
            SerializedProperty loads = so.FindProperty("loadMatchLoads");
            checks.That(loads != null && loads.propertyType == SerializedPropertyType.Boolean && !loads.boolValue,
                "the test spawner should have a Load Match Loads switch, off unless set");
        }
        finally { Object.DestroyImmediate(host); }

        const string file = "Assets/Scripts/Ai/AiLoadTask.cs";
        string code = string.Join("\n", Array.ConvertAll(File.ReadAllLines(file), line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line.Substring(0, comment) : line;
        }));
        checks.That(WorksDirectly.IsMatch("motor.SetManualInput(1f, 0f);") && WorksDirectly.IsMatch("body.angularVelocity = v;") &&
                    WorksDirectly.IsMatch("lift.SetInput(1f);") && !WorksDirectly.IsMatch("intake.intakeMotor.SetInput(way);") &&
                    !WorksDirectly.IsMatch("if (a.position == b) driver.Stop();"),
            "the scan for moving things directly does not recognise what it is looking for");
        Match works = WorksDirectly.Match(code);
        checks.That(!works.Success, $"{file} moves something directly ('{(works.Success ? works.Value : "")}'); it should only ask AiDriver and the intakes' motors");
        checks.That(code.Contains("driver.DriveTo(") && code.Contains("driver.Swing(") && code.Contains("driver.Reach(") &&
                    code.Contains(".RequestSpawn(") && code.Contains("scorer.ScoreOn("),
            $"{file} should drive to the loader, turn and park through AiDriver, ask the loader for the load and score through AiScore; " +
            "the scan cannot find it doing so");
        table.Append("\n\nWiring: an AI robot has a match-load task, off; the spawner can take match loads; the task moves the robot " +
                     "only through AiDriver and its intakes only through their motors.");
    }
}
