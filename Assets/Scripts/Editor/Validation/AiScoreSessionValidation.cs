using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// A REAL Play session, headless: the test AI robot picks cups up on the lite field and is told to
// score them, and slice 1d of Docs/Autonomous-Opponents.md is checked on whether the GOAL ends up
// with them.
//
// AiNavigationValidation checks the arithmetic of backing up and what AiScore refuses, in edit
// mode. This is the half that cannot be argued: a real v3 with a cup hanging off its tail, backing
// up to a goal it must not hit, lowering the cup INTO it, and the goal's and the pieces' own
// colliders deciding whether it went in.
//
// A cup goes over a pin, never on a cup or an empty goal, so the test stands a pin on a goal
// between two of the AI's cups, and takes pieces back off: that is the test arranging the field.
// It also takes the pin out of a cup that has one (Cup1): a cup with a pin in it comes in with it.
//
//   - a cup onto the central goal's pin, from close by: handed to the scoring intake, the robot
//     drives OUT to where it stands back, lines up, raises, backs in, lowers the cup into the goal,
//     lets go as the lift goes back up, pulls clear and stows — in that order, each thing where it
//     should happen — and the goal has the cup;
//   - a pin stood on that cup, then a second cup onto the same goal, from across the field: it
//     turns round with its lift down, and lowers it two places higher;
//   - a cup onto another goal, at another height, CALLED OFF as it backs in with its lift up — it
//     keeps the cup, pulls clear and stows — and then sent again, and scored;
//   - a cup fetched and scored through the test fixture, which then sends the robot on;
//   - all the while the player's robot, which nobody is driving, does not move.
//
// "Scored" is never taken from AiScore's own word. Every claim that a cup is on a goal is the
// goal's own count and its own IsSeated, and where the cup is, read here.
//
// And then THE CONTROLS, which are what the claims above rest on:
//
//   - a cup put in the place it is going for after its lift has gone up: the robot does everything
//     it does when it works, lowers onto that cup, lets go, and reports a MISS (a cup does not go on
//     a cup). If it ever reported Scored there, Scored above would be something it says whenever its
//     intake is empty;
//   - a lift that will not rise: it gives up as Stuck without ever backing in, stows, keeps the cup;
//   - a tolerance nobody could meet for how near the goal's middle the cup must hang: it backs in,
//     does NOT let go, and says OffTarget;
//   - the piece gone from its intake part-way: it stops, and says Lost.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit — see HeadlessPlaySession, which is the harness under it:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiScoreSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, plus anything logged along the way
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never
// saved. It MOVES CUPS between runs (stands them on open floor, takes one back off a goal): that is
// the test arranging the field, and nothing the AI does.
[InitializeOnLoad]
public static class AiScoreSessionValidation
{
    private const string Name = "AiScoreSessionValidation";
    private const string Prefix = Name + ".";

    private const float FetchSeconds = 20f; // game time a pickup is given
    private const float ScoreSeconds = 40f; // ...and a score, all of it
    private const float TripSeconds = 20f;  // ...and a drive
    private const float Near = 0.8f;        // units from the point it was sent to that count as having got there
    private const float OnAxis = GoalStack.OffAxisWithin;  // units across from its place a scored piece may rest: a stack leans, so not from the axis
    private const float SpunAt = 1.5f;      // rad/s about the goal's axis: within what the goal counts (GoalStack.MaxSpin), not still
    private const float InPlace = GoalStack.HeightWithin;  // units from its place a scored piece may rest: the goal's own allowance
    private const float Undisturbed = 0.1f; // units a piece already on the goal may have moved: pressed on, a pin wedges up to 0.08 deeper
    private const float Clear = 0.01f;      // units the robot's body has to stay from the goal's side: its tail meets it 0.05 short of the middle
    private const float Raised = 0.05f;     // lift progress that counts as off the bottom
    private const float Turned = 5f;        // degrees of wrist that count as off its rest

    static AiScoreSessionValidation() => Register(Name, Session, Restore, 520);

    public static void RunBatch()
    {
        StartAiSession(Name);

        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    // --- The robot, measured here ---------------------------------------------------------------

    private static GameObject robot;
    private static RobotMotorController ai;
    private static ArticulationBody root;
    private static AiDriver driver;
    private static AiPickup picker;
    private static AiScore scorer;
    private static IntakePull ground, scoring;  // the intakes on the motors this robot calls GroundIntake and ScoringIntake
    private static CascadeLift lift;
    private static MotorActuator liftMotor, wristMotor;
    private static Collider[] body;             // everything solid on the robot as it spawned
    private static float floor;

    // Where the AI robot is and which way it points, worked out HERE and not asked of the driver.
    private static Vector3 Middle() => WheelMiddle(ai);
    private static Vector2 Where() => Flat(Middle());
    private static Vector2 Facing() => FacingOf(ai);
    private static float Speed() => Flat(root.GetPointVelocity(Middle())).magnitude;
    private static float WristDegrees() => wristMotor.body.jointPosition[0] * Mathf.Rad2Deg;
    private static bool Stowed() => lift.Progress < 0.03f && WristDegrees() < 2f;

    private static string Carrier(Rigidbody piece)
    {
        IntakePull c = IntakePull.CarrierOf(piece);
        return c == null ? "nothing" : c == ground ? "its floor intake" : c == scoring ? "its scoring intake" : "'" + c.name + "'";
    }

    // How near the robot's body is to the goal's stack axis, on the floor, over the height of the
    // goal: the nearest point of every solid collider it spawned with, asked of PhysX. A goal's side
    // is half its width from that axis, so nearer than that is touching it.
    private static float BodyFromAxis(GoalStack goal, float top)
    {
        Vector3 axis = goal.stackAnchor.position;
        float nearest = float.PositiveInfinity;
        foreach (Collider k in body)
        {
            if (k == null || !k.enabled || (k is MeshCollider mesh && !mesh.convex)) continue;
            Bounds b = k.bounds;
            if (b.min.y > top || b.SqrDistance(new Vector3(axis.x, Mathf.Clamp(axis.y, b.min.y, b.max.y), axis.z)) > 2.25f) continue;
            for (float h = floor + 0.1f; h <= top; h += 0.25f)
            {
                var p = new Vector3(axis.x, h, axis.z);
                Vector3 q = k.ClosestPoint(p);
                if (q.y > top) continue;
                nearest = Mathf.Min(nearest, Flat(q - p).magnitude);
            }
        }
        return nearest;
    }

    // How far two pieces' solid colliders are inside each other, in units: the deepest pair.
    private static float Depth(Rigidbody a, Rigidbody b)
    {
        float deepest = 0f;
        foreach (Collider x in a.GetComponentsInChildren<Collider>())
        {
            if (x.isTrigger || !x.enabled) continue;
            foreach (Collider y in b.GetComponentsInChildren<Collider>())
            {
                if (y.isTrigger || !y.enabled || !x.bounds.Intersects(y.bounds)) continue;
                if (Physics.ComputePenetration(x, x.transform.position, x.transform.rotation, y, y.transform.position, y.transform.rotation, out _, out float d))
                    deepest = Mathf.Max(deepest, d);
            }
        }
        return deepest;
    }

    // The gap between the robot's solid colliders and the goal's, in units: the nearest any two come,
    // found by walking closest points back and forth (exact enough for convex shapes). Non-convex
    // mesh colliders are skipped, on either side.
    private static float GapToGoal(GoalStack goal)
    {
        float gap = float.PositiveInfinity;
        Collider[] shell = goal.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger && !(c is MeshCollider m && !m.convex)).ToArray();
        foreach (Collider k in body)
        {
            if (k == null || !k.enabled || (k is MeshCollider mesh && !mesh.convex)) continue;
            foreach (Collider c in shell)
            {
                if (k.bounds.SqrDistance(c.bounds.center) > 4f) continue;
                Vector3 q = k.ClosestPoint(c.bounds.center), p = c.ClosestPoint(q);
                for (int i = 0; i < 6; i++) { q = k.ClosestPoint(p); p = c.ClosestPoint(q); }
                gap = Mathf.Min(gap, (p - q).magnitude);
            }
        }
        return gap;
    }

