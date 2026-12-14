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
//   2. APPROACH. AiDriver.DriveTo, to a spot standing well back from the goal: on a side the top of
//      the stack does not lean away from, since the robot's tail stops it short of the middle.
//   3. LINE UP. AiDriver.Reach, backwards: it turns its tail to the goal and backs up to where it
//      will raise the lift. All the turning is done here, with the lift still DOWN.
//   4. RAISE. Standing still: the wrist to its stop, and the lift up until the piece hangs a set
//      height above the place it will take on the goal, clear of everything already on it.
//   5. BACK IN. Reach again, slowly, steering the hanging piece itself over the goal's axis; then
//      the last hundredths sideways as a turn on the spot (AiDriver.Swing), as a driver nudges it.
//   6. LOWER. The lift down, slowly, until the piece is in its place or the goal stops it. This is
//      how a real v3 scores (Connor, 12-06): it lowers the held stack all the way INTO the goal,
//      so the lift pressing down locks it in, and the cup and pin shapes guide it the last bit. A
//      held piece is solid to the field (HeldPieceProxies), so the goal really does stop it.
//   7. LET GO. The scoring intake runs backwards while the lift goes up, until it is empty and
//      back at the height it came in at, clear of the stack. Holding two, one at a time with the
//      lift still: the bottom one goes, the next is lowered to its place on it (6 again), and goes.
//   8. LEAVE, then STOW. Forward until the lift can come down clear of the goal; then the lift
//      down and the wrist back.
//   9. CONFIRM. It has scored when the GOAL says every piece it let go of is in its place — not
//      when the intake is empty. The pieces take a moment to settle, so the robot does not stand
//      under them waiting: it leaves, stows, and asks then, for up to settleSeconds.
//
// Whatever goes wrong after the lift has moved — it cannot get lined up, it is called off — it
// still does step 8 before it says how it ended (lifting clear of the goal first, if it was down
// in it). A robot left with its lift up tips over in the first turn it makes.
//
// It moves the robot only through AiDriver, and works the mechanisms only through their motors
// (MotorActuator.SetInput): the buttons a player would hold. It lets go of nothing itself. The
// handing over and the letting go are IntakePull's, and the stacking is the pieces' and the goal's
// colliders, exactly as for a player; GoalStack only reads where the pieces ended up.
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
        Lowering,       // lift down until the piece is in its place or the goal stops it
        Dropping,       // letting go while the lift goes back up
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
        NoGoal,         // no goal was given, or this piece does not go on it (a cup on an empty goal, a pin on a pin)
        NoRoute,        // there is no way to the goal
        Lost,           // what it was taking there is no longer in its scoring intake
        Stuck,          // one of the steps went on too long, or it stuck on the way to the goal
        OffTarget,      // it backed in, and the piece was not over the goal
        Missed,         // it let go, and the piece did not end up in its place on the goal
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

    [Header("Over the goal")]
    [Tooltip("How far above the place it will take on the goal the piece hangs while the robot backs " +
             "in and pulls away, in units, measured between centres. From this height the scoring " +
             "intake and what it holds are above everything on the goal.")]
    public float overHeight = 3.2f;
    [Tooltip("How near a height counts as there, in units.")]
    public float heightWithin = 0.1f;
    [Tooltip("How far short of the middle of the goal the robot aims to stop the piece, in units. It " +
             "rolls on about 0.06 after it brakes, and 654V_v3's tail meets the goal when the piece is " +
             "0.05 short of the middle: it is to stop before that, not against it.")]
    public float stopShort = 0.12f;
    [Tooltip("Backed in, how far to the side of the goal's middle the piece may hang before the robot " +
             "turns on the spot to bring it over, in units. Backing in at a crawl this robot hardly " +
             "steers out the last tenth (12-06), so it is done standing.")]
    public float aimWithin = 0.04f;
    [Tooltip("The fastest it turns on the spot for that, in degrees/s: gently, the lift is up.")]
    public float aimRate = 10f;
    [Tooltip("How far beyond the middle of the goal's pocket, seen from where the robot comes in, the " +
             "piece's place may be before it comes in from another side, in units. A stack can lean: its " +
             "top a tenth off the middle. The robot's tail meets the goal with the piece 0.03 to 0.08 " +
             "short of the middle (12-06), so a place further away than this is out of its reach.")]
    public float leanAllowed = 0.02f;
    [Tooltip("How far from the goal's stack axis the piece may hang, in units, and still be lowered in. " +
             "Lowered, a piece goes in from up to 0.10 off and lands on the rim from 0.15 " +
             "(PhysicalScoringProbe). Further off than this after backing in, it keeps the piece and " +
             "fails as OffTarget.")]
    public float lineUpWithin = 0.12f;
    [Tooltip("Lift motor input (0-1) for the last stretch of lowering, from 1.8 units above the piece's " +
             "place, where it can meet what is on the goal: slow, as a careful driver does it, and still " +
             "pressing once the goal stops it.")]
    [Range(0.05f, 1f)] public float lowerInput = 0.3f;
    [Tooltip("How long the piece may sit without going down any further, in seconds, before the goal " +
             "counts as having stopped it.")]
    public float stoppedFor = 0.15f;
    [Tooltip("Lift motor input (0-1) while letting go: it outtakes as the lift goes up.")]
    [Range(0f, 1f)] public float liftWhileLettingGo = 0.5f;

    [Header("Giving up")]
    [Tooltip("The longest any one step may take, in seconds, before it gives up as Stuck. The drive " +
             "across the field to the goal is not held to this.")]
    public float stepSeconds = 8f;
    [Tooltip("How long it asks the goal, once it has stowed, before the pieces it let go of count as " +
             "a miss, in seconds. They have had the time it took to leave and stow already. A piece let " +
             "go in its place is still within 0.6 s; one that has to slide in, 2.2 s (PhysicalScoringProbe).")]
    public float settleSeconds = 3f;

    public ScoreState State { get; private set; } = ScoreState.Idle;
    public Failure Why { get; private set; } = Failure.None;

    // The goal it is scoring on, or last scored on.
    public GoalStack Goal { get; private set; }

    // True from being asked until it says how it ended.
    public bool Busy => State != ScoreState.Idle && State != ScoreState.Scored && State != ScoreState.Failed;

    // Past the point of being called off: what is left is getting clear, stowing, and the goal's answer.
    private bool Ending => State == ScoreState.Leaving || State == ScoreState.Stowing || State == ScoreState.Confirming;

    private const float LiftGain = 2f;      // lift motor input per unit the piece is short of its height
    private const float LiftDown = 0.02f;   // lift progress that counts as down
    private const float WristWithin = 1f;   // degrees from a stop that count as at it
    private const float StillWithin = 0.005f;  // lowering: less than this further down counts as stopped
    // Lowering: above this the piece is not yet into anything. Not just what it nests into: a piece in
    // its way that it does NOT nest on stops it 1.6 above its place (cup on cup, pin on pin), and met
    // at full lift speed the cascade drove the cup in its way down through the pin under it (12-06).
    private const float SlowFrom = 1.8f;
    // Confirming: seconds the goal has to keep saying so, with each piece slower than StillSpeed
    // units/s and StillSpin rad/s. A seated piece can chatter on the one under it at up to 0.22 / 0.74
    // for 5 s before it sleeps; the cup that knocked another off and was gone a second later read
    // 0.83 / 1.49 (12-06).
    public const float SteadyFor = 0.5f;
    private const float StillSpeed = 0.5f;
    private const float StillSpin = 1f;
    private const float SideMargin = 20f;      // degrees: the other side is chosen this far inside what would just do

    private AiDriver driver;
    private MotorActuator liftMotor;
    private readonly List<Rigidbody> pieces = new List<Rigidbody>();   // what the scoring intake holds, bottom first
    private Rigidbody lead;         // the bottom one: the first to go, and the one that is lined up
    private Vector3 seat;           // where it will sit on the goal
    private bool seatFixed;         // from the lift going up, the seat is not read again
    private bool aiming;            // BackingIn: backed in, now turning on the spot to bring the piece over
    private float steadySince;      // Confirming: since when the goal has said every piece is in its place, still
    private float mouthToLead;      // the lead's height above the intake's mouth while it is held
    private float lowest;           // Lowering: the lowest the lead has been, and when it got there
    private float lowestAt;
    private int holdingAtDrop;      // Dropping: how many the scoring intake held as the piece now going began to go
    private bool inGoal;            // from lowering until the lift is back up clear of the stack
    private Vector3 clearOf;        // Leaving: where the robot's nose has to get to
    private float since;            // when the step it is on began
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
    public bool ScoreOn(GoalStack goal)
    {
        if (Busy) return false;
        Goal = goal;
        Why = Failure.None;
        seatFixed = false;
        inGoal = false;
        mouthToLead = 0f;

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
            case ScoreState.Lowering: Lower(); break;
            case ScoreState.Dropping: LetGo(); break;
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
        // arrives with its tail to the goal already. From a side the stack does not lean away from:
        // see ComeInFrom.
        Vector2 from = driver.Position, goal = new Vector2(seat.x, seat.z);
        float standBack = raiseAt + lineUpRoom, away = (from - goal).magnitude;
        Vector2 straight = (from - goal).normalized, side = ComeInFrom(straight);
        Vector2 spot = goal + side * standBack;
        bool round = Vector2.Angle(straight, side) > 1f;
        bool going = away > standBack && !round ? driver.DriveTo(seat, standBack) : driver.DriveTo(new Vector3(spot.x, seat.y, spot.y));
        if (!going) { End(ScoreState.Failed, Failure.NoRoute); return; }
        Enter(ScoreState.Approaching);
    }

    // Which way from the goal to stand to score, as a direction on the floor: `straight` (from the
    // goal towards the robot) unless the piece's place leans more than leanAllowed AWAY from that
    // side. Its tail stops it short of the goal's middle, so it goes round to a side the top of the
    // stack leans towards, or across, turning round the goal no further than it has to.
    private Vector2 ComeInFrom(Vector2 straight)
    {
        if (Goal == null || Goal.stackAnchor == null) return straight;
        Vector3 middle = Goal.stackAnchor.position;
        return ComeInFrom(straight, new Vector2(seat.x - middle.x, seat.z - middle.z), leanAllowed);
    }

    // The arithmetic of it: `lean` is the place less the middle of the pocket, on the floor.
    public static Vector2 ComeInFrom(Vector2 straight, Vector2 lean, float leanAllowed)
    {
        if (-Vector2.Dot(lean, straight) <= leanAllowed) return straight;
        // The widest angle from the lean that keeps the place no more than leanAllowed beyond.
        float widest = Mathf.Acos(Mathf.Clamp(-leanAllowed / lean.magnitude, -1f, 1f)) * Mathf.Rad2Deg;
        Vector2 towards = lean.normalized;
        float now = Vector2.SignedAngle(towards, straight);
        float angle = (Mathf.Sign(now) * Mathf.Max(widest - SideMargin, 0f)) * Mathf.Deg2Rad;
        return new Vector2(towards.x * Mathf.Cos(angle) - towards.y * Mathf.Sin(angle), towards.x * Mathf.Sin(angle) + towards.y * Mathf.Cos(angle));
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
        seatFixed = true;   // the lift is going up: from here on the pieces near the goal may be touched
        bool turned = WristAngle() >= wrist.body.xDrive.upperLimit - WristWithin;
        wrist.SetInput(turned ? 0f : 1f);
        if (!HoldHeight(overHeight) || !turned) return;
        aiming = false;
        Enter(ScoreState.BackingIn);
    }

    private void BackIn()
    {
        if (!StillOn()) return;
        HoldHeight(overHeight);
        Vector3 hangs = scoringIntake.CarriedCenter(lead);
        Vector2 hang = driver.BodyPoint(hangs);
        if (!aiming)
        {
            if (!(driver.Reaching && driver.State == AiDriver.DriveState.Arrived))
            {
                // Where the piece hangs NOW, wrist turned, is the point of the robot that goes over
                // the goal — or would, if the robot's tail did not meet the goal first. So it is a
                // point a little further back still that is brought level with the middle of the goal.
                driver.Reach(new Vector2(hang.x, hang.y - stopShort), seat, rollSpeed);
                return;
            }
            driver.Stop();
            aiming = true;
            // Off to one side by more than it should be: turn on the spot to bring it over.
            if (Mathf.Abs(driver.BodyPoint(seat).x - hang.x) > aimWithin) { driver.Swing(hang, seat, aimWithin, aimRate); return; }
        }
        else if (driver.Swinging)
        {
            if (driver.State != AiDriver.DriveState.Arrived) return;
            driver.Stop();
        }

        if (new Vector2(hangs.x - seat.x, hangs.z - seat.z).magnitude > lineUpWithin) { End(ScoreState.Failed, Failure.OffTarget); return; }
        liftMotor.SetInput(0f);
        lowest = hangs.y;
        lowestAt = Time.time;
        inGoal = true;
        Enter(ScoreState.Lowering);
    }

    // Lift down, slowly for the last unit, until the piece is in its place or has stopped going down:
    // the goal, or the piece under it, is holding it.
    private void Lower()
    {
        if (!StillOn()) return;
        float y = scoringIntake.CarriedCenter(lead).y, above = y - seat.y;
        if (y < lowest - StillWithin) { lowest = y; lowestAt = Time.time; }
        if (above <= 0f || Time.time - lowestAt > stoppedFor)
        {
            liftMotor.SetInput(0f);
            if (pieces.IndexOf(lead) <= 0) scoringIntake.HeldPieces(pieces);   // not for a later piece: pieces keeps those let go
            holdingAtDrop = scoringIntake.HeldCount;
            Enter(ScoreState.Dropping);
            return;
        }
        liftMotor.SetInput(above > SlowFrom ? -1f : -lowerInput);
    }

    // Outtake while the lift goes up, as a real one does: the pieces stay where the goal holds them
    // and the intake comes up off them. Done once it is empty and back up at the height it backed in
    // at, so it can pull away over the stack.
    //
    // Holding two, ONE AT A TIME, as a driver does: the lift held still while either is in the intake; the
    // bottom one let go, then the next lowered to ITS place, on the place the first was lowered to (not on
    // the first itself, which may still be falling into it), and let go there. IntakePull lets go of one
    // piece each ejectInterval (0.2 s), so with the lift rising as it let go, the second rode up in that
    // time: a cup on a pin left the intake 1.0 above its place, tumbling, and stuck wedged on the pin's tip,
    // leaning 30 (AiGoalTaskSession field stack, 12-13).
    private void LetGo()
    {
        if (scoringIntake.HeldCount > 0)
        {
            if (scoringIntake.HeldCount < holdingAtDrop)
            {
                Run(scoringIntake, 0f);
                Rigidbody below = lead;
                lead = pieces[pieces.Count - scoringIntake.HeldCount];
                seat += Goal.stackAnchor.up * GoalStack.NestedHeight(GoalStack.KindOf(below));
                lowest = scoringIntake.CarriedCenter(lead).y;
                lowestAt = Time.time;
                Enter(ScoreState.Lowering);
                return;
            }
            Run(scoringIntake, -1f);
            liftMotor.SetInput(pieces.Count > 1 ? 0f : liftWhileLettingGo);
            return;
        }
        Run(scoringIntake, 0f);
        if (!HoldHeight(overHeight)) return;
        inGoal = false;
        End(ScoreState.Scored, Failure.None);
    }

    private void Leave()
    {
        // Down in the goal (called off or stuck while lowering or letting go): up out of it first.
        if (inGoal)
        {
            if (driver.Reaching) driver.Stop();
            if (!HoldHeight(overHeight)) return;
            inGoal = false;
        }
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
        if (endAs == ScoreState.Scored) { steadySince = float.NaN; Enter(ScoreState.Confirming); }
        else Finish(endAs, endWhy);
    }

    // The goal's word on every piece that was let go: is it in its place? Asked for settleSeconds
    // from stowing. (Not from letting go: leaving and stowing can take longer than that, and then the
    // goal was asked exactly once, the moment it stowed — a cup still sliding in counted as a miss
    // that the goal had a second later, 12-06.)
    //
    // The goal has to say so for SteadyFor in a row, with every piece still. Its word at one moment
    // is not enough: a cup that knocked the one in its way off the goal sat in its place, rocking at
    // 0.8 units/s, long enough to be counted, and was gone a second later (12-06).
    private void Confirm()
    {
        bool all = true;
        foreach (Rigidbody piece in pieces)
            all &= piece != null && Goal.IsSeated(piece)
                && piece.linearVelocity.sqrMagnitude <= StillSpeed * StillSpeed && piece.angularVelocity.sqrMagnitude <= StillSpin * StillSpin;
        if (!all) steadySince = float.NaN;
        else if (float.IsNaN(steadySince)) steadySince = Time.time;
        if (all && Time.time - steadySince >= SteadyFor) Finish(ScoreState.Scored, Failure.None);
        else if (Time.time - since > settleSeconds) Finish(ScoreState.Failed, Failure.Missed);
    }

    // --- What the steps share -------------------------------------------------------------------

    // Is what it set off with still in the scoring intake, and is there still a place for it? The
    // place is read off the goal until the lift goes up; after that the robot is at the goal and may
    // be touching what is on it, so the place it set off for stands.
    private bool StillOn()
    {
        if (lead == null || !scoringIntake.IsCarrying(lead)) { End(ScoreState.Failed, Failure.Lost); return false; }
        if (!seatFixed && !Goal.TryGetSeat(lead, out seat)) { End(ScoreState.Failed, Failure.NoGoal); return false; }
        return true;
    }

    // How high the lead hangs, or would if it were still held: the intake's mouth plus the gap
    // between the two, taken while it was held.
    private float HangHeight()
    {
        float mouth = scoringIntake.MouthCentre.y;
        if (lead != null && scoringIntake.IsCarrying(lead)) mouthToLead = scoringIntake.CarriedCenter(lead).y - mouth;
        return mouth + mouthToLead;
    }

    // Works the lift towards the lead hanging `above` its place on the goal. True once it is there.
    private bool HoldHeight(float above)
    {
        float shortBy = seat.y + above - HangHeight();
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
        Gizmos.DrawLine(seat, seat + Vector3.up * overHeight);
        if (Busy && lead != null && scoringIntake != null && scoringIntake.IsCarrying(lead))
            Gizmos.DrawSphere(scoringIntake.CarriedCenter(lead), 0.15f);
    }
}
