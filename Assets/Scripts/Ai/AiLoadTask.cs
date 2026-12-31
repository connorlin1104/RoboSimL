using System.Collections.Generic;
using UnityEngine;
using static MatchRules;

// Takes match loads to the goals: chooses the load (which of the eight, so it lands the way that scores
// most), the goal and the loader worth the most points a second, parks under its own alliance's loader,
// takes the load as its human player drops it in, and scores it. Then again.
//
// Slice 3e of Docs/Autonomous-Opponents.md, the third task controller that decides.
//
// HOW 654V_v3 TAKES A LOAD (measured 12-10, AiMatchLoadProbe):
//   - Nose in under the loader with its floor intake running, and the load dropped from the manual
//     height: the Match Load button's way, the load falling into the robot. Every one of 12 loads, each
//     kind once, was caught whole, 0.25 to 0.5 s after it was dropped, and 37 of 38 over every run.
//     Driving into a load already standing at the loader's foot took only one piece of a stack in 4 of 5.
//   - The loader's gate must be up. It rises for any robot on the loader's tape (MatchLoaderController,
//     12-10): untagged, as an AI robot is, the gate stayed down, the robot stopped against it and the
//     load sat on the gate's shelf out of reach.
//   - The load is its human player's to drop (MatchLoaderController.RequestSpawn), the kind this task
//     chooses. The player's own choice (MatchLoadSettings) is left alone.
//
// WHICH WAY UP IT LANDS: the whole load turns over on its way through the robot. Its top piece lands
// first, and each piece with its top half down (24 of 24 pieces, read as they hung over the goal).
// That is 3a's rule again: in the scoring intake, the piece in slot 0 lands first and each piece's
// half AHEAD goes down. Once in 20 drops the floor intake caught a stack's two pieces the other way
// round, so once the scoring intake has it, it reads what it holds that way and scores THAT
// (Lands is only the plan).
//
// WHICH LOADS (Candidates), measured on the lite field:
//   - A pin alone: onto an empty goal (it falls 1.37 into the pocket, as every pin does there; 8 of 11
//     stayed in) or onto a cup (NOT measured on its own: counted as never missing until it is).
//   - A cup alone, lowered onto a pin: 5 of 5.
//   - A stack with the pin at the BOTTOM, which lands its cup first, onto a pin: 27 of 30 (9 of 9 in the
//     probe, 18 of 21 in AiLoadTaskSessionValidation's runs). The pin then drops into the cup's open top,
//     which funnels it; the 3 that fell off were the pin, the cup staying.
//   - Never a stack with the cup at the bottom. It lands its pin first, and its cup, let go 0.2 s
//     later, has to stay on the pin's narrow tip: 0 of 9, on an empty goal or onto a cup. Holding the
//     lift still while letting go, and letting go one piece at a time, did not save it (1 of 5, 2 of 6).
//
// THE LOOP:
//   1. CHOOSE. Every loader of ours, every goal it may score on (AiGoalValue.MayScoreOn), every
//      candidate load that goes on that goal's top (Goes): what it adds (AiGoalValue.OfAdding, the
//      scoreboard's own sums, in the order the pieces land), times how often it stays there (MissesOf:
//      a pin into the empty pocket falls back out 3 times in 11, a stack's pin 3 times in 30), over the seconds (the route to the
//      loader and from it to the goal over routeSpeed, plus loadSeconds and scoreSeconds).
//   2. GO to a spot square in front of the loader, standBack of floor between its intake's mouth and
//      the loader's spawn point, and turn the mouth to it.
//   3. PARK: roll in at parkSpeed until the loader stops it.
//   4. LOAD: floor intake running, ask the loader for the load, until the intake holds it all or
//      catchSeconds.
//   5. BACK OFF straight back, clear of the loader.
//   6. HAND OVER to the scoring intake, read what it holds, and choose the goal for THAT.
//   7. SCORE it (AiScore). Then choose again.
//   A loader that will not drop a load, or a take that catches nothing, leaves that loader alone for
//   forgetSeconds; a goal it missed, that goal. A load its alliance has run out of (MatchLoadSupply: in a
//   timed match, so many pins and cups each) is never chosen; one that runs out while it parks (a teammate
//   took the last) sends it back off to choose again. Parked, it may pick up a load an earlier visit did not
//   catch: then it takes that, and asks for nothing. With nothing worth a trip it looks again every
//   lookEvery seconds. Holding something (a piece it did not get to score), it scores that first.
//
// It moves the robot only through AiDriver, and works its intakes only through their motors, like
// everything else here. Every AI robot has one (AiRobot.MakeAi adds it). Off until Begin.
//
// NOT YET: a stack with the cup at the bottom (see above).
[DefaultExecutionOrder(-30)]
[DisallowMultipleComponent]
public class AiLoadTask : MonoBehaviour, AiChooser.ITask
{
    public enum TaskState
    {
        Off,            // not playing
        Waiting,        // nothing worth a trip just now: it looks again every lookEvery seconds
        Going,          // driving to the spot in front of the loader
        Facing,         // turning its intake's mouth to the loader
        Parking,        // rolling in under the loader until it stops
        Loading,        // intake running, the load dropped, until the intake has it
        BackingOff,     // straight back off the loader
        HandingOver,    // the scoring intake taking what the floor intake holds
        Scoring,        // AiScore taking it to the goal
    }

