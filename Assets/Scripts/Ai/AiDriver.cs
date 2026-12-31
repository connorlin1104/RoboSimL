using System.Collections.Generic;
using UnityEngine;
using Footprint = AiBlockTask.Footprint;

// Drives an AI robot to a point on the field: DriveTo(point), and it finds a way there and goes.
//
// Layer 2 of Docs/Autonomous-Opponents.md, and the only part of the AI that touches the drivetrain.
// Every AI robot has one (AiRobot.MakeAi adds it). The two halves are separate files with nothing
// of a robot in them — AiNavGrid finds the route round the goals and walls, AiPurePursuit turns
// "where am I on that route" into a throttle and a turn — and this is what joins them to a real
// robot: it reads the pose off the articulation, and it hands the answer to
// RobotMotorController.SetManualInput.
//
// TWO WAYS TO MOVE, for the two halves of getting to something:
//
//   DriveTo(point)   across the field, round what is in the way, and stop. Near enough for a route
//                    (within half a unit), which is not near enough to pick anything up.
//   Reach(...)       the last few units: roll slowly forward, turning as it goes, until one chosen
//                    point of the robot — the mouth of its intake — is over one chosen point of the
//                    floor. No route and no planning: by then there is nothing left to go round.
//                    A point BEHIND the wheels is backed over the floor instead: the stack this
//                    robot scores hangs off its tail.
//
// A task controller (AiPickup, AiScore) strings them together: DriveTo with a stopShort, so the
// robot arrives standing back from the thing with room to line up on it, then Reach.
//
// SetManualInput IS THE ONLY THING IT DOES TO THE ROBOT. It never writes a transform or a velocity:
// the robot gets where it is going on its own wheels, through the same drivetrain a player's sticks
// go through — the slew, the brake, the tyres — so an AI robot is exactly as fast, as heavy and as
// stoppable as the player's. (AiNavigationValidation holds this file to that.)
//
// It runs BEFORE RobotMotorController each physics step (the execution order below), so the command
// worked out from this step's pose is the one this step's drive uses. After it, every command would
// be one step stale.
//
// It only commands the robot while it is driving somewhere. Idle, it leaves the drivetrain alone,
// so whatever else is commanding the robot — a test, a task controller lining up on a cup — is not
// overwritten a hundred times a second with "stop".
//
// AND IT GETS ITSELF UNSTUCK. On a route, a robot that has stopped getting anywhere — up against
// something the plan did not know was there, beached on a cup — backs straight up, marks the floor
// under its nose as somewhere not to go, and plans again from where that leaves it. A few goes at
// that, and it stops and says Stuck rather than push on something for the rest of the match. A
// Reach is not watched: whoever asked for one knows how long it should take.
//
// OTHER ROBOTS (slice 4d), the player's and the AI's alike, are kept clear of in three ways:
//   - The plan: the floor round each one, and round where it is about to be, is priced (robotCost). A cost
//     and not a wall, so a robot can never be shut in. The route is planned again when one comes onto it.
//   - The brake: with one in the way it slows, and stops short of it (HeldBy). On a Reach too, which has no
//     route: whoever asked for it gives up when it takes too long. On a route, standing held counts as being
//     stuck, so after stuckSeconds it backs off and goes another way: at once, if that robot is waiting for
//     this one to let it out.
//   - Giving way: of two AI robots meeting on their routes, the one on the field later stands still and
//     lets the other round it. Both dodging, they mirror each other.
// All but MeantToTouch: the robot a block is aimed at.
//
// MAKING WAY (slice 6c, AiMakeWay): for one robot, MakeWayFor, it moves aside when that one drives at it, on a route or
// standing about. What it was doing stays as it was, and goes on after: a route is planned again from where that left it.
//
// NOT YET (see the doc): the route is not re-planned as pieces get knocked about.
[DefaultExecutionOrder(-10)]
[DisallowMultipleComponent]
public class AiDriver : MonoBehaviour
{
    public enum DriveState
    {
        Idle,       // not going anywhere, and not touching the drivetrain
        Driving,
        Arrived,    // at the destination, stopped
        NoRoute,    // told to go somewhere there is no way to
        Stuck,      // it could not get there: it stuck on the way, and backing off did not free it
    }

    [Tooltip("How the robot follows its route: speed cap, braking, lookahead, cornering.")]
    public AiPurePursuit.Settings follow = new AiPurePursuit.Settings();

    [Tooltip("Driving skill: the part of full speed it drives its routes at, for AI Difficulty. 1 = flat out. Lining up, " +
             "pushing and backing off are not slowed.")]
    [Range(LeastSkill, 1f)] public float drivingSkill = 1f;
    public const float LeastSkill = 0.25f;

    [Header("Finding the route")]
    [Tooltip("Plan a route round the goals, the walls and the loose pieces. OFF drives a straight " +
             "line at the destination through whatever is in the way — for tests that need to show " +
             "what the planning is for.")]
    public bool avoidObstacles = true;
    [Tooltip("Size of the squares the field is cut into for planning, in units.")]
    public float cellSize = 0.5f;
    [Tooltip("Room kept between the robot's side and a wall or goal, in units, on top of the robot's own half-width.")]
    public float clearance = 0.4f;
    [Tooltip("How much a route avoids loose pieces: floor a piece is on costs this many times extra " +
             "to drive over, so a route goes round a cup unless round is much further. 0 ignores pieces.")]
    public float pieceCost = 4f;
    [Tooltip("Plan again from where the robot is if it ends up this far off its route, in units — shoved, or slid wide.")]
    public float replanWhenOff = 2.5f;

    [Tooltip("After turning on the spot, plan again from where that left the robot if it is this far " +
             "off its route, in units. A turn on the spot is not on the spot: this robot swings about " +
             "a point behind its wheels, and a quarter turn carries it most of a unit.")]
    public float replanAfterPivotWhenOff = 0.25f;

    [Header("Arriving")]
    [Tooltip("The robot has arrived once it is at the destination and slower than this, in units/s.")]
    public float stoppedBelow = 0.5f;

