using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using static MatchRules;

// Skills (Connor 12-26): one total, the two alliances' points added. Every red and blue half scores 5 as in a
// match; a yellow half counts (10) only in a quadrant whose Toggle shows the colour of the alliance goal in it.
//   - Rules, no scene: who owns a quadrant's yellow, for each alliance goal and each Toggle colour; then whole
//     quadrants and the Midfield, every total worked out by hand from that rule, never by calling the rules again.
//   - The full field, edit mode: every quadrant has one alliance goal, two red and two blue, and FieldLayout
//     knows which. SkillsSetup takes the pin off each of the 5 neutral goals and nothing else, so every goal
//     reads empty; and it switches off an AI robot's spawner.
public static partial class MatchValidation
{
    private static void Skills(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nSkills (one total; yellow counts while its quadrant's Toggle shows its alliance goal's colour):");

        // Who owns the yellow: the quadrant's alliance goal's alliance, while its Toggle is that colour.
        SkillsOwner(checks, table, Alliance.Red, R, Alliance.Red);
        SkillsOwner(checks, table, Alliance.Red, B, Alliance.None);     // a match would give it to blue
        SkillsOwner(checks, table, Alliance.Red, Y, Alliance.None);
        SkillsOwner(checks, table, Alliance.Blue, B, Alliance.Blue);
        SkillsOwner(checks, table, Alliance.Blue, R, Alliance.None);    // a match would give it to red
        SkillsOwner(checks, table, Alliance.Blue, Y, Alliance.None);
        SkillsOwner(checks, table, Alliance.None, R, Alliance.None);    // a quadrant with no alliance goal
        SkillsOwner(checks, table, Alliance.None, B, Alliance.None);

        // The manual's quadrant again (Rules): goal A shows 3 red halves and 1 blue, goal B 3 yellow halves.
        //   Red halves 3 x 5 = 15, blue 1 x 5 = 5, yellow 3 x 10 = 30 when it counts.
        //   In a red-goal quadrant: Toggle red 15 + 5 + 30 = 50; Toggle blue 20 (a match: 15 / 35); yellow 20.
        //   In a blue-goal quadrant: Toggle blue 50; Toggle red 20 (a match: 45 / 5); yellow 20.
        var goalA = new List<StackPiece> { Pin(B, R), OpaqueUp, Pin(Y, R), OpaqueUp, Pin(Y, R), OpaqueDown, Pin(B, R) };
        var goalB = new List<StackPiece> { Pin(Y, Y), OpaqueUp, Pin(B, Y), OpaqueUp, Pin(R, Y) };
        SkillsQuadrant(checks, table, "red-goal quadrant, Toggle red", goalA, goalB, Alliance.Red, R, 50);
        SkillsQuadrant(checks, table, "red-goal quadrant, Toggle blue", goalA, goalB, Alliance.Red, B, 20);
        SkillsQuadrant(checks, table, "red-goal quadrant, Toggle yellow", goalA, goalB, Alliance.Red, Y, 20);
        SkillsQuadrant(checks, table, "blue-goal quadrant, Toggle blue", goalA, goalB, Alliance.Blue, B, 50);
        SkillsQuadrant(checks, table, "blue-goal quadrant, Toggle red", goalA, goalB, Alliance.Blue, R, 20);

        // Blue halves count as much as red ones: one pin, blue half up, in a quadrant with nothing owned. 5.
        SkillsQuadrant(checks, table, "a blue half alone", new List<StackPiece> { Pin(R, B) }, new List<StackPiece>(),
            Alliance.Red, Y, 5);

        // The Midfield as in a match, with one robot: a yellow/yellow pin on the Midfield goal shows one yellow half.
        //   The red robot in the Midfield: red owns it (1 robot to 0), 10, and the robot 8: 18. Out of it: 0.
        var midfieldPin = new List<StackPiece> { Pin(Y, Y) };
        SkillsMidfield(checks, table, "Midfield goal Y/Y, the robot in the Midfield", midfieldPin, 1, 18);
        SkillsMidfield(checks, table, "Midfield goal Y/Y, the robot outside it", midfieldPin, 0, 0);

        SkillsField(checks, table);
    }

    private static void SkillsOwner(ValidationUtil.Checks checks, StringBuilder table, Alliance allianceGoal, FieldColour toggle,
        Alliance expected)
    {
        Alliance got = SkillsOwnerOf(allianceGoal, toggle);
        table.Append($"\n  {allianceGoal} alliance goal, Toggle {toggle}: yellow owned by {got}");
        checks.That(got == expected,
            $"Skills: a quadrant with a {allianceGoal} alliance goal and its Toggle {toggle} should give its yellow to {expected}, got {got}.");
    }

    private static void SkillsQuadrant(ValidationUtil.Checks checks, StringBuilder table, string name,
        List<StackPiece> goalA, List<StackPiece> goalB, Alliance allianceGoal, FieldColour toggle, int expected)
    {
        Alliance owner = SkillsOwnerOf(allianceGoal, toggle);
        GoalScore a = ScoreGoal(goalA, owner), b = ScoreGoal(goalB, owner);
        int total = SkillsTotal(a.Red + b.Red, a.Blue + b.Blue);
        table.Append($"\n  Skills, {name}: {Describe(goalA)}  +  {Describe(goalB)}  ->  {total} (by hand: {expected})");
        checks.That(total == expected, $"Skills, {name}: expected {expected}, got {total} (red {a.Red + b.Red}, blue {a.Blue + b.Blue}).");
    }

