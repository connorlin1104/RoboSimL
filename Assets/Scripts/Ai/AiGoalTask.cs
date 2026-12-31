using System.Collections.Generic;
using UnityEngine;
using static MatchRules;

// Plays for points on its own: picks the piece and the goal worth the most points per second, fetches
// the piece, scores it, and goes again.
//
// Slice 3c of Docs/Autonomous-Opponents.md: the first task controller that DECIDES. AiGoalChoice ranks
// the ways of scoring (arithmetic only); this reads the field for it, then runs the pickup and the
// score (AiPickup, AiScore) and acts on how they end.
//
// THE LOOP:
//   1. CHOOSE. Every piece standing or lying alone on the floor; every goal this robot may score on
//      (never the other alliance's own: SG9, AiGoalValue.MayScoreOn); each way up a piece can be made
//      to land. Seconds come from route costs: one flood from the robot and one from each goal
//      (AiNavGrid.Flood), over routeSpeed, plus the two overheads.
//   2. FETCH. AiPickup. For a lying piece it comes in along the piece from the end that is to land UP
//      (slice 3a: the far end lands down). Only along a CLEAR WAY: no other piece in the path of the
//      intake's mouth, or the intake swallows that one first (it holds two) and the piece it went for
//      is missed. So the cup in the middle of a ring of four lying pins (the field starts with four
//      such rings) waits until a side of the ring has been cleared, and a ring's pins are taken from
//      outside the ring.
//   3. SCORE. AiScore on the chosen goal. Once the scoring intake has the piece, which way up it will
//      land is READ, not predicted (the end ahead in that intake lands down: 10 of 10 in 3a), and the
//      goal is chosen again for that.
//   4. Again, from wherever that left it.
//
// WHEN IT GOES WRONG:
//   - A missed pickup: go again, up to triesPerPiece goes; then leave that piece alone. A miss leaves
//     the piece inside the circle its corners sweep, so going again backs straight off first.
//   - Stuck, or no way there: fetching, leave that piece alone; scoring, leave that goal alone.
//   - A miss or an OffTarget scoring: choose again, from where the piece is now (on the floor, or
//     still held). A goal missed missesPerGoal times is left alone.
//   - "Left alone" lasts forgetSeconds, or until the piece is knocked somewhere else.
//   - TOO CLOSE. Before it turns towards a piece, or sets off for a goal, with that thing inside the
//     circle its corners sweep turning on the spot, it first goes straight away from it: a turn would
//     knock the piece, or clip the goal.
//   - Holding something worth nothing anywhere: it puts it where it is worth 0 if it can, and if not
//     (worth less everywhere, or it fits nowhere) it empties its intakes where it stands. What it
//     puts down that way is not left alone: on the floor it may be worth fetching the right way up.
//     Put down twice, it is.
//
// It moves the robot only through AiDriver (a Reach, to back off) and the two task controllers, and
// runs the intakes only through their motors, like everything else here.
//
// Every AI robot has one (AiRobot.MakeAi adds it). Off until Begin. It runs before AiPickup and
// AiScore each physics step.
//
// FIELD STACKS (Connor 12-13: "irl its better to grab a stack"): a standing piece with one piece nested on it (a
// pin in a cup, 16 at the start) is ONE candidate, fetched by its bottom piece. The floor intake takes it whole
// (IntakePull: what rides on the piece it catches comes with it), and v3 lands the stack turned over: the top
// piece first, turned over, then the bottom one, turned over (AiPieceProbe.RunBatchStacks, 12-13: a stack each
// way up, cup and pin, four in all: each came in whole in one pickup and scored both pieces, each turned over).
// The price counts both pieces, as for two held.
//
// NOT YET: one piece a trip (it does not go for a second while holding one); a piece with another
// on it or in it (but a two-piece field stack's bottom), and a leaning piece, are left alone.
[DefaultExecutionOrder(-30)]
[DisallowMultipleComponent]
public class AiGoalTask : MonoBehaviour, AiChooser.ITask
{
    public enum TaskState
    {
        Off,            // not playing
        Waiting,        // nothing worth a trip just now: it looks again every lookEvery seconds
        BackingOff,     // going straight away from something too close to turn by
        Fetching,       // AiPickup is getting the piece
        Scoring,        // AiScore is putting it on the goal
        Emptying,       // running its intakes backwards to put down what is worth nothing anywhere
    }

    [Header("What a trip costs")]
    [Tooltip("The robot's average speed along a route, in units/s: route lengths over this are the " +
             "driving seconds. Below its top speed: it starts, slows for corners, and stops.")]
    public float routeSpeed = 6f;
    [Tooltip("Seconds to line up on a piece and take it, beyond driving to it.")]
    public float pickupSeconds = 3f;
    [Tooltip("Seconds a score takes beyond driving to the goal: handing over, lining up, raising, " +
             "backing in, lowering, letting go, leaving, stowing, and the goal's word.")]
    public float scoreSeconds = 9f;

    [Header("Trying again")]
    [Tooltip("Goes at one piece before it is left alone, after missed pickups.")]
    public int triesPerPiece = 3;
    [Tooltip("Misses and OffTargets on one goal before it is left alone.")]
    public int missesPerGoal = 2;
    [Tooltip("How long a piece or goal is left alone, in seconds.")]
    public float forgetSeconds = 30f;
    [Tooltip("A piece left alone that is knocked this far, in units, is worth another go at once.")]
    public float movedBy = 1f;
    [Tooltip("With nothing worth a trip, how often it looks again, in seconds.")]
    public float lookEvery = 1f;

    [Header("Room to turn")]
    [Tooltip("How far beyond the circle its corners sweep a thing has to be before it turns towards " +
             "it, in units: a turn on the spot is not on the spot (0.66 units of drift turning left).")]
    public float turnMargin = 0.7f;
    [Tooltip("The furthest it goes in one backing off, in units.")]
    public float maxBackOff = 4f;
    [Tooltip("How fast it backs off, in units/s.")]
    public float backOffSpeed = 3f;
    [Tooltip("Seconds one backing off may take beyond its distance at backOffSpeed: something may be in the way.")]
    public float backOffSeconds = 2.5f;

    [Header("Reading the floor")]
    [Tooltip("Degrees from upright below which a piece is standing.")]
    public float standingWithin = 30f;
    [Tooltip("Degrees from upright above which a piece is lying. Between the two it leans, and is left alone.")]
    public float lyingFrom = 60f;
    [Tooltip("How far above the floor a piece's lowest point may be and it still be on the floor, in units.")]
    public float onFloorWithin = 0.3f;