    [Header("Getting unstuck")]
    [Tooltip("On a route, the robot is stuck once it has gone this long, in seconds, without moving " +
             "half a unit. 0 = it is never stuck, and pushes on whatever stops it.")]
    public float stuckSeconds = 2f;
    [Tooltip("Stuck, it backs straight up this far, in units, and plans again from there — with the " +
             "floor that was under its nose priced, so the new route goes round whatever stopped it.")]
    public float backOff = 3f;
    [Tooltip("How many times in one drive it backs off and tries again. Stuck once more after that, " +
             "it stops, and State says Stuck.")]
    public int unstickTries = 3;

    [Header("Other robots")]
    [Tooltip("Keep clear of the other robots: routes go round them, and it stops short of one in its way. OFF drives " +
             "into them, for tests that need to show what this is for.")]
    public bool avoidRobots = true;
    [Tooltip("The floor round another robot costs this many times extra to drive over. A cost, not a wall: with no " +
             "other way it still plans through, and stops when it gets there.")]
    public float robotCost = 20f;
    [Tooltip("Room a route keeps between this robot's side and another robot, in units.")]
    public float robotClearance = 0.8f;
    [Tooltip("A moving robot is priced where it will be up to this many seconds from now, too.")]
    public float robotSeconds = 0.6f;
    [Tooltip("How far short of another robot it stops, in units.")]
    public float standOff = 0.4f;
    [Tooltip("Meeting another AI robot, the one that gives way stands still at most this long, in seconds.")]
    public float giveWaySeconds = 3f;

    [Header("Debug")]
    [Tooltip("Draw the planning grid's blocked squares in the Scene view while this robot is selected.")]
    public bool drawGrid;

    public DriveState State { get; private set; } = DriveState.Idle;

    // Where the robot is actually going: the point given to DriveTo (less any stopShort), or the
    // nearest place to it a robot can stand. While reaching, the point being reached for.
    public Vector3 Destination { get; private set; }

    // True while the robot is on a Reach rather than a route.
    public bool Reaching { get; private set; }

    // True while the robot is turning on the spot for a Swing.
    public bool Swinging { get; private set; }

    // True while it is backing away from something it stuck on. State is Driving throughout.
    public bool BackingOff { get; private set; }

    // How many times it has backed off since it was last told where to go.
    public int BackedOff { get; private set; }

    // How long it has been since the robot last got anywhere, in seconds: see stuckSeconds.
    public float StillFor => State == DriveState.Driving && !Reaching && !Swinging && !BackingOff ? Time.time - stillSince : 0f;

    // The robot a task means to drive into (AiBlockTask): the only one not kept clear of. Null: none.
    public RobotAlliance MeantToTouch { get; set; }

    // The robot it has stopped short of or is giving way to, this step; null when none is in its way.
    public RobotAlliance HeldBy { get; private set; }

    // The robot it moves aside for when that one drives at it: the player on its side, while its task can spare it
    // (AiChooser). Null: for none, and moving aside for one already, it stops doing so.
    public RobotAlliance MakeWayFor { get; set; }

    // True while it is out of its way, or on the way out of it. State and the route are what they were.
    public bool MakingWay => making.Moving;
    public AiMakeWay.Way WayOut => making.Going;
    public int MadeWay => making.Times;

    // True while HeldBy is an AI robot it is letting past.
    public bool GivingWay { get; private set; }

    // How many times it has planned again because of another robot since it was last told where to go.
    public int RobotReplans { get; private set; }

    // The route being followed, as corners on the floor (x, z). Empty when there is none.
    public IReadOnlyList<Vector2> Route => route;

    // The last command sent to the drivetrain, and what the follower was aiming at when it sent it.
    public AiPurePursuit.Command LastCommand { get; private set; }

    // The robot's own numbers, measured once (see Measure): how far its colliders reach to either
    // side, ahead and behind, from the middle of its wheels.
    public float HalfWidth { get; private set; }
    public float FrontReach { get; private set; }
    public float RearReach { get; private set; }
    public AiPurePursuit.Drive Drive => drive;

    private RobotMotorController motor;
    private ArticulationBody root;
    private Vector3 centreLocal;        // the middle of the wheels, in the root's frame
    private float bodyBottom, bodyTop;  // how far below and above the middle of the wheels its colliders reach
    private float halfTrack;
    private AiPurePursuit.Drive drive;
    private bool measured;

    private AiNavGrid grid;
    private bool gridTried;
    private readonly List<Vector2> route = new List<Vector2>();
    private AiPurePursuit.Progress progress;
    private Vector2 wanted;             // the point DriveTo was given
    private float stopShort;            // ...and how far short of it to stop
    private float nextReplan;
    private Vector2 reachPoint;         // Reach: the point of the robot, (right, ahead) of the middle of its wheels
    private Vector2 reachTarget;        // ...the point of the floor to bring it over
    private float reachSpeed;           // ...and how fast, at most
    private float swingWithin;          // Swing: how far to the side of the target the point may end up
    private float swingRate;            // ...and how fast it may turn, degrees/s

    private Vector2 stillAt;                // where it was when it last got anywhere
    private float stillSince;
    private Vector2 backTo;                 // backing off: the point its tail is backed onto
    private float backingSince;
    public int Snags => snags.Count;    // places this drive it keeps off because something unseen held it there
    private Vector2 heldAt;             // KeepOff's
    private float heldUntil = float.NegativeInfinity;
    private readonly List<Vector2> snags = new List<Vector2>();  // where its nose was each time it stuck, this drive

    // Another robot, and how it was moving when the route was planned.
    private sealed class Other
    {
        public AiRobotBody Body;
        public AiDriver Driver;             // null: the player's
        public Vector2 PlannedAt, PlannedVelocity;
        public float GaveWaySince = -1f;    // giving way to it since, or -1
        public float NoMoreUntil;           // it has given way to it long enough, and goes first until then
    }
    private readonly List<Other> others = new List<Other>();
    private readonly AiMakeWay making = new AiMakeWay();
    private readonly Footprint[] rest = new Footprint[8];   // the robots but this one and the one it makes way for
    private float othersAt = float.NegativeInfinity;
    private int order;                      // which came onto the field first: the lower goes first
    private static int made;
    private const float LookForRobotsEvery = 1f;
    private const float ReplanRobotsEvery = 0.5f;
    private const float ReplanAhead = 12f;      // units of route looked along for a robot that has come onto it
    private const float RobotMoved = 1f;        // units, or RobotTurned units/s, that make it somewhere new
    private const float RobotTurned = 3f;
    private const float WayStep = 0.5f;         // units between looks along the way ahead
    private const float Closing = 0.05f;        // units nearer that count as driving at it and not past or away
    private const float MeetWithin = 14f;       // two robots' middles nearer than this can be meeting