    private static void SkillsMidfield(ValidationUtil.Checks checks, StringBuilder table, string name, List<StackPiece> stack,
        int robotsIn, int expected)
    {
        GoalScore s = ScoreGoal(stack, MidfieldOwner(robotsIn, 0));
        int total = SkillsTotal(s.Red + MidfieldPoints(robotsIn), s.Blue);
        table.Append($"\n  Skills, {name}: {total} (by hand: {expected})");
        checks.That(total == expected, $"Skills, {name}: expected {expected}, got {total}.");
    }

    // ---- The field, made ready for Skills ------------------------------------------------------

    private static void SkillsField(ValidationUtil.Checks checks, StringBuilder table)
    {
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        Physics.SyncTransforms();
        bool built = FieldLayout.TryBuild(out FieldLayout layout);
        checks.That(built, "Skills: FieldLayout could not find the full field's walls.");
        if (!built) return;

        // Each quadrant's alliance goal, read off the goals' names by hand here.
        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            string[] allianceGoals = q.Goals.Select(g => g.name).Where(n => n.StartsWith("GoalRed") || n.StartsWith("GoalBlue")).ToArray();
            Alliance expected = allianceGoals.Length == 1 ? (allianceGoals[0].StartsWith("GoalRed") ? Alliance.Red : Alliance.Blue) : Alliance.None;
            table.Append($"\n  Skills: the {q.Name} quadrant's alliance goal is {q.AllianceGoal} ({string.Join(", ", q.Goals.Select(g => g.name))})");
            checks.That(allianceGoals.Length == 1 && q.AllianceGoal == expected,
                $"Skills: the {q.Name} quadrant should hold one alliance goal and know its alliance; it holds " +
                $"{allianceGoals.Length} ({string.Join(", ", allianceGoals)}), and FieldLayout says {q.AllianceGoal}.");
        }
        int reds = layout.Quadrants.Count(q => q.AllianceGoal == Alliance.Red), blues = layout.Quadrants.Count(q => q.AllianceGoal == Alliance.Blue);
        checks.That(reds == 2 && blues == 2, $"Skills: the full field should have 2 quadrants with a red alliance goal and 2 with a blue one, has {reds} and {blues}.");

        // The pins on the goals at the start: one on each neutral goal, none on an alliance goal.
        var seated = new List<Rigidbody>();
        var onGoals = new List<string>();
        foreach (GoalStack goal in Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude))
        {
            goal.SeatedPieces(seated);
            onGoals.AddRange(seated.Where(p => p.name.StartsWith("Pin")).Select(p => p.name));
        }
        List<string> pinsBefore = ActivePins();

        // An AI robot on the field, as the Add Test AI Robot tool puts one there.
        var aiHolder = new GameObject("SkillsTestAiSpawner");
        SceneManager.MoveGameObjectToScene(aiHolder, scene);
        AiRobotSpawner spawner = aiHolder.AddComponent<AiRobotSpawner>();
        int off = SkillsSetup.SwitchOffAiRobots(scene);
        checks.That(off == 1 && !spawner.enabled, $"Skills: SkillsSetup should switch off the field's one AI robot spawner ({off} switched off; it is {(spawner.enabled ? "on" : "off")}).");

        var taken = new List<string>();
        SkillsSetup.TakeGoalPins(scene, taken);
        List<string> pinsAfter = ActivePins();
        List<string> gone = pinsBefore.ToList();
        foreach (string name in pinsAfter) gone.Remove(name);
        table.Append($"\n  Skills: pins on the goals at the start {onGoals.Count} ({string.Join(", ", onGoals.OrderBy(n => n))}); " +
                     $"SkillsSetup took {taken.Count}; {pinsBefore.Count} pins on the field before, {pinsAfter.Count} after");
        checks.That(onGoals.Count == 5, $"Fixture: the full field should start with a pin on each of its 5 neutral goals, has {onGoals.Count} on goals.");
        checks.That(taken.OrderBy(n => n).SequenceEqual(onGoals.OrderBy(n => n)) && gone.OrderBy(n => n).SequenceEqual(onGoals.OrderBy(n => n)),
            $"Skills: SkillsSetup should take exactly the pins on the goals off the field ({string.Join(", ", onGoals.OrderBy(n => n))}); " +
            $"it took {string.Join(", ", taken.OrderBy(n => n))}, and the field lost {string.Join(", ", gone.OrderBy(n => n))}.");

        var stack = new List<StackPiece>();
        string[] notEmpty = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude)
            .Where(g => { PieceHalves.ReadGoal(g, stack); return stack.Count > 0; }).Select(g => $"{g.name} '{Describe(stack)}'").ToArray();
        checks.That(notEmpty.Length == 0, $"Skills: after SkillsSetup no goal should hold a pin, but {string.Join(", ", notEmpty)}.");
    }

    private static List<string> ActivePins() => Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
        .Where(rb => rb.name.StartsWith("Pin") && GamePiece.IsPiece(rb.gameObject)).Select(rb => rb.name).ToList();
}