    [Header("What a trip costs")]
    [Tooltip("The robot's average speed along a route, in units/s: route lengths over this are the driving seconds.")]
    public float routeSpeed = 6f;
    [Tooltip("Seconds at the loader: lining up, parking, the drop, backing off and handing over. Measured 12-10 on the lite " +
             "field: 6.7 s from choosing to catching, with a short drive.")]
    public float loadSeconds = 7f;
    [Tooltip("Seconds scoring takes beyond the drive to the goal: lining up, raising, dropping, leaving, stowing. The goal " +
             "task's measured figure (AiGoalTask.scoreSeconds), the same AiScore.")]
    public float scoreSeconds = 9f;

    [Header("Taking a load")]
    [Tooltip("Units of floor between the floor intake's mouth and the loader's spawn point at the spot it lines up from.")]
    public float standBack = 4.5f;
    [Tooltip("How fast it rolls in under the loader, in units/s.")]
    public float parkSpeed = 2f;
    [Tooltip("The longest parking may take, in seconds.")]
    public float parkLimit = 6f;
    [Tooltip("Moved less than this, in units, for stalledFor seconds, and the loader has stopped it.")]
    public float stalledWithin = 0.02f;
    [Tooltip("Seconds without moving stalledWithin that count as stopped.")]
    public float stalledFor = 0.4f;
    [Tooltip("Seconds it stands parked, intake running, before it asks for the load: the robot settling.")]
    public float settleSeconds = 0.4f;
    [Tooltip("How long it waits for the intake to catch the load, in seconds. Measured: 0.25 to 0.5.")]
    public float catchSeconds = 3f;
    [Tooltip("How far it backs straight off the loader, in units.")]
    public float backOff = 3f;
    [Tooltip("How fast it backs off, in units/s.")]
    public float backOffSpeed = 3f;

    [Header("Trying again")]
    [Tooltip("How long a loader or goal that failed it is left alone, in seconds.")]
    public float forgetSeconds = 30f;
    [Tooltip("With nothing worth a trip, how often it looks again, in seconds.")]
    public float lookEvery = 1f;

    public TaskState State { get; private set; } = TaskState.Off;
    // At the choice: the loader, the load, the goal, and what it was worth (points, net).
    public MatchLoaderController Loader { get; private set; }
    public MatchLoadKind Kind { get; private set; }
    public GoalStack Goal { get; private set; }
    public int Worth { get; private set; }
    // Every load it took to a goal since Begin, and how that went.
    public struct Record
    {
        public MatchLoadKind Kind;
        public GoalStack Goal;
        public int Planned;         // what it reckoned the load was worth there
        public string Landing;      // what it held, in the order it would land, read before scoring
        public bool Leftover;       // pieces it already held, not a load it took (Kind means nothing then)
        public bool Scored;         // AiScore's word: every piece let go is in its place on the goal
        public float Time;
    }
    public IReadOnlyList<Record> Loads => loads;
    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    // One (loader, load, goal) as the choice sees it.
    public struct Option
    {
        public int Net;             // points it adds there, ours and theirs together
        public float Seconds;       // to fetch it and score it
        public bool LeftAlone;      // the loader or the goal failed it lately
        public float Misses;        // how often it falls off rather than staying there, 0 to 1 (MissesOf)
        public float Less;          // the part of its points taken off: the player may be after the loader or the goal. 0: none
        public float Expected => Net * (1f - Misses) * (1f - Less);
        public float Rate => Seconds > 0f ? Expected / Seconds : 0f;
    }

    // The loads it may choose (see the header): a pin alone either way up, a cup alone either way up,
    // and the four stacks with the pin at the bottom. Never a stack with the cup at the bottom.
    public static readonly MatchLoadKind[] Candidates =
    {
        MatchLoadKind.All[4], MatchLoadKind.All[5], MatchLoadKind.All[6], MatchLoadKind.All[7],
        MatchLoadKind.All[0].WithPinBottom(true), MatchLoadKind.All[1].WithPinBottom(true),
        MatchLoadKind.All[2].WithPinBottom(true), MatchLoadKind.All[3].WithPinBottom(true),
    };

    // How often a landing falls off the goal rather than staying, as measured (the header): a pin into
    // the empty pocket 3 times in 11; a stack landing its cup first, onto a pin, 3 times in 30; a cup
    // alone onto a pin never in 5. (Two pieces landing the pin first are never chosen, and held only after
    // a catch that came out the other way round: it tries them anyway.)
    // What it says, offering nothing, when every load it could use has run out (MatchLoadSupply).
    public const string LoadsRanOut = "its alliance's match loads have run out";