    // --- Arranging the field --------------------------------------------------------------------

    private sealed class Stood
    {
        public Rigidbody piece;
        public float height;        // of its centre of mass, standing on the floor
        public Quaternion standing;
    }

    // Stands a piece on the floor at `at`, at rest, as it stood at the start — taking it off whatever
    // goal has it.
    private static void Stand(Stood s, Vector2 at) => PutAtRest(s.piece, at, s.height, s.standing);

    // Stands `piece` in the next place up on `goal`, upright and at rest, a touch above it so it
    // settles in rather than starting inside what is below. False if it does not go there.
    private static bool PutOn(GoalStack goal, Rigidbody piece)
    {
        if (!goal.TryGetSeat(piece, out Vector3 seat)) return false;
        Vector3 local = PieceGeometry.MeasureUpAxis(piece);
        Quaternion upright = local == Vector3.zero ? piece.rotation
            : Quaternion.FromToRotation(piece.rotation * local, goal.stackAnchor.up) * piece.rotation;
        PutAtRest(piece, Flat(seat), seat.y + 0.03f, upright);
        return true;
    }

    // A cup goes on this goal: its top piece is a pin. Read here from the pieces the goal counts.
    private static readonly List<Rigidbody> Counted = new List<Rigidbody>();
    private static bool TopIsPin(GoalStack goal)
    {
        goal.SeatedPieces(Counted);
        return Counted.Count > 0 && Counted[Counted.Count - 1].name.StartsWith("Pin", StringComparison.Ordinal);
    }

