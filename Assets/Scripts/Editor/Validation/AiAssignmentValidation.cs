using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using static MatchRules;
using Job = AiAssignment.Job;
using Offer = AiChooser.Offer;
using Side = AiAssignment.Side;
using Way = AiAssignment.Way;

// Sharing the jobs out between two robots of an alliance (AiAssignment, slice 5). Pure arithmetic, no scene:
//   - Clash: two jobs clash when they share a goal, a piece (either of a stack's two), a Toggle, a loader or an
//     opponent, and not otherwise.
//   - The best pair against every pair tried the slow way, on random offers.
//   - A job that cannot be stopped stays; a robot holding a piece picks first; carrying on wins a tie.
//   - A robot's ways: carrying on counts its task's best offer and keepBonus. With no teammate, the pair's pick is
//     the task AiChooser.Choose picks.
//   - The goal task's list (AiGoalChoice.List) is enough: whichever goal and piece a teammate takes, the best way
//     left is on it.
//   - An opponent is after a piece only with room for it, moving, on a line over it, and nearer; at a Toggle only near
//     it, nearer than us, and not parked there. What that takes off is never everything (AiRivals, 5c).
//   - What a robot has heard of its teammate's job (AiTeamTalk, 5d), against a slow reading of what it was really on:
//     at 1 exact, at 0 nothing, between late and some missed, both growing as the level drops. The same seed repeats.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiAssignmentValidation.RunBatchValidate -quit
public static class AiAssignmentValidation
{
    private const string Title = "Validate AI Assignment";
    private const int Trials = 3000;

    [MenuItem("Tools/RoboSim/Validate/Validate AI Assignment", false, 67)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Clashes(checks);
        Pairs(checks, table);
        Rules(checks);
        Listing(checks, table);
        GoalList(checks, table);
        Rivals(checks, table);
        Talking(checks, table);
        return checks.Report(Title, table.ToString());
    }

    private static readonly object[] Things = Enumerable.Range(0, 12).Select(i => (object)("thing " + i)).ToArray();

    private static void Clashes(ValidationUtil.Checks checks)
    {
        object x = Things[0], y = Things[1];
        var kinds = new (string name, System.Func<object, Job> of)[]
        {
            ("goal", o => new Job { Goal = o }), ("piece", o => new Job { Piece = o }), ("stack's second piece", o => new Job { Also = o }),
            ("Toggle", o => new Job { Toggle = o }), ("loader", o => new Job { Loader = o }), ("opponent", o => new Job { Opponent = o }),
        };
        foreach (var k in kinds)
        {
            checks.That(k.of(x).Clashes(k.of(x)), $"two jobs with the same {k.name} should clash");
            checks.That(!k.of(x).Clashes(k.of(y)), $"two jobs with different {k.name}s should not clash");
            checks.That(k.of(x).Any && !default(Job).Clashes(k.of(x)) && !k.of(x).Clashes(default), $"a job with a {k.name} is a job, and never clashes with none");
        }
        checks.That(!default(Job).Any && !default(Job).Clashes(default), "no job is no job, and two of them do not clash");
        checks.That(new Job { Piece = x }.Clashes(new Job { Piece = y, Also = x }) && new Job { Piece = y, Also = x }.Clashes(new Job { Piece = x }),
            "fetching a piece clashes with fetching the stack it stands in, whichever is asked");
        checks.That(new Job { Goal = x, Piece = y }.Clashes(new Job { Goal = x, Loader = y == x ? y : Things[2] }),
            "a trip to a goal clashes with a match load for the same goal");
        checks.That(!new Job { Goal = x, Piece = y }.Clashes(new Job { Goal = Things[2], Piece = Things[3] }), "different goals and pieces do not clash");
        foreach (var k in kinds)
            checks.That(k.of(x).Same(k.of(x)) && !k.of(x).Same(k.of(y)) && !k.of(x).Same(default) && !default(Job).Same(k.of(x)),
                $"two jobs are the same with the same {k.name}, and not with another or none");
        Job trip = new Job { Goal = x, Piece = y }, carrying = new Job { Goal = x };
        checks.That(carrying.Within(trip) && !trip.Within(carrying) && !carrying.Same(trip) && default(Job).Within(trip),
            "a trip whose piece is in the intake is within the trip it was, not the same job");
    }

