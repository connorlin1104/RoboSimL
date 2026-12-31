using System.Collections.Generic;
using UnityEngine;
using static MatchRules;

// Sets the Toggles to its own colour: picks the Toggle worth the most points per second, drives to it,
// strikes it nose first until it shows our colour, and looks again.
//
// Slice 3d of Docs/Autonomous-Opponents.md, the second task controller that decides.
//
// WHAT ONE IS WORTH (SC5a): the yellow in a quadrant's goals belongs to the colour its Toggle is set
// to. So setting it to ours is worth 10 for each Scored yellow half on that quadrant's goals we do not
// own yet, and as much again taken off the other alliance when it owned them (AiGoalValue.OfOwning:
// the scoreboard's own sums). A Toggle over goals with no yellow showing is worth nothing.
//
// HOW 654V_v3 STRIKES ONE (measured 12-10, AiToggleProbe):
//   - Nose first. The top of its front (3.3 above the floor) meets the Toggle at the height of its
//     axle (3.35), the same moment its front meets the wall below. Its tail is lower and the wall stops
//     it there: tail first it never touched the Toggle, at any speed.
//   - Square on, or 30 degrees off. At 60 the wall stopped it first.
//   - Every strike from 2 to 6 units/s turned it exactly one face (the catch, RollerSnap), and always
//     the same way: the top goes away from the field, so the face that looked DOWN into the field
//     comes up. The colour wanted is 0, 1 or 2 strikes away (StrikesTo), and which depends on the
//     Toggle: on the North and East ones Yellow, Red, Blue, Yellow; on South and West Yellow, Blue, Red.
//   - Pressed against it, the robot is touching it, and a Toggle a robot touches is not set (SC4): it
//     counts as yellow. So it backs off after each strike before it reads it.
//
// WHEN IN THE MATCH (Connor 12-13): a Toggle only counts at the buzzer, and the other alliance can turn it back
// any time before then, so turning one early mostly wastes the trip: in real play Toggles are a late-game job.
// So what it offers the chooser (Price) counts earlyShare of a Toggle's points until lateFrom seconds are left
// on the match clock, all of them from fullFrom, and in a straight line between (ShareAt). With no match clock
// running (the match timer off) there is no late game: earlyShare all the time. Which Toggle it picks does not
// change (every one is counted the same share), only how a Toggle compares with scoring, matchloads and blocking.
//
// THE LOOP:
//   1. CHOOSE. Every Toggle: what setting it to ours is worth, over the seconds it takes (the route to
//      the spot in front of it over routeSpeed, lining up, and strikeSeconds a strike).
//   2. GO to a spot square in front of the Toggle's middle, runUp clear of the wall, and turn its nose
//      to it.
//   3. STRIKE: roll straight at it at strikeSpeed until it turns, the robot is stopped, or strikeLimit.
//   4. BACK OFF straight back, and wait for it to settle on a face, untouched.
//   5. READ it. Ours: done, choose again. Otherwise strike again. A strike that did not turn it is a
//      miss; missesPerToggle misses and the Toggle is left alone for forgetSeconds.
//   6. And with nothing worth a trip it looks again every lookEvery seconds, so a Toggle the other
//      alliance turns back is worth something again, and it goes back.
//
// It moves the robot only through AiDriver, like everything else here. Every AI robot has one
// (AiRobot.MakeAi adds it). Off until Begin.
//
// A Toggle an opponent is at counts for less (AiRivals, slice 5c).
//
// NOT YET: a spot in front of the Toggle that a goal or a piece is standing on (the route ends at the nearest
// open floor, and it strikes from there).
[DefaultExecutionOrder(-30)]
[DisallowMultipleComponent]
public class AiToggleTask : MonoBehaviour, AiChooser.ITask
{
    public enum TaskState
    {
        Off,            // not playing
        Waiting,        // no Toggle worth a trip just now: it looks again every lookEvery seconds
        Going,          // driving to the spot in front of the Toggle
        Facing,         // turning its nose to it
        Striking,       // rolling into it
        BackingOff,     // straight back off it
        Reading,        // waiting for it to settle, untouched, to read it
    }

