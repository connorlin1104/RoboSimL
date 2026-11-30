using System.Collections.Generic;
using UnityEngine;

// Scores what the robot is carrying: ScoreOn(goal), and it takes it to that goal and puts it on.
//
// The second of the task controllers in Layer 3 of Docs/Autonomous-Opponents.md, and written
// against 654V_v3, the one robot the AI drives. That robot gathers at the floor and scores from its
// TAIL: a second intake rides a lift, a wrist turns it to point down, and the stack then hangs
// behind the wheels. So scoring is backing up to a goal. The steps are the ones a player goes
// through with it, in the same order, and each ends on something READ off the robot or the goal,
// never on a clock:
//
//   1. HAND OVER. The scoring intake runs until it has taken what the floor intake picked up.
//   2. APPROACH. AiDriver.DriveTo, to a spot standing well back from the goal.
//   3. LINE UP. AiDriver.Reach, backwards: it turns its tail to the goal and backs up to where it
//      will raise the lift. All the turning is done here, with the lift still DOWN.
//   4. RAISE. Standing still: the wrist to its stop, and the lift up until the piece hangs a set
//      height above the place it will take on the goal.
//   5. BACK IN. Reach again, slowly, steering the hanging piece itself over the goal.
//   6. DROP. The scoring intake runs backwards until it is empty.
//   7. LEAVE, then STOW. Forward until the lift can come down clear of the goal; then the lift
//      down and the wrist back.
//   8. CONFIRM. It has scored when the GOAL says every piece it let go of is in its place — not
//      when the intake is empty. The goal can take its time over that (it gives a piece it has
//      caught 3 s to get there, and this robot delivers a cup upside down, which sits a little
//      high on a pin and is only counted when that time is up), so the robot does not stand under
//      it waiting: it leaves, stows, and asks then.
//
// Whatever goes wrong after the lift has moved — it cannot get lined up, it is called off — it
// still does step 7 before it says how it ended. A robot left with its lift up tips over in the
// first turn it makes.
//
// It moves the robot only through AiDriver, and works the mechanisms only through their motors
// (MotorActuator.SetInput): the buttons a player would hold. It lets go of nothing itself. The
// handing over, the letting go and the catching on the goal are IntakePull's and
// GoalStackMagnet's, exactly as they are for a player.
//
// Every AI robot has one (AiRobot.MakeAi adds it). It runs before AiDriver each physics step.
//
// NOT YET: it does not choose a goal, it does not try again after a miss, and it takes no notice
// of what is standing between it and the goal on its way in backwards.
[DefaultExecutionOrder(-20)]
[DisallowMultipleComponent]
public class AiScore : MonoBehaviour
{
    public enum ScoreState
    {
        Idle,
        HandingOver,    // the scoring intake taking what the floor intake holds
        Approaching,    // driving to where it stands back from the goal
        LiningUp,       // turning its tail to the goal and backing up to where it raises the lift
        Raising,        // wrist to its stop, lift up to the height it drops from
        BackingIn,      // bringing the hanging piece over the goal
        Dropping,       // letting go, and waiting for the goal to have it
        Leaving,        // pulling forward, clear of the goal
        Stowing,        // lift down, wrist back
        Confirming,     // waiting for the goal to say the pieces are in their places
        Scored,         // every piece it let go of is in its place on the goal, and the robot is stowed
        Failed,         // it is not: see Why
    }

    public enum Failure
    {
        None,
        NoMechanism,    // this robot has not got the two intakes, the lift and the wrist this is written for
        NothingHeld,    // neither intake is carrying anything
        NoGoal,         // no goal was given, or it has no place for this piece
        NoRoute,        // there is no way to the goal
        Lost,           // what it was taking there is no longer in its scoring intake
        Stuck,          // one of the steps went on too long, or it stuck on the way to the goal
        OffTarget,      // it backed in, and the piece was not over the goal
        Missed,         // it let go, and the goal does not have the piece in its place
    }

