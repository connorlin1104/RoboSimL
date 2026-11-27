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

// A REAL Play session, headless: the test AI robot is told to pick up a cup on the lite field, and
// slice 1c of Docs/Autonomous-Opponents.md is checked on whether its intake ends up holding it.
//
// AiNavigationValidation checks the arithmetic of the reach in edit mode. This is the half that
// cannot be argued: a real v3, whose intake mouth is a box under its nose not two units wide, on a
// cup that falls over when it is touched.
//
//   - the cup where the field has it, with a pin standing on it, the far side of the central goal
//     from where the robot spawns: it goes round, lines up, and its floor intake takes the cup;
//   - it carries the cup across the field, and the cup is still aboard at the other end;
//   - the cup stood behind it: it turns round and takes it;
//   - the cup knocked over, across the field, asked for through the test fixture: the spawner sends
//     the robot for it, and then on to its Drive Target with it;
//   - the cup moved while the robot is on its way: it goes to where the cup is now; and nudged
//     aside as the robot closes on it: the mouth follows it;
//   - called off part-way, beaten to the cup by the player's robot, or the cup gone altogether: it
//     stops where it is, with the intake off, and says which;
//   - all the while the player's robot, which nobody is driving, does not move.
//
// "Holding" is never taken from AiPickup's own word. Every claim that the robot has the cup is
// IntakePull.CarrierOf(cup) read here — the registry the intakes themselves keep.
//
// And the reach on its own, asked of the driver directly with a point of the robot that is nowhere
// near its middle: the pickup cannot tell whether the driver brings the MOUTH to the cup or just
// the robot, because this robot's mouth is a tenth of a unit off its centre line and the intake
// has the cup before the reach is over.
//
// And then THE CONTROL: the same pickup with the intake made deaf to its motor. The robot drives
// onto the cup exactly as before, nothing takes it, and AiPickup reports a miss. If it ever
// reported Holding there, Holding above would be something it says wherever it ends up.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit — see HeadlessPlaySession, which is the harness under it:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPickupSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, plus anything logged along the way
//         [-aiPickupTrace]        and where the cup was from the mouth, ten times a second, on every pickup
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never
// saved. It MOVES THE CUP between runs (stands it somewhere, lays it on its side): that is the test
// arranging the field, and nothing the AI does.
[InitializeOnLoad]
public static class AiPickupSessionValidation
{
    private const string Name = "AiPickupSessionValidation";
    private const string Prefix = Name + ".";
    private const string ModelKey = Prefix + "Model";
    private const string HadModelKey = Prefix + "HadModel";
    private const string TraceKey = Prefix + "Trace";

    private const float FetchSeconds = 20f; // game time a pickup is given before it counts as not having happened
    private const float TripSeconds = 20f;  // ...and a drive
    private const float Near = 0.8f;        // units from the point it was sent to that count as having got there
    private const float Shoved = 1f;        // units a cup may be pushed before it is taken and still have been taken where it stood
    private const float LinedUp = 0.5f;     // units to one side of the middle of the mouth the cup may meet the robot
    private const float OffLine = 10f;      // degrees off the cup the robot has to arrive for the reach to have had turning to do
    private const float Seated = 0.15f;     // units from one of the intake's slots that count as riding in it
    private const float Touched = 0.03f;    // units a cup has to move to count as having been touched

    static AiPickupSessionValidation() => Register(Name, Session, Restore, 480);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        SessionState.SetBool(TraceKey, Environment.GetCommandLineArgs().Contains("-aiPickupTrace"));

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

    private static RobotMotorController ai;
    private static ArticulationBody root;
    private static AiDriver driver;
    private static AiPickup picker;
    private static IntakePull ground;   // the intake on the motor this robot calls GroundIntake
    private static float grab;          // the motor input that runs it inwards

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
    // ...and how fast it is rolling forwards: turning swings the middle of the wheels sideways too.
    private static float ForwardSpeed() => Vector2.Dot(Flat(root.GetPointVelocity(Middle())), Facing());

    // A point of the world from the middle of the robot's wheels: (to its right, ahead of it).
    private static Vector2 FromRobot(Vector3 world)
    {
        Vector2 forward = Facing(), to = Flat(world) - Where();
        return new Vector2(Vector2.Dot(to, new Vector2(forward.y, -forward.x)), Vector2.Dot(to, forward));
    }