    [Header("What a visit costs")]
    [Tooltip("The robot's average speed along a route, in units/s: route lengths over this are the driving seconds.")]
    public float routeSpeed = 6f;
    [Tooltip("Seconds to turn its nose to the Toggle at the spot in front of it.")]
    public float lineUpSeconds = 2f;
    [Tooltip("Seconds one strike takes: rolling in, backing off, and the Toggle settling.")]
    public float strikeSeconds = 4f;

    [Header("Striking")]
    [Tooltip("How fast it rolls into the Toggle, in units/s. Measured: from 2 to 6 every strike turned it one face.")]
    public float strikeSpeed = 3f;
    [Tooltip("Units of floor between its front and the wall at the spot it strikes from.")]
    public float runUp = 2.5f;
    [Tooltip("How far it backs straight off after a strike, in units: off the Toggle, and room to roll in again.")]
    public float backOff = 2f;
    [Tooltip("How fast it backs off, in units/s.")]
    public float backOffSpeed = 3f;
    [Tooltip("The longest one strike may push, in seconds.")]
    public float strikeLimit = 3f;
    [Tooltip("The longest it waits for the Toggle to settle on a face, untouched, before it reads it, in seconds.")]
    public float settleLimit = 2f;
    [Tooltip("Slower than this, in units/s, for stalledFor seconds after it got going, and the robot has been stopped (by the wall).")]
    public float stalledBelow = 0.3f;
    [Tooltip("Seconds below stalledBelow that count as stopped.")]
    public float stalledFor = 0.25f;

    [Header("When in the match")]
    [Tooltip("The share of a Toggle's points it counts for, early in the match, when the chooser compares it with scoring: " +
             "0.2 = a fifth. A Toggle only counts at the buzzer and can be turned back before then. With the match timer off, " +
             "it counts this share all the time.")]
    public float earlyShare = 0.2f;
    [Tooltip("Seconds left on the match clock from which a Toggle starts to count for more than earlyShare.")]
    public float lateFrom = 50f;
    [Tooltip("Seconds left on the match clock from which a Toggle counts for all its points.")]
    public float fullFrom = 30f;

    [Header("Trying again")]
    [Tooltip("Strikes that do not turn a Toggle before it is left alone.")]
    public int missesPerToggle = 2;
    [Tooltip("How long a Toggle is left alone, in seconds.")]
    public float forgetSeconds = 30f;
    [Tooltip("With nothing worth a trip, how often it looks again, in seconds.")]
    public float lookEvery = 1f;

    public TaskState State { get; private set; } = TaskState.Off;
    // The Toggle it is setting, and the quadrant it is in.
    public RollerSnap Toggle { get; private set; }
    public string Quadrant { get; private set; } = "";
    // At the choice: the strikes it reckoned it would take, and what setting it was worth (points, net).
    public int Planned { get; private set; }
    public int Worth { get; private set; }
    // This visit so far: strikes, those that turned it, and those that did not.
    public int Strikes { get; private set; }
    public int Turns { get; private set; }
    public int Misses { get; private set; }
    // Every Toggle it set, since Begin.
    public struct Record
    {
        public RollerSnap Toggle;
        public FieldColour To;
        public int Strikes;         // strikes it took
        public int Planned;         // strikes it reckoned at the choice
        public int Worth;
        public float Time;
    }
    public IReadOnlyList<Record> Sets => sets;
    // What it has decided and what has happened, oldest first, in words: for the Inspector and the checks.
    public IReadOnlyList<string> Log => log;

    // One Toggle as the choice sees it.
    public struct Option
    {
        public int Net;             // points setting it to ours is worth, ours and theirs together
        public int Strikes;         // strikes to ours: 0 when it already shows ours
        public float Seconds;       // to get there and strike it that many times
        public bool LeftAlone;
        public float Less;          // the part of its points taken off: an opponent is at it (AiRivals), or the player may be after it. 0: none
        public float Expected => Net * (1f - Less);
        public float Rate => Seconds > 0f ? Expected / Seconds : 0f;
    }

    private const int LogLength = 200;
    private const float DefaultWallReach = 0.31f;   // the field wall's face from a Toggle's axle line, if it cannot be measured
    private const float Beyond = 8f;                // a strike aims its nose this far past the Toggle, so nothing slows it
    private const float LineUpWithin = 0.05f;       // units its nose may be off the Toggle's middle, sideways, after turning
    private const float LineUpRate = 90f;           // degrees/s
    private const float LineUpLimit = 4f;           // seconds turning may take
    private const float BackOffSlack = 2f;          // seconds backing off may take beyond its distance at backOffSpeed

