using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the lite field: an AI robot keeps clear of other robots (slice 4d of
// Docs/Autonomous-Opponents.md, AiDriver). Blue is the AI under test. Red, a second AI robot, is the other one: parked,
// driven by this file as a player drives (straight through the drivetrain, its own driver idle), or on a route too.
//
//   1. Parked across the lane: blue goes round, touches nothing, gets there.
//   2. Put down on the route after blue has planned it: blue plans again, and the same.
//   3. Crossing the lane as blue comes: they do not touch.
//   4. Head-on, each sent to where the other started: one gives way, they do not touch, both get there.
//   5. Parked where blue is sent: blue stops short, says Stuck, and red is not touched.
//   6. In the way of a Reach (no route): blue stops short of it.
//   7. MeantToTouch: the same Reach drives into it. What a block needs.
//   8. Parked beside a goal: blue still scores on it.
//   9. Backing out of a place blue waits for: blue makes room at once.
//  10. Turning on the spot beside red: blue stops before a corner touches.
//  11. Boxed in, unable to turn clear of red or to back off: blue still gets away.
//  12. Round a bend beside red: blue's nose does not swing into it.
// CONTROLS: 1, 3, 4, 6 and 10 with AiDriver.avoidRobots off drive into red.
//
// Touching is measured here, every physics step, from the two footprints; red moving is the second witness.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiRobotsSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. Sets the selected robot for the session and puts it back. The field scene is
// opened and never saved.
[InitializeOnLoad]
public static class AiRobotsSessionValidation
{
    private const string Name = "AiRobotsSessionValidation";
    private const string RedHost = "AiRobotsSession Red";

    private static readonly Vector2 West = new Vector2(-8f, 1f), East = new Vector2(5f, 1f);
    private static readonly Vector2 Middle = new Vector2(-1.5f, 1f);

    private const float Near = 0.8f;            // units from where it was sent that count as there
    private const float RunSeconds = 25f;
    private const float Unmoved = 0.1f;         // units red may drift, parked, and not have been touched
    private const float Shoved = 0.5f;          // units that count as having been driven into
    private const float CrossThrottle = 0.5f;

    static AiRobotsSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 900);

    public static void RunBatch()
    {
        AiRobotSpawner blue = StartAiSession(Name);
        BlockPlay.AddAttacker(blue, RedHost, East);
        Begin(Name);
    }

    private static BlockPlay.Bot blue, red;

    // What one run did, measured on every physics step.
    private sealed class Seen
    {
        public float Gap = float.PositiveInfinity;  // the least there was between the two
        public float RedMoved;
        public float Seconds;
        public AiDriver.DriveState Ended, RedEnded;
        public float EndsOff, RedEndsOff;
        public int Replans, BackedOff, Corners;
        public bool BlueGaveWay, RedGaveWay, Held;
        public override string ToString() => $"least gap {Gap:F2}, red moved {RedMoved:F2}, blue {Ended} {EndsOff:F2} off after {Seconds:F1} s, " +
            $"{Corners} corners, planned again {Replans} times, backed off {BackedOff}, held {Held}, gave way: blue {BlueGaveWay}, red {RedGaveWay}";
    }

    // Puts the two down, sends blue with `send`, and watches until `over` or RunSeconds.
    private static IEnumerable Run(string label, Vector2 blueAt, Vector2 blueFacing, Vector2 redAt, Vector2 redFacing, Action send,
        Func<float, bool> over, Seen seen, Action<float> each = null, bool avoid = true)
    {
        Doing = label;
        blue.Driver.Stop();
        red.Driver.Stop();
        // Both in one frame: one alone could land on the other.
        IEnumerator redDown = AiFollowSessionValidation.PutDown(red, redAt, redFacing).GetEnumerator();
        IEnumerator blueDown = AiFollowSessionValidation.PutDown(blue, blueAt, blueFacing).GetEnumerator();
        while (redDown.MoveNext() | blueDown.MoveNext()) yield return null;
        blue.Driver.avoidRobots = red.Driver.avoidRobots = avoid;
        Vector2 redFrom = red.Position;
        float t0 = Time.time;
        send();
        seen.Corners = Mathf.Max(blue.Driver.Route.Count - 2, 0);
        EachStep(() =>
        {
            float gap = AiBlockTask.Gap(blue.Footprint, red.Footprint);
            seen.Gap = Mathf.Min(seen.Gap, gap);
            seen.BlueGaveWay |= blue.Driver.GivingWay;
            seen.RedGaveWay |= red.Driver.GivingWay;
            seen.Held |= blue.Driver.HeldBy != null && !blue.Driver.GivingWay;
        });
        float traced = float.NegativeInfinity;
        while (Time.time - t0 < RunSeconds && !over(Time.time - t0))
        {
            each?.Invoke(Time.time - t0);
            if (Time.time - traced >= 1f)
            {
                traced = Time.time;
                Note($"  {label} {Time.time - t0,4:F1} s: blue {Fmt(blue.Position)} facing {Fmt(blue.Forward)} {blue.Driver.State}{(blue.Driver.HeldBy != null ? " HELD" : "")}" +
                     $"{(blue.Driver.BackingOff ? " BACK" : "")}, red {Fmt(red.Position)} facing {Fmt(red.Forward)} {red.Driver.State}, gap {AiBlockTask.Gap(blue.Footprint, red.Footprint):F2}");
            }
            yield return null;
        }
        StopEachStep();
        seen.Seconds = Time.time - t0;
        seen.Ended = blue.Driver.State;
        seen.RedEnded = red.Driver.State;
        seen.Replans = blue.Driver.RobotReplans;
        seen.BackedOff = blue.Driver.BackedOff;
        seen.RedMoved = (red.Position - redFrom).magnitude;
        blue.Driver.Stop();
        red.Driver.Stop();
        blue.Driver.MeantToTouch = null;
        blue.Driver.avoidRobots = red.Driver.avoidRobots = true;
    }

    private static bool BlueDone(float t) => t > 0.1f && blue.Driver.State != AiDriver.DriveState.Driving;
    private static bool BothDone(float t) => BlueDone(t) && red.Driver.State != AiDriver.DriveState.Driving;
    private static Vector3 To(Vector2 p) => new Vector3(p.x, 0f, p.y);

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
        Claim(blue != null && red != null && blue.Driver.avoidRobots && red.Driver.avoidRobots, "two AI robots are on the field, keeping clear of robots");
        if (blue == null || red == null) yield break;
        Vector2 east = Vector2.right, north = Vector2.up;

        // --- 1. Parked across the lane --------------------------------------------------------------
        var parked = new Seen();
        foreach (object _ in Run("parked", West, east, Middle, north, () => blue.Driver.DriveTo(To(East)), BlueDone, parked)) yield return null;
        parked.EndsOff = (blue.Position - East).magnitude;
        Claim(parked.Gap > 0f && parked.RedMoved < Unmoved, $"red parked across its way is not touched ({parked})");
        Claim(parked.Ended == AiDriver.DriveState.Arrived && parked.EndsOff < Near && parked.Corners > 0, $"...and blue gets there, round it ({parked})");

        var through = new Seen();
        foreach (object _ in Run("control: parked", West, east, Middle, north, () => blue.Driver.DriveTo(To(East)), BlueDone, through, null, false)) yield return null;
        Claim(through.Gap <= 0f && through.RedMoved > Shoved, $"CONTROL: not keeping clear, the same run drives into red ({through})");

        // --- 2. Onto the route after it was planned ----------------------------------------------------
        var onto = new Seen();
        Vector2 aside = Middle + north * 9f;
        bool put = false;
        foreach (object _ in Run("comes onto the route", West, east, aside, north, () => blue.Driver.DriveTo(To(East)), BlueDone, onto, t =>
                 {
                     if (put) return;
                     put = true;
                     Teleport(red, new Vector2(-1f, 1f));
                 })) yield return null;
        onto.EndsOff = (blue.Position - East).magnitude;
        Claim(onto.Replans > 0 && onto.Gap > 0f && onto.Ended == AiDriver.DriveState.Arrived && onto.EndsOff < Near,
            $"red coming onto the route once it is planned: blue plans again, and gets there without touching it ({onto})");

        // --- 3. Crossing ---------------------------------------------------------------------------------
        // From the south: the central goal stands to the north of the lane.
        Action<float> cross = t => red.Motor.SetManualInput(t < 0.6f ? CrossThrottle : 0f, 0f);
        Vector2 crossFrom = new Vector2(0f, -5f);
        var crossing = new Seen();
        foreach (object _ in Run("crossing", West, east, crossFrom, north, () => blue.Driver.DriveTo(To(East)), BlueDone, crossing, cross)) yield return null;
        red.Motor.SetManualInput(0f, 0f);
        crossing.EndsOff = (blue.Position - East).magnitude;
        Claim(crossing.Gap > 0f && crossing.Ended == AiDriver.DriveState.Arrived && crossing.EndsOff < Near,
            $"red driven across in front of it is not touched, and blue gets there ({crossing})");
        var crossed = new Seen();
        foreach (object _ in Run("control: crossing", West, east, crossFrom, north, () => blue.Driver.DriveTo(To(East)), BlueDone, crossed, cross, false)) yield return null;
        red.Motor.SetManualInput(0f, 0f);
        Claim(crossed.Gap <= 0f, $"CONTROL: not keeping clear, the same crossing touches ({crossed})");

        // --- 4. Head-on ------------------------------------------------------------------------------------
        Action swap = () => { blue.Driver.DriveTo(To(East)); red.Driver.DriveTo(To(West)); };
        var headOn = new Seen();
        foreach (object _ in Run("head-on", West, east, East, -east, swap, BothDone, headOn)) yield return null;
        headOn.EndsOff = (blue.Position - East).magnitude;
        headOn.RedEndsOff = (red.Position - West).magnitude;
        Claim(headOn.Gap > 0f, $"two AI robots sent to each other's places do not touch ({headOn})");
        Claim(headOn.BlueGaveWay != headOn.RedGaveWay, $"...one of them, and only one, gives way ({headOn})");
        Claim(headOn.Ended == AiDriver.DriveState.Arrived && headOn.RedEnded == AiDriver.DriveState.Arrived && headOn.EndsOff < Near && headOn.RedEndsOff < Near,
            $"...and both get there (red {headOn.RedEnded}, {headOn.RedEndsOff:F2} off; {headOn})");
        var crash = new Seen();
        foreach (object _ in Run("control: head-on", West, east, East, -east, swap, t => BothDone(t) || t > 6f, crash, null, false)) yield return null;
        Claim(crash.Gap <= 0f, $"CONTROL: not keeping clear, they drive into each other ({crash})");

        // --- 5. Red stands where it is sent ------------------------------------------------------------------
        var taken = new Seen();
        foreach (object _ in Run("its place is taken", West, east, East, north, () => blue.Driver.DriveTo(To(East)), BlueDone, taken)) yield return null;
        Claim(taken.Gap > 0f && taken.RedMoved < Unmoved && taken.Held && taken.Ended == AiDriver.DriveState.Stuck,
            $"sent to where red stands, it stops short, never touches it, and says Stuck ({taken})");
        Claim(taken.BackedOff > 0 && blue.Driver.Snags == 0,
            $"...and keeps no mark there, since red may leave (backed off {taken.BackedOff} times, {blue.Driver.Snags} marks)");

        // --- 6. In the way of a Reach, and 7. meant to be touched ----------------------------------------------
        Action reach = () => blue.Driver.Reach(new Vector2(0f, blue.Driver.FrontReach), To(East), 6f);
        var reached = new Seen();
        foreach (object _ in Run("a reach", West, east, Middle, north, reach, t => t > 5f, reached)) yield return null;
        Claim(reached.Gap > 0f && reached.Gap < 1.5f && reached.RedMoved < Unmoved && reached.Held && reached.Ended == AiDriver.DriveState.Driving,
            $"with red in the way of a Reach it drives up to it and stops short, still trying ({reached})");
        var rammed = new Seen();
        foreach (object _ in Run("control: a reach", West, east, Middle, north, reach, t => t > 5f, rammed, null, false)) yield return null;
        Claim(rammed.Gap <= 0f && rammed.RedMoved > Shoved, $"CONTROL: not keeping clear, the same Reach shoves red ({rammed})");
        var meant = new Seen();
        foreach (object _ in Run("meant to touch", West, east, Middle, north, () => { blue.Driver.MeantToTouch = red.Robot.GetComponent<RobotAlliance>(); reach(); },
                     t => t > 5f, meant)) yield return null;
        Claim(meant.Gap <= 0f && meant.RedMoved > Shoved, $"and red being the robot it means to drive into, it does ({meant})");

        // --- 10. Turning on the spot beside it ----------------------------------------------------------------------
        // Side by side, 0.5 between them: blue's corners would swing into red.
        Action turn = () => blue.Driver.Swing(new Vector2(0f, 3f), To(West + north * 6f), 0.1f, 120f);
        Vector2 beside = West + Vector2.up * (blue.Driver.HalfWidth + red.Driver.HalfWidth + 0.5f);
        var turned = new Seen();
        foreach (object _ in Run("turning beside", West, east, beside, east, turn, t => t > 2f, turned)) yield return null;
        Claim(turned.Gap > 0f && turned.Held && turned.RedMoved < Unmoved, $"turning on the spot beside red it stops before a corner touches ({turned})");
        var swung = new Seen();
        foreach (object _ in Run("control: turning beside", West, east, beside, east, turn, t => t > 2f, swung, null, false)) yield return null;
        Claim(swung.Gap <= 0f, $"CONTROL: not keeping clear, the same turn swings into red ({swung})");

        // --- 11. Boxed in ------------------------------------------------------------------------------------------
        // Red beside it and a crate at its tail: no turning clear of red, and nowhere to back off to.
        var crate = new GameObject("Crate (session)");
        crate.transform.position = new Vector3(West.x - blue.Driver.RearReach - 0.8f, SolidBounds(blue.Robot).min.y + 1f, West.y);
        crate.AddComponent<BoxCollider>().size = new Vector3(1f, 2f, 3f);
        Vector2 outAt = West + new Vector2(4f, -6f);
        var boxed = new Seen();
        foreach (object _ in Run("boxed in", West, east, beside, east, () => blue.Driver.DriveTo(To(outAt)), BlueDone, boxed)) yield return null;
        boxed.EndsOff = (blue.Position - outAt).magnitude;
        Object.Destroy(crate);
        Claim(boxed.Ended == AiDriver.DriveState.Arrived && boxed.EndsOff < Near && boxed.Held && boxed.RedMoved < 1f,
            $"boxed in between red and a crate, it tries to keep clear, then brushes past and gets away ({boxed})");

        // --- 9. In the way of a robot that wants out --------------------------------------------------------------
        // Red works at something to the east. Blue, right behind it, waits for its place. Only once blue stands still,
        // held, does red back out, tail first. Sent in a straight line: with a route it goes round to red's side.
        var out_ = new Seen();
        Vector2 place = new Vector2(1f, 1f);
        Vector2 behind = place - east * (red.Driver.RearReach + blue.Driver.FrontReach + 1.5f);
        float wantsOut = -1f, madeRoom = -1f, isOut = -1f, heldFrom = -1f;
        blue.Driver.avoidObstacles = false;
        foreach (object _ in Run("wants out", behind, east, place, east, () => blue.Driver.DriveTo(To(place)), t => t > 8f || isOut > 0f, out_, t =>
                 {
                     if (blue.Driver.HeldBy == null || blue.Driver.BackingOff) heldFrom = -1f;
                     else if (heldFrom < 0f) heldFrom = t;
                     if (wantsOut < 0f && heldFrom >= 0f && t - heldFrom > 0.3f)
                     {
                         wantsOut = t;
                         red.Driver.Reach(new Vector2(0f, -red.Driver.RearReach), To(place - east * (red.Driver.RearReach + 3f)), 4f);
                     }
                     if (madeRoom < 0f && blue.Driver.BackingOff) madeRoom = t;
                     if (wantsOut > 0f && red.Driver.State == AiDriver.DriveState.Arrived) isOut = t;
                 })) yield return null;
        blue.Driver.avoidObstacles = true;
        Claim(wantsOut > 0f && madeRoom >= wantsOut && madeRoom - wantsOut < 0.5f && isOut > 0f && out_.Gap > 0f,
            $"waiting for the place of a robot that then wants out, it makes room at once ({madeRoom - wantsOut:F1} s; stuck would be {blue.Driver.stuckSeconds:F1}), " +
            $"and red gets out {isOut - wantsOut:F1} s after it began ({out_})");

        // --- 12. Round a bend beside it ------------------------------------------------------------------------------
        // From right behind red, sent to its place: the route bends round red's tail corner and in at its side.
        var bend = new Seen();
        foreach (object _ in Run("round a bend", behind, east, place, east, () => blue.Driver.DriveTo(To(place)), t => t > 5f, bend)) yield return null;
        Claim(bend.Corners > 0 && bend.Held && bend.Gap > 0f && bend.RedMoved < Unmoved,
            $"driving round a bend beside red, its nose does not swing into it ({bend})");

        // --- 8. A goal with a robot parked beside it -----------------------------------------------------------
        Doing = "a goal beside red";
        GoalStack central = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None)
            .OrderBy(g => (FieldLayout.PositionOf(g) - FieldCentre()).sqrMagnitude).First();
        Vector2 goal = Flat(FieldLayout.PositionOf(central));
        Rigidbody cup = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(r => !r.isKinematic && r.name.StartsWith("Cup", StringComparison.Ordinal) && At(r).y < SolidBounds(central.gameObject).min.y + 1.5f)
            .OrderBy(r => (Flat(At(r)) - goal).sqrMagnitude).First();
        Rigidbody rider = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .FirstOrDefault(r => r != cup && !r.isKinematic && GamePiece.IsPiece(r.gameObject) && GoalStack.InPlaceOn(r, cup));
        if (rider != null)
        {
            rider.isKinematic = true;   // out of play: the central goal takes the cup, not a pin on its pin
            rider.position = new Vector3(40f, 1f, 40f);
        }
        foreach (object _ in AiFollowSessionValidation.PutDown(red, goal + new Vector2(0f, -6.5f), east)) yield return null;
        foreach (object _ in AiFollowSessionValidation.PutDown(blue, West, east)) yield return null;
        Vector2 redWas = red.Position;
        blue.Picker.PickUp(cup);
        float began = Time.time;
        while (blue.Picker.State is AiPickup.PickupState.Approaching or AiPickup.PickupState.Closing && Time.time - began < RunSeconds) yield return null;
        blue.Scorer.ScoreOn(central);
        began = Time.time;
        while (blue.Scorer.Busy && Time.time - began < 40f) yield return null;
        Claim(blue.Scorer.State == AiScore.ScoreState.Scored && (red.Position - redWas).magnitude < Unmoved,
            $"with red parked 6.5 from the goal's axis, blue still scores on it (pickup {blue.Picker.State}, score {blue.Scorer.State}, {blue.Scorer.Why}, " +
            $"in {Time.time - began:F1} s; red moved {(red.Position - redWas).magnitude:F2})");
    }

    private static void Teleport(BlockPlay.Bot bot, Vector2 at)
    {
        ArticulationBody root = bot.Motor.GetComponent<ArticulationBody>();
        root.TeleportRoot(root.transform.position + To(at - bot.Position), root.transform.rotation);
    }

    private const float Rest = 1.5f;
    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}