    // A random robot: a few ways over a few things, so clashes are common.
    private static List<Way> RandomWays(System.Random rng, bool carry)
    {
        var ways = new List<Way>();
        int n = rng.Next(0, 7);
        for (int i = 0; i < n; i++)
        {
            Job job = rng.Next(4) switch
            {
                0 => new Job { Goal = Things[rng.Next(3)], Piece = Things[3 + rng.Next(4)] },
                1 => new Job { Toggle = Things[7 + rng.Next(2)] },
                2 => new Job { Loader = Things[9], Goal = Things[rng.Next(3)] },
                _ => new Job { Opponent = Things[10 + rng.Next(2)] },
            };
            ways.Add(new Way { Job = job, Worth = (float)rng.NextDouble() + 0.01f, CarryOn = carry && i == 0 });
        }
        return ways;
    }

    private static HashSet<object> Uses(Job j) =>
        new HashSet<object>(new[] { j.Goal, j.Piece, j.Also, j.Toggle, j.Loader, j.Opponent }.Where(o => o != null));
    private static float WorthOf(List<Way> ways, int i) => i >= 0 ? ways[i].Worth : 0f;

    private static void Pairs(ValidationUtil.Checks checks, StringBuilder table)
    {
        var rng = new System.Random(5);
        string worse = "", clash = "";
        int shared = 0;
        for (int n = 0; n < Trials; n++)
        {
            List<Way> a = RandomWays(rng, false), b = RandomWays(rng, false);
            AiAssignment.BestPair(new Side { Ways = a }, new Side { Ways = b }, out int i, out int j);
            float best = 0f, alone = (a.Count > 0 ? a.Max(w => w.Worth) : 0f) + (b.Count > 0 ? b.Max(w => w.Worth) : 0f);
            for (int p = -1; p < a.Count; p++)
                for (int q = -1; q < b.Count; q++)
                    if (p < 0 || q < 0 || !Uses(a[p].Job).Overlaps(Uses(b[q].Job))) best = Mathf.Max(best, WorthOf(a, p) + WorthOf(b, q));
            float got = WorthOf(a, i) + WorthOf(b, j);
            if (Mathf.Abs(got - best) > 1e-5f && worse == "") worse = $"trial {n}: {got:F3}, the best is {best:F3}";
            if (i >= 0 && j >= 0 && Uses(a[i].Job).Overlaps(Uses(b[j].Job)) && clash == "") clash = $"trial {n}";
            if (best < alone - 1e-5f) shared++;
        }
        checks.That(worse == "", $"pair: the best of every pair that does not clash, on {Trials} random fields ({worse})");
        checks.That(clash == "", $"pair: never two jobs that clash ({clash})");
        checks.That(shared > Trials / 10, $"pair: the trials should often have both robots wanting the same thing ({shared} of {Trials})");
        table.Append($"\nBest pair: {Trials} random fields, {shared} where each robot's own best clash");
    }