    public const float PinIntoPocketMisses = 3f / 11f;
    public const float StackOntoPinMisses = 3f / 30f;
    public static float MissesOf(IReadOnlyList<StackPiece> landing, IReadOnlyList<StackPiece> stack)
    {
        if (landing.Count == 0) return 0f;
        if (landing[0].IsPin) return stack.Count == 0 ? PinIntoPocketMisses : 0f;
        return landing.Count > 1 ? StackOntoPinMisses : 0f;
    }

    private const int LogLength = 200;
    private const float LineUpWithin = 0.05f;   // units its mouth may be off the spawn point's line after turning
    private const float LineUpRate = 90f;       // degrees/s
    private const float LineUpLimit = 4f;       // seconds turning may take
    private const float Beyond = 3f;            // parking aims the mouth this far past the spawn point
    private const float AskFor = 2f;            // seconds it keeps asking a loader that will not drop yet
    private const float HandOverLimit = 2f;     // seconds the scoring intake may take to take it all
    private const float BackOffSlack = 2f;      // seconds backing off may take beyond its distance at backOffSpeed
    private const float FacedPause = 0.3f;      // seconds it stands after turning, before it rolls in
    private const float HandedPause = 0.2f;     // seconds it waits after the hand-over before it reads what it holds

    private AiDriver driver;
    private AiChooser chooser;
    private AiPickup picker;
    private AiScore scorer;
    private IntakePull floorIntake, scoringIntake;
    private FieldLayout layout;
    private Alliance us;
    private readonly List<string> log = new List<string>();
    private readonly List<Record> loads = new List<Record>();
    private readonly Dictionary<Object, float> leftAlone = new Dictionary<Object, float>();

    private Vector3 spawnAt;        // the chosen loader's spawn point
    private Vector2 inward;         // from that loader toward the field
    private int expect;             // pieces in the load asked for
    private float since;
    private Vector2 lastAt;
    private float stillSince;
    private float handedAt;
    private bool rolling;
    private Vector2 backedFrom;
    private bool dropped;
    private string landing = "";
    private bool leftover;

    // The field, read for the choice.
    private readonly List<Option> options = new List<Option>();
    private readonly List<(MatchLoaderController loader, int kind, int goal)> choices = new List<(MatchLoaderController, int, int)>();
    private readonly List<GoalStack> goals = new List<GoalStack>();
    private readonly List<List<StackPiece>> stacks = new List<List<StackPiece>>();
    private readonly List<Alliance> owners = new List<Alliance>();
    private readonly List<bool> allowed = new List<bool>();
    private readonly List<StackPiece> lands = new List<StackPiece>();
    private readonly List<StackPiece> heldLands = new List<StackPiece>();
    private readonly List<Rigidbody> held = new List<Rigidbody>();
    private readonly List<float[]> fromGoal = new List<float[]>();
    private float[] fromRobot = new float[0];
    private AiNavGrid grid;
    // The Load Zones (read once: they do not move), and this robot, which does not count as in the way.
    private readonly List<AiLoadZones.Area> zones = new List<AiLoadZones.Area>();
    private bool zonesRead;
    private RobotAlliance self;
    private float checkedZoneAt;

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

    // Start playing. False if this robot cannot: no driver, intakes or scorer, no alliance, or no field.
    // `forget`: start afresh, forgetting what it loaded and what failed it; false is the chooser starting it
    // again in a match.
    public bool Begin(bool forget = true)
    {
        if (!Ready())
        {
            Say("cannot play: this robot has no driver, two intakes or scorer, or no alliance, or there is no field");
            return false;
        }
        if (forget)
        {
            loads.Clear();
            leftAlone.Clear();
        }
        Say(forget ? $"taking match loads for {us}" : $"taking match loads for {us} again");
        Decide();
        return true;
    }

    // What it would do now and what that is worth a second, with nothing done: the chooser's question
    // (AiChooser). The same reading of the field as Decide. Holding something, it offers nothing: what it
    // would do is score that, and that is the goal task's to offer.
    public AiChooser.Offer Price()
    {
        ways.Clear();
        if (!Ready()) return AiChooser.Offer.Nothing("this robot cannot take match loads");
        if (Holding > 0 && State != TaskState.Scoring && State != TaskState.HandingOver)
            return AiChooser.Offer.Nothing("it is holding something: scoring that is the goal task's");
        string why = ReadField();
        int best = Choose(options);
        if (best < 0) return AiChooser.Offer.Nothing(why ?? "no load is worth a trip");
        ListWays();
        return OfferOf(best);
    }

    public IReadOnlyList<AiChooser.Offer> Ways => ways;
    private readonly List<AiChooser.Offer> ways = new List<AiChooser.Offer>();