    [Header("The robot's mechanisms (empty = found when first needed)")]
    [Tooltip("The intake that picks up off the floor: the one whose mouth is lowest.")]
    public IntakePull floorIntake;
    [Tooltip("The intake that scores: the one whose mouth is highest. It takes what the floor intake picked up.")]
    public IntakePull scoringIntake;
    [Tooltip("The lift the scoring intake rides.")]
    public CascadeLift lift;
    [Tooltip("The motor that turns the scoring intake to point down at a goal: the nearest one above " +
             "where that intake carries its stack. Forward on it is taken to be the way that points " +
             "the intake down, which is how 654V_v3 is built.")]
    public MotorActuator wrist;

    [Header("Where it stands")]
    [Tooltip("How far the middle of the robot's wheels is from the goal when the lift goes up, and " +
             "again when it comes down, in units. Far enough that the scoring intake swings out and " +
             "comes back clear of the goal and whatever is stacked on it: with its wrist turned, " +
             "654V_v3 reaches 4.0 units behind its wheels, and a goal is 0.7 from its middle to its side.")]
    public float raiseAt = 5.3f;
    [Tooltip("How much further back than that it stops first, in units: the room it turns round in " +
             "and backs up through to get its tail pointing at the goal.")]
    public float lineUpRoom = 2f;
    [Tooltip("How fast it rolls up to the goal and away from it, in units/s. Slow: the lift is up for some of it.")]
    public float rollSpeed = 2f;

    [Header("The drop")]
    [Tooltip("How far above the place it will take on the goal a piece is let go, in units, measured " +
             "between centres. A piece falls 1.1 units before it turns solid again; the goal catches " +
             "it over a wider circle the higher up it is caught; and from this height the scoring " +
             "intake is already above everything on the goal when the robot pulls away.")]
    public float dropHeight = 3.2f;
    [Tooltip("How near that height counts as there, in units.")]
    public float heightWithin = 0.1f;
    [Tooltip("How far short of the middle of the goal the piece is brought to a stop, in units. " +
             "654V_v3's tail meets the goal when the piece is 0.05 short of the middle, and the robot " +
             "is to stop before that, not against it.")]
    public float stopShort = 0.25f;
    [Tooltip("How far from the middle of the goal's stack the piece may hang, in units, and still be " +
             "let go. Further off than this after backing in, it keeps the piece and fails as OffTarget.")]
    public float dropWithin = 0.4f;

    [Header("Giving up")]
    [Tooltip("The longest any one step may take, in seconds, before it gives up as Stuck. The drive " +
             "across the field to the goal is not held to this.")]
    public float stepSeconds = 8f;
    [Tooltip("How much longer than the goal's own limit for a caught piece to reach its place the " +
             "robot waits for the goal's answer, in seconds.")]
    public float seatGrace = 0.5f;

    public ScoreState State { get; private set; } = ScoreState.Idle;
    public Failure Why { get; private set; } = Failure.None;

    // The goal it is scoring on, or last scored on.
    public GoalStackMagnet Goal { get; private set; }

    // True from being asked until it says how it ended.
    public bool Busy => State != ScoreState.Idle && State != ScoreState.Scored && State != ScoreState.Failed;

    // Past the point of being called off: what is left is getting clear, stowing, and the goal's answer.
    private bool Ending => State == ScoreState.Leaving || State == ScoreState.Stowing || State == ScoreState.Confirming;

    private const float LiftGain = 2f;      // lift motor input per unit the piece is short of its height
    private const float LiftDown = 0.02f;   // lift progress that counts as down
    private const float WristWithin = 1f;   // degrees from a stop that count as at it

    private AiDriver driver;
    private MotorActuator liftMotor;
    private readonly List<Rigidbody> pieces = new List<Rigidbody>();   // what the scoring intake holds, bottom first
    private Rigidbody lead;         // the bottom one: the first to go, and the one that is lined up
    private Vector3 seat;           // where it will sit on the goal
    private Vector3 clearOf;        // Leaving: where the robot's nose has to get to
    private float since;            // when the step it is on began
    private float emptiedAt;        // when the last piece was let go
    private ScoreState endAs;       // how it will say it ended, once it has left and stowed
    private Failure endWhy;

    void Awake() => driver = GetComponent<AiDriver>();