    private static void Rules(ValidationUtil.Checks checks)
    {
        object g = Things[0], h = Things[1];
        Way W(object goal, float worth, bool carry = false) => new Way { Job = new Job { Goal = goal }, Worth = worth, CarryOn = carry };
        void Pair(string what, Side a, Side b, int i, int j)
        {
            AiAssignment.BestPair(a, b, out int gi, out int gj);
            checks.That(gi == i && gj == j, $"pair, {what}: expected {i} and {j}; got {gi} and {gj}");
            AiAssignment.BestPair(b, a, out gj, out gi);
            checks.That(gi == i && gj == j, $"pair, {what}, asked by the other robot: expected {i} and {j}; got {gi} and {gj}");
        }
        Side S(bool holding, bool stays, params Way[] ways) => new Side { Ways = ways, Holding = holding, Fixed = stays };

        Pair("nothing on offer", S(false, false), S(false, false), -1, -1);
        Pair("one robot with nothing", S(false, false), S(false, false, W(g, 1f)), -1, 0);
        Pair("the same goal, one with a good second", S(false, false, W(g, 5f), W(h, 4f)), S(false, false, W(g, 3f), W(h, 1f)), 1, 0);
        Pair("one goal for both: the one worth more", S(false, false, W(g, 5f)), S(false, false, W(g, 3f)), 0, -1);
        Pair("a job that cannot be stopped stays", S(false, false, W(g, 5f), W(h, 1f)), S(false, true, W(h, 9f), W(g, 0f, true)), 1, 1);
        Pair("two that cannot be stopped, both stay", S(false, true, W(g, 1f, true)), S(false, true, W(h, 5f), W(g, 1f, true)), 0, 1);
        Pair("holding a piece picks first", S(true, false, W(g, 2f), W(h, 1f)), S(false, false, W(g, 9f)), 0, -1);
        Pair("...the other takes the best left", S(true, false, W(g, 2f)), S(false, false, W(g, 9f), W(h, 1f)), 0, 1);
        Pair("both holding: worth the most between them", S(true, false, W(g, 2f), W(h, 1f)), S(true, false, W(g, 9f)), 1, 0);
        Pair("holding does not move a job that cannot be stopped", S(true, false, W(g, 9f), W(h, 1f)), S(false, true, W(g, 1f, true)), 1, 0);

        AiAssignment.BestPair(S(false, false, W(g, 2f), W(h, 2f, true)), S(false, false), out int tie, out _);
        checks.That(tie == 1, $"pair, a tie: carrying on should win (got {tie})");
        AiAssignment.BestPair(S(true, false, W(g, 2f), W(h, 2f, true)), S(false, false), out tie, out _);
        checks.That(tie == 1, $"pair, a tie, holding a piece: carrying on should win (got {tie})");
    }

    private static void Listing(ValidationUtil.Checks checks, StringBuilder table)
    {
        var rng = new System.Random(6);
        string wrong = "";
        var into = new List<Way>();
        for (int n = 0; n < Trials; n++)
        {
            var ways = new IReadOnlyList<Offer>[4];
            var best = new Offer[4];
            for (int t = 0; t < 4; t++)
            {
                var list = new List<Offer>();
                for (int k = rng.Next(0, 4); k > 0; k--)
                    list.Add(new Offer { Rate = (float)rng.NextDouble() + 0.01f, Points = 5f, Seconds = 10f, Job = new Job { Goal = new object() } });
                ways[t] = list;
                best[t] = list.Count > 0 ? list.OrderByDescending(o => o.Rate).First() : Offer.Nothing("none");
            }
            int doing = rng.Next(-1, 4);
            Job job = rng.Next(2) == 0 ? new Job { Goal = new object() } : default;
            AiAssignment.List(ways, best, doing, job, false, 0.3f, into);
            AiAssignment.BestPair(new Side { Ways = into }, new Side { Ways = new List<Way>() }, out int i, out _);
            int task = i >= 0 ? into[i].Task : -1, chooser = AiChooser.Choose(best, doing, 0.3f);
            if (task != chooser && wrong == "") wrong = $"trial {n}: doing {doing}, the pair picks {task}, the chooser {chooser}";
        }
        checks.That(wrong == "", $"ways: with no teammate the pair picks the task the chooser does, on {Trials} random fields ({wrong})");

        object g = Things[0];
        var none = new Offer[4];
        var noWays = new IReadOnlyList<Offer>[4];
        AiAssignment.List(noWays, none, 0, new Job { Goal = g }, true, 0.3f, into);
        checks.That(into.Count == 1 && into[0].CarryOn && ReferenceEquals(into[0].Job.Goal, g), "ways: a job that cannot be stopped is there even when its task offers nothing now");
        AiAssignment.List(noWays, none, 0, new Job { Goal = g }, false, 0.3f, into);
        checks.That(into.Count == 0, "ways: one that can be stopped, and is worth nothing now, is not");
        // Only the job it is on counts the bonus, not its task's other ways: those are a change of mind like any other.
        var goalWays = new List<Offer> { new Offer { Rate = 1f, Points = 5f, Seconds = 5f, Job = new Job { Goal = Things[1] } } };
        AiAssignment.List(new IReadOnlyList<Offer>[] { goalWays, null, null, null }, new[] { goalWays[0], default, default, default }, 0, new Job { Goal = g }, false, 0.3f, into);
        checks.That(into.Count == 2 && into[0].CarryOn && Mathf.Approximately(into[0].Worth, 1.3f) && !into[1].CarryOn && Mathf.Approximately(into[1].Worth, 1f),
            $"ways: carrying on counts 30% more, another way of the same task does not ({string.Join(", ", into.Select(w => w.Worth))})");
        table.Append($"\nWays: {Trials} random robots, the same task as the chooser alone");
    }

