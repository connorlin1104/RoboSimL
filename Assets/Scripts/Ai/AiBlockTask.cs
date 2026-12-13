using System.Collections.Generic;
using UnityEngine;
using static MatchRules;

// Blocks: stands between an opponent that is carrying something and the goal it is heading for, its
// nose to the opponent, and pushes back when it is pushed.
//
// Slice 3f of Docs/Autonomous-Opponents.md, the fourth task controller.
//
// HOW ONE 654V_v3 STOPS ANOTHER (measured 12-11, AiBlockProbe, LiteScene):
//   - Driven into at full throttle for 3 s: parked SIDE-ON it was shoved 10.9 units (six omni wheels do
//     not hold sideways); parked NOSE-ON it was spun 105 degrees out of the way; nose-on and DRIVING BACK
//     it held, and pushed the other robot 2.6 units back. So it faces the opponent and drives back into
//     it while they touch. Braking is not blocking.
//   - The other robot, scoring (AiScore), lowers with the middle of its wheels 2.33 from the goal's axis,
//     facing straight out, after lining up 5.3 out. Parked where it stands to score, broadside or
//     nose-out, the other robot never lowered: it stuck backing in and gave up (8.5 and 9.1 s). With
//     nobody in the way it scored in 11.3 s.
//   So it stands guardRadius out from the goal's axis on the line to the opponent, tail to the goal and
//   nose to the opponent. That covers both where the opponent lines up and where it scores, and leaves
//   it room to turn on the spot (its corners swing 3.35 out; the goal's solid at its height is within 0.6
//   of the axis).
//
// WHICH OPPONENT, AND WHICH GOAL:
//   - An opponent is a robot of the other alliance carrying a piece (in any intake or claw).
//   - It is heading for the goal it may score on where what it carries is worth something to it, the
//     nearest along the way it is going (HeadingCost: the distance, stretched by how far off its heading
//     the goal lies). A goal it is already thought to be heading for is kept until another is clearly
//     nearer (stickWith), so a robot weaving about does not swing the guess back and forth.
//   - Worth: what the first piece it carries would do on that goal for THEM, landed whichever way up is
//     better for them (AiGoalValue.Best from their side): their points plus the points it takes from us.
//     What a block saves us, if it works.
//
// THE RULES IT KEEPS (the public manual, v1.1; Connor's copy is v2.1):
//   - SG9, alliance goals are protected: never the opponent's alliance goal ("strategically covering the
//     Goal" is an interaction). An opponent heading there is left alone. The opponent may not score on
//     ours, so that leaves the neutral goals and the Midfield goal.
//   - SG13, Load Zones are protected: an opponent at least partly in its own Load Zone is left alone, and
//     it never guards from inside an opposing Load Zone (a loader's tape out to the wall).
//   - GG17, no Holding for more than a 3-count, and not the same robot again for a 5-count. A count
//     starts when it touches an opponent that is itself against something fixed (the perimeter, a goal,
//     a loader) at its far end from this robot, so it cannot drive away: Pinning. A wall along its side,
//     or at a corner with its far end open, does not count. Pushing
//     a robot that can back away is not Holding (the Q&A). The count runs on until the two are a tile
//     (2 ft) apart or either has moved a tile from where it began; inside the
//     5-count a new hold carries on the old count. "Holding only becomes a Violation if a referee
//     exceeds a three-count before the Robots separate": the count runs on after the touching stops, so
//     it must be a tile away within the 3 s. Touching a robot against something fixed, it does not drive
//     into it; at holdLimit (1 s) it backs off a tile and a unit, the way that is clear of anything fixed
//     (straight back is usually the goal it guards: the session caught it backing into one and the count
//     running 10 s), then leaves that robot alone for handsOffSeconds.
//   - SG10, nothing knocked off a neutral goal: it pushes only from between the opponent and the goal,
//     so it pushes them away from it; too late to get between (lateWithin), it leaves them alone.
//   - SG7, no defence in the autonomous period: the game has no autonomous period yet.
//
// THE LOOP: look (every lookEvery); choose the opponent worth the most a second (Rate, for the chooser
// to come); drive to its guard spot (DriveTo while far, Reach close in); on it, turn its nose to the
// opponent (Swing); touching and shoved GiveBeforePushing back off the spot towards the goal, push (Reach
// at the opponent, flat out) until back on the spot. It never pushes a robot further than its spot: that
// is not defending the goal, and on the spot it can touch a parked opponent just by turning (the session
// caught it pushing one, backing off and pushing again). Looking again, an opponent that put
// down what it carried, went into its Load Zone, turned for its own alliance goal or got too near its
// goal with this robot not between ends the block.
//
// PINNING ON PURPOSE (pinOnPurpose; Connor 12-12: "i kind of want the opponent to temporarily intentionally
// pin me against wall. i want to be able to record it"). A test mode, not something the chooser picks: the
// nearest opponent, carrying or not, is pushed against the nearest perimeter wall, nose first, square to the
// wall; held there pinSeconds once it is against the wall (whichever of its sides; the GG17 Pinning reading
// above only counts its far end, and a robot pushed broadside into a wall would never count); then backed a
// tile and a unit off, hands off for handsOffSeconds, and again. Backing a tile off a robot against a wall took
// 1.45 s (AiPinSessionValidation, 12-12), so pinSeconds 1.3 gets it a tile away inside the 3-count.
//
// It moves the robot only through AiDriver. Every AI robot has one (AiRobot.MakeAi adds it). Off until
// Begin.
//
// NOT YET: choosing between this and the other tasks (3g, the chooser); two opponents at once; how well
// it blocks a person (only an AI opponent has been measured); trapping in a corner (only pinning against
// something fixed is counted); the autonomous period.
[DefaultExecutionOrder(-30)]
[DisallowMultipleComponent]
public class AiBlockTask : MonoBehaviour, AiChooser.ITask
{
    public enum TaskState
    {
        Off,            // not playing
        Waiting,        // no opponent worth blocking: it looks again every lookEvery seconds
        Going,          // driving to the guard spot
        Guarding,       // at the guard spot or closing on it, its nose to the opponent
        Pushing,        // shoved back off its spot by the opponent it touches: driving into it until back on the spot
        BackingOff,     // GG17: it held the opponent holdLimit seconds, and backs a tile away
        HandsOff,       // GG17: it may not hold that robot again yet, so it stands still
    }

    [Header("Where it stands")]
    [Tooltip("From the goal's axis to the middle of its wheels, on the line to the opponent. Measured: the opponent lines " +
             "up 5.3 out and scores 2.33 out; it needs 3.35 + the goal's 0.6 to turn on the spot.")]
    public float guardRadius = 4.5f;
    [Tooltip("Farther than this from the guard spot, in units, it drives a route there; nearer, it reaches straight for it.")]
    public float routeWhenFarther = 3f;
    [Tooltip("A route is planned again once the guard spot has moved this far, in units.")]
    public float replanWhenMoved = 1.5f;
    [Tooltip("Within this of the guard spot, in units, it stops closing and turns its nose to the opponent.")]
    public float onSpotWithin = 0.6f;
    [Tooltip("Within this of the guard spot, in units, it counts as between the opponent and the goal.")]
    public float betweenWithin = 1.5f;
    [Tooltip("How fast it closes on the guard spot when it is near, in units/s.")]
    public float guardSpeed = 4f;
    [Tooltip("How far, in units, its nose may be off the opponent before it turns to face it again.")]
    public float faceWithin = 0.4f;
    [Tooltip("How fast it turns to face the opponent, degrees/s.")]
    public float faceRate = 120f;
    [Tooltip("An opponent nearer its goal than this, in units, with this robot not between, is too late to block.")]
    public float lateWithin = 6.5f;

