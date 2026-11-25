using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// A REAL Play session, headless: the test AI robot is told to drive to points on the lite field, and
// slice 1b of Docs/Autonomous-Opponents.md — pure pursuit, then A* — is checked on where the robot
// actually went.
//
// AiNavigationValidation checks the route-finding and the follower's arithmetic in edit mode. This
// is the half that cannot be argued: a real v3 on real tyres, which rolls on for 12 units when it is
// let go, gets to the point it was sent to and STOPS there.
//
//   - a run across open floor: it arrives, stops, stays, and does not roll past;
//   - the test fixture's Drive Target: given one, the robot drives to it, and follows it when moved;
//   - a run whose straight line goes through the central goal: it goes round, and never touches it;
//   - a run whose straight line goes through a cup: it goes round, and the cup is not moved;
//   - all the while the player's robot, which nobody is driving, does not move.
//
// And then THE CONTROLS, the same two runs with that part of the planning switched off: the robot
// drives through the cup, and drives into the goal. If either stops being true, the runs above have
// stopped showing that the planning is what kept the robot clear.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit — see HeadlessPlaySession, which is the harness under it:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiDriveSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, plus anything logged along the way
//         [-aiDriveTrace]         and where the robot was, ten times a second, on every run
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiDriveSessionValidation
{
    private const string Name = "AiDriveSessionValidation";
    private const string Prefix = Name + ".";
    private const string ModelKey = Prefix + "Model";
    private const string HadModelKey = Prefix + "HadModel";
    private const string TraceKey = Prefix + "Trace";

    private const float TripSeconds = 20f;  // game time a run is given before it counts as not arriving
    private const float Near = 0.8f;        // units from the point it was sent to that count as having got there
    private const float PastBy = 0.5f;      // units it may roll beyond the point on the way in
    private const float Brisk = 0.3f;       // of the robot's top speed: slower than this all the way is a crawl, not a drive
    private const float Clear = 0.1f;       // units of gap between its body and a goal that count as never having touched it
    private const float Untouched = 0.05f;  // units a cup may be found from where it was and still not have been moved
    private const float Knocked = 0.5f;     // units that count as a cup having been driven through

    static AiDriveSessionValidation() => Register(Name, Session, Restore, 480);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        SessionState.SetBool(TraceKey, Environment.GetCommandLineArgs().Contains("-aiDriveTrace"));

        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        RobotModelCatalog.Entry entry = catalog != null && prefab != null
            ? catalog.models.FirstOrDefault(e => e != null && e.prefab == prefab)
            : null;
        if (entry == null)
            throw new InvalidOperationException(
                $"The catalog has no entry for {AddTestAiRobot.AiPrefabPath}, so the player cannot be given that robot.");

        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.LiteScene, OpenSceneMode.Single);
        AddTestAiRobot.Add(scene, out _, out List<string> blockers);
        if (blockers.Count > 0)
            throw new InvalidOperationException(
                "The test AI robot's spot is not clear: it would spawn inside " + string.Join(", ", blockers));

        SessionState.SetBool(HadModelKey, PlayerPrefs.HasKey(RobotModelCatalog.SelectedModelPrefKey));
        SessionState.SetString(ModelKey, PlayerPrefs.GetString(RobotModelCatalog.SelectedModelPrefKey, string.Empty));
        PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, entry.id);
        PlayerPrefs.Save();

        Begin(Name);
    }

    private static void Restore()
    {
        if (SessionState.GetBool(HadModelKey, false))
            PlayerPrefs.SetString(RobotModelCatalog.SelectedModelPrefKey, SessionState.GetString(ModelKey, string.Empty));
        else PlayerPrefs.DeleteKey(RobotModelCatalog.SelectedModelPrefKey);
        PlayerPrefs.Save();
    }

    // --- One run --------------------------------------------------------------------------------

    // What one DriveTo did, measured by this file and not by the driver.
    private sealed class Trip
    {
        public bool arrived;            // the driver said so within TripSeconds
        public float seconds;
        public float endsOff;           // how far from the point it was sent to it ended up, after resting
        public float topSpeed;
        public float rolledPast;        // the furthest it got beyond the point, along the way it came in
        public float driftAfter;        // how far it moved in the rest after it said it had arrived
        public float closestToPost = float.PositiveInfinity; // the gap between its body and the watched post
        public int corners;             // corners in the route it planned
        public bool setOff;             // the driver was driving once the run had been asked for
    }

    private static AiDriver driver;
    private static RobotMotorController ai;
    private static Vector2 bodyCentre;  // the robot's footprint, about Where(), in its own frame:
    private static float bodyHalfLength, bodyHalfWidth; // (forward, right) to the middle, then half its size each way

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // Where the AI robot is and which way it points, worked out HERE — the middle of its wheels and
    // the drivetrain's own forward — and not asked of the driver, whose idea of both is under test.
    private static Vector2 Where()
    {
        Vector3 sum = Vector3.zero;
        int count = 0;
        foreach (ArticulationBody wheel in ai.leftWheels.Concat(ai.rightWheels)) { sum += wheel.transform.position; count++; }
        return Flat(sum / count);
    }

    private static Vector2 Facing() => Flat(ai.DriveForwardWorld).normalized;

    // The gap between the robot's footprint and a round post, in the robot's own frame. Negative when
    // they overlap.
    private static float GapToPost(Vector2 post, float radius)
    {
        Vector2 forward = Facing(), right = new Vector2(forward.y, -forward.x);
        Vector2 to = post - Where();
        float alongBody = Mathf.Abs(Vector2.Dot(to, forward) - bodyCentre.x) - bodyHalfLength;
        float acrossBody = Mathf.Abs(Vector2.Dot(to, right) - bodyCentre.y) - bodyHalfWidth;
        float outside = new Vector2(Mathf.Max(alongBody, 0f), Mathf.Max(acrossBody, 0f)).magnitude;
        float inside = Mathf.Min(Mathf.Max(alongBody, acrossBody), 0f);
        return outside + inside - radius;
    }

    // `send` is what asks for the run when it is not this file calling DriveTo itself — moving the
    // fixture's Drive Target — and the driver is then given a second to pick it up.
    private static IEnumerable Run(string label, Vector2 to, Vector2? post, float postRadius, Trip trip, Action send = null)
    {
        Doing = label;
        bool trace = SessionState.GetBool(TraceKey, false);
        if (send == null) driver.DriveTo(new Vector3(to.x, 0f, to.y));
        else
        {
            send();
            float until = Time.time + 1f;
            while (driver.State != AiDriver.DriveState.Driving && Time.time < until) yield return null;
        }
        trip.setOff = driver.State == AiDriver.DriveState.Driving;
        trip.corners = Mathf.Max(driver.Route.Count - 2, 0);
        if (trace)
            Note($"{label}: route {string.Join(" > ", driver.Route.Select(p => $"({p.x:F1}, {p.y:F1})"))} — {(trip.setOff ? "found" : "NONE")}");

        // The way it comes in: along the last leg of its route.
        Vector2 inbound = driver.Route.Count >= 2
            ? (driver.Route[driver.Route.Count - 1] - driver.Route[driver.Route.Count - 2]).normalized
            : Vector2.zero;

        float started = Time.time, nextTrace = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - started < TripSeconds)
        {
            Vector3 velocity = ai.GetComponent<ArticulationBody>().linearVelocity;
            trip.topSpeed = Mathf.Max(trip.topSpeed, Flat(velocity).magnitude);
            trip.rolledPast = Mathf.Max(trip.rolledPast, Vector2.Dot(Where() - to, inbound));
            if (post.HasValue) trip.closestToPost = Mathf.Min(trip.closestToPost, GapToPost(post.Value, postRadius));
            if (trace && Time.time >= nextTrace)
            {
                nextTrace += 0.1f;
                AiPurePursuit.Command c = driver.LastCommand;
                Note($"  t {Time.time - started,5:F2}  at ({Where().x,6:F2}, {Where().y,6:F2})  heading {Mathf.Atan2(Facing().x, Facing().y) * Mathf.Rad2Deg,6:F1}  " +
                     $"speed {Flat(velocity).magnitude,5:F2}  throttle {c.throttle,5:F2}  turn {c.turn,5:F2}  limit {c.speedLimit,5:F2}  off route {c.offRoute:F2}  " +
                     $"yaw {ai.GetComponent<ArticulationBody>().angularVelocity.y * Mathf.Rad2Deg,6:F1}");
            }
            yield return null;
        }
        trip.arrived = driver.State == AiDriver.DriveState.Arrived;
        trip.seconds = Time.time - started;
        if (!trip.arrived) driver.Stop();

        Vector2 saidArrivedAt = Where();
        foreach (object _ in Hold(Rest))
        {
            trip.rolledPast = Mathf.Max(trip.rolledPast, Vector2.Dot(Where() - to, inbound));
            if (post.HasValue) trip.closestToPost = Mathf.Min(trip.closestToPost, GapToPost(post.Value, postRadius));
            yield return null;
        }
        trip.driftAfter = (Where() - saidArrivedAt).magnitude;
        trip.endsOff = (Where() - to).magnitude;
        Note($"{label}: {(trip.arrived ? "arrived" : "DID NOT ARRIVE")} in {trip.seconds:F1} s, ends {trip.endsOff:F2} off, top speed {trip.topSpeed:F1}, " +
             $"rolled past by {trip.rolledPast:F2}, moved {trip.driftAfter:F2} after, {trip.corners} corners" +
             (post.HasValue ? $", closest to the post {trip.closestToPost:F2}" : ""));
    }

    // --- The session ----------------------------------------------------------------------------

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        Claim(robots.Length == 2 && ai != null && player != null && driver != null,
            $"two robots are on the field, the player's and an AI one with a driver (found {robots.Length})");
        if (driver == null || player == null) yield break;
        Claim(driver.State == AiDriver.DriveState.Idle, "the AI robot's driver is idle until it is told to go somewhere");

        var playerWas = new Snapshot(player);

        // Its body, measured here off its colliders while it stands square to the field.
        RobotSpawner.TryGetWorldFootprint(ai.gameObject, out Bounds stands);
        Vector2 f0 = Facing(), r0 = new Vector2(f0.y, -f0.x);
        Vector2 toMiddle = Flat(stands.center) - Where();
        bodyCentre = new Vector2(Vector2.Dot(toMiddle, f0), Vector2.Dot(toMiddle, r0));
        bodyHalfLength = Mathf.Abs(f0.x) * stands.extents.x + Mathf.Abs(f0.y) * stands.extents.z;
        bodyHalfWidth = Mathf.Abs(r0.x) * stands.extents.x + Mathf.Abs(r0.y) * stands.extents.z;

        // The central goal and the cup beside it, each off its own colliders.
        GoalStackMagnet central = Object.FindObjectsByType<GoalStackMagnet>(FindObjectsSortMode.None)
            .OrderBy(g => (SolidBounds(g.gameObject).center - FieldCentre()).sqrMagnitude).First();
        Bounds goal = SolidBounds(central.gameObject);
        Vector2 post = Flat(goal.center);
        float postRadius = Mathf.Max(goal.extents.x, goal.extents.z);
        Rigidbody cup = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(r => !r.isKinematic && r.name.StartsWith("Cup", StringComparison.Ordinal) && SolidBounds(r.gameObject).min.y < goal.min.y + 0.2f)
            .OrderBy(r => (Flat(SolidBounds(r.gameObject).center) - post).sqrMagnitude).FirstOrDefault();
        Claim(cup != null, "there is a cup standing on the floor to drive round");
        if (cup == null) yield break;
        Vector2 cupAt = Flat(SolidBounds(cup.gameObject).center);

        // Three points. a is open floor. b is the far side of the central goal from a, on the line
        // through its middle. c is the far side of the cup from b, on the line through ITS middle.
        Vector2 a = new Vector2(-8f, 1f);
        Vector2 b = a + (post - a) * 1.9f;
        Vector2 c = cupAt + (cupAt - b).normalized * 4.2f;
        DrivetrainTuning.Result tuning = ai.Tuning;
        Note($"AI robot at ({Where().x:F2}, {Where().y:F2}); top speed {tuning.topSpeed:F1}, brake {tuning.brakeG:F2} g; " +
             $"body {bodyHalfLength * 2f:F2} long x {bodyHalfWidth * 2f:F2} wide; central goal '{central.name}' at ({post.x:F2}, {post.y:F2}) radius {postRadius:F2}; " +
             $"cup '{cup.name}' at ({cupAt.x:F2}, {cupAt.y:F2}); a ({a.x:F2}, {a.y:F2}), b ({b.x:F2}, {b.y:F2}), c ({c.x:F2}, {c.y:F2})");

        // --- Open floor ----------------------------------------------------------------------
        var open = new Trip();
        foreach (object _ in Run("across open floor", a, null, 0f, open)) yield return null;
        Claim(open.arrived && open.endsOff < Near,
            $"sent across open floor, the AI robot gets there ({(open.arrived ? "arrived" : "did NOT arrive")} in {open.seconds:F1} s, {open.endsOff:F2} units from the point)");
        Claim(open.rolledPast < PastBy, $"...without rolling past it ({open.rolledPast:F2} units beyond, at most)");
        Claim(open.driftAfter < Still, $"...and stays there once it says it has arrived ({open.driftAfter:F3} units in the next {Rest:F1} s)");
        Claim(open.topSpeed > Brisk * tuning.topSpeed,
            $"...having driven there, not crawled (it reached {open.topSpeed:F1} units/s; this robot's top speed is {tuning.topSpeed:F1})");
        Claim(open.corners == 0, $"...in a straight line, there being nothing in the way (its route had {open.corners} corners)");
        Claim(driver.State == AiDriver.DriveState.Arrived, "its driver reports Arrived");

        // --- The fixture's Drive Target ------------------------------------------------------
        // What Add Test AI Robot gives the spawner for watching this by hand. Given to it here, in
        // Play, because the robot above had to stand still until it was told to go.
        AiRobotSpawner spawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        Transform target = new GameObject("Drive Target (session)").transform;
        Vector2 aside = a + new Vector2(-3f, 3f);
        var toTarget = new Trip();
        foreach (object _ in Run("to the drive target", aside, null, 0f, toTarget, () =>
                 {
                     target.position = new Vector3(aside.x, 0f, aside.y);
                     var so = new SerializedObject(spawner);
                     so.FindProperty("driveTarget").objectReferenceValue = target;
                     so.ApplyModifiedPropertiesWithoutUndo();
                 })) yield return null;
        Claim(toTarget.setOff && toTarget.arrived && toTarget.endsOff < Near,
            $"given a Drive Target, the test AI robot's spawner sends it there ({(toTarget.setOff ? "it set off" : "it did NOT set off")}, " +
            $"{(toTarget.arrived ? "arrived" : "did NOT arrive")}, {toTarget.endsOff:F2} units from the target)");
        var followed = new Trip();
        foreach (object _ in Run("the drive target moves", a, null, 0f, followed, () => target.position = new Vector3(a.x, 0f, a.y))) yield return null;
        Claim(followed.setOff && followed.arrived && followed.endsOff < Near,
            $"...and when the target is moved, the robot follows it ({(followed.setOff ? "it set off" : "it did NOT set off")}, " +
            $"{(followed.arrived ? "arrived" : "did NOT arrive")}, {followed.endsOff:F2} units from where it was moved to)");

        // --- Round the goal ------------------------------------------------------------------
        var round = new Trip();
        foreach (object _ in Run("round the goal", b, post, postRadius, round)) yield return null;
        Claim(round.arrived && round.endsOff < Near,
            $"sent to the far side of the central goal, it gets there ({(round.arrived ? "arrived" : "did NOT arrive")} in {round.seconds:F1} s, {round.endsOff:F2} units from the point)");
        Claim(round.corners > 0, $"...by a route that bends ({round.corners} corners)");
        Claim(round.closestToPost > Clear, $"...and never touches the goal (its body came no closer than {round.closestToPost:F2} units)");

        // --- Round the cup -------------------------------------------------------------------
        var roundCup = new Trip();
        foreach (object _ in Run("round the cup", c, null, 0f, roundCup)) yield return null;
        float cupMoved = (Flat(SolidBounds(cup.gameObject).center) - cupAt).magnitude;
        Claim(roundCup.arrived && roundCup.endsOff < Near,
            $"sent to the far side of a cup, it gets there ({(roundCup.arrived ? "arrived" : "did NOT arrive")} in {roundCup.seconds:F1} s, {roundCup.endsOff:F2} units from the point)");
        Claim(roundCup.corners > 0 && cupMoved < Untouched, $"...by a route that bends ({roundCup.corners} corners), leaving the cup where it was (moved {cupMoved:F3} units)");

        Claim(playerWas.DriveStayedPut(out string detail), $"and through all of it the player's robot does not move ({detail})");

        // --- THE CONTROLS: the same runs with the planning switched off -------------------------
        var backToB = new Trip();
        foreach (object _ in Run("control: back to b", b, null, 0f, backToB)) yield return null;
        cupMoved = (Flat(SolidBounds(cup.gameObject).center) - cupAt).magnitude;
        Claim(backToB.arrived && backToB.endsOff < Near && cupMoved < Untouched,
            $"it drives back round the cup the other way ({(backToB.arrived ? "arrived" : "did NOT arrive")}, {backToB.endsOff:F2} units from the point, cup moved {cupMoved:F3})");

        float pieceCost = driver.pieceCost;
        driver.pieceCost = 0f;
        var throughCup = new Trip();
        foreach (object _ in Run("control: pieces unpriced", c, null, 0f, throughCup)) yield return null;
        driver.pieceCost = pieceCost;
        cupMoved = (Flat(SolidBounds(cup.gameObject).center) - cupAt).magnitude;
        Claim(cupMoved > Knocked,
            $"CONTROL: with loose pieces costing nothing, the same run drives through the cup (moved {cupMoved:F2} units; its route had {throughCup.corners} corners)");

        var backToA = new Trip();
        foreach (object _ in Run("control: back to a", a, null, 0f, backToA)) yield return null;
        Claim(backToA.arrived && backToA.endsOff < Near,
            $"it drives back to where the goal run started ({(backToA.arrived ? "arrived" : "did NOT arrive")}, {backToA.endsOff:F2} units from the point)");

        driver.avoidObstacles = false;
        var intoGoal = new Trip();
        foreach (object _ in Run("control: no planning", b, post, postRadius, intoGoal)) yield return null;
        driver.avoidObstacles = true;
        Claim(intoGoal.closestToPost < Clear,
            $"CONTROL: with the planning off, the same run drives into the goal (gap {intoGoal.closestToPost:F2} units; {(intoGoal.arrived ? "it still arrived" : "it never arrived")}, in {intoGoal.seconds:F1} s)");
    }

    // The world box round everything solid on `thing`.
    private static Bounds SolidBounds(GameObject thing)
    {
        Collider[] colliders = thing.GetComponentsInChildren<Collider>().Where(k => !k.isTrigger).ToArray();
        if (colliders.Length == 0) return new Bounds(thing.transform.position, Vector3.zero);
        Bounds bounds = colliders[0].bounds;
        foreach (Collider k in colliders) bounds.Encapsulate(k.bounds);
        return bounds;
    }
}
