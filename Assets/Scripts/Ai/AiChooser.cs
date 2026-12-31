using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using static MatchRules;

// Plays a whole match for one robot: chooses which of its four tasks to do, lets that one run, asks
// again, and parks in the Midfield at the end when that pays more than one more score.
//
// Slice 3g of Docs/Autonomous-Opponents.md. The four tasks (AiGoalTask, AiToggleTask, AiLoadTask,
// AiBlockTask) each already choose the best thing of their own kind, in points a second. This asks each
// one what that is (Price: the same reading of the field its own Decide does, with nothing done), and
// runs the one worth the most.
//
// THE LOOP:
//   1. ASK. Every task offers its points a second; nothing worth doing offers nothing. The block task every
//      lookEvery seconds (an opponent can pick something up at any moment), the other three every
//      priceEvery (what they offer changes slowly, and asking reads the whole field: measured 12-12 on the
//      full field, the goal task 19-47 ms, the matchload task 11-28 ms). One task at a time, and one
//      between all the AI robots a drawn frame: they take turns (AiPriceTurn). When the task it is running runs out of things to
//      do, it asks all four again before it chooses.
//   2. CHOOSE the best (Choose). The task it is already doing counts keepBonus more, so two tasks worth
//      about the same do not take turns, each throwing away the other's drive.
//   3. SWITCH: stop the one running, start the chosen one. Never in the middle of something that would
//      be left half done (each task's MayStop): a strike on a Toggle, parking under a loader and taking
//      the load, a score once AiScore has it, the 3-count backing off a robot it held (GG17). It asks
//      again once that is over.
//   4. THE END OF THE MATCH, with the match clock running: every robot in the Midfield at the end is 8
//      (SC6), and one more of ours there can make the Midfield goal's yellow ours. It plays on until the
//      last moment and only then drives in, to get there with arriveWith seconds left (Connor 12-24: "they
//      go to the middle way to early. like they should only really try last 2-3 seconds"):
//        - Before it sets off, it starts no trip that would not be over by then (FitsBeforeParking): a
//          score or a load cannot be stopped part-way. Blocking can, so it may block to the last moment.
//        - With nothing that fits, it waits just outside the Midfield (readyDepth from the centre), so the
//          drive in at the end is short.
//        - It sets off once the clock is down to the drive there plus arriveWith (ShouldPark), unless the
//          next trip still fits before the buzzer and is worth more.
//      Parked, it stays; pushed out, it goes back in.
// A task that was stopped and started again keeps what it learned (what failed it, and for how long:
// Begin(forget: false)). The first start in a match forgets.
//
// It moves the robot only through the tasks and AiDriver. Every AI robot has one (AiRobot.MakeAi adds
// it). Off until Begin. It runs before the tasks each physics step.
//
// TWO AI ROBOTS OF ONE ALLIANCE SHARE THE JOBS OUT (slice 5, AiAssignment). Before it chooses, it finds the best
// pair of jobs for the two of them, and chooses from what does not clash with its teammate's half:
//   - Its teammate is doing the job this one should have: the teammate moves to its own first (GiveWay).
//   - Its own job is now its teammate's: it starts again on another.
//   - A task also chooses for itself, between askings (after a score, or seeing how a piece will land). So every
//     task asks Taken before it settles on anything, and the two are never on the same job.
//
// YOU AS ITS TEAMMATE (slice 6b): it cannot read your job, so it guesses it from how you drive (AiPlayerGuess).
//   - What you are clearly likeliest after, a goal you are at, or a Toggle you are working, is yours (PlayerHas): it leaves that, even on its way there.
//   - A score or a load is called off for you only while it is still driving to the goal (the tasks ask PlayerHas).
//   - What you may be after counts for less, by that chance (PlayersChance).
//   - Drive at it, and it moves out of your way (MayMoveAside says when; AiMakeWay how), then carries on.
//
// HOW WELL THE TWO TALK (`communication`, AiTeamTalk, slice 5d). 1: all of the above, on its teammate's real job. Lower:
// it hears of that job late, and of some never.
//   - What it has heard is up to date: the best pair, as above.
//   - It is not: it keeps off the last job it heard of, chooses for itself, and asks its teammate to move for nothing.
//   - The two can then be on one job. The first to hear sorts it out.
// 0: neither hears a thing, and each chooses for itself.
//
// THE OPPONENTS (AiRivals): a piece one of them is about to take, or a Toggle one of them is at, counts for less. The
// goal and Toggle tasks ask how much (LessForPiece, LessForToggle) as they read the field.
[DefaultExecutionOrder(-40)]
[DisallowMultipleComponent]
public class AiChooser : MonoBehaviour
{
    // What a task would do next, as the chooser sees it.
    public struct Offer
    {
        public float Rate;      // points a second, to rank by: a cup ranked with the pin that follows it has the pair's
        public float Points;    // the next trip's points, as the task expects them (after misses and odds)
        public float Seconds;   // the next trip's seconds
        public string What;     // in words; when it offers nothing, why
        public AiAssignment.Job Job;    // the goal, pieces, Toggle, loader or opponent it uses up

        public bool Any => Rate > 0f && Points > 0f && Seconds > 0f && !float.IsInfinity(Seconds) && !float.IsNaN(Seconds) &&
                           !float.IsInfinity(Rate) && !float.IsNaN(Rate);

        public static Offer Nothing(string why) => new Offer { What = why };

        public override string ToString() => Any ? $"{What}: {Points:F1} in {Seconds:F1} s ({Rate:F2} a second)" : $"nothing ({What})";
    }

