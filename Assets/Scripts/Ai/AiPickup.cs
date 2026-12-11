using UnityEngine;

// Picks one piece up off the floor: PickUp(piece), and the robot goes to it and takes it.
//
// The first of the task controllers in Layer 3 of Docs/Autonomous-Opponents.md. A route gets a robot
// NEAR a cup, within half a unit and pointing roughly the right way; an intake needs the cup IN ITS
// MOUTH, a box under the front of the robot not two units wide. This is what closes that gap, in
// two moves, both of them AiDriver's:
//
//   1. APPROACH. DriveTo the piece with a stopShort, so the robot arrives standing back from it
//      with a few units of clear floor to line up in. Roughly facing it and no better: a route
//      that turns a corner inside those last units leaves it 20 to 30 degrees off.
//   2. CLOSE. Start the intake, and Reach: roll slowly forward, steering the middle of the mouth
//      at the piece, re-aimed every physics step at where the piece is NOW. A robot that arrived
//      pointing off the piece turns onto it here, before it rolls.
//
// PickUp(piece, along) comes in travelling `along` instead of from wherever the route happens to:
// it first drives to a spot that far back from the piece on that line, and approaches from there.
// Which end of a lying piece is the far one decides which way up it lands on a goal (slice 3a's flip
// map), so the goal task picks the end (AiGoalTask).
//
// IT IS DONE WHEN THE INTAKE SAYS SO, not when a timer runs out or the robot gets somewhere: the
// state becomes Holding the step IntakePull.IsCarrying reports the piece. The mouth reaching where
// the piece is with nothing in it is a miss, and so is running out of time.
//
// It moves the robot only through AiDriver, and works the intake only through its motor
// (MotorActuator.SetInput) — the button a player would hold. It grabs nothing itself: the capture
// is IntakePull's, exactly as it is for a player.
//
// Every AI robot has one (AiRobot.MakeAi adds it). It runs before AiDriver each physics step, so
// the reach it asks for is the one that step drives.
//
// NOT HERE: trying again after a miss, and choosing which piece to go for, are the goal task's
// (AiGoalTask). Whatever else is lying in the last few units gets driven through (and grabbed too,
// if the intake has room — a pickup that fills its intake that way and so cannot take its own piece
// reports a plain miss).
[DefaultExecutionOrder(-20)]
[DisallowMultipleComponent]
public class AiPickup : MonoBehaviour
{
    public enum PickupState
    {
        Idle,
        Approaching,    // driving to where it lines up on the piece
        Closing,        // intake running, rolling onto the piece
        Holding,        // the intake has it
        Failed,         // it does not have it, and has stopped trying: see Why
    }
    // State is how the last PickUp ENDED. It is not watched afterwards: a cup that is handed on to
    // another intake, or put down, leaves this saying Holding. For "does it have it now", ask the
    // intake (IntakePull.IsCarrying).

    public enum Failure
    {
        None,
        NoIntake,       // this robot has no intake that can pick up off the floor
        NotAPiece,      // asked to pick up something that is not a loose game piece
        Full,           // the intake had no room when it was asked
        NoRoute,        // there is no way to the piece
        Stuck,          // it stuck on the way to the piece, and could not get itself free
        Missed,         // the mouth got to where the piece is, or ran out of time, with nothing in it
        Taken,          // another intake has it
        Gone,           // the piece no longer exists
    }

    [Tooltip("The intake that picks up off the floor. Empty = found when first needed: the intake " +
             "whose mouth is lowest.")]
    public IntakePull intake;

    [Header("Approach")]
    [Tooltip("How much clear floor the robot leaves between the mouth of its intake and the piece " +
             "when it stops to line up, in units. Enough to finish turning towards the piece before " +
             "it gets there.")]
    public float lineUp = 3f;
    [Tooltip("If the piece is knocked this far from where it was while the robot is still on its " +
             "way, the robot plans its way to it again. Units.")]
    public float retargetWhenMoved = 1f;
    [Tooltip("Coming in along a given line (PickUp(piece, along)): how much further back than where it " +
             "lines up the robot goes first, in units. The stretch it then drives along the line, so " +
             "it arrives pointing down it.")]
    public float alongRun = 2f;

