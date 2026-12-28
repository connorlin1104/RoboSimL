using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the lite field: nothing holds a blocker for good as it closes in on its opponent
// (slice 4e of Docs/Autonomous-Opponents.md, AiBlockTask). Each way it was caught, set up on purpose. Blue is the
// blocker; red, a second AI robot, stands parked. Every loose piece is taken off, but the ones a case puts down.
//
//   1. Just off its turning point: it turns to red once, and does not shake (following).
//   2. A pin that will not budge in its way, following: it gets free, goes round and pushes red.
//   3. The same, blocking: it gets to its guard spot.
//   4. A goal between it and the front of red: it goes round. It gets there with AiBlockTask.RoundSlack at 0 too: that
//      shake was only ever caught on the full field (AiFollowSessionValidation, 12-28).
//   5. Corner to corner with red, rounding it: it gets off and comes round.
//   6. From behind red: it goes round to the front, and does not shove red on the way.
// CONTROLS: 2, 3 and 5 with AiBlockTask.heldSeconds 0 never get there.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiBlockHeldSessionValidation.RunBatch [-aiPlayOut <file>]
//   -heldParts 1,4 runs only the parts named.
//
// Exit code 0 only if every claim held. Sets the selected robot for the session and puts it back. The field scene is
// opened and never saved.
[InitializeOnLoad]
public static class AiBlockHeldSessionValidation
{
    private const string Name = "AiBlockHeldSessionValidation";
    private const string RedHost = "AiBlockHeldSession Red";

    private static readonly Vector2 Open = new Vector2(-11f, -4f);   // red here is nearest the central goal, open floor round it
    private const float TurnsWithin = 4f;       // seconds from just off the turning point to pushing
    private const float GetsThere = 16f;        // seconds to push red, or be on the guard spot, whatever is in the way
    private const float RoundWithin = 6f;       // ...and to touch it from behind a goal: 4.4 at most in 54 starts
    private const float Unmoved = 0.2f;         // units red may be moved, and not have been driven into
    private const float OffWithin = 10f;        // ...and from corner to corner: left alone, it grinds past in about 13
    private const float Rest = 1.5f;
    private const float PostAt = 3.6f, PostFrom = 6.9f;     // units from where it is going to the pin in its way, and to it