    // What every task gives the chooser.
    public interface ITask
    {
        bool Begin(bool forget);
        void Stop();
        Offer Price();
        // Every way it could go at the last Price, for when a teammate has the best one. Not sorted; the best is among them.
        IReadOnlyList<Offer> Ways { get; }
        // What it is doing now uses up: empty when it is not doing anything.
        AiAssignment.Job Job { get; }
        bool Idle { get; }      // not running, or running with nothing worth doing (Waiting)
        bool MayStop { get; }   // stopping it now leaves nothing half done
    }

    public enum Phase
    {
        Off,        // not playing
        Choosing,   // running the task worth the most (or none, with nothing worth doing)
        Parking,    // the end of the match: driving into the Midfield
        Parked,     // in the Midfield, staying there
    }

    // The tasks, in the order Offers lists them.
    public static readonly string[] TaskNames = { "goal", "Toggle", "match load", "block" };

    [Tooltip("How often it asks the block task again, in seconds: an opponent can pick something up at any moment.")]
    public float lookEvery = 0.5f;
    [Tooltip("How often it asks the goal, Toggle and matchload tasks again, in seconds: what they offer changes slowly, " +
             "and asking them reads the whole field.")]
    public float priceEvery = 2f;
    [Tooltip("The task it is doing counts as worth this much more than its offer: 0.3 = 30% more. Stops two tasks worth " +
             "about the same taking turns.")]
    public float keepBonus = 0.3f;

    [Header("Its teammate")]
    [Tooltip("How well it and its AI teammate share out the jobs. 1: each always knows the other's. Lower: it hears late " +
             "(up to 4 s) and misses some. 0: each plays for itself. The lower of the two robots' settings counts.")]
    [Range(0f, 1f)] public float communication = 1f;
    [Tooltip("Which of its teammate's jobs it misses: the same number, the same ones. 0: different every match.")]
    public int talkSeed;

    [Tooltip("It guesses what the player on its side is going for, and leaves that to them. Off: it only keeps off a goal " +
             "they are at.")]
    public bool leaveToPlayer = true;
    [Tooltip("It moves out of the way when the player on its side drives at it. Not in the middle of scoring, loading or a " +
             "Toggle, and not once it is parking for the end.")]
    public bool moveAside = true;

    [Header("The opponents")]
    [Tooltip("The part taken off a piece's points when an opponent with room for it is nearer and on its way there: 0.5 = " +
             "it counts half. Never all of it (0.9 at the most).")]
    [Range(0f, AiRivals.MostLess)] public float lessForPiece = 0.5f;
    [Tooltip("The part taken off a Toggle's points when an opponent is at it, and nearer than this robot.")]
    [Range(0f, AiRivals.MostLess)] public float lessForToggle = 0.5f;

    [Header("The end of the match")]
    [Tooltip("The robot's average speed along a route, in units/s: the drive to the Midfield over this is its seconds.")]
    public float routeSpeed = 6f;
    [Tooltip("Seconds kept in hand when working out whether a trip fits in the time left.")]
    public float parkMargin = 3f;
    [Tooltip("Seconds left on the match clock it plans to get into the Midfield with. It sets off then and not before " +
             "(Connor 12-24: only the last 2-3 seconds).")]
    public float arriveWith = 3f;
    [Tooltip("From the field's centre to where it waits for the end when nothing else fits before it sets off, in units: " +
             "just outside the Midfield (its corners are 5.85 out, and a v3 reaches 2.7 from its middle).")]
    public float readyDepth = 9.5f;
    [Tooltip("From the field's centre to where it parks, in units, on the side it comes from. The Midfield's corners are " +
             "5.85 from the centre and its sides 4.13; the Midfield goal stands in the middle.")]
    public float parkDepth = 3.5f;
    [Tooltip("Within this of the spot it parks on, in units, it has parked.")]
    public float parkedWithin = 1f;

    public Phase State { get; private set; } = Phase.Off;
    // The task it is running, an index into TaskNames; -1 for none.
    public int Doing { get; private set; } = -1;
    public string DoingName => Doing >= 0 ? TaskNames[Doing] : State == Phase.Parking || State == Phase.Parked ? "Midfield"
                             : Readying ? "waiting by the Midfield" : "nothing";
    // Nothing fits before it sets off for the Midfield: it waits by it, at ReadySpot.
    public bool Readying { get; private set; }
    public Vector2 ReadySpot { get; private set; }
    // What each task offered at the last look, in TaskNames' order.
    public IReadOnlyList<Offer> Offers => offers;
    // ...and of those, what was this one's to choose from, beside its teammate's half.
    public IReadOnlyList<Offer> Open => open;
    public Vector2 ParkSpot { get; private set; }
    public float ParkStartedAt { get; private set; } = -1f;     // Time.time it set off for the Midfield
    public float ParkStartedWith { get; private set; } = -1f;   // match seconds left then
    public float ParkSecondsEstimate { get; private set; } = -1f;   // ...and the seconds it reckoned the drive would take

    // Each switch it made, oldest first: for the checks.
    public struct Switch
    {
        public float Time;
        public int From, To;    // TaskNames indices; -1 = none
        public bool FromIdle;   // the task it left had run out of things to do
    }
    public IReadOnlyList<Switch> Switches => switches;