    public TaskState State { get; private set; } = TaskState.Off;
    // The piece it is fetching or carrying, and the goal it is taking it to.
    public Rigidbody Piece { get; private set; }
    public GoalStack Goal { get; private set; }
    // How the piece is to land on Goal, and what that is worth. Read off the piece once the scoring
    // intake has it; predicted (the flip map) before.
    public StackPiece LandsAs { get; private set; }
    public int Points { get; private set; }
    // How the flip map said Piece would land, when it chose it (LandsAs may be read off it later).
    public StackPiece Predicted { get; private set; }
    private Rigidbody predictedFor;
    // The choice that sent it after Piece.
    public AiGoalChoice.Choice Plan { get; private set; }
    // Every piece the goal said it scored, since Begin: which, where, the way up it was to land, and
    // what that was worth by its own sums.
    public struct Record
    {
        public Rigidbody Piece;
        public GoalStack Goal;
        public StackPiece LandsAs;
        public bool WasPredicted;       // it was chosen off the floor, so...
        public StackPiece Predicted;    // ...the way up the flip map said it would land, at the choice
        public int Points;
        public float Time;
    }
    public IReadOnlyList<Record> Scored => scored;
    public int Scores => scored.Count;
    private readonly List<Record> scored = new List<Record>();
    // Goes at the current piece so far.
    public int Tries { get; private set; }
    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    private const int LogLength = 200;
    private const float GoalRadius = 0.72f;     // a goal from its axis to its side: 1.44 wide
    private const float Slack = 0.2f;           // units a backing off goes beyond what it needs
    private const float Pointing = 30f;         // degrees: a piece this near dead ahead needs no turn on the spot
    private const float RoomAhead = 1f;         // units clear between the mouth and a piece ahead, to close on it
    private const int MaxDecisionsAStep = 4;
    private const float PastPiece = 0.3f;       // units the robot rolls on past a piece as it takes it
    private const float DefaultMouthHalfWidth = 0.93f;  // 654V_v3's floor intake, if it cannot be measured
    private const int EmptiesPerPiece = 2;

    private AiDriver driver;
    private AiPickup picker;
    private AiScore scorer;
    private IntakePull floorIntake, scoringIntake;
    private FieldLayout layout;
    private Alliance us;
    private readonly List<string> log = new List<string>();

    private Vector2 along;              // the line to come in along for Piece (zero: any)
    private Rigidbody chosen;           // the piece Decide chose, and so the one Goal was chosen for
    private float decidedAt;            // the physics step of the last decision, and how many it has made in it
    private int decisionsThisStep;
    private bool regoaled;              // Scoring: the goal has been chosen again off the piece in the scoring intake
    private TaskState afterBackOff;
    private float since;

    private struct Shunned { public float Until; public Vector3 At; }
    private readonly Dictionary<Object, Shunned> leftAlone = new Dictionary<Object, Shunned>();
    private readonly Dictionary<GoalStack, int> misses = new Dictionary<GoalStack, int>();
    private readonly Dictionary<Rigidbody, int> emptied = new Dictionary<Rigidbody, int>();
    private Vector2 backOffFrom;
    private float backOffAsked;
    private float mouthHalfWidth = DefaultMouthHalfWidth;
    private bool measuredMouth;

    // The field, read for AiGoalChoice.
    private readonly List<Rigidbody> bodies = new List<Rigidbody>();
    // The Load Zones (read once: they do not move), and for each the robot of ours other than this one in it.
    private readonly List<AiLoadZones.Area> zones = new List<AiLoadZones.Area>();
    private readonly List<RobotAlliance> oursInZone = new List<RobotAlliance>();
    private bool zonesRead;
    private RobotAlliance self;
    private readonly List<Bounds> bodyBounds = new List<Bounds>();
    private readonly List<Rigidbody> candidates = new List<Rigidbody>();    // the pieces, in pieceData's order
    private readonly List<Rigidbody> candidateOn = new List<Rigidbody>();   // ...and the piece nested on each, a field stack's top
    private readonly List<Vector2> candidateAlong = new List<Vector2>();    // ...and the line each way 0 comes in along
    private readonly List<AiGoalChoice.Piece> pieceData = new List<AiGoalChoice.Piece>();
    private readonly List<GoalStack> goals = new List<GoalStack>();
    private readonly List<List<StackPiece>> stacks = new List<List<StackPiece>>();
    private readonly List<AiGoalChoice.Goal> goalData = new List<AiGoalChoice.Goal>();
    private readonly HashSet<Rigidbody> onGoals = new HashSet<Rigidbody>();
    private readonly List<Rigidbody> seated = new List<Rigidbody>();
    private readonly List<Rigidbody> held = new List<Rigidbody>();
    private readonly List<Collider> colliders = new List<Collider>();
    private readonly List<bool> floorFoot = new List<bool>();    // bodies[i] is on the floor, nobody's
    private int current;                                        // the body CanComeIn is asked about
    private float[,] toGoal = new float[0, 0];
    private float[] fromRobot = new float[0];
    private readonly List<float[]> fromGoal = new List<float[]>();
    private AiNavGrid grid;

    void Awake()
    {
        driver = GetComponent<AiDriver>();
        picker = GetComponent<AiPickup>();
        scorer = GetComponent<AiScore>();
    }

