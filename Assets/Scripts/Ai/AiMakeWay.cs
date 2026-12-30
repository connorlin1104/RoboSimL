using UnityEngine;
using Footprint = AiBlockTask.Footprint;

// Getting out of the way of a robot driving at this one (slice 6c): when to, and which way.
//
// AiDriver asks it every physics step, for the one robot it is to make way for (MakeWayFor), and drives what it answers.
//   - IN THE WAY: that robot goes on as it is going, and within LookSeconds it would touch this one. Both where this one
//     stands and, already moving, where it will have got to. For ReactSeconds on end: a robot turning past is not coming.
//   - WHICH WAY: straight forwards or backwards, or, since it cannot slide sideways, turned on the spot first to go straight
//     across the other's path. The shortest that ends clear of that path, over no goal, wall or other robot. With none that
//     does, the one that is touched last. (A curve was tried: it only begins to turn after 0.4 s.)
//   - OUT OF THE WAY, it waits there until the other would be past where it stood, and then it is done.
//   - Not again for RestSeconds, and never longer than MostSeconds.
//
// Nothing here touches a robot: poses in, a throttle and a turn out.
public sealed class AiMakeWay
{
    public const float LookSeconds = 1.2f;       // how far ahead the other robot is taken to go on as it is going
    public const float ReactSeconds = 0.05f;
    public const float MostSeconds = 3f;
    public const float RestSeconds = 0.7f;
    public const float Clear = 0.4f;            // units between the two that count as past each other
    private const float WellClear = 1.1f;       // ...that it lets go of its sticks at
    private const float NotClear = 0.2f;        // ...and that it goes on again for, having done so
    public const float Coming = 2f;             // units/s: slower than this it is not coming
    private const float Pushes = 0.3f;          // of full stick, with the wheels hardly turning: pushing on something
    private const float PushSpeed = 6f;         // units/s it is taken to be about to go at full stick
    private const float PlanSeconds = 1.6f;     // how far ahead a way out is worked out
    private const float ClearSeconds = 2.5f;    // for how long the other could go on and still not touch it, once it is out of the way
    private const float Step = 0.05f;           // seconds between looks along it
    // How v3 answers its sticks, measured 12-29. It gets going fast, stops slowly, and turns late.
    private const float Accel = 40f;            // units/s^2 getting going
    private const float Turnabout = 20f;        // ...and while still rolling the other way
    private const float Brake = 20f;            // units/s^2 let go of its sticks
    private const float BrakeLag = 0.12f;       // seconds before it slows
    private const float StartLag = 0.05f;       // seconds before it moves
    private const float TurnLag = 0.1f;         // seconds before it turns
    private const float TurnAccel = 22f;        // rad/s^2, on the spot
    private const float TurnRate = 5.3f;        // rad/s
    private const float SetsOff = 0.8f;         // radians from the way it is to go at which it sets off
    public const float MostSpeed = 12f;         // units/s: faster, and it would only roll on further
    private const float TurnCosts = 1.5f;       // units turning first counts as further
    private const float Across = 0.94f;         // the cosine of 20 degrees: facing this near across the path it need not turn
    private const float SticksFor = 0.3f;       // seconds it keeps to a way, unless something is in it
    private const float LeavesBlocked = 1f;     // units it may go to get out of floor too near something to stand on
    private const float WorthGoing = 1.5f;      // units of floor there must be that way
    private const float SideCounts = 0.05f;     // seconds a unit to the side is worth, when it cannot get clear
    private const float Better = 0.05f;         // seconds longer untouched that make a way with no clear end worth going

    public struct Way
    {
        public float Throttle;          // 1 forwards, -1 backwards, 0 stay
        public Vector2 Along;           // the way it is to go over the floor, turning there first; zero: as it stands
        public bool Any => Throttle != 0f;
        public bool Same(Way other) => Throttle == other.Throttle && (Along - other.Along).sqrMagnitude < 0.1f;
        public override string ToString() => !Any ? "stay" : (Along == Vector2.zero ? "" : "turned, ") + (Throttle > 0f ? "forwards" : "backwards");
    }

    // This robot, and what it could drive into.
    public struct Me
    {
        public Footprint Body;
        public float Speed;                 // units/s along Body.Forward
        public float YawRate;               // rad/s, turning right above 0
        public AiPurePursuit.Drive Drive;
        public AiNavGrid Grid;              // null: no floor to mind
    }