    // What asking costs, in milliseconds of one physics step: each step it asked a task in, and the longest.
    public int Prices { get; private set; }
    public float TotalPriceMs { get; private set; }
    public float LongestStepMs { get; private set; }
    // ...and the longest asking of each task, in TaskNames' order.
    public IReadOnlyList<float> LongestPriceMs => longestPrice;
    // The longest it has waited for its turn to ask, in seconds of game time (AiPriceTurn).
    public float LongestWait { get; private set; }

    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    private const int LogLength = 200;
    public const int BlockTask = 3;         // its index in TaskNames: asked every lookEvery, and never too long to start near the end
    private const float RetryEvery = 1f;    // seconds between drives into the Midfield when one ended outside it
    private const float FarFromTheEnd = 30f;    // seconds: longer than any drive to the Midfield (a full field's ~80 units at 6 u/s is 13, and 19 at the least drivingSkill)

    private AiDriver driver;
    private FieldLayout layout;
    private Alliance us;
    private MatchClock clock;
    private ITask[] tasks;
    private readonly bool[] begun = new bool[4];
    private readonly Offer[] offers = new Offer[4];
    private readonly Offer[] fitting = new Offer[4];    // the offers that would be over before it sets off for the Midfield
    private readonly float[] pricedAt = new float[4];
    private readonly float[] longestPrice = new float[4];
    private readonly List<Switch> switches = new List<Switch>();
    private readonly List<string> log = new List<string>();
    private readonly List<RobotAlliance> inMidfield = new List<RobotAlliance>();
    private readonly List<StackPiece> midfieldStack = new List<StackPiece>();
    private readonly List<IReadOnlyList<StackPiece>> oneStack = new List<IReadOnlyList<StackPiece>>();
    private float[] fromRobot = new float[0];
    private RobotAlliance self;
    private float staleFrom;        // every task must be asked again after this before it chooses
    private float parkRouteAt = float.NegativeInfinity;
    private float parkRouteSeconds;
    private bool wasIdle;
    private float wantedAt = -1f;   // when it began waiting for its turn to ask; -1: it is not waiting
    private float since;
    private readonly Stopwatch watch = new Stopwatch();

    void Awake() => driver = GetComponent<AiDriver>();

    // Switched off part-way (the buzzer does), it must not leave the robot doing what it was asked.
    void OnDisable()
    {
        if (State != Phase.Off) Stop();
    }

    // --- Its teammate (slice 5) -----------------------------------------------------------------

    // Every chooser playing. Another of the same alliance is this one's teammate.
    private static readonly List<AiChooser> playing = new List<AiChooser>();
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void NobodyPlaying() => playing.Clear();

    private AiChooser Teammate
    {
        get
        {
            foreach (AiChooser c in playing) if (c != null && c != this && c.us == us) return c;
            return null;
        }
    }

    // What it is doing now uses up. A score still finishing after its task was stopped counts: it is at that goal.
    public AiAssignment.Job Job => State == Phase.Off ? default : Doing >= 0 ? tasks[Doing].Job : tasks[0]?.Job ?? default;

    // --- Its job in a word, on its name plate (slice 6d) -------------------------------------------

    public const string GoalWord = "Goal", ToggleWord = "Toggle", LoadingWord = "Loading", BlockingWord = "Blocking",
                        ParkingWord = "Parking", WaitingWord = "Waiting";
    private static readonly string[] TaskWords = { GoalWord, ToggleWord, LoadingWord, BlockingWord };   // TaskNames' order
    public const float WaitsBeforeSaying = 0.5f;    // seconds: between two jobs it has none for a moment, which is not waiting

    // What it is doing, in a word: "" when it is not playing. A load it has taken from the loader is on its way to a goal
    // like any other piece. `idle`: the task it runs has nothing on.
    public static string WordFor(Phase phase, int doing, bool idle, AiAssignment.Job job)
    {
        if (phase == Phase.Off) return "";
        if (phase != Phase.Choosing) return ParkingWord;
        if (job.Loader != null) return LoadingWord;
        if (job.Goal != null) return GoalWord;
        return doing < 0 || idle ? WaitingWord : TaskWords[doing];
    }

    private RobotNamePlate plate;
    private float waitingSince = -1f;

    // Every physics step. Only a robot with a player on its side says it: `guess` is that player.
    private void SayJob()
    {
        string word = "";
        if (guess != null && State != Phase.Off)
        {
            // A score still finishing after its task was stopped counts.
            AiAssignment.Job job = Job.Any ? Job : tasks[0]?.Job ?? default;
            word = WordFor(State, Doing, Doing < 0 || tasks[Doing].Idle, job);
        }
        if (word != WaitingWord) waitingSince = -1f;
        else
        {
            if (waitingSince < 0f) waitingSince = Time.time;
            if (Time.time - waitingSince < WaitsBeforeSaying) return;
        }
        if (plate == null) plate = self != null ? RobotNamePlate.Find(self.gameObject) : null;
        if (plate != null) plate.Say(word);
    }

    private const float KeptFor = 1f;       // seconds what is kept for its teammate stays so: two looks
    private const float AtGoal = 3.5f;      // units from a goal's axis to the sides of the box a robot at it reaches into: v3's tail is 2.5 from it lining up
    private AiAssignment.Job kept;          // the job the last pairing gave its teammate
    private float keptAt = float.NegativeInfinity;
    private readonly Offer[] open = new Offer[4];       // each task's best offer that is not its teammate's to do
    private readonly List<AiAssignment.Way> myWays = new List<AiAssignment.Way>(), theirWays = new List<AiAssignment.Way>();
    private static readonly List<RobotAlliance> AtIt = new List<RobotAlliance>();

    // How well the two talk: the worse of them. What it has heard, below 1.
    private float Between(AiChooser mate) => Mathf.Clamp01(Mathf.Min(communication, mate.communication));
    private readonly AiTeamTalk talk = new AiTeamTalk();
    public AiTeamTalk Talk => talk;