    private AiDriver driver;
    private AiChooser chooser;
    private AiPickup picker;
    private AiScore scorer;
    private FieldLayout layout;
    private MatchClock clock;
    private Alliance us;
    private readonly List<string> log = new List<string>();
    private readonly List<Record> sets = new List<Record>();
    private readonly Dictionary<RollerSnap, float> leftAlone = new Dictionary<RollerSnap, float>();

    private FieldLayout.Quadrant quadrant;
    private Vector2 inward;         // from the Toggle toward the field
    private Vector2 hit;            // the floor under the Toggle's middle
    private FieldColour before;     // what it showed as this strike began
    private float since;
    private Vector2 lastAt;
    private bool moving;
    private float stalledSince;
    private Vector2 backedFrom;

    // The field, read for the choice.
    private readonly List<Option> options = new List<Option>();
    private readonly List<FieldLayout.Quadrant> quadrants = new List<FieldLayout.Quadrant>();
    private readonly List<List<StackPiece>> pool = new List<List<StackPiece>>();
    private readonly List<IReadOnlyList<StackPiece>> stacks = new List<IReadOnlyList<StackPiece>>();
    private readonly List<BoxCollider> panels = new List<BoxCollider>();
    private float[] fromRobot = new float[0];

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

    // Start playing. False if this robot cannot: no driver, no alliance, or no field to find Toggles on.
    // `forget`: start afresh, forgetting what it set and what failed it; false is the chooser starting it
    // again in a match.
    public bool Begin(bool forget = true)
    {
        if (!Ready())
        {
            Say("cannot play: this robot has no driver or no alliance, or there is no field to find the Toggles on");
            return false;
        }
        if (forget)
        {
            sets.Clear();
            leftAlone.Clear();
        }
        Say(forget ? $"setting Toggles for {us}" : $"setting Toggles for {us} again");
        Decide();
        return true;
    }

    // What it would do now and what that is worth a second, with nothing done: the chooser's question
    // (AiChooser). The same reading of the Toggles as Decide.
    public AiChooser.Offer Price()
    {
        ways.Clear();
        if (!Ready()) return AiChooser.Offer.Nothing("this robot cannot set Toggles");
        ReadToggles();
        int best = Choose(options);
        if (best < 0) return AiChooser.Offer.Nothing("no Toggle is worth a trip");
        float share = ShareNow(out float remaining);
        string when = share >= 1f ? "" : float.IsInfinity(remaining) ? $" (counted at {share * 100f:F0}%: no match clock)"
                                                                      : $" (counted at {share * 100f:F0}% with {remaining:F0} s left)";
        AiChooser.Offer OfferOf(int i) => new AiChooser.Offer
        {
            Rate = options[i].Rate * share, Points = options[i].Expected * share, Seconds = options[i].Seconds,
            What = $"the {quadrants[i].Name} Toggle{when}{(options[i].Less > 0f ? $" ({options[i].Less * 100f:F0}% off: another robot may be there first)" : "")}", Job = new AiAssignment.Job { Toggle = quadrants[i].Toggle },
        };
        for (int i = 0; i < options.Count; i++) if (Worthwhile(options[i])) ways.Add(OfferOf(i));
        return OfferOf(best);
    }

    public IReadOnlyList<AiChooser.Offer> Ways => ways;
    private readonly List<AiChooser.Offer> ways = new List<AiChooser.Offer>();

    public AiAssignment.Job Job => Idle ? default : new AiAssignment.Job { Toggle = Toggle };

    // The share of a Toggle's points it counts for now, and the match seconds left (infinity: no match clock running).
    public float ShareNow(out float remaining)
    {
        if (clock == null) clock = FindAnyObjectByType<MatchClock>();
        remaining = clock != null && clock.Counting ? clock.Remaining : float.PositiveInfinity;
        return ShareAt(remaining, earlyShare, lateFrom, fullFrom);
    }