    // The middle of the floor intake's mouth, from its trigger box.
    private static Vector3 Mouth()
    {
        var box = ground.GetComponent<BoxCollider>();
        return ground.transform.TransformPoint(box.center);
    }

    // How wide the mouth is across the robot: its box, measured along the robot's own right.
    private static float MouthWidth()
    {
        var box = ground.GetComponent<BoxCollider>();
        Vector3 f = ai.DriveForwardWorld, right = new Vector3(f.z, 0f, -f.x).normalized;
        Vector3 size = Vector3.Scale(box.size, ground.transform.lossyScale);
        Transform t = ground.transform;
        return Mathf.Abs(Vector3.Dot(t.right, right)) * size.x + Mathf.Abs(Vector3.Dot(t.up, right)) * size.y + Mathf.Abs(Vector3.Dot(t.forward, right)) * size.z;
    }

    // Where a piece is: where its intake is carrying it, or else its own centre of mass. Never its
    // transform, which on the field's pieces is 9 to 15 units from the piece.
    private static Vector3 At(Rigidbody piece)
    {
        IntakePull carrier = IntakePull.CarrierOf(piece);
        return carrier != null ? carrier.CarriedCenter(piece) : piece.worldCenterOfMass;
    }

    // How far a carried piece is from the nearest of its intake's slots.
    private static float FromItsSlot(Rigidbody piece)
    {
        IntakePull carrier = IntakePull.CarrierOf(piece);
        if (carrier == null) return float.PositiveInfinity;
        Vector3 at = carrier.CarriedCenter(piece);
        return carrier.slotAnchors.Where(s => s != null).Min(s => (s.position - at).magnitude);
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

    // --- Arranging the field --------------------------------------------------------------------

    // Puts a loose piece somewhere, at rest: its centre of mass at `at` on the floor and `height`
    // up, turned to `rotation`. By its centre of mass, because its transform is nowhere near it.
    private static void Put(Rigidbody piece, Vector2 at, float height, Quaternion rotation)
    {
        piece.linearVelocity = Vector3.zero;
        piece.angularVelocity = Vector3.zero;
        piece.rotation = rotation;
        piece.transform.rotation = rotation;
        Physics.SyncTransforms();
        piece.position += new Vector3(at.x, height, at.y) - piece.worldCenterOfMass;
        piece.transform.position = piece.position;
        Physics.SyncTransforms();
    }

    // Has the robot's floor intake let go of everything, the way a player would: run it backwards.
    private static IEnumerable LetGo()
    {
        Doing = "letting go";
        ground.intakeMotor.SetInput(-grab);
        float until = Time.time + 3f;
        while (ground.HeldCount > 0 && Time.time < until) yield return null;
        foreach (object _ in Hold(0.5f)) yield return null;
        ground.intakeMotor.SetInput(0f);
        foreach (object _ in Hold(1f)) yield return null;
    }

    private static IEnumerable DriveTo(Vector2 to)
    {
        driver.DriveTo(new Vector3(to.x, 0f, to.y));
        float started = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - started < TripSeconds) yield return null;
        if (driver.State == AiDriver.DriveState.Driving) driver.Stop();
        foreach (object _ in Hold(Rest)) yield return null;
    }

    // --- One pickup -----------------------------------------------------------------------------

    // What one PickUp did, measured by this file and not by the pickup.
    private sealed class Fetched
    {
        public bool setOff;             // the pickup was under way once it had been asked for
        public AiPickup.PickupState ended;
        public AiPickup.Failure why;
        public float seconds;
        public IntakePull carrier;      // which intake has the piece at the end, by the intakes' own registry
        public float offLine = float.NaN;   // degrees off the piece the robot was pointing when it began to close
        public float rangeAtClose = float.NaN; // ...and how far its mouth was from the piece
        public float turned;            // degrees its heading changed between being asked and the end
        public float sideAtTouch = float.NaN; // how far to one side of the middle of the mouth the piece was when first touched
        public float shoved;            // how far the piece was moved before it was taken
        public float intakeOnTheWay;    // the most the intake's motor was run before the robot began to close
        public bool intakeRanClosing;
        public float intakeAfter;       // ...and what it was left at
        public float speedAtTouch = float.NaN; // how fast the robot was rolling forwards when it first touched the piece
        public float rolledAfter;       // how far it moved in the rest after it was over
        public AiDriver.DriveState driverAtEnd; // the driver the moment the pickup said it was over
        public AiDriver.DriveState driverAfter; // ...and after the rest
    }