    // Its teammate, if the two talk at all.
    private AiChooser Partner
    {
        get
        {
            AiChooser mate = Teammate;
            return mate != null && Between(mate) > 0f ? mate : null;
        }
    }

    // Whether it knows its teammate's real job now.
    private bool Knows(AiChooser mate) => Between(mate) >= 1f || talk.Knows(mate.Job);

    // Something its teammate is on, as far as it knows. When the two are on one job (it heard too late), neither drops
    // it for that: the best pair says which one does.
    private bool TeammateHas(AiChooser mate, object thing) =>
        Between(mate) >= 1f ? mate.Job.Uses(thing) : talk.Heard.Uses(thing) && !Job.Uses(thing);

    // Whether a goal, piece, Toggle, loader or opponent is another robot's of its alliance just now: its teammate's
    // job, the one kept for it, or a goal the player is at. The tasks ask before they settle on one.
    public bool Taken(object thing)
    {
        if (thing == null || State == Phase.Off) return false;
        AiChooser mate = Partner;
        if (mate != null && (TeammateHas(mate, thing) || (Time.time - keptAt <= KeptFor && kept.Uses(thing)))) return true;
        return PlayerHas(thing);
    }

    // Whether a thing is the player's on its side: what they are clearly likeliest after, a goal they are at,
    // or a Toggle they are working.
    public bool PlayerHas(object thing) =>
        thing != null && State != Phase.Off && (PlayersJob.Uses(thing) || PlayersToggle.Uses(thing) || thing is GoalStack goal && PlayerAt(goal));

    // The chance that player is after a thing, as the part of its points to take off: 0 with no player to work round.
    public float PlayersChance(object thing) =>
        leaveToPlayer && guess != null && State != Phase.Off ? Mathf.Min(guess.ChanceOf(thing), AiRivals.MostLess) : 0f;

    // Two parts taken off, one after the other.
    public static float Both(float less, float andLess) => 1f - (1f - less) * (1f - andLess);

    // What it makes of the player on its side: null with none.
    public AiPlayerGuess Guess => guess;
    private AiPlayerGuess guess;
    private AiAssignment.Job PlayersJob => leaveToPlayer && guess != null ? guess.Likely : default;
    private AiAssignment.Job PlayersToggle => leaveToPlayer && guess != null ? guess.Toggle : default;
    private const float FindPlayerEvery = 1f;
    private float soughtPlayerAt = float.NegativeInfinity;

