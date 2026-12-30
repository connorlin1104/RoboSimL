using System.Collections.Generic;
using UnityEngine;
using static MatchRules;
using Job = AiAssignment.Job;

// What the player's robot is going for, guessed from watching it drive (slice 6a of Docs/Autonomous-Opponents.md), for
// the AI teammate that works round it.
//
// Every LookEvery seconds each thing it could be after (a goal, a piece, a Toggle, a loader of ours) gets a CHANCE, and
// the chances add up to 1 (Weigh). Likelier:
//   - What the last ShortWindow and LongWindow seconds went little OUT OF THE WAY to: along the floor and round what is
//     fixed, not by its heading, which points at all sorts of things as it rounds a goal (the block task's own guess
//     went wrong that way, 12-13).
//   - What it is moving toward, what is near, and what it stands at with its front or back to it.
//   - Each KIND of thing counts alike: 60 loose pieces do not outvote 4 Toggles. What it holds rules kinds out.
// Seldom is one thing sure early on. So there are two answers: ChanceOf each thing, and Job, the one that is Sure.
// Being Sure often comes late. So there is a third answer, Likely: the likeliest thing, when it Leads the next one clearly.
// Over the same recordings: said at 24% of looks and right 86% of the time with robots playing, 35% and 43% on random trips.
// At a Toggle with its front or back to it (WorksAt), it is working it, whatever the chances say (Toggle): striking one, it
// goes to and fro, and stands between strikes. Right 88% of the time over three runs of the AI robots playing (12-29).
// Standing still for ParkedAfter seconds, or before it has moved at all, it is after nothing.
//
// The weights: fitted 12-29 on 9 runs of robots driven on known trips (AiPlayerGuessValidation.RunBatchTrips), then
// rounded. A chance came out as often right as it says. A person may drive otherwise.
public sealed class AiPlayerGuess
{
    public enum Kind { Goal, Piece, Toggle, Loader }

    // One thing it could be after, as seen at one look. Then and Now: units of route to it from where the robot was and is.
    public struct Seen
    {
        public Kind Kind;
        public Job Job;
        public Vector2 At;
        public float Now, ThenShort, ThenLong;
        public float Away;      // units from the robot's middle, straight
        public float Facing;    // 1: its front or its back is to it; 0: its side
        public float Toward;    // 1: moving straight at it; -1: straight away. Standing still: 1
    }

    public const float LookEvery = 0.5f, ShortWindow = 1f, LongWindow = 3f, ParkedAfter = 3f;   // seconds
    public const float Sure = 0.5f;
    public const int CarriesAtMost = AiRivals.CarriesAtMost;
    private const float ShortDetour = 0.75f, LongDetour = 0.45f;    // for each time over that it drove what it had to
    private const float FarOff = 0.05f;                             // for each unit of route
    private const float AtIt = 0.5f, SideOn = 2.5f, OffWay = 0.75f;
    private const float MovingAbove = 1f;                           // units/s

    // --- Pure arithmetic (AiPlayerGuessValidation checks these) -----------------------------------

    // Whether a robot holding `held` pieces can be after a thing of this kind.
    public static bool MayBeAfter(Kind kind, int held) => kind switch
    {
        Kind.Goal => held > 0,
        Kind.Toggle => true,
        _ => held < CarriesAtMost,
    };

    // Units from its middle within which a robot is at a thing.
    public static float AtWithin(Kind kind) => kind switch { Kind.Goal => 6.5f, Kind.Toggle => 7f, Kind.Loader => 5f, _ => 4f };

    // Whether the likeliest thing, with chance `first`, stands out from the next, with `second`.
    public static bool Leads(float first, float second) => first >= Sure || (first >= LeadsFrom && first >= second * LeadsBy);
    public const float LeadsFrom = 0.3f, LeadsBy = 2f;

    // Whether a robot is working a Toggle: `s`, one it is this near and this square to.
    public static bool WorksAt(Seen s) => s.Kind == Kind.Toggle && s.Away <= WorksWithin && s.Facing >= Square;
    public const float WorksWithin = 6.5f;      // units from its middle: v3 strikes from 5.5 out
    public const float Square = 0.9f;           // 26 degrees off

    // How far out of its way to a thing a drive of `driven` units was, as a share of the drive: 0 straight there by the
    // shortest route, 2 straight away from it.
    public static float Detour(float driven, float then, float now) => Mathf.Max(driven + now - then, 0f) / (driven + 1f);

