using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using Job = AiAssignment.Job;
using Kind = AiPlayerGuess.Kind;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using Seen = AiPlayerGuess.Seen;

// What the player's robot is going for (AiPlayerGuess, slice 6a).
//
// EDIT MODE (RunBatchValidate): the arithmetic on made-up floors. The thing driven at is likeliest, also round a wall;
// two alike are not told apart; a kind with many things in it does not outvote one with few; what it holds rules kinds out.
// A REAL PLAY SESSION (RunBatch): the guess watches the three AI robots of a 2v2, whose real jobs are known, as it will
// watch the player, and is held against them.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPlayerGuessValidation.RunBatchValidate -quit
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPlayerGuessValidation.RunBatch [-aiPlayOut <file>]
//   Unity ... -executeMethod AiPlayerGuessValidation.RunBatchTrips [-aiSeed <n>] [-aiDirect]
//         the three driven by the test, on trips it picks: right across the field, some by a detour, some changing
//         their mind on the way, as a person does; one robot holding nothing, one a piece, one two.
//         -aiDirect: straight through loose pieces, not round them
//         [-aiNudge <seconds>]   blue starts playing this much later: another match
//         [-aiNoClock]           the match timer off: more pieces fetched, fewer Toggles
[InitializeOnLoad]
public static class AiPlayerGuessValidation
{
    private const string Name = "AiPlayerGuessSessionValidation";
    private const float PlaySeconds = 60f;

    // ---- Edit mode: the arithmetic ---------------------------------------------------------------

    private const string Title = "Validate AI Player Guess";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Player Guess", false, 68)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    // A thing as a robot sees it that drove `path` over `grid`, its last leg the last second and all of it the long window.
    private static Seen See(AiNavGrid grid, Kind kind, Vector2 at, Vector2[] path, string name = null)
    {
        var flood = new float[grid.Width * grid.Height];
        float From(Vector2 p) { grid.Flood(p, flood); return grid.CostTo(flood, at); }
        Vector2 me = path[^1], leg = me - path[^2], to = at - me;
        object thing = name ?? $"{kind} {at}";
        return new Seen
        {
            Kind = kind, At = at, Now = From(me), ThenShort = From(path[^2]), ThenLong = From(path[0]), Away = to.magnitude,
            Facing = Mathf.Abs(Vector2.Dot(to.normalized, leg.normalized)), Toward = Vector2.Dot(to.normalized, leg.normalized),
            Job = kind switch { Kind.Goal => new Job { Goal = thing }, Kind.Piece => new Job { Piece = thing }, Kind.Toggle => new Job { Toggle = thing }, _ => new Job { Loader = thing } },
        };
    }

    private static float[] Chances(AiNavGrid grid, Vector2[] path, int held, params Seen[] seen)
    {
        var flood = new float[grid.Width * grid.Height];
        float Driven(Vector2 from) { grid.Flood(from, flood); return grid.CostTo(flood, path[^1]); }
        var into = new List<float>();
        AiPlayerGuess.Weigh(seen, Driven(path[^2]), Driven(path[0]), held, into);
        return into.ToArray();
    }

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        static Vector2 V(float x, float y) => new Vector2(x, y);
        static string Say(float[] c) => string.Join(", ", c.Select(x => x.ToString("F2")));

        for (int held = 0; held <= 3; held++)
            checks.That(AiPlayerGuess.MayBeAfter(Kind.Goal, held) == held > 0 && AiPlayerGuess.MayBeAfter(Kind.Toggle, held) &&
                        AiPlayerGuess.MayBeAfter(Kind.Piece, held) == held < 2 && AiPlayerGuess.MayBeAfter(Kind.Loader, held) == held < 2,
                $"holding {held}: goals only with a piece, pieces and loaders only with room, Toggles always");
        checks.That(AiPlayerGuess.Detour(9f, 20f, 11f) == 0f && Mathf.Approximately(AiPlayerGuess.Detour(9f, 11f, 20f), 1.8f) &&
                    AiPlayerGuess.Detour(9f, 20f, 10f) == 0f && AiPlayerGuess.Detour(0f, 5f, 5f) == 0f,
            "out of the way: none straight there, twice the drive straight away from it, none standing still, never below 0");

        var open = new AiNavGrid(V(-30f, -30f), V(30f, 30f), 0.5f);
        Vector2[] east = { V(-15f, 0f), V(-5f, 0f), V(0f, 0f) };
        Seen A(Kind k, Vector2[] path, float x, float y) => See(open, k, V(x, y), path);