    // Every physics step. A look waits its turn with the askings (AiPriceTurn), so the two are never in one frame.
    private void WatchPlayer()
    {
        if (guess != null && !guess.Watching) guess = null;     // gone: a reset, or another model picked
        if (guess == null)
        {
            if (Time.time - soughtPlayerAt < FindPlayerEvery) return;
            soughtPlayerAt = Time.time;
            foreach (RobotAlliance r in FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
                if (IsPlayer(r)) guess = new AiPlayerGuess(r, driver.FieldGrid(), layout);
            return;
        }
        if (!leaveToPlayer || !guess.Due(Time.time) || !AiPriceTurn.Shared.Take(guess, Time.frameCount, Time.time, Time.fixedDeltaTime)) return;
        guess.Look(Time.time);
#if UNITY_EDITOR
        AiGuessLog.Write(guess, layout, this);
#endif
    }

    // Moving aside for the player spoils nothing: it is driving somewhere, waiting, or blocking (holding no one). Not lining up
    // on, or at, a goal, a piece, a Toggle or a loader, and not parking for the end of the match, 8 points.
    public bool MayMoveAside
    {
        get
        {
            if (State != Phase.Choosing) return false;
            if (scorer == null) scorer = GetComponent<AiScore>();
            if (scorer != null && scorer.Busy) return scorer.State == AiScore.ScoreState.Approaching;
            ITask task = Doing >= 0 ? tasks[Doing] : null;
            return task == null || task.Idle || (Doing == BlockTask ? task.MayStop : driver.Travelling);
        }
    }
    private AiScore scorer;

    // A robot of its alliance that no AI drives.
    private bool IsPlayer(RobotAlliance r) => r != self && r.Alliance == us && r.GetComponentInChildren<AiRobot>(true) == null;

    // The part of a piece's (or a Toggle's) points to take off, lying at `at` on the floor: 0 when no opponent will be
    // there first, and whenever nobody is playing the match.
    public float LessForPiece(Vector2 at) => State == Phase.Off ? 0f : AiRivals.Less(rivals.AfterPiece(at, driver.Position), lessForPiece);
    public float LessForToggle(Vector2 at) => State == Phase.Off ? 0f : AiRivals.Less(rivals.OnToggle(at, driver.Position), lessForToggle);
    private readonly AiRivals rivals = new AiRivals();

    // The player on its side with any part at the goal. Looked at every PlayerLook seconds.
    private const float PlayerLook = 0.25f;
    private readonly HashSet<GoalStack> playersGoals = new HashSet<GoalStack>();
    private float playerLookedAt = float.NegativeInfinity;
    private bool PlayerAt(GoalStack goal)
    {
        if (Time.time - playerLookedAt >= PlayerLook)
        {
            playerLookedAt = Time.time;
            playersGoals.Clear();
            foreach (FieldLayout.Quadrant q in layout.Quadrants) foreach (GoalStack g in q.Goals) LookAt(g);
            LookAt(layout.MidfieldGoal);
        }
        return playersGoals.Contains(goal);
    }

    private void LookAt(GoalStack goal)
    {
        if (goal == null) return;
        RobotAlliance.InBox(FieldLayout.PositionOf(goal), new Vector3(AtGoal, AiLoadZones.Height, AtGoal), Quaternion.identity, AtIt);
        foreach (RobotAlliance r in AtIt)
            if (IsPlayer(r)) playersGoals.Add(goal);
    }

    // Its side of the pair: its ways into `into`. One no longer choosing (parking, waiting by the Midfield) has only
    // the job it is still finishing.
    private AiAssignment.Side SideOf(List<AiAssignment.Way> into)
    {
        AiAssignment.Job job = Job;
        bool stays = Doing >= 0 ? !tasks[Doing].MayStop : job.Any;
        if (State != Phase.Choosing || Readying || Doing < 0 && job.Any)
        {
            into.Clear();
            if (job.Any) into.Add(new AiAssignment.Way { Job = job, Task = Doing, CarryOn = true });
        }
        else
        {
            for (int t = 0; t < tasks.Length; t++) listed[t] = offers[t].Any ? tasks[t]?.Ways : null;
            AiAssignment.List(listed, offers, Doing, job, stays, keepBonus, into);
        }
        return new AiAssignment.Side { Ways = into, Holding = Holding, Fixed = stays };
    }
    private readonly IReadOnlyList<Offer>[] listed = new IReadOnlyList<Offer>[4];

    private bool Holding
    {
        get
        {
            if (intakes == null) intakes = GetComponentsInChildren<IntakePull>(true);
            foreach (IntakePull i in intakes) if (i != null && i.HeldCount > 0) return true;
            return false;
        }
    }
    private IntakePull[] intakes;

    // The best pair of jobs for the two of them, and into `open` what this one may choose from: each task's best offer
    // beside its teammate's half of the pair, and nothing the player has. Returns that half, and its task.
    // Not knowing its teammate's job (`knows`), that half is the last job it heard of. Never one that clashes with what
    // it is on: that may be old news, its teammate gone already, and both would leave the job and take the same next one.
    private AiAssignment.Job Pair(AiChooser mate, bool knows, out int mateTask)
    {
        AiAssignment.Job theirs = default;
        mateTask = -1;
        if (mate != null && !knows) theirs = talk.Heard.Clashes(Job) ? default : talk.Heard;
        else if (mate != null)
        {
            AiAssignment.BestPair(SideOf(myWays), mate.SideOf(theirWays), out _, out int their);
            if (their >= 0) { theirs = theirWays[their].Job; mateTask = theirWays[their].Task; }
        }
        kept = theirs;
        keptAt = Time.time;
        for (int t = 0; t < open.Length; t++)
        {
            open[t] = offers[t];
            if (!offers[t].Any || Free(offers[t].Job, theirs)) continue;
            open[t] = Offer.Nothing($"{offers[t].What}: another robot of ours has that");
            foreach (Offer o in tasks[t].Ways)
                if (o.Any && (!open[t].Any || o.Rate > open[t].Rate) && Free(o.Job, theirs)) open[t] = o;
        }
        return theirs;
    }

    private bool Free(AiAssignment.Job job, AiAssignment.Job theirs) => !job.Clashes(theirs) && !job.Clashes(PlayersJob) && !PlayerHas(job.Toggle) && !PlayerHas(job.Goal);

    // Its teammate is to have `job`, which it is on or was about to take: it moves to `task`, its own half of the pair.
    private void GiveWay(AiAssignment.Job job, int task)
    {
        kept = job;
        keptAt = Time.time;
        Say($"{(Doing >= 0 ? TaskNames[Doing] : "nothing")} -> {(task >= 0 ? TaskNames[task] : "nothing")}: its job is better done by its teammate");
        if (task == Doing) StartAgain(); else SwitchTo(task);
    }

    // The same task, choosing again: what it was on is another robot's now.
    private void StartAgain()
    {
        tasks[Doing].Stop();
        if (!tasks[Doing].Begin(false)) Doing = -1;
    }

    // --- What a caller does ---------------------------------------------------------------------

    // Start playing the match. False if this robot cannot: no driver, no task, no alliance, or no field.
    public bool Begin()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        tasks = new ITask[]
        {
            GetComponent<AiGoalTask>(), GetComponent<AiToggleTask>(), GetComponent<AiLoadTask>(), GetComponent<AiBlockTask>(),
        };
        us = RobotAlliance.Of(this);
        self = GetComponentInParent<RobotAlliance>(true);
        if (driver == null || us == Alliance.None || !FieldLayout.TryBuild(out layout) || System.Array.TrueForAll(tasks, t => t == null))
        {
            Say("cannot play: this robot has no driver, no tasks or no alliance, or there is no field");
            return false;
        }
        foreach (ITask t in tasks) t?.Stop();
        System.Array.Clear(begun, 0, begun.Length);
        switches.Clear();
        Doing = -1;
        ParkStartedAt = ParkStartedWith = ParkSecondsEstimate = -1f;
        LongestStepMs = TotalPriceMs = LongestWait = 0f;
        wantedAt = -1f;
        Prices = 0;
        System.Array.Clear(longestPrice, 0, longestPrice.Length);
        for (int i = 0; i < pricedAt.Length; i++) pricedAt[i] = float.NegativeInfinity;
        staleFrom = Time.time;
        parkRouteAt = float.NegativeInfinity;
        wasIdle = true;
        Readying = false;
        State = Phase.Choosing;
        kept = default;
        rivals.Begin(us);
        talk.Begin(talkSeed != 0 ? talkSeed : System.Guid.NewGuid().GetHashCode());
        playerLookedAt = soughtPlayerAt = float.NegativeInfinity;
        guess = null;
        if (!playing.Contains(this)) playing.Add(this);
        Say($"playing the match for {us}");
        return true;
    }

