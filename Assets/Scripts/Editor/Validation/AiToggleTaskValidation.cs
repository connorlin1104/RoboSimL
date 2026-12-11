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
        Faces(checks, table);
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
    }

    private static void Pick(ValidationUtil.Checks checks, StringBuilder table, string what, int expected, params Option[] options)
    {
        int got = AiToggleTask.Choose(options);
        checks.That(got == expected, $"choice: {what}: expected {expected}, got {got}");
        table.Append($"\n  {what}: {got}");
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