    // Switched off part-way, it must not leave the robot doing what it was asked.
    void OnDisable()
    {
        if (State != TaskState.Off) Stop();
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Start playing. False if this robot cannot: no driver, pickup or scorer, or no intakes. `forget`: start
    // afresh, forgetting what it scored and what failed it; false is the chooser starting it again in a match.
    public bool Begin(bool forget = true)
    {
        if (!Ready())
        {
            Say("cannot play: this robot has not got a driver, a pickup, a scorer and two intakes");
            return false;
        }
        if (forget)
        {
            scored.Clear();
            leftAlone.Clear();
            misses.Clear();
            emptied.Clear();
        }
        Say(forget ? $"playing for {us}" : $"playing for {us} again");
        Decide();
        return true;
    }

    // What it would do now and what that is worth a second, with nothing done: the chooser's question
    // (AiChooser). The same reading of the field as Decide; nothing it has decided is touched.
    public AiChooser.Offer Price()
    {
        ways.Clear();
        if (!Ready()) return AiChooser.Offer.Nothing("this robot cannot score");
        if (scorer.Busy && State != TaskState.Scoring) return AiChooser.Offer.Nothing("the last score is still finishing");

        // Held in the floor intake, it is read as if the scoring intake had it already: a price, not a plan.
        held.Clear();
        scoringIntake.HeldPieces(held);
        if (held.Count == 0) floorIntake.HeldPieces(held);
        AiGoalChoice.Choice choice;
        if (held.Count > 0)
        {
            if (!ChooseForHeld(out choice, false)) return AiChooser.Offer.Nothing("what it holds is worth nothing on any goal it may use");
            ListWays(0);
            return OfferOf(choice);
        }
        ReadField(-1);
        if (!AiGoalChoice.Choose(pieceData, goalData, toGoal, Costs, us, -1, false, out choice))
            return AiChooser.Offer.Nothing("nothing on the floor is worth a trip");
        ListWays(-1);
        return OfferOf(choice);
    }

    public IReadOnlyList<AiChooser.Offer> Ways => ways;
    private readonly List<AiChooser.Offer> ways = new List<AiChooser.Offer>();
    private readonly List<AiGoalChoice.Choice> choices = new List<AiGoalChoice.Choice>();

    // The field as just read, listed for the teammate's sake. `only`: AiGoalChoice's, 0 for what it holds.
    private void ListWays(int only)
    {
        AiGoalChoice.List(pieceData, goalData, toGoal, Costs, us, only, choices);
        foreach (AiGoalChoice.Choice c in choices) ways.Add(OfferOf(c));
    }

    // A choice off the field as just read, as an offer.
    private AiChooser.Offer OfferOf(AiGoalChoice.Choice choice)
    {
        GoalStack goal = goals[choice.Goal];
        if (pieceData[choice.Piece].Held)
            return new AiChooser.Offer
            {
                Rate = choice.Rate, Points = choice.Expected, Seconds = choice.Seconds,
                What = $"score the {held[0].name} it holds on {goal.name}",
                Job = new AiAssignment.Job { Goal = goal, Piece = held[0], Also = held.Count > 1 ? held[1] : null },
            };
        // A cup ranked with the pin that follows it is worth nothing alone (SC3): the offer is the pair's, both
        // trips, as its rate is (the session caught a cup's 0 points throwing the offer away).
        bool pair = choice.FollowPin >= 0;
        Rigidbody piece = candidates[choice.Piece], top = candidateOn[choice.Piece];
        return new AiChooser.Offer
        {
            Rate = choice.Rate,
            Points = choice.Expected,
            Seconds = choice.Seconds + (pair ? choice.FollowSeconds : 0f),
            What = $"{piece.name}{(top != null ? $" with {top.name} in it" : "")} onto {goal.name}" +
                   (pair ? $", then {candidates[choice.FollowPin].name} on it" : "") +
                   (pieceData[choice.Piece].Less > 0f ? $" ({pieceData[choice.Piece].Less * 100f:F0}% off: another robot may be there first)" : ""),
            Job = new AiAssignment.Job { Goal = goal, Piece = piece, Also = top },
        };
    }

    // From choosing a piece until the goal has it and the robot is clear of the goal (AiScore finishes leaving
    // even when this has been stopped).
    public AiAssignment.Job Job
    {
        get
        {
            if (State == TaskState.BackingOff || State == TaskState.Fetching || State == TaskState.Scoring)
                return new AiAssignment.Job { Goal = Goal, Piece = Piece, Also = chosen != Piece ? chosen : null };
            return scorer != null && scorer.Busy ? new AiAssignment.Job { Goal = scorer.Goal } : default;
        }
    }

    public bool Idle => State == TaskState.Off || State == TaskState.Waiting;

    // Stopping it now leaves nothing half done: see MayStopIn.
    public bool MayStop => MayStopIn(State, picker != null ? picker.State : AiPickup.PickupState.Idle,
                                     floorIntake != null && scoringIntake != null && floorIntake.HeldCount + scoringIntake.HeldCount > 0);

    // A pickup may be called off on its way, not once the piece is going into the mouth (Closing); backing
    // off may, unless it is on its way to score what it holds; a score once AiScore has it, and emptying its
    // intakes, may not.
    public static bool MayStopIn(TaskState state, AiPickup.PickupState pickup, bool holding)
    {
        switch (state)
        {
            case TaskState.Off:
            case TaskState.Waiting: return true;
            case TaskState.BackingOff: return !holding;
            case TaskState.Fetching: return pickup == AiPickup.PickupState.Approaching;
            default: return false;
        }
    }

    // The driver, the pickup, the scorer and both intakes found, and which alliance it plays for.
    private bool Ready()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        if (picker == null) picker = GetComponent<AiPickup>();
        if (scorer == null) scorer = GetComponent<AiScore>();
        if (chooser == null) chooser = GetComponent<AiChooser>();
        if (floorIntake == null) floorIntake = AiPickup.FloorIntake(gameObject);
        if (scoringIntake == null) scoringIntake = AiScore.ScoringIntake(gameObject);
        if (driver == null || picker == null || scorer == null || floorIntake == null || scoringIntake == null) return false;
        us = RobotAlliance.Of(this);
        if (!measuredMouth) { mouthHalfWidth = MouthHalfWidth(); measuredMouth = true; }
        return true;
    }

    // Stop playing, where it is. What it holds, it keeps.
    public void Stop()
    {
        if (picker != null && (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing)) picker.Cancel();
        if (scorer != null && scorer.Busy) scorer.Cancel();
        if (State == TaskState.BackingOff && driver != null) driver.Stop();
        if (State == TaskState.Emptying) RunIntakes(0f);
        State = TaskState.Off;
    }

    // Is `thing` (a piece, a goal) being left alone just now? `at` is where it is now: a piece knocked
    // movedBy from where it was left alone is not.
    public bool IsLeftAlone(Object thing, Vector3 at)
    {
        if (thing == null || !leftAlone.TryGetValue(thing, out Shunned s)) return false;
        if (Time.time < s.Until && (at - s.At).magnitude <= movedBy) return true;
        leftAlone.Remove(thing);
        return false;
    }

    // --- The loop -------------------------------------------------------------------------------

    void FixedUpdate()
    {
        switch (State)
        {
            case TaskState.Waiting: if (Time.time - since >= lookEvery) Decide(); break;
            case TaskState.BackingOff: BackingOff(); break;
            case TaskState.Fetching: Fetching(); break;
            case TaskState.Scoring: Scoring(); break;
            case TaskState.Emptying: Emptying(); break;
        }
    }