    // The share of a Toggle's points it counts for with `remaining` match seconds left (infinity: no match clock):
    // `early` while `lateFrom` or more are left, all of them once `fullFrom` or fewer are, and a straight line between.
    public static float ShareAt(float remaining, float early, float lateFrom, float fullFrom)
    {
        early = Mathf.Clamp01(early);
        if (float.IsNaN(remaining) || remaining >= lateFrom) return early;
        if (remaining <= fullFrom) return 1f;
        return Mathf.Lerp(1f, early, (remaining - fullFrom) / (lateFrom - fullFrom));
    }

    public bool Idle => State == TaskState.Off || State == TaskState.Waiting;

    // Stopping it now leaves nothing half done: see MayStopIn.
    public bool MayStop => MayStopIn(State);

    // On its way, or turning to it: yes. A strike, from rolling in to reading the Toggle once it settles: no.
    public static bool MayStopIn(TaskState state)
        => state == TaskState.Off || state == TaskState.Waiting || state == TaskState.Going || state == TaskState.Facing;

    private bool Ready()
    {
        if (driver == null) driver = GetComponent<AiDriver>();
        if (picker == null) picker = GetComponent<AiPickup>();
        if (scorer == null) scorer = GetComponent<AiScore>();
        if (chooser == null) chooser = GetComponent<AiChooser>();
        us = RobotAlliance.Of(this);
        if (driver == null || us == Alliance.None) return false;
        return layout != null || FieldLayout.TryBuild(out layout);
    }

    // Stop playing, where it is.
    public void Stop()
    {
        if (State != TaskState.Off && State != TaskState.Waiting && State != TaskState.Reading && driver != null) driver.Stop();
        State = TaskState.Off;
    }

    public bool IsLeftAlone(RollerSnap toggle)
    {
        if (toggle == null || !leftAlone.TryGetValue(toggle, out float until)) return false;
        if (Time.time < until) return true;
        leftAlone.Remove(toggle);
        return false;
    }

    // Strikes to turn a Toggle showing `showing` to `want`, each strike bringing up the face that looks
    // down into the field (`comesUpNext`). Three faces, so the third colour is two strikes away.
    public static int StrikesTo(FieldColour showing, FieldColour comesUpNext, FieldColour want)
        => showing == want ? 0 : comesUpNext == want ? 1 : 2;

    // The best Toggle to set: the most points a second, worth something, not ours yet, and not left
    // alone. -1 when there is none. On a tie, the first.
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

    private static bool Worthwhile(Option o)
        => o.Net > 0 && o.Strikes > 0 && !o.LeftAlone && !float.IsInfinity(o.Seconds) && !float.IsNaN(o.Seconds);

    public static FieldColour ColourOf(Alliance alliance)
        => alliance == Alliance.Red ? FieldColour.Red : alliance == Alliance.Blue ? FieldColour.Blue : FieldColour.Yellow;

    // --- The loop -------------------------------------------------------------------------------

    void FixedUpdate()
    {
        switch (State)
        {
            case TaskState.Waiting: if (Time.time - since >= lookEvery) Decide(); break;
            case TaskState.Going: Going(); break;
            case TaskState.Facing: if (driver.State != AiDriver.DriveState.Driving || Time.time - since > LineUpLimit) Strike(); break;
            case TaskState.Striking: Striking(); break;
            case TaskState.BackingOff: BackingOff(); break;
            case TaskState.Reading: Reading(); break;
        }
    }

