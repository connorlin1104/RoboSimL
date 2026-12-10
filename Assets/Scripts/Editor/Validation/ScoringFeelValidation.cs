using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static ScoringFeelProbe;

// SCORING WITH v3 AS CONNOR DOES IT: the held stack meets what is on the goal, nothing hooks a scored
// piece and carries it off, and the scoring intake takes only what is in it.
//
// Connor, 12-08: "the cups and pins clip into each other and stick, so when one part is still in the
// intake the entire chain gets dragged" (while scoring: outtaking with the lift going up), and "the
// intake for the second mouth of v3 is too much ... it grabs the stuff under it even when it's clearly
// above it" (he wants it to grab only what is really in its rollers).
//
// The real 654V_v3 on the field as it ships, backed in at the central goal (which starts with a pin),
// carrying a cup under a pin, wrist at its stop, lowered at full speed until the lift stops on the goal:
// ScoringFeelProbe's rig. Edit-mode simulation sends no trigger messages and Time.time stands still, so
// the rig fills each mouth's touching pieces from the overlaps and moves IntakePull's two timestamps back
// a step each step (see the probe).
//
// Claims:
//   1. Lowered onto the goal with the intake idle, no copy of the held stack is ever muted against a piece
//      on the goal: the stack meets it. (Every loose piece touching v3's long mouth box used to be a
//      ghost to the stack lowered onto it.)
//   2. Let go as the AI does it (outtake while the lift rises at 0.5), the goal counts all three.
//   3. One piece out, a 0.8 s wait, then the lift up at 0.3 with the other still held: nothing on the goal
//      rises more than DraggedBy. (The rollers turned solid inside the cup when its second of passing
//      through ran out, and carried it up with the goal's own pin: both rose 2.4.)
//   4. The stack scored, the empty scoring intake lowered until the top piece just TOUCHES its mouth box
//      (its centre outside): pulling for 0.5 s takes nothing. The top piece moved to have its centre
//      inside the box is taken at once.
//   5. Carried nested (v3 carries the pin's tip inside the cup), the cup let go and its half second of
//      passing through the held pin's copy up: while the cup is still inside that copy, the copy stays
//      muted against it; moved clear, they meet again.
//
//   Unity -batchmode -quit -projectPath . -executeMethod ScoringFeelValidation.RunBatchValidate
public static class ScoringFeelValidation
{
    private const string Title = "Scoring Feel";