        float[] c = Chances(open, east, 1, A(Kind.Goal, east, 12f, 0f), A(Kind.Goal, east, 0f, 12f), A(Kind.Goal, east, -12f, 0f));
        table.Append($"\nDriving at one goal, another square to it, another behind: {Say(c)}");
        checks.That(c[0] > 0.6f && c[0] > 2f * c[1] && c[1] > c[2] && Mathf.Abs(c.Sum() - 1f) < 1e-4f, $"the goal it drives at is the likeliest, the one behind the least, 1 in all ({Say(c)})");
        c = Chances(open, east, 1, A(Kind.Goal, east, 12f, 3f), A(Kind.Goal, east, 12f, -3f));
        checks.That(Mathf.Abs(c[0] - c[1]) < 0.05f && c.Max() < AiPlayerGuess.Sure + 0.05f, $"between two goals either side of its way it is not sure ({Say(c)})");
        c = Chances(open, east, 1, A(Kind.Goal, east, 9f, 0f), A(Kind.Goal, east, 22f, 0f));
        checks.That(c[0] > c[1], $"of two on its way the nearer is likelier ({Say(c)})");

        // Round the end of a wall: the goal is beyond it, and the way there leads straight at a Toggle off to the side.
        var walled = new AiNavGrid(V(-30f, -30f), V(30f, 30f), 0.5f);
        for (int z = 0; z < walled.Height; z++)
            for (int x = 0; x < walled.Width; x++)
                if (Mathf.Abs(walled.CellCentre(x, z).y) < 0.5f && walled.CellCentre(x, z).x < 10f) walled.SetSolid(x, z, true);
        walled.Inflate(0f);
        Vector2[] round = { V(-12f, -3f), V(-2f, -3f), V(4f, -3f) };
        Vector2 beyond = V(-2f, 6f), behindTheWay = V(4f, -22f);
        float[] with = Chances(walled, round, 1, See(walled, Kind.Goal, beyond, round), See(walled, Kind.Goal, behindTheWay, round));
        float[] without = Chances(open, round, 1, See(open, Kind.Goal, beyond, round), See(open, Kind.Goal, behindTheWay, round));
        table.Append($"\nTo a goal beyond a wall, and another: {Say(with)}; the same drive with no wall {Say(without)}");
        checks.That(with[0] > with[1] && with[0] > without[0] + 0.05f, $"driving away from a goal to get round a wall to it: likelier than with no wall there ({with[0]:F2}, {without[0]:F2})");

        // Forty pieces and one Toggle, all as far and as much on its way.
        Seen[] many = Enumerable.Range(0, 40).Select(i => See(open, Kind.Piece, V(12f, 0f), east, "piece " + i)).Append(See(open, Kind.Toggle, V(12f, 0f), east)).ToArray();
        c = Chances(open, east, 0, many);
        checks.That(Mathf.Abs(c[40] - 0.5f) < 0.01f && Mathf.Abs(c.Take(40).Sum() - 0.5f) < 0.01f, $"40 pieces and a Toggle, all alike: the Toggle has half ({c[40]:F2})");

        // Stood at a goal, tail to it, with a Toggle as near at its side.
        Vector2[] still = { V(0f, 0f), V(0f, 0f), V(0f, 0f) };
        Seen Stood(Kind k, Vector2 at, float facing) { Seen s = See(open, k, at, still); s.Facing = facing; s.Toward = 1f; return s; }
        c = Chances(open, still, 1, Stood(Kind.Goal, V(-5f, 0f), 1f), Stood(Kind.Toggle, V(0f, 5f), 0f));
        checks.That(c[0] > 0.8f, $"stood with its tail to a goal and its side to a Toggle, it is at the goal ({Say(c)})");

        checks.That(AiPlayerGuess.Leads(0.5f, 0.45f) && AiPlayerGuess.Leads(0.35f, 0.15f) && !AiPlayerGuess.Leads(0.35f, 0.2f) && !AiPlayerGuess.Leads(0.25f, 0.05f),
            "one thing leads at half, or from 0.3 with twice the next; not at 0.25 whatever the next has");