    // `send` is what asks for the pickup when it is not this file calling PickUp itself. `midway`
    // is something done to the field once, `midwayAfter` seconds in — or, given no time, the moment
    // the robot begins to close: the piece is taken to be standing wherever that leaves it.
    private static IEnumerable Fetch(string label, Rigidbody piece, Fetched f, Action send = null, Action midway = null, float? midwayAfter = null)
    {
        Doing = label;
        bool trace = SessionState.GetBool(TraceKey, false);
        Vector2 stood = Flat(At(piece));
        Vector2 faced = Facing();
        float started = Time.time;

        if (send == null) picker.PickUp(piece);
        else
        {
            send();
            float until = Time.time + 1f;
            while (picker.State != AiPickup.PickupState.Approaching && picker.State != AiPickup.PickupState.Closing && Time.time < until) yield return null;
        }
        f.setOff = picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing;
        if (trace) Note($"{label}: route {string.Join(" > ", driver.Route.Select(p => $"({p.x:F1}, {p.y:F1})"))}");

        bool closing = false, touched = false;
        float nextTrace = Time.time;
        while ((picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) && Time.time - started < FetchSeconds)
        {
            if (midway != null && (midwayAfter.HasValue ? Time.time - started >= midwayAfter.Value : picker.State == AiPickup.PickupState.Closing))
            {
                midway();
                midway = null;
                stood = Flat(At(piece));
            }
            float input = ground.intakeMotor.CurrentInput * Mathf.Sign(grab);
            Vector2 from = FromRobot(At(piece)), mouth = FromRobot(Mouth());
            if (picker.State == AiPickup.PickupState.Closing)
            {
                if (!closing)
                {
                    closing = true;
                    f.offLine = Mathf.Atan2(from.x - mouth.x, from.y) * Mathf.Rad2Deg;
                    f.rangeAtClose = (from - mouth).magnitude;
                }
                f.intakeRanClosing |= input > 0.5f;
            }
            else f.intakeOnTheWay = Mathf.Max(f.intakeOnTheWay, Mathf.Abs(input));

            if (IntakePull.CarrierOf(piece) == null)
            {
                float moved = (Flat(At(piece)) - stood).magnitude;
                f.shoved = Mathf.Max(f.shoved, moved);
                if (!touched && moved > Touched)
                {
                    touched = true;
                    f.sideAtTouch = from.x - mouth.x;
                    f.speedAtTouch = ForwardSpeed();
                }
            }
            if (trace && closing && Time.time >= nextTrace)
            {
                nextTrace = Time.time + 0.1f;
                AiPurePursuit.Command c = driver.LastCommand;
                Note($"  t {Time.time - started,5:F2}  cup {from.x - mouth.x,5:F2} to the right of the mouth, {from.y - mouth.y,5:F2} ahead of it  " +
                     $"speed {Speed(),4:F2}  throttle {c.throttle,5:F2}  turn {c.turn,5:F2}  intake {input,2:F0}  cup moved {(Flat(At(piece)) - stood).magnitude:F2}");
            }
            yield return null;
        }
        f.ended = picker.State;
        f.why = picker.Why;
        f.driverAtEnd = driver.State;
        f.seconds = Time.time - started;
        f.turned = Vector2.Angle(faced, Facing());
        if (f.ended == AiPickup.PickupState.Approaching || f.ended == AiPickup.PickupState.Closing) picker.Cancel();

        Vector2 endedAt = Where();
        foreach (object _ in Hold(Rest)) yield return null;
        f.rolledAfter = (Where() - endedAt).magnitude;
        f.carrier = IntakePull.CarrierOf(piece);
        f.intakeAfter = Mathf.Abs(ground.intakeMotor.CurrentInput);
        f.driverAfter = driver.State;
        Note($"{label}: {f.ended}/{f.why} in {f.seconds:F1} s; carried by '{(f.carrier != null ? f.carrier.name : "nothing")}'; " +
             $"{f.offLine:F1} degrees off the cup and {f.rangeAtClose:F2} units from it when it began to close, turned {f.turned:F0} in all; cup met the mouth {f.sideAtTouch:F2} off its middle and was shoved {f.shoved:F2}; " +
             $"rolling at {f.speedAtTouch:F1} units/s when it touched it; intake {f.intakeOnTheWay:F0} on the way, {(f.intakeRanClosing ? "ran" : "did NOT run")} closing, {f.intakeAfter:F0} after; rolled {f.rolledAfter:F2} after");
    }