    // Stop playing, where it is.
    public void Stop()
    {
        if (Doing >= 0) tasks[Doing]?.Stop();
        if ((State == Phase.Parking || State == Phase.Parked || Readying) && driver != null) driver.Stop();
        Readying = false;
        Doing = -1;
        State = Phase.Off;
        playing.Remove(this);
        if (driver != null) driver.MakeWayFor = null;
        SayJob();
    }

    // --- Pure arithmetic (AiChooserValidation checks these) -------------------------------------------

    // Whether a task may be asked what it would do with the match clock in `phase`: all of them, but blocking in
    // the autonomous period (SG7: no defence in autonomous). It offers nothing then, without being asked.
    public static bool MayOffer(int task, MatchClock.Phase phase) => task != BlockTask || phase != MatchClock.Phase.Autonomous;

    public const string NoBlockingInAutonomous = "no blocking in the autonomous period (SG7)";

    // The task to do: the best rate, the one being done (`doing`) counted 1 + keepBonus times over. -1 when
    // none offers anything. On a tie the one being done, then the first.
    public static int Choose(IReadOnlyList<Offer> offers, int doing, float keepBonus)
    {
        int best = -1;
        float bestValue = 0f;
        for (int i = 0; i < offers.Count; i++)
        {
            if (!offers[i].Any) continue;
            float value = offers[i].Rate * (i == doing ? 1f + Mathf.Max(keepBonus, 0f) : 1f);
            if (best < 0 || value > bestValue || (value == bestValue && i == doing))
            {
                best = i;
                bestValue = value;
            }
        }
        return best;
    }

    // Time to set off for the Midfield? `remaining` match seconds left, `parkSeconds` to drive there, worth
    // `parkPoints`; the next trip worth doing is `next` (nothing: Any is false). Not before the clock is down
    // to the drive plus `arriveWith`: it plays on until then. Then it goes, unless that trip still fits before
    // the buzzer (with `margin` in hand) and is worth more.
    public static bool ShouldPark(float remaining, float parkSeconds, float parkPoints, Offer next, float margin, float arriveWith)
    {
        if (parkPoints <= 0f) return false;
        if (remaining > parkSeconds + arriveWith) return false;
        bool tripFits = next.Any && next.Seconds + margin <= remaining;
        return !tripFits || next.Points < parkPoints;
    }

    // Whether a trip would be over, with `margin` in hand, by the time it must set off for the Midfield:
    // `remaining` match seconds left, `parkSeconds` to drive there, getting there with `arriveWith` left.
    public static bool FitsBeforeParking(Offer trip, float remaining, float parkSeconds, float margin, float arriveWith)
        => trip.Any && trip.Seconds + margin <= remaining - parkSeconds - arriveWith;

    // The offers it may choose from before it sets off for the Midfield, into `into` (TaskNames' order): each
    // trip that would not be over by then (FitsBeforeParking) taken out, but blocking, which it can stop at any
    // time. True if it took any out. Once it is time to set off, none is (ShouldPark weighs the next trip then).
    public static bool KeepFitting(IReadOnlyList<Offer> offers, Offer[] into, float remaining, float parkSeconds, float margin,
                                   float arriveWith)
    {
        bool took = false;
        for (int i = 0; i < offers.Count && i < into.Length; i++)
        {
            into[i] = offers[i];
            if (remaining <= parkSeconds + arriveWith || i == BlockTask || !offers[i].Any ||
                FitsBeforeParking(offers[i], remaining, parkSeconds, margin, arriveWith)) continue;
            into[i] = Offer.Nothing($"{offers[i]} would not be over by the time it sets off for the Midfield");
            took = true;
        }
        return took;
    }

    // What parking in the Midfield is worth to `us`: 8 (SC6), plus the Midfield goal's yellow when one more
    // of ours makes us the alliance with more robots there (the scoreboard's own sums: AiGoalValue.OfOwning).
    // `oursIn` and `theirsIn` are the robots there already, this one not counted.
    public static int ParkWorth(IReadOnlyList<StackPiece> midfieldStack, int oursIn, int theirsIn, Alliance us,
                                List<IReadOnlyList<StackPiece>> scratch = null)
    {
        if (us == Alliance.None) return 0;
        Alliance before = us == Alliance.Red ? MidfieldOwner(oursIn, theirsIn) : MidfieldOwner(theirsIn, oursIn);
        Alliance after = us == Alliance.Red ? MidfieldOwner(oursIn + 1, theirsIn) : MidfieldOwner(theirsIn, oursIn + 1);
        int yellow = 0;
        if (midfieldStack != null && before != after)
        {
            var stacks = scratch ?? new List<IReadOnlyList<StackPiece>>();
            stacks.Clear();
            stacks.Add(midfieldStack);
            yellow = AiGoalValue.OfOwning(stacks, before, after, us).Net;
        }
        return MidfieldRobotPoints + yellow;
    }

    // Where to park: `depth` from the field's centre toward the robot, so it parks on the side it comes from.
    public static Vector2 ParkSpotFor(Vector2 centre, Vector2 robot, float depth)
    {
        Vector2 away = robot - centre;
        Vector2 dir = away.sqrMagnitude > 1e-4f ? away.normalized : Vector2.up;
        return centre + dir * depth;
    }

    // --- The loop -------------------------------------------------------------------------------