    public bool Moving { get; private set; }    // out of the way, or waiting there for the other to pass
    public Way Going { get; private set; }
    // What to tell the drivetrain, -1 to 1: Throttle is of MostSpeed.
    public float Throttle { get; private set; }
    public float Turn { get; private set; }
    public int Times { get; private set; }      // how often it has made way

    private Way went;                           // Going, or the last it was before it let go of its sticks
    private Footprint stood;                    // where it was when it began
    private float comingSince = -1f, began, changed, restUntil = float.NegativeInfinity;

    // One physics step. True: drive Going instead of whatever it was doing. `others`: the rest of the robots, `count` of them.
    public bool Look(in Me me, Footprint other, Vector2 velocity, Footprint[] others, int count, float now)
    {
        if (!Moving)
        {
            if (now < restUntil || !InTheWay(me, other, velocity)) { comingSince = -1f; return false; }
            if (comingSince < 0f) comingSince = now;
            if (now - comingSince < ReactSeconds) return false;
            Way first = Choose(me, other, velocity, others, count, default);
            if (!first.Any) return false;
            Moving = true;
            Going = went = first;
            Times++;
            stood = me.Body;
            began = changed = now;
            Tell(me);
            return true;
        }
        if (now - began > MostSeconds) { End(now); return false; }
        // Let go of its sticks now, would it be clear by the time the other is there?
        if (Meets(me.Body, other, velocity, me.Grid, Going.Any ? ClearSeconds : LookSeconds, me.Body.Forward * me.Speed, Going.Any ? WellClear : NotClear, true))
        {
            Way next = Choose(me, other, velocity, others, count, went, now - changed >= SticksFor);
            if (!next.Same(went)) changed = now;
            Going = next;
            if (next.Any) went = next;
        }
        else if (Meets(stood, other, velocity, me.Grid, LookSeconds)) Going = default;
        else { End(now); return false; }
        Tell(me);
        return true;
    }

    private void Tell(in Me me)
    {
        Throttle = Turn = 0f;
        if (!Going.Any) return;
        float off = Going.Along == Vector2.zero ? 0f : Off(me.Body.Forward, Going);
        if (Mathf.Abs(off) <= SetsOff) Throttle = Going.Throttle;
        if (Going.Along == Vector2.zero) return;
        float rate = RateFor(off), full = Mathf.Max(me.Drive.pivotRate * me.Drive.topSpeed / Mathf.Max(me.Drive.halfTrack, 0.1f), 0.1f);
        Turn = Mathf.Clamp(rate / full + (rate - me.YawRate) * TurnGain, -1f, 1f);
    }
    private const float TurnGain = 0.2f;

    // How far it has to turn, in radians, right above 0, for its leading end to point along `way`.
    private static float Off(Vector2 forward, Way way) => -Vector2.SignedAngle(forward * way.Throttle, way.Along) * Mathf.Deg2Rad;

    // The rate to turn at with that far to go: one it can stop from.
    private static float RateFor(float off) => Mathf.Sign(off) * Mathf.Min(Mathf.Sqrt(2f * TurnAccel * Mathf.Abs(off)), TurnRate);

    // It is done, or may not any more.
    public void End(float now)
    {
        if (Moving) restUntil = now + RestSeconds;
        Moving = false;
        Going = default;
        Throttle = Turn = 0f;
        comingSince = -1f;
    }

    // --- The arithmetic (AiMakeWayValidation) --------------------------------------------------------

    // The way a robot is going: its speed over the floor, or, hardly moving, the way its sticks push it. `left` and `right`
    // are what its sides are told, of full speed.
    public static Vector2 GoingTo(Vector2 velocity, Vector2 forward, float left, float right)
    {
        if (velocity.magnitude >= Coming) return velocity;
        float told = (left + right) * 0.5f;
        return Mathf.Abs(told) >= Pushes ? forward * (told * PushSpeed) : Vector2.zero;
    }

    // The other robot would touch this one: where it stands, and also where it will have got to if it goes on.
    public static bool InTheWay(in Me me, Footprint other, Vector2 velocity) =>
        Meets(me.Body, other, velocity, me.Grid, LookSeconds) &&
        (Mathf.Abs(me.Speed) < Coming || Meets(me.Body, other, velocity, me.Grid, LookSeconds, me.Body.Forward * me.Speed));