    // What next: score what it holds, or choose a piece to fetch.
    private void Decide()
    {
        // A decision that ends at once (a goal that refuses, a piece already gone) decides again, in the
        // same step. A few is normal; more means going round in circles, so it waits instead.
        if (Time.fixedTime != decidedAt) { decidedAt = Time.fixedTime; decisionsThisStep = 0; }
        if (++decisionsThisStep > MaxDecisionsAStep) { Wait("every choice ended at once"); return; }
        // Called off while leaving the goal or stowing, AiScore still finishes that (its Cancel does
        // nothing then), and it is driving the robot. A pickup started now would be fighting it for
        // the wheels: its first look would see the scorer's reach as its own, arrived, and call a miss.
        if (scorer.Busy) { Wait("the last score is still finishing"); return; }

        held.Clear();
        scoringIntake.HeldPieces(held);
        if (held.Count == 0) floorIntake.HeldPieces(held);
        if (held.Count > 0) { ScoreHeld(); return; }

        ReadField(-1);
        LeaveTaken();
        if (!AiGoalChoice.Choose(pieceData, goalData, toGoal, Costs, us, -1, false, out AiGoalChoice.Choice choice))
        {
            Wait("nothing on the floor is worth a trip");
            return;
        }
        Rigidbody piece = candidates[choice.Piece];
        Tries = 0;
        Plan = choice;
        Piece = piece;
        // A stack is fetched by its bottom piece, but its top one lands first: the floor intake catches the top one
        // after the piece it rides on, and each catch enters slot 0. So that is the piece the goal was chosen for.
        Rigidbody landsFirst = candidateOn[choice.Piece] != null ? candidateOn[choice.Piece] : piece;
        chosen = landsFirst;
        Goal = goals[choice.Goal];
        LandsAs = choice.LandsAs;
        Predicted = choice.LandsAs;
        predictedFor = landsFirst;
        Points = choice.Points;
        along = choice.Against ? -candidateAlong[choice.Piece] : candidateAlong[choice.Piece];
        string follow = choice.FollowPin >= 0
            ? $", then {candidates[choice.FollowPin].name} on it for {choice.FollowPoints} more ({choice.Rate:F2} a second for the two)"
            : $" ({choice.Rate:F2} a second)";
        Rigidbody stackTop = candidateOn[choice.Piece];
        Say($"chose {piece.name}{(stackTop != null ? $" with {stackTop.name} in it (a stack, taken whole: {stackTop.name} lands first)" : "")} for {Goal.name}, to land {Describe(LandsAs)}{(pieceData[choice.Piece].Lying ? $" (lying: coming in from its {(choice.Against ? "far" : "near")} end)" : "")}: " +
            $"{Points} points in {choice.Seconds:F1} s{follow}");
        Fetch();
    }

    private void Fetch()
    {
        // A turn on the spot towards a piece inside the circle its corners sweep knocks it away. Unless
        // it is already about dead ahead, with room to close on it.
        Vector3 at = AiPickup.Where(Piece);
        Vector2 body = driver.BodyPoint(at);
        float mouthAhead = driver.BodyPoint(floorIntake.MouthCentre).y;
        bool ahead = along == Vector2.zero && Vector2.Angle(Vector2.up, body) <= Pointing && body.y >= mouthAhead + RoomAhead;
        if (!ahead && BackOffFrom(at, driver.TurnRadius + turnMargin, TaskState.Fetching)) return;

        Tries++;
        if (!picker.PickUp(Piece, along)) { FetchFailed(); return; }
        Enter(TaskState.Fetching);
    }

    private void Fetching()
    {
        switch (picker.State)
        {
            case AiPickup.PickupState.Approaching:
            case AiPickup.PickupState.Closing:
                return;
            case AiPickup.PickupState.Holding:
                Say($"has {Piece.name} (go {Tries})");
                Tries = 0;
                ScoreHeld();
                return;
            case AiPickup.PickupState.Failed:
                FetchFailed();
                return;
            default:
                Decide();   // called off by someone else
                return;
        }
    }

    private void FetchFailed()
    {
        AiPickup.Failure why = picker.Why;
        switch (why)
        {
            case AiPickup.Failure.Missed:
                if (Tries < triesPerPiece)
                {
                    Say($"missed {Piece.name} (go {Tries} of {triesPerPiece}): going again");
                    Fetch();
                    return;
                }
                Say($"missed {Piece.name} {Tries} times: leaving it alone");
                LeaveAlone(Piece, AiPickup.Where(Piece));
                break;
            case AiPickup.Failure.Stuck:
            case AiPickup.Failure.NoRoute:
                Say($"could not get to {Piece.name} ({why}): leaving it alone");
                if (Piece != null) LeaveAlone(Piece, AiPickup.Where(Piece));
                break;
            case AiPickup.Failure.NoIntake:
                Say("cannot pick anything up: stopping");
                Stop();
                return;
            default:
                Say($"did not get {(Piece != null ? Piece.name : "the piece")} ({why})");
                break;
        }
        Tries = 0;
        Decide();
    }

    // It holds something: take it to a goal. Which way up it lands is read once the scoring intake has
    // it; until then it is on its way to the goal chosen for it, or (holding something not chosen) to
    // any goal it goes on, while the intake takes it.
    private void ScoreHeld()
    {
        held.Clear();
        scoringIntake.HeldPieces(held);
        bool read = held.Count > 0;
        if (!read) floorIntake.HeldPieces(held);
        if (held.Count == 0) { Decide(); return; }
        Piece = held[0];

        GoalStack goal = null;
        if (read)
        {
            if (!ChooseGoalForHeld(out goal))
            {
                if (goalTaken) Wait(GoalTaken); else StartEmptying("worth nothing on any goal it may use");
                return;
            }
        }
        else if (Piece == chosen && Goal != null && Goal.TryGetSeat(Piece, out _))
            goal = Goal;
        else
            goal = AnyGoalFor(Piece);
        chosen = null;      // from here on the goal is chosen again for what it holds
        if (goal == null)
        {
            if (goalTaken) Wait(GoalTaken); else StartEmptying("it goes on no goal it may use");
            return;
        }
        Goal = goal;

        if (BackOffFrom(FieldLayout.PositionOf(goal), driver.TurnRadius + turnMargin + GoalRadius, TaskState.Scoring)) return;
        SendToScore();
    }

    private void SendToScore()
    {
        regoaled = false;
        held.Clear();
        scoringIntake.HeldPieces(held);
        regoaled = held.Count > 0;      // already read: chosen for what it is
        if (!scorer.ScoreOn(Goal))
        {
            Say($"cannot score on {Goal.name} ({scorer.Why})");
            ScoreFailed();
            return;
        }
        Enter(TaskState.Scoring);
    }