    [Header("Reading the opponent")]
    [Tooltip("An opponent slower than this, in units/s, is heading for its nearest goal; faster, the nearest along its way.")]
    public float movingAbove = 1f;
    [Tooltip("The goal it is thought to be heading for is kept until another costs less than this fraction of it.")]
    [Range(0.1f, 1f)] public float stickWith = 0.8f;
    [Tooltip("How often it looks at the opponents again, in seconds.")]
    public float lookEvery = 0.5f;
    [Tooltip("The robot's average speed along a route, in units/s: route lengths over this are the driving seconds.")]
    public float routeSpeed = 6f;
    [Tooltip("How long a block lasts, in seconds, for what it is worth a second.")]
    public float blockSeconds = 10f;
    [Tooltip("How often a block stops the score, 0 to 1, for what it is worth.")]
    [Range(0f, 1f)] public float blockOdds = 0.5f;

    [Header("The rules")]
    [Tooltip("GG17 allows a 3-count, and the count runs until the robots are a tile apart: it backs off after this many seconds " +
             "of a count, leaving the rest of the 3 s to get a tile away (about 1.5 s: a turn and 7 units).")]
    public float holdLimit = 1f;
    [Tooltip("GG17: after a count it may not hold the same robot for a 5-count. Seconds it stands still.")]
    public float handsOffSeconds = 5f;
    [Tooltip("A foam tile, 2 ft, in units: the count ends when the robots are this far apart or either has moved this far.")]
    public float tile = 6.1f;
    [Tooltip("Footprints nearer than this, in units, are touching.")]
    public float touchingWithin = 0.15f;
    [Tooltip("How fast it backs off, in units/s (v3's top speed is 17.4).")]
    public float backOffSpeed = 12f;
    [Tooltip("The longest backing off may take, in seconds.")]
    public float backOffLimit = 3f;
    [Tooltip("An opponent it was too late for is left alone this long, in seconds.")]
    public float forgetSeconds = 3f;

    [Header("Pinning on purpose (a test mode: see the header)")]
    [Tooltip("Pin the nearest opponent against the nearest wall on purpose and hold it there pinSeconds, then back a tile " +
             "off, wait handsOffSeconds, and again. Off: it blocks.")]
    public bool pinOnPurpose;
    [Tooltip("How long it holds an opponent against the wall, in seconds. GG17 allows a 3-count until the robots are a tile " +
             "apart; backing off a tile takes it about 1.5 s.")]
    public float pinSeconds = 1.3f;
    [Tooltip("How fast it pushes an opponent to the wall, in units/s (v3's top speed is 17.4).")]
    public float pinSpeed = 10f;
    [Tooltip("Units of floor between its front and the opponent at the spot it lines up from.")]
    public float pinRunUp = 1.5f;
    [Tooltip("An opponent nearer the wall than this, in units, from its nearest side, is against it.")]
    public float againstWallWithin = 0.4f;

    public TaskState State { get; private set; } = TaskState.Off;
    // Pinning on purpose: the opponent is against the wall with this robot touching it, and since when (Time.time).
    public bool AgainstWall { get; private set; }
    public float PinnedSince { get; private set; } = -1f;
    // ...and each pin it has held, oldest first: how long, and how long the GG17 count ran.
    public struct PinRecord
    {
        public float Start, Held, Count;
        public string Wall;
    }
    public IReadOnlyList<PinRecord> Pins => pins;
    public GameObject Opponent => seen != null && seen.Robot != null ? seen.Robot.gameObject : null;
    public GoalStack Goal { get; private set; }
    public Vector2 Spot { get; private set; }
    public int Worth { get; private set; }
    // The opponent's footprint is within touchingWithin of this robot's, and whether it is also against
    // something fixed: both read every step while blocking.
    public bool Touching { get; private set; }
    public bool Pinned { get; private set; }
    // The GG17 count on the robot it is blocking, in seconds; 0 when none is running.
    public float Holding => seen != null && counts.TryGetValue(seen.Robot, out HoldCount c) && c.Counting ? c.Elapsed : 0f;
    // The longest any count has reached since Begin: what the checks hold to the 3-count.
    public float LongestHold { get; private set; }
    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    // One opponent as the choice sees it.
    public struct Option
    {
        public int Worth;           // what it would add for them, theirs and ours together
        public float Seconds;       // to get to the guard spot, plus blockSeconds
        public float Odds;          // how often a block stops it
        public float Rate => Seconds > 0f ? Worth * Odds / Seconds : 0f;
    }

    // --- Pure arithmetic (AiBlockTaskValidation checks these) -------------------------------------

    // How much farther a goal off an opponent's way counts: square to its way 1 + OffHeading times as far,
    // straight behind it 1 + 2 OffHeading.
    public const float OffHeading = 2f;

    // How far `goal` is from an opponent at `at` going `velocity`, stretched by how far off its way it
    // lies. Slower than `movingAbove`, just the distance.
    public static float HeadingCost(Vector2 at, Vector2 velocity, Vector2 goal, float movingAbove)
    {
        Vector2 to = goal - at;
        float d = to.magnitude;
        if (velocity.magnitude < movingAbove || d < 1e-4f) return d;
        float cos = Vector2.Dot(velocity.normalized, to / d);
        return d * (1f + OffHeading * (1f - cos));
    }

    // The goal an opponent is heading for, of those marked `candidate`: the cheapest by HeadingCost, but
    // `current` is kept unless the cheapest costs less than `stickWith` of it. -1 when there is none.
    public static int HeadingFor(Vector2 at, Vector2 velocity, IReadOnlyList<Vector2> goals, IReadOnlyList<bool> candidate,
        int current, float movingAbove, float stickWith)
    {
        int best = -1;
        float bestCost = float.PositiveInfinity;
        for (int i = 0; i < goals.Count; i++)
        {
            if (!candidate[i]) continue;
            float cost = HeadingCost(at, velocity, goals[i], movingAbove);
            if (cost < bestCost) { bestCost = cost; best = i; }
        }
        if (best >= 0 && current >= 0 && current < goals.Count && current != best && candidate[current] &&
            bestCost >= stickWith * HeadingCost(at, velocity, goals[current], movingAbove))
            return current;
        return best;
    }

    // Where it stands: `radius` out from the goal's axis on the line to the opponent.
    public static Vector2 GuardSpot(Vector2 goal, Vector2 opponent, float radius)
    {
        Vector2 out_ = opponent - goal;
        return goal + (out_.sqrMagnitude > 1e-8f ? out_.normalized : Vector2.right) * radius;
    }

    // A robot's footprint on the floor: the box about its middle, along the way it drives.
    public struct Footprint
    {
        public Vector2 Middle, Forward;
        public float Ahead, Behind, Side;

        public void Corners(Vector2[] into)
        {
            Vector2 f = Forward, r = new Vector2(f.y, -f.x);
            into[0] = Middle + f * Ahead + r * Side;
            into[1] = Middle + f * Ahead - r * Side;
            into[2] = Middle - f * Behind - r * Side;
            into[3] = Middle - f * Behind + r * Side;
        }
    }