    [Header("Closing")]
    [Tooltip("How fast the robot rolls onto the piece, in units/s. Slow: the piece has to be in the " +
             "mouth for a physics step to be grabbed, and a robot that arrives fast knocks it away first.")]
    public float closingSpeed = 3f;
    [Tooltip("How long it keeps trying to close on the piece before it gives up, in seconds.")]
    public float closingSeconds = 6f;

    public PickupState State { get; private set; } = PickupState.Idle;
    public Failure Why { get; private set; } = Failure.None;

    // The piece it is going for, or holding.
    public Rigidbody Target { get; private set; }

    // The line it is coming in along, on the floor (zero: any way), and whether it is still on its
    // way to the spot back along that line.
    public Vector2 Along { get; private set; }
    private bool staging;

    private AiDriver driver;
    private Vector3 plannedFor;     // where the piece was when the way to it was planned
    private float closingSince;

    void Awake() => driver = GetComponent<AiDriver>();

    // A pickup switched off part-way must not leave the intake running or the robot rolling.
    void OnDisable()
    {
        if (State == PickupState.Approaching || State == PickupState.Closing) Cancel();
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Go and pick `piece` up. False, and State Failed, if there is no point setting off: see Why.
    public bool PickUp(Rigidbody piece) => PickUp(piece, Vector2.zero);

    // The same, coming in travelling `along` (a direction on the floor; zero: from wherever the route
    // comes). See the header.
    public bool PickUp(Rigidbody piece, Vector2 along)
    {
        if (State == PickupState.Approaching || State == PickupState.Closing) Cancel();
        Target = piece;
        Why = Failure.None;
        Along = along.sqrMagnitude > 1e-6f ? along.normalized : Vector2.zero;

        if (driver == null) driver = GetComponent<AiDriver>();
        if (intake == null) intake = FloorIntake(gameObject);
        if (driver == null || intake == null || intake.intakeMotor == null) return Fail(Failure.NoIntake);
        if (piece == null || !GamePiece.IsPiece(piece.gameObject)) return Fail(Failure.NotAPiece);

        IntakePull carrier = IntakePull.CarrierOf(piece);
        if (carrier == intake) { State = PickupState.Holding; return true; }
        if (carrier != null) return Fail(Failure.Taken);
        if (intake.HeldCount >= intake.maxHeld) return Fail(Failure.Full);

        return Approach();
    }

    // Stop going for the piece: the intake off, the robot braked. Anything already picked up stays
    // picked up — an intake keeps what it has when its motor stops.
    public void Cancel()
    {
        if (State == PickupState.Approaching || State == PickupState.Closing) Finish(PickupState.Idle);
    }

    // The intake on `robot` that can pick up off the floor: the one whose mouth is lowest. A robot
    // that gathers at the floor and scores from higher up has two, and it is the floor one a cup
    // standing on the field can reach. Null if the robot has none.
    public static IntakePull FloorIntake(GameObject robot)
    {
        IntakePull lowest = null;
        foreach (IntakePull candidate in robot.GetComponentsInChildren<IntakePull>())
            if (lowest == null || candidate.MouthCentre.y < lowest.MouthCentre.y) lowest = candidate;
        return lowest;
    }

    // Where a loose piece is. NOT its transform: the field's pieces keep the CAD origin as their
    // pivot, 9 to 15 units from where they stand.
    public static Vector3 Where(Rigidbody piece) => piece.worldCenterOfMass;

    // --- The two moves --------------------------------------------------------------------------

    private bool Approach()
    {
        plannedFor = Where(Target);
        staging = Along != Vector2.zero && !OnTheLine(plannedFor);
        bool going = staging ? driver.DriveTo(StagingSpot(plannedFor)) : driver.DriveTo(plannedFor, StandBack);
        if (!going) return Fail(Failure.NoRoute);
        State = PickupState.Approaching;
        return true;
    }

    // Stopping with the MOUTH lineUp short of the piece is stopping with the middle of the wheels
    // that much further back again: by however far ahead of them the mouth is.
    private float StandBack => lineUp + Mathf.Max(driver.BodyPoint(intake.MouthCentre).y, 0f);

    // Already standing far enough back down the line, on it and pointing along it: no need to go
    // round to the spot first.
    private bool OnTheLine(Vector3 piece)
    {
        Vector2 from = driver.Position - new Vector2(piece.x, piece.z);
        float back = -Vector2.Dot(from, Along), across = Mathf.Abs(from.x * Along.y - from.y * Along.x);
        return back >= StandBack && across <= OnLineWithin && Vector2.Dot(driver.Forward, Along) >= OnLineFacing;
    }

    private const float OnLineWithin = 0.75f;   // units across the line that still count as on it
    private static readonly float OnLineFacing = Mathf.Cos(30f * Mathf.Deg2Rad);

    // Where it goes first to come in along Along: alongRun further back down that line than where it
    // would stand back from the piece.
    private Vector3 StagingSpot(Vector3 piece)
    {
        Vector2 at = new Vector2(piece.x, piece.z) - Along * (StandBack + alongRun);
        return new Vector3(at.x, piece.y, at.y);
    }

    void FixedUpdate()
    {
        if (State != PickupState.Approaching && State != PickupState.Closing) return;

        if (Target == null) { Fail(Failure.Gone); return; }
        IntakePull carrier = IntakePull.CarrierOf(Target);
        if (carrier == intake) { Finish(PickupState.Holding); return; }
        if (carrier != null) { Fail(Failure.Taken); return; }

        if (State == PickupState.Approaching)
        {
            if (driver.State == AiDriver.DriveState.NoRoute) { Fail(Failure.NoRoute); return; }
            if (driver.State == AiDriver.DriveState.Stuck) { Fail(Failure.Stuck); return; }
            if ((Where(Target) - plannedFor).magnitude > retargetWhenMoved) { Approach(); return; }
            if (driver.State != AiDriver.DriveState.Arrived) return;
            // At the spot back down the line: now the short run up it, to stand back from the piece.
            if (staging)
            {
                staging = false;
                if (!driver.DriveTo(plannedFor, StandBack)) Fail(Failure.NoRoute);
                return;
            }

            State = PickupState.Closing;
            closingSince = Time.time;
            // Forward on the motor is "grab", unless the intake was built the other way round.
            intake.intakeMotor.SetInput(intake.reverseDirection ? -1f : 1f);
        }

        // The mouth is level with the piece and has not got it, or this has gone on long enough.
        bool there = driver.Reaching && driver.State == AiDriver.DriveState.Arrived;
        if (there || Time.time - closingSince > closingSeconds)
        {
            Fail(Failure.Missed);
            return;
        }
        driver.Reach(driver.BodyPoint(intake.MouthCentre), Where(Target), closingSpeed);
    }

    // The one way a pickup that is under way ends, however it ends: the intake off, the robot braked.
    private void Finish(PickupState state)
    {
        if (State == PickupState.Closing) intake.intakeMotor.SetInput(0f);
        if (driver != null) driver.Stop();
        State = state;
    }

    private bool Fail(Failure why)
    {
        if (State == PickupState.Approaching || State == PickupState.Closing) Finish(PickupState.Failed);
        State = PickupState.Failed;
        Why = why;
        return false;
    }

    // --- Seeing it ------------------------------------------------------------------------------

    void OnDrawGizmosSelected()
    {
        if (Target == null || State == PickupState.Idle) return;
        Gizmos.color = State == PickupState.Holding ? Color.green : State == PickupState.Failed ? Color.red : Color.yellow;
        Gizmos.DrawWireSphere(State == PickupState.Holding && intake != null ? intake.CarriedCenter(Target) : Where(Target), 0.6f);
    }
}