    // What a pickup that was stopped part-way left behind.
    private sealed class CutShort
    {
        public bool wasGoing;           // it was under way, and moving, when it was cut short
        public float hadLeft;           // how far it still had to go then, to where its route ended
        public float rolled;            // ...and how far it went afterwards
        public AiPickup.PickupState state;
        public AiPickup.Failure why;
        public AiDriver.DriveState driver;
        public float speed, intake;

        // Stopped THERE. Standing still with the intake off is not enough: a robot left to finish
        // the drive it was on is doing that too by the time anybody looks, at the far end of it —
        // with a driver that says Arrived, where one that was stopped says Idle.
        public bool Stopped => wasGoing && driver == AiDriver.DriveState.Idle && speed < 0.2f && intake == 0f && rolled < hadLeft * 0.5f;
        public string Detail => $"{(wasGoing ? "it was under way" : "it was NOT under way")} with {hadLeft:F1} units still to go, and rolled {rolled:F2} more; " +
                                $"pickup {state}/{why}, driver {driver}, {speed:F2} units/s, intake motor {intake:F0}";
    }

    // Asks for `piece`, and once the robot is well on its way — rolling at 3 units/s — does `cut`.
    private static IEnumerable Interrupt(string label, Rigidbody piece, Action cut, CutShort c)
    {
        Doing = label;
        picker.PickUp(piece);
        float asked = Time.time;
        while (picker.State == AiPickup.PickupState.Approaching && Speed() < 3f && Time.time - asked < 5f) yield return null;
        c.wasGoing = picker.State == AiPickup.PickupState.Approaching && Speed() >= 3f;
        Vector2 cutAt = Where();
        c.hadLeft = driver.Route.Count > 0 ? (driver.Route[driver.Route.Count - 1] - cutAt).magnitude : 0f;
        cut();
        foreach (object _ in Hold(Rest)) yield return null;
        c.rolled = (Where() - cutAt).magnitude;
        c.state = picker.State;
        c.why = picker.Why;
        c.driver = driver.State;
        c.speed = Speed();
        c.intake = Mathf.Abs(ground.intakeMotor.CurrentInput);
        Note($"{label}: {c.Detail}");
    }

    private static string Outcome(Fetched f) =>
        $"it ended {f.ended}{(f.why != AiPickup.Failure.None ? "/" + f.why : "")} in {f.seconds:F1} s, the cup carried by {(f.carrier != null ? "'" + f.carrier.name + "'" : "nothing")}";

    // --- The session ----------------------------------------------------------------------------

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        picker = ai != null ? ai.GetComponentInParent<AiPickup>() : null;
        Claim(robots.Length == 2 && ai != null && player != null && driver != null && picker != null,
            $"two robots are on the field, the player's and an AI one with a driver and a pickup (found {robots.Length})");
        if (driver == null || player == null || picker == null) yield break;
        root = ai.GetComponent<ArticulationBody>();
        GameObject robot = driver.gameObject;

        // Its floor intake, found here by the name its builder gave the motor — not by asking AiPickup.
        RobotMechanisms.Mechanism mechanism = robot.GetComponentInChildren<RobotMechanisms>().mechanisms.FirstOrDefault(m => m.displayName == "GroundIntake");
        ground = mechanism != null ? robot.GetComponentsInChildren<IntakePull>().FirstOrDefault(i => i.intakeMotor == mechanism.motor) : null;
        Claim(ground != null, "the AI robot has an intake on its GroundIntake motor");
        if (ground == null) yield break;
        grab = ground.reverseDirection ? -1f : 1f;
        Claim(picker.State == AiPickup.PickupState.Idle && ground.HeldCount == 0 && ground.intakeMotor.CurrentInput == 0f,
            $"before it is asked for anything the pickup is idle, the intake empty and its motor off ({picker.State}, holding {ground.HeldCount}, motor {ground.intakeMotor.CurrentInput:F0})");

        var playerWas = new Snapshot(player);
        Vector2 spawnedAt = Where();
        float floor = SolidBounds(robot).min.y;