    [MenuItem("Tools/RoboSim/Validate/Validate Scoring Feel", false, 71)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var report = new StringBuilder();
        int checks = 0;
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        SimulationMode previous = Physics.simulationMode;
        try
        {
            checks += TheStackMeetsTheGoal(report);
            checks += NothingIsCarriedUp(report);
            checks += TheMouthTakesOnlyWhatIsInIt(report);
            checks += TheStackDoesNotHookWhatItLetGo(report);
        }
        finally
        {
            Physics.simulationMode = previous;
            if (!Application.isBatchMode && !string.IsNullOrEmpty(restoreTo))
                EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);   // discards every simulated pose
        }
        return $"{Title}: PASSED ({checks} checks)\n{report.ToString().TrimEnd()}";
    }

    // 1 and 2.
    private static int TheStackMeetsTheGoal(StringBuilder report)
    {
        Rig r = Ready(0f);
        List<Collider> pin = Solid(r.goalPin);
        int muted = 0;
        float into = 0f;
        void Watch()
        {
            List<Collider> copies = Proxies(r);
            foreach (Collider copy in copies)
                foreach (Collider c in pin)
                    if (Physics.GetIgnoreCollision(copy, c)) muted++;
            into = Mathf.Max(into, MaxPen(copies, pin));
        }
        int steps = 0;
        for (; steps < 500 && !r.lift.Stalled && r.lift.Progress > 0.01f; steps++) { Step(r, -1f, 0f, 0f); Watch(); }
        Hold(r, -1f, 0f, 0f, 30, Watch);
        ValidationUtil.Assert(steps > 0 && muted == 0,
            $"1. Lowered onto the central goal with the intake idle, the held stack's copies were muted against the goal's pin " +
            $"{muted} times (pair-steps): it passed through what it was lowered onto. Only a piece the intake could take, while it pulls, " +
            "passes through the stack.");

        LastEjectField.SetValue(r.scoring, -10f);   // nothing let go of lately
        int n = 0;
        while (r.scoring.HeldCount > 0 && n++ < 200) Step(r, 0.5f, 0f, -1f);
        Hold(r, 0.5f, 0f, 0f, 100);
        Hold(r, 0f, 0f, 0f, 150);
        var seated = new List<Rigidbody>();
        r.goal.SeatedPieces(seated);
        ValidationUtil.Assert(seated.Count == 3 && seated[1] == r.cup && seated[2] == r.pin,
            $"2. Lowered in and let go as the AI does it (outtake while the lift rises at 0.5), the goal counts {r.goal.DescribeStack()}, " +
            $"not its pin, {r.cup.name} and {r.pin.name}.");
        report.AppendLine($"  1. lowered at full speed for {steps * Dt:0.00} s, the lift stopped on the goal; the held copies were never muted " +
                          $"against its pin and went {into:0.000} into it at most");
        report.AppendLine($"  2. let go as the AI does: {r.goal.DescribeStack()}");
        return 2;
    }

    // 3.
    private static int NothingIsCarriedUp(StringBuilder report)
    {
        Rig r = Ready(0f);
        Lower(r, false);
        LastEjectField.SetValue(r.scoring, -10f);
        int n = 0;
        while (r.scoring.HeldCount > 1 && n++ < 50) Step(r, 0f, 0f, -1f);
        ValidationUtil.Assert(r.scoring.HeldCount == 1 && IntakePull.CarrierOf(r.cup) == null,
            $"3. Fixture: one tap of outtake should let the cup go and keep the pin (holding {r.scoring.HeldCount}).");
        Rigidbody[] watch = { r.goalPin, r.cup };
        float[] from = watch.Select(p => p.worldCenterOfMass.y).ToArray();
        var rose = new float[watch.Length];
        void Track() { for (int i = 0; i < watch.Length; i++) rose[i] = Mathf.Max(rose[i], watch[i].worldCenterOfMass.y - from[i]); }
        Hold(r, 0f, 0f, 0f, 80, Track);
        Hold(r, 0.3f, 0f, 0f, 150, Track);
        Hold(r, 0f, 0f, 0f, 150, Track);
        ValidationUtil.Assert(rose.Max() <= DraggedBy,
            $"3. One piece out, 0.8 s, then the lift up at 0.3 still holding the pin: the goal's pin rose {rose[0]:0.000} and the cup " +
            $"{rose[1]:0.000} (at most {DraggedBy}). The robot or the held stack turned solid while still inside the cup and carried it up, " +
            "with what it is pressed into.");
        report.AppendLine($"  3. one piece out, wait, lift at 0.3 holding the other: the goal's pin rose {rose[0]:0.000}, the cup {rose[1]:0.000}; " +
                          $"goal {r.goal.DescribeStack()}");
        return 2;
    }

    // 4.
    private static int TheMouthTakesOnlyWhatIsInIt(StringBuilder report)
    {
        Rig r = Ready(0f);
        Lower(r, false);
        LastEjectField.SetValue(r.scoring, -10f);
        int n = 0;
        while (r.scoring.HeldCount > 0 && n++ < 200) Step(r, 0.5f, 0f, -1f);
        Hold(r, 0.5f, 0f, 0f, 100);
        Hold(r, 0f, 0f, 0f, 150);

        BoxCollider mouth = (BoxCollider)r.scoring.GetComponent<Collider>();
        Rigidbody[] onGoal = { r.goalPin, r.cup, r.pin };
        Rigidbody top = onGoal.OrderByDescending(p => p.worldCenterOfMass.y).First();
        bool Touching() => Overlaps(mouth, mouth.transform.position, mouth.transform.rotation, top);
        bool CentreIn() => Inside(mouth, mouth.transform.position, mouth.transform.rotation, mouth.transform.lossyScale, top.worldCenterOfMass);
        int steps = 0;
        while (!Touching() && steps++ < 600 && r.lift.Progress > 0.01f) Step(r, -0.2f, 0f, 0f);
        Hold(r, 0f, 0f, 0f, 20);
        bool touching = Touching(), centreIn = CentreIn();
        float gap = Lowest(mouth) - Top(top), holdAbove = r.scoring.holdPoint.position.y - top.worldCenterOfMass.y;
        ValidationUtil.Assert(touching && !centreIn,
            $"4. Fixture: lowered slowly, the scoring mouth should come to just touch {top.name} with its centre outside (touching {touching}, " +
            $"centre inside {centreIn}, lift {r.lift.Progress:0.00}).");
        Hold(r, 0f, 0f, 1f, 50);
        ValidationUtil.Assert(r.scoring.HeldCount == 0,
            $"4. With its mouth box only touching {top.name} (the box's bottom {gap:+0.00;-0.00} above its top, the hold point {holdAbove:0.00} " +
            $"above its centre), pulling took {string.Join(", ", HeldNames(r))} off the goal. A scoring mechanism takes only a piece that is in it.");
        Hold(r, 0f, 0f, 0f, 5);

        Vector3 move = r.scoring.MouthCentre - top.worldCenterOfMass;
        top.transform.position += move;
        top.linearVelocity = Vector3.zero;
        top.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
        Step(r, 0f, 0f, 1f);
        ValidationUtil.Assert(r.scoring.IsCarrying(top),
            $"4. {top.name} moved to the middle of the scoring mouth, pulling did not take it (holding {string.Join(", ", HeldNames(r))}).");
        report.AppendLine($"  4. the empty scoring mouth just touching {top.name} (box bottom {gap:+0.00;-0.00} above its top, hold point " +
                          $"{holdAbove:0.00} above its centre): pulling 0.5 s took nothing; with its centre in the mouth, taken at once");
        return 3;
    }

    // 5. At the spawn, nothing simulated: the scoring intake's own per-step work, run by hand.
    private static int TheStackDoesNotHookWhatItLetGo(StringBuilder report)
    {
        Rig r = Setup(0f);
        MethodInfo fixedUpdate = typeof(IntakePull).GetMethod("FixedUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
        r.scoring.dropGhostSeconds = 0f;   // the robot's own pass-through is ScoringDropValidation's; only the copies here
        ValidationUtil.Assert(r.scoring.EjectOneNow() && IntakePull.CarrierOf(r.cup) == null && r.scoring.IsCarrying(r.pin),
            "5. Fixture: one eject should let the cup go and keep the pin.");
        List<Collider> copies = Proxies(r);
        bool Muted() => copies.Any(copy => Solid(r.cup).Any(c => Physics.GetIgnoreCollision(copy, c)));
        float inside = MaxPen(copies, Solid(r.cup));
        ValidationUtil.Assert(copies.Count > 0 && inside > 0f,
            $"5. Fixture: carried nested, the held pin's copy ({copies.Count} colliders) should be inside the cup as it is let go (by {inside:0.000}).");
        var released = (Dictionary<Rigidbody, float>)ReleasedAtField.GetValue(r.scoring);
        ValidationUtil.Assert(released.ContainsKey(r.cup), "5. Fixture: the intake should note when it let the cup go.");
        released[r.cup] -= 1f;   // a second ago: Time.time stands still in edit mode
        fixedUpdate.Invoke(r.scoring, null);
        ValidationUtil.Assert(Muted(),
            $"5. A second after it was let go, still {inside:0.000} inside the held pin's copy, the cup was switched back on against it: " +
            "the copy hooks it and carries it off with the stack.");
        r.cup.transform.position += Vector3.right * 6f;
        Physics.SyncTransforms();
        fixedUpdate.Invoke(r.scoring, null);
        ValidationUtil.Assert(!Muted(), "5. ...and moved clear of the copy, the two should meet again.");
        report.AppendLine($"  5. the cup let go {inside:0.000} inside the held pin's copy stays passing through it past its half second, until clear");
        return 3;
    }

    private static IEnumerable<string> HeldNames(Rig r)
    {
        var held = new List<Rigidbody>();
        r.scoring.HeldPieces(held);
        return held.Count == 0 ? new[] { "nothing" } : held.Select(h => h.name);
    }
}