    private void Scoring()
    {
        if (!regoaled && scorer.State != AiScore.ScoreState.HandingOver && scorer.Busy)
        {
            regoaled = true;
            if (!ChooseGoalForHeld(out GoalStack goal))
            {
                scorer.Cancel();
                if (goalTaken) Wait(GoalTaken); else StartEmptying("worth nothing on any goal it may use, now it can see which way up it will land");
                return;
            }
            if (goal != Goal)
            {
                Say($"it will land {Describe(LandsAs)}: {goal.name} instead of {Goal.name}");
                scorer.Cancel();
                Goal = goal;
                if (!scorer.ScoreOn(Goal)) { Say($"cannot score on {Goal.name} ({scorer.Why})"); ScoreFailed(); }
                return;
            }
        }
        // The player's goal now: it keeps the piece and takes it to another, or waits. Past Approaching it finishes.
        if (scorer.State == AiScore.ScoreState.Approaching && chooser != null && chooser.PlayerHas(Goal))
        {
            Say($"on the way there, {Goal.name} is the player's: leaving it");
            scorer.Cancel();
            ScoreHeld();
            return;
        }
        if (scorer.Busy) return;

        if (scorer.State == AiScore.ScoreState.Scored)
        {
            scored.Add(new Record { Piece = Piece, Goal = Goal, LandsAs = LandsAs, WasPredicted = predictedFor == Piece, Predicted = Predicted, Points = Points, Time = Time.time });
            misses.Remove(Goal);
            Say($"scored {Piece.name} on {Goal.name}, {Describe(LandsAs)} ({Points} points by its own sums)");
            Decide();
            return;
        }
        if (scorer.State == AiScore.ScoreState.Failed) { ScoreFailed(); return; }
        Decide();   // called off by someone else
    }

    private void ScoreFailed()
    {
        AiScore.Failure why = scorer.Why;
        switch (why)
        {
            case AiScore.Failure.OffTarget:
            case AiScore.Failure.Missed:
                int n = misses.TryGetValue(Goal, out int m) ? m + 1 : 1;
                misses[Goal] = n;
                Say($"{why} on {Goal.name} ({n} of {missesPerGoal}): choosing again");
                if (n >= missesPerGoal) { LeaveAlone(Goal, FieldLayout.PositionOf(Goal)); misses.Remove(Goal); }
                break;
            case AiScore.Failure.Stuck:
            case AiScore.Failure.NoRoute:
                Say($"could not score on {Goal.name} ({why}): leaving it alone");
                LeaveAlone(Goal, FieldLayout.PositionOf(Goal));
                break;
            case AiScore.Failure.NoMechanism:
                Say("cannot score: stopping");
                Stop();
                return;
            default:
                Say($"did not score ({why}): choosing again");
                break;
        }
        Decide();
    }

    // The goal for what the scoring intake holds, read off it: the end ahead in that intake lands down.
    private bool ChooseGoalForHeld(out GoalStack goal)
    {
        goal = null;
        held.Clear();
        scoringIntake.HeldPieces(held);
        if (!ChooseForHeld(out AiGoalChoice.Choice choice, true)) return false;
        goal = goals[choice.Goal];
        LandsAs = choice.LandsAs;
        Points = choice.Points;
        return true;
    }

    // The best goal for `held` (filled by the caller), read the way the scoring intake lands it: the end
    // ahead lands down. Changes nothing it has decided. `leaveTaken`: not a goal another robot of ours is on (Taken).
    // False with goalTaken set: it is worth something, but only on such a goal. It keeps hold of it until that is free,
    // sooner than put it where it is worth nothing.
    private bool ChooseForHeld(out AiGoalChoice.Choice choice, bool leaveTaken)
    {
        choice = default;
        goalTaken = false;
        if (held.Count == 0) return false;
        Vector3 down = -new Vector3(driver.Forward.x, 0f, driver.Forward.y);
        if (!PieceHalves.TryStackPiece(held[0], down, out StackPiece first)) return false;
        StackPiece then = default;
        bool hasThen = held.Count > 1 && PieceHalves.TryStackPiece(held[1], down, out then);

        ReadField(0, new AiGoalChoice.Piece { Read = first, Held = true, HasThen = hasThen, Then = then, SecondsAlong = 0f });
        if (!AiGoalChoice.Choose(pieceData, goalData, toGoal, Costs, us, 0, true, out choice)) return false;
        if (leaveTaken && Taken(goals[choice.Goal]))
        {
            bool worth = choice.Rate > 0f;
            LeaveTaken();
            bool other = AiGoalChoice.Choose(pieceData, goalData, toGoal, Costs, us, 0, true, out choice);
            goalTaken = worth && (!other || choice.Rate <= 0f);
            if (!other || goalTaken) return false;
        }
        choice.LandsAs = first;
        return true;
    }

    private const string GoalTaken = "another robot of ours is on the goal for what it holds";
    private bool goalTaken;
    private AiChooser chooser;
    private bool Taken(object thing) => chooser != null && chooser.Taken(thing);

    // Out of the field as just read: the goals and the pieces another robot of ours has.
    private void LeaveTaken()
    {
        for (int j = 0; j < goals.Count; j++)
        {
            if (!goalData[j].Allowed || !Taken(goals[j])) continue;
            AiGoalChoice.Goal g = goalData[j];
            g.Allowed = false;
            goalData[j] = g;
        }
        for (int i = 0; i < pieceData.Count; i++)
        {
            if (pieceData[i].Held || !(Taken(candidates[i]) || Taken(candidateOn[i]))) continue;
            AiGoalChoice.Piece p = pieceData[i];
            p.SecondsAlong = p.SecondsAgainst = float.PositiveInfinity;
            pieceData[i] = p;
        }
    }

    // Any goal it may score on that the piece goes on, nearest first: somewhere to head for while the
    // scoring intake takes it and it can be read.
    private GoalStack AnyGoalFor(Rigidbody piece)
    {
        ReadGoals();
        goalTaken = false;
        GoalStack best = null;
        float nearest = float.PositiveInfinity;
        for (int j = 0; j < goals.Count; j++)
        {
            if (!goalData[j].Allowed || !goals[j].TryGetSeat(piece, out _)) continue;
            if (Taken(goals[j])) { goalTaken = true; continue; }
            float d = (driver.Position - Flat(FieldLayout.PositionOf(goals[j]))).sqrMagnitude;
            if (d < nearest) { nearest = d; best = goals[j]; }
        }
        return best;
    }

    // --- Backing off ----------------------------------------------------------------------------

    // If `thing` is nearer than `radius` to the middle of the wheels, go straight away from it (back
    // if it is ahead, forward if behind) until it is not, and then carry on with `then`. True if it
    // is backing off.
    private bool BackOffFrom(Vector3 thing, float radius, TaskState then)
    {
        Vector2 body = driver.BodyPoint(thing);
        if (body.magnitude >= radius) return false;
        // Straight back puts the thing further ahead, straight on further behind: whichever is the
        // shorter way out, if the way is clear. Its tail is often against the goal it just scored on.
        float level = Mathf.Sqrt(Mathf.Max(radius * radius - body.x * body.x, 0f));
        float back = Mathf.Min(level - body.y + Slack, maxBackOff), on = Mathf.Min(level + body.y + Slack, maxBackOff);
        bool forward = on < back;
        if (!WayClear(forward ? on : back, forward)) forward = !forward;
        float distance = forward ? on : back;
        if (!WayClear(distance, forward))
        {
            Say($"no room to back off either way from {(then == TaskState.Fetching ? (Piece != null ? Piece.name : "the piece") : (Goal != null ? Goal.name : "the goal"))}: turning where it is");
            return false;
        }
        BackOff(distance, then, forward);
        return true;
    }