    private static readonly Vector2[] CornersA = new Vector2[4], CornersB = new Vector2[4];

    // The gap between two footprints, in units: the widest separation along any of their four sides'
    // directions (separating axes). Negative when they overlap.
    public static float Gap(Footprint a, Footprint b)
    {
        a.Corners(CornersA);
        b.Corners(CornersB);
        Vector2 fa = a.Forward, fb = b.Forward;
        return Mathf.Max(Mathf.Max(Apart(CornersA, CornersB, fa), Apart(CornersA, CornersB, new Vector2(fa.y, -fa.x))),
                         Mathf.Max(Apart(CornersA, CornersB, fb), Apart(CornersA, CornersB, new Vector2(fb.y, -fb.x))));
    }

    // Whether a footprint reaches into a box on the floor (a Load Zone): x across [min.x, max.x], z (y here)
    // across [min.y, max.y].
    public static bool Overlaps(Footprint a, Rect zone)
    {
        a.Corners(CornersA);
        CornersB[0] = new Vector2(zone.xMin, zone.yMin);
        CornersB[1] = new Vector2(zone.xMax, zone.yMin);
        CornersB[2] = new Vector2(zone.xMax, zone.yMax);
        CornersB[3] = new Vector2(zone.xMin, zone.yMax);
        Vector2 f = a.Forward;
        return Apart(CornersA, CornersB, Vector2.right) < 0f && Apart(CornersA, CornersB, Vector2.up) < 0f &&
               Apart(CornersA, CornersB, f) < 0f && Apart(CornersA, CornersB, new Vector2(f.y, -f.x)) < 0f;
    }

    private static float Apart(Vector2[] a, Vector2[] b, Vector2 axis)
    {
        float aMin = float.PositiveInfinity, aMax = float.NegativeInfinity, bMin = float.PositiveInfinity, bMax = float.NegativeInfinity;
        for (int i = 0; i < 4; i++)
        {
            float pa = Vector2.Dot(a[i], axis), pb = Vector2.Dot(b[i], axis);
            aMin = Mathf.Min(aMin, pa); aMax = Mathf.Max(aMax, pa);
            bMin = Mathf.Min(bMin, pb); bMax = Mathf.Max(bMax, pb);
        }
        return Mathf.Max(bMin - aMax, aMin - bMax);
    }

    // A Load Zone: a loader's tape, out to the walls it stands against (the manual: "bounded by the inner
    // edges of the Field Perimeter and the outer edges of the tape lines surrounding each Loader"). Every
    // side of the tape within ToWall of a wall reaches the wall: a loader in a corner has two.
    public const float ToWall = 1.5f;

    public static Rect LoadZone(Bounds tape, float minX, float maxX, float minZ, float maxZ)
    {
        float xMin = tape.min.x, xMax = tape.max.x, zMin = tape.min.z, zMax = tape.max.z;
        if (xMin - minX <= ToWall) xMin = minX;
        if (maxX - xMax <= ToWall) xMax = maxX;
        if (zMin - minZ <= ToWall) zMin = minZ;
        if (maxZ - zMax <= ToWall) zMax = maxZ;
        return Rect.MinMaxRect(xMin, zMin, xMax, zMax);
    }

    // What a piece an opponent carries would do for `them` on a goal with this stack: theirs plus what it
    // takes from us, landed whichever way up is better for them. 0 when it does not go there (a pin on a
    // pin, a cup on the empty pocket).
    private static readonly List<StackPiece> One = new List<StackPiece> { default };
    public static int WorthTo(IReadOnlyList<StackPiece> stack, StackPiece piece, Alliance yellowOwner, Alliance them)
    {
        One[0] = piece;
        return AiLoadTask.Goes(One, stack) ? AiGoalValue.Best(stack, piece, true, yellowOwner, them, out _).Net : 0;
    }

    // A goal it may guard against `them` (SG9): one they may score on that is not their alliance goal —
    // a neutral goal or the Midfield goal.
    public static bool MayGuard(string goalName, Alliance them)
        => AiGoalValue.MayScoreOn(goalName, them) && AiGoalValue.AllianceGoalOf(goalName) != them;

    // The GG17 count on one opponent.
    public struct HoldCount
    {
        public bool Counting;
        public float Elapsed;           // seconds counted
        public float HandsOffUntil;     // a hold before this carries on the last count
        private Vector2 usFrom, themFrom;
        private float last;

        // One look. `holding`: touching the opponent while it is against something fixed. `apart`: the gap
        // between the two robots. A count starts on a hold and runs on, touching or not, until they are a
        // tile apart or either has moved a tile from where it began; then the 5-count begins, and a hold
        // inside it carries on from where the count ended.
        public void Step(float now, bool holding, float apart, Vector2 us, Vector2 them, float tile, float handsOff)
        {
            if (Counting)
            {
                if (apart >= tile || (us - usFrom).magnitude >= tile || (them - themFrom).magnitude >= tile)
                {
                    Counting = false;
                    HandsOffUntil = now + handsOff;
                    return;
                }
                Elapsed += now - last;
                last = now;
                return;
            }
            if (!holding) return;
            if (now >= HandsOffUntil) Elapsed = 0f;
            Counting = true;
            usFrom = us;
            themFrom = them;
            last = now;
        }
    }

    // --- The robot ----------------------------------------------------------------------------------

    private const int LogLength = 200;
    private const float BetweenToPush = 45f;    // degrees its nose may be off the opponent for it to push
    // It pushes back only to win back ground: once shoved this far off its spot towards the goal, and
    // until it is back on the spot. Never to shove a robot further than that. (The spot leaves the noses
    // 0.54 apart with the opponent 10 from the goal, so a corner swung round on the spot can touch it:
    // pushing on every touch pushed a parked robot, then backed off, then pushed again.)
    private const float GiveBeforePushing = 0.3f;
    private const float PushPast = 6f;          // it pushes at a point this far beyond the opponent's middle
    private const float PushSpeed = 20f;        // units/s asked of the push: flat out
    private const float ReachAgainWhenMoved = 0.3f;
    private const float FaceAgainWhenMoved = 0.5f;
    private const float FixedBandAbove = 0.3f;
    private const float FaceInset = 0.3f;       // the opponent's far end is searched for something fixed from this far inside it
    // Backing off: the ways tried, in degrees off straight away from the opponent, the first clear one
    // taken; checked with its own footprint (plus BackOffClearance) every BackOffCheckEvery units from
    // BackOffCheckFrom out.
    private static readonly float[] BackOffAngles = { 0f, 30f, -30f, 60f, -60f, 90f, -90f };
    private const float BackOffClearance = 0.2f, BackOffCheckEvery = 1f, BackOffCheckFrom = 1.5f;  // the "against something fixed" box starts this far above the opponent's lowest point

    private AiDriver driver;
    private FieldLayout layout;
    private Alliance us, them;
    private readonly List<string> log = new List<string>();
    private readonly Dictionary<RobotAlliance, Seen> known = new Dictionary<RobotAlliance, Seen>();
    private readonly Dictionary<RobotAlliance, HoldCount> counts = new Dictionary<RobotAlliance, HoldCount>();
    private readonly Dictionary<RobotAlliance, float> leftAlone = new Dictionary<RobotAlliance, float>();
    private readonly List<(Alliance alliance, Rect zone)> zones = new List<(Alliance, Rect)>();
    private Seen seen;
    private float since, lookedAt, handsOffUntil;
    private string waitingFor = "";