    // Switched off part-way, it must not leave a motor running or the robot rolling.
    void OnDisable()
    {
        if (!Busy) return;
        Halt();
        State = ScoreState.Idle;
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Take what the robot is carrying to `goal` and put it on. False, and State Failed, if there is
    // no point setting off (see Why) — and false, with nothing changed, if it is already scoring.
    public bool ScoreOn(GoalStackMagnet goal)
    {
        if (Busy) return false;
        Goal = goal;
        Why = Failure.None;

        if (!FindMechanisms()) return Refuse(Failure.NoMechanism);
        if (goal == null) return Refuse(Failure.NoGoal);

        scoringIntake.HeldPieces(pieces);
        if (pieces.Count == 0) floorIntake.HeldPieces(pieces);
        if (pieces.Count == 0) return Refuse(Failure.NothingHeld);
        if (!goal.TryGetSeat(pieces[0], out seat)) return Refuse(Failure.NoGoal);

        Enter(ScoreState.HandingOver);
        return true;
    }

    // Stop scoring. Whatever it has not let go of, it keeps. If the lift or the wrist has moved it
    // is not over at once: the robot pulls clear of the goal and stows them first, and State says
    // Idle when that is done.
    public void Cancel()
    {
        if (Busy && !Ending) End(ScoreState.Idle, Failure.None);
    }

    // The intake on `robot` that scores: the one whose mouth is highest. Null if the robot has none.
    public static IntakePull ScoringIntake(GameObject robot)
    {
        IntakePull highest = null;
        foreach (IntakePull candidate in robot.GetComponentsInChildren<IntakePull>())
            if (highest == null || candidate.MouthCentre.y > highest.MouthCentre.y) highest = candidate;
        return highest;
    }

    // The motor on the joint that turns `intake` on the end of its lift: the nearest motor above
    // where it carries its stack. (Nothing an intake carries may hang off its own rollers — see
    // IntakePull — and a cascade's bars have no motors of their own, so on the robot this is
    // written for that is the wrist and nothing else.) Null if there is none.
    public static MotorActuator WristOf(IntakePull intake)
    {
        if (intake == null) return null;
        Transform carries = intake.holdPoint != null ? intake.holdPoint : intake.transform;
        return carries.GetComponentInParent<MotorActuator>(true);
    }

    private bool FindMechanisms()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        if (floorIntake == null) floorIntake = AiPickup.FloorIntake(gameObject);
        if (scoringIntake == null) scoringIntake = ScoringIntake(gameObject);
        if (lift == null) lift = GetComponentInChildren<CascadeLift>();
        if (liftMotor == null && lift != null && lift.driver != null) liftMotor = lift.driver.GetComponent<MotorActuator>();
        if (wrist == null) wrist = WristOf(scoringIntake);
        return driver != null && floorIntake != null && scoringIntake != null &&
               scoringIntake.intakeMotor != null && liftMotor != null && wrist != null;
    }

    // --- The steps ------------------------------------------------------------------------------

    void FixedUpdate()
    {
        if (!Busy) return;

        // Any step but the drive across the field has a limit. One that runs out while the robot is
        // already getting clear ends it where it is: there is nothing safer left to try.
        if (State != ScoreState.Approaching && Time.time - since > stepSeconds)
        {
            if (Ending) Finish(ScoreState.Failed, Failure.Stuck);
            else End(ScoreState.Failed, Failure.Stuck);
            return;
        }

        switch (State)
        {
            case ScoreState.HandingOver: HandOver(); break;
            case ScoreState.Approaching: Approach(); break;
            case ScoreState.LiningUp: LineUp(); break;
            case ScoreState.Raising: Raise(); break;
            case ScoreState.BackingIn: BackIn(); break;
            case ScoreState.Dropping: Drop(); break;
            case ScoreState.Leaving: Leave(); break;
            case ScoreState.Stowing: Stow(); break;
            case ScoreState.Confirming: Confirm(); break;
        }
    }