    // Is there room to drive `distance` straight back (or on): nothing solid under the end of the robot
    // that leads, and its middle never somewhere the robot does not fit.
    private bool WayClear(float distance, bool forward)
    {
        if (grid == null) return true;
        Vector2 at = driver.Position, dir = forward ? driver.Forward : -driver.Forward;
        float lead = forward ? driver.FrontReach : driver.RearReach;
        for (float d = 0.25f; d <= distance + 1e-3f; d += 0.25f)
        {
            grid.CellAt(at + dir * (lead + d), out int x, out int z);
            if (!grid.InGrid(x, z) || grid.IsSolid(x, z) || grid.IsBlocked(at + dir * d)) return false;
        }
        return true;
    }

    private void BackOff(float distance, TaskState then, bool forward = false)
    {
        backOffFrom = driver.Position;
        backOffAsked = distance;
        Vector2 at = driver.Position, f = driver.Forward;
        if (forward)
        {
            Vector2 to = at + f * (driver.FrontReach + distance);
            driver.Reach(new Vector2(0f, driver.FrontReach), new Vector3(to.x, 0f, to.y), backOffSpeed);
        }
        else
        {
            Vector2 to = at - f * (driver.RearReach + distance);
            driver.Reach(new Vector2(0f, -driver.RearReach), new Vector3(to.x, 0f, to.y), backOffSpeed);
        }
        afterBackOff = then;
        Say($"backing off {(forward ? "forward" : "back")} {distance:F1} units before {(then == TaskState.Fetching ? "going for " + (Piece != null ? Piece.name : "the piece") : "setting off for " + (Goal != null ? Goal.name : "the goal"))}");
        Enter(TaskState.BackingOff);
    }

    private void BackingOff()
    {
        bool outOfTime = Time.time - since > backOffSeconds + backOffAsked / Mathf.Max(backOffSpeed, 0.1f);
        bool done = (driver.Reaching && driver.State == AiDriver.DriveState.Arrived) || !driver.Reaching || outOfTime;
        if (!done) return;
        driver.Stop();
        float went = (driver.Position - backOffFrom).magnitude;
        if (went < backOffAsked - 0.5f) Say($"backed off only {went:F1} of {backOffAsked:F1} units{(outOfTime ? ": out of time" : "")}");
        if (afterBackOff == TaskState.Fetching)
        {
            if (Piece == null || IntakePull.CarrierOf(Piece) != null) { Decide(); return; }
            Tries++;
            if (!picker.PickUp(Piece, along)) { FetchFailed(); return; }
            Enter(TaskState.Fetching);
        }
        else SendToScore();
    }

    // --- Putting down what is worth nothing -----------------------------------------------------

    private void StartEmptying(string why)
    {
        Say($"putting down what it holds: {why}");
        for (int i = 0; i < 2; i++)
        {
            held.Clear();
            (i == 0 ? floorIntake : scoringIntake).HeldPieces(held);
            foreach (Rigidbody p in held)
            {
                int n = emptied.TryGetValue(p, out int e) ? e + 1 : 1;
                emptied[p] = n;
                if (n >= EmptiesPerPiece) { LeaveAlone(p, AiPickup.Where(p)); emptied.Remove(p); }
            }
        }
        RunIntakes(-1f);
        Enter(TaskState.Emptying);
    }

    private void Emptying()
    {
        bool empty = floorIntake.HeldCount == 0 && scoringIntake.HeldCount == 0;
        if ((!empty || Time.time - since < 0.5f) && Time.time - since < 3f) return;
        RunIntakes(0f);
        Decide();
    }

    // Both intakes, `way` 1 in and -1 out, by their motors: the buttons a player holds.
    private void RunIntakes(float way)
    {
        foreach (IntakePull intake in new[] { floorIntake, scoringIntake })
            if (intake != null && intake.intakeMotor != null) intake.intakeMotor.SetInput(intake.reverseDirection ? -way : way);
    }

    // --- Reading the field ----------------------------------------------------------------------

    private AiGoalChoice.Overheads Costs => new AiGoalChoice.Overheads { Pickup = pickupSeconds, Score = scoreSeconds };

    // The goals, their stacks, who owns their yellow, and whether it may score on them.
    private void ReadGoals()
    {
        if (layout == null) FieldLayout.TryBuild(out layout);
        goals.Clear();
        goalData.Clear();
        onGoals.Clear();
        if (layout == null) return;
        foreach (FieldLayout.Quadrant q in layout.Quadrants) goals.AddRange(q.Goals);
        if (layout.MidfieldGoal != null) goals.Add(layout.MidfieldGoal);
        goals.RemoveAll(g => g == null || g.stackAnchor == null);
        while (stacks.Count < goals.Count) stacks.Add(new List<StackPiece>());
        for (int j = 0; j < goals.Count; j++)
        {
            GoalStack g = goals[j];
            PieceHalves.ReadGoal(g, stacks[j]);
            g.SeatedPieces(seated);
            foreach (Rigidbody p in seated) onGoals.Add(p);
            goalData.Add(new AiGoalChoice.Goal
            {
                Stack = stacks[j],
                YellowOwner = layout.YellowOwner(g),
                Allowed = AiGoalValue.MayScoreOn(g.name, us) && !IsLeftAlone(g, FieldLayout.PositionOf(g)),
                Less = chooser != null ? chooser.PlayersChance(g) : 0f,
            });
        }
    }

    // Everything AiGoalChoice needs. `heldAt` >= 0: put `heldPiece` in at that index (0), with the floor
    // pieces after it as pins that may follow a cup.
    private void ReadField(int heldAt, AiGoalChoice.Piece heldPiece = default)
    {
        ReadGoals();
        candidates.Clear();
        candidateAlong.Clear();
        candidateOn.Clear();
        pieceData.Clear();
        if (heldAt >= 0)
        {
            candidates.Add(held.Count > 0 ? held[0] : null);
            candidateAlong.Add(Vector2.zero);
            candidateOn.Add(null);
            pieceData.Add(heldPiece);
        }

        grid = driver.PricedGrid();
        Vector2 from = driver.Position;
        if (grid != null)
        {
            int cells = grid.Width * grid.Height;
            if (fromRobot.Length != cells) fromRobot = new float[cells];
            grid.Flood(from, fromRobot);
            while (fromGoal.Count < goals.Count) fromGoal.Add(new float[0]);
            for (int j = 0; j < goals.Count; j++)
            {
                if (!goalData[j].Allowed) continue;
                if (fromGoal[j].Length != cells) fromGoal[j] = new float[cells];
                grid.Flood(Flat(FieldLayout.PositionOf(goals[j])), fromGoal[j]);
            }
        }

        ReadFloorPieces(from);

        if (toGoal.GetLength(0) != pieceData.Count || toGoal.GetLength(1) != goals.Count)
            toGoal = new float[pieceData.Count, goals.Count];
        for (int i = 0; i < pieceData.Count; i++)
        {
            Vector2 at = i == heldAt ? from : Flat(AiPickup.Where(candidates[i]));
            for (int j = 0; j < goals.Count; j++)
                toGoal[i, j] = goalData[j].Allowed ? Seconds(grid != null ? grid.CostTo(fromGoal[j], at) : (at - Flat(FieldLayout.PositionOf(goals[j]))).magnitude) : float.PositiveInfinity;
        }
    }