    // A teammate at work: each job of `jobs` begins at a random moment, sometimes its piece picked up part-way, sometimes
    // nothing after it. The robot's belief is checked every step against what the teammate was on LateBy before.
    private static void Talking(ValidationUtil.Checks checks, StringBuilder table)
    {
        const float step = 0.01f;
        const int jobs = 400;
        string wrong = "", unsure = "", ended = "";
        int parts = 0;
        // What it believed at every step, as text; how many new jobs, how many missed, and the longest it took to hear one.
        string Play(float level, int seed, out int began, out int missed, out float latest)
        {
            var rng = new System.Random(11);        // the teammate's match: the same each time
            var talk = new AiTeamTalk();
            talk.Begin(seed);
            var was = new List<(float at, Job job, int trip)>();
            var believed = new StringBuilder();
            var trips = new Dictionary<int, bool>();    // whether each trip was heard of
            began = jobs;
            latest = 0f;
            float late = AiTeamTalk.LateBy(level), now = 0f;
            Job job = default;
            int waitedFor = 0;
            for (int n = 0; n < jobs; n++)
            {
                job = new Job { Goal = "goal " + n, Piece = "piece " + n };
                float length = 1f + 9f * (float)rng.NextDouble(), pickup = rng.Next(2) == 0 ? length * 0.5f : float.PositiveInfinity;
                float gap = rng.Next(2) == 0 ? 6f : 0f;
                float start = now;
                was.Add((now, job, n));
                for (int k = 0; now < start + length + gap; k++, now = start + k * step)
                {
                    Job now_ = now >= start + length ? default : now >= start + pickup ? new Job { Goal = job.Goal } : job;
                    if (!now_.Same(was[was.Count - 1].job)) { was.Add((now, now_, now_.Any ? n : -1)); parts++; }
                    talk.Listen(now_, now, level);
                    // The slow way: what it was on `late` ago.
                    int i = was.Count - 1;
                    while (i > 0 && now - was[i].at < late) i--;
                    (float at, Job job, int trip) then = now - was[i].at >= late ? was[i] : (0f, default, -1);
                    Job says = talk.Heard;
                    if (then.trip < 0 ? says.Any : says.Any && !says.Same(then.job)) wrong = wrong != "" ? wrong : $"level {level}, {now:F2} s: hears [{says.Goal}, {says.Piece}], it was on [{then.job.Goal}, {then.job.Piece}]";
                    if (then.trip >= 0)
                    {
                        if (!trips.TryGetValue(then.trip, out bool told)) { trips[then.trip] = says.Any; if (says.Any) latest = Mathf.Max(latest, now - was[i].at); }
                        else if (told != says.Any && wrong == "") wrong = $"level {level}, {now:F2} s: trip {then.trip} {(told ? "heard of, then not" : "missed, then heard of")}";
                    }
                    if (talk.Knows(now_) != (says.Same(now_) && !(then.trip >= 0 && !says.Any)) && unsure == "") unsure = $"level {level}, {now:F2} s";
                    if (now >= start + length + late + step && !(talk.Knows(default) && !says.Any) && ended == "") ended = $"level {level}, {now:F2} s";
                    believed.Append(says.Goal ?? "-").Append(says.Piece ?? "-");
                    waitedFor++;
                }
            }
            missed = trips.Values.Count(t => !t);
            if ((talk.NewJobs != jobs || talk.Misses < missed) && wrong == "") wrong = $"level {level}: counts {talk.NewJobs} jobs and {talk.Misses} missed; {jobs} and {missed}";
            return believed.ToString();
        }

        float lateWas = -1f;
        int missedWas = -1;
        foreach (float level in new[] { 1f, 0.75f, 0.5f, 0.25f, 0f })
        {
            string one = Play(level, 5, out int began, out int missed, out float latest), again = Play(level, 5, out _, out _, out _), other = Play(level, 6, out _, out _, out _);
            // A trip shorter than the news of it is still heard, late. Of 400, the share missed is within 0.1 of the chance.
            float share = missed / (float)began;
            checks.That(one == again, $"talk at {level}: the same seed should hear the same words");
            checks.That(level == 1f || level == 0f ? one == other : one != other, $"talk at {level}: another seed should {(level == 1f || level == 0f ? "change nothing" : "miss other jobs")}");
            checks.That(level == 1f ? missed == 0 && latest == 0f : level == 0f ? missed == began :
                        Mathf.Abs(share - (1f - level)) < 0.1f && Mathf.Abs(latest - AiTeamTalk.LatestNews * (1f - level)) < 0.02f,
                $"talk at {level}: missed {missed} of {began}, heard the rest {latest:F2} s late at the most");
            checks.That(missed > missedWas && (level == 0f || latest > lateWas), $"talk at {level}: later, and more missed, than at the level above ({missed} after {missedWas}; {latest:F2} s after {lateWas:F2})");
            missedWas = missed;
            lateWas = latest;
            table.Append($"\nTalk at {level}: missed {missed} of {began} jobs, heard the rest {latest:F2} s late");
        }
        checks.That(wrong == "", $"talk: it only ever believes the job its teammate was on that long before, or nothing for one it missed ({wrong})");
        checks.That(unsure == "", $"talk: it knows its teammate's job when that is the one it heard, and not when it missed it or news is on the way ({unsure})");
        checks.That(ended == "", $"talk: a job over is always heard of ({ended})");
        checks.That(parts > jobs, $"talk: the trials should often have a piece picked up part-way or a job end ({parts})");
        checks.That(AiTeamTalk.LateBy(2f) == 0f && AiTeamTalk.MissChance(-1f) == 1f, "talk: a level out of range counts as the nearest end");
    }