    // The best load for each loader and goal (ReadField lists the loads of one loader and goal together).
    private void ListWays()
    {
        int best = -1;
        for (int i = 0; i < options.Count; i++)
        {
            bool same = best >= 0 && choices[i].loader == choices[best].loader && choices[i].goal == choices[best].goal;
            if (!same && best >= 0) { ways.Add(OfferOf(best)); best = -1; }
            if (Worthwhile(options[i]) && (best < 0 || options[i].Rate > options[best].Rate)) best = i;
        }
        if (best >= 0) ways.Add(OfferOf(best));
    }

    private AiChooser.Offer OfferOf(int i)
    {
        Option o = options[i];
        var c = choices[i];
        return new AiChooser.Offer
        {
            Rate = o.Rate, Points = o.Expected, Seconds = o.Seconds,
            What = $"'{Candidates[c.kind]}' from {c.loader.name} for {goals[c.goal].name}",
            Job = new AiAssignment.Job { Loader = c.loader, Goal = goals[c.goal] },
        };
    }

    // The goal from choosing the load until the robot is clear of it; the loader until it has backed off it.
    public AiAssignment.Job Job => Idle ? default : new AiAssignment.Job
    {
        Goal = Goal, Loader = State == TaskState.HandingOver || State == TaskState.Scoring ? null : Loader,
    };

    public bool Idle => State == TaskState.Off || State == TaskState.Waiting;

    // Stopping it now leaves nothing half done: see MayStopIn.
    public bool MayStop => MayStopIn(State, rolling);

    // On its way, or turning to the loader: yes. Rolling in under it (the end of Facing, `rolling`), and
    // from there until the load is scored: no.
    public static bool MayStopIn(TaskState state, bool rolling)
        => state == TaskState.Off || state == TaskState.Waiting || state == TaskState.Going || (state == TaskState.Facing && !rolling);