    private void HandOver()
    {
        // Forward on the scoring intake takes whatever another intake is carrying under its mouth.
        if (floorIntake.HeldCount > 0 && scoringIntake.HeldCount < scoringIntake.maxHeld)
        {
            Run(scoringIntake, 1f);
            return;
        }
        Run(scoringIntake, 0f);

        scoringIntake.HeldPieces(pieces);
        lead = pieces.Count > 0 ? pieces[0] : null;
        if (!StillOn()) return;

        // To where it stands back from the goal. From further off than that, the route is cut short
        // there and it arrives facing the goal. From nearer, it drives OUT to that distance, and
        // arrives with its tail to the goal already.
        Vector2 from = driver.Position, goal = new Vector2(seat.x, seat.z);
        float standBack = raiseAt + lineUpRoom, away = (from - goal).magnitude;
        Vector2 spot = goal + (from - goal).normalized * standBack;
        bool going = away > standBack ? driver.DriveTo(seat, standBack) : driver.DriveTo(new Vector3(spot.x, seat.y, spot.y));
        if (!going) { End(ScoreState.Failed, Failure.NoRoute); return; }
        Enter(ScoreState.Approaching);
    }

    private void Approach()
    {
        if (!StillOn()) return;
        if (driver.State == AiDriver.DriveState.NoRoute) { End(ScoreState.Failed, Failure.NoRoute); return; }
        if (driver.State == AiDriver.DriveState.Stuck) { End(ScoreState.Failed, Failure.Stuck); return; }
        if (driver.State == AiDriver.DriveState.Arrived) Enter(ScoreState.LiningUp);
    }

    private void LineUp()
    {
        if (!StillOn()) return;
        if (driver.Reaching && driver.State == AiDriver.DriveState.Arrived)
        {
            driver.Stop();
            Enter(ScoreState.Raising);
            return;
        }
        // A point of the robot that far BEHIND its wheels, over the goal: tail first, so it turns
        // round for it and then backs up.
        driver.Reach(new Vector2(0f, -raiseAt), seat, rollSpeed);
    }

    private void Raise()
    {
        if (!StillOn()) return;
        bool turned = WristAngle() >= wrist.body.xDrive.upperLimit - WristWithin;
        wrist.SetInput(turned ? 0f : 1f);
        if (HoldHeight() && turned) Enter(ScoreState.BackingIn);
    }

    private void BackIn()
    {
        if (!StillOn()) return;
        HoldHeight();
        Vector3 hangs = scoringIntake.CarriedCenter(lead);
        if (driver.Reaching && driver.State == AiDriver.DriveState.Arrived)
        {
            driver.Stop();
            if (new Vector2(hangs.x - seat.x, hangs.z - seat.z).magnitude > dropWithin) { End(ScoreState.Failed, Failure.OffTarget); return; }
            scoringIntake.HeldPieces(pieces);
            liftMotor.SetInput(0f);
            Enter(ScoreState.Dropping);
            return;
        }
        // Where the piece hangs NOW, wrist turned, is the point of the robot that goes over the goal
        // — or would, if the robot's tail did not meet the goal first. So it is a point a little
        // further back still that is brought level with the middle of the goal.
        Vector2 hang = driver.BodyPoint(hangs);
        driver.Reach(new Vector2(hang.x, hang.y - stopShort), seat, rollSpeed);
    }

    private void Drop()
    {
        if (scoringIntake.HeldCount > 0)
        {
            Run(scoringIntake, -1f);
            return;
        }
        emptiedAt = Time.time;
        End(ScoreState.Scored, Failure.None);
    }

    private void Leave()
    {
        if (driver.Reaching && driver.State == AiDriver.DriveState.Arrived)
        {
            driver.Stop();
            Enter(ScoreState.Stowing);
            return;
        }
        // Its NOSE to a point on the floor, not the middle of its wheels: a reach steers by the
        // bearing of its target from the wheels, and that bearing means nothing as they arrive on it.
        driver.Reach(new Vector2(0f, driver.FrontReach), clearOf, rollSpeed);
    }

    private void Stow()
    {
        bool down = lift.Progress <= LiftDown, back = WristAngle() <= wrist.body.xDrive.lowerLimit + WristWithin;
        liftMotor.SetInput(down ? 0f : -1f);
        wrist.SetInput(back ? 0f : -1f);
        if (!down || !back) return;
        if (endAs == ScoreState.Scored) Enter(ScoreState.Confirming);
        else Finish(endAs, endWhy);
    }