    // The pieces standing or lying alone on the floor, nobody's, and not being left alone.
    private void ReadFloorPieces(Vector2 from)
    {
        bodies.Clear();
        bodyBounds.Clear();
        float floor = float.PositiveInfinity;
        foreach (Rigidbody rb in FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (rb.isKinematic || !GamePiece.IsPiece(rb.gameObject) || !SolidBounds(rb, out Bounds b)) continue;
            bodies.Add(rb);
            bodyBounds.Add(b);
            floor = Mathf.Min(floor, b.min.y);
        }

        // Everything lying or standing on the floor, carried by nobody: what can be in the way.
        floorFoot.Clear();
        for (int i = 0; i < bodies.Count; i++)
            floorFoot.Add(!onGoals.Contains(bodies[i]) && IntakePull.CarrierOf(bodies[i]) == null && bodyBounds[i].min.y <= floor + onFloorWithin);

        // Never a piece in the other alliance's Load Zone, nor in one of ours another robot of ours is in
        // (AiLoadZones).
        if (!zonesRead) { AiLoadZones.Read(zones); zonesRead = true; }
        if (self == null) self = GetComponentInParent<RobotAlliance>(true);
        AiLoadZones.OursIn(zones, self, us, oursInZone);

        float mouthAhead = Mathf.Max(driver.BodyPoint(floorIntake.MouthCentre).y, 0f);
        float standBack = picker.lineUp + mouthAhead;
        for (int i = 0; i < bodies.Count; i++)
        {
            Rigidbody p = bodies[i];
            Vector3 at = AiPickup.Where(p);
            if (!floorFoot[i]) continue;
            if (!AiLoadZones.MayFetchAt(Flat(at), us, zones, oursInZone, out _)) continue;
            current = i;
            if (IsLeftAlone(p, at)) continue;
            int on = NestedOnIt(i);     // a field stack's top: the stack is fetched whole, by its bottom piece
            if (on == -2 || (on < 0 && Stacked(i))) continue;
            float tilt = GoalStack.TiltFrom(p, Vector3.up);
            bool lying = tilt > lyingFrom;
            if (!lying && tilt > standingWithin) continue;
            if (on >= 0 && lying) continue;

            var data = new AiGoalChoice.Piece { Lying = lying, SecondsAlong = float.PositiveInfinity, SecondsAgainst = float.PositiveInfinity };
            Vector2 flat = Flat(at), axis = Vector2.zero;
            if (lying)
            {
                Vector3 a = GoalStack.StandingAxis(p, Vector3.up);
                axis = new Vector2(a.x, a.z);
                if (axis.sqrMagnitude < 0.25f) continue;
                axis.Normalize();
                if (!PieceHalves.TryStackPiece(p, new Vector3(axis.x, 0f, axis.y), out data.Read)) continue;
                if (CanComeIn(flat, axis, mouthAhead, standBack)) data.SecondsAlong = ToStage(flat, axis, standBack);
                if (CanComeIn(flat, -axis, mouthAhead, standBack)) data.SecondsAgainst = ToStage(flat, -axis, standBack);
            }
            else
            {
                if (on >= 0)
                {
                    // How a field stack lands, as AiPieceProbe.RunBatchStacks measured it (12-13).
                    if (!PieceHalves.TryStackPiece(bodies[on], Vector3.up, out StackPiece topRead) ||
                        !PieceHalves.TryStackPiece(p, Vector3.up, out StackPiece bottomRead)) continue;
                    data.Whole = true;
                    data.HasThen = true;
                    data.Read = AiGoalValue.TurnedOver(topRead);
                    data.Then = AiGoalValue.TurnedOver(bottomRead);
                }
                else if (!PieceHalves.TryStackPiece(p, Vector3.up, out data.Read)) continue;
                // Straight in from where it is, if that works; otherwise along the nearest line that does.
                Vector2 straight = (flat - from).sqrMagnitude > 1e-4f ? (flat - from).normalized : driver.Forward;
                if (CanComeIn(flat, straight, mouthAhead, standBack))
                    data.SecondsAlong = Seconds(Cost(flat - straight * standBack));
                else
                    for (int k = 1; k < 8 && float.IsInfinity(data.SecondsAlong); k++)
                    {
                        float turn = (k + 1) / 2 * 45f * (k % 2 == 1 ? 1f : -1f);
                        Vector2 d = Rotate(straight, turn);
                        if (!CanComeIn(flat, d, mouthAhead, standBack)) continue;
                        axis = d;
                        data.SecondsAlong = ToStage(flat, d, standBack);
                    }
            }
            if (float.IsInfinity(data.SecondsAlong) && float.IsInfinity(data.SecondsAgainst)) continue;
            if (chooser != null) data.Less = AiChooser.Both(chooser.LessForPiece(flat), chooser.PlayersChance(p));
            candidates.Add(p);
            candidateAlong.Add(axis);
            candidateOn.Add(on >= 0 ? bodies[on] : null);
            pieceData.Add(data);
        }
    }

    // A piece in or on another, or with another in or on it: left alone (picked up, both may come).
    // The piece standing nested on piece i, when i is the bottom of a two-piece field stack (a pin in a cup, 16 at the
    // start): -1 if nothing stands on it; -2 if it is no such bottom (it stands on something itself, or the stack is
    // taller than the floor intake holds). Such a stack comes into the intake whole (IntakePull: what rides on the
    // piece it catches comes with it).
    private int NestedOnIt(int i)
    {
        Rigidbody p = bodies[i];
        Vector3 at = AiPickup.Where(p);
        int top = -1;
        for (int k = 0; k < bodies.Count; k++)
        {
            if (k == i) continue;
            Rigidbody o = bodies[k];
            if (Flat(AiPickup.Where(o) - at).sqrMagnitude > 1f) continue;
            if (GoalStack.InPlaceOn(p, o)) return -2;
            if (GoalStack.InPlaceOn(o, p)) top = k;
        }
        if (top < 0) return -1;
        if (floorIntake.maxHeld < 2) return -2;
        Vector3 topAt = AiPickup.Where(bodies[top]);
        for (int k = 0; k < bodies.Count; k++)
            if (k != top && k != i && Flat(AiPickup.Where(bodies[k]) - topAt).sqrMagnitude <= 1f && GoalStack.InPlaceOn(bodies[k], bodies[top])) return -2;
        return top;
    }