    // The opponents, by hand. One at the origin, the piece 10 along x, this robot 12 from the piece.
    private static void Rivals(ValidationUtil.Checks checks, StringBuilder table)
    {
        var piece = new Vector2(10f, 0f);
        Vector2 far = new Vector2(10f, 12f), near = new Vector2(10f, 8f);
        AiRivals.Rival Going(float x, float z, bool room = true) => new AiRivals.Rival { Velocity = new Vector2(x, z), Room = room };
        void After(string what, bool expected, AiRivals.Rival r, Vector2 me)
        {
            bool got = AiRivals.Closing(r, piece, me);
            checks.That(got == expected, $"opponents: {what}: expected {(expected ? "after the piece" : "not after it")}");
            table.Append($"\n  {what}: {(got ? "after it" : "no")}");
        }
        table.Append("\nOpponents and a piece:");
        After("straight at it, nearer than us", true, Going(6f, 0f), far);
        After("straight at it, but we are nearer", false, Going(6f, 0f), near);
        After("as far away as we are", false, Going(6f, 0f), new Vector2(10f, 10f));
        After("holding all it can", false, Going(6f, 0f, false), far);
        After("parked", false, Going(0f, 0f), far);
        After("nudged, not driving", false, Going(0.9f, 0f), far);
        After("slow, taking it", true, Going(1.1f, 0f), far);
        After("driving away from it", false, Going(-6f, 0f), far);
        After("across it", false, Going(0f, 6f), far);
        // 10 along: a line 13 degrees off passes 2.25 to the side, one 16 degrees off 2.76.
        After("a little to one side", true, Going(6f * Mathf.Cos(13f * Mathf.Deg2Rad), 6f * Mathf.Sin(13f * Mathf.Deg2Rad)), far);
        After("wide of it", false, Going(6f * Mathf.Cos(16f * Mathf.Deg2Rad), 6f * Mathf.Sin(16f * Mathf.Deg2Rad)), far);

        void At(string what, bool expected, float away, float still, float ours)
        {
            var r = new AiRivals.Rival { At = new Vector2(away, 0f), StillFor = still };
            bool got = AiRivals.AtToggle(r, Vector2.zero, new Vector2(0f, ours));
            checks.That(got == expected, $"opponents: a Toggle, {what}: expected {(expected ? "at it" : "not at it")}");
            table.Append($"\n  a Toggle, {what}: {(got ? "at it" : "no")}");
        }
        At("striking it", true, 3f, 0f, 20f);
        At("backed off, waiting for it to settle", true, 5.5f, 2f, 20f);
        At("parked by it", false, 5.5f, 3.5f, 20f);
        At("driving past, well off", false, 8f, 0f, 20f);
        At("we are nearer", false, 5.5f, 0f, 5f);
        checks.That(AiRivals.Less(true, 0.5f) == 0.5f && AiRivals.Less(false, 0.5f) == 0f, "opponents: half off when one is, nothing when none is");
        checks.That(AiRivals.Less(true, 1f) == AiRivals.MostLess && AiRivals.MostLess < 1f, "opponents: never everything off, whatever the setting");
    }