    // The goal's word on every piece that was let go. It gives a piece it has caught pullInTimeout
    // to reach its place, and then either counts it or lets go of it: there is no later answer.
    private void Confirm()
    {
        bool all = true;
        foreach (Rigidbody piece in pieces) all &= piece != null && Goal.IsSeated(piece);
        if (all) Finish(ScoreState.Scored, Failure.None);
        else if (Time.time - emptiedAt > Goal.pullInTimeout + seatGrace) Finish(ScoreState.Failed, Failure.Missed);
    }

    // --- What the steps share -------------------------------------------------------------------

    // Is what it set off with still in the scoring intake, and is there still a place for it?
    private bool StillOn()
    {
        if (lead == null || !scoringIntake.IsCarrying(lead)) { End(ScoreState.Failed, Failure.Lost); return false; }
        if (!Goal.TryGetSeat(lead, out seat)) { End(ScoreState.Failed, Failure.NoGoal); return false; }
        return true;
    }

    // Works the lift towards the height the piece is dropped from. True once it is there.
    private bool HoldHeight()
    {
        float shortBy = seat.y + dropHeight - scoringIntake.CarriedCenter(lead).y;
        bool there = Mathf.Abs(shortBy) <= heightWithin;
        liftMotor.SetInput(there ? 0f : Mathf.Clamp(shortBy * LiftGain, -1f, 1f));
        return there;
    }

    private float WristAngle() => wrist.body.jointPosition[0] * Mathf.Rad2Deg;

    // Forward on an intake's motor is "take in", unless it was built the other way round.
    private static void Run(IntakePull intake, float way) =>
        intake.intakeMotor.SetInput(intake.reverseDirection ? -way : way);

    private void Enter(ScoreState step)
    {
        State = step;
        since = Time.time;
    }

    // Every motor off and the robot braked, where it is.
    private void Halt()
    {
        if (scoringIntake != null && scoringIntake.intakeMotor != null) scoringIntake.intakeMotor.SetInput(0f);
        if (liftMotor != null) liftMotor.SetInput(0f);
        if (wrist != null) wrist.SetInput(0f);
        if (driver != null) driver.Stop();
    }

    // The one way scoring that is under way ends, however it ends. If the lift and wrist are where
    // they started, that is at once. If not, the robot first pulls forward until its wheels are as
    // far from the goal as they were when the lift went up, and stows them.
    private void End(ScoreState outcome, Failure why)
    {
        Halt();
        endAs = outcome;
        endWhy = why;

        if (lift.Progress <= LiftDown && WristAngle() <= wrist.body.xDrive.lowerLimit + WristWithin)
        {
            Finish(outcome, why);
            return;
        }
        Vector2 at = driver.Position;
        float toGo = raiseAt - (at - new Vector2(seat.x, seat.z)).magnitude;
        if (toGo <= 0f) { Enter(ScoreState.Stowing); return; }
        Vector2 to = at + driver.Forward * (driver.FrontReach + toGo);
        clearOf = new Vector3(to.x, seat.y, to.y);
        Enter(ScoreState.Leaving);
    }

    private void Finish(ScoreState outcome, Failure why)
    {
        Halt();
        State = outcome;
        Why = why;
    }

    private bool Refuse(Failure why)
    {
        State = ScoreState.Failed;
        Why = why;
        return false;
    }

    // --- Seeing it ------------------------------------------------------------------------------

    void OnDrawGizmosSelected()
    {
        if (Goal == null || State == ScoreState.Idle) return;
        Gizmos.color = State == ScoreState.Scored ? Color.green : State == ScoreState.Failed ? Color.red : Color.yellow;
        Gizmos.DrawWireSphere(seat, 0.4f);
        Gizmos.DrawLine(seat, seat + Vector3.up * dropHeight);
        if (Busy && lead != null && scoringIntake != null && scoringIntake.IsCarrying(lead))
            Gizmos.DrawSphere(scoringIntake.CarriedCenter(lead), 0.15f);
    }
}
