using System.Collections.Generic;
using UnityEngine;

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
// NOT YET (see the doc): other robots are not obstacles until it has run into one, and the route is
// not re-planned as pieces get knocked about.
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
    private readonly List<Vector2> snags = new List<Vector2>();  // where its nose was each time it stuck, this drive

    private const float StuckMoves = 0.5f;      // units that count as having got somewhere
    private const float BackOffSpeed = 4f;      // units/s
    private const float BackOffSeconds = 2.5f;  // the longest it tries to back off: something may be behind it too
    private const float SnagCost = 20f;         // a snag costs this many times extra to drive over: five cups' worth

    void Awake()
    {
        motor = GetComponentInChildren<RobotMotorController>();
        if (motor != null) root = motor.GetComponent<ArticulationBody>();
    }

    // A driver switched off mid-drive must not leave its last command on the drivetrain: the robot
    // would carry on at that throttle with nothing steering it.
    void OnDisable()
    {
        if (State == DriveState.Driving && motor != null) motor.SetManualInput(0f, 0f);
        if (State == DriveState.Driving) State = DriveState.Idle;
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

    // Stop where it is, braking, and go back to leaving the drivetrain alone.
    public void Stop()
    {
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
        grid = AiNavGrid.FromScene(HalfWidth + clearance, cellSize, BandBottom, BandTop);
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
                command = AiPurePursuit.Step(route, pose, ref progress, follow, drive);
            }
        }
        else
        {
            bool wasPivoting = progress.pivoting;
            command = AiPurePursuit.Step(route, pose, ref progress, follow, drive);

            // Off the route, with a route that no longer starts where the robot is. Two ways there:
            // shoved or slid a long way wide of it, when the way back may not be a straight line any
            // more; and having just turned on the spot, which leaves it pointing down a line it is no
            // longer standing on.
            bool farOff = command.offRoute > replanWhenOff && Time.time >= nextReplan;
            bool turnedOff = wasPivoting && !progress.pivoting && command.offRoute > replanAfterPivotWhenOff;
            if (!command.arrived && (farOff || turnedOff))
            {
                if (!Plan()) return;
                command = AiPurePursuit.Step(route, pose, ref progress, follow, drive);
            }

            if (!command.arrived && IsStuck(pose.position))
            {
                if (BackedOff >= unstickTries)
                {
                    route.Clear();
                    motor.SetManualInput(0f, 0f);
                    State = DriveState.Stuck;
                    return;
                }
                BackedOff++;
                BackingOff = true;
                backingSince = Time.time;
                snags.Add(pose.position + forward * FrontReach);
                backTo = pose.position - forward * (RearReach + backOff);
            }
        }

        if (command.arrived && new Vector2(velocity.x, velocity.z).magnitude < stoppedBelow)
        {
            LastCommand = command;
            motor.SetManualInput(0f, 0f);
            State = DriveState.Arrived;
            return;
        }

        LastCommand = command;
        motor.SetManualInput(command.throttle, command.turn);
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