    private bool Stacked(int i)
    {
        Rigidbody p = bodies[i];
        Vector3 at = AiPickup.Where(p);
        for (int k = 0; k < bodies.Count; k++)
        {
            if (k == i) continue;
            Rigidbody o = bodies[k];
            if (Flat(AiPickup.Where(o) - at).sqrMagnitude > 1f) continue;
            if (GoalStack.InPlaceOn(p, o) || GoalStack.InPlaceOn(o, p)) return true;
        }
        return false;
    }

    // Can the robot come in travelling `dir` to take a piece at `piece`: is there room for it where it
    // stands back to line up, where it is as the mouth reaches the piece, and for its nose then; and is
    // the way in clear?
    private bool CanComeIn(Vector2 piece, Vector2 dir, float mouthAhead, float standBack)
    {
        if (!ClearWay(piece, dir, standBack)) return false;
        if (grid == null) return true;
        Vector2 closing = piece - dir * mouthAhead, stand = piece - dir * standBack, nose = closing + dir * driver.FrontReach;
        grid.CellAt(nose, out int nx, out int nz);
        return !grid.IsBlocked(closing) && !grid.IsBlocked(stand) && grid.InGrid(nx, nz) && !grid.IsSolid(nx, nz);
    }

    // Is the path the intake's mouth sweeps, from where the robot stands back to just past the piece,
    // clear of every other piece on the floor (their footprints, not their middles: a lying pin is
    // long)? A piece in it is swallowed first.
    private bool ClearWay(Vector2 piece, Vector2 dir, float standBack)
    {
        Vector2 from = piece - dir * standBack, to = piece + dir * PastPiece;
        for (int k = 0; k < bodies.Count; k++)
        {
            if (k == current || !floorFoot[k]) continue;
            Bounds b = bodyBounds[k];
            if (StripMeetsBox(from, to, mouthHalfWidth, new Vector2(b.min.x, b.min.z), new Vector2(b.max.x, b.max.z))) return false;
        }
        return true;
    }

    // Does the strip `halfWidth` either side of the line from `a` to `b` overlap the box from `min` to
    // `max` (both on the floor)? Separating axes: the box's two and the strip's two.
    public static bool StripMeetsBox(Vector2 a, Vector2 b, float halfWidth, Vector2 min, Vector2 max)
    {
        Vector2 along = b - a;
        float halfLength = along.magnitude * 0.5f;
        if (halfLength < 1e-6f) return false;
        along /= halfLength * 2f;
        Vector2 across = new Vector2(-along.y, along.x), centre = (a + b) * 0.5f, boxCentre = (min + max) * 0.5f, boxHalf = (max - min) * 0.5f;
        foreach (Vector2 axis in new[] { Vector2.right, Vector2.up, along, across })
        {
            float strip = halfLength * Mathf.Abs(Vector2.Dot(along, axis)) + halfWidth * Mathf.Abs(Vector2.Dot(across, axis));
            float box = boxHalf.x * Mathf.Abs(axis.x) + boxHalf.y * Mathf.Abs(axis.y);
            if (Mathf.Abs(Vector2.Dot(boxCentre - centre, axis)) > strip + box) return false;
        }
        return true;
    }

    // Half the width of the floor intake's mouth (its trigger box), across the robot.
    private float MouthHalfWidth()
    {
        if (!(floorIntake.GetComponent<Collider>() is BoxCollider box)) return DefaultMouthHalfWidth;
        Vector2 f = driver.Forward, right = new Vector2(f.y, -f.x);
        float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
        for (int c = 0; c < 8; c++)
        {
            Vector3 corner = box.center + Vector3.Scale(box.size * 0.5f, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
            Vector3 w = box.transform.TransformPoint(corner);
            float d = Vector2.Dot(new Vector2(w.x, w.z), right);
            lo = Mathf.Min(lo, d);
            hi = Mathf.Max(hi, d);
        }
        return hi > lo ? (hi - lo) * 0.5f : DefaultMouthHalfWidth;
    }

    // Seconds to come in along `dir`: to the spot AiPickup goes to first, and the run up the line.
    private float ToStage(Vector2 piece, Vector2 dir, float standBack) =>
        Seconds(Cost(piece - dir * (standBack + picker.alongRun)) + picker.alongRun);

    private float Cost(Vector2 to) => grid != null ? grid.CostTo(fromRobot, to) : (to - driver.Position).magnitude;

    private float Seconds(float routeCost) => routeCost / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f);

    private bool SolidBounds(Rigidbody rb, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        rb.GetComponentsInChildren(colliders);
        foreach (Collider c in colliders)
        {
            if (c.isTrigger || !c.enabled) continue;
            if (any) bounds.Encapsulate(c.bounds); else { bounds = c.bounds; any = true; }
        }
        return any;
    }

    // --- What the steps share -------------------------------------------------------------------

    private void LeaveAlone(Object thing, Vector3 at)
    {
        if (thing != null) leftAlone[thing] = new Shunned { Until = Time.time + forgetSeconds, At = at };
    }

    private void Wait(string why)
    {
        if (State != TaskState.Waiting) Say($"waiting: {why}");
        Piece = null;
        Enter(TaskState.Waiting);
    }

    private void Enter(TaskState state)
    {
        State = state;
        since = Time.time;
    }

    private void Say(string what)
    {
        log.Add($"{Time.time:F1} s: {what}");
        if (log.Count > LogLength) log.RemoveAt(0);
    }

    // "pin Yellow down, Red up", "cup opaque half down".
    public static string Describe(StackPiece p) =>
        p.IsPin ? $"pin {p.Lower} down, {p.Upper} up" : $"cup opaque half {(p.OpaqueBelow ? "down" : "up")}";

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float r = degrees * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    // --- Seeing it ------------------------------------------------------------------------------

    void OnDrawGizmosSelected()
    {
        if (State == TaskState.Off) return;
        Gizmos.color = Color.cyan;
        if (Piece != null) Gizmos.DrawWireCube(AiPickup.Where(Piece), Vector3.one * 0.8f);
        if (Goal != null && Goal.stackAnchor != null)
        {
            Vector3 g = Goal.stackAnchor.position;
            Gizmos.DrawLine(g, g + Vector3.up * 6f);
            if (Piece != null) Gizmos.DrawLine(AiPickup.Where(Piece), g);
        }
    }
}
