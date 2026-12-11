using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless: the test AI robot sets the lite field's one Toggle (North) to its
// colour, on its own, and slice 3d of Docs/Autonomous-Opponents.md is checked on what the field and
// the scoreboard say.
//
// AiToggleTaskValidation checks the arithmetic in edit mode. This is the half that cannot be argued:
// a real v3 driving to the real Toggle and striking it with its own nose.
//
//   - SET. It plays for blue. The North Toggle starts yellow, and the North goal has a yellow pin on
//     it: 1 yellow half, worth 10 to whoever owns it. Blue is two strikes away (yellow, red, blue). It
//     goes, strikes twice, stops: the game reads the Toggle set to blue, seated and untouched, and the
//     scoreboard gives blue the yellow half. It reckoned two strikes, and the Toggle turned exactly
//     twice, and no more.
//   - TURNED BACK. The test turns the Toggle on one face, as a strike would (back to yellow): waiting,
//     it looks again, goes back, and sets it to blue again.
//   - WILL NOT TURN. The Toggle held still (kinematic) and turned to yellow: it strikes it, misses,
//     strikes again, misses, and leaves it alone; and does not go back.
//   - WORTH NOTHING. The yellow pin taken off the North goal, and the task begun afresh: the Toggle is
//     worth nothing, and it does not go. (Its CONTROL is the first part: with the pin, it went.)
//
// What is claimed is read off the field: ToggleReading (the scoreboard's own reading of a Toggle),
// the scoreboard's entry for the North goal, the Toggle's own turns watched every physics step.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit (see HeadlessPlaySession):
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiToggleTaskSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, and the task's own log as notes
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiToggleTaskSessionValidation
{
    private const string Name = "AiToggleTaskSessionValidation";
    private const float SetSeconds = 60f;       // game time it is given to set the Toggle
    private const float Afterwards = 4f;        // ...and watched afterwards, for strikes it should not make
    private const float SpinOneFace = 30f;      // rad/s: the catch stops it one face on (RollerSnap)

    static AiToggleTaskSessionValidation() => Register(Name, Session, Restore, 1200);

    public static void RunBatch()
    {
        AiRobotSpawner spawner = StartAiSession(Name);
        var so = new SerializedObject(spawner);
        so.FindProperty("setToggles").boolValue = true;
        so.ApplyModifiedPropertiesWithoutUndo();
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    private static AiDriver driver;
    private static AiToggleTask task;
    private static RollerSnap toggle;
    private static Vector2 inward;
    private static int noted;
    private static float floor;

    private static void NoteLog()
    {
        IReadOnlyList<string> log = task.Log;
        for (; noted < log.Count; noted++) Note("task: " + log[noted]);
    }

    private static FieldColour Showing() => ToggleReading.Showing(toggle, inward);
    private static FieldColour SetTo() => ToggleReading.SetTo(toggle, inward);

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "starting";
        foreach (object _ in Hold(0.3f)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsInactive.Exclude);
        RobotMotorController ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        task = ai != null ? ai.GetComponentInParent<AiToggleTask>() : null;
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        RollerSnap[] toggles = Object.FindObjectsByType<RollerSnap>(FindObjectsInactive.Exclude);
        Claim(robots.Length == 2 && driver != null && task != null && board != null && toggles.Length == 1,
            $"two robots are on the field, an AI one with a Toggle task, the match is scored, and there is one Toggle " +
            $"({robots.Length} robots, {toggles.Length} Toggles)");
        if (task == null || board == null || toggles.Length != 1 || !FieldLayout.TryBuild(out FieldLayout layout)) yield break;
        toggle = toggles[0];
        FieldLayout.Quadrant quadrant = layout.QuadrantAt(FieldLayout.AxleOf(toggle));
        inward = -quadrant.Direction;
        floor = SolidBounds(ai.GetComponentInParent<AiRobot>().gameObject).min.y;
        GoalStack goal = quadrant.Goals.FirstOrDefault();
        var stack = new List<MatchRules.StackPiece>();
        if (goal != null) PieceHalves.ReadGoal(goal, stack);
        int atStake = goal != null ? MatchRules.ScoreGoal(stack, Alliance.None).YellowHalves : 0;
        Claim(quadrant.Name == "North" && Showing() == FieldColour.Yellow && SetTo() == FieldColour.Yellow && goal != null && atStake == 1,
            $"the North Toggle starts yellow and its goal shows one yellow half (the {quadrant.Name} Toggle shows {Showing()}; " +
            $"{(goal != null ? goal.name + ": " + goal.DescribeStack() : "no goal")}, {atStake} yellow)");
        if (goal == null) yield break;
        Alliance us = RobotAlliance.Of(ai);

        // Every face the Toggle comes to, every step, and whether a robot touches it.
        var faces = new List<FieldColour> { Showing() };
        bool touched = false;
        EachStep(() =>
        {
            FieldColour now = Showing();
            if (now != faces[faces.Count - 1]) faces.Add(now);
            if (ToggleReading.TouchedByRobot(toggle)) touched = true;
        });

        // --- Set ------------------------------------------------------------------------------------
        Doing = "setting the Toggle";
        float started = Time.time;
        while (task.Sets.Count < 1 && Time.time - started < SetSeconds) { NoteLog(); yield return null; }
        foreach (object _ in Hold(MatchScoreboard.LookEverySeconds * 2f)) yield return null;
        NoteLog();
        MatchScoreboard.GoalEntry entry = board.Goals.FirstOrDefault(e => e.Goal == goal);
        AiToggleTask.Record first = task.Sets.Count > 0 ? task.Sets[0] : default;
        Claim(us == Alliance.Blue && task.Sets.Count >= 1 && SetTo() == FieldColour.Blue,
            $"playing for blue, it set the North Toggle to blue: the game reads it set to blue, seated and untouched ({us}; " +
            $"{task.Sets.Count} set; reads {SetTo()}, shows {Showing()}, seated {toggle.Seated}, touched {ToggleReading.TouchedByRobot(toggle)})");
        Claim(entry.Score.YellowOwner == Alliance.Blue && entry.Score.Blue == MatchRules.YellowPinHalfPoints,
            $"...and the scoreboard gives blue the North goal's yellow half ({goal.name}: yellow {entry.Score.YellowOwner}'s, blue {entry.Score.Blue}, red {entry.Score.Red})");
        Claim(first.Planned == 2 && first.Strikes == 2 && faces.SequenceEqual(new[] { FieldColour.Yellow, FieldColour.Red, FieldColour.Blue }),
            $"...in the strikes it reckoned when it chose it, and the Toggle turned exactly that: 2 strikes, yellow, red, blue " +
            $"(reckoned {first.Planned}, struck {first.Strikes}; it showed {string.Join(", ", faces)})");
        int turnsThen = faces.Count;
        foreach (object _ in Hold(Afterwards)) yield return null;
        NoteLog();
        Claim(faces.Count == turnsThen && SetTo() == FieldColour.Blue && task.State == AiToggleTask.TaskState.Waiting,
            $"...and struck it no more: {Afterwards} s later still blue, the task waiting (turned {faces.Count - turnsThen} more; reads {SetTo()}; {task.State})");

        // --- Turned back ----------------------------------------------------------------------------
        Doing = "turned back";
        Rigidbody body = toggle.GetComponent<Rigidbody>();
        Vector3 axis = (toggle.transform.rotation * toggle.GetComponent<HingeJoint>().axis).normalized;
        // The way a strike turns it: the top away from the field.
        float away = Mathf.Sign(Vector3.Dot(axis, Vector3.Cross(Vector3.up, -new Vector3(inward.x, 0f, inward.y))));
        body.WakeUp();
        body.angularVelocity = axis * (away * SpinOneFace);
        started = Time.time;
        while ((Showing() != FieldColour.Yellow || !toggle.Seated) && Time.time - started < 3f) yield return null;
        Claim(Showing() == FieldColour.Yellow, $"the test turns the Toggle on one face, the way a strike does: blue to yellow (it shows {Showing()})");
        int setsThen = task.Sets.Count;
        started = Time.time;
        while (task.Sets.Count <= setsThen && Time.time - started < SetSeconds) { NoteLog(); yield return null; }
        foreach (object _ in Hold(MatchScoreboard.LookEverySeconds * 2f)) yield return null;
        NoteLog();
        AiToggleTask.Record again = task.Sets.Count > setsThen ? task.Sets[setsThen] : default;
        Claim(task.Sets.Count == setsThen + 1 && again.Strikes == 2 && again.Planned == 2 && SetTo() == FieldColour.Blue,
            $"turned back, it looked again, went back and set it to blue again, in the 2 strikes it reckoned " +
            $"({task.Sets.Count - setsThen} set; reckoned {again.Planned}, struck {again.Strikes}; reads {SetTo()})");

        // --- Will not turn --------------------------------------------------------------------------
        Doing = "a Toggle that will not turn";
        foreach (object _ in Hold(1f)) yield return null;
        Vector3 axle = FieldLayout.AxleOf(toggle);
        body.isKinematic = true;
        Quaternion turn = Quaternion.AngleAxis(away * RollerSnap.FaceSpacingDeg, axis);
        body.position = axle + turn * (body.position - axle);
        body.rotation = turn * body.rotation;
        body.transform.SetPositionAndRotation(body.position, body.rotation);
        Physics.SyncTransforms();
        Claim(Showing() == FieldColour.Yellow, $"the test holds the Toggle still and turns it to yellow (it shows {Showing()})");
        started = Time.time;
        while (!task.IsLeftAlone(toggle) && Time.time - started < SetSeconds) { NoteLog(); yield return null; }
        NoteLog();
        Claim(task.IsLeftAlone(toggle) && task.Strikes == task.missesPerToggle && task.Misses == task.missesPerToggle && Showing() == FieldColour.Yellow,
            $"a Toggle that will not turn: it struck it {task.missesPerToggle} times, each a miss, then left it alone " +
            $"(left alone {task.IsLeftAlone(toggle)}; struck {task.Strikes}, missed {task.Misses})");
        foreach (object _ in Hold(1f)) yield return null;
        touched = false;
        foreach (object _ in Hold(Afterwards)) yield return null;
        NoteLog();
        Claim(!touched && task.State == AiToggleTask.TaskState.Waiting,
            $"...and did not go back to it: not touched in the next {Afterwards} s, the task waiting (touched {touched}; {task.State})");

        // --- Worth nothing --------------------------------------------------------------------------
        Doing = "worth nothing";
        var seated = new List<Rigidbody>();
        goal.SeatedPieces(seated);
        Claim(seated.Count == 1, $"the North goal has its one pin ({goal.DescribeStack()})");
        if (seated.Count != 1) yield break;
        OnFloor(seated[0], new Vector2(16.6f, -10.7f), seated[0].rotation);
        foreach (object _ in Hold(1f)) yield return null;
        task.Stop();
        Vector2 was = driver.Position;
        task.Begin();
        foreach (object _ in Hold(Afterwards)) yield return null;
        StopEachStep();
        NoteLog();
        float moved = (driver.Position - was).magnitude;
        Claim(goal.SeatedCount == 0 && task.State == AiToggleTask.TaskState.Waiting && moved < Still * 3f &&
              task.Log.Count > 0 && task.Log[task.Log.Count - 1].Contains("no Toggle is worth a trip"),
            $"with no yellow on the North goal its Toggle is worth nothing, though it shows yellow, not blue: begun afresh, it does not go " +
            $"({goal.DescribeStack()}; {task.State}, moved {moved:F2}; last said '{(task.Log.Count > 0 ? task.Log[task.Log.Count - 1] : "")}')");
    }

    private static void OnFloor(Rigidbody piece, Vector2 spot, Quaternion rotation)
    {
        PutAtRest(piece, spot, floor + 5f, rotation);
        float above = SolidBounds(piece.gameObject).min.y - (floor + 0.02f);
        PutAtRest(piece, spot, piece.worldCenterOfMass.y - above, rotation);
    }
}