    private const float StuckMoves = 0.5f;      // units that count as having got somewhere
    private const float BackOffSpeed = 4f;      // units/s
    private const float BackOffSeconds = 2.5f;  // the longest it tries to back off: something may be behind it too
    private const float SnagCost = 20f;         // a snag costs this many times extra to drive over: five cups' worth

    void Awake()
    {
        order = made++;
        motor = GetComponentInChildren<RobotMotorController>();
        if (motor != null) root = motor.GetComponent<ArticulationBody>();
    }

    // A driver switched off mid-drive must not leave its last command on the drivetrain: the robot
    // would carry on at that throttle with nothing steering it.
    void OnDisable()
    {
        if ((State == DriveState.Driving || MakingWay) && motor != null) motor.SetManualInput(0f, 0f);
        if (State == DriveState.Driving) State = DriveState.Idle;
        making.End(Time.time);
        Reaching = false;
        BackingOff = false;
        route.Clear();
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Drive to `point` (its height is ignored) and stop there. False, and State NoRoute, when there
    // is no way there.
    //
    // It arrives pointing the way its route came in, and there is deliberately no "and finish facing
    // THAT way": a turn on the spot at the end would move the robot off the point it had just reached
    // (see replanAfterPivotWhenOff). Something that needs a facing should come in along it.
    //
    // `stopShort` is how to arrive STANDING BACK from the point: the route is planned all the way to
    // it and then cut off that many units before it. That is what something about to Reach for a
    // cup asks for. The robot is facing the point only as well as the route's last leg pointed at
    // it — measured 20 to 30 degrees off when the route's last corner fell inside the part cut off
    // — and Reach turns the rest.
    public bool DriveTo(Vector3 point, float stopShort = 0f)
    {
        wanted = new Vector2(point.x, point.z);
        this.stopShort = Mathf.Max(stopShort, 0f);
        Reaching = false;
        Swinging = false;
        BackingOff = false;
        BackedOff = 0;
        RobotReplans = 0;
        snags.Clear();
        if (!Ready()) return false;
        GotSomewhere(Position);
        return Plan();
    }

    // Roll forward, turning as it goes, until `bodyPoint` of the robot is over `target` — no faster
    // than `speed` units/s, in a straight line, through whatever is there. The last few units onto a
    // cup; see AiPurePursuit.Reach. State is Driving until that point of the robot is level with the
    // target, then Arrived.
    //
    // `bodyPoint` is where that point of the robot is from the middle of its wheels: x units to the
    // right, y units ahead (BodyPoint works it out for anything on the robot). A point behind the
    // wheels — y below zero — is BACKED over the target, tail first. Call this again
    // whenever either end has moved — every physics step is fine, and is how a cup that gets nudged
    // on the way in is still followed.
    public bool Reach(Vector2 bodyPoint, Vector3 target, float speed)
    {
        if (!Ready()) return false;
        route.Clear();
        Reaching = true;
        Swinging = false;
        BackingOff = false;
        reachPoint = bodyPoint;
        reachTarget = new Vector2(target.x, target.z);
        reachSpeed = speed;
        Destination = new Vector3(target.x, root.transform.TransformPoint(centreLocal).y, target.z);
        State = DriveState.Driving;
        return true;
    }

    // Turn on the spot until `bodyPoint` of the robot (as for Reach) is in line with `target`, seen
    // from the middle of its wheels: no more than `within` units to either side. No faster than
    // `maxRate` degrees/s. State is Driving until then, then Arrived. See AiPurePursuit.Swing: it is
    // for the last hundredths sideways, which a slow Reach hardly steers out.
    public bool Swing(Vector2 bodyPoint, Vector3 target, float within, float maxRate)
    {
        if (!Ready()) return false;
        route.Clear();
        Reaching = false;
        Swinging = true;
        BackingOff = false;
        reachPoint = bodyPoint;
        reachTarget = new Vector2(target.x, target.z);
        swingWithin = within;
        swingRate = maxRate;
        Destination = new Vector3(target.x, root.transform.TransformPoint(centreLocal).y, target.z);
        State = DriveState.Driving;
        return true;
    }

    // Where a point of the world is from the middle of the robot's wheels, on the floor: x units to
    // its right, y units ahead. What Reach wants for the point of the robot to bring over something.
    public Vector2 BodyPoint(Vector3 world)
    {
        Vector2 forward = Forward, to = new Vector2(world.x, world.z) - Position;
        return new Vector2(Vector2.Dot(to, new Vector2(forward.y, -forward.x)), Vector2.Dot(to, forward));
    }

    // Something at `at` held the robot while it was off its routes, on a Reach (AiBlockTask): those planned in the next
    // `seconds` go round there, as round a snag of its own.
    public void KeepOff(Vector2 at, float seconds)
    {
        heldAt = at;
        heldUntil = Time.time + seconds;
    }

    // Stop where it is, braking, and go back to leaving the drivetrain alone.
    public void Stop()
    {
        HeldBy = null;
        GivingWay = false;
        route.Clear();
        Reaching = false;
        Swinging = false;
        BackingOff = false;
        if (State == DriveState.Driving && motor != null) motor.SetManualInput(0f, 0f);
        State = DriveState.Idle;
    }

    // Has a drivetrain to command, and knows its numbers.
    private bool Ready()
    {
        if (motor == null || root == null)
        {
            Debug.LogWarning("AiDriver: this robot has no RobotMotorController on an ArticulationBody, so it cannot be driven.", this);
            Reaching = false;
            Swinging = false;
            State = DriveState.NoRoute;
            return false;
        }
        Measure();
        ReadDrive();
        return true;
    }

    // The middle of the robot's wheels on the floor: the point that is "where the robot is" to every
    // route. NOT the root transform, which on 654V_v3 sits a unit off to one side.
    public Vector2 Position
    {
        get
        {
            Measure();
            Vector3 p = root != null ? root.transform.TransformPoint(centreLocal) : transform.position;
            return new Vector2(p.x, p.z);
        }
    }

    // The way a positive throttle drives this robot, on the floor.
    public Vector2 Forward
    {
        get
        {
            Vector3 f = motor != null ? motor.DriveForwardWorld : transform.forward;
            var flat = new Vector2(f.x, f.z);
            return flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector2.up;
        }
    }

    // The grid it plans its routes on, with the loose pieces priced where they lie now, as a route
    // would see them: for a task weighing errands against each other (AiNavGrid.Flood). Null when it
    // plans no routes: no walls to find the field by, or avoidObstacles off. The pricing is the
    // driver's own and is done again at its next plan, so asking changes no route.
    public AiNavGrid PricedGrid()
    {
        if (!avoidObstacles || motor == null || root == null) return null;
        Measure();
        if (!TryGetGrid()) return null;
        grid.PriceLoosePieces(HalfWidth, pieceCost, BandBottom, BandTop);
        return grid;
    }

    // The field a robot of this size drives on, only what is fixed, nothing priced: the caller's own to keep. Null when
    // there are no walls to find it by.
    public AiNavGrid FieldGrid()
    {
        if (motor == null || root == null) return null;
        Measure();
        return AiNavGrid.OfField(HalfWidth + clearance, cellSize, BandBottom, BandTop);
    }

    // How far out from the middle of its wheels a corner of the robot swings as it turns on the spot.
    public float TurnRadius
    {
        get
        {
            Measure();
            float reach = Mathf.Max(FrontReach, RearReach);
            return Mathf.Sqrt(reach * reach + HalfWidth * HalfWidth);
        }
    }

    // drivingSkill as it is used: never so little that it would hardly move.
    private float Skill => Mathf.Clamp(drivingSkill, LeastSkill, 1f);

    // The average speed to reckon a route at, given what a robot at full skill averages: what every task prices a drive with.
    public float RouteSpeed(float atFull) => atFull * RouteShare(drivingSkill);

    // How much of its average speed a robot keeps with its routes capped at `skill`. Far more than the cap: most of a
    // trip is turning, setting off and braking, which the cap does not touch. Measured on seven trips over the full
    // field, 12-30: 18.5 s at 1, 20.1 at 0.75, 20.3 at 0.5, 23.0 at 0.35 and 26.9 at 0.25. Straight lines between.
    public static float RouteShare(float skill)
    {
        skill = Mathf.Clamp(skill, LeastSkill, 1f);
        return skill >= 0.5f ? Mathf.Lerp(ShareAtHalf, 1f, (skill - 0.5f) / 0.5f)
                             : Mathf.Lerp(ShareAtLeast, ShareAtHalf, (skill - LeastSkill) / (0.5f - LeastSkill));
    }
    private const float ShareAtHalf = 0.91f, ShareAtLeast = 0.69f;

    // --- Planning -------------------------------------------------------------------------------

    private bool Plan()
    {
        nextReplan = Time.time + 0.5f;
        progress = default;
        route.Clear();

        Vector2 from = Position;
        bool found = true;
        if (avoidObstacles && TryGetGrid())
        {
            grid.PriceLoosePieces(HalfWidth, pieceCost, BandBottom, BandTop);
            // And whatever it has stuck on, this drive. The plan cannot see what that was, only
            // where the robot's nose was: it is taken to be a thing about as wide as the robot.
            foreach (Vector2 snag in snags) grid.AddCost(snag, SnagRadius, SnagCost);
            if (Time.time < heldUntil) grid.AddCost(heldAt, SnagRadius, SnagCost);
            PriceRobots();
            found = grid.FindPath(from, wanted, route);
        }
        else
        {
            route.Add(from);
            route.Add(wanted);
        }

        if (!found || route.Count == 0)
        {
            route.Clear();
            if (State == DriveState.Driving) motor.SetManualInput(0f, 0f);
            State = DriveState.NoRoute;
            return false;
        }

        AiPurePursuit.StopShort(route, wanted, stopShort);
        Vector2 end = route[route.Count - 1];
        Destination = new Vector3(end.x, root.transform.TransformPoint(centreLocal).y, end.y);
        State = DriveState.Driving;
        return true;
    }

    // The floor round every other robot, and round where it is going to be, priced; and where each was, kept.
    private void PriceRobots()
    {
        if (!avoidRobots) return;
        LookForRobots();
        foreach (Other o in others)
        {
            if (!Minds(o)) continue;
            o.PlannedAt = o.Body.Middle;
            o.PlannedVelocity = o.Body.Velocity;
            grid.AddCost(o.Body.Footprint, o.PlannedVelocity * robotSeconds, HalfWidth + robotClearance, robotCost);
        }
    }

    // The heights the robot's body spans right now, for asking what on the field it could touch. The
    // bottom is lifted clear of the floor, where the tape and the tile seams are.
    private float BandBottom => root.transform.TransformPoint(centreLocal).y + bodyBottom + FloorSkim;
    private float BandTop => root.transform.TransformPoint(centreLocal).y + bodyTop;
    private const float FloorSkim = 0.15f;

    private bool TryGetGrid()
    {
        if (grid != null) return true;
        if (gridTried) return false;
        gridTried = true;
        grid = AiNavGrid.OfField(HalfWidth + clearance, cellSize, BandBottom, BandTop);
        if (grid == null)
            Debug.LogWarning("AiDriver: this scene has no Perimeter/WallColliders, so there is no field to plan on. Driving straight lines.", this);
        return grid != null;
    }

    // The robot's own shape, measured once: where the middle of its wheels is, and how far its
    // colliders reach from there — in ITS frame, so that a robot standing at an angle is not measured
    // by the corners of its world-aligned boxes.
    private void Measure()
    {
        if (measured || motor == null || root == null) return;
        measured = true;

        Transform t = root.transform;
        Vector3 sum = Vector3.zero, left = Vector3.zero, right = Vector3.zero;
        int count = 0, lefts = 0, rights = 0;
        foreach (ArticulationBody wheel in motor.leftWheels)
            if (wheel != null) { Vector3 p = t.InverseTransformPoint(wheel.transform.position); sum += p; left += p; count++; lefts++; }
        foreach (ArticulationBody wheel in motor.rightWheels)
            if (wheel != null) { Vector3 p = t.InverseTransformPoint(wheel.transform.position); sum += p; right += p; count++; rights++; }
        centreLocal = count > 0 ? sum / count : Vector3.zero;

        Vector3 rightAxis = t.InverseTransformDirection(motor.DriveRightWorld).normalized;
        Vector3 forwardAxis = t.InverseTransformDirection(motor.DriveForwardWorld).normalized;
        Vector3 upAxis = t.InverseTransformDirection(Vector3.up).normalized;
        float track = lefts > 0 && rights > 0 ? Mathf.Abs(Vector3.Dot(right / rights - left / lefts, rightAxis)) : 0f;

        float halfWidth = 0f, front = 0f, rear = 0f, bottom = float.PositiveInfinity, top = float.NegativeInfinity;
        foreach (Collider c in GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !TryGetLocalBounds(c, out Bounds b)) continue;
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y, (i & 4) == 0 ? b.min.z : b.max.z);
                Vector3 p = t.InverseTransformPoint(c.transform.TransformPoint(corner)) - centreLocal;
                halfWidth = Mathf.Max(halfWidth, Mathf.Abs(Vector3.Dot(p, rightAxis)));
                front = Mathf.Max(front, Vector3.Dot(p, forwardAxis));
                rear = Mathf.Max(rear, -Vector3.Dot(p, forwardAxis));
                float height = Vector3.Dot(p, upAxis);
                bottom = Mathf.Min(bottom, height);
                top = Mathf.Max(top, height);
            }
        }
        HalfWidth = halfWidth > 0f ? halfWidth : track * 0.5f;
        FrontReach = front;
        RearReach = rear;
        bodyBottom = float.IsInfinity(bottom) ? 0f : bottom;
        bodyTop = float.IsInfinity(top) ? 1f : top;

        halfTrack = track * 0.5f;
    }

    // The drivetrain's numbers, read off RobotMotorController each time the robot is sent somewhere:
    // it tunes itself when it wakes, and its turn rates are Inspector fields that can change.
    private void ReadDrive()
    {
        drive = new AiPurePursuit.Drive
        {
            topSpeed = motor.Tuning.topSpeed,
            halfTrack = halfTrack,
            pivotRate = motor.pivotTurnRate,
            movingRate = motor.turnRate,
            // The tyres' own: a traction pair holds a corner that six omnis slide through.
            lateralGrip = Mathf.Abs(Physics.gravity.y) *
                (motor.tractionPair == RobotMotorController.TractionPair.None ? DrivetrainTuning.OmniLateralFriction : 1f),
            spinCoast = motor.spinCoastSeconds,
        };
    }

    // A collider's box in its own transform's frame. (AiBlockTask measures other robots with it too: a
    // collider's world bounds are axis-aligned, and grow with the robot's heading.)
    internal static bool TryGetLocalBounds(Collider c, out Bounds bounds)
    {
        switch (c)
        {
            case BoxCollider box: bounds = new Bounds(box.center, box.size); return true;
            case SphereCollider sphere: bounds = new Bounds(sphere.center, Vector3.one * sphere.radius * 2f); return true;
            case CapsuleCollider capsule:
                Vector3 size = Vector3.one * capsule.radius * 2f;
                size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
                bounds = new Bounds(capsule.center, size);
                return true;
            case MeshCollider mesh when mesh.sharedMesh != null: bounds = mesh.sharedMesh.bounds; return true;
            default: bounds = default; return false;
        }
    }

    // --- Driving --------------------------------------------------------------------------------

    void FixedUpdate()
    {
        if (MakesWay()) return;
        if (State != DriveState.Driving) return;

        Vector2 forward = Forward;
        Vector3 velocity = root.linearVelocity;
        var pose = new AiPurePursuit.Pose
        {
            position = Position,
            forward = forward,
            speed = velocity.x * forward.x + velocity.z * forward.y,
            yawRate = root.angularVelocity.y,
        };

        AiPurePursuit.Command command;
        if (Reaching) command = AiPurePursuit.Reach(pose, reachPoint, reachTarget, reachSpeed, follow, drive);
        else if (Swinging) command = AiPurePursuit.Swing(pose, reachPoint, reachTarget, swingWithin, swingRate, follow, drive);
        else if (BackingOff)
        {
            // Its tail, onto a point straight behind where it stuck. Then the route again, from here.
            command = AiPurePursuit.Reach(pose, new Vector2(0f, -RearReach), backTo, BackOffSpeed, follow, drive);
            if (command.arrived || Time.time - backingSince > BackOffSeconds)
            {
                BackingOff = false;
                GotSomewhere(pose.position);
                if (!Plan()) return;
                command = AiPurePursuit.Step(route, pose, ref progress, follow, drive, Skill);
            }
        }
        else
        {
            bool wasPivoting = progress.pivoting;
            command = AiPurePursuit.Step(route, pose, ref progress, follow, drive, Skill);

            // Off the route, with a route that no longer starts where the robot is. Two ways there:
            // shoved or slid a long way wide of it, when the way back may not be a straight line any
            // more; and having just turned on the spot, which leaves it pointing down a line it is no
            // longer standing on.
            bool farOff = command.offRoute > replanWhenOff && Time.time >= nextReplan;
            bool turnedOff = wasPivoting && !progress.pivoting && command.offRoute > replanAfterPivotWhenOff;
            bool robotOnIt = !command.arrived && !farOff && !turnedOff && RobotCameOntoRoute();
            if (robotOnIt) RobotReplans++;
            if (!command.arrived && (farOff || turnedOff || robotOnIt))
            {
                if (!Plan()) return;
                command = AiPurePursuit.Step(route, pose, ref progress, follow, drive, Skill);
            }

            if (!command.arrived && (IsStuck(pose.position) || BlocksTheWayOut()))
            {
                if (BackedOff >= unstickTries)
                {
                    route.Clear();
                    HeldBy = null;
                    motor.SetManualInput(0f, 0f);
                    State = DriveState.Stuck;
                    return;
                }
                BackedOff++;
                BackingOff = true;
                backingSince = Time.time;
                // A robot is priced where it stands, and moves: only a thing the plan cannot see leaves a mark.
                if (HeldBy == null) snags.Add(pose.position + forward * FrontReach);
                backTo = pose.position - forward * (RearReach + backOff);
            }
        }

        if (command.arrived && new Vector2(velocity.x, velocity.z).magnitude < stoppedBelow)
        {
            LastCommand = command;
            HeldBy = null;
            motor.SetManualInput(0f, 0f);
            State = DriveState.Arrived;
            return;
        }

        MindRobots(ref command, pose);
        LastCommand = command;
        motor.SetManualInput(command.throttle, command.turn);
    }

    // --- Other robots ---------------------------------------------------------------------------

    private bool Minds(Other o) => o.Body.There && o.Body.Robot != MeantToTouch;

    private void LookForRobots()
    {
        if (Time.time - othersAt < LookForRobotsEvery) return;
        othersAt = Time.time;
        others.RemoveAll(o => !o.Body.There);
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot.gameObject == gameObject || others.Exists(o => o.Body.Robot == robot)) continue;
            AiRobotBody body = AiRobotBody.Of(robot);
            if (body == null) continue;
            others.Add(new Other { Body = body, Driver = robot.GetComponent<AiDriver>(), PlannedAt = body.Middle });
        }
    }

    // One that has moved since the route was planned is on the route now, or about to be.
    private bool RobotCameOntoRoute()
    {
        if (!avoidRobots || !avoidObstacles || Time.time < nextReplan - 0.5f + ReplanRobotsEvery) return false;
        LookForRobots();
        float length = Mathf.Min(AiPurePursuit.Length(route), progress.along + ReplanAhead);
        foreach (Other o in others)
        {
            if (!Minds(o)) continue;
            Vector2 velocity = o.Body.Velocity;
            if ((o.Body.Middle - o.PlannedAt).magnitude < RobotMoved && (velocity - o.PlannedVelocity).magnitude < RobotTurned) continue;
            Footprint body = o.Body.Footprint;
            for (float at = progress.along; at <= length; at += WayStep)
                if (AiNavGrid.OffSwept(body, velocity * robotSeconds, AiPurePursuit.PointAt(route, at)) < HalfWidth + standOff) return true;
        }
        return false;
    }

    // Slows the robot for another one in its way, and stops it standOff short; stands still for one it gives way to.
    private void MindRobots(ref AiPurePursuit.Command command, in AiPurePursuit.Pose pose)
    {
        HeldBy = null;
        GivingWay = false;
        if (!avoidRobots) return;
        LookForRobots();

        if (OnRoute)
            foreach (Other o in others)
            {
                if (!GivesWayTo(o)) continue;
                HeldBy = o.Body.Robot;
                GivingWay = true;
                GotSomewhere(pose.position);    // waiting its turn is not being stuck
                command.throttle = command.turn = 0f;
                return;
            }

        // Turning on the spot, its corners swing out: not into another robot. Unless it is boxed in: it has backed off
        // already and still cannot turn, and brushing past is the only way out.
        if (Mathf.Abs(command.throttle) < 0.001f)
        {
            Other beside = TurnsInto(Mathf.Sign(command.turn), pose);
            if (Mathf.Abs(command.turn) < 0.001f || beside == null || (OnRoute && BackedOff > 0)) return;
            HeldBy = beside.Body.Robot;
            command.turn = 0f;
            return;
        }
        // Round a bend it does not face along its route yet: its nose swings wide of it.
        Other wide = SwingsInto(command, pose);
        if (wide != null)
        {
            HeldBy = wide.Body.Robot;
            command.throttle = command.turn = 0f;
            return;
        }
        float room = RoomAhead(Mathf.Sign(command.throttle), pose, out Other inTheWay);
        if (inTheWay == null) return;
        float most = Mathf.Sqrt(2f * follow.approachDecel * Mathf.Max(room, 0f)) / drive.topSpeed;
        if (room <= 0f)
        {
            HeldBy = inTheWay.Body.Robot;
            command.throttle = command.turn = 0f;
        }
        else if (Mathf.Abs(command.throttle) > most) command.throttle = Mathf.Sign(command.throttle) * most;
    }

    // Out of the way of the robot it makes way for, if that one is coming: true, and this step is spent on that.
    private bool MakesWay()
    {
        if (MakeWayFor == null || motor == null || root == null) return DoneMakingWay();
        LookForRobots();
        Other coming = null;
        int count = 0;
        foreach (Other o in others)
        {
            if (!o.Body.There) continue;
            if (o.Body.Robot == MakeWayFor) coming = o;
            else if (count < rest.Length) rest[count++] = o.Body.Footprint;
        }
        if (coming == null) return DoneMakingWay();
        if (!measured || drive.topSpeed <= 0f) { Measure(); ReadDrive(); }

        Vector3 velocity = root.linearVelocity;
        Vector2 forward = Forward;
        var me = new AiMakeWay.Me
        {
            Body = new Footprint { Middle = Position, Forward = forward, Ahead = FrontReach, Behind = RearReach, Side = HalfWidth },
            Speed = velocity.x * forward.x + velocity.z * forward.y,
            YawRate = root.angularVelocity.y,
            Drive = drive,
            Grid = TryGetGrid() ? grid : null,
        };
        bool was = MakingWay;
        RobotMotorController theirs = coming.Body.Motor;
        Vector2 going = AiMakeWay.GoingTo(coming.Body.Velocity, coming.Body.Forward, theirs.LeftCommand, theirs.RightCommand);
        if (!making.Look(me, coming.Body.Footprint, going, rest, count, Time.time)) return was && Resume();
        HeldBy = null;
        GivingWay = false;
        BackingOff = false;
        float throttle = making.Throttle * Mathf.Clamp01(AiMakeWay.MostSpeed / Mathf.Max(drive.topSpeed, 1f));
        LastCommand = new AiPurePursuit.Command { throttle = throttle, turn = making.Turn };
        motor.SetManualInput(throttle, making.Turn);
        return true;
    }

    private bool DoneMakingWay()
    {
        if (!MakingWay) return false;
        making.End(Time.time);
        return Resume();
    }

    // Back to what it was doing, from where it is now. True: there is nothing to drive.
    private bool Resume()
    {
        motor.SetManualInput(0f, 0f);
        GotSomewhere(Position);
        return State != DriveState.Driving || !Reaching && !Swinging && !Plan();
    }

    // It waits, on a route, for a robot that cannot get out because this one stands behind it: at a Toggle, say, or
    // a loader. Waiting longer frees neither, so it makes room at once.
    private bool BlocksTheWayOut()
    {
        if (HeldBy == null) return false;
        Other o = others.Find(x => x.Body.Robot == HeldBy);
        return o != null && o.Driver != null && !o.Driver.OnRoute && o.Driver.HeldBy != null && o.Driver.HeldBy.gameObject == gameObject;
    }

    // On a route, and not to be moved off it in the middle of a Reach or a Swing.
    public bool Travelling => State == DriveState.Driving && !Reaching && !Swinging;

    private bool OnRoute => State == DriveState.Driving && !MakingWay && !Reaching && !Swinging && !BackingOff && route.Count > 1;

    // How far it can go, the way it is going (`sign`: forwards or tail first), before it is standOff from another
    // robot: along its route on one, else straight. Looked for as far as it needs to stop in, and no further than
    // it means to go. A robot it is beside, or driving away from, is not in its way.
    private float RoomAhead(float sign, in AiPurePursuit.Pose pose, out Other inTheWay)
    {
        inTheWay = null;
        bool alongRoute = OnRoute;
        float far = pose.speed * pose.speed / (2f * follow.approachDecel) + 1f;
        far = Mathf.Min(far, alongRoute ? AiPurePursuit.Length(route) - progress.along
            : BackingOff ? backOff : Mathf.Max((reachTarget - pose.position).magnitude - Mathf.Abs(reachPoint.y), 0f));
        float speed = Mathf.Max(Mathf.Abs(pose.speed), 2f);
        var me = new Footprint { Middle = pose.position, Forward = pose.forward, Ahead = FrontReach, Behind = RearReach, Side = HalfWidth };
        float nearest = float.PositiveInfinity;
        foreach (Other o in others)
        {
            if (!Minds(o)) continue;
            Footprint now = o.Body.Footprint;
            if ((now.Middle - me.Middle).magnitude > far + TurnRadius * 2f + o.Body.Velocity.magnitude * robotSeconds) continue;
            float gapNow = AiBlockTask.Gap(me, now);
            Vector2 velocity = o.Body.Velocity;
            for (float gone = WayStep; gone < Mathf.Min(far + WayStep, nearest); gone += WayStep)
            {
                Footprint then = me, there = now;
                if (alongRoute)
                {
                    // From where it is, which may be a little to one side of the route.
                    Vector2 on = AiPurePursuit.PointAt(route, progress.along + gone);
                    then.Middle += on - AiPurePursuit.PointAt(route, progress.along);
                    Vector2 leg = on - AiPurePursuit.PointAt(route, progress.along + gone - WayStep);
                    if (leg.sqrMagnitude > 1e-6f) then.Forward = leg.normalized * sign;
                }
                else then.Middle += pose.forward * (sign * gone);
                there.Middle += velocity * Mathf.Min(gone / speed, robotSeconds);
                float gap = AiBlockTask.Gap(then, there);
                if (gap >= standOff || gap >= gapNow - Closing) continue;
                nearest = gone;
                inTheWay = o;
                break;
            }
        }
        return nearest - WayStep;
    }

    // The robot it would touch, turning on the spot from here to the right (`sign` above 0) or the left. Null: none.
    private Other TurnsInto(float sign, in AiPurePursuit.Pose pose)
    {
        var me = new Footprint { Middle = pose.position, Forward = pose.forward, Ahead = FrontReach, Behind = RearReach, Side = HalfWidth };
        foreach (Other o in others)
        {
            if (!Minds(o)) continue;
            Footprint there = o.Body.Footprint;
            if ((there.Middle - me.Middle).magnitude > TurnRadius * 2f) continue;
            float gapNow = AiBlockTask.Gap(me, there);
            foreach (float degrees in TurnLooks)
                if (Touches(Turned(me, sign * degrees * Mathf.Deg2Rad), there, gapNow)) return o;
        }
        return null;
    }

    // The robot it would touch in the next moment, driving and turning at once as it is now. Null: none.
    private Other SwingsInto(in AiPurePursuit.Command command, in AiPurePursuit.Pose pose)
    {
        // As fast as it turns now, or, from standing, as it is about to.
        float rate = Mathf.Abs(pose.yawRate) > Mathf.Abs(command.turn) * SwingFrom ? pose.yawRate : command.turn * SwingFrom;
        if (Mathf.Abs(rate) < 0.1f) return null;    // going straight: RoomAhead's
        var me = new Footprint { Middle = pose.position, Forward = pose.forward, Ahead = FrontReach, Behind = RearReach, Side = HalfWidth };
        foreach (Other o in others)
        {
            if (!Minds(o)) continue;
            Footprint now = o.Body.Footprint;
            if ((now.Middle - me.Middle).magnitude > TurnRadius * 2f + (Mathf.Abs(pose.speed) + o.Body.Velocity.magnitude) * SwingLooks[^1]) continue;
            float gapNow = AiBlockTask.Gap(me, now);
            foreach (float t in SwingLooks)
            {
                Footprint then = Turned(me, rate * t), there = now;
                then.Middle += (me.Forward + then.Forward).normalized * (pose.speed * t);
                there.Middle += o.Body.Velocity * t;
                if (Touches(then, there, gapNow)) return o;
            }
        }
        return null;
    }

    // `body` turned on the spot by `radians`, to the right above 0.
    private static Footprint Turned(Footprint body, float radians)
    {
        float c = Mathf.Cos(radians), n = -Mathf.Sin(radians);
        body.Forward = new Vector2(body.Forward.x * c - body.Forward.y * n, body.Forward.x * n + body.Forward.y * c);
        return body;
    }

    private static bool Touches(Footprint then, Footprint there, float gapNow)
    {
        float gap = AiBlockTask.Gap(then, there);
        return gap < TurnClear && gap < gapNow - 0.01f;
    }

    private static readonly float[] SwingLooks = { 0.08f, 0.16f, 0.25f };   // seconds on from now
    private const float SwingFrom = 1.6f;                                   // radians/s at full turn, from standing
    private static readonly float[] TurnLooks = { 5f, 10f, 20f };   // degrees on from here
    private const float TurnClear = 0.1f;                            // units

    // Whether to stand still for `o`: an AI robot that came onto the field first, on a route that crosses this one's
    // or comes the other way along it, near by. Not one going the same way, which the brake follows.
    private bool GivesWayTo(Other o)
    {
        bool meeting = Minds(o) && o.Driver != null && o.Driver.order < order && Time.time >= o.NoMoreUntil && Meets(o.Driver);
        if (!meeting)
        {
            o.GaveWaySince = -1f;
            return false;
        }
        if (o.GaveWaySince < 0f) o.GaveWaySince = Time.time;
        if (Time.time - o.GaveWaySince < giveWaySeconds) return true;
        o.NoMoreUntil = Time.time + giveWaySeconds;
        o.GaveWaySince = -1f;
        return false;
    }

    private bool Meets(AiDriver other)
    {
        if (!other.OnRoute || other.HeldBy != null && other.GivingWay) return false;
        if ((other.Position - Position).magnitude > MeetWithin) return false;
        Vector2 mine = WayAhead(out Vector2 myEnd), theirs = other.WayAhead(out Vector2 theirEnd);
        if (Vector2.Dot(mine, theirs) > SameWay) return false;
        return SegmentsApart(Position, myEnd, other.Position, theirEnd) < HalfWidth + other.HalfWidth + standOff;
    }

    private const float SameWay = 0.5f;     // the cosine of 60 degrees: nearer the same way than this is following

    // The way it is about to go, straightened out: to where its route is half of MeetWithin on.
    private Vector2 WayAhead(out Vector2 end)
    {
        end = AiPurePursuit.PointAt(route, Mathf.Min(progress.along + MeetWithin * 0.5f, AiPurePursuit.Length(route)));
        return (end - Position).normalized;
    }

    // The least distance between two lines on the floor, a to b and c to d. 0 when they cross.
    public static float SegmentsApart(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        static float Side(Vector2 p, Vector2 q, Vector2 r) => (q.x - p.x) * (r.y - p.y) - (q.y - p.y) * (r.x - p.x);
        static float Off(Vector2 p, Vector2 q, Vector2 r)
        {
            Vector2 way = q - p;
            float t = way.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(r - p, way) / way.sqrMagnitude) : 0f;
            return (p + way * t - r).magnitude;
        }
        if (Side(a, b, c) * Side(a, b, d) < 0f && Side(c, d, a) * Side(c, d, b) < 0f) return 0f;
        return Mathf.Min(Mathf.Min(Off(a, b, c), Off(a, b, d)), Mathf.Min(Off(c, d, a), Off(c, d, b)));
    }

    // --- Getting unstuck ------------------------------------------------------------------------

    // How far from a snag the middle of the robot is kept: half the snag (as wide as the robot), half
    // the robot, and the room it keeps from anything.
    private float SnagRadius => HalfWidth * 2f + clearance;

    private void GotSomewhere(Vector2 at)
    {
        stillAt = at;
        stillSince = Time.time;
    }

    // On a route the robot is always being told to roll or to turn, and either moves the middle of
    // its wheels: a half turn on the spot carries it most of a unit, in under a second. So one whose
    // wheels' middle has gone nowhere for stuckSeconds is being held by something.
    private bool IsStuck(Vector2 at)
    {
        if ((at - stillAt).magnitude > StuckMoves) GotSomewhere(at);
        return stuckSeconds > 0f && Time.time - stillSince > stuckSeconds;
    }

    // --- Seeing it ------------------------------------------------------------------------------

    void OnDrawGizmosSelected()
    {
        if (root == null) return;
        float y = root.transform.TransformPoint(centreLocal).y;

        if (drawGrid && grid != null)
        {
            Gizmos.color = new Color(1f, 0.2f, 0.2f, 0.35f);
            var size = new Vector3(grid.CellSize * 0.9f, 0.05f, grid.CellSize * 0.9f);
            for (int z = 0; z < grid.Height; z++)
                for (int x = 0; x < grid.Width; x++)
                {
                    if (!grid.IsBlocked(x, z)) continue;
                    Vector2 c = grid.CellCentre(x, z);
                    Gizmos.DrawCube(new Vector3(c.x, y, c.y), size);
                }
        }

        if (Reaching && State == DriveState.Driving)
        {
            Vector3 from = root.transform.TransformPoint(centreLocal);
            Vector2 f = Forward, r = new Vector2(f.y, -f.x), point = Position + r * reachPoint.x + f * reachPoint.y;
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(new Vector3(point.x, from.y, point.y), Destination);
            Gizmos.DrawSphere(new Vector3(point.x, from.y, point.y), 0.12f);
        }
        Gizmos.color = Color.red;
        foreach (Vector2 snag in snags) Gizmos.DrawWireSphere(new Vector3(snag.x, y, snag.y), SnagRadius);
        if (route.Count == 0) return;
        Gizmos.color = Color.cyan;
        for (int i = 1; i < route.Count; i++)
            Gizmos.DrawLine(new Vector3(route[i - 1].x, y, route[i - 1].y), new Vector3(route[i].x, y, route[i].y));
        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(Destination, follow.arriveWithin);
        if (State == DriveState.Driving)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawSphere(new Vector3(LastCommand.aim.x, y, LastCommand.aim.y), 0.15f);
        }
    }
}