        // The cup standing on the floor nearest the middle of the field, and whatever stands on it.
        Vector2 centre = Flat(FieldCentre());
        Rigidbody cup = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(r => !r.isKinematic && r.name.StartsWith("Cup", StringComparison.Ordinal) && SolidBounds(r.gameObject).min.y < floor + 0.3f)
            .OrderBy(r => (Flat(r.worldCenterOfMass) - centre).sqrMagnitude).FirstOrDefault();
        Claim(cup != null, "there is a cup standing on the floor to pick up");
        if (cup == null) yield break;
        Vector2 home = Flat(cup.worldCenterOfMass);
        float cupHeight = cup.worldCenterOfMass.y;
        Quaternion standing = cup.rotation;
        Rigidbody rider = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .FirstOrDefault(r => r != cup && GamePiece.IsPiece(r.gameObject) && (Flat(r.worldCenterOfMass) - home).magnitude < 0.5f);
        GoalStackMagnet central = Object.FindObjectsByType<GoalStackMagnet>(FindObjectsSortMode.None)
            .OrderBy(g => (Flat(SolidBounds(g.gameObject).center) - centre).sqrMagnitude).First();
        Vector2 post = Flat(SolidBounds(central.gameObject).center);
        Vector2 mouthAt = FromRobot(Mouth());
        float mouthWide = MouthWidth();
        Note($"AI robot at ({spawnedAt.x:F2}, {spawnedAt.y:F2}); floor intake '{ground.name}', mouth {mouthAt.x:F2} to the right of the middle of its wheels and {mouthAt.y:F2} ahead, {mouthWide:F2} wide; " +
             $"cup '{cup.name}' at ({home.x:F2}, {home.y:F2}){(rider != null ? $" with '{rider.name}' standing on it" : "")}; central goal at ({post.x:F2}, {post.y:F2})");
        // The straight line from the robot to the cup has to have the goal on it, or the first run
        // is not the run it says it is.
        float goalOffLine = Mathf.Abs(Vector2.Dot(post - spawnedAt, new Vector2((home - spawnedAt).normalized.y, -(home - spawnedAt).normalized.x)));
        Claim(goalOffLine < 2f && Vector2.Dot(post - spawnedAt, home - spawnedAt) > 0f && (post - spawnedAt).magnitude < (home - spawnedAt).magnitude,
            $"the central goal stands between the AI robot and the cup ({goalOffLine:F2} units off the straight line between them)");

        // --- The cup where the field has it ---------------------------------------------------
        var first = new Fetched();
        foreach (object _ in Fetch("the cup where it stands", cup, first)) yield return null;
        Claim(first.setOff, "asked to pick up the cup, the AI robot sets off for it");
        Claim(first.ended == AiPickup.PickupState.Holding && first.carrier == ground,
            $"...and its floor intake ends up carrying it ({Outcome(first)})");
        Claim(first.intakeOnTheWay == 0f && first.intakeRanClosing && first.intakeAfter == 0f,
            $"...having run the intake only while it closed on the cup (motor at {first.intakeOnTheWay:F0} on the way there, {(first.intakeRanClosing ? "running" : "NOT running")} while closing, at {first.intakeAfter:F0} afterwards)");
        Claim(Mathf.Abs(first.offLine) > OffLine,
            $"...from a stand-off it reached pointing {Mathf.Abs(first.offLine):F0} degrees off the cup, so lining up was left to the reach");
        Claim(Mathf.Abs(first.sideAtTouch) < LinedUp,
            $"...which had the cup meet the robot {Mathf.Abs(first.sideAtTouch):F2} units from the middle of its mouth (the mouth is {mouthWide:F2} wide)");
        Claim(first.shoved < Shoved, $"...and took it where it stood (the cup was pushed {first.shoved:F2} units before the intake had it)");
        Claim(first.speedAtTouch > 0.5f && first.speedAtTouch < picker.closingSpeed * 1.15f,
            $"...rolling onto it at {first.speedAtTouch:F1} units/s (it is told to keep to {picker.closingSpeed})");
        Claim(first.driverAtEnd == AiDriver.DriveState.Idle && first.driverAfter == AiDriver.DriveState.Idle && first.rolledAfter < 0.6f,
            $"...and stops the moment it has it (driver {first.driverAtEnd} then, {first.driverAfter} after; it rolled {first.rolledAfter:F2} units to a halt)");
        Claim(FromItsSlot(cup) < Seated, $"the cup rides in one of the intake's slots ({FromItsSlot(cup):F2} units from the nearest)");
        Claim(picker.PickUp(cup) && picker.State == AiPickup.PickupState.Holding && driver.State != AiDriver.DriveState.Driving,
            $"asked for the cup it is already holding, it says so and goes nowhere ({picker.State}, driver {driver.State})");