    // The chance it is after each thing seen, into `chances`: they add up to 1, or are all 0 when it can be after none.
    // `drivenShort`, `drivenLong`: units of route from where it was to where it is.
    public static void Weigh(IReadOnlyList<Seen> seen, float drivenShort, float drivenLong, int held, List<float> chances)
    {
        chances.Clear();
        System.Array.Clear(ofKind, 0, ofKind.Length);
        foreach (Seen s in seen) if (Counts(s, held)) ofKind[(int)s.Kind]++;
        float all = 0f;
        foreach (Seen s in seen)
        {
            float chance = 0f;
            if (Counts(s, held))
            {
                float f = -ShortDetour * Detour(drivenShort, s.ThenShort, s.Now) - LongDetour * Detour(drivenLong, s.ThenLong, s.Now)
                          - FarOff * s.Now - OffWay * (1f - s.Toward);
                if (s.Away < AtWithin(s.Kind)) f += AtIt - SideOn * (1f - s.Facing);
                chance = Mathf.Exp(f) / ofKind[(int)s.Kind];
            }
            chances.Add(chance);
            all += chance;
        }
        if (all > 0f) for (int i = 0; i < chances.Count; i++) chances[i] /= all;
    }
    private static readonly int[] ofKind = new int[4];

    // Something there is no way to (Now is infinite) counts for nothing.
    private static bool Counts(Seen s, int held) => MayBeAfter(s.Kind, held) && !float.IsInfinity(s.Now);

    // --- Watching it ------------------------------------------------------------------------------

    // What it is going for, when one thing is Sure. None: nobody can tell, or it is parked.
    public Job Job { get; private set; }
    // ...or when one Leads the rest.
    public Job Likely { get; private set; }
    // The Toggle it is at, working it: none when it is parked.
    public Job Toggle { get; private set; }
    public string What { get; private set; } = "";      // the likeliest thing's name, sure or not
    public float Chance { get; private set; }           // ...and its chance
    public int Held { get; private set; }
    public int Looks { get; private set; }
    public float LongestLookMs { get; private set; }
    public float TotalLookMs { get; private set; }

    // The chance it is after a goal, piece, Toggle or loader, 0 to 1.
    public float ChanceOf(object thing)
    {
        for (int i = 0; i < chances.Count; i++) if (things[i].Job.Uses(thing)) return chances[i];
        return 0f;
    }

    // What it saw at the last look, and the chance of each.
    public IReadOnlyList<Seen> Things => things;
    public IReadOnlyList<float> Chances => chances;

    private sealed class Look_ { public float Time; public Vector2 At; public float[] Flood; }

    private readonly AiRobotBody body;
    private readonly AiNavGrid grid;        // only what is fixed: what is priced changes, and would look like driving
    private readonly FieldLayout layout;
    private readonly Alliance us;
    private readonly IntakePull[] intakes;
    private readonly ClawGrab[] claws;
    private readonly List<Look_> looks = new List<Look_>();     // oldest first
    private readonly List<AiLoadZones.Area> zones = new List<AiLoadZones.Area>();
    private readonly List<Seen> things = new List<Seen>();
    private readonly List<Rigidbody> held = new List<Rigidbody>(), some = new List<Rigidbody>();
    private readonly HashSet<Rigidbody> onGoals = new HashSet<Rigidbody>();
    private readonly System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch();
    private readonly List<float> chances = new List<float>();
    private float lookedAt = float.NegativeInfinity, movedAt = float.NegativeInfinity;
    private Vector2 stoodAt;
    private const float Moved = 1f;             // units that count as having gone somewhere
    private const float SameStack = 0.6f;       // units: two pieces this near seen from above are one stack

    // `grid`: the field for a robot of about its size with nothing priced (AiDriver.FieldGrid), its own to keep.
    public AiPlayerGuess(RobotAlliance robot, AiNavGrid grid, FieldLayout layout)
    {
        body = AiRobotBody.Of(robot);
        this.grid = grid;
        this.layout = layout;
        us = robot.Alliance;
        intakes = robot.GetComponentsInChildren<IntakePull>(true);
        claws = robot.GetComponentsInChildren<ClawGrab>(true);
        AiLoadZones.Read(zones);
    }

    public bool Watching => body != null && body.There && grid != null && layout != null;
    public RobotAlliance Robot => body?.Robot;
    public Vector2 At => body.Middle;
    public IReadOnlyList<Rigidbody> Holds => held;

    // Time to look again.
    public bool Due(float now) => now - lookedAt >= LookEvery && Watching;