    // On random floors: for every goal and piece a teammate could take, the best way left on the list is the best of
    // every (piece, goal), each asked for alone.
    private static void GoalList(ValidationUtil.Checks checks, StringBuilder table)
    {
        var rng = new System.Random(7);
        var costs = new AiGoalChoice.Overheads { Pickup = 3f, Score = 9f };
        FieldColour[] colours = { FieldColour.Yellow, FieldColour.Red, FieldColour.Blue };
        var list = new List<AiGoalChoice.Choice>();
        string wrong = "";
        int asked = 0, longest = 0;
        for (int n = 0; n < 200; n++)
        {
            var pieces = new List<AiGoalChoice.Piece>();
            int count = rng.Next(1, 7), goalCount = rng.Next(1, 5);
            for (int i = 0; i < count; i++)
                pieces.Add(new AiGoalChoice.Piece
                {
                    Read = rng.Next(4) == 0 ? StackPiece.Cup(rng.Next(2) == 0) : StackPiece.Pin(colours[rng.Next(3)], colours[rng.Next(3)]),
                    Lying = rng.Next(2) == 0, SecondsAlong = 1f + 9f * (float)rng.NextDouble(), SecondsAgainst = 1f + 9f * (float)rng.NextDouble(),
                    Less = rng.Next(3) == 0 ? 0.5f : 0f,
                });
            var goals = new List<AiGoalChoice.Goal>();
            for (int j = 0; j < goalCount; j++)
                goals.Add(new AiGoalChoice.Goal
                {
                    Allowed = rng.Next(5) > 0, YellowOwner = (Alliance)rng.Next(3),
                    Stack = rng.Next(2) == 0 ? new StackPiece[0] : new[] { StackPiece.Pin(colours[rng.Next(3)], colours[rng.Next(3)]) },
                });
            var toGoal = new float[count, goalCount];
            for (int i = 0; i < count; i++) for (int j = 0; j < goalCount; j++) toGoal[i, j] = 1f + 9f * (float)rng.NextDouble();

            var rate = new float[count, goalCount];
            for (int j = 0; j < goalCount; j++)
            {
                List<AiGoalChoice.Goal> only = goals.Select((g, k) => { g.Allowed &= k == j; return g; }).ToList();
                for (int i = 0; i < count; i++)
                    rate[i, j] = AiGoalChoice.Choose(pieces, only, toGoal, costs, Alliance.Blue, i, false, out AiGoalChoice.Choice c) ? c.Rate : 0f;
            }
            AiGoalChoice.List(pieces, goals, toGoal, costs, Alliance.Blue, -1, list);
            longest = Mathf.Max(longest, list.Count);
            for (int gone = -1; gone < count; gone++)
                for (int taken = -1; taken < goalCount; taken++)
                {
                    float best = 0f;
                    for (int i = 0; i < count; i++) for (int j = 0; j < goalCount; j++) if (i != gone && j != taken) best = Mathf.Max(best, rate[i, j]);
                    float listed = list.Where(c => c.Piece != gone && c.Goal != taken).Select(c => c.Rate).DefaultIfEmpty(0f).Max();
                    asked++;
                    if (Mathf.Abs(best - listed) > 1e-6f && wrong == "")
                        wrong = $"floor {n}, piece {gone} and goal {taken} taken: the list has {listed:F4}, the best left is {best:F4}";
                }
        }
        checks.That(wrong == "", $"goal list: whatever a teammate takes, the best way left is on it ({wrong})");
        table.Append($"\nGoal list: {asked} cases on 200 random floors, the longest list {longest}");
    }
}
