using System;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PhysicalScoringProbe;
using Object = UnityEngine.Object;

// A piece scores where the goal's and the pieces' own colliders put it (Connor, 12-05: "just use the colliders
// we made for them to score"), and since 12-24 the goal's magnet floats a piece dropped near its place into it
// and holds it there (claim 7; Connor: "right now its super hard to score, just add it back"). Claims 1-6 check,
// with the magnet OFF, that the colliders really do stack pieces where the goal reader, GoalStack, looks for them
// (those are the places the magnet holds pieces in, and what a stack does once it is knocked loose), and that
// the reader counts only what is really in its place. Claim 7 is the magnet, as Play runs it.
//
// On one of SampleScene's neutral goals and its own pieces AS SAVED (0.01 walls), woken the way Play
// wakes them, in edit mode, stepped by hand with PhysicalScoringProbe's rig. Nothing is saved.
//
// Claims:
//   0. Every piece is saved GamePiece.CollisionMode (continuous: at 0.01 thick, the walls let a fast
//      piece through without it; the probe's V0, Discrete, clipped 29 drops of 72), and carries the
//      MinHeightClamp that gives it GamePiece.SolverIterations as it wakes (Unity does not save them).
//   1. Lowered gently, a pin in the empty pocket, a cup on it and a pin in that cup, then a cup and a
//      pin more, each come to rest on the axis, upright, still and inside nothing, right way up or
//      turned over alike, at the height GoalStack.TryGetSeat says, and the goal counts each as it
//      comes to rest (the flipped cup that counted 3 s late included).
//   2. What does not nest stays out: the goal offers no place to a cup on an empty pocket or a pin on
//      a pin, and lowered there anyway they come to rest out of every place and are not counted.
//   3. The goal counts only a piece in its place: leaning, off the axis, hovering above its place,
//      falling, spinning or held (kinematic), it does not; nor anything above a piece out of place.
//      But it counts a tower bent 8 deg at each of two joints (16 at the top), a pin pushed 0.3 into its
//      cup, and a pin 0.2 across its cup: each is still in the piece under it (Connor 12-08: "scoring isn't accurate when
//      the tower is slightly leaning or pins not perfectly in the cup"). Each piece is read against the
//      one under it, along that piece's own axis. Checked LAST, on 6's five pieces: moving pieces about
//      and putting them back changes how the next simulation comes out by more than 4's 0.02 allows.
//   4. Lowered into its place and THEN let go, as AiScore and a real v3 do it, with the robot holding it
//      rigid: a quarter of AiScore.lineUpWithin off the axis, every one counted; out to lineUpWithin, at
//      least RimFloor of 96 (four steps out, four turns about its axis, both ways up, three cases). A
//      piece perched on a rim is a coin toss: until 12-13 this was nine lowerings, all lucky ones.
//   5. Dropped 1.0 and 3.2 above its place (players let go from up there), 0 / 0.1 / 0.2 off the axis,
//      upright and leaning 10 deg, either way up: at most DropGrazeMost of the 72 end a little inside a
//      wall (none past DropGrazeDepth, none sunk below its place); and centred and upright, it is
//      counted. Until 12-13 none might: those 72 were lucky, the colliders alone graze 2 of 120 nearby.
//   6. Five pieces stacked and left alone for 10 s do not move, and all five are counted. (Pressing
//      the fifth in leans the tower and wedges it a little: reported, not claimed.)
//   7. THE MAGNET (GoalStack.StepPull). Dropped 1.5 and 3.2 above its place, 0 / 0.2 / 0.35 off the axis,
//      upright and leaning 20, either way up, three cases: every one of the 72 is caught, floated in and
//      counted within CountWithin s, and ends on the axis, upright, near the height the colliders rest it at,
//      and inside nothing past MagnetClip. Caught: a piece in the funnel over its place, still or falling as
//      a dropped piece falls. Not caught: outside the funnel, too high, knocked sideways, rising, falling
//      faster than a dropped piece, tumbling, lying down, a pin over a pin, a cup over the empty pocket,
//      held. Five held and left 10 s do not move, are all counted and fall asleep; a held piece does not
//      collide with the others on its goal and, above the pocket pin, has no gravity. Taken by an intake
//      (GoalStack.ReleaseIfHeld) or turned kinematic, a piece and everything above it are let go, their
//      collisions and gravity back. Knocked by a box at 9 u/s, a held stack still comes apart above the hit.
//   Every step goes through PhysicalScoringProbe.Step, which runs the goal's magnet first, as Play does,
//   unless PullOff (claims 0-6).
//
//   Unity -batchmode -quit -projectPath . -executeMethod PhysicalScoringValidation.RunBatchValidate
public static class PhysicalScoringValidation
{
    private const string Title = "Physical Scoring";
    private const float SameHeight = 0.02f;  // turned over, a piece rests within this of the right way up (measured 0.002)
    private const float Settled = 0.02f;     // units a stack left alone for 10 s may move in all (measured 0.000)
    private const int DropGrazeMost = 4;     // of 72 drops, ending a little inside a wall: the colliders alone do it too
                                             // (2 of 120 from 3.2 up, 0.039 and 0.044 in; the pull 1 of 120; GoalPullProbe 12-13;
                                             // here 2, one centred cup both ways up)
    private const float DropGrazeDepth = 0.05f;  // deepest such a drop may end inside something
    private const int RimFloor = 68;         // of 96 lowered out to lineUpWithin, counted (measured 80 with no magnet or pull)
    private const float CountWithin = 1f;    // s from let go to counted, with the magnet (the old magnet: 3 s)
    private const float MagnetOnAxis = 0.03f;  // units off the axis a held piece may end
    private const float MagnetTilt = 2f;     // degrees a held piece may lean
    private const float MagnetHeight = 0.1f; // units from where the colliders rest it, a held piece may end
    private const float MagnetClip = 0.03f;  // units inside something a held piece may end (a pin turned on its axis in a cup: 0.027)
    private const int MagnetRimFloor = 92;   // of 96 lowered out to lineUpWithin, counted with the magnet