    private void Decide()
    {
        // Called off while leaving a goal or stowing, AiScore still finishes that and is driving the
        // robot (slice 3c); a pickup under way is driving it too.
        if (scorer != null && scorer.Busy) { Wait("the last score is still finishing"); return; }
        if (picker != null && (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing))
        {
            Wait("a pickup is under way");
            return;
        }

        ReadToggles();
        for (int i = 0; i < options.Count; i++)     // not one another robot of ours has
            if (chooser != null && chooser.Taken(quadrants[i].Toggle)) { Option o2 = options[i]; o2.LeftAlone = true; options[i] = o2; }
        int best = Choose(options);
        if (best < 0) { Wait("no Toggle is worth a trip"); return; }
        quadrant = quadrants[best];
        Toggle = quadrant.Toggle;
        Quadrant = quadrant.Name;
        inward = -quadrant.Direction;
        Option o = options[best];
        Planned = o.Strikes;
        Worth = o.Net;
        Strikes = Turns = Misses = 0;
        Say($"chose the {Quadrant} Toggle: it shows {Showing()}, {Planned} strike{(Planned == 1 ? "" : "s")} to {ColourOf(us)}, " +
            $"worth {o.Net} in {o.Seconds:F1} s ({o.Rate:F2} a second)");

        hit = MiddleOf(Toggle);
        Vector2 spot = hit + inward * (WallReach(Toggle, hit, inward) + driver.FrontReach + runUp);
        if (!driver.DriveTo(new Vector3(spot.x, 0f, spot.y)))
        {
            Say($"no way to the {Quadrant} Toggle: leaving it alone");
            LeaveAlone(Toggle);
            Decide();
            return;
        }
        Enter(TaskState.Going);
    }

    private void Going()
    {
        switch (driver.State)
        {
            case AiDriver.DriveState.Driving: return;
            case AiDriver.DriveState.Arrived: LineUp(); return;
            default:
                Say($"could not get to the {Quadrant} Toggle ({driver.State}): leaving it alone");
                LeaveAlone(Toggle);
                Decide();
                return;
        }
    }

    // Turn its nose to the Toggle's middle; unless it already shows ours, when another strike would
    // turn it away.
    private void LineUp()
    {
        if (Showing() == ColourOf(us) && Toggle.Seated)
        {
            Say($"the {Quadrant} Toggle shows {ColourOf(us)} already");
            Decide();
            return;
        }
        driver.Swing(Nose, new Vector3(hit.x, 0f, hit.y), LineUpWithin, LineUpRate);
        Enter(TaskState.Facing);
    }

    private void Strike()
    {
        driver.Stop();
        before = Showing();
        Strikes++;
        Vector2 through = hit - inward * Beyond;
        driver.Reach(Nose, new Vector3(through.x, 0f, through.y), strikeSpeed);
        lastAt = driver.Position;
        moving = false;
        stalledSince = float.NaN;
        Enter(TaskState.Striking);
    }

    // Until it has turned past halfway (the face showing has changed: the hook takes it the rest of the
    // way), or the wall has stopped the robot, or strikeLimit.
    private void Striking()
    {
        Vector2 at = driver.Position;
        float speed = (at - lastAt).magnitude / Mathf.Max(Time.fixedDeltaTime, 1e-4f);
        lastAt = at;
        if (speed >= stalledBelow) { moving = true; stalledSince = float.NaN; }
        else if (moving && float.IsNaN(stalledSince)) stalledSince = Time.time;
        bool stalled = !float.IsNaN(stalledSince) && Time.time - stalledSince >= stalledFor;
        bool turned = Showing() != before;
        if (!turned && !stalled && Time.time - since < strikeLimit) return;

        driver.Stop();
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
        Enter(TaskState.Reading);
    }

    private void Reading()
    {
        bool settled = Toggle.Seated && !ToggleReading.TouchedByRobot(Toggle);
        if (!settled && Time.time - since < settleLimit) return;

        FieldColour now = Showing();
        bool turned = now != before;
        if (turned) Turns++;
        else Misses++;
        if (now == ColourOf(us))
        {
            sets.Add(new Record { Toggle = Toggle, To = now, Strikes = Strikes, Planned = Planned, Worth = Worth, Time = Time.time });
            Say($"set the {Quadrant} Toggle to {now}: {Strikes} strike{(Strikes == 1 ? "" : "s")}, {Planned} reckoned" +
                (settled ? "" : $" (not settled after {settleLimit:F1} s)"));
            Decide();
            return;
        }
        if (!turned)
        {
            if (Misses >= missesPerToggle)
            {
                Say($"struck the {Quadrant} Toggle {Misses} times without turning it: leaving it alone");
                LeaveAlone(Toggle);
                Decide();
                return;
            }
            Say($"the {Quadrant} Toggle did not turn (miss {Misses} of {missesPerToggle}): striking again");
        }
        else Say($"the {Quadrant} Toggle turned to {now}: striking again");
        LineUp();
    }

    // --- Reading the field ----------------------------------------------------------------------