    // Every physics step, or when Due.
    public void Look(float now)
    {
        if (!Due(now)) return;
        lookedAt = now;
        watch.Restart();
        int before = Held;
        ReadHeld();
        if (Held != before) looks.Clear();      // a new trip: the way it came says nothing of where it goes next

        Look_ look = looks.Count > 0 && now - looks[0].Time > LongWindow + LookEvery * 0.5f ? looks[0] : null;
        if (look != null) looks.RemoveAt(0);
        else look = new Look_ { Flood = new float[grid.Width * grid.Height] };
        look.Time = now;
        look.At = body.Middle;
        grid.Flood(look.At, look.Flood);
        looks.Add(look);
        if (Looks == 0) stoodAt = look.At;
        if ((look.At - stoodAt).magnitude > Moved) { stoodAt = look.At; movedAt = now; }

        ReadThings();
        Look_ shortAgo = Ago(ShortWindow), longAgo = Ago(LongWindow);
        Vector2 forward = body.Forward, velocity = body.Velocity;
        for (int i = 0; i < things.Count; i++)
        {
            Seen s = things[i];
            Vector2 to = s.At - look.At;
            s.Away = to.magnitude;
            Vector2 way = s.Away > 1e-3f ? to / s.Away : forward;
            s.Facing = Mathf.Abs(Vector2.Dot(way, forward));
            s.Toward = velocity.magnitude > MovingAbove ? Vector2.Dot(way, velocity.normalized) : 1f;
            s.Now = grid.CostTo(look.Flood, s.At);
            s.ThenShort = grid.CostTo(shortAgo.Flood, s.At);
            s.ThenLong = grid.CostTo(longAgo.Flood, s.At);
            things[i] = s;
        }
        bool parked = now - movedAt > ParkedAfter;
        Toggle = default;
        foreach (Seen s in things) if (!parked && WorksAt(s)) Toggle = s.Job;
        if (parked) { chances.Clear(); foreach (Seen _ in things) chances.Add(0f); }
        else Weigh(things, grid.CostTo(shortAgo.Flood, look.At), grid.CostTo(longAgo.Flood, look.At), Held, chances);
        int best = -1;
        float next = 0f;
        for (int i = 0; i < chances.Count; i++)
        {
            if (chances[i] > (best >= 0 ? chances[best] : 0f)) { next = best >= 0 ? chances[best] : 0f; best = i; }
            else next = Mathf.Max(next, chances[i]);
        }
        Chance = best >= 0 ? chances[best] : 0f;
        What = best >= 0 ? NameOf(things[best]) : "";
        Job = Chance >= Sure ? things[best].Job : default;
        Likely = Leads(Chance, next) ? things[best].Job : default;
        Looks++;
        float took = (float)watch.Elapsed.TotalMilliseconds;
        TotalLookMs += took;
        LongestLookMs = Mathf.Max(LongestLookMs, took);
    }

    // The look `seconds` ago, or the first of this trip.
    private Look_ Ago(float seconds)
    {
        Look_ last = looks[^1], first = last;
        for (int i = looks.Count - 1; i >= 0 && last.Time - looks[i].Time <= seconds + LookEvery * 0.5f; i--) first = looks[i];
        return first;
    }

    private void ReadHeld()
    {
        held.Clear();
        foreach (IntakePull i in intakes) if (i != null) { i.HeldPieces(some); held.AddRange(some); }
        foreach (ClawGrab c in claws) if (c != null) { c.HeldPieces(some); held.AddRange(some); }
        Held = held.Count;
    }

    private void ReadThings()
    {
        things.Clear();
        onGoals.Clear();
        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            foreach (GoalStack g in q.Goals) AddGoal(g);
            if (q.Toggle != null) Add(Kind.Toggle, new Job { Toggle = q.Toggle }, Flat(FieldLayout.AxleOf(q.Toggle)));
        }
        AddGoal(layout.MidfieldGoal);
        foreach (AiLoadZones.Area z in zones)
            if (z.Alliance == us && z.Loader != null) Add(Kind.Loader, new Job { Loader = z.Loader }, z.Zone.center);

        int firstPiece = things.Count;
        foreach (Rigidbody rb in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (rb.isKinematic || !GamePiece.IsPiece(rb.gameObject) || onGoals.Contains(rb) || held.Contains(rb) || IntakePull.CarrierOf(rb) != null) continue;
            Vector2 at = Flat(AiPickup.Where(rb));
            if (InTheirZone(at)) continue;
            // A stack is one thing to go for.
            int on = -1;
            for (int i = firstPiece; i < things.Count && on < 0; i++)
                if (things[i].Job.Also == null && (things[i].At - at).sqrMagnitude < SameStack * SameStack) on = i;
            if (on < 0) { Add(Kind.Piece, new Job { Piece = rb }, at); continue; }
            Seen s = things[on];
            s.Job.Also = rb;
            things[on] = s;
        }
    }

    private void AddGoal(GoalStack goal)
    {
        if (goal == null) return;
        goal.SeatedPieces(some);
        onGoals.UnionWith(some);
        if (AiGoalValue.MayScoreOn(goal.name, us)) Add(Kind.Goal, new Job { Goal = goal }, Flat(FieldLayout.PositionOf(goal)));
    }

    private void Add(Kind kind, Job job, Vector2 at) => things.Add(new Seen { Kind = kind, Job = job, At = at });

    private bool InTheirZone(Vector2 at)
    {
        foreach (AiLoadZones.Area z in zones) if (z.Alliance != us && z.Zone.Contains(at)) return true;
        return false;
    }

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    public static string NameOf(Seen s)
    {
        var thing = (s.Job.Goal ?? s.Job.Piece ?? s.Job.Toggle ?? s.Job.Loader) as Object;
        return thing != null ? thing.name : "";
    }
}