    [MenuItem("Tools/RoboSim/Validate/Validate Physical Scoring", false, 70)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        int checks = 0;
        var report = new StringBuilder();
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        SimulationMode previous = Physics.simulationMode;
        try
        {
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            World w = Setup(AsSaved);
            PullOff = true;   // 0-6: the colliders on their own
            GoalStack goal = w.goal;
            Vector3 up = w.up;
            Rigidbody p0 = w.pins[0], p1 = w.pins[1], p2 = w.pins[2], pd = w.pins[3];
            Rigidbody c0 = w.cups[0], c1 = w.cups[1], cd = w.cups[2];

            // 0. As saved, and as woken.
            Rigidbody[] all = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
                .Where(rb => GamePiece.IsPiece(rb.gameObject) && !rb.isKinematic).ToArray();
            Rigidbody wrongMode = all.FirstOrDefault(rb => rb.collisionDetectionMode != GamePiece.CollisionMode);
            ValidationUtil.Assert(wrongMode == null,
                $"0. {wrongMode?.name} is saved {wrongMode?.collisionDetectionMode}, not {GamePiece.CollisionMode}: at 0.01 thick the walls " +
                "let a fast piece through without continuous detection (TunePiecePhysics.RunBatch sets it).");
            Rigidbody unsolved = all.FirstOrDefault(rb => rb.solverIterations != GamePiece.SolverIterations ||
                                                          rb.solverVelocityIterations != GamePiece.SolverVelocityIterations);
            ValidationUtil.Assert(unsolved == null,
                $"0. Woken as Play wakes it, {unsolved?.name} runs {unsolved?.solverIterations}/{unsolved?.solverVelocityIterations} solver " +
                $"iterations, not {GamePiece.SolverIterations}/{GamePiece.SolverVelocityIterations}: a pressed stack comes apart " +
                $"(MinHeightClamp.Awake sets them{(unsolved != null && unsolved.GetComponent<MinHeightClamp>() == null ? "; this piece has no MinHeightClamp" : "")}).");
            checks += 2;
            for (int i = 0; i < 150; i++) Step();   // let the freshly loaded field fall asleep
            report.AppendLine($"  0. {goal.name}; its pieces cleared, {w.pins.Length} pins and {w.cups.Length} cups from the field; all {all.Length} " +
                              $"pieces {GamePiece.CollisionMode}, {GamePiece.SolverIterations}/{GamePiece.SolverVelocityIterations} once awake");

            // Lowers `piece` into the next place up, onto whatever tops out at `onTop`, and checks it
            // is there: at rest on the axis, upright, inside nothing, where the goal said, and counted.
            Rest Seat(string what, Rigidbody piece, bool flipped, float onTop)
            {
                int before = goal.SeatedCount;
                ValidationUtil.Assert(goal.TryGetSeat(piece, out Vector3 seat), $"1. {what}: the goal offers it no place ({goal.DescribeStack()}).");
                float said = Vector3.Dot(seat - w.anchor.position, up);
                Rest r = Lower(w, piece, flipped, 0f, onTop);
                ValidationUtil.Assert(r.still && r.depth <= ClipDepth && r.axisDist <= 0.1f && r.tilt <= 5f,
                    $"1. {what}: lowered gently, it did not come to rest in place: {r}.");
                ValidationUtil.Assert(Mathf.Abs(r.height - said) <= GoalStack.HeightWithin / 2f,
                    $"1. {what}: it rests {r.height:0.000} above the pocket floor and the goal said {said:0.000} " +
                    $"(GoalStack.PinInPocket {GoalStack.PinInPocket} / Nested {GoalStack.Nested}, re-measure with PhysicalScoringProbe).");
                ValidationUtil.Assert(goal.IsSeated(piece) && goal.SeatedCount == before + 1,
                    $"1. {what}: at rest in its place, but the goal does not count it ({goal.DescribeStack()}).");
                checks += 4;
                return r;
            }

            // --- 1 and 2. Lowered gently -------------------------------------------------------------
            float pocketTop = MaxUp(w.pocket, up);
            Rest pinA = Seat("a pin in the empty pocket", pd, false, pocketTop); Park(w, pd);
            Rest pinB = Seat("a pin in the empty pocket, turned over", pd, true, pocketTop); Park(w, pd);

            ValidationUtil.Assert(!goal.TryGetSeat(cd, out _), "2. The goal offers a cup a place on its empty pocket.");
            Rest cupEmpty = Lower(w, cd, false, 0f, pocketTop);
            ValidationUtil.Assert(goal.SeatedCount == 0 && Mathf.Abs(cupEmpty.height - GoalStack.PinInPocket) > 2f * GoalStack.HeightWithin,
                $"2. A cup lowered on the empty pocket: the goal counts {goal.SeatedCount}, and the cup rests {cupEmpty.height:0.000} up. " +
                $"A cup cannot get into the pocket, so it should sit on the rim, well away from the {GoalStack.PinInPocket} a pin sits at.");
            Park(w, cd);
            checks += 2;

            Rest base1 = Seat("a pin in the empty pocket, to stack on", p0, false, pocketTop);
            Snap[] t2 = Take(p0);
            float pinTop = MaxUp(Solid(p0), up);
            Rest cupA = Seat("a cup on the pin", cd, false, pinTop); Park(w, cd); Restore(w, t2);
            Rest cupB = Seat("a cup on the pin, turned over", cd, true, pinTop); Park(w, cd); Restore(w, t2);

            ValidationUtil.Assert(!goal.TryGetSeat(pd, out _), "2. The goal offers a pin a place on a pin.");
            Rest pinOnPin = Lower(w, pd, false, 0f, pinTop);
            ValidationUtil.Assert(goal.SeatedCount == 1 && !goal.IsSeated(pd) &&
                                  Mathf.Abs(pinOnPin.height - base1.height - GoalStack.Nested) > 2f * GoalStack.HeightWithin,
                $"2. A pin lowered on a pin: the goal counts {goal.SeatedCount} ({goal.DescribeStack()}), and it rests " +
                $"{pinOnPin.height - base1.height:0.000} above the pin, which should be well away from the {GoalStack.Nested} a nested piece sits at.");
            Park(w, pd); Restore(w, t2);
            checks += 2;

            Rest base2 = Seat("a cup on the pin, to stack on", c0, false, pinTop);
            Snap[] t3 = Take(p0, c0);
            float cupTop = MaxUp(Solid(c0), up);
            Rest pinInCupB = Seat("a pin in the cup, turned over", pd, true, cupTop); Park(w, pd); Restore(w, t3);
            Rest pinInCupA = Seat("a pin in the cup", pd, false, cupTop);   // left there for 3

            ValidationUtil.Assert(Mathf.Abs(pinB.height - pinA.height) <= SameHeight && Mathf.Abs(cupB.height - cupA.height) <= SameHeight &&
                                  Mathf.Abs(pinInCupB.height - pinInCupA.height) <= SameHeight,
                $"1. Turned over, a piece should rest where it does the right way up (within {SameHeight}): pin in the pocket " +
                $"{pinA.height:0.000} / {pinB.height:0.000}, cup on it {cupA.height:0.000} / {cupB.height:0.000}, pin in that cup " +
                $"{pinInCupA.height:0.000} / {pinInCupB.height:0.000}.");
            checks++;
            report.AppendLine($"  1. lowered gently, above the pocket floor (right way up / turned over): pin {pinA.height:0.000} / {pinB.height:0.000}, " +
                              $"cup on it +{cupA.height - base1.height:0.000} / +{cupB.height - base1.height:0.000}, pin in that cup " +
                              $"+{pinInCupA.height - base2.height:0.000} / +{pinInCupB.height - base2.height:0.000}; each where the goal said, counted at rest");
            report.AppendLine($"  2. not offered and not counted: a cup on the empty pocket rests {cupEmpty.height:0.000} up, a pin on a pin " +
                              $"+{pinOnPin.height - base1.height:0.000} above it");

            // --- 3. Only a piece in its place counts ----------------------------------------------------
            ValidationUtil.Assert(goal.SeatedCount == 3, $"3. Fixture: the goal should count pin, cup, pin ({goal.DescribeStack()}).");
            Snap[] t4 = Take(p0, c0, pd);
            // Each change is read straight away and undone: the goal reads where things are, so
            // nothing needs simulating.
            void NotCounted(string what, Rigidbody changed, int stillCounted, Action change)
            {
                change();
                Physics.SyncTransforms();
                bool seated = goal.IsSeated(changed);
                int counted = goal.SeatedCount;
                string stack = goal.DescribeStack();
                changed.isKinematic = false;
                Restore(w, t4);
                ValidationUtil.Assert(!seated && counted == stillCounted, $"3. {what}: the goal still counts it ({stack}).");
                ValidationUtil.Assert(goal.SeatedCount == 3, $"3. Fixture: put back after '{what}', the goal counts {goal.DescribeStack()}.");
                checks += 2;
            }
            float lean = GoalStack.TiltWithin + 3f, off = GoalStack.NestedOffWithin + 0.05f, hover = GoalStack.HeightWithin + 0.1f;
            NotCounted($"the top pin leaning {lean:0} deg", pd, 2, () => pd.transform.RotateAround(pd.worldCenterOfMass, w.lean, lean));
            NotCounted($"the top pin {off:0.00} off the axis", pd, 2, () => pd.transform.position += w.side * off);
            NotCounted($"the top pin {hover:0.00} above its place", pd, 2, () => pd.transform.position += up * hover);
            NotCounted($"the top pin falling at {2f * GoalStack.MaxSpeed} u/s", pd, 2, () => pd.linearVelocity = -up * (2f * GoalStack.MaxSpeed));
            NotCounted($"the top pin spinning at {2f * GoalStack.MaxSpin} rad/s", pd, 2, () => pd.angularVelocity = up * (2f * GoalStack.MaxSpin));
            NotCounted("the top pin held (kinematic, as an intake carries it)", pd, 2, () => pd.isKinematic = true);
            NotCounted($"the cup {off:0.00} off the axis, with the pin still standing on the axis above it", c0, 1, () => c0.transform.position += w.side * off);
            report.AppendLine($"  3. not counted: leaning {lean:0} deg, {off:0.00} off the axis, {hover:0.00} above its place, falling, spinning, held; " +
                              "nor a pin standing over a cup that is out of place");

            // --- 4. Lowered, then let go ----------------------------------------------------------------
            var holder = new GameObject("AiScore defaults");
            float within = holder.AddComponent<AiScore>().lineUpWithin;
            Object.DestroyImmediate(holder);
            // A piece perched on a rim is a coin toss that tiny differences decide (GoalPullProbe sweep, 12-13): the
            // same lowering, turned 7.5 deg about its axis, seats or ends stuck in a 0.01 wall, pull or no pull. So 4
            // is a spread, not a few lowerings: four steps out to lineUpWithin, four turns, both ways up, three cases.
            var lowered = new (string what, Rigidbody piece, Snap[] under, float seatA, float seatB, float onTop)[]
            {
                ("a pin into the empty pocket", pd, new Snap[0], pinA.height, pinB.height, pocketTop),
                ("a cup onto a pin", cd, t2, cupA.height, cupB.height, pinTop),
                ("a pin into a cup on a pin", pd, t3, pinInCupA.height, pinInCupB.height, cupTop),
            };
            int rimN = 0, rimOk = 0, rimClipped = 0;
            var nearMissed = new System.Collections.Generic.List<string>();
            foreach (var t in lowered)
                for (int step = 1; step <= 4; step++)
                    foreach (bool flipped in new[] { false, true })
                        foreach (float roll in new[] { 3.75f, 11.25f, 18.75f, 26.25f })
                        {
                            float aside = within * step / 4f;
                            Drop d = LowerThenRelease(w, t.piece, t.under, flipped ? t.seatB : t.seatA, t.onTop, aside, false, out float stoppedAt, flipped, roll);
                            bool good = goal.IsSeated(t.piece) && d.depth <= ClipDepth;
                            rimN++;
                            if (good) rimOk++;
                            if (d.depth > ClipDepth) rimClipped++;
                            if (!good && step == 1)
                                nearMissed.Add($"{t.what}, turned {roll} deg, {(flipped ? "turned over" : "right way up")}: stopped " +
                                               $"{stoppedAt:+0.000;-0.000} from its place, ended {d.err:+0.000;-0.000}, {d.ax:0.000} off the axis, " +
                                               $"leaning {d.tilt:0.0}, inside something by {d.depth:0.000}");
                        }
            ValidationUtil.Assert(nearMissed.Count == 0,
                $"4. Lowered {within / 4f:0.00} off the axis and let go, not counted: {string.Join("; ", nearMissed)}.");
            checks++;
            ValidationUtil.Assert(rimOk >= RimFloor,
                $"4. Lowered out to {within} off the axis (AiScore.lineUpWithin) and let go: {rimOk} of {rimN} counted, fewer than {RimFloor} " +
                "(12-13: 79 with the pull, 80 without; a pull that shoves a landed piece got about 66).");
            checks++;
            report.AppendLine($"  4. lowered then let go, held rigid: all {3 * 8} at {within / 4f:0.00} off counted; out to {within} (AiScore.lineUpWithin), " +
                              $"{rimOk} of {rimN} counted (floor {RimFloor}), {rimClipped} ended stuck in a wall");

            // --- 5. Dropped -----------------------------------------------------------------------------
            var dropped = new (string what, Rigidbody piece, Snap[] under, float seatA, float seatB)[]
            {
                ("a pin into the empty pocket", pd, new Snap[0], pinA.height, pinB.height),
                ("a cup onto a pin", cd, t2, cupA.height, cupB.height),
                ("a pin into a cup on a pin", pd, t3, pinInCupA.height, pinInCupB.height),
            };
            int drops = 0, dropsCounted = 0;
            var grazed = new System.Collections.Generic.List<string>();
            foreach (var t in dropped)
                foreach (float height in new[] { 1.0f, 3.2f })
                    foreach (float aside in new[] { 0f, 0.1f, 0.2f })
                        foreach (float tilt in new[] { 0f, 10f })
                            foreach (bool flipped in new[] { false, true })
                            {
                                Drop d = DropOne(w, t.piece, t.under, flipped ? t.seatB : t.seatA, flipped, height, aside, tilt);
                                bool seated = goal.IsSeated(t.piece);
                                string how = $"5. {t.what}, dropped {height:0.0} above its place, {aside:0.0} off the axis, leaning {tilt:0} deg, " +
                                             $"{(flipped ? "turned over" : "right way up")}";
                                if (d.code == "X")
                                {
                                    ValidationUtil.Assert(d.depth <= DropGrazeDepth && d.err >= -0.1f,
                                        $"{how}: it ended inside something by {d.depth:0.000} (more than {DropGrazeDepth}) or sank below its place " +
                                        $"({d.err:+0.000;-0.000} from it), {d.ax:0.000} off the axis.");
                                    grazed.Add($"{how.Substring(3)}: {d.depth:0.000} in, {d.err:+0.000;-0.000}");
                                }
                                if (aside == 0f && tilt == 0f)
                                {
                                    ValidationUtil.Assert(seated,
                                        $"{how}: the goal does not count it ({goal.DescribeStack()}; it ended {d.err:+0.000;-0.000} from its place, " +
                                        $"{d.ax:0.000} off the axis, leaning {d.tilt:0.0} deg).");
                                    checks++;
                                }
                                drops++;
                                if (seated) dropsCounted++;
                                checks++;
                            }
            ValidationUtil.Assert(grazed.Count <= DropGrazeMost,
                $"5. {grazed.Count} of {drops} drops ended inside something (at most {DropGrazeMost}): {string.Join("; ", grazed)}.");
            checks++;
            report.AppendLine($"  5. {drops} drops from 1.0 and 3.2 up: {grazed.Count} ended a little inside a wall (at most {DropGrazeMost}, none past " +
                              $"{DropGrazeDepth}{(grazed.Count > 0 ? ": " + string.Join("; ", grazed) : "")}); {dropsCounted} counted, every centred upright one among them");

            // --- 6. A five-piece stack, left alone ---------------------------------------------------------
            ParkAll(w);
            Restore(w, t3);
            Seat("a pin in the cup, to stack on", p1, false, MaxUp(Solid(c0), up));
            Seat("a cup on that pin", c1, false, MaxUp(Solid(p1), up));
            // The fifth is pressed in at 1 u/s until it stops, and that presses the whole tower: each
            // piece sinks about 0.04, the tower leans (0.15 at the top) and the top pin wedges about
            // 0.03 into the cup's wall (12-06). Reported, and the claim is the one that matters: the
            // goal counts all five, and they stay where they are.
            Rest fifth = Lower(w, p2, false, 0f, MaxUp(Solid(c1), up));
            Rigidbody[] stack = { p0, c0, p1, c1, p2 };
            var path = new float[stack.Length];
            for (int i = 0; i < 1000; i++)
            {
                Vector3[] was = stack.Select(rb => rb.worldCenterOfMass).ToArray();
                Step();
                for (int k = 0; k < stack.Length; k++) path[k] += (stack[k].worldCenterOfMass - was[k]).magnitude;
            }
            ValidationUtil.Assert(path.Max() < Settled && goal.SeatedCount == 5,
                $"6. Five pieces stacked and left 10 s: they moved {string.Join(" / ", path.Select(p => p.ToString("0.000")))} (allowed {Settled}), " +
                $"and the goal counts {goal.DescribeStack()} (the fifth, pressed in: {fifth}).");
            checks++;
            report.AppendLine($"  6. five stacked ({goal.DescribeStack()}), left 10 s: moved at most {path.Max():0.000}, all five counted; " +
                              $"the fifth, pressed in, {fifth.axisDist:0.000} off the goal's axis and {fifth.depth:0.000} into the cup under it");

            // --- 3, the rest: still in the piece under it, so counted ------------------------------------
            Snap[] five = Take(stack);
            void Counted(string what, Action change)
            {
                change();
                Physics.SyncTransforms();
                int counted = goal.SeatedCount;
                string read = goal.DescribeStack();
                Restore(w, five);
                Physics.SyncTransforms();
                ValidationUtil.Assert(counted == 5, $"3. {what}: every piece is still in the one under it, but the goal counts {read}.");
                ValidationUtil.Assert(goal.SeatedCount == 5, $"3. Fixture: put back after '{what}', the goal counts {goal.DescribeStack()}.");
                checks += 2;
            }
            // Put `piece` where it is in `under`, along under's own axis and across it, as asked.
            void SetIn(Rigidbody piece, Rigidbody under, float along, float across)
            {
                Vector3 axis = GoalStack.StandingAxis(under, up);
                Vector3 aside = Vector3.ProjectOnPlane(w.side, axis).normalized;
                Vector3 to = under.worldCenterOfMass + axis * along + aside * across;
                piece.transform.position += to - piece.worldCenterOfMass;
            }
            Counted("the tower bent 8 deg at each of its two lowest joints (16 deg from the goal's axis at the top)", () =>
            {
                Vector3 pivot = p0.worldCenterOfMass;
                foreach (Rigidbody rb in new[] { c0, p1, c1, p2 }) rb.transform.RotateAround(pivot, w.lean, 8f);
                pivot = c0.worldCenterOfMass;
                foreach (Rigidbody rb in new[] { p1, c1, p2 }) rb.transform.RotateAround(pivot, w.lean, 8f);
            });
            Counted("the top pin pushed 0.3 further into its cup", () => SetIn(p2, c1, GoalStack.Nested - 0.3f, 0f));
            Counted("the top pin 0.2 across its cup", () => SetIn(p2, c1, GoalStack.Nested, 0.2f));
            report.AppendLine("  3. (on the five) counted: the tower bent 8 deg at each of its two lowest joints (16 at the top), the top pin " +
                              "0.3 into its cup, or 0.2 across it");

            // --- 7. The magnet, as Play runs it ------------------------------------------------------------
            PullOff = false;
            var magnetDrops = new (string what, Rigidbody piece, Snap[] under, float seatA, float seatB)[]
            {
                ("a pin into the empty pocket", pd, new Snap[0], pinA.height, pinB.height),
                ("a cup onto a pin", cd, t2, cupA.height, cupB.height),
                ("a pin into a cup on a pin", pd, t3, pinInCupA.height, pinInCupB.height),
            };
            int caughtN = 0, slowest = 0;
            float worstAx = 0f, worstTilt = 0f, worstErr = 0f, worstDepth = 0f;
            var notIn = new System.Collections.Generic.List<string>();
            foreach (var t in magnetDrops)
                foreach (float height in new[] { 1.5f, 3.2f })
                    foreach (float aside in new[] { 0f, 0.2f, 0.35f })
                        foreach (float tilt in new[] { 0f, 20f })
                            foreach (bool flipped in new[] { false, true })
                            {
                                int stepsTaken = 0, countedAt = -1;
                                float seat = flipped ? t.seatB : t.seatA;
                                Drop d = DropOne(w, t.piece, t.under, seat, flipped, height, aside, tilt, () =>
                                {
                                    stepsTaken++;
                                    if (countedAt < 0 && goal.IsSeated(t.piece)) countedAt = stepsTaken;
                                });
                                caughtN++;
                                bool good = countedAt > 0 && countedAt * Dt <= CountWithin && goal.IsSeated(t.piece) && goal.Holds(t.piece) &&
                                            d.ax <= MagnetOnAxis && d.tilt <= MagnetTilt && Mathf.Abs(d.err) <= MagnetHeight && d.depth <= MagnetClip;
                                if (countedAt > 0) slowest = Mathf.Max(slowest, countedAt);
                                worstAx = Mathf.Max(worstAx, d.ax); worstTilt = Mathf.Max(worstTilt, d.tilt);
                                worstErr = Mathf.Max(worstErr, Mathf.Abs(d.err)); worstDepth = Mathf.Max(worstDepth, d.depth);
                                if (!good)
                                    notIn.Add($"{t.what}, {height:0.0} up, {aside:0.00} off, leaning {tilt:0}, {(flipped ? "over" : "upright")}: " +
                                              $"counted {(countedAt < 0 ? "never" : $"after {countedAt * Dt:0.00} s")}, held {goal.Holds(t.piece)}, " +
                                              $"ended {d.err:+0.000;-0.000} from where the colliders rest it, {d.ax:0.000} off the axis, " +
                                              $"leaning {d.tilt:0.0}, {d.depth:0.000} inside something");
                            }
            ValidationUtil.Assert(notIn.Count == 0,
                $"7. Dropped near its place, {notIn.Count} of {caughtN} not floated in and counted within {CountWithin} s, on the axis " +
                $"(within {MagnetOnAxis}), upright (within {MagnetTilt} deg), within {MagnetHeight} of where the colliders rest it and no " +
                $"more than {MagnetClip} inside something: {string.Join("; ", notIn)}.");
            checks++;
            report.AppendLine($"  7. magnet: {caughtN} drops from 1.5 and 3.2 up, 0-0.35 off, upright or leaning 20, both ways up: all counted, the " +
                              $"slowest after {slowest * Dt:0.00} s; at worst {worstAx:0.000} off the axis, leaning {worstTilt:0.0}, " +
                              $"{worstErr:0.000} from where the colliders rest it, {worstDepth:0.000} inside something");

            // Lowered into its place and let go, as AiScore and a real v3 do it: 4's spread, with the magnet.
            int lowN = 0, lowOk = 0;
            float lowDepth = 0f;
            var lowMissed = new System.Collections.Generic.List<string>();
            foreach (var t in lowered)
                for (int step = 1; step <= 4; step++)
                    foreach (bool flipped in new[] { false, true })
                        foreach (float roll in new[] { 3.75f, 11.25f, 18.75f, 26.25f })
                        {
                            float aside = within * step / 4f;
                            Drop d = LowerThenRelease(w, t.piece, t.under, flipped ? t.seatB : t.seatA, t.onTop, aside, false, out _, flipped, roll);
                            lowN++;
                            lowDepth = Mathf.Max(lowDepth, d.depth);
                            if (goal.IsSeated(t.piece) && d.depth <= MagnetClip) lowOk++;
                            else lowMissed.Add($"{t.what}, {aside:0.00} off, turned {roll}, {(flipped ? "over" : "upright")}: counted " +
                                               $"{goal.IsSeated(t.piece)}, held {goal.Holds(t.piece)}, ended {d.err:+0.000;-0.000} from its place, " +
                                               $"{d.ax:0.000} off the axis, leaning {d.tilt:0.0}, {d.depth:0.000} inside something, " +
                                               $"{(d.still ? "still" : "NOT still")} at {t.piece.linearVelocity.magnitude:0.00} u/s, " +
                                               $"{t.piece.angularVelocity.magnitude:0.00} rad/s");
                        }
            ValidationUtil.Assert(lowOk >= MagnetRimFloor,
                $"7. Lowered out to {within} off the axis and let go, with the magnet: {lowOk} of {lowN} counted with no more than {MagnetClip} " +
                $"inside something, fewer than {MagnetRimFloor} (without it, 4 counts {rimOk}). Not: {string.Join("; ", lowMissed)}.");
            checks++;
            report.AppendLine($"  7. magnet, lowered then let go out to {within} off: {lowOk} of {lowN} counted (floor {MagnetRimFloor}; {rimOk} without it), " +
                              $"at worst {lowDepth:0.000} inside something{(lowMissed.Count > 0 ? "; not: " + string.Join("; ", lowMissed) : "")}");

            // Who it catches (GoalStack.InCatchZone), posed and read without simulating: a cup over the pin p0.
            ParkAll(w);
            Restore(w, t2);
            Vector3 cupPlace = w.anchor.position + up * (Vector3.Dot(p0.worldCenterOfMass - w.anchor.position, up) + GoalStack.Nested);
            float Funnel(float over) => Mathf.Lerp(GoalStack.CatchAtPlace, GoalStack.CatchAcross, over / GoalStack.CatchAbove);
            void CatchesIf(bool expected, string what, Rigidbody piece, GoalStack.Kind belowKind, Vector3 place, float over, float across,
                           float tilt, Vector3 velocity, Vector3 spin = default)
            {
                Unpark(w, piece);
                Pose(w, piece, false, 0f, tilt, place + up * over + w.side * across);
                piece.linearVelocity = velocity;
                piece.angularVelocity = spin;
                bool caught = GoalStack.InCatchZone(piece, belowKind, place, up, out _);
                ValidationUtil.Assert(caught == expected, $"7. {what}: {(caught ? "caught" : "not caught")}, but it should {(expected ? "" : "not ")}be.");
                checks++;
            }
            const GoalStack.Kind Pin = GoalStack.Kind.Pin, Pocket = GoalStack.Kind.None;
            Vector3 pinPlace = w.anchor.position + up * GoalStack.PinInPocket;
            CatchesIf(true, "a cup 1.5 over its place on a pin, 0.3 off, leaning 20", cd, Pin, cupPlace, 1.5f, 0.3f, 20f, Vector3.zero);
            CatchesIf(true, "...falling at 15 u/s, as a cup let go 1.5 up does", cd, Pin, cupPlace, 1.5f, 0.3f, 20f, -up * 15f);
            CatchesIf(true, "a cup on the pin's rim, 0.6 over its place and 0.28 off", cd, Pin, cupPlace, 0.6f, 0.28f, 0f, Vector3.zero);
            CatchesIf(true, "a pin 1.0 over the empty pocket", pd, Pocket, pinPlace, 1f, 0.2f, 0f, Vector3.zero);
            CatchesIf(false, $"a cup 1.5 over its place, {Funnel(1.5f) + 0.05f:0.00} off (outside the funnel)", cd, Pin, cupPlace, 1.5f,
                      Funnel(1.5f) + 0.05f, 0f, Vector3.zero);
            CatchesIf(false, $"a cup {GoalStack.CatchAbove + 0.3f:0.0} over its place", cd, Pin, cupPlace, GoalStack.CatchAbove + 0.3f, 0f, 0f, Vector3.zero);
            CatchesIf(false, $"a cup knocked sideways at {GoalStack.CatchMaxDrift + 1f} u/s", cd, Pin, cupPlace, 1f, 0.1f, 0f,
                      w.side * (GoalStack.CatchMaxDrift + 1f));
            CatchesIf(false, $"a cup rising at {GoalStack.CatchMaxDrift + 1f} u/s", cd, Pin, cupPlace, 1f, 0.1f, 0f, up * (GoalStack.CatchMaxDrift + 1f));
            CatchesIf(false, $"a cup falling at {GoalStack.CatchMaxFall + 5f} u/s", cd, Pin, cupPlace, 1f, 0.1f, 0f, -up * (GoalStack.CatchMaxFall + 5f));
            CatchesIf(false, $"a cup tumbling at {GoalStack.CatchMaxSpin + 1f} rad/s", cd, Pin, cupPlace, 1f, 0.1f, 0f, Vector3.zero,
                      w.lean * (GoalStack.CatchMaxSpin + 1f));
            CatchesIf(false, $"a cup lying at {GoalStack.CatchTilt + 10f:0} deg", cd, Pin, cupPlace, 1f, 0.1f, GoalStack.CatchTilt + 10f, Vector3.zero);
            CatchesIf(false, "a pin over a pin (it does not nest)", pd, Pin, cupPlace, 1f, 0f, 0f, Vector3.zero);
            CatchesIf(false, "a cup over the empty pocket (it does not nest)", cd, Pocket, pinPlace, 1f, 0f, 0f, Vector3.zero);
            Pose(w, cd, false, 0f, 0f, cupPlace + up);
            cd.isKinematic = true;
            ValidationUtil.Assert(!GoalStack.InCatchZone(cd, Pin, cupPlace, up, out _), "7. A held cup (kinematic, as an intake carries it) is caught.");
            cd.isKinematic = false;
            checks++;
            report.AppendLine("  7. caught: in the funnel, still or falling as dropped; not: outside the funnel, too high, knocked sideways, rising, " +
                              "falling faster than a dropped piece, tumbling, lying down, a pin over a pin, a cup over the empty pocket, held");

            // Five held, left alone: caught and floated onto the axis first (they were left leaning), then 10 s.
            ParkAll(w);
            Restore(w, five);
            for (int i = 0; i < 200; i++) Step();
            ValidationUtil.Assert(goal.HeldCount == 5 && goal.SeatedCount == 5,
                $"7. Fixture: the magnet should hold and the goal count the five ({goal.HeldCount} held; {goal.DescribeStack()}).");
            var held5 = new float[stack.Length];
            for (int i = 0; i < 1000; i++)
            {
                Vector3[] was = stack.Select(rb => rb.worldCenterOfMass).ToArray();
                Step();
                for (int k = 0; k < stack.Length; k++) held5[k] += (stack[k].worldCenterOfMass - was[k]).magnitude;
            }
            string awake = string.Join(", ", stack.Where(rb => !rb.IsSleeping()).Select(rb => rb.name));
            ValidationUtil.Assert(held5.Max() < Settled && goal.SeatedCount == 5 && awake.Length == 0,
                $"7. Five held and left 10 s: they moved {string.Join(" / ", held5.Select(m => m.ToString("0.000")))} (allowed {Settled}), " +
                $"the goal counts {goal.DescribeStack()}, and still awake: {(awake.Length == 0 ? "none" : awake)} (a held piece must be left " +
                $"alone once still, or none of them ever sleeps; the pocket pin is {AxisDist(w, p0.worldCenterOfMass):0.0000} off the axis, " +
                $"leaning {Tilt(w, p0):0.000}, at {p0.linearVelocity.magnitude:0.0000} u/s and {p0.angularVelocity.magnitude:0.0000} rad/s, " +
                $"{Height(w, p0):0.0000} up).");
            bool Muted(Rigidbody a, Rigidbody b) => Solid(a).All(ca => Solid(b).All(cb => Physics.GetIgnoreCollision(ca, cb)));
            bool Solidly(Rigidbody a, Rigidbody b) => Solid(a).All(ca => Solid(b).All(cb => !Physics.GetIgnoreCollision(ca, cb)));
            ValidationUtil.Assert(Muted(p0, c0) && Muted(c0, p1) && Muted(p0, p2) && Muted(c1, p2),
                "7. Held on one goal, the pieces should not collide with each other (or a pulled piece hooks a rim and a held one is shoved through a wall).");
            ValidationUtil.Assert(p0.useGravity && !c0.useGravity && !p1.useGravity && !c1.useGravity && !p2.useGravity,
                $"7. Held, only the pocket pin should have gravity (nothing under the others holds them up): {string.Join(", ", stack.Select(rb => $"{rb.name} {rb.useGravity}"))}.");
            checks += 3;

            // Taken by an intake: it and everything above it are let go, collisions and gravity back; the pin under it stays.
            ValidationUtil.Assert(GoalStack.ReleaseIfHeld(c0), "7. ReleaseIfHeld says the magnet did not hold the cup on the pocket pin.");
            ValidationUtil.Assert(goal.Holds(p0) && goal.HeldCount == 1 && !GoalStack.IsHeld(c0) && !GoalStack.IsHeld(p2),
                $"7. The cup on the pocket pin taken by an intake: the magnet should hold only the pin under it, and holds {goal.HeldCount}.");
            ValidationUtil.Assert(Solidly(p0, c0) && Solidly(c0, p1) && Solidly(c1, p2) && Solidly(p0, p2),
                "7. Let go of, the pieces should collide with each other again.");
            ValidationUtil.Assert(c0.useGravity && p1.useGravity && c1.useGravity && p2.useGravity, "7. Let go of, the pieces should have their gravity back.");
            checks += 4;

            // Turned kinematic without telling the magnet (a mechanism that does not call ReleaseIfHeld): let go of on the next step.
            ParkAll(w);
            Restore(w, five);
            for (int i = 0; i < 200; i++) Step();
            p1.isKinematic = true;
            Step();
            bool letGo = !goal.Holds(p1) && !goal.Holds(c1) && !goal.Holds(p2) && goal.Holds(c0) && Solidly(c0, p1) && Solidly(p1, p2) &&
                         p1.useGravity && p2.useGravity;
            p1.isKinematic = false;
            ValidationUtil.Assert(letGo, $"7. The middle pin turned kinematic: it and the two above it should be let go of, solid and with gravity, " +
                                         $"the two under it held ({goal.HeldCount} held).");
            checks++;
            report.AppendLine("  7. five held, left 10 s: moved at most " + held5.Max().ToString("0.000") + ", all counted, all asleep; they do not " +
                              "collide with each other and only the pocket pin has gravity; taken by an intake or turned kinematic, a piece " +
                              "and everything above it are let go, solid and with gravity again");

            // A held stack knocked by a robot-sized box at 9 u/s (last: it scatters the five).
            string knocked = Bump(w, stack, five, 9f, out _, out int stayed);
            ValidationUtil.Assert(stayed <= 2 && goal.HeldCount <= 2,
                $"7. The five, held, {knocked}: the magnet should let go of the hit piece and those above it ({goal.HeldCount} still held).");
            checks++;
            report.AppendLine($"  7. the five, held, {knocked}");
        }
        finally
        {
            Physics.simulationMode = previous;
            PullOff = false;
            if (!Application.isBatchMode && !string.IsNullOrEmpty(restoreTo))
                EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);   // discards every simulated pose
        }
        return $"{Title} PASSED ({checks} checks)\n{report}";
    }
}