    // Whether `other`, going on at `velocity`, comes within `clear` of `body` (itself moving at `moving`, or, `braking`, coming
    // to a stop from that) in `seconds`. One
    // moving past or away does not, however near. It goes no further than a goal or a wall lets it.
    public static bool Meets(Footprint body, Footprint other, Vector2 velocity, AiNavGrid grid, float seconds, Vector2 moving = default, float clear = Clear,
                             bool braking = false)
    {
        if (velocity.magnitude < Coming) return false;
        float gapNow = AiBlockTask.Gap(body, other), after = 0f;
        for (float t = Step; t <= seconds + 1e-4f; t += Step)
        {
            after = Reached(other, velocity, grid, t, after);
            Footprint then = body, there = other;
            then.Middle += braking ? moving.normalized * RollsOn(moving.magnitude, t) : moving * t;
            there.Middle += velocity * after;
            float gap = AiBlockTask.Gap(then, there);
            if (gap < clear && gap < gapNow - Closer) return true;
        }
        return false;
    }
    private const float Closer = 0.05f;

    // How many of `t` seconds the robot gets to go on for before its leading end meets something fixed; `before` is the
    // answer a step ago.
    private static float Reached(Footprint body, Vector2 velocity, AiNavGrid grid, float t, float before)
    {
        if (before < t - Step - 1e-3f) return before;       // stopped already
        if (grid == null) return t;
        Vector2 lead = body.Middle + velocity * t + velocity.normalized * Reach(body, velocity.normalized);
        grid.CellAt(lead, out int x, out int z);
        return !grid.InGrid(x, z) || grid.IsSolid(x, z) ? before : t;
    }

    // From a footprint's middle to its edge along `way`.
    private static float Reach(Footprint body, Vector2 way)
    {
        float along = Vector2.Dot(way, body.Forward), across = Mathf.Abs(Vector2.Dot(way, new Vector2(body.Forward.y, -body.Forward.x)));
        float end = along >= 0f ? body.Ahead : body.Behind;
        return Mathf.Min(Mathf.Abs(along) > 1e-3f ? end / Mathf.Abs(along) : float.PositiveInfinity, across > 1e-3f ? body.Side / across : float.PositiveInfinity);
    }

    // Where a robot going at `speed` ends up, let go of its sticks.
    private static Footprint Stopped(Footprint body, float speed)
    {
        body.Middle += body.Forward * (Mathf.Sign(speed) * RollsOn(Mathf.Abs(speed), float.PositiveInfinity));
        return body;
    }

    // How far that is, `t` seconds on.
    private static float RollsOn(float speed, float t)
    {
        float slowing = Mathf.Clamp(t - BrakeLag, 0f, speed / Brake);
        return speed * (Mathf.Min(t, BrakeLag) + slowing) - Brake * slowing * slowing * 0.5f;
    }

    // The way to go. `now`: the one it is on, which it leaves only when that is shut, or (`mayChange`) when another ends
    // clear of the other's path and it does not. Changing its mind costs more than a way a little longer.
    public static Way Choose(in Me me, Footprint other, Vector2 velocity, Footprint[] others, int count, Way now, bool mayChange = true)
    {
        bool kept = false;
        Try(me, default, other, velocity, others, count, out _, out float staying);
        Way best = default, last = default;
        float least = float.PositiveInfinity, most = staying + Better;
        Vector2 across = new Vector2(-velocity.y, velocity.x).normalized;
        bool side = Mathf.Abs(Vector2.Dot(me.Body.Forward, across)) >= Across;
        for (int i = -1; i < 4; i++)
        {
            // The one it is on first, then straight, then across the path to either side, whichever end is nearer it.
            Way way = i < 0 ? now : i < 2 ? new Way { Throttle = i == 0 ? 1f : -1f } : new Way { Along = i == 2 ? across : -across };
            if (i >= 2) way.Throttle = Vector2.Dot(me.Body.Forward, way.Along) >= 0f ? 1f : -1f;
            if (i < 0 ? !now.Any : way.Same(now) || i >= 2 && side) continue;
            Try(me, way, other, velocity, others, count, out float goes, out float lasts);
            if (i < 0 && !float.IsNegativeInfinity(lasts))
            {
                if (!mayChange || !float.IsInfinity(goes)) return now;
                kept = true;
            }
            float costs = goes + (way.Along != Vector2.zero ? TurnCosts : 0f);
            if (costs < least) { least = costs; best = way; }
            if (lasts > most) { most = lasts; last = way; }
        }
        return best.Any ? best : kept ? now : last;
    }

