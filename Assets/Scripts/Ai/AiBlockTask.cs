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
//   - Worth: what the pieces it carries would do on that goal for THEM (WorthOfLoad), landed the bottom one
//     first, each whichever way up is better for them: their points plus the points it takes from us. The
//     most of landing one, two, ... as far as each nests on the one before, so a cup then a pin onto a goal
//     topped by a pin counts the pin (Connor 12-12: pricing only the first piece, the cup, read 0, and with
//     every neutral goal starting with a pin on it nothing was ever worth blocking). What a block saves us,
//     if it works.
//
// THE RULES IT KEEPS (the public manual, v1.1; Connor's copy is v2.1):
//   - SG9, alliance goals are protected: never the opponent's alliance goal ("strategically covering the
//     Goal" is an interaction). An opponent heading there is left alone. The opponent may not score on
//     ours, so that leaves the neutral goals and the Midfield goal. And an opponent AT its alliance goal,
//     the middle of its wheels within allianceGoalArea of it, is left alone whatever it is heading for, and
//     no guard spot is that near one (Connor 12-24: "they cannot block bots that are in the alliance goal
//     area ... if there is someone scoring on alliance goals or near that area, they cannot block"). Touching
//     one that comes there, it backs a tile off.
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
// FOLLOWING ON PURPOSE (followOnPurpose; Connor 12-12: "make it constant so that once it starts it always pushes
// against me and just follows me around"). A test mode, not something the chooser picks: the nearest opponent,
// carrying or not, is followed everywhere and pushed, nose to it, away from the goal it is heading for (the
// nearest it may guard along its way, as above), all the time. The rules it still keeps, and nothing else stops it:
//   - GG17: against something fixed it stands while the count runs, backs a tile off at holdLimit, and for
//     handsOffSeconds follows a tile off (KeepAway), then closes again. Against something fixed here is wider than
//     the Pinning reading above: anything fixed on the face the push meets, end or side (PushedIntoSomethingFixed).
//     It pushes only from in front of the opponent on the way to the goal, so a push goes away from the goal.
//   - SG13: the opponent in its Load Zone, or a spot that would put this robot in it: it follows a tile off.
//   - SG9: the opponent, or a spot, within allianceGoalArea of the opponent's alliance goal: it follows a tile off.
// Pushing a robot that can back away is not Holding (the Q&A), so in the open it pushes for as long as it likes.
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
        HandsOff,       // GG17: it may not hold that robot again yet, so it stands still (following: a tile off)
        KeepingOff,     // following: a rule (SG9, SG13) says leave the opponent alone, so it follows a tile off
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

    [Tooltip("Closing in or turning, held in one place this long, in seconds, it drives off and comes again. 0: never.")]
    public float heldSeconds = 2f;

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
    [Tooltip("Difficulty: how keen it is to block, 0 to 1. 1: a block counts for all it is worth; 0: it never blocks. " +
             "Separate from blockOdds, which is for tuning. Pinning and following on purpose take no notice of it.")]
    [Range(0f, 1f)] public float aggression = 1f;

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
    [Tooltip("SG9: an opponent with the middle of its wheels this near its own alliance goal's axis, in units, is left alone, " +
             "and it never guards or follows from this near one. A v3 lines up to score 5.3 out, and scores 2.33 out.")]
    public float allianceGoalArea = 6.5f;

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

    [Header("Following on purpose (a test mode: see the header)")]
    [Tooltip("Follow the nearest opponent everywhere, carrying or not, and push it away from the goal it is heading for, " +
             "all the time. It still backs off a robot pinned against something fixed (GG17) and leaves one alone in its Load " +
             "Zone (SG13) or at its alliance goal (SG9), following a tile off. Off: it blocks.")]
    public bool followOnPurpose;
    [Tooltip("How fast it closes on the opponent when it is near, following, in units/s (v3's top speed is 17.4).")]
    public float followSpeed = 12f;
    [Tooltip("Within this of the spot in front of the opponent, in units, nose to it and on its goal's side, it drives into it.")]
    public float pushWithin = 2.5f;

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
    // How many times something held it as it closed in and it drove off to get free.
    public int Freed { get; private set; }
    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    // One opponent as the choice sees it.
    public struct Option
    {
        public int Worth;           // what it would add for them, theirs and ours together
        public float Seconds;       // to get to the guard spot, plus blockSeconds
        public float Odds;          // how often a block stops it, times how keen it is to block (OddsAt)
        public float Rate => Seconds > 0f ? Worth * Odds / Seconds : 0f;
    }

    // --- Pure arithmetic (AiBlockTaskValidation checks these) -------------------------------------

    // What `blockOdds` counts for at `aggression`: all of it at 1, nothing at 0.
    public static float OddsAt(float blockOdds, float aggression) => blockOdds * Mathf.Clamp01(aggression);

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
        return WorthOfLoad(stack, One, yellowOwner, them);
    }

    // What the pieces an opponent carries would do for `them` on a goal with this stack, landed in the order
    // given (the first lowest), each the better way up for them: the most of landing the first, the first
    // two, and so on. A piece that does not go where it lands (a pin on a pin, a cup on the empty pocket) adds
    // nothing, and nothing above it does: ScoreGoal stops there. Not below 0 (they would not land a piece that
    // costs them). Its first MaxLoad pieces only.
    public const int MaxLoad = 4;
    private static readonly List<StackPiece> Landing = new List<StackPiece>();
    public static int WorthOfLoad(IReadOnlyList<StackPiece> stack, IReadOnlyList<StackPiece> load, Alliance yellowOwner, Alliance them)
    {
        int best = 0;
        int n = Mathf.Min(load.Count, MaxLoad);
        for (int k = 1; k <= n; k++)
        {
            for (int ways = 0; ways < 1 << k; ways++)
            {
                Landing.Clear();
                for (int i = 0; i < k; i++) Landing.Add(((ways >> i) & 1) != 0 ? AiGoalValue.TurnedOver(load[i]) : load[i]);
                best = Mathf.Max(best, AiGoalValue.OfAdding(stack, Landing, yellowOwner, them).Net);
            }
        }
        return best;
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
    private const float OnSpotSlack = 0.3f;     // units further off the spot it may be turned, once turning on it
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
    private AiChooser chooser;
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

    private enum Move { None, Route, Reach, Swing, Push, Back, Stand, Free }
    private readonly List<PinRecord> pins = new List<PinRecord>();
    private Vector2 inward;             // pinning: from the wall it is pushing to, into the field
    private string wallName = "";
    private const float LinedUpWithin = 1f;         // units off the spot it pushes from that count as there
    private const float SlippedFrom = 40f;          // degrees: the opponent this far off the line to the wall has slipped
    private const float PinPast = 2f;               // units past the wall a push aims, so nothing slows it
    private Move move;
    private bool pushing;
    private bool backingOffForSG9;      // backing off an opponent that came to its alliance goal: until a tile apart
    private Vector2 movedFor;
    private float movedAt;
    private Vector2 stillAt, stillFacing;   // where it was, and its nose, when it last got anywhere closing in
    private Vector2 freeingFrom;
    private float stillSince, freeingSince;
    private const float HeldMoves = 0.5f;       // units, or HeldTurns degrees, that count as having got somewhere
    private const float HeldTurns = 20f;
    private const float FreeDistance = 3f;      // units it drives off to get free
    private float routeUntil = float.NegativeInfinity;
    private const float RouteAfterFree = 6f;    // seconds after that it comes back by a route, not straight
    private const float KeepOffFor = 12f;       // ...and that its routes keep off where it was held
    private const float FreeSeconds = 2.5f;     // the longest it tries to: something may be behind it too

    // The field, read for the choice.
    private readonly List<GoalStack> goals = new List<GoalStack>();
    private readonly List<Vector2> goalAt = new List<Vector2>();
    private readonly List<List<StackPiece>> stacks = new List<List<StackPiece>>();
    private readonly List<Alliance> owners = new List<Alliance>();
    private readonly List<int> worth = new List<int>();
    private readonly List<bool> candidate = new List<bool>();
    private readonly List<Rigidbody> carried = new List<Rigidbody>();
    private readonly List<StackPiece> load = new List<StackPiece>(), reversed = new List<StackPiece>();
    private readonly List<Rigidbody> scratch = new List<Rigidbody>();
    private float[] fromRobot = new float[0];
    private AiNavGrid grid;
    private static Collider[] hits = new Collider[64];

    // An opponent as this task sees it: its body, what it carries, and where it seems to be going.
    private sealed class Seen
    {
        public AiRobotBody Body;
        public IntakePull[] Intakes;
        public ClawGrab[] Claws;
        public int Heading = -1;        // the goal (index into goals) it is thought to be heading for

        public RobotAlliance Robot => Body.Robot;
        public ArticulationBody Root => Body.Root;
        public float HalfLength => Body.HalfLength;
        public float HalfWidth => Body.HalfWidth;
        public Vector2 Middle => Body.Middle;
        public Vector2 Forward => Body.Forward;
        public Vector2 Velocity => Body.Velocity;
        public Footprint Footprint => Body.Footprint;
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
            Freed = 0;
            routeUntil = float.NegativeInfinity;
            pins.Clear();
        }
        pushing = false;
        PinnedSince = -1f;
        AgainstWall = false;
        Say(pinOnPurpose ? $"pinning on purpose for {us}, {pinSeconds:F1} s a pin"
            : followOnPurpose ? $"following on purpose for {us}: the nearest opponent, everywhere, pushing"
            : forget ? $"blocking for {us}" : $"blocking for {us} again");
        Decide();
        return true;
    }

    // What it would do now and what that is worth a second, with nothing done: the chooser's question
    // (AiChooser). The same reading of the opponents as Decide.
    public AiChooser.Offer Price()
    {
        ways.Clear();
        if (!Ready()) return AiChooser.Offer.Nothing("this robot cannot block");
        ReadGoals();
        FloodFromRobot();
        int best = -1;
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot == null || robot.Alliance != them) continue;
            Seen o = See(robot);
            if (o == null) continue;
            int goal = Assess(o, out Option option, out _);
            if (goal < 0) continue;
            ways.Add(new AiChooser.Offer
            {
                Rate = option.Rate, Points = option.Worth * option.Odds, Seconds = option.Seconds,
                What = $"{o.Robot.name} on its way to {goals[goal].name}",
                Job = new AiAssignment.Job { Opponent = o.Robot },
            });
            if (best < 0 || option.Rate > ways[best].Rate) best = ways.Count - 1;
        }
        return best >= 0 ? ways[best] : AiChooser.Offer.Nothing($"no {them} robot is worth blocking");
    }

    public IReadOnlyList<AiChooser.Offer> Ways => ways;
    private readonly List<AiChooser.Offer> ways = new List<AiChooser.Offer>();

    public AiAssignment.Job Job => Idle || seen == null ? default : new AiAssignment.Job { Opponent = seen.Robot };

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
        if (chooser == null) chooser = GetComponent<AiChooser>();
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
        if (State != TaskState.Off && driver != null)
        {
            driver.Stop();
            driver.MeantToTouch = null;
        }
        move = Move.None;
        pushing = false;
        backingOffForSG9 = false;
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
        // The one robot its driver is not to keep clear of. Following, a route to the front of it goes round it.
        driver.MeantToTouch = seen != null && !(followOnPurpose && move == Move.Route) ? seen.Robot : null;
        WatchHolding();
        switch (State)
        {
            case TaskState.Waiting: if (Time.time - since >= lookEvery) Decide(); break;
            case TaskState.Going:
            case TaskState.Guarding:
            case TaskState.Pushing:
            case TaskState.KeepingOff:
                if (Freeing()) break;
                if (pinOnPurpose) Pin(); else if (followOnPurpose) Follow(); else Guard();
                break;
            case TaskState.BackingOff: BackingOff(); break;
            case TaskState.HandsOff:
                if (Time.time >= handsOffUntil) Decide();
                else if (followOnPurpose && seen != null && seen.Robot != null) KeepAway(false);
                break;
        }
    }

    // --- Getting free ----------------------------------------------------------------------------------

    // The driver watches only its routes for being stuck. Closing in, turning to face and rounding the opponent are not
    // routes, and a pin that will not budge, or the opponent's own corner, held it there for good (AiFollowSession,
    // 12-28: 40 s corner to corner). Held for heldSeconds, it drives straight off, along its own length, and comes again
    // by a route, which goes round loose pieces: straight back in met the same pin.
    // Pushing the opponent it touches is not being held: that is the job.
    private bool Freeing()
    {
        Vector2 at = driver.Position;
        if (move == Move.Free)
        {
            if (driver.State == AiDriver.DriveState.Driving && Time.time - freeingSince < FreeSeconds &&
                (at - freeingFrom).magnitude < FreeDistance - HeldMoves) return true;   // near enough: no turning back for the point
            driver.Stop();
            move = Move.None;
            GotSomewhere(at);
            routeUntil = Time.time + RouteAfterFree;
            return false;
        }
        bool closing = move == Move.Reach || move == Move.Swing || (move == Move.Push && !Touching);
        if (!closing || driver.State != AiDriver.DriveState.Driving || driver.HeldBy != null ||
            (at - stillAt).magnitude > HeldMoves || Vector2.Angle(driver.Forward, stillFacing) > HeldTurns)
        {
            GotSomewhere(at);
            return false;
        }
        if (heldSeconds <= 0f || Time.time - stillSince < heldSeconds) return false;

        // Away from the opponent it touches; else back the way it came. The other way if something fixed is there.
        float sign = Touching ? Mathf.Sign(Vector2.Dot(driver.Forward, at - seen.Middle))
            : driver.LastCommand.throttle < 0f ? 1f : -1f;
        Seen me = Self();
        if (me != null && ClearAlong(me, at, driver.Forward * sign, FreeDistance) < FreeDistance &&
            ClearAlong(me, at, -driver.Forward * sign, FreeDistance) >= FreeDistance) sign = -sign;
        Vector2 to = at + driver.Forward * (sign * FreeDistance);
        // What held it is where its nose was, or its tail, backing. A robot it touches is priced already.
        if (!Touching && move != Move.Swing)
            driver.KeepOff(at + driver.Forward * (driver.LastCommand.throttle < 0f ? -driver.RearReach : driver.FrontReach), KeepOffFor);
        Freed++;
        Say($"held {heldSeconds:F1} s {(Touching ? "against " + seen.Robot.name : "by something loose")}: driving {(sign > 0f ? "forwards" : "back")} to get free");
        driver.Reach(new Vector2(0f, sign * 0.01f), new Vector3(to.x, 0f, to.y), backOffSpeed);
        move = Move.Free;
        freeingFrom = at;
        freeingSince = Time.time;
        return true;
    }

    private void GotSomewhere(Vector2 at)
    {
        stillAt = at;
        stillFacing = driver.Forward;
        stillSince = Time.time;
    }

    // --- Choosing ------------------------------------------------------------------------------------

    private void Decide()
    {
        since = lookedAt = Time.time;
        move = Move.None;
        if (pinOnPurpose) { DecidePin(); return; }
        if (followOnPurpose) { DecideFollow(); return; }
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
            if (chooser != null && chooser.Taken(robot)) { goal = -1; not = "is another robot of ours' to block"; }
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
        if (aggression <= 0f) { not = "is left alone: this robot does not block (Aggression 0)"; return -1; }
        if (leftAlone.TryGetValue(o.Robot, out float until) && Time.time < until) { not = "was too far on its way lately"; return -1; }
        Carried(o, carried);
        if (carried.Count == 0) { not = "is carrying nothing"; return -1; }
        if (InZone(o.Footprint, them)) { not = "is in its Load Zone (SG13)"; return -1; }
        if (NearTheirGoal(o.Middle, out string atGoal)) { not = $"is at its own alliance goal {atGoal} (SG9)"; return -1; }

        // What the pieces it carries would do on each goal it may score on, for them: in the order its robot lists
        // them (each intake's bottom piece first) and the other way round, which of its intakes lets go first not
        // being something it can read. Up to the first piece it cannot read.
        load.Clear();
        foreach (Rigidbody p in carried)
        {
            if (!PieceHalves.TryStackPiece(p, p.rotation * PieceUp(p), out StackPiece piece)) break;
            load.Add(piece);
        }
        bool read = load.Count > 0;
        reversed.Clear();
        for (int i = load.Count - 1; i >= 0; i--) reversed.Add(load[i]);
        for (int j = 0; j < goals.Count; j++)
        {
            int w = read && AiGoalValue.MayScoreOn(goals[j].name, them)
                ? Mathf.Max(WorthOfLoad(stacks[j], load, owners[j], them), WorthOfLoad(stacks[j], reversed, owners[j], them)) : 0;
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
        if (NearTheirGoal(spot, out string beside))
        {
            not = $"would have to be guarded from beside its alliance goal {beside} (SG9)";
            return -1;
        }
        if (TooLate(o.Middle, goalAt[goal], spot)) { not = $"is too near {goals[goal].name} to get between"; return -1; }

        float seconds = Cost(spot) / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f) + blockSeconds;
        option = new Option { Worth = worth[goal], Seconds = seconds, Odds = OddsAt(blockOdds, aggression) };
        return goal;
    }

    private bool TooLate(Vector2 opponent, Vector2 goal, Vector2 spot)
        => (opponent - goal).magnitude < lateWithin && (driver.Position - spot).magnitude > betweenWithin;

    // --- Blocking ------------------------------------------------------------------------------------

    private void Guard()
    {
        if (seen == null || seen.Robot == null || Goal == null) { Decide(); return; }

        // Come to its own alliance goal (SG9): left alone at once, not at the next look (a push lasts less).
        // Touching it, it backs a tile off first, as after a hold.
        if (NearTheirGoal(seen.Middle, out string atGoal))
        {
            if (Touching)
            {
                Say($"{seen.Robot.name} is at its own alliance goal {atGoal} (SG9): backing a tile off");
                BackOff(driver.Position, seen.Middle);
                backingOffForSG9 = true;
                return;
            }
            Say($"{seen.Robot.name} is at its own alliance goal {atGoal} (SG9): block over");
            driver.Stop();
            seen = null;
            Decide();
            return;
        }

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

        if (off > (Time.time < routeUntil ? betweenWithin : routeWhenFarther))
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
        // Once turning on the spot to face the opponent, it stays on it until it is OnSpotSlack further off.
        // Turning on the spot moves the middle of its wheels a little (0.44 to 0.6 off in a 130-degree turn), and
        // reaching back at exactly onSpotWithin turned it the other way: it shook between the two for 23 s,
        // 36-53 degrees short of facing (AiBlockTaskSessionValidation, 12-13, 5 runs of 5).
        if (off > (move == Move.Swing ? onSpotWithin + OnSpotSlack : onSpotWithin))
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
        Pinned = Touching && (AgainstSomethingFixed(seen, mine.Middle) || (followOnPurpose && PushedIntoSomethingFixed(seen, mine.Middle)));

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

    // A tile and a unit away from the opponent, the way that is clear of anything fixed. Along its own length when
    // that is within 45 degrees of straight away: no turning first, and the count ends once it has moved a tile,
    // whichever way. Aimed BackOffPast beyond the point when the way there is clear, so it is not braking for the
    // point as it crosses the tile (the session: a count of 3.21 s, 2.2 s of it backing off); the count ending
    // stops it short of there (BackingOff).
    private void BackOff(Vector2 mine, Vector2 theirs)
    {
        State = TaskState.BackingOff;
        since = Time.time;
        Vector2 away = (mine - theirs).sqrMagnitude > 1e-6f ? (mine - theirs).normalized : -driver.Forward;
        float along = Vector2.Dot(driver.Forward, away);
        if (Mathf.Abs(along) >= StraightBackWithin) away = driver.Forward * Mathf.Sign(along);
        Vector2 to = BackOffTo(mine, away, tile + 1f, out float turned);
        if (turned != 0f) Say($"backing off {turned:F0} degrees off straight back: something fixed is in the way");
        Vector2 way = to - mine;
        Vector2 aim = way.magnitude >= tile + 1f - 0.01f ? to + way.normalized * BackOffPast : to;
        bool behind = driver.BodyPoint(new Vector3(aim.x, 0f, aim.y)).y < 0f;
        driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(aim.x, 0f, aim.y), backOffSpeed);
        move = Move.Back;
    }

    private const float StraightBackWithin = 0.7071f;  // cos 45 degrees
    private const float BackOffPast = 3f;               // units it aims beyond the back-off point, the way there clear

    // --- Pinning on purpose (a test mode: see the header) -------------------------------------------------

    // The nearest opponent, carrying or not; null when there is none.
    private Seen Nearest()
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
        return best;
    }

    private void DecidePin()
    {
        Seen best = Nearest();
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

    // --- Following on purpose (a test mode: see the header) ---------------------------------------------

    // As OnSpotSlack, but more than a whole turn moves it (0.6). Not for blocking: 0.9 off its spot, it was driven round.
    private const float TurningSlack = 0.7f;
    private const float FollowGap = 0.2f;       // units between its nose and the opponent at the spot it follows from
    private const float KeepOffMargin = 0.5f;   // units past a tile it follows from, keeping off
    private const float RoundUntil = 0.5f;      // it rounds the opponent until this far along its front reach, towards the goal
    private const float RoundSlack = 1f;        // units it may fall back behind that before it rounds the opponent again
    private bool rounding = true;
    private const float RoundClearance = 0.6f;  // units between the two, rounding
    private const float FollowRouteBeyond = 8f; // nearer the opponent than this it drives straight (a route goes through it)
    private string followSaid = "";
    private Vector2 followGoalAt;

    private void DecideFollow()
    {
        // Once it follows a robot it stays on it (Connor: "once it starts it always pushes against me"); the nearest
        // only to start with, or when that robot has gone.
        Seen best = seen != null && seen.Robot != null && seen.Robot.Alliance == them ? seen : Nearest();
        Goal = null;
        Worth = 0;
        if (best == null)
        {
            if (driver.State == AiDriver.DriveState.Driving) driver.Stop();
            seen = null;
            State = TaskState.Waiting;
            if (waitingFor != "no opponent") Say($"waiting: there is no {them} robot to follow");
            waitingFor = "no opponent";
            return;
        }
        waitingFor = "";
        if (seen != best) Say($"following {best.Robot.name}: pushing it away from the goal it heads for, wherever it goes");
        seen = best;
        followSaid = "";
        rounding = true;
        lookedAt = float.NegativeInfinity;
        State = TaskState.Going;
    }

    private void Follow()
    {
        if (seen == null || seen.Robot == null) { Decide(); return; }

        // Which goal it is heading for: the nearest along its way of those it may guard, whatever it carries.
        if (Time.time - lookedAt >= lookEvery)
        {
            lookedAt = Time.time;
            ReadGoals();
            for (int j = 0; j < goals.Count; j++) candidate[j] = MayGuard(goals[j].name, them);
            int g = HeadingFor(seen.Middle, seen.Velocity, goalAt, candidate, seen.Heading, movingAbove, stickWith);
            seen.Heading = g;
            Goal = g >= 0 ? goals[g] : null;
            if (g >= 0) followGoalAt = goalAt[g];
        }

        // Where it follows from: nose to the opponent, on the line from it to that goal. Something fixed there (that
        // goal, the opponent being near it, or another goal in between): the nearest clear spot round the opponent, up
        // to 60 degrees off the line, the side it took last time first; from there a push still takes it away from the
        // goal. (The session caught it wedged 36 s between a robot and the goal it was near, its spot pulled in clear of
        // the goal, unable to turn; and driving 20 s into a goal that stood in the way.)
        Vector2 at = driver.Position, opponent = seen.Middle;
        Footprint theirs = seen.Footprint;
        Vector2 line = Goal != null && (followGoalAt - opponent).sqrMagnitude > 1e-8f ? (followGoalAt - opponent).normalized
            : (at - opponent).sqrMagnitude > 1e-6f ? (at - opponent).normalized : driver.Forward;
        Vector2 dir = line;
        bool roomInFront = false;
        foreach (float turn in SpotTurns(spotTurn))
        {
            Vector2 r = Turned(line, turn);
            Vector2 there = opponent + r * (Extent(theirs, r) + driver.FrontReach + FollowGap);
            if (!ClearFor(there, -r)) continue;
            dir = r;
            Spot = there;
            spotTurn = turn;
            roomInFront = true;
            break;
        }

        // The rules that say leave it alone (SG13, SG9): it follows a tile off instead.
        string rule = !roomInFront ? $"there is no room in front of {seen.Robot.name}{(Goal != null ? $" on its way to {Goal.name}" : "")}"
            : InZone(theirs, them) ? $"{seen.Robot.name} is in its Load Zone (SG13)"
            : InZone(FootprintAt(Spot, opponent), them) ? $"following {seen.Robot.name} there would take it into the Load Zone (SG13)"
            : NearTheirGoal(seen.Middle, out string theirGoal) ? $"{seen.Robot.name} is at its own alliance goal {theirGoal} (SG9)"
            : NearTheirGoal(Spot, out string besideGoal) ? $"following {seen.Robot.name} there would take it beside its alliance goal {besideGoal} (SG9)"
            : null;
        if (rule != null)
        {
            FollowSay(rule + ": following a tile off");
            KeepAway(true);
            return;
        }
        FollowSay(Goal != null ? $"pushing {seen.Robot.name} away from {Goal.name}" : $"pushing {seen.Robot.name}");

        // Touching it while it is against something fixed: driving on into it is Pinning (GG17). It stands while
        // the count runs, and backs off at holdLimit (WatchHolding).
        if (Touching && Pinned)
        {
            State = TaskState.Guarding;
            if (move != Move.Stand)
            {
                driver.Stop();
                move = Move.Stand;
            }
            return;
        }

        // Near, nose to it, and in front of it on the way to that goal: drive into it, flat out, all the time. From
        // anywhere else on that side it pushes it off to the side, into whatever is there (the session caught it
        // shoving a robot sideways into a goal for 45 s): it goes round to the front first.
        Vector2 toThem = opponent - at;
        float off = (Spot - at).magnitude;
        bool facing = Vector2.Angle(driver.Forward, toThem) <= BetweenToPush;
        bool inFront = Vector2.Angle(toThem, -dir) <= BetweenToPush;
        if (facing && inFront && (Touching || off <= pushWithin))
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
        // Not in front of it yet: round it to the front first, beside it and clear of it, on the side this robot is on
        // (the other if something fixed is there). Straight for the spot from behind shoves it ahead of this robot any
        // which way (the session: 12 s and a dozen shoves to get round a parked robot).
        Vector2 rel = at - opponent;
        float frontOf = Extent(theirs, dir);
        // Once round, it stays round until it has fallen RoundSlack back: at one line for both, it shook on it for 18 s,
        // reaching one way and routing the other (the session, 12-28).
        rounding = Vector2.Dot(rel, dir) < frontOf * RoundUntil - (rounding ? 0f : RoundSlack);
        if (rounding)
        {
            Vector2 across = new Vector2(dir.y, -dir.x);
            float clear = Extent(theirs, across) + Mathf.Max(driver.HalfWidth, driver.FrontReach) + RoundClearance;
            float sideOf = Vector2.Dot(rel, across) >= 0f ? 1f : -1f;
            Vector2 round = opponent + across * (sideOf * clear) + dir * frontOf;
            if (!ClearFor(round, dir))
            {
                Vector2 other = opponent - across * (sideOf * clear) + dir * frontOf;
                if (ClearFor(other, dir)) round = other;
            }
            State = TaskState.Going;
            Approach(round, onSpotWithin, followSpeed, FollowRouteBeyond, false);
            return;
        }
        // Not nose to it yet: it turns a little further out on the same line, where nothing it carries sweeps into the
        // opponent, then drives in (the session: arriving at the spot side on, its body against the opponent, it could
        // neither get onto the spot nor turn there, for 15 s).
        State = off > FollowRouteBeyond ? TaskState.Going : TaskState.Guarding;
        if (!facing)
        {
            Vector2 turnAt = Spot + dir * TurnRoom();
            if (ClearFor(turnAt, -dir))
            {
                Approach(turnAt, onSpotWithin, followSpeed, FollowRouteBeyond, true);
                return;
            }
        }
        Approach(Spot, onSpotWithin, followSpeed, FollowRouteBeyond, true);
    }

    // How much further out than its spot this robot turns in place clear of the opponent: its farthest corner swept
    // round its middle, less the nose it has in front of it there, and a margin.
    private float TurnRoom()
    {
        float longest = Mathf.Max(driver.FrontReach, driver.RearReach);
        float sweep = Mathf.Sqrt(longest * longest + driver.HalfWidth * driver.HalfWidth);
        return Mathf.Max(0f, sweep - driver.FrontReach - FollowGap) + RoundClearance;
    }

    private static readonly float[] RoundAngles = { 0f, 20f, -20f, 40f, -40f, 60f, -60f };
    private float spotTurn;             // following: how far round the opponent, in degrees, its spot was last time
    private static readonly float[] TurnOrder = new float[7];

    // The turns round the opponent to try, straight in front first, then the side of `last` before the other.
    private static float[] SpotTurns(float last)
    {
        for (int i = 0; i < RoundAngles.Length; i++) TurnOrder[i] = RoundAngles[i];
        System.Array.Sort(TurnOrder, (a, b) =>
        {
            int byTurn = Mathf.Abs(a).CompareTo(Mathf.Abs(b));
            return byTurn != 0 ? byTurn : (Mathf.Sign(b) == Mathf.Sign(last) ? 1 : 0).CompareTo(Mathf.Sign(a) == Mathf.Sign(last) ? 1 : 0);
        });
        return TurnOrder;
    }

    private static Vector2 Turned(Vector2 v, float degrees)
    {
        float c = Mathf.Cos(degrees * Mathf.Deg2Rad), s = Mathf.Sin(degrees * Mathf.Deg2Rad);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    // Whether the way from this robot to `to` is clear of anything fixed, its width wide.
    private bool WayClear(Vector2 to)
    {
        Vector2 from = driver.Position, way = to - from;
        float length = way.magnitude;
        if (length < 0.5f) return true;
        Band(seen, out float low, out float high);
        return FixedIn(from + way * 0.5f, way / length, driver.HalfWidth, length * 0.5f, low, high) == null;
    }

    // Whether this robot could stand at `at`, along `along`, clear of anything fixed.
    // Any other robot there counts too (the session caught it driving 15 s into the player's parked robot, which
    // stood on its spot): every robot but this one and the one it follows.
    private bool ClearFor(Vector2 at, Vector2 along)
    {
        Band(seen, out float low, out float high);
        float reach = Mathf.Max(driver.FrontReach, driver.RearReach);
        if (FixedIn(at, along, driver.HalfWidth, reach, low, high) != null) return false;
        var there = new Footprint { Middle = at, Forward = along.normalized, Ahead = reach, Behind = reach, Side = driver.HalfWidth };
        foreach (Seen o in Others())
            if (o.Robot != null && Gap(there, o.Footprint) < RobotRoom) return false;
        return true;
    }

    private const float RobotRoom = 0.3f;   // units its spot keeps from any robot but the one it follows
    private readonly List<Seen> others = new List<Seen>();
    private float othersAt = float.NegativeInfinity;
    private RobotAlliance othersBesides;

    // Every robot on the field but this one and the one it follows, looked for again every lookEvery.
    private List<Seen> Others()
    {
        RobotAlliance following = seen != null ? seen.Robot : null;
        if (Time.time - othersAt < lookEvery && following == othersBesides) return others;
        othersAt = Time.time;
        othersBesides = following;
        others.Clear();
        foreach (RobotAlliance robot in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot == null || robot == following || robot.transform.IsChildOf(transform) || transform.IsChildOf(robot.transform)) continue;
            Seen o = See(robot);
            if (o != null) others.Add(o);
        }
        return others;
    }

    // A tile off the opponent, following it there. Nearer, it moves off the way that is clear of anything fixed;
    // a tile off, it follows from a tile off, unless that spot is in the opponent's Load Zone or by its alliance
    // goal, where it waits, nose to it.
    private void KeepAway(bool setState)
    {
        if (setState) State = TaskState.KeepingOff;
        Vector2 at = driver.Position, opponent = seen.Middle;
        Footprint theirs = seen.Footprint;
        Vector2 away = (at - opponent).sqrMagnitude > 1e-6f ? (at - opponent).normalized : -driver.Forward;
        if (Gap(MyFootprint(), theirs) < tile)
        {
            if (move != Move.Back || driver.State != AiDriver.DriveState.Driving)
            {
                Vector2 to = BackOffTo(at, away, tile + 1f, out _);
                bool behind = driver.BodyPoint(new Vector3(to.x, 0f, to.y)).y < 0f;
                driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(to.x, 0f, to.y), backOffSpeed);
                move = Move.Back;
            }
            return;
        }
        Vector2 spot = opponent + away * (Extent(theirs, away) + Mathf.Max(driver.FrontReach, driver.RearReach) + tile + KeepOffMargin);
        Spot = spot;
        if (InZone(FootprintAt(spot, opponent), them) || NearTheirGoal(spot, out _))
        {
            Face(opponent);
            return;
        }
        Approach(spot, LinedUpWithin, followSpeed, routeWhenFarther, true);
    }

    // Towards `spot`: a route while farther than `routeBeyond` or with something fixed in the way, reaching straight
    // for it nearer, and on it (within `within`), nose to the opponent if `face`.
    private void Approach(Vector2 spot, float within, float speed, float routeBeyond, bool face)
    {
        float off = (spot - driver.Position).magnitude;
        // Once turning on the spot it stays on it until it is TurningSlack further off: without it, it shook
        // between turning to face the opponent and turning to reach back for 12 s (AiFollowSessionValidation, 12-28).
        if (face && move == Move.Swing) within += TurningSlack;
        if (Time.time < routeUntil) routeBeyond = Mathf.Min(routeBeyond, betweenWithin);
        if (off > routeBeyond || (off > within && !WayClear(spot)))
        {
            bool driving = driver.State == AiDriver.DriveState.Driving;
            // A route is planned at most every lookEvery: a spot the route ends short of must not be planned
            // for again every step.
            if ((move != Move.Route || !driving || (spot - movedFor).magnitude > replanWhenMoved) &&
                (move != Move.Route || Time.time - movedAt >= lookEvery))
            {
                driver.MeantToTouch = null;     // round the opponent too
                driver.DriveTo(new Vector3(spot.x, 0f, spot.y));
                move = Move.Route;
                movedFor = spot;
                movedAt = Time.time;
            }
            return;
        }
        if (off > within)
        {
            bool reaching = driver.State == AiDriver.DriveState.Driving && driver.Reaching;
            if (move != Move.Reach || !reaching || (spot - movedFor).magnitude > ReachAgainWhenMoved)
            {
                bool behind = driver.BodyPoint(new Vector3(spot.x, 0f, spot.y)).y < 0f;
                driver.Reach(new Vector2(0f, behind ? -0.01f : 0.01f), new Vector3(spot.x, 0f, spot.y), speed);
                move = Move.Reach;
                movedFor = spot;
            }
            return;
        }
        if (face) Face(seen.Middle);
    }

    // Nose to `opponent`, turned again when it has moved, or when something has turned this robot off it since.
    private void Face(Vector2 opponent)
    {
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

    // Whether `at` (this robot's spot, or the opponent's middle) is within allianceGoalArea of the opponent's alliance
    // goal (SG9; Connor 12-24: no blocking a robot scoring on its alliance goal or near it).
    private bool NearTheirGoal(Vector2 at, out string goalName)
    {
        goalName = "";
        for (int j = 0; j < goals.Count && j < goalAt.Count; j++)
        {
            if (goals[j] == null || AiGoalValue.AllianceGoalOf(goals[j].name) != them) continue;
            if ((at - goalAt[j]).magnitude >= allianceGoalArea) continue;
            goalName = goals[j].name;
            return true;
        }
        return false;
    }

    private Footprint MyFootprint() => new Footprint
    {
        Middle = driver.Position, Forward = driver.Forward, Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth,
    };

    // This robot standing at `spot`, nose to `facing`.
    private Footprint FootprintAt(Vector2 spot, Vector2 facing) => new Footprint
    {
        Middle = spot, Forward = (facing - spot).sqrMagnitude > 1e-6f ? (facing - spot).normalized : Vector2.up,
        Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth,
    };

    private void FollowSay(string what)
    {
        if (what == followSaid) return;
        followSaid = what;
        Say(what);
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
        bool near = (pinOnPurpose || backingOffForSG9) && seen != null && seen.Robot != null && Gap(new Footprint
        {
            Middle = driver.Position, Forward = driver.Forward, Ahead = driver.FrontReach, Behind = driver.RearReach, Side = driver.HalfWidth,
        }, seen.Footprint) < tile;
        if ((count.Counting || near) && Time.time - since < backOffLimit) return;
        driver.Stop();
        move = Move.None;
        backingOffForSG9 = false;
        handsOffUntil = Time.time + handsOffSeconds;
        Say($"backed off: hands off {(seen != null ? seen.Robot.name : "it")} for {handsOffUntil - Time.time:F1} s (GG17)");
        State = TaskState.HandsOff;
    }

    // --- Reading the field ----------------------------------------------------------------------------

    private Seen See(RobotAlliance robot)
    {
        if (known.TryGetValue(robot, out Seen o)) return o;
        AiRobotBody body = AiRobotBody.Of(robot);
        if (body == null) return null;
        o = new Seen { Body = body, Intakes = robot.GetComponentsInChildren<IntakePull>(), Claws = robot.GetComponentsInChildren<ClawGrab>() };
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
    // Following on purpose: whether `o`, pushed from `from`, is against something fixed on the face the push meets
    // (its far end or its far side; both when the push meets it near a corner). Broader than Pinning above, which
    // counts only its far end: a robot followed and pushed all the time is pushed into goals and walls side first too,
    // and pushing it on there would hold it however the rule is read.
    private const float FarFace = 0.3f;     // a face is met by the push when the push is within ~72 degrees of square to it

    // A robot (its middle, the way it drives, half its length and width; `low`..`high` the height band searched),
    // pushed from `from`: something fixed against the face the push meets, its far end or its far side, and both
    // when the push meets it near a corner. Like WayOutShut, from FaceInset inside that face to touchingWithin out.
    public static bool PushMeetsFixed(Vector2 middle, Vector2 forward, float halfLength, float halfWidth, float low, float high,
                                      Vector2 from, float touchingWithin, out Collider found)
    {
        found = null;
        Vector2 p = middle - from;
        if (p.sqrMagnitude < 1e-6f) return false;
        p.Normalize();
        Vector2 r = new Vector2(forward.y, -forward.x);
        float thick = (touchingWithin + FaceInset) * 0.5f, shift = (touchingWithin - FaceInset) * 0.5f;
        float end = Vector2.Dot(forward, p), side = Vector2.Dot(r, p);
        if (Mathf.Abs(end) >= FarFace)
            found = FixedIn(middle + forward * (Mathf.Sign(end) * (halfLength + shift)), forward, halfWidth, thick, low, high);
        if (found == null && Mathf.Abs(side) >= FarFace)
            found = FixedIn(middle + r * (Mathf.Sign(side) * (halfWidth + shift)), r, halfLength, thick, low, high);
        return found != null;
    }

    private bool PushedIntoSomethingFixed(Seen o, Vector2 from)
    {
        Band(o, out float low, out float high);
        bool hit = PushMeetsFixed(o.Middle, o.Forward, o.HalfLength, o.HalfWidth, low, high, from, touchingWithin, out Collider found);
        if (hit) fixedFound = found;
        return hit;
    }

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
        low = rootY + o.Body.Low + FixedBandAbove;
        high = rootY + o.Body.High;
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
        AiLoadZones.Read(zoneAreas);
        foreach (AiLoadZones.Area a in zoneAreas) zones.Add((a.Alliance, a.Zone));
    }

    private readonly List<AiLoadZones.Area> zoneAreas = new List<AiLoadZones.Area>();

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