    private void ReadToggles()
    {
        options.Clear();
        quadrants.Clear();
        AiNavGrid grid = driver.PricedGrid();
        if (grid != null)
        {
            int cells = grid.Width * grid.Height;
            if (fromRobot.Length != cells) fromRobot = new float[cells];
            grid.Flood(driver.Position, fromRobot);
        }
        FieldColour ours = ColourOf(us);
        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            if (q.Toggle == null) continue;
            Vector2 toField = -q.Direction;
            stacks.Clear();
            for (int i = 0; i < q.Goals.Count; i++)
            {
                if (pool.Count <= i) pool.Add(new List<StackPiece>());
                PieceHalves.ReadGoal(q.Goals[i], pool[i]);
                stacks.Add(pool[i]);
            }
            AiGoalValue.Value value = AiGoalValue.OfOwning(stacks, OwnerOf(q.ToggleColour), us, us);
            int strikes = StrikesTo(ToggleReading.Showing(q.Toggle, toField), ToggleReading.LookingDown(q.Toggle, toField), ours);
            Vector2 middle = MiddleOf(q.Toggle);
            Vector2 spot = middle + toField * (WallReach(q.Toggle, middle, toField) + driver.FrontReach + runUp);
            float units = grid != null ? grid.CostTo(fromRobot, spot) : (spot - driver.Position).magnitude;
            options.Add(new Option
            {
                Net = value.Net,
                Strikes = strikes,
                Seconds = units / Mathf.Max(driver.RouteSpeed(routeSpeed), 0.1f) + lineUpSeconds + strikes * strikeSeconds,
                LeftAlone = IsLeftAlone(q.Toggle),
                Less = chooser != null ? AiChooser.Both(chooser.LessForToggle(middle), chooser.PlayersChance(q.Toggle)) : 0f,
            });
            quadrants.Add(q);
        }
    }

    // The floor under the middle of the Toggle's length: its panels' ends along its axle.
    private Vector2 MiddleOf(RollerSnap toggle)
    {
        Vector3 axle = FieldLayout.AxleOf(toggle);
        HingeJoint hinge = toggle.GetComponent<HingeJoint>();
        Vector3 axis = hinge != null ? (toggle.transform.rotation * hinge.axis).normalized : toggle.transform.right;
        float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
        toggle.GetComponentsInChildren(false, panels);
        foreach (BoxCollider panel in panels)
        {
            if (panel.isTrigger) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = panel.center + Vector3.Scale(panel.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                float along = Vector3.Dot(panel.transform.TransformPoint(corner) - axle, axis);
                lo = Mathf.Min(lo, along);
                hi = Mathf.Max(hi, along);
            }
        }
        Vector3 middle = float.IsInfinity(lo) ? axle : axle + axis * ((lo + hi) * 0.5f);
        return new Vector2(middle.x, middle.z);
    }

    // How far into the field from the Toggle's axle line the wall under it stands, looked for level
    // with the robot's bumpers: 2 units under the axle (on the authored field the axle is 3.35 up and
    // the wall 3.0 high).
    private static float WallReach(RollerSnap toggle, Vector2 middle, Vector2 toField)
    {
        Vector3 axle = FieldLayout.AxleOf(toggle);
        var from = new Vector3(middle.x + toField.x * 5f, axle.y - 2f, middle.y + toField.y * 5f);
        float nearest = float.PositiveInfinity;
        foreach (RaycastHit h in Physics.RaycastAll(from, new Vector3(-toField.x, 0f, -toField.y), 6f, ~0, QueryTriggerInteraction.Ignore))
        {
            Rigidbody body = h.collider.attachedRigidbody;
            if (body != null && !body.isKinematic) continue;   // a loose piece
            if (h.collider.GetComponentInParent<RobotMotorController>() != null) continue;
            nearest = Mathf.Min(nearest, h.distance);
        }
        return float.IsPositiveInfinity(nearest) ? DefaultWallReach : 5f - nearest;
    }

    private FieldColour Showing() => ToggleReading.Showing(Toggle, inward);
    private Vector2 Nose => new Vector2(0f, driver.FrontReach);

    private void LeaveAlone(RollerSnap toggle)
    {
        if (toggle != null) leftAlone[toggle] = Time.time + forgetSeconds;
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
