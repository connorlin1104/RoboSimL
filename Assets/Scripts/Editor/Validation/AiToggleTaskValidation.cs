using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MatchRules;
using Object = UnityEngine.Object;
using Option = AiToggleTask.Option;

// Checks the arithmetic under the Toggle task (slice 3d of Docs/Autonomous-Opponents.md):
//
//   - Worth:   AiGoalValue.OfOwning, what a quadrant's yellow changing owner is worth to one alliance.
//              Worked examples, each value from the manual's rules by hand (a yellow half is 10 to its
//              owner; the bottom pin's lower half is hidden in the pocket; an opaque-down cup hides the
//              pin below's upper half, an opaque-up one the pin above's lower half; a cup on an empty
//              goal is not Placed, nor anything on it), never by calling ScoreGoal.
//   - Strikes: AiToggleTask.StrikesTo, how many strikes turn a Toggle to the colour wanted, each one
//              bringing up the face that looked down into the field.
//   - Choice:  AiToggleTask.Choose: points a second beats points; worth nothing, already ours, left
//              alone, or no way there, and it is not chosen.
//   - When:    AiToggleTask.ShareAt, the share of a Toggle's points it offers the chooser by the match clock: a fifth
//              early, all of them late, a straight line between, a fifth with no clock (Connor 12-13: Toggles are a
//              late-game job). With the shipped settings and the first offers of a 2v2 on the full field, the chooser
//              takes the goal trip at the start and the Toggle late. And on SampleScene, Price counts the share: with
//              no clock, and with 40 s left, against what it offers with 10 s left.
//   - Faces:   on SampleScene, every Toggle shows three different colours, yellow up, and the face
//              looking down into the field is the one the probe saw come up next (red on North and
//              East, blue on South and West).
//   - Wiring:  every AI robot gets a Toggle task, off; the test spawner can be told to set Toggles;
//              the task moves the robot only through AiDriver.
//
// What the robot DOES with all this on a real field is AiToggleTaskSessionValidation's (a Play session).
//
// Usage: Tools > RoboSim > Validate > Validate AI Toggle Task.
// Batch: -executeMethod AiToggleTaskValidation.RunBatchValidate (editor closed).
public static class AiToggleTaskValidation
{
    private const string Title = "Validate AI Toggle Task";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Toggle Task", false, 63)]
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

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Worth(checks, table);
        Strikes(checks, table);
        Choice(checks, table);
        When(checks, table);
        Faces(checks, table);
        PriceCountsTheShare(checks, table);
        Wiring(checks, table);
        return checks.Report(Title, table.ToString());
    }

    // ---- Worth ---------------------------------------------------------------------------------

    private static void Worth(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nWorth (a quadrant's yellow changing owner, to the alliance setting its Toggle):");
        var yy = new[] { Pin(Y, Y) };                                   // upper half shows: 1 yellow
        var yyCapped = new[] { Pin(Y, Y), OpaqueDown };                 // the cup hides it: 0
        var ryYellowUp = new[] { Pin(R, Y) };                           // 1 yellow
        var yrRedUp = new[] { Pin(Y, R) };                              // a red half, no yellow
        var tower = new[] { Pin(Y, Y), OpaqueUp, Pin(Y, Y) };           // pin 1's upper and pin 2's upper: 2 yellow
        var unplaced = new[] { OpaqueDown, Pin(Y, Y) };                 // a cup on an empty goal: nothing Placed

        Expect(checks, table, "a yellow pin on a goal, nobody's, set to blue", new[] { yy }, Nobody, Blue, Blue, ours: 10, theirs: 0, yellow: 1);
        Expect(checks, table, "the same, red's, set to blue", new[] { yy }, Red, Blue, Blue, ours: 10, theirs: 10, yellow: 1);
        Expect(checks, table, "the same, blue's already", new[] { yy }, Blue, Blue, Blue, ours: 0, theirs: 0, yellow: 1);
        Expect(checks, table, "the same, blue's, set to red, from blue's side", new[] { yy }, Blue, Red, Blue, ours: -10, theirs: -10, yellow: 1);
        Expect(checks, table, "a yellow pin capped by an opaque-down cup", new[] { yyCapped }, Nobody, Blue, Blue, ours: 0, theirs: 0, yellow: 0);
        Expect(checks, table, "a red and yellow pin, yellow up, set to red", new[] { ryYellowUp }, Nobody, Red, Red, ours: 10, theirs: 0, yellow: 1);
        Expect(checks, table, "a yellow and red pin, red up: its red half is red's whoever owns yellow", new[] { yrRedUp }, Blue, Red, Red, ours: 0, theirs: 0, yellow: 0);
        Expect(checks, table, "two goals, 1 and 2 yellow halves, nobody's, set to blue", new[] { yy, tower }, Nobody, Blue, Blue, ours: 30, theirs: 0, yellow: 3);
        Expect(checks, table, "the same two, red's, set to blue", new[] { yy, tower }, Red, Blue, Blue, ours: 30, theirs: 30, yellow: 3);
        Expect(checks, table, "a cup on an empty goal, a pin on it: nothing Placed", new[] { unplaced }, Nobody, Blue, Blue, ours: 0, theirs: 0, yellow: 0);
        Expect(checks, table, "a quadrant with no goals", new StackPiece[0][], Nobody, Blue, Blue, ours: 0, theirs: 0, yellow: 0);
    }

    private static void Expect(ValidationUtil.Checks checks, StringBuilder table, string what, StackPiece[][] goals,
        Alliance ownerNow, Alliance newOwner, Alliance us, int ours, int theirs, int yellow)
    {
        var stacks = new List<IReadOnlyList<StackPiece>>();
        foreach (StackPiece[] g in goals) stacks.Add(g);
        AiGoalValue.Value v = AiGoalValue.OfOwning(stacks, ownerNow, newOwner, us);
        checks.That(v.Ours == ours && v.Theirs == theirs && v.Yellow == yellow && v.Net == ours + theirs,
            $"worth: {what}: expected ours {ours}, theirs {theirs}, {yellow} yellow at stake; got ours {v.Ours}, theirs {v.Theirs}, {v.Yellow} yellow");
        table.Append($"\n  {what}: ours {v.Ours:+0;-0;0}, theirs {v.Theirs:+0;-0;0}, {v.Yellow} yellow at stake");
    }

    // ---- Strikes -------------------------------------------------------------------------------

    private static void Strikes(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nStrikes (showing, the face looking down into the field, wanted: strikes):");
        foreach ((FieldColour showing, FieldColour next, FieldColour want, int strikes) in new[]
                 {
                     (Y, R, B, 2), (Y, R, R, 1), (R, B, B, 1), (B, Y, B, 0), (R, B, Y, 2), (Y, B, B, 1), (Y, B, R, 2),
                 })
        {
            int got = AiToggleTask.StrikesTo(showing, next, want);
            checks.That(got == strikes, $"strikes: showing {showing}, {next} looking down, to {want}: expected {strikes}, got {got}");
            table.Append($"\n  {showing}, {next} next, to {want}: {got}");
        }
        checks.That(AiToggleTask.ColourOf(Red) == R && AiToggleTask.ColourOf(Blue) == B && AiToggleTask.ColourOf(Nobody) == Y,
            "an alliance's colour: red is red, blue is blue, nobody is yellow");
    }

    // ---- Choice --------------------------------------------------------------------------------

    private static void Choice(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nChoice:");
        Pick(checks, table, "points a second beats points (20 in 20 s, 10 in 5 s)", 1,
            new Option { Net = 20, Strikes = 2, Seconds = 20f }, new Option { Net = 10, Strikes = 1, Seconds = 5f });
        Pick(checks, table, "a Toggle worth nothing is not a trip", -1, new Option { Net = 0, Strikes = 1, Seconds = 5f });
        Pick(checks, table, "nor one worth less than nothing", -1, new Option { Net = -10, Strikes = 1, Seconds = 5f });
        Pick(checks, table, "nor one that shows ours already", 1,
            new Option { Net = 40, Strikes = 0, Seconds = 4f }, new Option { Net = 10, Strikes = 1, Seconds = 10f });
        Pick(checks, table, "nor one left alone", 1,
            new Option { Net = 40, Strikes = 1, Seconds = 4f, LeftAlone = true }, new Option { Net = 10, Strikes = 1, Seconds = 10f });
        Pick(checks, table, "nor one with no way there", 1,
            new Option { Net = 40, Strikes = 1, Seconds = float.PositiveInfinity }, new Option { Net = 10, Strikes = 1, Seconds = 10f });
        Pick(checks, table, "nor one with no way there, when it is the only one", -1,
            new Option { Net = 40, Strikes = 1, Seconds = float.PositiveInfinity });
        Pick(checks, table, "nothing at all", -1);
        // An opponent at it (5c): half off, not left out.
        Pick(checks, table, "one an opponent is at counts half", 1,
            new Option { Net = 10, Strikes = 1, Seconds = 10f, Less = 0.5f }, new Option { Net = 10, Strikes = 1, Seconds = 15f });
        Pick(checks, table, "but it is still a trip when it is the only one", 0, new Option { Net = 10, Strikes = 1, Seconds = 10f, Less = 0.5f });
        var half = new Option { Net = 10, Strikes = 1, Seconds = 10f, Less = 0.5f };
        checks.That(Mathf.Approximately(half.Expected, 5f) && Mathf.Approximately(half.Rate, 0.5f),
            $"choice: 10 points in 10 s with half off should be offered as 5, 0.5 a second; it is {half.Expected}, {half.Rate}");
    }

    private static void Pick(ValidationUtil.Checks checks, StringBuilder table, string what, int expected, params Option[] options)
    {
        int got = AiToggleTask.Choose(options);
        checks.That(got == expected, $"choice: {what}: expected {expected}, got {got}");
        table.Append($"\n  {what}: {got}");
    }

    // ---- When in the match -----------------------------------------------------------------------

    private const float NoClock = float.PositiveInfinity;

    private static void When(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nWhen in the match (share of a Toggle's points, early 0.2, from 50 s left to all of it at 30):");
        var at = new (float remaining, float share, string what)[]
        {
            (NoClock, 0.2f, "no match clock running"),
            (105f, 0.2f, "the start of a 105 s match"),
            (50f, 0.2f, "50 s left, where it starts to rise"),
            (45f, 0.4f, "45 s left, a quarter of the way up"),
            (40f, 0.6f, "40 s left, halfway up"),
            (30f, 1f, "30 s left, all of it"),
            (5f, 1f, "5 s left"),
            (0f, 1f, "0 s left"),
        };
        foreach (var (remaining, share, what) in at)
        {
            float got = AiToggleTask.ShareAt(remaining, 0.2f, 50f, 30f);
            checks.That(Mathf.Abs(got - share) < 1e-4f, $"when: at {what} a Toggle should count {share:F2} of its points; it counts {got:F3}");
            table.Append($"\n  {what}: {got:F2}");
        }
        float last = 0f;
        bool rising = true;
        for (float remaining = 110f; remaining >= 0f; remaining -= 0.5f)
        {
            float share = AiToggleTask.ShareAt(remaining, 0.2f, 50f, 30f);
            if (share < last - 1e-5f) rising = false;
            last = share;
        }
        checks.That(rising, "when: as the match runs down, a Toggle's share should never fall");
        checks.That(Mathf.Approximately(AiToggleTask.ShareAt(31f, 0.2f, 30f, 30f), 0.2f) && Mathf.Approximately(AiToggleTask.ShareAt(29f, 0.2f, 30f, 30f), 1f) &&
                    Mathf.Approximately(AiToggleTask.ShareAt(40f, 1.5f, 50f, 30f), 1f) && Mathf.Approximately(AiToggleTask.ShareAt(float.NaN, 0.2f, 50f, 30f), 0.2f),
            "when: rising from where it is full is a step there, and an early share past 1 or an unreadable clock still give a share from 0 to 1");

        // The shipped settings, against the first offers blue's two made in a 2v2 on the full field (12-13, no preloads):
        // the East Toggle, 10 in 10.5 s; the goal task, PinBlueYellow8 onto GoalBlueNorth, 5 in 18.3 s.
        var host = new GameObject("AiToggleTaskValidation settings") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiToggleTask shipped = host.AddComponent<AiToggleTask>();
            checks.That(Mathf.Approximately(shipped.earlyShare, 0.2f) && Mathf.Approximately(shipped.lateFrom, 50f) && Mathf.Approximately(shipped.fullFrom, 30f),
                $"when: the Toggle task should ship counting 0.2 early, rising from 50 s left to all at 30 (it has {shipped.earlyShare}, {shipped.lateFrom}, {shipped.fullFrom})");
            int Chosen(float remaining)
            {
                float share = AiToggleTask.ShareAt(remaining, shipped.earlyShare, shipped.lateFrom, shipped.fullFrom);
                var offers = new[]
                {
                    new AiChooser.Offer { Rate = 5f / 18.3f, Points = 5f, Seconds = 18.3f, What = "goal" },
                    new AiChooser.Offer { Rate = 10f / 10.5f * share, Points = 10f * share, Seconds = 10.5f, What = "Toggle" },
                    AiChooser.Offer.Nothing("no loader"), AiChooser.Offer.Nothing("no one to block"),
                };
                return AiChooser.Choose(offers, -1, 0.3f);
            }
            int start = Chosen(105f), noClock = Chosen(NoClock), late = Chosen(35f);
            checks.That(start == 0 && noClock == 0 && late == 1,
                $"when: a Toggle worth 10 in 10.5 s against a goal trip worth 5 in 18.3 s: the chooser should take the goal trip at the start " +
                $"and with no clock, and the Toggle with 35 s left; it takes {Name(start)}, {Name(noClock)} and {Name(late)}");
            table.Append($"\n  2v2 first offers (Toggle 10 in 10.5 s, goal 5 in 18.3 s): start {Name(start)}, no clock {Name(noClock)}, 35 s left {Name(late)}");
        }
        finally { Object.DestroyImmediate(host); }
    }

    private static string Name(int task) => task >= 0 ? AiChooser.TaskNames[task] : "nothing";

    // On SampleScene (Faces opened it): what blue's Toggle task offers with no clock and with 40 s left, against 10 s left.
    private static void PriceCountsTheShare(ValidationUtil.Checks checks, StringBuilder table)
    {
        MatchClock clock = Object.FindAnyObjectByType<MatchClock>();
        GameObject clockHost = null;
        var robot = new GameObject("AiToggleTaskValidation priced robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            if (clock == null)
            {
                // Not hidden: the task finds the clock with FindAnyObjectByType, which skips DontSave objects. The scene is not saved.
                clockHost = new GameObject("AiToggleTaskValidation clock");
                clock = clockHost.AddComponent<MatchClock>();
            }
            checks.That(clock.State != MatchClock.Phase.Running, $"price: in edit mode the match clock should not be running ({clock.State})");
            robot.transform.position = new Vector3(0f, 0f, -6f);
            RobotAlliance.Set(robot, Blue);
            AiRobot.MakeAi(robot);
            AiToggleTask task = robot.GetComponent<AiToggleTask>();
            AiChooser.Offer none = task.Price();
            clock.StartMatch(10f);
            AiChooser.Offer late = task.Price();
            clock.StartMatch(40f);
            AiChooser.Offer mid = task.Price();
            float midShare = AiToggleTask.ShareAt(40f, task.earlyShare, task.lateFrom, task.fullFrom);
            checks.That(late.Any, $"price: on SampleScene some Toggle should be worth a trip to blue ({late})");
            bool Scaled(AiChooser.Offer o, float share) => Mathf.Abs(o.Points - late.Points * share) < 1e-3f &&
                                                          Mathf.Abs(o.Rate - late.Rate * share) < 1e-4f && Mathf.Abs(o.Seconds - late.Seconds) < 1e-3f;
            checks.That(late.Any && Scaled(none, task.earlyShare),
                $"price: with no match clock it should offer {task.earlyShare:F2} of the points and points a second it offers with 10 s left, " +
                $"in the same seconds: '{none}' against '{late}'");
            checks.That(late.Any && Scaled(mid, midShare),
                $"price: with 40 s left it should offer {midShare:F2} of them: '{mid}' against '{late}'");
            table.Append($"\n\nPrice on SampleScene, blue: no clock '{none}'; 40 s left '{mid}'; 10 s left '{late}'");
        }
        finally
        {
            Object.DestroyImmediate(robot);
            if (clockHost != null) Object.DestroyImmediate(clockHost);
        }
    }

    // ---- Faces ---------------------------------------------------------------------------------

    private static void Faces(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\n\nFaces on SampleScene (up into the field, down into the field, out over the wall):");
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        Physics.SyncTransforms();
        checks.That(FieldLayout.TryBuild(out FieldLayout layout), "SampleScene should have perimeter walls to find its Toggles by");
        if (layout == null) return;
        var seen = 0;
        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            if (q.Toggle == null) continue;
            seen++;
            Vector2 inward = -q.Direction;
            FieldColour up = ToggleReading.Showing(q.Toggle, inward), down = ToggleReading.LookingDown(q.Toggle, inward);
            FieldColour outward = ToggleReading.Facing(q.Toggle, -inward, 0f);
            FieldColour expectedDown = q.Name == "North" || q.Name == "East" ? R : B;
            checks.That(up == Y && down == expectedDown && outward != up && outward != down,
                $"faces: the {q.Name} Toggle should show yellow up, {expectedDown} looking down into the field and the third colour out over the wall; it has {up}, {down}, {outward}");
            table.Append($"\n  {q.Name}: {up}, {down}, {outward}");
        }
        checks.That(seen == 4, $"SampleScene should have a Toggle in each of its four quadrants; found {seen}");
    }

    // ---- Wiring --------------------------------------------------------------------------------

    // Moving the robot, or anything on it, other than by asking AiDriver.
    private static readonly Regex WorksDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop|SetManualInput|AddTorque|AddForce|SetInput)\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]|\.(angularVelocity|linearVelocity|rotation|position)\s*=[^=]");

    private static void Wiring(ValidationUtil.Checks checks, StringBuilder table)
    {
        var robot = new GameObject("AiToggleTaskValidation robot") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            AiRobot.MakeAi(robot);
            AiToggleTask task = robot.GetComponent<AiToggleTask>();
            checks.That(task != null && task.State == AiToggleTask.TaskState.Off,
                $"an AI robot should get a Toggle task, off until told to play ({(task == null ? "none" : task.State.ToString())})");
        }
        finally { Object.DestroyImmediate(robot); }

        var host = new GameObject("AiToggleTaskValidation spawner") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var so = new SerializedObject(host.AddComponent<AiRobotSpawner>());
            SerializedProperty toggles = so.FindProperty("setToggles");
            checks.That(toggles != null && toggles.propertyType == SerializedPropertyType.Boolean && !toggles.boolValue,
                "the test spawner should have a Set Toggles switch, off unless set");
        }
        finally { Object.DestroyImmediate(host); }

        const string file = "Assets/Scripts/Ai/AiToggleTask.cs";
        string code = string.Join("\n", Array.ConvertAll(File.ReadAllLines(file), line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line.Substring(0, comment) : line;
        }));
        checks.That(WorksDirectly.IsMatch("motor.SetManualInput(1f, 0f);") && WorksDirectly.IsMatch("body.angularVelocity = v;") &&
                    WorksDirectly.IsMatch("rb.AddTorque(t);") && !WorksDirectly.IsMatch("if (a.position == b) driver.Stop();"),
            "the scan for moving things directly does not recognise what it is looking for");
        Match works = WorksDirectly.Match(code);
        checks.That(!works.Success, $"{file} moves something directly ('{(works.Success ? works.Value : "")}'); it should only ask AiDriver");
        checks.That(code.Contains("driver.DriveTo(") && code.Contains("driver.Swing(") && code.Contains("driver.Reach("),
            $"{file} should drive to the Toggle, turn to it and strike it through AiDriver; the scan cannot find it doing so");
        table.Append("\n\nWiring: an AI robot has a Toggle task, off; the spawner can set Toggles; the task moves the robot only through AiDriver.");
    }
}