    static AiBlockHeldSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 900);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, RedHost, new Vector2(5f, 1f));
        Begin(Name);
    }

    private static BlockPlay.Bot blue, red;
    private static AiBlockTask task;

    private sealed class Seen
    {
        public float Seconds = float.NaN;   // until it was there; NaN: never
        public float RedMoved;              // units red was moved before it was being pushed from in front
        public int Freed, Reversals;        // times it got itself free; times its turning went the other way
        public bool There => !float.IsNaN(Seconds);
        public override string ToString() => $"{(There ? $"there in {Seconds:F1} s" : "never there")}, turned back {Reversals} times, got free {Freed} times";
    }

    // Both put down, the task begun, and watched until `there` or `within`.
    private static IEnumerable Run(string label, Vector2 redAt, Vector2 redFacing, Vector2 blueAt, Vector2 blueFacing,
        bool follow, float within, Func<bool> there, Seen seen, float held = 2f)
    {
        Doing = label;
        task.Stop();
        blue.Driver.Stop();
        red.Driver.Stop();
        // Put down whole, a robot lets go of what it carries: one that does is left where it stands.
        IEnumerator redDown = (float.IsNaN(redAt.x) ? Hold(Rest) : AiFollowSessionValidation.PutDown(red, redAt, redFacing)).GetEnumerator();
        IEnumerator blueDown = AiFollowSessionValidation.PutDown(blue, blueAt, blueFacing).GetEnumerator();
        while (redDown.MoveNext() | blueDown.MoveNext()) yield return null;
        task.followOnPurpose = follow;
        task.heldSeconds = held;
        task.Begin();
        Vector2 redFrom = red.Position;
        bool pushing = false;
        float way = 0f, t0 = Time.time, traced = float.NegativeInfinity;
        EachStep(() =>
        {
            pushing |= task.State == AiBlockTask.TaskState.Pushing;
            if (!pushing) seen.RedMoved = Mathf.Max(seen.RedMoved, (red.Position - redFrom).magnitude);
            float turn = blue.Driver.State == AiDriver.DriveState.Driving ? blue.Driver.LastCommand.turn : 0f;
            if (Mathf.Abs(turn) < 0.3f) return;
            if (way * turn < 0f) seen.Reversals++;
            way = Mathf.Sign(turn);
        });
        while (Time.time - t0 < within)
        {
            if (Time.time - t0 > 0.1f && there()) { seen.Seconds = Time.time - t0; break; }
            if (Time.time - traced >= 1f)
            {
                traced = Time.time;
                Note($"  {label} {Time.time - t0,4:F1} s: blue {Fmt(blue.Position)} facing {Fmt(blue.Forward)} {task.State} {blue.Driver.State}" +
                     $"{(blue.Driver.Reaching ? " reach" : blue.Driver.Swinging ? " swing" : "")} to ({blue.Driver.Destination.x:F2}, {blue.Driver.Destination.z:F2}), " +
                     $"spot {Fmt(task.Spot)}, red {Fmt(red.Position)}, goal {(task.Goal != null ? task.Goal.name : "none")}, touching {task.Touching}, freed {task.Freed}");
            }
            yield return null;
        }
        StopEachStep();
        seen.Freed = task.Freed;
        task.Stop();
        task.heldSeconds = 2f;
    }

    private static bool Pushing() => task.State == AiBlockTask.TaskState.Pushing && task.Touching;

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;   // a frame is 1/30 s of game however quick this machine is: quicker than real time
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        foreach (AiRobotSpawner s in Object.FindObjectsByType<AiRobotSpawner>(FindObjectsSortMode.None))
        {
            if (s.SpawnedRobot == null) continue;
            var bot = new BlockPlay.Bot(s.name, s.SpawnedRobot);
            if (s.name == RedHost) red = bot; else blue = bot;
        }
        task = blue?.Robot.GetComponent<AiBlockTask>();
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        GoalStack central = goals.FirstOrDefault(g => g.name == "GoalNeutralCentral"), north = goals.FirstOrDefault(g => g.name == "GoalNeutralNorth");
        Claim(blue != null && red != null && task != null && central != null && north != null, "a blue blocker, a red robot, the central and the north goal");
        if (blue == null || red == null || task == null || central == null || north == null) yield break;
        blue.Driver.BodyPoint(Vector3.zero);     // measures it: its reaches are 0 until then
        red.Driver.BodyPoint(Vector3.zero);
        RobotSpawner.TryGetFieldInterior(out _, out _, out float minZ, out _);
        Vector2 centralAt = Flat(FieldLayout.PositionOf(central)), northAt = Flat(FieldLayout.PositionOf(north));

        // Every loose piece off, but one pin to stand in the way and one for red to carry.
        var seated = new HashSet<Rigidbody>();
        var on = new List<Rigidbody>();
        foreach (GoalStack g in goals) { g.SeatedPieces(on); seated.UnionWith(on); }
        List<Rigidbody> loose = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => GamePiece.IsPiece(p.gameObject) && !seated.Contains(p) && IntakePull.CarrierOf(p) == null)
            .OrderBy(p => p.name, StringComparer.Ordinal).ToList();
        List<Rigidbody> pins = loose.Where(p => p.name.StartsWith("PinRedYellow", StringComparison.Ordinal)).Take(2).ToList();
        Claim(pins.Count == 2, $"two loose red and yellow pins ({pins.Count} of {loose.Count} loose pieces)");
        if (pins.Count < 2) yield break;
        foreach (Rigidbody p in loose) p.gameObject.SetActive(false);
        Rigidbody post = pins[0], carried = pins[1];

        // All of them, unless -heldParts names some.
        string[] args = Environment.GetCommandLineArgs();
        int named = Array.IndexOf(args, "-heldParts");
        string[] parts = named >= 0 && named + 1 < args.Length ? args[named + 1].Split(',') : null;
        bool Part(string n) => parts == null || parts.Contains(n);

        // --- 1. Just off its turning point -----------------------------------------------------------------
        // Where it turns: on the line from red to the goal, its nose clear of red and room for its corners besides.
        Vector2 line = (centralAt - Open).normalized;
        float reach = Mathf.Max(blue.Driver.FrontReach, blue.Driver.RearReach);
        float turnRoom = Mathf.Max(0f, Mathf.Sqrt(reach * reach + blue.Driver.HalfWidth * blue.Driver.HalfWidth) - blue.Driver.FrontReach - 0.2f) + 0.6f;
        float outBy = AiBlockTask.Extent(new AiBlockTask.Footprint
            { Middle = Open, Forward = Vector2.up, Ahead = red.Driver.FrontReach, Behind = red.Driver.RearReach, Side = red.Driver.HalfWidth }, line)
            + blue.Driver.FrontReach + 0.2f + turnRoom;
        Vector2 turnAt = Open + line * outBy;
        bool all = true;
        if (Part("1"))
        {
            var shakes = new List<string>();
            int worst = 0;
            // Where it shook, of 42 starts tried with no slack: which side of the point it is (from straight out, away
            // from red), and which way its nose is (from red).
            foreach ((float side, float nose) in new[] { (180f, 180f), (180f, 225f), (240f, 180f), (240f, 225f), (240f, 270f), (300f, 225f), (120f, 90f) })
            {
                var one = new Seen();
                foreach (object _ in Run($"turning, {side:F0} round, nose {nose:F0} off", Open, Vector2.up, turnAt + Rotate(line, side) * 0.58f, Rotate(-line, nose),
                             true, TurnsWithin, Pushing, one)) yield return null;
                worst = Mathf.Max(worst, one.Reversals);
                all &= one.There;
                shakes.Add($"{side:F0}/{nose:F0}: {one}");
            }
            Claim(all && worst <= 3, $"0.58 off its turning point, where it shook, it is pushing red within {TurnsWithin} s and turns back at most 3 times ({string.Join("; ", shakes)})");
        }

        // --- 2. A pin that will not budge, following ------------------------------------------------------
        if (Part("2"))
        {
            // Straight at its turning point from the side; the pin out where its corners clear it as it turns there.
            Vector2 across = Rotate(line, 90f), from = turnAt + across * PostFrom;
            Post(post, turnAt + across * PostAt, line);
            var pinned = new Seen();
            foreach (object _ in Run("a fixed pin, following", Open, Vector2.up, from, -across, true, GetsThere, Pushing, pinned)) yield return null;
            Claim(pinned.There && pinned.Freed > 0, $"following, a pin that will not budge in its way: it gets free, goes round, and pushes red ({pinned})");
            var stays = new Seen();
            foreach (object _ in Run("CONTROL a fixed pin, following", Open, Vector2.up, from, -across, true, GetsThere, Pushing, stays, 0f)) yield return null;
            Claim(!stays.There, $"CONTROL: never getting itself free, it stays there ({stays})");
            post.gameObject.SetActive(false);
        }

        // --- 4. A goal between it and the front of red ----------------------------------------------------
        if (Part("4"))
        {
            // Red side on to the wall straight behind the north goal, blue beyond the goal.
            var behind = new List<string>();
            all = true;
            var byWall = new Vector2(northAt.x, minZ + red.Driver.HalfWidth + 0.12f);
            // How far along the wall from the goal it is, how far out, and its nose.
            foreach ((float along, float out_, Vector2 nose) in new[]
                { (-4f, 3.8f, Vector2.down), (-2f, 3.8f, Vector2.down), (-2f, 4.8f, Vector2.right), (2f, 3.8f, Vector2.left), (2f, 4.8f, Vector2.down), (3f, 4.8f, Vector2.right) })
            {
                var one = new Seen();
                foreach (object _ in Run($"a goal between, {along:F0} along", byWall, Vector2.right, northAt + new Vector2(along, out_), nose, true, RoundWithin,
                             () => task.Touching, one)) yield return null;
                all &= one.There && one.Reversals <= 7;
                behind.Add($"{along:F0} along, {out_} out, nose {Fmt(nose)}: {one}");
            }
            Claim(all, $"red against the wall behind a goal, blue on the goal's other side: it gets to red within {RoundWithin} s, turning back at most 7 times ({string.Join("; ", behind)})");
        }

        // --- 6. From behind red --------------------------------------------------------------------------------
        if (Part("6"))
        {
            var past = new List<string>();
            all = true;
            var ahead = new Vector2(-5f, -5f);      // the north goal is the nearest, to its right
            foreach (float z in new[] { -1f, 1f })
            {
                var one = new Seen();
                foreach (object _ in Run($"from behind, {z:F0} aside", ahead, Vector2.up, ahead + new Vector2(-9.5f, z), Vector2.right, true, GetsThere, Pushing, one)) yield return null;
                all &= one.There && one.RedMoved < Unmoved;
                past.Add($"{z:F0} aside: {one}, red moved {one.RedMoved:F2}");
            }
            Claim(all, $"from behind red, it goes round to the front without moving red on the way, then pushes ({string.Join("; ", past)})");
        }

        // --- 5. Corner to corner ----------------------------------------------------------------------------
        if (Part("5"))
        {
            var cornerRed = new Vector2(-1.5f, -3.5f);
            var jam = new Seen();
            foreach (object _ in Run("corner to corner", cornerRed, new Vector2(-0.98f, 0.21f), cornerRed + new Vector2(-3.14f, 3.13f), new Vector2(0.99f, 0.12f),
                         true, OffWithin, Pushing, jam)) yield return null;
            Claim(jam.There, $"its corner on red's as it rounds it: it gets off, comes round and pushes ({jam})");
            var jammed = new Seen();
            foreach (object _ in Run("CONTROL corner to corner", cornerRed, new Vector2(-0.98f, 0.21f), cornerRed + new Vector2(-3.14f, 3.13f), new Vector2(0.99f, 0.12f),
                         true, OffWithin, Pushing, jammed, 0f)) yield return null;
            Claim(!jammed.There, $"CONTROL: never getting itself free, it stays there ({jammed})");
        }

        // --- 3. A pin that will not budge, blocking -------------------------------------------------------
        if (!Part("3")) yield break;
        Doing = "red takes a pin";
        // The north goal's own pin off, or red's would score nothing there and not be worth blocking.
        north.SeatedPieces(on);
        foreach (Rigidbody p in on) p.gameObject.SetActive(false);
        carried.gameObject.SetActive(true);
        bool got = false;
        foreach (object _ in AiFollowSessionValidation.PutDown(blue, new Vector2(8f, 3f), Vector2.up)) yield return null;
        foreach (object _ in AiFollowSessionValidation.PutDown(red, new Vector2(-10f, -6f), Vector2.right)) yield return null;
        foreach (object _ in BlockPlay.GiveAPin(red, carried, ok => got = ok)) yield return null;
        Claim(got, $"red carries a pin, so there is something to block (pickup {red.Picker.State} {red.Picker.Why}; red {Fmt(red.Position)} facing {Fmt(red.Forward)}, pin {carried.position}, active {carried.gameObject.activeSelf}, blue {Fmt(blue.Position)})");
        if (!got) yield break;
        foreach (object _ in BlockPlay.Place(red, new Vector2(-4.5f, -3.5f), Vector2.right)) yield return null;
        Vector2 scoreFrom = red.Position, stays3 = new Vector2(float.NaN, 0f);
        Vector2 guard = AiBlockTask.GuardSpot(northAt, scoreFrom, task.guardRadius), gone = (guard - scoreFrom).normalized;
        // Beside the line to red, so nothing but the pin is in the way.
        Vector2 beside = Rotate(gone, 90f);
        bool OnSpot() => task.Goal == north && (blue.Position - task.Spot).magnitude <= 1f && Vector2.Angle(blue.Forward, red.Position - blue.Position) <= 20f;
        Post(post, guard + beside * PostAt, gone);
        Vector2 start = guard + beside * PostFrom;
        // Nearer than routeWhenFarther it reaches straight in, so the whole of this run is made to.
        task.routeWhenFarther = PostFrom + 1f;
        var guards = new Seen();
        foreach (object _ in Run("a fixed pin, blocking", stays3, gone, start, -beside, false, GetsThere, OnSpot, guards)) yield return null;
        Claim(guards.There && guards.Freed > 0, $"blocking, a pin that will not budge on its way: it gets free, goes round, and stands on its guard spot ({guards}; {task.Log[^1]})");
        var guardStays = new Seen();
        foreach (object _ in Run("CONTROL a fixed pin, blocking", stays3, gone, start, -beside, false, GetsThere, OnSpot, guardStays, 0f)) yield return null;
        Claim(!guardStays.There, $"CONTROL: never getting itself free, it stays there ({guardStays})");
    }

    // `pin` on the floor at `at`, lying along `along`, and going nowhere: what a pin wedged against a goal is.
    private static void Post(Rigidbody pin, Vector2 at, Vector2 along)
    {
        pin.gameObject.SetActive(true);
        pin.isKinematic = false;
        BlockPlay.Lay(pin, at, along);
        pin.isKinematic = true;
    }

    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float c = Mathf.Cos(degrees * Mathf.Deg2Rad), s = Mathf.Sin(degrees * Mathf.Deg2Rad);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}