        // --- Carrying it ----------------------------------------------------------------------
        Doing = "carrying the cup";
        Vector2 a = new Vector2(-8f, 1f);
        foreach (object _ in DriveTo(a)) yield return null;
        float carried = (Flat(At(cup)) - home).magnitude;
        Claim((Where() - a).magnitude < Near && IntakePull.CarrierOf(cup) == ground && FromItsSlot(cup) < Seated,
            $"driven across the field, it arrives with the cup still aboard ({(Where() - a).magnitude:F2} units from the point, " +
            $"cup carried by {(IntakePull.CarrierOf(cup) != null ? "'" + IntakePull.CarrierOf(cup).name + "'" : "nothing")}, {FromItsSlot(cup):F2} from its slot, {carried:F1} units from where it stood)");

        // --- Behind it ------------------------------------------------------------------------
        foreach (object _ in LetGo()) yield return null;
        Claim(IntakePull.CarrierOf(cup) == null && ground.HeldCount == 0,
            $"run backwards, the intake lets go of everything (holding {ground.HeldCount})");
        Vector2 forward = Facing(), right = new Vector2(forward.y, -forward.x);
        Put(cup, Where() - forward * 3.6f + right * 0.5f, cupHeight, standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        var behind = new Fetched();
        foreach (object _ in Fetch("the cup behind it", cup, behind)) yield return null;
        Claim(behind.ended == AiPickup.PickupState.Holding && behind.carrier == ground,
            $"with the cup stood 3.6 units behind it, it picks it up ({Outcome(behind)})");
        Claim(behind.turned > 120f && behind.shoved < Shoved,
            $"...by turning round for it ({behind.turned:F0} degrees), without knocking it away first (pushed {behind.shoved:F2} units)");

        // --- Knocked over, across the field, through the fixture ---------------------------------
        foreach (object _ in LetGo()) yield return null;
        Vector2 fallen = new Vector2(-6f, 12f), dropOff = new Vector2(9f, 0f);
        Put(cup, fallen, floor + 0.5f, Quaternion.AngleAxis(90f, Vector3.right) * standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        Bounds lying = SolidBounds(cup.gameObject);
        Claim(lying.size.y < 1f, $"the cup is lying on its side ({lying.size.y:F2} units tall)");
        AiRobotSpawner spawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        Transform target = new GameObject("Drive Target (session)").transform;
        target.position = new Vector3(dropOff.x, 0f, dropOff.y);
        var sent = new Fetched();
        foreach (object _ in Fetch("the fixture's cup", cup, sent, () =>
                 {
                     var so = new SerializedObject(spawner);
                     so.FindProperty("pickUp").objectReferenceValue = cup;
                     so.FindProperty("driveTarget").objectReferenceValue = target;
                     so.ApplyModifiedPropertiesWithoutUndo();
                 })) yield return null;
        Claim(sent.setOff && sent.ended == AiPickup.PickupState.Holding && sent.carrier == ground,
            $"given a cup to fetch, the test AI robot's spawner sends it for the cup, lying on its side across the field ({(sent.setOff ? "it set off" : "it did NOT set off")}; {Outcome(sent)})");
        Doing = "on to the drive target";
        float waited = Time.time;
        while ((Where() - dropOff).magnitude > Near && Time.time - waited < TripSeconds) yield return null;
        foreach (object _ in Hold(Rest)) yield return null;
        Claim((Where() - dropOff).magnitude < Near && IntakePull.CarrierOf(cup) == ground,
            $"...and then on to its Drive Target with it ({(Where() - dropOff).magnitude:F2} units from the target, " +
            $"cup carried by {(IntakePull.CarrierOf(cup) != null ? "'" + IntakePull.CarrierOf(cup).name + "'" : "nothing")})");
        var done = new SerializedObject(spawner);
        done.FindProperty("pickUp").objectReferenceValue = null;
        done.FindProperty("driveTarget").objectReferenceValue = null;
        done.ApplyModifiedPropertiesWithoutUndo();

        // --- Moved while it is on its way -------------------------------------------------------
        foreach (object _ in LetGo()) yield return null;
        Vector2 firstSpot = new Vector2(-8f, 8f), secondSpot = new Vector2(-4f, 14f);
        Put(cup, firstSpot, cupHeight, standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        float standOff = picker.lineUp;
        var moved = new Fetched();
        foreach (object _ in Fetch("the cup moved on the way", cup, moved, null, () => Put(cup, secondSpot, cupHeight, standing), 0.7f)) yield return null;
        Claim(moved.ended == AiPickup.PickupState.Holding && moved.carrier == ground && moved.shoved < Shoved,
            $"with the cup moved {(secondSpot - firstSpot).magnitude:F1} units while the robot is on its way, it picks it up from where it now is ({Outcome(moved)}; pushed {moved.shoved:F2} units)");
        Claim(Mathf.Abs(moved.rangeAtClose - standOff) < 1f,
            $"...having driven to a stand-off from THERE: its mouth was {moved.rangeAtClose:F2} units from the cup when it began to close (it lines up from {standOff})");

        // --- Nudged aside as it closes ------------------------------------------------------
        // Less than it would plan again for, and too late for that anyway: the reach has to follow it.
        foreach (object _ in LetGo()) yield return null;
        Put(cup, firstSpot, cupHeight, standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        const float nudge = 0.9f;
        var nudged = new Fetched();
        foreach (object _ in Fetch("the cup nudged as it closes", cup, nudged, null, () =>
                 {
                     Vector2 f = Facing();
                     Put(cup, Flat(cup.worldCenterOfMass) + new Vector2(f.y, -f.x) * nudge, cupHeight, standing);
                 })) yield return null;
        Claim(nudge < picker.retargetWhenMoved && nudge > mouthWide * 0.4f,
            $"a nudge of {nudge} units is less than the robot plans again for ({picker.retargetWhenMoved}) and most of half its mouth ({mouthWide * 0.5f:F2})");
        Claim(nudged.ended == AiPickup.PickupState.Holding && nudged.carrier == ground && Mathf.Abs(nudged.sideAtTouch) < LinedUp,
            $"with the cup nudged {nudge} units aside as the robot begins to close, the mouth follows it ({Outcome(nudged)}; the cup met the robot {Mathf.Abs(nudged.sideAtTouch):F2} units from the middle of its mouth)");

        // --- Cut short, three ways, each from the same place across the field -------------------
        foreach (object _ in LetGo()) yield return null;
        foreach (object _ in DriveTo(a)) yield return null;
        Put(cup, home, cupHeight, standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        var calledOff = new CutShort();
        foreach (object _ in Interrupt("called off", cup, () => picker.Cancel(), calledOff)) yield return null;
        Claim(calledOff.Stopped && calledOff.state == AiPickup.PickupState.Idle && IntakePull.CarrierOf(cup) == null,
            $"called off on its way to the cup, it stops where it is and stays stopped ({calledOff.Detail})");

        // The player's robot takes the cup first — through its own intake's capture, which is what a
        // player holding the intake button over the cup comes to.
        IntakePull players = player.transform.root.GetComponentsInChildren<IntakePull>().FirstOrDefault(i => i.intakeMotor != null && i.intakeMotor.name == ground.intakeMotor.name);
        Claim(players != null && players != ground, "the player's robot has a floor intake of its own");
        if (players == null) yield break;
        foreach (object _ in DriveTo(a)) yield return null;
        var beaten = new CutShort();
        foreach (object _ in Interrupt("beaten to it", cup, () => players.TryCapture(cup), beaten)) yield return null;
        Claim(beaten.Stopped && beaten.state == AiPickup.PickupState.Failed && beaten.why == AiPickup.Failure.Taken && IntakePull.CarrierOf(cup) == players,
            $"beaten to the cup by the player's robot, it gives up and says the cup was taken ({beaten.Detail})");
        while (players.EjectOneNow()) { }
        foreach (object _ in Hold(1f)) yield return null;

        // A piece that stops existing: one made here for the purpose, since the field's are needed.
        var throwaway = new GameObject("CupThrowaway");
        throwaway.AddComponent<BoxCollider>().size = new Vector3(0.6f, 1.6f, 0.6f);
        throwaway.transform.position = new Vector3(home.x, cupHeight, home.y);
        Rigidbody doomed = throwaway.AddComponent<Rigidbody>();
        foreach (object _ in DriveTo(a)) yield return null;
        var vanished = new CutShort();
        foreach (object _ in Interrupt("the piece vanishes", doomed, () => Object.Destroy(throwaway), vanished)) yield return null;
        Claim(vanished.Stopped && vanished.state == AiPickup.PickupState.Failed && vanished.why == AiPickup.Failure.Gone,
            $"with the piece it is going for gone from the field, it gives up and says so ({vanished.Detail})");

        // --- Once more from where it spawned, and then THE CONTROL ------------------------------
        Put(cup, home, cupHeight, standing);
        foreach (object _ in DriveTo(spawnedAt)) yield return null;
        var again = new Fetched();
        foreach (object _ in Fetch("from its spawn spot again", cup, again)) yield return null;
        Claim(again.ended == AiPickup.PickupState.Holding && again.carrier == ground && again.shoved < Shoved,
            $"sent back to where it spawned, with the cup stood back where the field had it, it picks it up again ({Outcome(again)}; pushed {again.shoved:F2} units)");

        Claim(playerWas.DriveStayedPut(out string detail), $"and through all of it the player's robot does not move ({detail})");

        // The robot away from the cup's spot first, THEN the cup stood back on it.
        foreach (object _ in LetGo()) yield return null;
        foreach (object _ in DriveTo(spawnedAt)) yield return null;
        Put(cup, home, cupHeight, standing);
        foreach (object _ in Hold(1.5f)) yield return null;
        float listensAbove = ground.inputThreshold;
        ground.inputThreshold = 2f; // no input a motor can be given is above this: the intake never runs
        var deaf = new Fetched();
        foreach (object _ in Fetch("control: the intake deaf to its motor", cup, deaf)) yield return null;
        ground.inputThreshold = listensAbove;
        Claim(deaf.ended == AiPickup.PickupState.Failed && deaf.why == AiPickup.Failure.Missed && deaf.carrier == null,
            $"CONTROL: with the intake deaf to its motor, the same pickup takes nothing, and says so ({Outcome(deaf)})");
        Claim(deaf.intakeRanClosing && deaf.shoved > Touched,
            $"CONTROL: ...though the robot did everything it does when it works: the motor was run, and it drove onto the cup (pushed {deaf.shoved:F2} units)");
        Claim(deaf.intakeAfter == 0f && deaf.driverAfter != AiDriver.DriveState.Driving && Speed() < 0.2f,
            $"CONTROL: ...and a miss leaves it stopped with the intake off (driver {deaf.driverAfter}, {Speed():F2} units/s, motor {deaf.intakeAfter:F0})");

        // --- The reach on its own -------------------------------------------------------------
        // A point of the robot 0.8 to the right of the middle of its wheels and 2 ahead, brought over
        // a spot of open floor that starts 5 units ahead of that point and 1.5 to its right.
        foreach (object _ in DriveTo(a)) yield return null;
        Doing = "reaching for a spot on the floor";
        var point = new Vector2(0.8f, 2f);
        Vector2 heading = Facing(), across = new Vector2(heading.y, -heading.x);
        Vector2 spot = Where() + across * (point.x + 1.5f) + heading * (point.y + 5f);
        driver.Reach(point, new Vector3(spot.x, 0f, spot.y), picker.closingSpeed);
        bool reaching = driver.Reaching && driver.State == AiDriver.DriveState.Driving;
        float began = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - began < TripSeconds) yield return null;
        foreach (object _ in Hold(Rest)) yield return null;
        heading = Facing();
        across = new Vector2(heading.y, -heading.x);
        float pointOff = (Where() + across * point.x + heading * point.y - spot).magnitude, middleOff = (Where() - spot).magnitude;
        Claim(reaching && driver.State == AiDriver.DriveState.Arrived && pointOff < 0.4f,
            $"told to bring a point of itself ({point.x} to the right of its wheels, {point.y} ahead) over a spot on the floor, the robot does: " +
            $"driver {driver.State}, that point {pointOff:F2} units from the spot, the middle of its wheels {middleOff:F2}");
    }
}