    void FixedUpdate()
    {
        if (State == Phase.Choosing) { rivals.Look(); WatchPlayer(); }
        if (driver != null) driver.MakeWayFor = moveAside && guess != null && MayMoveAside ? guess.Robot : null;
        if (State != Phase.Off && Teammate is AiChooser mate) talk.Listen(mate.Job, Time.time, Between(mate));
        switch (State)
        {
            case Phase.Choosing: Choosing(); break;
            case Phase.Parking: Parking(); break;
            case Phase.Parked: if (Time.time - since >= lookEvery) Parked(); break;
        }
        SayJob();
    }

    private void Choosing()
    {
        ITask current = Doing >= 0 ? tasks[Doing] : null;
        bool idle = current == null || current.Idle;
        if (idle && !wasIdle) staleFrom = Time.time;    // it ran out: ask everyone again
        wasIdle = idle;
        if (current != null && !current.MayStop) { wantedAt = -1f; return; }    // let it finish; asks again after

        int next = Overdue();
        if (next < 0) { wantedAt = -1f; return; }
        if (wantedAt < 0f) wantedAt = Time.time;
        if (!AiPriceTurn.Shared.Take(this, Time.frameCount, Time.time, Time.fixedDeltaTime)) return;
        LongestWait = Mathf.Max(LongestWait, Time.time - wantedAt);
        wantedAt = -1f;
        watch.Restart();
        offers[next] = tasks[next] == null ? Offer.Nothing("this robot has no such task")
                     : !MayOffer(next, MatchClock.Current != null ? MatchClock.Current.State : MatchClock.Phase.Off)
                         ? Offer.Nothing(NoBlockingInAutonomous)
                     : tasks[next].Price();
        float priced = (float)watch.Elapsed.TotalMilliseconds;
        pricedAt[next] = Time.time;
        longestPrice[next] = Mathf.Max(longestPrice[next], priced);
        TotalPriceMs += priced;
        Prices++;
        for (int i = 0; i < pricedAt.Length; i++)
            if (pricedAt[i] < staleFrom) { Took(); return; }   // not everyone asked yet
        Decide();
        Took();
    }

    private void Took()
    {
        watch.Stop();
        LongestStepMs = Mathf.Max(LongestStepMs, (float)watch.Elapsed.TotalMilliseconds);
    }

    // The task to ask this step: one not asked since staleFrom first, then the one longest overdue. -1: none due.
    private int Overdue()
    {
        int most = -1;
        float late = 0f;
        for (int i = 0; i < pricedAt.Length; i++)
        {
            if (pricedAt[i] < staleFrom) return i;
            float by = Time.time - pricedAt[i] - (i == BlockTask ? lookEvery : priceEvery);
            if (by >= 0f && (most < 0 || by > late)) { most = i; late = by; }
        }
        return most;
    }

    private void Decide()
    {
        AiChooser mate = Partner;
        bool knows = mate != null && Knows(mate);
        AiAssignment.Job theirs = Pair(mate, knows, out int mateTask);
        int best = Choose(open, Doing, keepBonus);
        bool ending = EndOfMatch(out float remaining, out float parkSeconds, out int parkPoints);
        if (ending && ShouldPark(remaining, parkSeconds, parkPoints, best >= 0 ? open[best] : default, parkMargin, arriveWith))
        {
            string next = best >= 0 ? $"the next trip ({open[best]}) " + (open[best].Seconds + parkMargin <= remaining ? "is worth less" : "does not fit")
                                    : "nothing else is worth doing";
            Say($"{remaining:F1} s left: parking in the Midfield, worth {parkPoints}, {parkSeconds:F1} s away; {next}");
            SwitchTo(-1);
            Readying = false;
            ParkSecondsEstimate = parkSeconds;
            StartParking(remaining);
            return;
        }

        // Before it sets off: only a trip that is over by then, or blocking, which it can stop at any time. At the
        // time to set off (a trip worth more than the park, that fits before the buzzer, kept it from parking),
        // the best one.
        bool filtered = ending && KeepFitting(open, fitting, remaining, parkSeconds, parkMargin, arriveWith);
        if (filtered) best = Choose(fitting, Doing, keepBonus);

        // Near the end with nothing to do (or nothing that would be over in time): wait by the Midfield.
        if (best < 0 && ending)
        {
            if (!Readying)
                Say($"{(Doing >= 0 ? TaskNames[Doing] : "nothing")} -> waiting by the Midfield: {remaining:F1} s left, it sets off with " +
                    $"{parkSeconds + arriveWith:F1}; {(filtered ? "nothing else would be over by then" : "nothing else is worth doing")}");
            SwitchTo(-1);
            Ready();
            return;
        }
        // The best of what is open is this one's to do. Its teammate, on it, moves over first; and if what this one is
        // on is not its own any more, it starts again.
        bool lost = best >= 0 && best == Doing && !Free(Job, theirs);
        if (best == Doing && !lost) return;
        if (knows && best >= 0 && mate.Doing >= 0 && open[best].Job.Clashes(mate.Job)) mate.GiveWay(open[best].Job, mateTask);
        if (lost)
        {
            Say($"{TaskNames[Doing]}: choosing again, another robot of ours has what it was on");
            StartAgain();
            return;
        }
        string from = Doing >= 0 ? TaskNames[Doing] : Readying ? "waiting by the Midfield" : "nothing";
        string to = best >= 0 ? TaskNames[best] : "nothing";
        if (best >= 0) Readying = false;
        var all = new System.Text.StringBuilder();
        IReadOnlyList<Offer> shown = filtered ? (IReadOnlyList<Offer>)fitting : open;
        for (int i = 0; i < shown.Count; i++) all.Append(i == 0 ? "" : "; ").Append(TaskNames[i]).Append(": ").Append(shown[i]);
        Say($"{from} -> {to}. Offers: {all}");
        SwitchTo(best);
    }