        // Working a Toggle: near it, its front or back to it.
        Seen By(Kind k, float away, float facing) => new Seen { Kind = k, Away = away, Facing = facing };
        checks.That(AiPlayerGuess.WorksAt(By(Kind.Toggle, 6f, 0.95f)) && !AiPlayerGuess.WorksAt(By(Kind.Toggle, 6f, 0.7f)) &&
                    !AiPlayerGuess.WorksAt(By(Kind.Toggle, 8f, 1f)) && !AiPlayerGuess.WorksAt(By(Kind.Goal, 5f, 1f)),
            "at a Toggle and square to it, it is working it; not side on, not 8 units off, and not at a goal");

        // What it cannot be after.
        Seen shut = A(Kind.Goal, east, 12f, 0f);
        shut.Now = float.PositiveInfinity;
        c = Chances(open, east, 2, A(Kind.Piece, east, 5f, 0f), A(Kind.Loader, east, 6f, 0f), shut, A(Kind.Toggle, east, -20f, 0f));
        checks.That(c[0] == 0f && c[1] == 0f && c[2] == 0f && Mathf.Approximately(c[3], 1f), $"its hands full: no piece, no loader, no goal it cannot get to ({Say(c)})");
        Seen cutOff = A(Kind.Toggle, east, 8f, 0f);
        cutOff.Now = cutOff.ThenShort = cutOff.ThenLong = float.PositiveInfinity;
        c = Chances(open, east, 1, cutOff, A(Kind.Toggle, east, 12f, 0f), A(Kind.Goal, east, 12f, 0f));
        checks.That(c[0] == 0f && Mathf.Abs(c[1] - 0.5f) < 0.01f, $"a Toggle there is no way to changes nothing for the others ({Say(c)})");
        c = Chances(open, east, 0, A(Kind.Goal, east, 12f, 0f));
        checks.That(c.Length == 1 && c[0] == 0f, "nothing it can be after: no chance, and no error");
        return checks.Report(Title, table.ToString());
    }

    // ---- Play ------------------------------------------------------------------------------------

    private const string TripsName = "AiPlayerGuessTripsValidation";

    static AiPlayerGuessValidation()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 2700);
        Register(TripsName, TripsSession, () => RestoreSelectedModel(TripsName), 2700);
    }

    public static void RunBatchTrips()
    {
        RequireBatchMode(TripsName);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(TripsName, AddTestAiRobot.AiPrefabPath);
        Begin(TripsName, preload: false);
    }

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true);
    }

    private static string Arg(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private sealed class Watched
    {
        public string Name;
        public AiChooser Chooser;
        public AiPlayerGuess Guess;
        public AiRobotBody Body;
        public int Looks;
        public int Right, Wrong, None, NoJob, WrongNoJob, BadSum;
        public float ChanceOfTruth, EvenChance;
    }

    // The one thing it is really going for now: the goal for what it holds, or what it is fetching. Null: neither.
    private static object Truth(Job job, int held) =>
        job.Toggle ?? job.Loader ?? (held > 0 ? job.Goal : job.Piece as Rigidbody is Rigidbody p && !IsOnAGoal(p) ? p : null);

    private static bool IsOnAGoal(Rigidbody piece) => Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).Any(g => g.IsSeated(piece));

    // Counts a look: what it is really after (null: nothing) against the guess.
    private static void Count(Watched w, object truth)
    {
        w.Looks = w.Guess.Looks;
        if (truth == null) { w.NoJob++; if (w.Guess.Job.Any) w.WrongNoJob++; return; }
        if (!w.Guess.Job.Any) w.None++;
        else if (w.Guess.Job.Uses(truth)) w.Right++;
        else w.Wrong++;
        w.ChanceOfTruth += w.Guess.ChanceOf(truth);
        w.EvenChance += 1f / Mathf.Max(w.Guess.Things.Count(t => AiPlayerGuess.MayBeAfter(t.Kind, w.Guess.Held)), 1);
        if (Mathf.Abs(w.Guess.Chances.Sum() - 1f) > 1e-3f && w.Guess.Chances.Any(c => c > 0f)) w.BadSum++;
    }

    private static object Thing(Job job) => job.Goal ?? job.Piece ?? job.Toggle ?? job.Loader;

    private const float SureRight = AiPlayerGuess.Sure;     // of its sure guesses, at least: 0.62 to 0.88 in six runs, 12-29
    private const float BetterThanEven = 2.5f;    // times the chance it would give the real thing knowing nothing
    private static void Report(List<Watched> watched)
    {
        foreach (Watched w in watched)
            Note($"{w.Name}, holding {w.Guess.Held}: sure and right {w.Right}, sure and wrong {w.Wrong}, not sure {w.None}; after nothing at {w.NoJob} looks, a guess at " +
                 $"{w.WrongNoJob}; the real thing's chance {w.ChanceOfTruth / Mathf.Max(w.Right + w.Wrong + w.None, 1):F2}, knowing nothing " +
                 $"{w.EvenChance / Mathf.Max(w.Right + w.Wrong + w.None, 1):F2}; longest look {w.Guess.LongestLookMs:F1} ms");
        int right = watched.Sum(w => w.Right), wrong = watched.Sum(w => w.Wrong), none = watched.Sum(w => w.None);
        Claim(right > 0 && right >= SureRight * (right + wrong), $"sure of one thing at {right + wrong} of {right + wrong + none} looks, and right at {right} of them");
        float chance = watched.Sum(w => w.ChanceOfTruth), even = watched.Sum(w => w.EvenChance);
        Claim(chance >= BetterThanEven * even, $"the real thing is given {chance / Mathf.Max(even, 1e-6f):F1} times the chance of knowing nothing (at least {BetterThanEven})");
        Claim(watched.All(w => w.BadSum == 0), "the chances add up to 1 at every look, or are all 0");
    }

    // Where a robot going to a thing ends up: standing back from it, or in a loader's zone.
    private static float StandsOff(Kind kind) => kind switch { Kind.Goal => 5f, Kind.Toggle => 5.5f, Kind.Piece => 2f, _ => 0f };

    private sealed class Trip
    {
        public Seen To;
        public Vector2 Via;
        public bool Detours, ToldTo;
        public float ChangesAt, Began, ThereAt = -1f;
    }

    private static IEnumerator TripsSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] ais = Object.FindObjectsByType<AiChooser>(FindObjectsSortMode.None).OrderBy(c => c.name).ToArray();
        FieldLayout.TryBuild(out FieldLayout layout);
        Claim(ais.Length == 3 && layout != null, $"three AI robots on a field ({ais.Length})");
        if (ais.Length != 3) yield break;
        var rng = new System.Random(Arg("-aiSeed") is string n ? int.Parse(n) : 1);
        foreach (AiChooser c in ais) c.Stop();
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-aiDirect") >= 0) foreach (AiChooser c in ais) c.GetComponent<AiDriver>().pieceCost = 0f;
        List<Rigidbody> pins = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(b => GamePiece.IsPiece(b.gameObject) && b.name.StartsWith("Pin") && IntakePull.CarrierOf(b) == null).OrderBy(b => b.name).ToList();
        for (int i = 0; i < 3; i++)
            for (int k = 0; k < i; k++)
            {
                AiScore.ScoringIntake(ais[i].gameObject).TryCapture(pins[0]);
                pins.RemoveAt(0);
            }
        foreach (object _ in Hold(1f)) yield return null;
        var watched = ais.Select((c, i) => new Watched
        {
            Name = $"{RobotAlliance.Of(c)} {i}", Chooser = c, Body = AiRobotBody.Of(c.GetComponentInParent<RobotAlliance>(true)),
            Guess = new AiPlayerGuess(c.GetComponentInParent<RobotAlliance>(true), c.GetComponent<AiDriver>().FieldGrid(), layout),
        }).ToList();
        foreach (Watched w in watched) w.Guess.Look(Time.time);
        Claim(watched.Select((w, i) => w.Guess.Held == i).All(x => x), $"holding 0, 1 and 2 pieces ({string.Join(", ", watched.Select(w => w.Guess.Held))})");

        Doing = "driving";
        var trips = new Trip[3];
        int made = 0;
        float started = Time.time;
        Trip Pick(Watched w)
        {
            var on = new List<Seen>();
            on.AddRange(w.Guess.Things);
            // Nearer things oftener; pieces are many, so as a kind no oftener than the rest.
            List<Seen> may = on.Where(x => AiPlayerGuess.MayBeAfter(x.Kind, w.Guess.Held) && (x.At - w.Body.Middle).magnitude > 9f && !float.IsInfinity(x.Now)).ToList();
            List<Kind> kinds = may.Select(x => x.Kind).Distinct().ToList();
            Kind kind = kinds[rng.Next(kinds.Count)];
            may = may.Where(x => x.Kind == kind).OrderBy(x => x.Now).ToList();
            Seen to = may[Mathf.Min((int)(may.Count * rng.NextDouble() * rng.NextDouble()), may.Count - 1)];
            Vector2 mid = (w.Body.Middle + to.At) * 0.5f, side = Vector2.Perpendicular(to.At - w.Body.Middle).normalized;
            made++;
            return new Trip
            {
                To = to, Began = Time.time, Detours = rng.Next(3) == 0, Via = mid + side * (rng.Next(2) == 0 ? 5f : -5f),
                ChangesAt = rng.Next(5) == 0 ? Time.time + 1.5f : float.PositiveInfinity,
            };
        }
        EachStep(() =>
        {
            for (int i = 0; i < 3; i++)
            {
                Watched w = watched[i];
                AiDriver driver = w.Chooser.GetComponent<AiDriver>();
                Trip t = trips[i];
                bool there = t != null && t.ToldTo && !t.Detours && driver.State != AiDriver.DriveState.Driving;
                if (there && t.ThereAt < 0f) t.ThereAt = Time.time;
                if (t == null || (there && Time.time - t.ThereAt > 1f) || Time.time > t.ChangesAt || Time.time - t.Began > 15f) t = trips[i] = Pick(w);
                if (t.Detours && (driver.Position - t.Via).magnitude < 3f) { t.Detours = false; t.ToldTo = false; }
                if (t.Detours && t.ToldTo && driver.State != AiDriver.DriveState.Driving) { t.Detours = false; t.ToldTo = false; }
                if (!t.ToldTo)
                {
                    t.ToldTo = true;
                    Vector2 to = t.Detours ? t.Via : t.To.At;
                    driver.DriveTo(new Vector3(to.x, 0f, to.y), t.Detours ? 0f : StandsOff(t.To.Kind));
                }
                w.Guess.Look(Time.time);
                if (w.Guess.Looks != w.Looks) Count(w, Thing(t.To.Job));
            }
        });
        while (Time.time - started < PlaySeconds) yield return null;
        StopEachStep();
        Report(watched);
        foreach (Watched w in watched) w.Chooser.GetComponent<AiDriver>().Stop();
        EachStep(() => { foreach (Watched w in watched) w.Guess.Look(Time.time); });
        foreach (object _ in Hold(AiPlayerGuess.ParkedAfter + 3f)) yield return null;
        StopEachStep();
        Claim(watched.All(w => w.ChanceOfTruth > 0f && w.Guess.Chance == 0f && !w.Guess.Job.Any && w.Guess.What == ""),
            $"parked, each is after nothing ({string.Join(", ", watched.Select(w => w.Guess.Chance.ToString("F2")))})");
        Claim(made >= 9, $"{made} trips");
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] ais = Object.FindObjectsByType<AiChooser>(FindObjectsSortMode.None).OrderBy(c => c.name).ToArray();
        Claim(ais.Length == 3 && FieldLayout.TryBuild(out _), $"three AI robots on a field ({ais.Length})");
        if (ais.Length != 3) yield break;
        FieldLayout.TryBuild(out FieldLayout layout);
        var watched = ais.Select((c, i) => new Watched
        {
            Name = $"{RobotAlliance.Of(c)} {i}", Chooser = c, Body = AiRobotBody.Of(c.GetComponentInParent<RobotAlliance>(true)),
            Guess = new AiPlayerGuess(c.GetComponentInParent<RobotAlliance>(true), c.GetComponent<AiDriver>().FieldGrid(), layout),
        }).ToList();

        float nudge = Arg("-aiNudge") is string n ? float.Parse(n, CultureInfo.InvariantCulture) : 0f;
        if (nudge > 0f)
        {
            foreach (AiChooser c in ais) if (RobotAlliance.Of(c) == Alliance.Blue) c.Stop();
            foreach (object _ in Hold(nudge)) yield return null;
            foreach (AiChooser c in ais) if (RobotAlliance.Of(c) == Alliance.Blue) c.Begin();
        }
        Doing = "playing";
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "-aiNoClock") < 0) Object.FindAnyObjectByType<MatchClock>()?.StartMatch(PlaySeconds + 40f);
        float started = Time.time;
        EachStep(() =>
        {
            foreach (Watched w in watched)
            {
                w.Guess.Look(Time.time);
                if (w.Guess.Looks != w.Looks) Count(w, Truth(w.Chooser.Job, w.Guess.Held));
            }
        });
        while (Time.time - started < PlaySeconds) yield return null;
        StopEachStep();
        Report(watched);
    }
}