    // Going `way`: how many units until it could stop, out of the other's path (infinity: never, or it would be touched on
    // the way), and how long until it is touched, in seconds (PlanSeconds: not at all; minus infinity: it cannot go that way).
    private static void Try(in Me me, Way way, Footprint other, Vector2 velocity, Footprint[] others, int count, out float goes, out float lasts)
    {
        goes = float.PositiveInfinity;
        lasts = PlanSeconds;
        Footprint body = me.Body;
        float speed = me.Speed, yawRate = me.YawRate, gone = 0f, after = 0f, gapNow = AiBlockTask.Gap(body, other);
        float top = Mathf.Min(me.Drive.topSpeed, MostSpeed);
        bool startsBlocked = Blocked(me.Grid, body, way.Throttle), shut = false;
        for (float t = Step; t <= PlanSeconds; t += Step)
        {
            Footprint was = body;
            float off = way.Along == Vector2.zero ? 0f : Off(body.Forward, way);
            float toward = Mathf.Abs(off) <= SetsOff ? way.Throttle * top : 0f;
            float pull = toward == 0f ? Brake : speed * way.Throttle < -0.1f ? Turnabout : Accel;
            if (!shut && t > StartLag) speed = Mathf.MoveTowards(speed, toward, pull * Step);
            if (way.Along != Vector2.zero && t > TurnLag) yawRate = Mathf.MoveTowards(yawRate, RateFor(off), TurnAccel * Step);
            else if (way.Along == Vector2.zero) yawRate = 0f;
            if (!shut)
            {
                body.Forward = Turned(body.Forward, yawRate * Step);
                body.Middle += body.Forward * (speed * Step);
                gone += Mathf.Abs(speed) * Step;
                Footprint stops = Stopped(body, speed);
                shut = Blocked(me.Grid, stops, way.Throttle) && !(startsBlocked && gone <= LeavesBlocked);
                for (int i = 0; i < count && !shut; i++)
                {
                    float to = AiBlockTask.Gap(stops, others[i]);
                    shut = to < Clear && to < AiBlockTask.Gap(me.Body, others[i]) - Closer;
                }
                if (shut)
                {
                    // No further that way: it stands there. Not far enough to be worth going: not that way at all.
                    if (gone < WorthGoing) { lasts = float.NegativeInfinity; return; }
                    body = was;
                    speed = 0f;
                }
            }
            after = Reached(other, velocity, me.Grid, t, after);
            Footprint there = other;
            there.Middle += velocity * after;
            float gap = AiBlockTask.Gap(body, there);

            // From nearly touching it is brushed whichever way it goes: then only getting clear counts.
            if (gap < 0f && gapNow >= Clear && gap < gapNow - Closer)
            {
                // It would be run into on the way. The further to the side of the other's middle by then, the less squarely.
                lasts = t + SideCounts * Mathf.Abs(Vector2.Dot(body.Middle - there.Middle, new Vector2(-velocity.y, velocity.x).normalized));
                return;
            }
            // Out of the path from here on, and it can stop: far enough.
            if (way.Any && (shut || Mathf.Sign(speed) == way.Throttle && toward != 0f) && !Meets(body, there, velocity, me.Grid, ClearSeconds, body.Forward * speed, Clear, true))
            {
                goes = gone + (shut ? 0f : RollsOn(Mathf.Abs(speed), float.PositiveInfinity));
                return;
            }
        }
    }

    // Its middle, or the end it goes with, too near a goal or a wall.
    private static bool Blocked(AiNavGrid grid, Footprint body, float throttle)
    {
        if (grid == null) return false;
        float end = Mathf.Max((throttle > 0f ? body.Ahead : body.Behind) - body.Side, 0f);
        return grid.IsBlocked(body.Middle) || grid.IsBlocked(body.Middle + body.Forward * (Mathf.Sign(throttle) * end));
    }

    // Turned to the right by `radians` above 0.
    private static Vector2 Turned(Vector2 way, float radians)
    {
        float c = Mathf.Cos(radians), s = -Mathf.Sin(radians);
        return new Vector2(way.x * c - way.y * s, way.x * s + way.y * c);
    }
}
