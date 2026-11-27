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
// up to a post it must not hit, and a goal that decides for itself whether it has caught anything.
//
//   - a cup onto the central goal, from close by: handed to the scoring intake, the robot drives
//     OUT to where it stands back, lines up, raises, backs in, lets go, pulls clear and stows —
//     in that order, each thing where it should happen — and the goal has the cup;
//   - a second cup onto the same goal, from across the field: it turns round with its lift down,
//     and lets go one cup higher;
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
//   - a goal that will not catch (its capture radius set to nothing): the robot does everything it
//     does when it works, lets go, and reports a MISS. If it ever reported Scored there, Scored
//     above would be something it says whenever its intake is empty;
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
    private const string ModelKey = Prefix + "Model";
    private const string HadModelKey = Prefix + "HadModel";

    private const float FetchSeconds = 20f; // game time a pickup is given
    private const float ScoreSeconds = 40f; // ...and a score, all of it
    private const float TripSeconds = 20f;  // ...and a drive
    private const float Near = 0.8f;        // units from the point it was sent to that count as having got there
    private const float OnAxis = 0.15f;     // units from the goal's stack axis a scored piece may rest
    private const float InPlace = 0.35f;    // units from its place a scored piece may rest: the goal's own allowance
    private const float Undisturbed = 0.05f; // units a piece already on the goal may have moved
    private const float Clear = 0.03f;      // units the robot's body has to stay from the goal's side
    private const float Raised = 0.05f;     // lift progress that counts as off the bottom
    private const float Turned = 5f;        // degrees of wrist that count as off its rest

    static AiScoreSessionValidation() => Register(Name, Session, Restore, 520);

    public static void RunBatch()
    {
        RequireBatchMode(Name);

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        RobotModelCatalog.Entry entry = catalog != null && prefab != null
            ? catalog.models.FirstOrDefault(e => e != null && e.prefab == prefab)
            : null;
        if (entry == null)
            throw new InvalidOperationException(
                $"The catalog has no entry for {AddTestAiRobot.AiPrefabPath}, so the player cannot be given that robot.");

        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.LiteScene, OpenSceneMode.Single);
        AddTestAiRobot.AddFresh(scene, out List<string> blockers);
        if (blockers.Count > 0)
            throw new InvalidOperationException(
                "The test AI robot's spot is not clear: it would spawn inside " + string.Join(", ", blockers));

        SessionState.SetBool(HadModelKey, PlayerPrefs.HasKey(RobotModelCatalog.SelectedModelPrefKey));
        SessionState.SetString(ModelKey, PlayerPrefs.GetString(RobotModelCatalog.SelectedModelPrefKey, string.Empty));
        PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, entry.id);
        PlayerPrefs.Save();

        Begin(Name);
    }

    private static void Restore()
    {
        if (SessionState.GetBool(HadModelKey, false))
            PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, SessionState.GetString(ModelKey, string.Empty));
        else PlayerPrefs.DeleteKey(RobotModelCatalog.SelectedModelPrefKey);
        PlayerPrefs.Save();
    }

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

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // Where the AI robot is and which way it points, worked out HERE — the middle of its wheels and
    // the drivetrain's own forward — and not asked of the driver.
    private static Vector3 Middle()
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (ArticulationBody wheel in ai.leftWheels.Concat(ai.rightWheels)) { sum += wheel.transform.position; count++; }
        return sum / count;
    }

    private static Vector2 Where() => Flat(Middle());
    private static Vector2 Facing() => Flat(ai.DriveForwardWorld).normalized;
    private static float Speed() => Flat(root.GetPointVelocity(Middle())).magnitude;
    private static float WristDegrees() => wristMotor.body.jointPosition[0] * Mathf.Rad2Deg;
    private static bool Stowed() => lift.Progress < 0.03f && WristDegrees() < 2f;

    // Where a piece is: where its intake is carrying it, or else its own centre of mass. Never its
    // transform, which on the field's pieces is 9 to 15 units from the piece.
    private static Vector3 At(Rigidbody piece)
    {
        if (piece == null) return Vector3.zero; // destroyed
        IntakePull carrier = IntakePull.CarrierOf(piece);
        return carrier != null ? carrier.CarriedCenter(piece) : piece.worldCenterOfMass;
    }

    private static string Carrier(Rigidbody piece)
    {
        IntakePull c = IntakePull.CarrierOf(piece);
        return c == null ? "nothing" : c == ground ? "its floor intake" : c == scoring ? "its scoring intake" : "'" + c.name + "'";
    }

    // The world box round everything solid on `thing`.
    private static Bounds SolidBounds(GameObject thing)
    {
        Collider[] colliders = thing.GetComponentsInChildren<Collider>().Where(k => !k.isTrigger && k.enabled).ToArray();
        if (colliders.Length == 0) return new Bounds(thing.transform.position, Vector3.zero);
        Bounds bounds = colliders[0].bounds;
        foreach (Collider k in colliders) bounds.Encapsulate(k.bounds);
        return bounds;
    }

    // How near the robot's body is to the goal's stack axis, on the floor, over the height of the
    // goal: the nearest point of every solid collider it spawned with, asked of PhysX. A goal's side
    // is half its width from that axis, so nearer than that is touching it.
    private static float BodyFromAxis(GoalStackMagnet goal, float top)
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

    // --- Arranging the field --------------------------------------------------------------------

    private sealed class Stood
    {
        public Rigidbody piece;
        public float height;        // of its centre of mass, standing on the floor
        public Quaternion standing;
    }

    // Stands a piece on the floor at `at`, at rest, upright — taking it off whatever goal has it.
    private static void Stand(Stood s, Vector2 at)
    {
        Rigidbody piece = s.piece;
        GoalStackMagnet.ReleaseIfSeated(piece);
        piece.linearVelocity = Vector3.zero;
        piece.angularVelocity = Vector3.zero;
        piece.rotation = s.standing;
        piece.transform.rotation = s.standing;
        Physics.SyncTransforms();
        piece.position += new Vector3(at.x, s.height, at.y) - piece.worldCenterOfMass;
        piece.transform.position = piece.position;
        Physics.SyncTransforms();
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
        public float raisedAt = float.NaN;  // how far its wheels were from the goal when the lift or wrist first moved
        public string heldByAtRaise = "";   // ...and what had the piece then
        public float loweredAt = float.NaN; // how far they were when the lift first started back down, or the wrist back
        public float nearest = float.PositiveInfinity; // the nearest its wheels came to the goal
        public float bodyNearest = float.PositiveInfinity; // ...and the nearest its body came to the goal's stack axis
        public float floorMotor;            // the most the floor intake's motor was run
        public bool tookIn;                 // the scoring intake's motor was run forwards
        public string reversedIn = "";      // the steps in which the scoring intake's motor was run backwards
        public bool letGo;                  // the piece left the scoring intake
        public Vector3 hung;                // where it hung the last moment it was carried
        public float hungOff = float.NaN;   // ...how far that was from the goal's stack axis
        public float hungAbove = float.NaN; // ...how far above its place on the goal
        public float plumb = float.NaN;     // ...how many degrees off upright the scoring intake's stack was
        public float pieceSpeed = float.NaN; // ...and how fast the piece was moving
        public float liftAtDrop = float.NaN; // lift progress then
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
    private static IEnumerable Score(string label, Rigidbody piece, GoalStackMagnet goal, Run r,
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

        AiScore.ScoreState step = AiScore.ScoreState.Idle;
        Vector2 faced = Facing();
        Vector3 lastHung = At(piece);
        float lastTime = Time.time, peak = 0f, wristPeak = 0f, lastProgress = lift.Progress;
        bool moved = false;
        while (scorer.Busy && Time.time - started < ScoreSeconds)
        {
            if (when != null && midway != null && when()) { midway(); midway = null; }
            if (scorer.State != step) { step = scorer.State; r.steps += (r.steps.Length > 0 ? " > " : "") + step; }

            float away = (Where() - axis).magnitude, progress = lift.Progress, wrist = WristDegrees();
            bool up = progress > Raised || wrist > Turned;
            if (progress > lastProgress + 0.004f) r.rollingAsLiftRose = Mathf.Max(r.rollingAsLiftRose, Speed());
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
                if (float.IsNaN(r.loweredAt) && (progress < peak - 0.05f || wrist < wristPeak - Turned)) r.loweredAt = away;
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
                    if (Time.time > lastTime) r.pieceSpeed = (hangs - lastHung).magnitude / (Time.time - lastTime);
                    lastHung = hangs;
                    lastTime = Time.time;
                    r.hung = hangs;
                    r.plumb = scoring.slotAnchors != null && scoring.slotAnchors.Length > 0 && scoring.slotAnchors[0] != null
                        ? Vector3.Angle(scoring.slotAnchors[0].up, Vector3.up) : float.NaN;
                    r.liftAtDrop = progress;
                }
                else if (step == AiScore.ScoreState.Dropping || step == AiScore.ScoreState.Leaving)
                {
                    r.letGo = true;
                    r.hungOff = (Flat(r.hung) - axis).magnitude;
                    r.hungAbove = r.hung.y - r.seat.y;
                }
            }
            yield return null;
        }
        r.ended = scorer.State;
        r.why = scorer.Why;
        r.seconds = Time.time - started;
        if (scorer.Busy) scorer.Cancel();

        foreach (object _ in Hold(1f)) yield return null;
        r.after = goal.SeatedCount;
        r.seated = goal.IsSeated(piece);
        Vector3 rests = At(piece);
        r.restsOff = (Flat(rests) - axis).magnitude;
        r.restsAbove = rests.y - r.seat.y;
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
             $"with the lift up: yaw {r.yawUp:F0} degrees/s, tilt {r.tiltUp:F1} degrees, {r.speedUp:F2} units/s, lift peaked at {r.liftPeak:F2} and rose while rolling at up to {r.rollingAsLiftRose:F2} units/s; {(r.letGo ? "let go" : "did NOT let go")}: hung {r.hungOff:F2} off the axis, {r.hungAbove:F2} above its place, {r.plumb:F1} degrees off plumb, moving at {r.pieceSpeed:F2} units/s, lift at {r.liftAtDrop:F2}; " +
             $"goal {r.before} -> {r.after} ({goal.DescribeStack()}), piece {(r.seated ? "in its place" : "NOT in its place")}, {r.restsOff:F2} off the axis and {r.restsAbove:F2} above its place, carried by {r.carriedBy}; tower moved {r.towerMoved:F3}; " +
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
        Vector2 centre = Flat(FieldCentre());
        GoalStackMagnet[] goals = Object.FindObjectsByType<GoalStackMagnet>(FindObjectsSortMode.None);
        GoalStackMagnet central = goals.OrderBy(g => (Flat(g.stackAnchor.position) - centre).sqrMagnitude).First();
        GoalStackMagnet other = goals.Where(g => g != central && g.SeatedCount > 0).OrderBy(g => (Flat(g.stackAnchor.position) - centre).sqrMagnitude).FirstOrDefault();
        Claim(central.SeatedCount == 1 && other != null && other.SeatedCount == 1 &&
              Mathf.Abs(other.stackAnchor.position.y - central.stackAnchor.position.y) > 0.5f,
            $"the central goal and one other each have one piece on them, and stand at different heights " +
            $"(central '{central.name}' holds {central.SeatedCount}, its stack starts {central.stackAnchor.position.y - floor:F2} up; " +
            $"other '{(other != null ? other.name : "none")}' holds {(other != null ? other.SeatedCount : 0)}, {(other != null ? other.stackAnchor.position.y - floor : 0f):F2} up)");
        if (other == null) yield break;
        float goalSide = SolidBounds(central.gameObject).extents.x;

        // The cups: every loose one standing on the floor, nearest the middle first.
        List<Stood> cups = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => !p.isKinematic && p.name.StartsWith("Cup", StringComparison.Ordinal) && SolidBounds(p.gameObject).min.y < floor + 0.3f && SolidBounds(p.gameObject).size.y > 1f)
            .OrderBy(p => (Flat(p.worldCenterOfMass) - centre).sqrMagnitude)
            .Select(p => new Stood { piece = p, height = p.worldCenterOfMass.y, standing = p.rotation }).ToList();
        Claim(cups.Count >= 4, $"there are at least four cups standing on the floor to score (found {cups.Count})");
        if (cups.Count < 4) yield break;
        Note($"AI robot at ({Where().x:F2}, {Where().y:F2}); central goal '{central.name}' at ({central.stackAnchor.position.x:F2}, {central.stackAnchor.position.z:F2}), other goal '{other.name}' at ({other.stackAnchor.position.x:F2}, {other.stackAnchor.position.z:F2}); " +
             $"a goal's side is {goalSide:F2} from its middle; cups {string.Join(", ", cups.Take(4).Select(c => c.piece.name))}; it raises its lift {scorer.raiseAt} from a goal and drops from {scorer.dropHeight} above");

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
            $"...on its stack: {first.restsOff:F2} units from the stack's axis and {first.restsAbove:F2} above the place the goal gave it");
        Claim(first.towerMoved < Undisturbed, $"...without disturbing what was already there (the piece under it moved {first.towerMoved:F3} units)");
        Claim(first.startedFrom < standBack && first.furthest > standBack - Near,
            $"it was asked {first.startedFrom:F2} units from the goal — nearer than the {standBack} it stands back to — and drove OUT to {first.furthest:F2} before coming in");
        Claim(first.heldByAtRaise == "its scoring intake" && first.floorMotor == 0f,
            $"the cup was handed to the scoring intake before the lift moved, and without the floor intake's motor being run (in {first.heldByAtRaise} then; floor intake's motor at most {first.floorMotor:F0})");
        Claim(Mathf.Abs(first.raisedAt - scorer.raiseAt) < 0.4f && first.loweredAt > scorer.raiseAt - 0.4f,
            $"the lift went up standing back from the goal and came down only once clear of it again (wheels {first.raisedAt:F2} units away when it first moved, {first.loweredAt:F2} when it first came back; it is told {scorer.raiseAt})");
        Claim(first.rollingAsLiftRose < 0.75f,
            $"...and it went up with the robot standing, not on the way in (rolling at no more than {first.rollingAsLiftRose:F2} units/s at any moment the lift was rising)");
        Claim(first.yawUp < 45f && first.tiltUp < 3f && first.speedUp < scorer.rollSpeed * 1.25f,
            $"with the lift up it never turned hard, leaned or hurried (at most {first.yawUp:F0} degrees/s, {first.tiltUp:F1} degrees off level and {first.speedUp:F2} units/s; it is told to roll at {scorer.rollSpeed})");
        Claim(first.letGo && first.hungOff < scorer.dropWithin && Mathf.Abs(first.hungAbove - scorer.dropHeight) < 0.2f && first.plumb < 5f && first.pieceSpeed < driver.stoppedBelow,
            $"it let go with the cup hanging {first.hungOff:F2} units from the stack's axis, {first.hungAbove:F2} above its place (told {scorer.dropHeight}), {first.plumb:F1} degrees off plumb and moving at {first.pieceSpeed:F2} units/s");
        Claim(first.reversedIn == "Dropping",
            $"the scoring intake was run backwards while it was dropping and at no other time (in: {(first.reversedIn.Length > 0 ? first.reversedIn : "no step")})");
        Claim(first.bodyNearest > goalSide + Clear,
            $"its body never touched the goal: the nearest it came to the stack's axis was {first.bodyNearest:F2} units, and the goal's side is {goalSide:F2} from it");
        Claim(AtRest(first) && first.endsFrom > scorer.raiseAt - 0.4f,
            $"it ends stowed and still, clear of the goal ({Rest(first)}, {first.endsFrom:F2} units away)");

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
            $"a second cup goes on top of the first ({Outcome(second)}; {second.restsOff:F2} from the axis, {second.restsAbove:F2} above its place)");
        Claim(second.startedFrom > standBack && second.turnedDown > 120f && second.yawUp < 45f,
            $"...from {second.startedFrom:F2} units away: it turned its tail to the goal with its lift DOWN ({second.turnedDown:F0} degrees in all), and not with it up (at most {second.yawUp:F0} degrees/s)");
        Claim(second.hung.y - first.hung.y > 0.6f && second.hung.y - first.hung.y < 1.1f && Mathf.Abs(second.hungAbove - scorer.dropHeight) < 0.2f,
            $"...and let go one cup higher than the first time ({second.hung.y - first.hung.y:F2} units higher, {second.hungAbove:F2} above its new place)");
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
        var resumed = new Run();
        foreach (object _ in Score("sent again with the cup already in its scoring intake", cup, other, resumed)) yield return null;
        Claim(resumed.ended == AiScore.ScoreState.Scored && resumed.after == resumed.before + 1 && resumed.seated && resumed.restsOff < OnAxis && Mathf.Abs(resumed.restsAbove) < InPlace,
            $"sent again, with the cup already in its scoring intake, it scores it on that goal ({Outcome(resumed)}; {resumed.restsOff:F2} from the axis, {resumed.restsAbove:F2} above its place)");
        Claim(Mathf.Abs(resumed.hungAbove - scorer.dropHeight) < 0.2f && Mathf.Abs(resumed.liftAtDrop - first.liftAtDrop) > 0.05f,
            $"...from the same height above ITS place, which on this goal is a different height of lift ({resumed.hungAbove:F2} above; lift at {resumed.liftAtDrop:F2}, against {first.liftAtDrop:F2} on the central goal)");
        Claim(resumed.towerMoved < Undisturbed && resumed.bodyNearest > goalSide + Clear && AtRest(resumed),
            $"...touching neither the stack ({resumed.towerMoved:F3} units) nor the goal (body {resumed.bodyNearest:F2} from the axis), and ends stowed ({Rest(resumed)})");

        // --- Through the fixture ------------------------------------------------------------------
        Stand(cups[3], new Vector2(-8f, 8f));
        foreach (object _ in Hold(1.5f)) yield return null;
        cup = cups[3].piece;
        AiRobotSpawner spawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        Transform target = new GameObject("Drive Target (session)").transform;
        var dropOff = new Vector2(-8f, 0f);
        target.position = new Vector3(dropOff.x, 0f, dropOff.y);
        var sent = new Run();
        foreach (object _ in Score("the fixture's cup", cup, other, sent, () =>
                 {
                     var so = new SerializedObject(spawner);
                     so.FindProperty("pickUp").objectReferenceValue = cup;
                     so.FindProperty("scoreOn").objectReferenceValue = other;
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

        // --- THE CONTROLS, one cup through all three ------------------------------------------------
        // Taken back off the goal it was just put on, and stood on open floor.
        Stand(cups[3], new Vector2(-8f, 8f));
        foreach (object _ in Hold(1.5f)) yield return null;
        foreach (object _ in Fetch(cup, g => got = g)) yield return null;
        Claim(got, $"for the controls, the AI robot fetches cup '{cup.name}' again (carried by {Carrier(cup)})");
        if (!got) yield break;

        // Nobody could hang a cup this near the middle of a goal. And while it is on its way there,
        // the top cup is taken off the goal: the place it is going for is one cup lower than it was
        // when it was asked.
        float within = scorer.dropWithin;
        scorer.dropWithin = 0.001f;
        var offTarget = new Run();
        foreach (object _ in Score("control: a tolerance nobody could meet", cup, central, offTarget,
                     null, () => scorer.State == AiScore.ScoreState.Approaching, () => Stand(cups[1], new Vector2(-14f, -6f)))) yield return null;
        scorer.dropWithin = within;
        Claim(offTarget.ended == AiScore.ScoreState.Failed && offTarget.why == AiScore.Failure.OffTarget && !offTarget.letGo && offTarget.reversedIn == "" &&
              offTarget.carriedBy == "its scoring intake" && offTarget.after == offTarget.before - 1,
            $"CONTROL: allowed only 0.001 units off the middle of the goal, it backs in and does NOT let go ({Outcome(offTarget)}; scoring intake ran backwards in: {(offTarget.reversedIn.Length > 0 ? offTarget.reversedIn : "no step")})");
        Claim(Mathf.Abs(offTarget.liftPeak - second.liftAtDrop) < 0.04f && offTarget.liftPeak < second.liftAtDrop + 0.07f,
            $"...and with the top cup taken off the goal while it was on its way, it raised its lift for the stack as it FOUND it " +
            $"(lift to {offTarget.liftPeak:F2} of its travel; {second.liftAtDrop:F2} was right for a stack that tall, and one cup taller needs about {second.liftAtDrop + 0.14f:F2})");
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

        // A goal that will not catch. Everything already on it stays held; nothing new is taken.
        float wide = central.captureRadius, narrow = central.seatedCaptureRadius;
        central.captureRadius = 0f;
        central.seatedCaptureRadius = 0f;
        var missed = new Run();
        // The cup is taken away as the robot pulls clear. Left lying, it can roll under the robot's
        // tail, and the lift coming down on it ends the run as Stuck instead (seen 11-27).
        foreach (object _ in Score("control: a goal that will not catch", cup, central, missed,
                     null, () => scorer.State == AiScore.ScoreState.Leaving, () => Stand(cups[3], new Vector2(-12f, 14f)))) yield return null;
        Claim(missed.ended == AiScore.ScoreState.Failed && missed.why == AiScore.Failure.Missed && missed.after == missed.before && !missed.seated,
            $"CONTROL: with a goal that will not catch, the same score is reported as a MISS ({Outcome(missed)})");
        Claim(missed.letGo && missed.hungOff < scorer.dropWithin && Mathf.Abs(missed.hungAbove - scorer.dropHeight) < 0.2f && missed.reversedIn == "Dropping" && missed.carriedBy == "nothing",
            $"CONTROL: ...though the robot did everything it does when it works: it let go {missed.hungOff:F2} units from the axis and {missed.hungAbove:F2} above the place");
        Claim(AtRest(missed) && missed.endsFrom > scorer.raiseAt - 0.4f,
            $"CONTROL: ...and a miss leaves it stowed and clear of the goal ({Rest(missed)}, {missed.endsFrom:F2} units away)");
        // The cup out of the way before the goal can catch again.
        Stand(cups[3], new Vector2(-12f, 14f));
        foreach (object _ in Hold(0.5f)) yield return null;
        central.captureRadius = wide;
        central.seatedCaptureRadius = narrow;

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