    private bool Ready()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        if (picker == null) picker = GetComponent<AiPickup>();
        if (scorer == null) scorer = GetComponent<AiScore>();
        if (chooser == null) chooser = GetComponent<AiChooser>();
        if (floorIntake == null) floorIntake = AiPickup.FloorIntake(gameObject);
        if (scoringIntake == null) scoringIntake = AiScore.ScoringIntake(gameObject);
        us = RobotAlliance.Of(this);
        if (driver == null || scorer == null || floorIntake == null || scoringIntake == null || floorIntake == scoringIntake ||
            us == Alliance.None) return false;
        return layout != null || FieldLayout.TryBuild(out layout);
    }

    // Stop playing, where it is. Whatever it holds, it keeps.
    public void Stop()
    {
        if (State == TaskState.Scoring && scorer != null) scorer.Cancel();
        if (floorIntake != null && floorIntake.intakeMotor != null) floorIntake.intakeMotor.SetInput(0f);
        if (scoringIntake != null && scoringIntake.intakeMotor != null) scoringIntake.intakeMotor.SetInput(0f);
        if (State != TaskState.Off && State != TaskState.Waiting && State != TaskState.Scoring && driver != null) driver.Stop();
        State = TaskState.Off;
    }

    public bool IsLeftAlone(Object thing)
    {
        if (thing == null || !leftAlone.TryGetValue(thing, out float until)) return false;
        if (Time.time < until) return true;
        leftAlone.Remove(thing);
        return false;
    }

    // The pieces of `kind` from a `colour` loader in the order they land on a goal, each the way up it
    // lands: the load turned over, top piece first, each top half down (the header).
    public static void Lands(MatchLoadKind kind, FieldColour colour, List<StackPiece> into)
    {
        into.Clear();
        // In the loader, each piece's lower half and upper half.
        StackPiece pin = kind.ColourUp ? StackPiece.Pin(FieldColour.Yellow, colour) : StackPiece.Pin(colour, FieldColour.Yellow);
        StackPiece cup = StackPiece.Cup(opaqueBelow: !kind.GreyUp);
        // Top first, turned over.
        if (kind.Pieces == MatchLoadPieces.Pin) into.Add(AiGoalValue.TurnedOver(pin));
        else if (kind.Pieces == MatchLoadPieces.Cup) into.Add(AiGoalValue.TurnedOver(cup));
        else if (kind.PinBottom) { into.Add(AiGoalValue.TurnedOver(cup)); into.Add(AiGoalValue.TurnedOver(pin)); }
        else { into.Add(AiGoalValue.TurnedOver(pin)); into.Add(AiGoalValue.TurnedOver(cup)); }
    }

    // Does the first piece to land go on the top of `stack` (bottom first, as PieceHalves.ReadGoal
    // gives it)? A pin into the empty pocket or a cup, a cup onto a pin: GoalStack's own rule.
    public static bool Goes(IReadOnlyList<StackPiece> landing, IReadOnlyList<StackPiece> stack)
    {
        if (landing.Count == 0) return false;
        GoalStack.Kind top = stack.Count == 0 ? GoalStack.Kind.None : stack[stack.Count - 1].IsPin ? GoalStack.Kind.Pin : GoalStack.Kind.Cup;
        return GoalStack.Nests(landing[0].IsPin ? GoalStack.Kind.Pin : GoalStack.Kind.Cup, top);
    }

    // The best option: the most points a second (allowing for the misses), worth something, with a way
    // there, and nothing in it left alone. -1 when there is none. On a tie, the first.
    public static int Choose(IReadOnlyList<Option> options)
    {
        int best = -1;
        for (int i = 0; i < options.Count; i++)
        {
            Option o = options[i];
            if (!Worthwhile(o)) continue;
            if (best < 0 || o.Rate > options[best].Rate) best = i;
        }
        return best;
    }

    private static bool Worthwhile(Option o) => o.Net > 0 && !o.LeftAlone && !float.IsInfinity(o.Seconds) && !float.IsNaN(o.Seconds);

    // --- The loop -------------------------------------------------------------------------------

    void FixedUpdate()
    {
        switch (State)
        {
            case TaskState.Waiting: if (Time.time - since >= lookEvery) Decide(); break;
            case TaskState.Going: Going(); break;
            case TaskState.Facing: Facing(); break;
            case TaskState.Parking: Parking(); break;
            case TaskState.Loading: Loading(); break;
            case TaskState.BackingOff: BackingOff(); break;
            case TaskState.HandingOver: HandingOver(); break;
            case TaskState.Scoring: Scoring(); break;
        }
    }

    private bool Taken(object thing) => chooser != null && chooser.Taken(thing);
    private float PlayersChance(object thing) => chooser != null ? chooser.PlayersChance(thing) : 0f;
    private int Holding => floorIntake.HeldCount + scoringIntake.HeldCount;

    private void Decide()
    {
        // Called off while leaving a goal or stowing, AiScore still finishes that and is driving the
        // robot (slice 3c); a pickup under way is driving it too.
        if (scorer.Busy) { Wait("the last score is still finishing"); return; }
        if (picker != null && (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing))
        {
            Wait("a pickup is under way");
            return;
        }
        if (Holding > 0)
        {
            Say($"holding {Holding} piece{(Holding == 1 ? "" : "s")}: scoring {(Holding == 1 ? "it" : "them")} first");
            Goal = null;
            leftover = true;
            HandOver();
            return;
        }

        string why = ReadField();
        for (int i = 0; i < options.Count; i++)     // not from a loader, nor for a goal, another robot of ours has
            if (Taken(choices[i].loader) || Taken(goals[choices[i].goal])) { Option o2 = options[i]; o2.LeftAlone = true; options[i] = o2; }
        int best = Choose(options);
        if (best < 0) { Wait(why ?? "no load is worth a trip"); return; }
        var c = choices[best];
        Loader = c.loader;
        Kind = Candidates[c.kind];
        Goal = goals[c.goal];
        Option o = options[best];
        Worth = o.Net;
        leftover = false;
        expect = Kind.HasPin && Kind.HasCup ? 2 : 1;
        Say($"chose '{Kind}' from {Loader.name} for {Goal.name}: worth {o.Net} in {o.Seconds:F1} s ({o.Rate:F2} a second)");

        spawnAt = Loader.SpawnAnchor.position;
        inward = InwardOf(spawnAt);
        Vector2 spot = Spot(spawnAt, inward);
        if (!driver.DriveTo(new Vector3(spot.x, 0f, spot.y)))
        {
            Say($"no way to {Loader.name}: leaving it alone");
            LeaveAlone(Loader);
            Decide();
            return;
        }
        Enter(TaskState.Going);
    }

    private void Going()
    {
        if (Beaten()) return;
        switch (driver.State)
        {
            case AiDriver.DriveState.Driving: return;
            case AiDriver.DriveState.Arrived:
                driver.Swing(Mouth, spawnAt, LineUpWithin, LineUpRate);
                rolling = false;
                Enter(TaskState.Facing);
                return;
            default:
                Say($"could not get to {Loader.name} ({driver.State}): leaving it alone");
                LeaveAlone(Loader);
                Decide();
                return;
        }
    }

    // Turning to the loader, then standing FacedPause, then rolling in (AiMatchLoadProbe's way).
    private void Facing()
    {
        if (!rolling && Beaten()) return;
        if (!rolling)
        {
            if (driver.State == AiDriver.DriveState.Driving && Time.time - since <= LineUpLimit) return;
            driver.Stop();
            rolling = true;
            since = Time.time;
            return;
        }
        if (Time.time - since < FacedPause) return;
        Vector2 through = new Vector2(spawnAt.x, spawnAt.z) - inward * Beyond;
        driver.Reach(Mouth, new Vector3(through.x, 0f, through.y), parkSpeed);
        lastAt = driver.Position;
        stillSince = Time.time;
        Enter(TaskState.Parking);
    }

    // Until the loader has stopped it (no stalledWithin of movement for stalledFor), or parkLimit.
    // Then the intake on, settleSeconds, and the load asked for.
    private void Parking()
    {
        Vector2 at = driver.Position;
        if ((at - lastAt).magnitude > stalledWithin) { lastAt = at; stillSince = Time.time; }
        if (Time.time - stillSince < stalledFor && Time.time - since < parkLimit) return;

        driver.Stop();
        Run(floorIntake, 1f);
        dropped = false;
        Enter(TaskState.Loading);
    }

    private void Loading()
    {
        if (!dropped)
        {
            if (Time.time - since < settleSeconds) return;
            // Parked, its intake running, it can pick up a load an earlier visit did not catch, lying at
            // the loader's foot. Another load would have nowhere to go: it takes what it has.
            if (floorIntake.HeldCount > 0)
            {
                int n = floorIntake.HeldCount;
                Say($"picked up {n} piece{(n == 1 ? "" : "s")} left at {Loader.name}: taking {(n == 1 ? "it" : "them")} instead of a load");
                leftover = true;
                Run(floorIntake, 0f);
                StartBackingOff();
                return;
            }
            dropped = Loader.RequestSpawn(Kind) != null;
            if (dropped) { since = Time.time; return; }
            if (!MatchLoadSupply.Allows(Loader.Alliance, Kind))
            {
                Say($"'{Kind}' has run out for {us}: backing off to choose again");
                Run(floorIntake, 0f);
                StartBackingOff();
                return;
            }
            if (Time.time - since < settleSeconds + AskFor) return;
            Say($"{Loader.name} would not drop a load (no robot on its tape, or its last load still in it): leaving it alone");
            LeaveAlone(Loader);
            Run(floorIntake, 0f);
            StartBackingOff();
            return;
        }
        if (floorIntake.HeldCount < expect && Time.time - since < catchSeconds) return;
        Run(floorIntake, 0f);
        Say($"caught {floorIntake.HeldCount} of {expect} {(expect == 1 ? "piece" : "pieces")} in {Time.time - since:F2} s");
        if (floorIntake.HeldCount == 0) LeaveAlone(Loader);
        StartBackingOff();
    }

    private void StartBackingOff()
    {
        Vector2 at = driver.Position;
        backedFrom = at;
        Vector2 to = at - driver.Forward * (driver.RearReach + backOff);
        driver.Reach(new Vector2(0f, -driver.RearReach), new Vector3(to.x, 0f, to.y), backOffSpeed);
        Enter(TaskState.BackingOff);
    }

    private void BackingOff()
    {
        bool outOfTime = Time.time - since > BackOffSlack + backOff / Mathf.Max(backOffSpeed, 0.1f);
        if (driver.Reaching && driver.State == AiDriver.DriveState.Driving && !outOfTime) return;
        driver.Stop();
        float went = (driver.Position - backedFrom).magnitude;
        if (went < backOff - 0.5f) Say($"backed off only {went:F1} of {backOff:F1} units{(outOfTime ? ": out of time" : "")}");
        if (Holding == 0) { Decide(); return; }
        HandOver();
    }

    private void HandOver()
    {
        handedAt = float.NaN;
        Enter(TaskState.HandingOver);
        HandingOver();
    }

    // The scoring intake takes what the floor intake holds (AiScore's first step, done here so the
    // task can read what it holds the way it will land), then the goal for that.
    private void HandingOver()
    {
        if (float.IsNaN(handedAt))
        {
            if (floorIntake.HeldCount > 0 && scoringIntake.HeldCount < scoringIntake.maxHeld && Time.time - since < HandOverLimit)
            {
                Run(scoringIntake, 1f);
                return;
            }
            Run(scoringIntake, 0f);
            handedAt = Time.time;
        }
        if (Time.time - handedAt < HandedPause) return;

        // What it holds, in the order it lands: slot 0 first, each piece's half AHEAD down.
        scoringIntake.HeldPieces(held);
        if (held.Count == 0) floorIntake.HeldPieces(held);
        Vector2 f = driver.Forward;
        var down = new Vector3(f.x, 0f, f.y);
        heldLands.Clear();
        foreach (Rigidbody piece in held)
        {
            if (!PieceHalves.TryStackPiece(piece, -down, out StackPiece p)) break;
            heldLands.Add(p);
        }
        landing = Describe(heldLands);
        if (heldLands.Count == 0) { Wait($"holding {held.Count} piece{(held.Count == 1 ? "" : "s")} it cannot read"); return; }

        // The goal for what it holds: the chosen one if that still takes it, else the best that does.
        ReadGoals();
        FloodFromRobot();
        int best = -1;
        float bestRate = 0f;
        int bestNet = 0;
        bool taken = false;
        for (int j = 0; j < goals.Count; j++)
        {
            if (!allowed[j] || IsLeftAlone(goals[j]) || !Goes(heldLands, stacks[j])) continue;
            int net = AiGoalValue.OfAdding(stacks[j], heldLands, owners[j], us).Net;
            if (Taken(goals[j])) { taken |= net > 0; continue; }
            float seconds = Cost(fromRobot, Flat(FieldLayout.PositionOf(goals[j]))) / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f) + scoreSeconds;
            float rate = net * (1f - MissesOf(heldLands, stacks[j])) * (1f - PlayersChance(goals[j])) / Mathf.Max(seconds, 0.1f);
            if (goals[j] == Goal && net > 0) { best = j; bestNet = net; break; }
            if (best < 0 || rate > bestRate) { best = j; bestRate = rate; bestNet = net; }
        }
        // Worth something only on a goal another robot of ours is on: it keeps hold of it, and the chooser asks the goal task.
        if (taken && bestNet <= 0) { Wait("another robot of ours is on the goal for what it holds"); return; }
        if (best < 0) { Wait($"nowhere to put what it holds ({landing})"); return; }
        if (goals[best] != Goal) Say($"holds {landing}: scoring it on {goals[best].name} instead{(Goal != null ? $" of {Goal.name}" : "")}");
        Goal = goals[best];
        Worth = bestNet;
        if (!scorer.ScoreOn(Goal))
        {
            Say($"cannot score on {Goal.name} ({scorer.Why}): leaving it alone");
            LeaveAlone(Goal);
            Wait("choosing another goal");
            return;
        }
        Enter(TaskState.Scoring);
    }

    private void Scoring()
    {
        // The player's goal now: it keeps what it holds and takes it to another, or waits. Past Approaching it finishes.
        if (scorer.State == AiScore.ScoreState.Approaching && chooser != null && chooser.PlayerHas(Goal))
        {
            Say($"on the way there, {Goal.name} is the player's: leaving it");
            scorer.Cancel();
            Decide();
            return;
        }
        if (scorer.Busy) return;
        bool scored = scorer.State == AiScore.ScoreState.Scored;
        loads.Add(new Record { Kind = Kind, Goal = Goal, Planned = Worth, Landing = landing, Leftover = leftover, Scored = scored, Time = Time.time });
        if (scored) Say($"scored {landing} on {Goal.name}: worth {Worth}");
        else
        {
            Say($"did not score {landing} on {Goal.name} ({scorer.Why}): leaving that goal alone");
            LeaveAlone(Goal);
        }
        Decide();
    }

    // --- Reading the field ----------------------------------------------------------------------

    // Every (loader of ours, candidate load, goal it goes on), priced. A reason when there is nothing.
    private string ReadField()
    {
        options.Clear();
        choices.Clear();
        var ours = new List<MatchLoaderController>();
        foreach (MatchLoaderController l in FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude))
            if (l.Alliance == us && l.SpawnAnchor != null) ours.Add(l);
        if (ours.Count == 0) return $"there is no {us} loader";

        ReadGoals();
        FloodFromRobot();
        if (grid != null)
        {
            int cells = grid.Width * grid.Height;
            while (fromGoal.Count < goals.Count) fromGoal.Add(new float[0]);
            for (int j = 0; j < goals.Count; j++)
            {
                if (!allowed[j]) continue;
                if (fromGoal[j].Length != cells) fromGoal[j] = new float[cells];
                grid.Flood(Flat(FieldLayout.PositionOf(goals[j])), fromGoal[j]);
            }
        }

        FieldColour colour = AiToggleTask.ColourOf(us);
        string taken = null;
        bool ranOut = false;
        foreach (MatchLoaderController loader in ours)
        {
            RobotAlliance there = InTheWay(loader);
            if (there != null)
            {
                taken = $"{loader.name}'s Load Zone has {there.name} in it";
                continue;
            }
            Vector3 at = loader.SpawnAnchor.position;
            Vector2 spot = Spot(at, InwardOf(at));
            float toLoader = Cost(fromRobot, spot);
            bool loaderAlone = IsLeftAlone(loader);
            for (int j = 0; j < goals.Count; j++)
            {
                if (!allowed[j]) continue;
                float toGoal = grid != null && j < fromGoal.Count && fromGoal[j].Length > 0
                    ? grid.CostTo(fromGoal[j], spot) : (spot - Flat(FieldLayout.PositionOf(goals[j]))).magnitude;
                float seconds = (toLoader + toGoal) / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f) + loadSeconds + scoreSeconds;
                for (int k = 0; k < Candidates.Length; k++)
                {
                    if (!MatchLoadSupply.Allows(loader.Alliance, Candidates[k])) { ranOut = true; continue; }
                    Lands(Candidates[k], colour, lands);
                    if (!Goes(lands, stacks[j])) continue;
                    options.Add(new Option
                    {
                        Net = AiGoalValue.OfAdding(stacks[j], lands, owners[j], us).Net,
                        Seconds = seconds,
                        LeftAlone = loaderAlone || IsLeftAlone(goals[j]),
                        Misses = MissesOf(lands, stacks[j]),
                        Less = AiChooser.Both(PlayersChance(loader), PlayersChance(goals[j])),
                    });
                    choices.Add((loader, k, j));
                }
            }
        }
        if (options.Count > 0) return null;
        if (ranOut)
        {
            MatchLoadSupply supply = MatchLoadSupply.Current;
            return $"{LoadsRanOut} ({supply?.PinsLeft(us)} pins, {supply?.CupsLeft(us)} cups left)";
        }
        return taken != null ? taken + ": left to it" : null;
    }

    // Another robot in the Load Zone of `loader`, any alliance, or null. A loader of ours with a robot of ours there
    // is theirs to use (Connor 12-24: a teammate "shouldn't get in my way and do something else"), and one with an
    // opponent there it would have to push out of the way.
    public RobotAlliance InTheWay(MatchLoaderController loader)
    {
        if (!zonesRead) { AiLoadZones.Read(zones); zonesRead = true; }
        if (self == null) self = GetComponentInParent<RobotAlliance>(true);
        foreach (AiLoadZones.Area a in zones)
        {
            if (a.Loader != loader) continue;
            RobotAlliance r = AiLoadZones.OtherIn(a, self, Alliance.None);
            if (r != null) return r;
        }
        return null;
    }

    // On its way or turning to it: another robot got there first. It leaves the loader to it and chooses again.
    private bool Beaten()
    {
        if (Time.time - checkedZoneAt < lookEvery) return false;
        checkedZoneAt = Time.time;
        RobotAlliance there = InTheWay(Loader);
        if (there == null) return false;
        Say($"{there.name} is in {Loader.name}'s Load Zone: leaving it to them");
        driver.Stop();
        Decide();
        return true;
    }

    // The goals, their stacks, who owns their yellow, and whether it may score on them.
    private void ReadGoals()
    {
        goals.Clear();
        owners.Clear();
        allowed.Clear();
        foreach (FieldLayout.Quadrant q in layout.Quadrants) goals.AddRange(q.Goals);
        if (layout.MidfieldGoal != null) goals.Add(layout.MidfieldGoal);
        goals.RemoveAll(g => g == null || g.stackAnchor == null);
        while (stacks.Count < goals.Count) stacks.Add(new List<StackPiece>());
        for (int j = 0; j < goals.Count; j++)
        {
            PieceHalves.ReadGoal(goals[j], stacks[j]);
            owners.Add(layout.YellowOwner(goals[j]));
            allowed.Add(AiGoalValue.MayScoreOn(goals[j].name, us));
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

    private float Cost(float[] flood, Vector2 to) => grid != null && flood.Length > 0 ? grid.CostTo(flood, to) : (to - driver.Position).magnitude;

    // Where it lines up for a loader: square in front of its spawn point, the floor intake's mouth on
    // the spawn point's line and standBack short of it.
    private Vector2 Spot(Vector3 spawn, Vector2 toField)
    {
        Vector2 mouth = Mouth;
        var across = new Vector2(toField.y, -toField.x);   // the robot's LEFT, facing the loader (Mouth.x counts right)
        return new Vector2(spawn.x, spawn.z) + toField * (mouth.y + standBack) + across * mouth.x;   // centre = line - right * x
    }

    // From a loader's spawn point toward the field: away from the nearest perimeter wall.
    private static Vector2 InwardOf(Vector3 spawn)
    {
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return Vector2.zero;
        float toMinX = spawn.x - minX, toMaxX = maxX - spawn.x, toMinZ = spawn.z - minZ, toMaxZ = maxZ - spawn.z;
        float nearest = Mathf.Min(Mathf.Min(toMinX, toMaxX), Mathf.Min(toMinZ, toMaxZ));
        return nearest == toMinX ? Vector2.right : nearest == toMaxX ? Vector2.left : nearest == toMinZ ? Vector2.up : Vector2.down;
    }

    // The floor intake's mouth as a point of the robot (across, ahead of the middle of its wheels).
    private Vector2 Mouth => driver.BodyPoint(floorIntake.MouthCentre);

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    public static string Describe(IReadOnlyList<StackPiece> pieces)
    {
        var parts = new List<string>();
        foreach (StackPiece p in pieces)
            parts.Add(p.IsPin ? $"pin {p.Lower}/{p.Upper}" : $"cup {(p.OpaqueBelow ? "opaque" : "clear")} down");
        return parts.Count == 0 ? "nothing" : string.Join(", then ", parts);
    }

    // Forward on an intake's motor is "take in", unless it was built the other way round.
    private static void Run(IntakePull intake, float way) =>
        intake.intakeMotor.SetInput(intake.reverseDirection ? -way : way);

    private void LeaveAlone(Object thing)
    {
        if (thing != null) leftAlone[thing] = Time.time + forgetSeconds;
    }

    private void Wait(string why)
    {
        if (State != TaskState.Waiting) Say($"waiting: {why}");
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
}