    private static IEnumerable DriveTo(Vector2 to)
    {
        driver.DriveTo(new Vector3(to.x, 0f, to.y));
        float started = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - started < TripSeconds) yield return null;
        if (driver.State == AiDriver.DriveState.Driving) driver.Stop();
        foreach (object _ in Hold(1f)) yield return null;
    }

    // Has the robot fetch `piece` with its floor intake. `got` is whether that intake ends up with it.
    private static IEnumerable Fetch(Rigidbody piece, Action<bool> got)
    {
        Doing = "fetching " + piece.name;
        picker.PickUp(piece);
        float started = Time.time;
        while ((picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) && Time.time - started < FetchSeconds) yield return null;
        if (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) picker.Cancel();
        foreach (object _ in Hold(1f)) yield return null;
        got(IntakePull.CarrierOf(piece) == ground);
    }

    // --- One score ------------------------------------------------------------------------------

    // What one ScoreOn did, measured by this file and not by AiScore.
    private sealed class Run
    {
        public bool setOff;
        public AiScore.ScoreState ended;
        public AiScore.Failure why;
        public float seconds;
        public string steps = "";           // the steps it went through, in order
        public float startedFrom;           // how far its wheels were from the goal when it was asked
        public float furthest;              // ...and the furthest they got from it before the lift moved
        public float turnedDown;            // degrees it turned in all while its lift was down and its wrist straight
        public float yawUp, tiltUp, speedUp; // the most it yawed (degrees/s), tilted (degrees) and rolled (units/s) with the lift off the bottom
        public float liftPeak;              // the highest its lift got, as a share of its travel
        public float rollingAsLiftRose;     // the fastest the robot was rolling at any moment its lift was going UP
        public int risingSteps;             // ...and how many steps the lift was seen going up on
        public float raisedAt = float.NaN;  // how far its wheels were from the goal when the lift or wrist first moved
        public string heldByAtRaise = "";   // ...and what had the piece then
        public float loweredAt = float.NaN; // how far they were when the lift first started back down, or the wrist back, other than INTO the goal
        public float nearest = float.PositiveInfinity; // the nearest its wheels came to the goal
        public float bodyNearest = float.PositiveInfinity; // ...and the nearest its body came to the goal's stack axis
        public float floorMotor;            // the most the floor intake's motor was run
        public bool tookIn;                 // the scoring intake's motor was run forwards
        public string reversedIn = "";      // the steps in which the scoring intake's motor was run backwards
        public float overAbove = float.NaN; // how far above its place the piece hung as the robot finished backing in
        public float liftOver = float.NaN;  // ...and lift progress then
        // How far the piece's place on the goal is to the side of the robot's centre line (+ = its
        // right), as it starts to raise, as it starts to back in, and as it finishes; and how far the
        // piece hangs to the side of its place and short of it then. Where a miss comes from.
        public float sideAtRaise = float.NaN, sideBackingIn = float.NaN, sideBackedIn = float.NaN;
        public float hangSide = float.NaN, hangShort = float.NaN;
        public float placeBeyond = float.NaN;   // ...and how far its place is beyond the middle of the goal's pocket, seen from the robot
        public float cameRound = float.NaN;     // degrees round the goal between where it set off from and where it raised
        public float turnAsked, throttleAsked, yawMade; public int backingSteps;   // means over backing in: what the driver asked, what the robot did (degrees/s)
        public float goalGap = float.NaN;   // the gap between the robot's body and the goal's colliders as it starts lowering
        public float seatedAfter = float.NaN, confirmFrom = float.NaN;  // seconds after letting go: the goal first counted the piece; it began confirming
        public string lastSeen = "";        // the piece as the robot last asked the goal about it
        public string settling = "";        // every 0.25 s after letting go: the piece's speed/spin, and the piece under it's
        public float spinWhileConfirming;   // seconds to keep the piece spinning on its place (about the goal's axis) once the robot starts confirming
        public float confirmAt = float.NaN; // when it started confirming (Time.time)
        public bool countedSpinning;        // ...the goal counted the piece while it was being spun
        public float confirmedIn = float.NaN; // seconds from starting to confirm to the end
        public float hangSideLow = float.NaN, hangShortLow = float.NaN; // as hangSide/hangShort, the moment it let go
        public Rigidbody watched;           // another piece on the goal to follow while lowering (the controls' blocker)
        public bool watchedCounted;         // ...the goal counted it at some point
        public string watchedNote = "";     // ...what became of it
        public float deepest;               // ...and the deepest the two pieces' colliders went into each other
        public bool letGo;                  // the piece left the scoring intake
        public Vector3 hung;                // where it hung the last moment it was carried: lowered into the goal
        public float hungOff = float.NaN;   // ...how far that was from the goal's stack axis
        public float hungAbove = float.NaN; // ...how far above its place on the goal
        public float plumb = float.NaN;     // ...how many degrees off upright the scoring intake's stack was
        public float pieceSpeed = float.NaN; // ...and how fast the piece was moving ACROSS, over its last step (the lift moves it up and down)
        public Vector3 seat;                // where the goal said the piece would sit, when it was asked
        public int before, after;           // the goal's count
        public bool seated;                 // the goal's own word on the piece, after
        public float restsOff, restsAbove;  // where the piece is from that place, after
        public float towerMoved;            // the most anything already on the goal moved
        public string carriedBy = "";       // what has the piece, after
        public float endsFrom;              // how far the robot's wheels are from the goal, after
        public float liftAfter, wristAfter, speedAfter;
        public float motorsAfter;           // the most any of its mechanism motors is still being run
        public AiDriver.DriveState driverAfter;
    }

    // `send` is what asks for the score when it is not this file calling ScoreOn itself; the run is
    // then taken to begin when AiScore becomes busy. `midway` is done once, the first time `when`
    // is true.
    private static IEnumerable Score(string label, Rigidbody piece, GoalStack goal, Run r,
        Action send = null, Func<bool> when = null, Action midway = null)
    {
        Doing = label;
        Vector2 axis = Flat(goal.stackAnchor.position);
        float top = SolidBounds(goal.gameObject).max.y;
        goal.TryGetSeat(piece, out r.seat);
        r.before = goal.SeatedCount;
        Rigidbody[] tower = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).Where(p => p != piece && goal.IsSeated(p)).ToArray();
        Vector3[] towerWas = tower.Select(p => p.worldCenterOfMass).ToArray();

        float started = Time.time;
        if (send == null) r.setOff = scorer.ScoreOn(goal) && scorer.Busy;
        else
        {
            send();
            float until = Time.time + FetchSeconds;
            while (!scorer.Busy && Time.time < until) yield return null;
            r.setOff = scorer.Busy && scorer.Goal == goal;
            started = Time.time;
            goal.TryGetSeat(piece, out r.seat);
        }
        r.startedFrom = (Where() - axis).magnitude;
        Vector2 startedDir = Where() - axis;

        AiScore.ScoreState step = AiScore.ScoreState.Idle;
        Vector2 faced = Facing();
        Vector3 lastHung = Vector3.zero;
        float lastTime = float.NaN, peak = 0f, wristPeak = 0f, lastProgress = lift.Progress;
        bool moved = false;

        // Measured once a physics step, not once a frame (see HeadlessPlaySession.EachStep): the
        // scoring intake takes the piece in one step and is run backwards for only the one step it
        // lets go in, and a frame can hold a dozen steps. Missing that step failed this file on 12-02.
        float letGoAt = 0f, since0 = Time.time, nextSettle = 0f;
        AiScore.ScoreState lastStep0 = scorer.State;
        void Sample()
        {
            if (!scorer.Busy || Time.time - started >= ScoreSeconds) return;
            if (scorer.State != step) { step = scorer.State; r.steps += (r.steps.Length > 0 ? " > " : "") + step; }

            float away = (Where() - axis).magnitude, progress = lift.Progress, wrist = WristDegrees();
            Vector2 facing = Facing(), right = new Vector2(facing.y, -facing.x), place = Flat(r.seat);
            float side = Vector2.Dot(place - Where(), right);
            if (step == AiScore.ScoreState.Raising && float.IsNaN(r.sideAtRaise)) { r.sideAtRaise = side; r.cameRound = Vector2.Angle(startedDir, Where() - axis); }
            if (step == AiScore.ScoreState.Lowering && float.IsNaN(r.goalGap)) r.goalGap = GapToGoal(goal);
            if (r.watched != null && !r.watchedCounted) r.watchedCounted = goal.IsSeated(r.watched);
            if (r.watched != null && (step == AiScore.ScoreState.Lowering || step == AiScore.ScoreState.Dropping))
            {
                r.deepest = Mathf.Max(r.deepest, Depth(piece, r.watched));
                bool held = goal.IsSeated(r.watched);
                if (r.watchedNote.Length == 0 && !held)
                    r.watchedNote = $"left its place in {step} {Time.time - since0:F2} s in, {Flat(r.watched.worldCenterOfMass - goal.stackAnchor.position).magnitude:F3} off the axis, " +
                                    $"{Vector3.Angle(r.watched.rotation * PieceGeometry.MeasureUpAxis(r.watched), Vector3.up):F1} degrees off upright, at {r.watched.linearVelocity.magnitude:F2} units/s; " +
                                    $"the robot's piece then {At(piece).y - r.seat.y:F2} above its place and {Flat(At(piece) - goal.stackAnchor.position).magnitude:F3} off the axis";
            }
            if (scorer.State != lastStep0) { lastStep0 = scorer.State; since0 = Time.time; }
            if (r.letGo)
            {
                float since = Time.time - letGoAt;
                if (since >= nextSettle && r.settling.Length < 1600)
                {
                    nextSettle += 0.25f;
                    goal.SeatedPieces(Counted);
                    int at = Counted.IndexOf(piece);
                    Rigidbody under = at > 0 ? Counted[at - 1] : null;
                    r.settling += $" {since:F2}:{piece.linearVelocity.magnitude:F2}/{piece.angularVelocity.magnitude:F2}" +
                                  (under != null ? $"|{under.linearVelocity.magnitude:F2}/{under.angularVelocity.magnitude:F2}" : at < 0 ? "|out" : "");
                }
                if (float.IsNaN(r.seatedAfter) && goal.IsSeated(piece)) r.seatedAfter = since;
                if (step == AiScore.ScoreState.Confirming)
                {
                    if (float.IsNaN(r.confirmFrom)) { r.confirmFrom = since; r.confirmAt = Time.time; }
                    if (Time.time - r.confirmAt < r.spinWhileConfirming)
                    {
                        piece.angularVelocity = goal.stackAnchor.up * SpunAt;
                        r.countedSpinning |= goal.IsSeated(piece);
                    }
                    r.lastSeen = $"{Flat(piece.worldCenterOfMass - goal.stackAnchor.position).magnitude:F3} off the axis, " +
                                 $"{Vector3.Angle(piece.transform.up, Vector3.up):F1} degrees off upright (or flipped), " +
                                 $"{piece.linearVelocity.magnitude:F2} units/s, {piece.angularVelocity.magnitude:F2} rad/s, stack {goal.DescribeStack()}";
                }
            }
            if (step == AiScore.ScoreState.BackingIn)
            {
                if (float.IsNaN(r.sideBackingIn)) r.sideBackingIn = side;
                r.sideBackedIn = side;
                r.turnAsked += driver.LastCommand.turn;
                r.throttleAsked += driver.LastCommand.throttle;
                r.yawMade += root.angularVelocity.y * Mathf.Rad2Deg;
                r.backingSteps++;
                if (IntakePull.CarrierOf(piece) == scoring)
                {
                    Vector2 miss = Flat(At(piece)) - place;
                    r.hangSide = Vector2.Dot(miss, right);
                    r.hangShort = Vector2.Dot(miss, facing);
                    r.placeBeyond = Vector2.Dot(place - axis, -facing);
                }
            }
            bool up = progress > Raised || wrist > Turned;
            if (progress > lastProgress + 0.004f) { r.risingSteps++; r.rollingAsLiftRose = Mathf.Max(r.rollingAsLiftRose, Speed()); }
            lastProgress = progress;
            r.liftPeak = Mathf.Max(r.liftPeak, progress);
            r.nearest = Mathf.Min(r.nearest, away);
            if (away < 4.5f) r.bodyNearest = Mathf.Min(r.bodyNearest, BodyFromAxis(goal, top));
            if (!up)
            {
                r.turnedDown += Vector2.Angle(faced, Facing());
                if (!moved) r.furthest = Mathf.Max(r.furthest, away);
            }
            else
            {
                if (!moved) { moved = true; r.raisedAt = away; r.heldByAtRaise = Carrier(piece); }
                r.yawUp = Mathf.Max(r.yawUp, Mathf.Abs(root.angularVelocity.y) * Mathf.Rad2Deg);
                r.tiltUp = Mathf.Max(r.tiltUp, Vector3.Angle(root.transform.up, Vector3.up));
                r.speedUp = Mathf.Max(r.speedUp, Speed());
                peak = Mathf.Max(peak, progress);
                wristPeak = Mathf.Max(wristPeak, wrist);
                // Lowering the piece into the goal and lifting off it again is the lift going down on
                // purpose, at the goal; what is measured is the first time it comes down otherwise.
                bool inGoal = step == AiScore.ScoreState.Lowering || step == AiScore.ScoreState.Dropping;
                if (float.IsNaN(r.loweredAt) && !inGoal && (progress < peak - 0.05f || wrist < wristPeak - Turned)) r.loweredAt = away;
            }
            faced = Facing();

            r.floorMotor = Mathf.Max(r.floorMotor, Mathf.Abs(ground.intakeMotor.CurrentInput));
            float taking = scoring.intakeMotor.CurrentInput * (scoring.reverseDirection ? -1f : 1f);
            r.tookIn |= taking > 0.5f;
            if (taking < -0.5f && !r.reversedIn.Contains(step.ToString())) r.reversedIn += (r.reversedIn.Length > 0 ? ", " : "") + step;

            if (!r.letGo)
            {
                if (IntakePull.CarrierOf(piece) == scoring)
                {
                    Vector3 hangs = At(piece);
                    if (Time.time > lastTime) r.pieceSpeed = Flat(hangs - lastHung).magnitude / (Time.time - lastTime);
                    lastHung = hangs;
                    lastTime = Time.time;
                    r.hung = hangs;
                    r.plumb = scoring.slotAnchors != null && scoring.slotAnchors.Length > 0 && scoring.slotAnchors[0] != null
                        ? Vector3.Angle(scoring.slotAnchors[0].up, Vector3.up) : float.NaN;
                    if (step == AiScore.ScoreState.BackingIn) { r.overAbove = hangs.y - r.seat.y; r.liftOver = progress; }
                }
                else if (step == AiScore.ScoreState.Dropping || step == AiScore.ScoreState.Leaving)
                {
                    r.letGo = true;
                    letGoAt = Time.time;
                    r.hungOff = (Flat(r.hung) - axis).magnitude;
                    Vector2 low = Flat(r.hung) - place;
                    r.hangSideLow = Vector2.Dot(low, right);
                    r.hangShortLow = Vector2.Dot(low, facing);
                    r.hungAbove = r.hung.y - r.seat.y;
                }
            }
        }
        EachStep(Sample);
        while (scorer.Busy && Time.time - started < ScoreSeconds)
        {
            if (when != null && midway != null && when()) { midway(); midway = null; }
            yield return null;
        }
        StopEachStep();
        r.ended = scorer.State;
        r.why = scorer.Why;
        r.seconds = Time.time - started;
        r.confirmedIn = Time.time - r.confirmAt;
        if (scorer.Busy) scorer.Cancel();

        foreach (object _ in Hold(1f)) yield return null;
        r.after = goal.SeatedCount;
        r.seated = goal.IsSeated(piece);
        // Where it rests from its place as the stack stands NOW: over the piece under it (or the
        // pocket). A stack leans and shifts as a piece goes on, so not the place it was given at the
        // start, and not the goal's axis.
        Vector3 rests = At(piece), place = r.seat;
        goal.SeatedPieces(Counted);
        int at = Counted.IndexOf(piece);
        if (at == 0) place = goal.stackAnchor.position + goal.stackAnchor.up * GoalStack.PinInPocket;
        else if (at > 0) place = Counted[at - 1].worldCenterOfMass + goal.stackAnchor.up * GoalStack.Nested;
        r.restsOff = (Flat(rests) - Flat(place)).magnitude;
        r.restsAbove = rests.y - place.y;
        for (int i = 0; i < tower.Length; i++)
            if (tower[i] != null) r.towerMoved = Mathf.Max(r.towerMoved, (tower[i].worldCenterOfMass - towerWas[i]).magnitude);
        r.carriedBy = Carrier(piece);
        r.endsFrom = (Where() - axis).magnitude;
        r.liftAfter = lift.Progress;
        r.wristAfter = WristDegrees();
        r.speedAfter = Speed();
        r.motorsAfter = Mathf.Max(Mathf.Abs(scoring.intakeMotor.CurrentInput), Mathf.Abs(liftMotor.CurrentInput), Mathf.Abs(wristMotor.CurrentInput), Mathf.Abs(ground.intakeMotor.CurrentInput));
        r.driverAfter = driver.State;
        Note($"{label}: {r.ended}/{r.why} in {r.seconds:F1} s through {r.steps}; asked {r.startedFrom:F2} units from the goal, stood back to {r.furthest:F2}, turned {r.turnedDown:F0} degrees with its lift down; " +
             $"lift first moved {r.raisedAt:F2} from the goal with the piece in {r.heldByAtRaise}, first came back {r.loweredAt:F2} from it; wheels came within {r.nearest:F2}, body within {r.bodyNearest:F2} of the stack axis; " +
             $"with the lift up: yaw {r.yawUp:F0} degrees/s, tilt {r.tiltUp:F1} degrees, {r.speedUp:F2} units/s, lift peaked at {r.liftPeak:F2} and rose (on {r.risingSteps} steps) while rolling at up to {r.rollingAsLiftRose:F2} units/s; " +
             $"its place {r.sideAtRaise:+0.000;-0.000} to its side as it raised, {r.sideBackingIn:+0.000;-0.000} as it began backing in, {r.sideBackedIn:+0.000;-0.000} backed in, the piece then {r.hangSide:+0.000;-0.000} to the side and {r.hangShort:+0.000;-0.000} short, its place {r.placeBeyond:+0.000;-0.000} beyond the pocket's middle; came {r.cameRound:F0} degrees round the goal; body {r.goalGap:F3} from the goal's colliders; " +
             $"after letting go the goal counted it at {r.seatedAfter:F2} s, it began confirming at {r.confirmFrom:F2} s, last asked with the piece {r.lastSeen}; " +
             $"let go {r.hangSideLow:+0.000;-0.000} to the side and {r.hangShortLow:+0.000;-0.000} short; settling (s: units/s / rad/s | under it):{r.settling}; " +
             $"backing in ({r.backingSteps} steps) the driver asked on average turn {r.turnAsked / Mathf.Max(1, r.backingSteps):+0.000;-0.000} at throttle {r.throttleAsked / Mathf.Max(1, r.backingSteps):+0.000;-0.000} and it yawed {r.yawMade / Mathf.Max(1, r.backingSteps):+0.00;-0.00} degrees/s; " +
             $"backed in with it {r.overAbove:F2} above its place, lift at {r.liftOver:F2}; {(r.letGo ? "let go" : "did NOT let go")}: hung {r.hungOff:F2} off the axis, {r.hungAbove:F2} above its place, {r.plumb:F1} degrees off plumb, moving across at {r.pieceSpeed:F2} units/s; " +
             $"goal {r.before} -> {r.after} ({goal.DescribeStack()}), piece {(r.seated ? "in its place" : "NOT in its place")}, {r.restsOff:F2} across and {r.restsAbove:F2} above its place, carried by {r.carriedBy}; tower moved {r.towerMoved:F3}; " +
             $"ends {r.endsFrom:F2} from the goal, lift {r.liftAfter:F2}, wrist {r.wristAfter:F0}, motors {r.motorsAfter:F0}, driver {r.driverAfter}, {r.speedAfter:F2} units/s; floor intake motor ran {r.floorMotor:F0}, scoring intake took in: {r.tookIn}, ran backwards in: {(r.reversedIn.Length > 0 ? r.reversedIn : "no step")}");
    }

    private static string Outcome(Run r) =>
        $"it ended {r.ended}{(r.why != AiScore.Failure.None ? "/" + r.why : "")} in {r.seconds:F1} s, the goal went from {r.before} to {r.after}, the piece {(r.seated ? "in its place" : "not in its place")} and carried by {r.carriedBy}";

    // Lift down, wrist back, nothing running, standing still, and not driving.
    private static bool AtRest(Run r) =>
        r.liftAfter < 0.03f && r.wristAfter < 2f && r.motorsAfter == 0f && r.driverAfter != AiDriver.DriveState.Driving && r.speedAfter < 0.2f;

    private static string Rest(Run r) =>
        $"lift at {r.liftAfter:F2}, wrist at {r.wristAfter:F0} degrees, motors at {r.motorsAfter:F0}, driver {r.driverAfter}, {r.speedAfter:F2} units/s";

    // --- The session ----------------------------------------------------------------------------

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(HeadlessPlaySession.Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        picker = ai != null ? ai.GetComponentInParent<AiPickup>() : null;
        scorer = ai != null ? ai.GetComponentInParent<AiScore>() : null;
        Claim(robots.Length == 2 && ai != null && player != null && driver != null && picker != null && scorer != null,
            $"two robots are on the field, the player's and an AI one that can drive, pick up and score (found {robots.Length})");
        if (driver == null || player == null || picker == null || scorer == null) yield break;
        root = ai.GetComponent<ArticulationBody>();
        robot = driver.gameObject;
        body = robot.GetComponentsInChildren<Collider>().Where(k => !k.isTrigger).ToArray();
        floor = SolidBounds(robot).min.y;

        // Its mechanisms, found here by the names their builder gave the motors — not by asking AiScore.
        RobotMechanisms mechanisms = robot.GetComponentInChildren<RobotMechanisms>();
        MotorActuator Named(string display) => mechanisms.mechanisms.FirstOrDefault(m => m.displayName == display)?.motor;
        IntakePull On(MotorActuator motor) => motor != null ? robot.GetComponentsInChildren<IntakePull>().FirstOrDefault(i => i.intakeMotor == motor) : null;
        ground = On(Named("GroundIntake"));
        scoring = On(Named("ScoringIntake"));
        lift = robot.GetComponentInChildren<CascadeLift>();
        liftMotor = Named("CascadeLift");
        wristMotor = Named("ArmRotate");
        Claim(ground != null && scoring != null && ground != scoring && lift != null && liftMotor != null && wristMotor != null,
            "the AI robot has intakes on its GroundIntake and ScoringIntake motors, a cascade lift, and CascadeLift and ArmRotate motors");
        if (ground == null || scoring == null || lift == null || liftMotor == null || wristMotor == null) yield break;
        Claim(scorer.State == AiScore.ScoreState.Idle && ground.HeldCount == 0 && scoring.HeldCount == 0 && Stowed() &&
              scoring.intakeMotor.CurrentInput == 0f && liftMotor.CurrentInput == 0f && wristMotor.CurrentInput == 0f,
            $"before it is asked for anything it is idle, holding nothing, lift down and wrist straight, nothing running ({scorer.State}, lift {lift.Progress:F2}, wrist {WristDegrees():F0})");

        var playerWas = new Snapshot(player);

        // The goals: the one in the middle of the field, and another with something already on it.
        // A cup goes over a pin, so each has a pin on top.
        Vector2 centre = Flat(FieldCentre());
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        GoalStack central = goals.OrderBy(g => (Flat(g.stackAnchor.position) - centre).sqrMagnitude).First();
        GoalStack other = goals.Where(g => g != central && g.SeatedCount > 0).OrderBy(g => (Flat(g.stackAnchor.position) - centre).sqrMagnitude).FirstOrDefault();
        Claim(central.SeatedCount == 1 && TopIsPin(central) && other != null && other.SeatedCount == 1 && TopIsPin(other) &&
              Mathf.Abs(other.stackAnchor.position.y - central.stackAnchor.position.y) > 0.5f,
            $"the central goal and one other each have a pin on them and nothing else, and stand at different heights " +
            $"(central '{central.name}': {central.DescribeStack()}, its stack starts {central.stackAnchor.position.y - floor:F2} up; " +
            $"other '{(other != null ? other.name : "none")}': {(other != null ? other.DescribeStack() : "-")}, {(other != null ? other.stackAnchor.position.y - floor : 0f):F2} up)");
        if (other == null) yield break;
        float goalSide = SolidBounds(central.gameObject).extents.x;
        // The central goal's own pin, as it starts: put back after a control that knocks the stack about.
        central.SeatedPieces(Counted);
        Rigidbody centralPinBody = Counted[0];
        var centralPin = new Stood { piece = centralPinBody, height = centralPinBody.worldCenterOfMass.y, standing = centralPinBody.rotation };
        Vector2 centralPinAt = Flat(centralPinBody.worldCenterOfMass);

        // The cups: every loose one standing on the floor, nearest the middle first.
        List<Stood> cups = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => !p.isKinematic && p.name.StartsWith("Cup", StringComparison.Ordinal) && SolidBounds(p.gameObject).min.y < floor + 0.3f && SolidBounds(p.gameObject).size.y > 1f)
            .OrderBy(p => (Flat(p.worldCenterOfMass) - centre).sqrMagnitude)
            .Select(p => new Stood { piece = p, height = p.worldCenterOfMass.y, standing = p.rotation }).ToList();
        Claim(cups.Count >= 4, $"there are at least four cups standing on the floor to score (found {cups.Count})");
        if (cups.Count < 4) yield break;

        // The pin the test stands between two of the AI's cups: the loose one furthest from the
        // central goal, where nothing the robot does goes near it.
        Rigidbody sparePin = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => p.name.StartsWith("Pin", StringComparison.Ordinal) && MatchValidation.IsLoose(p))
            .OrderByDescending(p => (Flat(p.worldCenterOfMass) - Flat(central.stackAnchor.position)).sqrMagnitude).FirstOrDefault();
        Claim(sparePin != null, $"there is a loose pin to stand on the central goal between two cups ({(sparePin != null ? sparePin.name : "none")})");
        if (sparePin == null) yield break;
        var spare = new Stood { piece = sparePin, height = sparePin.worldCenterOfMass.y, standing = sparePin.rotation };
        Vector2 spareFrom = Flat(sparePin.worldCenterOfMass);
        // A cup with a pin standing in it comes in WITH the pin (IntakePull, 12-13: what rides in place on the piece
        // it catches comes too), and the lite field's Cup1 has one. These are cups to score on their own, so each one's
        // pin is taken out of play first.
        var pinsOut = new List<string>();
        foreach (Rigidbody p in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (p.isKinematic || p == sparePin || !GamePiece.IsPiece(p.gameObject)) continue;
            Stood holder = cups.FirstOrDefault(c => GoalStack.InPlaceOn(p, c.piece));
            if (holder == null) continue;
            pinsOut.Add($"{p.name} out of {holder.piece.name}");
            p.isKinematic = true;
            p.position = new Vector3(40f + 3f * pinsOut.Count, floor + 1f, 40f);
        }
        if (pinsOut.Count > 0) Note("taken out of play: " + string.Join(", ", pinsOut));
        Note($"AI robot at ({Where().x:F2}, {Where().y:F2}); central goal '{central.name}' at ({central.stackAnchor.position.x:F2}, {central.stackAnchor.position.z:F2}), other goal '{other.name}' at ({other.stackAnchor.position.x:F2}, {other.stackAnchor.position.z:F2}); " +
             $"a goal's side is {goalSide:F2} from its middle; cups {string.Join(", ", cups.Take(4).Select(c => c.piece.name))}, spare pin {sparePin.name} at ({spareFrom.x:F2}, {spareFrom.y:F2}); " +
             $"it raises its lift {scorer.raiseAt} from a goal, backs in with the piece {scorer.overHeight} above its place and lowers it in");

        // --- With nothing to score ------------------------------------------------------------
        Vector2 stoodAt = Where();
        bool refused = !scorer.ScoreOn(central);
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(refused && scorer.State == AiScore.ScoreState.Failed && scorer.Why == AiScore.Failure.NothingHeld && driver.State != AiDriver.DriveState.Driving && (Where() - stoodAt).magnitude < Still,
            $"asked to score with nothing aboard, it refuses and goes nowhere ({scorer.State}/{scorer.Why}, driver {driver.State}, moved {(Where() - stoodAt).magnitude:F2})");

        // --- A cup onto the central goal, from close by -------------------------------------------
        Rigidbody cup = cups[0].piece;
        bool got = false;
        foreach (object _ in Fetch(cup, g => got = g)) yield return null;
        Claim(got, $"the AI robot fetches cup '{cup.name}' with its floor intake (it is carried by {Carrier(cup)})");
        if (!got) yield break;
        float standBack = scorer.raiseAt + scorer.lineUpRoom;
        var first = new Run();
        foreach (object _ in Score("a cup onto the central goal", cup, central, first)) yield return null;
        Claim(first.setOff, "asked to score the cup on the central goal, the AI robot sets off");
        Claim(first.ended == AiScore.ScoreState.Scored && first.after == first.before + 1 && first.seated && first.carriedBy == "nothing",
            $"...and the goal ends up with it ({Outcome(first)})");
        Claim(first.restsOff < OnAxis && Mathf.Abs(first.restsAbove) < InPlace,
            $"...on its stack: {first.restsOff:F2} units across and {first.restsAbove:F2} above the place the goal gave it");
        Claim(first.towerMoved < Undisturbed, $"...without disturbing what was already there (the piece under it moved {first.towerMoved:F3} units)");
        Claim(first.startedFrom < standBack && first.furthest > standBack - Near,
            $"it was asked {first.startedFrom:F2} units from the goal — nearer than the {standBack} it stands back to — and drove OUT to {first.furthest:F2} before coming in");
        Claim(first.heldByAtRaise == "its scoring intake" && first.floorMotor == 0f,
            $"the cup was handed to the scoring intake before the lift moved, and without the floor intake's motor being run (in {first.heldByAtRaise} then; floor intake's motor at most {first.floorMotor:F0})");
        Claim(Mathf.Abs(first.raisedAt - scorer.raiseAt) < 0.4f && first.loweredAt > scorer.raiseAt - 0.4f,
            $"the lift went up standing back from the goal and was stowed only once clear of it again (wheels {first.raisedAt:F2} units away when it first moved, {first.loweredAt:F2} when it first came back down outside the goal; it is told {scorer.raiseAt})");
        Claim(first.rollingAsLiftRose < 0.75f,
            $"...and it went up with the robot standing, not on the way in (rolling at no more than {first.rollingAsLiftRose:F2} units/s at any moment the lift was rising)");
        Claim(first.yawUp < 45f && first.tiltUp < 3f && first.speedUp < scorer.rollSpeed * 1.25f,
            $"with the lift up it never turned hard, leaned or hurried — pressing the cup into the goal included (at most {first.yawUp:F0} degrees/s, {first.tiltUp:F1} degrees off level and {first.speedUp:F2} units/s; it is told to roll at {scorer.rollSpeed})");
        Claim(first.letGo && first.steps.Contains("BackingIn > Lowering > Dropping") && Mathf.Abs(first.overAbove - scorer.overHeight) < 0.2f,
            $"it backed in with the cup {first.overAbove:F2} above its place (told {scorer.overHeight}), then lowered it and let go ({first.steps})");
        Claim(Mathf.Abs(first.hungAbove) < InPlace && first.hungOff < scorer.lineUpWithin && first.plumb < 5f && first.pieceSpeed < driver.stoppedBelow,
            $"...letting go with the cup lowered INTO its place: {first.hungAbove:F2} above it, {first.hungOff:F2} units from the stack's axis (allowed {scorer.lineUpWithin}), {first.plumb:F1} degrees off plumb, moving across at {first.pieceSpeed:F2} units/s");
        Claim(first.reversedIn == "Dropping",
            $"the scoring intake was run backwards while it was letting go and at no other time (in: {(first.reversedIn.Length > 0 ? first.reversedIn : "no step")})");
        Claim(first.bodyNearest > goalSide + Clear,
            $"its body never touched the goal: the nearest it came to the stack's axis was {first.bodyNearest:F2} units, and the goal's side is {goalSide:F2} from it");
        Claim(AtRest(first) && first.endsFrom > scorer.raiseAt - 0.4f,
            $"it ends stowed and still, clear of the goal ({Rest(first)}, {first.endsFrom:F2} units away)");

        // --- A pin on that cup, by the test -----------------------------------------------------
        bool stood = PutOn(central, sparePin);
        foreach (object _ in Hold(1.5f)) yield return null;
        Claim(stood && central.SeatedCount == 3 && central.IsSeated(sparePin) && TopIsPin(central),
            $"the test stands pin '{sparePin.name}' in the cup, and the goal counts it ({central.DescribeStack()})");

        // --- A second cup, from across the field --------------------------------------------------
        Stand(cups[1], new Vector2(-8f, 12f));
        foreach (object _ in Hold(1.5f)) yield return null;
        cup = cups[1].piece;
        foreach (object _ in Fetch(cup, g => got = g)) yield return null;
        Claim(got, $"the AI robot fetches a second cup, '{cup.name}', stood across the field (carried by {Carrier(cup)})");
        if (!got) yield break;
        var second = new Run();
        foreach (object _ in Score("a second cup onto the central goal", cup, central, second)) yield return null;
        Claim(second.ended == AiScore.ScoreState.Scored && second.after == second.before + 1 && second.seated && second.restsOff < OnAxis && Mathf.Abs(second.restsAbove) < InPlace,
            $"a second cup goes over the pin on top of the first ({Outcome(second)}; {second.restsOff:F2} across from its place, {second.restsAbove:F2} above it)");
        Claim(second.startedFrom > standBack && second.turnedDown > 120f && second.yawUp < 45f,
            $"...from {second.startedFrom:F2} units away: it turned its tail to the goal with its lift DOWN ({second.turnedDown:F0} degrees in all), and not with it up (at most {second.yawUp:F0} degrees/s)");
        float higher = second.hung.y - first.hung.y;
        Claim(higher > 1.45f && higher < 1.85f && Mathf.Abs(second.overAbove - scorer.overHeight) < 0.2f && Mathf.Abs(second.hungAbove) < InPlace,
            $"...lowering it two places higher than the first time ({higher:F2} units higher; backed in {second.overAbove:F2} above its new place, let go {second.hungAbove:F2} above it)");
        Claim(second.towerMoved < Undisturbed && second.bodyNearest > goalSide + Clear && AtRest(second),
            $"...touching neither the stack ({second.towerMoved:F3} units) nor the goal (body {second.bodyNearest:F2} from the axis), and ends stowed ({Rest(second)})");

        // --- Another goal, called off as it backs in, then sent again -------------------------------
        Stand(cups[2], new Vector2(-4f, -2f));
        foreach (object _ in Hold(1.5f)) yield return null;
        cup = cups[2].piece;
        foreach (object _ in Fetch(cup, g => got = g)) yield return null;
        Claim(got, $"the AI robot fetches a third cup, '{cup.name}' (carried by {Carrier(cup)})");
        if (!got) yield break;
        var calledOff = new Run();
        Vector2 otherAxis = Flat(other.stackAnchor.position);
        bool wasUp = false;
        foreach (object _ in Score("called off as it backs in", cup, other, calledOff,
                     null, () => scorer.State == AiScore.ScoreState.BackingIn && (Where() - otherAxis).magnitude < scorer.raiseAt - 1f,
                     () => { wasUp = lift.Progress > Raised && WristDegrees() > 60f; scorer.Cancel(); })) yield return null;
        Claim(wasUp && calledOff.ended == AiScore.ScoreState.Idle && calledOff.carriedBy == "its scoring intake" && calledOff.after == calledOff.before && !calledOff.letGo && calledOff.reversedIn == "",
            $"called off as it backs in with its lift up, it keeps the cup ({Outcome(calledOff)}; {(wasUp ? "the lift was up" : "the lift was NOT up")}; scoring intake ran backwards in: {(calledOff.reversedIn.Length > 0 ? calledOff.reversedIn : "no step")})");
        Claim(calledOff.steps.EndsWith("BackingIn > Leaving > Stowing", StringComparison.Ordinal) && AtRest(calledOff) && calledOff.endsFrom > scorer.raiseAt - 0.4f && calledOff.loweredAt > scorer.raiseAt - 0.4f,
            $"...pulls clear of the goal before its lift comes down, and stows ({calledOff.steps}; {Rest(calledOff)}; {calledOff.endsFrom:F2} units away, lift first came back {calledOff.loweredAt:F2} away)");
        // ...and once it has let go and starts asking the goal, the cup is kept spinning on its place
        // for a second: the goal counts it, but it is not still, so the robot waits.
        var resumed = new Run { spinWhileConfirming = 1f };
        foreach (object _ in Score("sent again with the cup already in its scoring intake", cup, other, resumed)) yield return null;
        Claim(resumed.countedSpinning && resumed.confirmedIn >= resumed.spinWhileConfirming + AiScore.SteadyFor - 0.05f,
            $"kept spinning at {SpunAt} rad/s on its place for {resumed.spinWhileConfirming:F1} s as the robot started asking, the cup was " +
            $"{(resumed.countedSpinning ? "counted by the goal" : "NOT counted by the goal")} but the robot waited for it to be still: it confirmed {resumed.confirmedIn:F2} s after it started asking");
        Claim(resumed.ended == AiScore.ScoreState.Scored && resumed.after == resumed.before + 1 && resumed.seated && resumed.restsOff < OnAxis && Mathf.Abs(resumed.restsAbove) < InPlace,
            $"sent again, with the cup already in its scoring intake, it scores it on that goal ({Outcome(resumed)}; {resumed.restsOff:F2} across from its place, {resumed.restsAbove:F2} above it)");
        Claim(Mathf.Abs(resumed.overAbove - scorer.overHeight) < 0.2f && Mathf.Abs(resumed.hungAbove) < InPlace && Mathf.Abs(resumed.liftOver - first.liftOver) > 0.05f,
            $"...backing in the same height above ITS place, which on this goal is a different height of lift, and lowering it in ({resumed.overAbove:F2} above; lift at {resumed.liftOver:F2}, against {first.liftOver:F2} on the central goal; let go {resumed.hungAbove:F2} above its place)");
        Claim(resumed.towerMoved < Undisturbed && resumed.bodyNearest > goalSide + Clear && AtRest(resumed),
            $"...touching neither the stack ({resumed.towerMoved:F3} units) nor the goal (body {resumed.bodyNearest:F2} from the axis), and ends stowed ({Rest(resumed)})");

        // --- Through the fixture ------------------------------------------------------------------
        // The second cup taken back off the central goal, so a pin is on top again.
        Stand(cups[1], new Vector2(-14f, -6f));
        Stand(cups[3], new Vector2(-8f, 8f));
        foreach (object _ in Hold(1.5f)) yield return null;
        cup = cups[3].piece;
        AiRobotSpawner spawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        Transform target = new GameObject("Drive Target (session)").transform;
        var dropOff = new Vector2(-8f, 0f);
        target.position = new Vector3(dropOff.x, 0f, dropOff.y);
        var sent = new Run();
        foreach (object _ in Score("the fixture's cup", cup, central, sent, () =>
                 {
                     var so = new SerializedObject(spawner);
                     so.FindProperty("pickUp").objectReferenceValue = cup;
                     so.FindProperty("scoreOn").objectReferenceValue = central;
                     so.FindProperty("driveTarget").objectReferenceValue = target;
                     so.ApplyModifiedPropertiesWithoutUndo();
                 })) yield return null;
        Claim(sent.setOff && sent.ended == AiScore.ScoreState.Scored && sent.after == sent.before + 1 && sent.seated,
            $"given a cup to fetch and a goal to score on, the test AI robot's spawner has it fetch the cup and put it on that goal ({(sent.setOff ? "it set off" : "it did NOT set off")}; {Outcome(sent)})");
        Doing = "on to the drive target";
        float waited = Time.time;
        while ((driver.State != AiDriver.DriveState.Arrived || (Where() - dropOff).magnitude > Near) && Time.time - waited < TripSeconds) yield return null;
        foreach (object _ in Hold(1f)) yield return null;
        Claim((Where() - dropOff).magnitude < Near && Stowed() && !scorer.Busy,
            $"...and then sends it on to its Drive Target, stowed ({(Where() - dropOff).magnitude:F2} units from it, lift {lift.Progress:F2}, wrist {WristDegrees():F0})");
        {
            var so = new SerializedObject(spawner);
            so.FindProperty("driveTarget").objectReferenceValue = null;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        Claim(playerWas.DriveStayedPut(out string detail), $"and through all of it the player's robot does not move ({detail})");

        // --- THE CONTROLS, one cup through all of them ----------------------------------------------
        // Taken back off the goal it was just put on, and stood on open floor: the central goal is
        // pin, cup, pin again.
        Stand(cups[3], new Vector2(-8f, 8f));
        foreach (object _ in Hold(1.5f)) yield return null;
        foreach (object _ in Fetch(cup, g => got = g)) yield return null;
        Claim(got, $"for the controls, the AI robot fetches cup '{cup.name}' again (carried by {Carrier(cup)})");
        if (!got) yield break;

        // Nobody could hang a cup this near the middle of a goal. And while it is on its way there,
        // the pin and the cup under it are taken off the goal: the place it is going for is two
        // places lower than it was when it was asked.
        float within = scorer.lineUpWithin;
        scorer.lineUpWithin = 0.001f;
        var offTarget = new Run();
        foreach (object _ in Score("control: a tolerance nobody could meet", cup, central, offTarget,
                     null, () => scorer.State == AiScore.ScoreState.Approaching,
                     () => { Stand(spare, spareFrom); Stand(cups[0], new Vector2(-12f, 14f)); })) yield return null;
        scorer.lineUpWithin = within;
        Claim(offTarget.ended == AiScore.ScoreState.Failed && offTarget.why == AiScore.Failure.OffTarget && !offTarget.letGo && offTarget.reversedIn == "" &&
              offTarget.carriedBy == "its scoring intake" && offTarget.after == offTarget.before - 2 && !offTarget.steps.Contains("Lowering"),
            $"CONTROL: allowed only 0.001 units off the middle of the goal, it backs in and neither lowers nor lets go ({Outcome(offTarget)}; {offTarget.steps}; scoring intake ran backwards in: {(offTarget.reversedIn.Length > 0 ? offTarget.reversedIn : "no step")})");
        Claim(Mathf.Abs(offTarget.liftOver - first.liftOver) < 0.04f && Mathf.Abs(offTarget.liftOver - second.liftOver) > 0.1f,
            $"...and with the pin and cup taken off the goal while it was on its way, it raised its lift for the stack as it FOUND it " +
            $"(lift at {offTarget.liftOver:F2} backing in; {first.liftOver:F2} was right for a goal with just a pin on, and {second.liftOver:F2} for the stack as it was asked)");
        Claim(offTarget.nearest < scorer.raiseAt - 2f && AtRest(offTarget) && offTarget.endsFrom > scorer.raiseAt - 0.4f,
            $"CONTROL: ...having got as close as it does when it scores ({offTarget.nearest:F2} units), and then pulled clear and stowed ({Rest(offTarget)}, {offTarget.endsFrom:F2} away)");

        // A lift that will not rise: its motor told to turn at no speed at all.
        float rpm = liftMotor.maxRpm, patience = scorer.stepSeconds;
        liftMotor.maxRpm = 0f;
        scorer.stepSeconds = 2.5f;
        var stuck = new Run();
        foreach (object _ in Score("control: a lift that will not rise", cup, central, stuck)) yield return null;
        liftMotor.maxRpm = rpm;
        scorer.stepSeconds = patience;
        Claim(stuck.ended == AiScore.ScoreState.Failed && stuck.why == AiScore.Failure.Stuck && stuck.carriedBy == "its scoring intake" && !stuck.letGo && stuck.after == stuck.before,
            $"CONTROL: with a lift that will not rise, it gives up as Stuck and keeps the cup ({Outcome(stuck)})");
        Claim(stuck.steps.Contains("Raising") && !stuck.steps.Contains("BackingIn") && stuck.nearest > scorer.raiseAt - 0.4f && AtRest(stuck),
            $"CONTROL: ...without ever backing in ({stuck.steps}; nearest {stuck.nearest:F2} units), and with its wrist put back ({Rest(stuck)})");

        // Its place taken once its lift has gone up: another cup stood over the pin it is going for.
        // It lowers onto that cup, which it does not go on, and lets go. What becomes of the other cup
        // is noted, not claimed: the two meet rim to rim, and pressed at the lift's stall torque their
        // 0.01 walls go through each other (0.105 to 0.155 deep, 12-06) and the other cup is squeezed
        // off the pin, slow or fast.
        var missed = new Run();
        bool taken = false;
        foreach (object _ in Score("control: a cup put in its place as it backs in", cup, central, missed,
                     null, () => scorer.State == AiScore.ScoreState.BackingIn, () => { taken = PutOn(central, cups[1].piece); missed.watched = cups[1].piece; })) yield return null;
        Note($"the cup put in its place: {(missed.watchedNote.Length > 0 ? missed.watchedNote : "stayed in its place")}; the two cups went {missed.deepest:F3} into each other at the deepest");
        Claim(taken && missed.watchedCounted && missed.ended == AiScore.ScoreState.Failed && missed.why == AiScore.Failure.Missed && !missed.seated,
            $"CONTROL: with another cup put in its place as it backs in, the same score is reported as a MISS ({(taken ? "the cup was put there" : "the cup was NOT put there")}, " +
            $"{(missed.watchedCounted ? "and the goal counted it" : "but the goal NEVER counted it")}; {Outcome(missed)}; goal {central.DescribeStack()})");
        Claim(missed.letGo && missed.steps.Contains("BackingIn > Lowering > Dropping") && missed.reversedIn == "Dropping" && missed.carriedBy == "nothing",
            $"CONTROL: ...though the robot did everything it does when it works: its place fixed once its lift went up, it lowered the cup onto the other one and let go ({missed.steps}; {missed.hungAbove:F2} above its place and {missed.hungOff:F2} from the axis as it let go)");
        Claim(AtRest(missed) && missed.endsFrom > scorer.raiseAt - 0.4f,
            $"CONTROL: ...and a miss leaves it stowed and clear of the goal ({Rest(missed)}, {missed.endsFrom:F2} units away)");
        // Both cups off the goal, and its pin put back as it started: the robot's cup came down on the
        // other one in its place and can shove the pin out with it (it did, with the pieces Speculative).
        Stand(cups[3], new Vector2(-12f, 14f));
        Stand(cups[1], new Vector2(-14f, -6f));
        Stand(centralPin, centralPinAt);
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(central.SeatedCount == 1 && TopIsPin(central),
            $"Fixture: the central goal is back to just its pin after the control ({central.DescribeStack()})");

        // The piece gone from its intake part-way: one made here for the purpose, and put straight
        // into the scoring intake.
        var throwaway = new GameObject("CupThrowaway");
        throwaway.AddComponent<BoxCollider>().size = new Vector3(0.6f, 1.6f, 0.6f);
        throwaway.transform.position = scoring.MouthCentre;
        Rigidbody doomed = throwaway.AddComponent<Rigidbody>();
        Physics.SyncTransforms();
        bool aboard = scoring.TryCapture(doomed);
        foreach (object _ in Hold(0.5f)) yield return null;
        var lost = new Run();
        foreach (object _ in Score("the piece gone part-way", doomed, central, lost,
                     null, () => scorer.State == AiScore.ScoreState.LiningUp, () => Object.Destroy(throwaway))) yield return null;
        Claim(aboard && lost.setOff && lost.ended == AiScore.ScoreState.Failed && lost.why == AiScore.Failure.Lost && lost.after == lost.before,
            $"with the piece gone from its scoring intake as it lines up, it gives up and says it lost it ({(aboard ? "the piece was aboard" : "the piece was NOT aboard")}; {lost.ended}/{lost.why} through {lost.steps})");
        Claim(!lost.steps.Contains("Raising") && float.IsNaN(lost.raisedAt) && AtRest(lost),
            $"...where it is, with its lift never having moved ({lost.steps}; {Rest(lost)})");
    }
}