    private enum Move { None, Route, Reach, Swing, Push, Back, Stand }
    private readonly List<PinRecord> pins = new List<PinRecord>();
    private Vector2 inward;             // pinning: from the wall it is pushing to, into the field
    private string wallName = "";
    private const float LinedUpWithin = 1f;         // units off the spot it pushes from that count as there
    private const float SlippedFrom = 40f;          // degrees: the opponent this far off the line to the wall has slipped
    private const float PinPast = 2f;               // units past the wall a push aims, so nothing slows it
    private Move move;
    private bool pushing;
    private Vector2 movedFor;
    private float movedAt;

    // The field, read for the choice.
    private readonly List<GoalStack> goals = new List<GoalStack>();
    private readonly List<Vector2> goalAt = new List<Vector2>();
    private readonly List<List<StackPiece>> stacks = new List<List<StackPiece>>();
    private readonly List<Alliance> owners = new List<Alliance>();
    private readonly List<int> worth = new List<int>();
    private readonly List<bool> candidate = new List<bool>();
    private readonly List<Rigidbody> carried = new List<Rigidbody>();
    private readonly List<Rigidbody> scratch = new List<Rigidbody>();
    private float[] fromRobot = new float[0];
    private AiNavGrid grid;
    private static Collider[] hits = new Collider[64];

    // An opponent as this task sees it: where it is, which way it drives, how big it is, what it carries.
    private sealed class Seen
    {
        public RobotAlliance Robot;
        public RobotMotorController Motor;
        public ArticulationBody Root;
        public Vector3 MiddleLocal;     // the middle of its footprint, in its root's frame
        public float HalfLength, HalfWidth, Low, High;  // footprint about the middle; Low/High above the root
        public IntakePull[] Intakes;
        public ClawGrab[] Claws;
        public int Heading = -1;        // the goal (index into goals) it is thought to be heading for

        public Vector2 Middle
        {
            get
            {
                Vector3 m = Root != null ? Root.transform.TransformPoint(MiddleLocal) : Robot.transform.position;
                return new Vector2(m.x, m.z);
            }
        }

        public Vector2 Forward
        {
            get
            {
                Vector3 f = Motor != null ? Motor.DriveForwardWorld : Robot.transform.forward;
                var flat = new Vector2(f.x, f.z);
                return flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector2.up;
            }
        }

        public Vector2 Velocity => Root != null ? new Vector2(Root.linearVelocity.x, Root.linearVelocity.z) : Vector2.zero;

        public Footprint Footprint => new Footprint { Middle = Middle, Forward = Forward, Ahead = HalfLength, Behind = HalfLength, Side = HalfWidth };
    }

    void Awake()
    {
        driver = GetComponent<AiDriver>();
    }