    // Nothing fits before it sets off for the Midfield: wait just outside it, on its own side, so the drive in
    // is short. Once there, it stands.
    private void Ready()
    {
        if (!Readying)
        {
            Readying = true;
            ReadySpot = ParkSpotFor(layout.Centre, driver.Position, readyDepth);
            if ((driver.Position - ReadySpot).magnitude > parkedWithin && !driver.DriveTo(new Vector3(ReadySpot.x, 0f, ReadySpot.y)))
                Say("no way to the Midfield's edge just now: waiting here");
            return;
        }
        if (driver.State == AiDriver.DriveState.Driving) return;
        if (driver.State != AiDriver.DriveState.Idle) driver.Stop();
    }

    private void SwitchTo(int task)
    {
        if (task == Doing) return;
        bool fromIdle = Doing < 0 || tasks[Doing].Idle;
        if (Doing >= 0) tasks[Doing].Stop();
        switches.Add(new Switch { Time = Time.time, From = Doing, To = task, FromIdle = fromIdle });
        Doing = task;
        wasIdle = false;
        if (task < 0) return;
        bool forget = !begun[task];
        begun[task] = true;
        if (!tasks[task].Begin(forget))
        {
            Say($"the {TaskNames[task]} task would not start");
            Doing = -1;
        }
    }

    // --- The end of the match ---------------------------------------------------------------------

    // With the match clock running and the end near enough to matter: the seconds left, the drive to the
    // Midfield, and what parking there is worth. False far from the end (every trip offered fits before it
    // sets off), with no clock, and when parking is worth nothing.
    private bool EndOfMatch(out float remaining, out float parkSeconds, out int parkPoints)
    {
        parkSeconds = 0f;
        parkPoints = 0;
        remaining = float.PositiveInfinity;
        if (clock == null) clock = FindAnyObjectByType<MatchClock>();
        if (clock == null || !clock.Counting || layout == null) return false;
        remaining = clock.Remaining;
        // Far from the end, no route is needed to know: no drive on any field takes FarFromTheEnd seconds.
        float longest = 0f;
        foreach (Offer o in offers) if (o.Any) longest = Mathf.Max(longest, o.Seconds);
        if (remaining > longest + parkMargin + arriveWith + FarFromTheEnd) return false;

        // The route there at most every lookEvery: a flood of the whole field each time.
        if (Time.time - parkRouteAt >= lookEvery)
        {
            parkRouteAt = Time.time;
            parkRouteSeconds = RouteUnits(ParkSpotFor(layout.Centre, driver.Position, parkDepth)) / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f);
        }
        parkSeconds = parkRouteSeconds;
        CountMidfield(out int oursIn, out int theirsIn, out _);
        if (layout.MidfieldGoal != null) PieceHalves.ReadGoal(layout.MidfieldGoal, midfieldStack);
        else midfieldStack.Clear();
        parkPoints = ParkWorth(midfieldStack, oursIn, theirsIn, us, oneStack);
        return parkPoints > 0;
    }

    private void StartParking(float remaining)
    {
        ParkStartedAt = Time.time;
        ParkStartedWith = remaining;
        ParkSpot = ParkSpotFor(layout.Centre, driver.Position, parkDepth);
        State = Phase.Parking;
        DriveIn();
    }

    private void DriveIn()
    {
        since = Time.time;
        if (!driver.DriveTo(new Vector3(ParkSpot.x, 0f, ParkSpot.y))) Say("no way into the Midfield just now: trying again");
    }

    private void Parking()
    {
        bool there = (driver.Position - ParkSpot).magnitude <= parkedWithin;
        if (driver.State == AiDriver.DriveState.Driving && !there) return;
        CountMidfield(out _, out _, out bool selfIn);
        if (selfIn && (there || driver.State != AiDriver.DriveState.Driving))
        {
            driver.Stop();
            Say(there ? "parked in the Midfield" : $"parked in the Midfield, short of its spot ({driver.State})");
            State = Phase.Parked;
            since = Time.time;
            return;
        }
        if (Time.time - since >= RetryEvery) DriveIn();
    }

    private void Parked()
    {
        since = Time.time;
        CountMidfield(out _, out _, out bool selfIn);
        if (selfIn) return;
        Say("pushed out of the Midfield: going back in");
        ParkSpot = ParkSpotFor(layout.Centre, driver.Position, parkDepth);
        State = Phase.Parking;
        DriveIn();
    }

    // The robots in the Midfield now (SC6, any part inside): ours and theirs, this one not counted, and
    // whether this one is.
    private void CountMidfield(out int oursIn, out int theirsIn, out bool selfIn)
    {
        layout.RobotsInMidfield(inMidfield);
        oursIn = theirsIn = 0;
        selfIn = false;
        foreach (RobotAlliance robot in inMidfield)
        {
            if (robot == self) { selfIn = true; continue; }
            if (robot.Alliance == us) oursIn++;
            else if (robot.Alliance != Alliance.None) theirsIn++;
        }
    }

    private float RouteUnits(Vector2 to)
    {
        AiNavGrid grid = driver.PricedGrid();
        if (grid == null) return (to - driver.Position).magnitude;
        int cells = grid.Width * grid.Height;
        if (fromRobot.Length != cells) fromRobot = new float[cells];
        grid.Flood(driver.Position, fromRobot);
        float units = grid.CostTo(fromRobot, to);
        return float.IsInfinity(units) ? (to - driver.Position).magnitude : units;
    }

    private void Say(string what)
    {
        log.Add($"{Time.time:F1} s: {what}");
        if (log.Count > LogLength) log.RemoveAt(0);
    }
}