    // Switched off part-way, it must not leave the robot doing what it was asked.
    void OnDisable()
    {
        if (State != TaskState.Off) Stop();
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Start playing. False if this robot cannot: no driver, no alliance, or no field. `forget`: start afresh,
    // forgetting the robots it has seen, held and given up on; false is the chooser starting it again in a
    // match (a GG17 count still running carries on).
    public bool Begin(bool forget = true)
    {
        if (!Ready())
        {
            Say("cannot play: this robot has no driver or no alliance, or there is no field");
            return false;
        }
        if (forget)
        {
            known.Clear();
            self = null;
            counts.Clear();
            leftAlone.Clear();
            LongestHold = 0f;
            pins.Clear();
        }
        pushing = false;
        PinnedSince = -1f;
        AgainstWall = false;
        Say(pinOnPurpose ? $"pinning on purpose for {us}, {pinSeconds:F1} s a pin" : forget ? $"blocking for {us}" : $"blocking for {us} again");
        Decide();
        return true;
    }

    // What it would do now and what that is worth a second, with nothing done: the chooser's question
    // (AiChooser). The same reading of the opponents as Decide.
    public AiChooser.Offer Price()
    {
        if (!Ready()) return AiChooser.Offer.Nothing("this robot cannot block");
        ReadGoals();
        FloodFromRobot();
        Seen best = null;
        Option bestOption = default;
        int bestGoal = -1;
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot == null || robot.Alliance != them) continue;
            Seen o = See(robot);
            if (o == null) continue;
            int goal = Assess(o, out Option option, out _);
            if (goal < 0 || (best != null && option.Rate <= bestOption.Rate)) continue;
            best = o;
            bestOption = option;
            bestGoal = goal;
        }
        if (best == null) return AiChooser.Offer.Nothing($"no {them} robot is worth blocking");
        return new AiChooser.Offer
        {
            Rate = bestOption.Rate, Points = bestOption.Worth * bestOption.Odds, Seconds = bestOption.Seconds,
            What = $"{best.Robot.name} on its way to {goals[bestGoal].name}",
        };
    }

    public bool Idle => State == TaskState.Off || State == TaskState.Waiting;

    // Stopping it now leaves nothing half done: see MayStopIn.
    public bool MayStop => MayStopIn(State, Touching && Pinned);

    // Any time, but while it touches a robot it is pinning (a GG17 count is running) and while it backs a
    // tile off one it held: walking away from either is not getting a tile away within the count.
    public static bool MayStopIn(TaskState state, bool pinning)
        => state != TaskState.BackingOff && !pinning;

    private bool Ready()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        us = RobotAlliance.Of(this);
        them = AiGoalValue.Other(us);
        if (driver == null || us == Alliance.None) return false;
        if (layout == null)
        {
            if (!FieldLayout.TryBuild(out layout)) return false;
            ReadZones();
        }
        return true;
    }

    // Stop playing, where it is.
    public void Stop()
    {
        if (State != TaskState.Off && driver != null) driver.Stop();
        move = Move.None;
        pushing = false;
        State = TaskState.Off;
    }

    // An opponent it has given up on lately.
    public bool IsLeftAlone(GameObject robot)
    {
        RobotAlliance r = robot != null ? robot.GetComponent<RobotAlliance>() : null;
        return r != null && leftAlone.TryGetValue(r, out float until) && Time.time < until;
    }

    void FixedUpdate()
    {
        if (State == TaskState.Off) return;
        WatchHolding();
        switch (State)
        {
            case TaskState.Waiting: if (Time.time - since >= lookEvery) Decide(); break;
            case TaskState.Going:
            case TaskState.Guarding:
            case TaskState.Pushing: if (pinOnPurpose) Pin(); else Guard(); break;
            case TaskState.BackingOff: BackingOff(); break;
            case TaskState.HandsOff: if (Time.time >= handsOffUntil) Decide(); break;
        }
    }

    // --- Choosing ------------------------------------------------------------------------------------

    private void Decide()
    {
        since = lookedAt = Time.time;
        move = Move.None;
        if (pinOnPurpose) { DecidePin(); return; }
        ReadGoals();
        FloodFromRobot();

        Seen best = null;
        Option bestOption = default;
        int bestGoal = -1;
        var why = new List<string>();
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot == null || robot.Alliance != them) continue;
            Seen o = See(robot);
            if (o == null) continue;
            int goal = Assess(o, out Option option, out string not);
            if (goal < 0) { why.Add($"{o.Robot.name} {not}"); continue; }
            if (best == null || option.Rate > bestOption.Rate)
            {
                best = o;
                bestOption = option;
                bestGoal = goal;
            }
        }

        if (best == null)
        {
            if (driver.State == AiDriver.DriveState.Driving) driver.Stop();
            seen = null;
            Goal = null;
            Worth = 0;
            State = TaskState.Waiting;
            string reason = why.Count > 0 ? string.Join("; ", why) : $"there is no {them} robot";
            if (reason != waitingFor) Say("waiting: " + reason);
            waitingFor = reason;
            return;
        }
        waitingFor = "";
        bool same = seen == best && Goal == goals[bestGoal];
        seen = best;
        Goal = goals[bestGoal];
        Worth = bestOption.Worth;
        Spot = GuardSpot(goalAt[bestGoal], best.Middle, guardRadius);
        if (!same) Say($"blocking {best.Robot.name} on its way to {Goal.name} (worth {Worth} to it there): guarding from ({Spot.x:F1}, {Spot.y:F1})");
        State = TaskState.Going;
    }

    // Whether `o` is worth blocking, and on which goal: -1 and why not, or the goal's index and what a block is worth.
    private int Assess(Seen o, out Option option, out string not)
    {
        option = default;
        not = "";
        if (leftAlone.TryGetValue(o.Robot, out float until) && Time.time < until) { not = "was too far on its way lately"; return -1; }
        Carried(o, carried);
        if (carried.Count == 0) { not = "is carrying nothing"; return -1; }
        if (InZone(o.Footprint, them)) { not = "is in its Load Zone (SG13)"; return -1; }

        // What the first piece it carries would do on each goal it may score on, for them.
        Rigidbody first = carried[0];
        Vector3 up = first.rotation * PieceUp(first);
        bool read = PieceHalves.TryStackPiece(first, up, out StackPiece piece);
        for (int j = 0; j < goals.Count; j++)
        {
            int w = read && AiGoalValue.MayScoreOn(goals[j].name, them) ? WorthTo(stacks[j], piece, owners[j], them) : 0;
            worth[j] = w;
            candidate[j] = w > 0;
        }
        int goal = HeadingFor(o.Middle, o.Velocity, goalAt, candidate, o.Heading, movingAbove, stickWith);
        o.Heading = goal;
        if (goal < 0) { not = read ? "has nothing worth anything to it on any goal" : "carries a piece that cannot be read"; return -1; }
        if (!MayGuard(goals[goal].name, them)) { not = $"is heading for its own alliance goal {goals[goal].name} (SG9)"; return -1; }

        Vector2 spot = GuardSpot(goalAt[goal], o.Middle, guardRadius);
        if (InZone(new Footprint { Middle = spot, Forward = Vector2.up, Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth }, them))
        {
            not = "would have to be guarded from inside its Load Zone (SG13)";
            return -1;
        }
        if (TooLate(o.Middle, goalAt[goal], spot)) { not = $"is too near {goals[goal].name} to get between"; return -1; }

        float seconds = Cost(spot) / Mathf.Max(routeSpeed, 0.1f) + blockSeconds;
        option = new Option { Worth = worth[goal], Seconds = seconds, Odds = blockOdds };
        return goal;
    }

    private bool TooLate(Vector2 opponent, Vector2 goal, Vector2 spot)
        => (opponent - goal).magnitude < lateWithin && (driver.Position - spot).magnitude > betweenWithin;

    // --- Blocking ------------------------------------------------------------------------------------

    private void Guard()
    {
        if (seen == null || seen.Robot == null || Goal == null) { Decide(); return; }

        // Look again: is it still worth it, and still the same goal?
        if (Time.time - lookedAt >= lookEvery)
        {
            lookedAt = Time.time;
            ReadGoals();
            int goal = Assess(seen, out Option option, out string not);
            if (goal < 0)
            {
                if (not.StartsWith("is too near")) leftAlone[seen.Robot] = Time.time + forgetSeconds;
                Say($"{seen.Robot.name} {not}: block over");
                driver.Stop();
                seen = null;
                Decide();
                return;
            }
            if (goals[goal] != Goal) Say($"{seen.Robot.name} is heading for {goals[goal].name} now");
            Goal = goals[goal];
            Worth = option.Worth;
        }

        Vector2 at = driver.Position, opponent = seen.Middle, goalPos = Flat(FieldLayout.PositionOf(Goal));
        Spot = GuardSpot(goalPos, opponent, guardRadius);
        float off = (Spot - at).magnitude;
        bool nearerTheGoal = (at - goalPos).magnitude < (opponent - goalPos).magnitude;
        Vector2 toThem = opponent - at;
        bool facing = Vector2.Angle(driver.Forward, toThem) <= BetweenToPush;

        // Touching a robot that is against something fixed: driving on into it is Pinning (GG17). It stands
        // while the count runs, and backs off at holdLimit (WatchHolding).
        if (Touching && Pinned)
        {
            pushing = false;
            State = TaskState.Guarding;
            if (move != Move.Stand)
            {
                driver.Stop();
                move = Move.Stand;
            }
            return;
        }

        // How far it is ahead of the spot, towards the opponent; below zero, shoved back towards the goal.
        float ahead = Vector2.Dot(at - Spot, toThem.normalized);
        if (!Touching || !nearerTheGoal || !facing || ahead >= 0f) pushing = false;
        else if (ahead < -GiveBeforePushing) pushing = true;
        if (pushing)
        {
            State = TaskState.Pushing;
            Vector2 past = opponent + toThem.normalized * PushPast;
            if (move != Move.Push || (past - movedFor).magnitude > ReachAgainWhenMoved)
            {
                driver.Reach(new Vector2(0f, driver.FrontReach), new Vector3(past.x, 0f, past.y), PushSpeed);
                move = Move.Push;
                movedFor = past;
            }
            return;
        }

        if (off > routeWhenFarther)
        {
            State = TaskState.Going;
            bool driving = driver.State == AiDriver.DriveState.Driving;
            // A route is planned at most every lookEvery: a spot the route ends short of must not be
            // planned for again every step.
            if ((move != Move.Route || !driving || (Spot - movedFor).magnitude > replanWhenMoved) &&
                (move != Move.Route || Time.time - movedAt >= lookEvery))
            {
                driver.DriveTo(new Vector3(Spot.x, 0f, Spot.y));
                move = Move.Route;
                movedFor = Spot;
                movedAt = Time.time;
            }
            return;
        }

        State = TaskState.Guarding;
        if (off > onSpotWithin)
        {
            bool reaching = driver.State == AiDriver.DriveState.Driving && driver.Reaching;
            if (move != Move.Reach || !reaching || (Spot - movedFor).magnitude > ReachAgainWhenMoved)
            {
                bool behind = driver.BodyPoint(new Vector3(Spot.x, 0f, Spot.y)).y < 0f;
                driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(Spot.x, 0f, Spot.y), guardSpeed);
                move = Move.Reach;
                movedFor = Spot;
            }
            return;
        }

        // On the spot: nose to the opponent. Turned again when the opponent has moved, or when something
        // has turned the robot off it since.
        bool swinging = driver.State == AiDriver.DriveState.Driving && driver.Swinging;
        Vector2 seenFrom = driver.BodyPoint(new Vector3(opponent.x, 0f, opponent.y));
        bool offIt = Mathf.Abs(Mathf.Atan2(seenFrom.x, seenFrom.y)) * 3f > 2f * faceWithin;
        if (move != Move.Swing || (opponent - movedFor).magnitude > FaceAgainWhenMoved || (!swinging && offIt))
        {
            driver.Swing(new Vector2(0f, 3f), new Vector3(opponent.x, 0f, opponent.y), faceWithin, faceRate);
            move = Move.Swing;
            movedFor = opponent;
        }
    }

    // Every step while blocking: is it touching the opponent, is the opponent against something fixed,
    // and the GG17 count.
    private void WatchHolding()
    {
        if (seen == null || seen.Robot == null)
        {
            Touching = Pinned = false;
            return;
        }
        Footprint mine = new Footprint
        {
            Middle = driver.Position, Forward = driver.Forward,
            Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth,
        };
        Footprint theirs = seen.Footprint;
        float apart = Gap(mine, theirs);
        Touching = apart < touchingWithin;
        Pinned = Touching && AgainstSomethingFixed(seen, mine.Middle);

        counts.TryGetValue(seen.Robot, out HoldCount count);
        bool was = count.Counting;
        count.Step(Time.time, Touching && Pinned, apart, mine.Middle, theirs.Middle, tile, handsOffSeconds);
        counts[seen.Robot] = count;
        if (count.Counting && !was)
            Say($"holding {seen.Robot.name} against {(fixedFound != null ? fixedFound.name : "something fixed")}{FoundAt()}: counting (GG17)" +
                $"{(count.Elapsed > 0f ? $", on from {count.Elapsed:F1} s" : "")}");
        if (count.Counting) LongestHold = Mathf.Max(LongestHold, count.Elapsed);

        if (!pinOnPurpose && count.Counting && count.Elapsed >= holdLimit && State != TaskState.BackingOff && State != TaskState.HandsOff)
        {
            Say($"held {seen.Robot.name} {count.Elapsed:F1} s: backing off a tile (GG17)");
            BackOff(mine.Middle, theirs.Middle);
        }
    }

    // A tile and a unit away from the opponent, the way that is clear of anything fixed.
    private void BackOff(Vector2 mine, Vector2 theirs)
    {
        State = TaskState.BackingOff;
        since = Time.time;
        Vector2 away = (mine - theirs).sqrMagnitude > 1e-6f ? (mine - theirs).normalized : -driver.Forward;
        Vector2 to = BackOffTo(mine, away, tile + 1f, out float turned);
        if (turned != 0f) Say($"backing off {turned:F0} degrees off straight back: something fixed is in the way");
        bool behind = driver.BodyPoint(new Vector3(to.x, 0f, to.y)).y < 0f;
        driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(to.x, 0f, to.y), backOffSpeed);
        move = Move.Back;
    }

    // --- Pinning on purpose (a test mode: see the header) -------------------------------------------------

    // The nearest opponent, carrying or not.
    private void DecidePin()
    {
        Seen best = null;
        float nearest = float.PositiveInfinity;
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot == null || robot.Alliance != them) continue;
            Seen o = See(robot);
            if (o == null) continue;
            float d = (o.Middle - driver.Position).sqrMagnitude;
            if (d < nearest) { nearest = d; best = o; }
        }
        Goal = null;
        Worth = 0;
        if (best == null)
        {
            if (driver.State == AiDriver.DriveState.Driving) driver.Stop();
            seen = null;
            State = TaskState.Waiting;
            if (waitingFor != "no opponent") Say($"waiting: there is no {them} robot to pin");
            waitingFor = "no opponent";
            return;
        }
        waitingFor = "";
        if (seen != best) Say($"pinning {best.Robot.name} against the nearest wall");
        seen = best;
        PinnedSince = -1f;
        State = TaskState.Going;
    }

    private void Pin()
    {
        if (seen == null || seen.Robot == null) { Decide(); return; }
        Vector2 at = driver.Position, opponent = seen.Middle;
        Footprint theirs = seen.Footprint;

        // Which wall: the one nearest the opponent, chosen afresh while it is still getting there.
        if (State == TaskState.Going || PinnedSince < 0f) NearestWall(opponent, out inward, out wallName);
        float wallGap = WallGap(theirs, inward);
        bool lined = Vector2.Angle(opponent - at, -inward) <= SlippedFrom;
        AgainstWall = Touching && wallGap <= againstWallWithin && lined;

        if (AgainstWall)
        {
            if (PinnedSince < 0f)
            {
                PinnedSince = Time.time;
                Say($"pinned {seen.Robot.name} against the {wallName} wall: holding it {pinSeconds:F1} s");
            }
            if (Time.time - PinnedSince >= pinSeconds)
            {
                counts.TryGetValue(seen.Robot, out HoldCount c);
                pins.Add(new PinRecord { Start = PinnedSince, Held = Time.time - PinnedSince, Count = c.Counting ? c.Elapsed : 0f, Wall = wallName });
                Say($"held {seen.Robot.name} {Time.time - PinnedSince:F1} s against the {wallName} wall: backing off a tile");
                PinnedSince = -1f;
                AgainstWall = false;
                BackOff(at, opponent);
                return;
            }
        }
        else if (PinnedSince >= 0f && !Touching)
        {
            Say($"{seen.Robot.name} got away after {Time.time - PinnedSince:F1} s");
            PinnedSince = -1f;
        }

        // Where it pushes from: square to the wall on the far side of the opponent, pinRunUp clear of it.
        float reach = Extent(theirs, inward);
        Vector2 spot = opponent + inward * (reach + driver.FrontReach + pinRunUp);
        Spot = spot;
        if (State == TaskState.Pushing)
        {
            // Slipped off to the side of the line to the wall, or pushed nowhere: line up again.
            if (!lined && !Touching) { State = TaskState.Going; move = Move.None; return; }
            Vector2 past = opponent - inward * (wallGap + reach + PinPast);
            if (move != Move.Push || (past - movedFor).magnitude > ReachAgainWhenMoved)
            {
                driver.Reach(new Vector2(0f, driver.FrontReach), new Vector3(past.x, 0f, past.y), pinSpeed);
                move = Move.Push;
                movedFor = past;
            }
            return;
        }

        State = TaskState.Going;
        float off = (spot - at).magnitude;
        if (off > routeWhenFarther)
        {
            bool driving = driver.State == AiDriver.DriveState.Driving;
            if ((move != Move.Route || !driving || (spot - movedFor).magnitude > replanWhenMoved) &&
                (move != Move.Route || Time.time - movedAt >= lookEvery))
            {
                driver.DriveTo(new Vector3(spot.x, 0f, spot.y));
                move = Move.Route;
                movedFor = spot;
                movedAt = Time.time;
            }
            return;
        }
        if (off > LinedUpWithin)
        {
            bool reaching = driver.State == AiDriver.DriveState.Driving && driver.Reaching;
            if (move != Move.Reach || !reaching || (spot - movedFor).magnitude > ReachAgainWhenMoved)
            {
                bool behind = driver.BodyPoint(new Vector3(spot.x, 0f, spot.y)).y < 0f;
                driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(spot.x, 0f, spot.y), guardSpeed);
                move = Move.Reach;
                movedFor = spot;
            }
            return;
        }
        // On the spot: nose to the opponent, then push.
        Vector2 seenFrom = driver.BodyPoint(new Vector3(opponent.x, 0f, opponent.y));
        if (Mathf.Abs(Mathf.Atan2(seenFrom.x, seenFrom.y)) * Mathf.Rad2Deg > BetweenToPush)
        {
            bool swinging = driver.State == AiDriver.DriveState.Driving && driver.Swinging;
            if (move != Move.Swing || !swinging || (opponent - movedFor).magnitude > FaceAgainWhenMoved)
            {
                driver.Swing(new Vector2(0f, 3f), new Vector3(opponent.x, 0f, opponent.y), faceWithin, faceRate);
                move = Move.Swing;
                movedFor = opponent;
            }
            return;
        }
        State = TaskState.Pushing;
        move = Move.None;
    }

    // The perimeter wall nearest `at`: `inward` from it into the field, and its name (the field's: North is -Z, East -X).
    private static bool NearestWall(Vector2 at, out Vector2 inward, out string name)
    {
        inward = Vector2.up;
        name = "North";
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return false;
        float west = maxX - at.x, east = at.x - minX, north = at.y - minZ, south = maxZ - at.y;
        float least = Mathf.Min(Mathf.Min(west, east), Mathf.Min(north, south));
        if (least == north) { inward = Vector2.up; name = "North"; }
        else if (least == south) { inward = Vector2.down; name = "South"; }
        else if (least == east) { inward = Vector2.right; name = "East"; }
        else { inward = Vector2.left; name = "West"; }
        return true;
    }

    // How far an oriented footprint reaches from its middle along `dir` (a unit vector).
    public static float Extent(Footprint f, Vector2 dir)
    {
        Vector2 right = new Vector2(f.Forward.y, -f.Forward.x);
        float along = Vector2.Dot(f.Forward, dir);
        float across = Vector2.Dot(right, dir);
        return Mathf.Max(along * f.Ahead, -along * f.Behind) + Mathf.Abs(across) * f.Side;
    }

    // The floor between a footprint and the perimeter wall it is pushed toward (against `inward`).
    private static float WallGap(Footprint f, Vector2 inward)
    {
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return float.PositiveInfinity;
        float toWall = inward == Vector2.up ? f.Middle.y - minZ : inward == Vector2.down ? maxZ - f.Middle.y
                     : inward == Vector2.right ? f.Middle.x - minX : maxX - f.Middle.x;
        return toWall - Extent(f, -inward);
    }

    // Until the count has ended (a tile apart, or a tile moved), or backOffLimit; then hands off.
    private void BackingOff()
    {
        HoldCount count = default;
        if (seen != null && seen.Robot != null) counts.TryGetValue(seen.Robot, out count);
        bool near = pinOnPurpose && seen != null && seen.Robot != null && Gap(new Footprint
        {
            Middle = driver.Position, Forward = driver.Forward, Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth,
        }, seen.Footprint) < tile;
        if ((count.Counting || near) && Time.time - since < backOffLimit) return;
        driver.Stop();
        move = Move.None;
        handsOffUntil = Time.time + handsOffSeconds;
        Say($"backed off: hands off {(seen != null ? seen.Robot.name : "it")} for {handsOffUntil - Time.time:F1} s (GG17)");
        State = TaskState.HandsOff;
    }

    // --- Reading the field ----------------------------------------------------------------------------

    private Seen See(RobotAlliance robot)
    {
        if (known.TryGetValue(robot, out Seen o)) return o;
        RobotMotorController motor = robot.GetComponentInChildren<RobotMotorController>();
        ArticulationBody root = motor != null ? motor.GetComponent<ArticulationBody>() : null;
        if (motor == null || root == null) return null;

        // Its footprint, measured once from its solid colliders along the way it drives: each collider's
        // own box, turned with it. Not their world bounds, which are axis-aligned: seen 11 degrees off
        // the axes, v3 measured 2.34 a side instead of 1.80, and a wall half a unit off read as pinning it.
        Vector3 f3 = motor.DriveForwardWorld;
        f3.y = 0f;
        f3 = f3.sqrMagnitude > 1e-6f ? f3.normalized : Vector3.forward;
        Vector3 r3 = Vector3.Cross(Vector3.up, f3);
        float fMin = float.PositiveInfinity, fMax = float.NegativeInfinity, rMin = float.PositiveInfinity, rMax = float.NegativeInfinity;
        float yMin = float.PositiveInfinity, yMax = float.NegativeInfinity;
        foreach (Collider c in robot.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !c.enabled) continue;
            if (!AiDriver.TryGetLocalBounds(c, out Bounds b)) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = c.transform.TransformPoint(new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y,
                                                                   (i & 4) == 0 ? b.min.z : b.max.z));
                float pf = Vector3.Dot(p, f3), pr = Vector3.Dot(p, r3);
                fMin = Mathf.Min(fMin, pf); fMax = Mathf.Max(fMax, pf);
                rMin = Mathf.Min(rMin, pr); rMax = Mathf.Max(rMax, pr);
                yMin = Mathf.Min(yMin, p.y); yMax = Mathf.Max(yMax, p.y);
            }
        }
        if (float.IsInfinity(fMin)) return null;
        Vector3 middle = f3 * (fMin + fMax) * 0.5f + r3 * (rMin + rMax) * 0.5f;
        middle.y = root.transform.position.y;
        o = new Seen
        {
            Robot = robot,
            Motor = motor,
            Root = root,
            MiddleLocal = root.transform.InverseTransformPoint(middle),
            HalfLength = (fMax - fMin) * 0.5f,
            HalfWidth = (rMax - rMin) * 0.5f,
            Low = yMin - root.transform.position.y,
            High = yMax - root.transform.position.y,
            Intakes = robot.GetComponentsInChildren<IntakePull>(),
            Claws = robot.GetComponentsInChildren<ClawGrab>(),
        };
        known[robot] = o;
        return o;
    }

    // Every piece the robot is carrying, in any intake or claw.
    private void Carried(Seen o, List<Rigidbody> into)
    {
        into.Clear();
        foreach (IntakePull intake in o.Intakes)
        {
            if (intake == null) continue;
            intake.HeldPieces(scratch);
            into.AddRange(scratch);
        }
        foreach (ClawGrab claw in o.Claws)
        {
            if (claw == null) continue;
            claw.HeldPieces(scratch);
            into.AddRange(scratch);
        }
    }

    // Whether `o`, touched by this robot at `from`, is Pinned (WayOutShut), and what pins it, for the log.
    private bool AgainstSomethingFixed(Seen o, Vector2 from)
    {
        Band(o, out float low, out float high);
        bool shut = WayOutShut(o.Middle, o.Forward, o.HalfLength, o.HalfWidth, low, high, from, touchingWithin, out Collider found);
        if (shut) fixedFound = found;
        return shut;
    }

    // Whether a robot (footprint `middle`, `forward`, half sizes along and across; body from `low` to
    // `high`, world heights) touched by another at `from` is Pinned: "preventing the movement of an
    // opponent Robot through contact with the Field Perimeter, a Field Element" (the manual's glossary).
    // Read as: its way out is shut. A robot drives along its own length, so its way out is the END of it
    // that points away from `from`; pinned when something fixed is against that end (from FaceInset inside
    // it to touchingWithin beyond). A wall along its side or at a corner does not pin it: it can drive
    // away. (The session: an attacker shoving the blocker scraped a front corner along the south wall, its
    // tail to open floor; read as pinned, the blocker stood and was shoved 2 units.)
    public static bool WayOutShut(Vector2 middle, Vector2 forward, float halfLength, float halfWidth, float low, float high,
                                  Vector2 from, float touchingWithin, out Collider found)
    {
        found = null;
        Vector2 u = middle - from;
        if (u.sqrMagnitude < 1e-6f) return false;
        Vector2 end = Vector2.Dot(forward, u) >= 0f ? forward : -forward;
        float thick = (touchingWithin + FaceInset) * 0.5f, shift = (touchingWithin - FaceInset) * 0.5f;
        found = FixedIn(middle + end * (halfLength + shift), forward, halfWidth, thick, low, high);
        return found != null;
    }

    // Where to back off to: `distance` from `from`, straight away from the opponent if nothing fixed is in
    // the way, else turned the least of BackOffAngles that is clear; none clear, the way that goes furthest.
    private Vector2 BackOffTo(Vector2 from, Vector2 away, float distance, out float turned)
    {
        Seen me = Self();
        float furthest = -1f;
        Vector2 best = from + away * distance;
        turned = 0f;
        foreach (float a in BackOffAngles)
        {
            float r = a * Mathf.Deg2Rad;
            var dir = new Vector2(away.x * Mathf.Cos(r) - away.y * Mathf.Sin(r), away.x * Mathf.Sin(r) + away.y * Mathf.Cos(r));
            float clear = me != null ? ClearAlong(me, from, dir, distance) : distance;
            if (clear >= distance) { turned = a; return from + dir * distance; }
            if (clear > furthest) { furthest = clear; best = from + dir * Mathf.Max(clear, 0f); turned = a; }
        }
        return best;
    }

    // How far along `dir` from `from` this robot's footprint goes before it meets something fixed, up to `distance`.
    private float ClearAlong(Seen me, Vector2 from, Vector2 dir, float distance)
    {
        Band(me, out float low, out float high);
        for (float d = BackOffCheckFrom; d < distance + BackOffCheckEvery; d += BackOffCheckEvery)
        {
            float at = Mathf.Min(d, distance);
            if (FixedIn(from + dir * at, dir, me.HalfWidth + BackOffClearance, me.HalfLength + BackOffClearance, low, high) != null)
                return Mathf.Max(at - BackOffCheckEvery, 0f);
            if (at >= distance) break;
        }
        return distance;
    }

    private Seen self;
    private Seen Self()
    {
        if (self == null || self.Root == null)
        {
            RobotAlliance mine = GetComponentInParent<RobotAlliance>(true);
            self = mine != null ? See(mine) : null;
        }
        return self;
    }

    // A robot's body, as world heights: from FixedBandAbove its lowest point (so not the floor) to its highest.
    private static void Band(Seen o, out float low, out float high)
    {
        float rootY = o.Root.transform.position.y;
        low = rootY + o.Low + FixedBandAbove;
        high = rootY + o.High;
    }

    // The first thing fixed (not a robot, not a piece, nothing that moves) inside a box on the floor:
    // `middle`, turned to `forward`, half sizes across and along, from `low` to `high`. Null if none.
    public static Collider FixedIn(Vector2 middle, Vector2 forward, float halfWidth, float halfLength, float low, float high)
    {
        if (high <= low) return null;
        var centre = new Vector3(middle.x, (low + high) * 0.5f, middle.y);
        var half = new Vector3(halfWidth, (high - low) * 0.5f, halfLength);
        Quaternion turn = Quaternion.LookRotation(new Vector3(forward.x, 0f, forward.y), Vector3.up);
        int found;
        while ((found = Physics.OverlapBoxNonAlloc(centre, half, hits, turn, ~0, QueryTriggerInteraction.Ignore)) == hits.Length)
            hits = new Collider[hits.Length * 2];
        for (int i = 0; i < found; i++)
        {
            Collider c = hits[i];
            if (c.GetComponentInParent<RobotMotorController>() != null || c.GetComponentInParent<RobotAlliance>() != null) continue;
            Rigidbody body = c.attachedRigidbody;
            if (body != null && (!body.isKinematic || GamePiece.IsPiece(body.gameObject))) continue;
            if (c.GetComponentInParent<ArticulationBody>() != null) continue;
            return c;
        }
        return null;
    }

    private Collider fixedFound;    // what pinned the opponent last, for the log

    private string FoundAt()
    {
        if (fixedFound == null || seen == null || seen.Root == null) return "";
        Vector3 p = fixedFound.ClosestPoint(seen.Root.transform.position);
        Vector2 m = seen.Middle, f = seen.Forward;
        return $" at ({p.x:F2}, {p.z:F2}) (its middle ({m.x:F2}, {m.y:F2}), forward ({f.x:F2}, {f.y:F2}), {seen.HalfLength:F2} x {seen.HalfWidth:F2})";
    }

    private bool InZone(Footprint f, Alliance alliance)
    {
        foreach ((Alliance a, Rect zone) in zones)
            if (a == alliance && Overlaps(f, zone)) return true;
        return false;
    }

    private void ReadZones()
    {
        zones.Clear();
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return;
        foreach (MatchLoadTrigger tape in FindObjectsByType<MatchLoadTrigger>(FindObjectsSortMode.None))
        {
            if (tape.Loader == null) continue;
            foreach (Collider c in tape.GetComponentsInChildren<Collider>())
                zones.Add((tape.Loader.Alliance, LoadZone(c.bounds, minX, maxX, minZ, maxZ)));
        }
    }

    // The goals, their stacks and who owns their yellow.
    private void ReadGoals()
    {
        goals.Clear();
        goalAt.Clear();
        owners.Clear();
        foreach (FieldLayout.Quadrant q in layout.Quadrants) goals.AddRange(q.Goals);
        if (layout.MidfieldGoal != null) goals.Add(layout.MidfieldGoal);
        goals.RemoveAll(g => g == null || g.stackAnchor == null);
        while (stacks.Count < goals.Count) stacks.Add(new List<StackPiece>());
        while (worth.Count < goals.Count) worth.Add(0);
        while (candidate.Count < goals.Count) candidate.Add(false);
        for (int j = 0; j < goals.Count; j++)
        {
            PieceHalves.ReadGoal(goals[j], stacks[j]);
            goalAt.Add(Flat(FieldLayout.PositionOf(goals[j])));
            owners.Add(layout.YellowOwner(goals[j]));
        }
    }

    private void FloodFromRobot()
    {
        grid = driver.PricedGrid();
        if (grid == null) return;
        int cells = grid.Width * grid.Height;
        if (fromRobot.Length != cells) fromRobot = new float[cells];
        grid.Flood(driver.Position, fromRobot);
    }

    private float Cost(Vector2 to)
    {
        if (grid == null || fromRobot.Length == 0) return (to - driver.Position).magnitude;
        float c = grid.CostTo(fromRobot, to);
        return float.IsInfinity(c) || float.IsNaN(c) ? (to - driver.Position).magnitude : c;
    }

    private static Vector3 PieceUp(Rigidbody piece)
    {
        Vector3 up = PieceGeometry.MeasureUpAxis(piece);
        return up == Vector3.zero ? Vector3.up : up;
    }

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    private void Say(string what)
    {
        log.Add($"{Time.time:F1} s: {what}");
        if (log.Count > LogLength) log.RemoveAt(0);
    }
}
