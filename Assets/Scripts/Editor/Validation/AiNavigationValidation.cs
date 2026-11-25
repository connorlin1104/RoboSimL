using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// Headless checks of how an AI robot finds its way and follows it (slice 1b of
// Docs/Autonomous-Opponents.md): AiNavGrid, AiPurePursuit, and the rules AiDriver is held to.
//
//   - Routes:    on a floor made up here, cell by cell. A route goes through the one gap in a wall,
//                there is none when the gap is shut, it never squeezes between two corners, and a
//                priced patch of floor is gone round but is not a wall.
//   - Follower:  the turn it works out drives the circle it was asked for THROUGH THE SHIPPED MIX,
//                it steers towards its route and not away, and a made-up robot — the real command
//                path on an ideal chassis that rolls on like the real one — follows a route round a
//                corner, stops at the end and does not roll past it.
//   - The field: on both field scenes, the grid built from the real colliders. The goals are
//                blocked; open floor starts about where the robot's side would just clear a goal,
//                which is also what keeps the gap between a goal and the wall open; and every route
//                found is checked against PhysX itself: a lane as wide as the robot, swept down the
//                route, touches nothing fixed. A cup is gone round; a cup being CARRIED is not an
//                obstacle.
//   - Driver:    AiDriver runs before the drivetrain, and no file of the AI's driving writes a
//                transform or a velocity.
//
// What this cannot see is a real robot on real tyres. That is AiDriveSessionValidation, a Play
// session: this says the route is right and the arithmetic is right, that says the robot got there.
//
// Opens the field scenes and never saves them.
//
// Usage: Tools > RoboSim > Validate > Validate AI Navigation, or headless
//   Unity -batchmode -quit -projectPath . -executeMethod AiNavigationValidation.RunBatchValidate
public static class AiNavigationValidation
{
    private const string MenuTitle = "Validate AI Navigation";
    private const string AiFolder = "Assets/Scripts/Ai";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Navigation", false, 60)]
    private static void RunInteractive()
    {
        // The field checks open both field scenes and reopen this one from disk afterwards, so give
        // the standard save-or-cancel prompt before touching anything.
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(MenuTitle, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(MenuTitle, Run);

    private static int checks;

    private static void Hold(bool condition, string why)
    {
        checks++;
        ValidationUtil.Assert(condition, why);
    }

    private static string Run()
    {
        checks = 0;
        RoutesOnAMadeUpFloor();
        FollowerArithmetic();
        AMadeUpRobotFollowsARoute();
        int scenes = OnTheFields(out int routes, out int corridors);
        DriverIsHeldToItsRules(out int files);
        ValidationUtil.Assert(corridors > 0, "no goal on either field stands near enough to a wall for the gap between them to be checked");
        return $"{MenuTitle}: PASSED ({checks} checks). {routes} route(s) on {scenes} field scene(s) swept clear of " +
               $"everything fixed, {corridors} goal-to-wall gap(s) open where they should be, and {files} AI driving file(s) write no transform or velocity.";
    }

    // --- Routes on a made-up floor --------------------------------------------------------------

    private const float Cell = 0.5f;

    // A floor 20 by 15 units, deliberately not at the origin.
    private static AiNavGrid Floor() => new AiNavGrid(new Vector2(-3f, 7f), new Vector2(17f, 22f), Cell);

    private static float Along(List<Vector2> path) => AiPurePursuit.Length(path);

    // The nearest the line `path` comes to `point`.
    private static float Nearest(List<Vector2> path, Vector2 point)
    {
        if (path.Count == 1) return (path[0] - point).magnitude;
        AiPurePursuit.Nearest(path, point, 0f, float.PositiveInfinity, out float off);
        return off;
    }

    private static void RoutesOnAMadeUpFloor()
    {
        var path = new List<Vector2>();

        // Open floor: the route is the straight line, from exactly here to exactly there.
        AiNavGrid open = Floor();
        open.Inflate(0.4f);
        Vector2 from = open.CellCentre(5, 5) + new Vector2(0.13f, -0.08f), to = open.CellCentre(35, 25) + new Vector2(-0.11f, 0.17f);
        Hold(open.FindPath(from, to, path), "no route was found across an empty floor");
        Hold(path.Count == 2 && path[0] == from && path[1] == to,
            $"across an empty floor the route should be the straight line from the start to the end, but it has {path.Count} points " +
            $"({string.Join(" > ", path)})");

        // A wall right across the floor with one gap. Inflated by 0.4, the cells either side of the
        // gap's middle are blocked too, so the way through is ONE cell wide.
        const int wallX = 20, gapZ = 13;
        AiNavGrid walled = Floor();
        for (int z = 0; z < walled.Height; z++)
            if (Mathf.Abs(z - gapZ) > 1) walled.SetSolid(wallX, z, true);
        walled.Inflate(0.4f);
        Hold(walled.IsBlocked(wallX, gapZ - 1) && walled.IsBlocked(wallX, gapZ + 1) && !walled.IsBlocked(wallX, gapZ),
            "the made-up wall's gap should be exactly one open cell wide once the wall is grown by the robot's radius");
        Hold(walled.FindPath(from, to, path), "no route was found through the gap in the wall");
        // Where the route crosses the wall's own line, worked out here from the wall and not from
        // anything the grid says about itself.
        Vector2 gap = walled.CellCentre(wallX, gapZ);
        int crossings = 0;
        for (int i = 1; i < path.Count; i++)
        {
            Vector2 a = path[i - 1], b = path[i];
            if ((a.x - gap.x) * (b.x - gap.x) > 0f) continue;
            float z = Mathf.Approximately(a.x, b.x) ? a.y : Mathf.Lerp(a.y, b.y, (gap.x - a.x) / (b.x - a.x));
            crossings++;
            Hold(Mathf.Abs(z - gap.y) <= Cell * 0.5f + 1e-3f,
                $"the route crosses the wall {Mathf.Abs(z - gap.y):F2} units from the middle of its gap, which is only {Cell} wide");
        }
        Hold(crossings == 1, $"the route should cross the wall once, through the gap; it crosses {crossings} times");
        float tight = (gap - from).magnitude + (to - gap).magnitude;
        Hold(Along(path) <= tight * 1.03f,
            $"the route through the gap is {Along(path):F2} units long; pulled tight it is {tight:F2}");
        Hold(path[0] == from && path[path.Count - 1] == to, "the route through the gap should still start and end exactly where it was asked to");

        // Shut the gap: no route. Without this, "found a route" above could be a grid that finds one always.
        AiNavGrid shut = Floor();
        for (int z = 0; z < shut.Height; z++) shut.SetSolid(wallX, z, true);
        shut.Inflate(0.4f);
        Hold(!shut.FindPath(from, to, path), "a route was found through a wall with no gap in it");

        // Two solid cells that touch only at a corner are a wall: a robot cannot pass between them. A
        // staircase of such cells right across a floor, grown by nothing — and one with a step
        // knocked out, to show the staircase is the only thing in the way.
        AiNavGrid stairs = new AiNavGrid(Vector2.zero, new Vector2(5f, 5f), Cell);
        for (int i = 0; i < 10; i++) stairs.SetSolid(i, i, true);
        stairs.Inflate(0f);
        Hold(!stairs.FindPath(stairs.CellCentre(7, 2), stairs.CellCentre(2, 7), path),
            "a route squeezed between two cells that touch at a corner");
        stairs.SetSolid(5, 5, false);
        stairs.Inflate(0f);
        Hold(stairs.FindPath(stairs.CellCentre(7, 2), stairs.CellCentre(2, 7), path),
            "with a step knocked out of the staircase there should be a route through it");
        Hold(path.All(p => !stairs.IsBlocked(p)), "a corner of the route through the staircase is in a blocked cell");

        // How far a solid cell is grown, and the edge of the floor with it.
        AiNavGrid lone = new AiNavGrid(Vector2.zero, new Vector2(10.5f, 10.5f), Cell);
        lone.SetSolid(10, 10, true);
        lone.Inflate(1f);
        Hold(lone.IsBlocked(12, 10) && !lone.IsBlocked(13, 10),
            "grown by 1 unit, a solid cell should block the cell 1 unit away and leave the one 1.5 away open");
        Hold(lone.IsBlocked(1, 10) && !lone.IsBlocked(2, 10),
            "grown by 1 unit, the edge of the floor should block a cell whose middle is 0.75 from it and leave one 1.25 from it open");

        // Sent INTO something solid, the route ends at the nearest place a robot can stand.
        AiNavGrid block = Floor();
        for (int z = 12; z <= 16; z++)
            for (int x = 18; x <= 22; x++) block.SetSolid(x, z, true);
        block.Inflate(0.4f);
        Vector2 inside = block.CellCentre(20, 14);
        Hold(block.FindPath(from, inside, path), "no route was found towards a point inside something solid");
        Vector2 end = path[path.Count - 1];
        Hold(!block.IsBlocked(end) && (end - inside).magnitude < 2.5f,
            $"sent into something solid, the route should end at the nearest open floor; it ends {(end - inside).magnitude:F2} units away" +
            (block.IsBlocked(end) ? ", in a blocked cell" : ""));
        // ...and STARTED from somewhere too close to it, the route still begins where the robot is.
        Vector2 crowded = block.CellCentre(17, 14);
        Hold(block.IsBlocked(crowded) && block.FindPath(crowded, from, path) && path[0] == crowded && !block.IsBlocked(path[1]),
            "a route from a spot too close to something solid should start at that spot and step out to open floor");

        // A priced patch of floor on the straight line: gone round, because round is not much further.
        AiNavGrid priced = Floor();
        priced.Inflate(0.4f);
        Vector2 left = priced.CellCentre(6, 15), right = priced.CellCentre(34, 15), patch = priced.CellCentre(20, 15);
        priced.AddCost(patch, 2f, 4f);
        Hold(priced.FindPath(left, right, path), "no route was found past a priced patch of floor");
        Hold(path.Count > 2 && Nearest(path, patch) > 2f - Cell,
            $"a route should go round a patch of floor that costs 5 times as much to cross; it has {path.Count} points and passes {Nearest(path, patch):F2} units from its middle (the patch is 2 wide each way)");
        priced.ClearCost();
        Hold(priced.FindPath(left, right, path) && path.Count == 2 && Nearest(path, patch) < 0.05f,
            "with the price taken off, the same route should be the straight line through where the patch was");

        // ...but a price is not a wall. Down a corridor that is priced from side to side, the route goes through.
        AiNavGrid corridor = Floor();
        for (int z = 0; z < corridor.Height; z++)
            if (Mathf.Abs(z - 15) > 3) corridor.SetSolid(wallX, z, true);
        corridor.Inflate(0.4f);
        corridor.AddCost(corridor.CellCentre(wallX, 15), 3f, 4f);
        Hold(corridor.FindPath(left, right, path) && Nearest(path, corridor.CellCentre(wallX, 15)) < 1.5f,
            "a priced patch that fills the only way through should be driven across, not treated as a wall");
    }

    // --- The follower's arithmetic --------------------------------------------------------------

    // 654V_v3's numbers, near enough: what AiDriver reads off the robot.
    private static AiPurePursuit.Drive V3 => new AiPurePursuit.Drive
    {
        topSpeed = 17.4f, halfTrack = 1.3f, pivotRate = 0.42f, movingRate = 0.16f, lateralGrip = 4.9f,
    };

    private static Vector2 Heading(float degrees) =>
        new Vector2(Mathf.Sin(degrees * Mathf.Deg2Rad), Mathf.Cos(degrees * Mathf.Deg2Rad));

    private static void FollowerArithmetic()
    {
        AiPurePursuit.Drive drive = V3;
        var settings = new AiPurePursuit.Settings();

        // The turn it works out, put through the SHIPPED mix, drives the circle it was asked for.
        foreach (float curvature in new[] { 0.02f, -0.07f, 0.2f, -0.45f })
            foreach (float throttle in new[] { 0.15f, 0.4f, 0.8f })
            {
                float turn = AiPurePursuit.TurnFor(curvature, throttle, drive);
                if (Mathf.Abs(turn) > 1f) continue; // the drivetrain cannot drive that circle that fast; see below
                float rate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
                RobotMotorController.MixArcade(throttle, turn * rate, out float l, out float r);
                // Two rails at l and r of top speed: forward at their mean, yawing at their difference over the track.
                float driven = (l - r) / ((l + r) * drive.halfTrack);
                Hold(Mathf.Abs(driven - curvature) < 1e-4f,
                    $"asked for a circle of curvature {curvature} at throttle {throttle}, the turn command {turn:F3} drives one of {driven:F4} through RobotMotorController's mix");
            }

        // The most throttle a circle can be driven at is where that turn command reaches full stick.
        foreach (float curvature in new[] { 0.2f, 0.5f, 1.2f })
        {
            float most = AiPurePursuit.ThrottleFor(curvature, drive);
            Hold(most > 0f && most < 1f && Mathf.Abs(AiPurePursuit.TurnFor(curvature, most, drive)) <= 1.001f &&
                 Mathf.Abs(AiPurePursuit.TurnFor(curvature, most + 0.05f, drive)) > 1f,
                $"ThrottleFor({curvature}) = {most:F3} should be the throttle at which the turn command for that circle just reaches full stick");
        }

        // Which way it steers. A route running off at 20 degrees, so nothing lines up with an axis.
        Vector2 start = new Vector2(2.3f, -4.1f), along = Heading(20f), across = new Vector2(along.y, -along.x);
        var route = new List<Vector2> { start, start + along * 30f };
        // `sofar` is how far down the route the robot had already got: the follower only looks for
        // itself a little way on from there, so a robot dropped near the end has to be said to be.
        AiPurePursuit.Command On(Vector2 position, float headingDegrees, float speed, out bool pivoting, float sofar = 0f)
        {
            var progress = new AiPurePursuit.Progress { along = sofar };
            var pose = new AiPurePursuit.Pose { position = position, forward = Heading(headingDegrees), speed = speed };
            AiPurePursuit.Command c = AiPurePursuit.Step(route, pose, ref progress, settings, drive);
            pivoting = progress.pivoting;
            return c;
        }
        // Rolling at 5 units/s for the first three: a robot standing still beside its route turns on
        // the spot to face it instead, which is the fourth.
        AiPurePursuit.Command command = On(start + along * 5f, 20f, 5f, out bool pivots);
        Hold(command.throttle > 0.1f && Mathf.Abs(command.turn) < 0.02f && !pivots,
            $"on its route and pointing along it, the robot should drive straight on (throttle {command.throttle:F2}, turn {command.turn:F2})");
        command = On(start + along * 5f - across * 0.8f, 20f, 5f, out pivots);
        Hold(command.turn > 0.05f && command.throttle > 0f && !pivots,
            $"rolling with its route to the RIGHT of it, the robot should steer right as it goes (throttle {command.throttle:F2}, turn {command.turn:F2})");
        command = On(start + along * 5f + across * 0.8f, 20f, 5f, out pivots);
        Hold(command.turn < -0.05f && command.throttle > 0f && !pivots,
            $"rolling with its route to the LEFT of it, the robot should steer left as it goes (throttle {command.throttle:F2}, turn {command.turn:F2})");
        command = On(start + along * 5f - across * 0.8f, 20f, 0f, out pivots);
        Hold(pivots && command.throttle == 0f && command.turn > 0.05f,
            $"standing still with its route to the right of it, the robot should turn on the spot to face it before setting off (throttle {command.throttle:F2}, turn {command.turn:F2})");
        command = On(start + along * 5f, 20f - 100f, 5f, out pivots);
        Hold(pivots && command.throttle == 0f && command.turn > 0.05f,
            $"pointing 100 degrees to the left of its route, the robot should turn right on the spot (throttle {command.throttle:F2}, turn {command.turn:F2})");
        command = On(start + along * 5f, 20f + 100f, 5f, out pivots);
        Hold(pivots && command.throttle == 0f && command.turn < -0.05f,
            $"pointing 100 degrees to the right of its route, the robot should turn left on the spot (throttle {command.throttle:F2}, turn {command.turn:F2})");
        // It never asks for an arc faster than the tyres can hold. The arc is worked out here, as
        // geometry: the circle through the robot, along its heading, to the point it is aiming at.
        command = On(start + along * 5f - across * 0.8f, 20f, 5f, out pivots);
        Vector2 toAim = command.aim - (start + along * 5f - across * 0.8f);
        float arc = 2f * Vector2.Dot(toAim, across) / toAim.sqrMagnitude;
        Hold(arc > 0.01f && command.speedLimit * command.speedLimit * arc <= drive.lateralGrip * 1.001f &&
             command.speedLimit < 0.75f * settings.maxThrottle * drive.topSpeed,
            $"steering an arc of curvature {arc:F3} the robot is allowed {command.speedLimit:F2} units/s, which needs {command.speedLimit * command.speedLimit * arc:F2} units/s^2 of sideways grip; its tyres have {drive.lateralGrip}");

        // On the last stretch it aims PAST the end, down the line of the last leg — not at the end
        // itself, which would swerve it round to an arbitrary heading in the last unit.
        command = On(start + along * 29f + across * 0.2f, 20f, 3f, out pivots, 28f);
        Vector2 beyond = command.aim - (start + along * 30f);
        Hold(Vector2.Dot(beyond, along) > 0.5f && Mathf.Abs(Vector2.Dot(beyond, across)) < 1e-3f,
            $"a unit short of the end of its route the robot should be aiming beyond the end, on the line of the last leg; it is aiming {Vector2.Dot(beyond, along):F2} along and {Vector2.Dot(beyond, across):F2} across from the end");

        command = On(start + along * 30.1f, 20f, 0f, out pivots, 28f);
        Hold(command.arrived && command.throttle == 0f && command.turn == 0f, "at the end of its route the robot should be told it has arrived, with the brake on");

        // How fast it may go: full speed with room to spare, and slower the nearer the end.
        float cruise = settings.maxThrottle * drive.topSpeed;
        Hold(Mathf.Abs(AiPurePursuit.SpeedLimit(route, 2f, settings, drive) - cruise) < 1e-3f,
            "28 units from the end of its route the robot should be allowed its full speed");
        float previous = cruise;
        foreach (float left in new[] { 6f, 3f, 1f, 0.25f })
        {
            float limit = AiPurePursuit.SpeedLimit(route, 30f - left, settings, drive);
            // From this speed, braking at the rate it plans on, it stops in exactly the distance left.
            Hold(limit < previous && Mathf.Abs(limit * limit / (2f * settings.approachDecel) - left) < 0.01f,
                $"{left} units from the end the robot is allowed {limit:F2} units/s, which at {settings.approachDecel} units/s^2 stops in {limit * limit / (2f * settings.approachDecel):F2}");
            previous = limit;
        }
        // And a corner is slowed for like the end is, by how sharp it is.
        Vector2 corner = start + along * 15f;
        float At(float degrees) => AiPurePursuit.SpeedLimit(
            new List<Vector2> { start, corner, corner + Heading(20f + degrees) * 15f }, 14.5f, settings, drive);
        Hold(At(90f) < At(30f) && At(30f) < At(5f) && At(90f) < cruise * 0.5f,
            $"half a unit before a corner the robot should be slower the sharper it is (90 degrees {At(90f):F1}, 30 degrees {At(30f):F1}, 5 degrees {At(5f):F1}; cruise {cruise:F1})");
    }

    // --- A made-up robot ------------------------------------------------------------------------

    // The real command path — RobotMotorController's own slew, turn-rate blend and mix — on a
    // chassis with no tyres to argue with: it goes where its wheels say, except that it cannot slow
    // down any faster than the real robot coasts, and it yaws at only part of what it is told
    // (the real one's wheels scrub). Enough of a robot to show a follower that brakes too late.
    private sealed class MadeUpRobot
    {
        public Vector2 position;
        public float heading; // degrees
        public float speed;
        public float yawRate; // rad/s
        private float throttle, turn;

        private const float Coast = 15.7f;      // units/s^2 it sheds when told to go slower: 0.16 g
        private const float Launch = 40f;       // units/s^2 it gains
        private const float YawDelivered = 0.6f;

        public void Step(AiPurePursuit.Command command, in AiPurePursuit.Drive drive, float dt)
        {
            throttle = RobotMotorController.Slew(throttle, command.throttle, 2.6f, 2.6f, dt);
            turn = RobotMotorController.Slew(turn, command.turn, 3f, 6f, dt);
            float rate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
            RobotMotorController.MixArcade(throttle, turn * rate, out float l, out float r);
            float wanted = (l + r) * 0.5f * drive.topSpeed;
            bool slowing = Mathf.Abs(wanted) < Mathf.Abs(speed) || wanted * speed < 0f;
            speed = Mathf.MoveTowards(speed, wanted, (slowing ? Coast : Launch) * dt);
            yawRate = (l - r) * drive.topSpeed / (2f * drive.halfTrack) * YawDelivered;
            heading += yawRate * Mathf.Rad2Deg * dt;
            position += Heading(heading) * speed * dt;
        }
    }

    private struct Drove
    {
        public bool arrived;
        public float seconds, endsOff, widest, rolledPast, topSpeed, headingOff, hardest;
    }

    private static Drove DriveMadeUp(List<Vector2> route, float startHeading, AiPurePursuit.Settings settings)
    {
        AiPurePursuit.Drive drive = V3;
        var robot = new MadeUpRobot { position = route[0], heading = startHeading };
        var progress = new AiPurePursuit.Progress();
        Vector2 end = route[route.Count - 1], inbound = AiPurePursuit.LastLeg(route);
        var drove = new Drove();
        const float dt = ValidationUtil.StepSeconds;
        for (int step = 0; step < 3000; step++)
        {
            var pose = new AiPurePursuit.Pose
            {
                position = robot.position, forward = Heading(robot.heading), speed = robot.speed, yawRate = robot.yawRate,
            };
            AiPurePursuit.Command command = AiPurePursuit.Step(route, pose, ref progress, settings, drive);
            drove.widest = Mathf.Max(drove.widest, command.offRoute);
            drove.hardest = Mathf.Max(drove.hardest, Mathf.Max(Mathf.Abs(command.throttle), Mathf.Abs(command.turn)));
            drove.topSpeed = Mathf.Max(drove.topSpeed, Mathf.Abs(robot.speed));
            drove.rolledPast = Mathf.Max(drove.rolledPast, Vector2.Dot(robot.position - end, inbound));
            if (command.arrived && Mathf.Abs(robot.speed) < 0.2f)
            {
                drove.arrived = true;
                drove.seconds = step * dt;
                break;
            }
            robot.Step(command, drive, dt);
        }
        drove.endsOff = (robot.position - end).magnitude;
        drove.headingOff = Vector2.Angle(Heading(robot.heading), inbound);
        return drove;
    }

    private static void AMadeUpRobotFollowsARoute()
    {
        var settings = new AiPurePursuit.Settings();
        Vector2 start = new Vector2(2.3f, -4.1f);
        Vector2 corner = start + Heading(20f) * 12f;
        var bent = new List<Vector2> { start, corner, corner + Heading(70f) * 9f };

        // Set off pointing 35 degrees wide of the route, and once more pointing straight away from it.
        foreach (float wide in new[] { 35f, 180f })
        {
            Drove d = DriveMadeUp(bent, 20f - wide, settings);
            string how = $"starting {wide} degrees off a route with a 50-degree corner in it, the made-up robot";
            Hold(d.arrived, $"{how} never arrived (it ended {d.endsOff:F2} units from the end)");
            Hold(d.endsOff <= settings.settleWithin + 0.05f, $"{how} stopped {d.endsOff:F2} units from the end of its route");
            Hold(d.widest < 1f, $"{how} got {d.widest:F2} units off its route");
            Hold(d.rolledPast < 0.5f, $"{how} rolled {d.rolledPast:F2} units past the end");
            Hold(d.headingOff < 15f, $"{how} arrived pointing {d.headingOff:F0} degrees off the way its route came in");
            Hold(d.hardest <= 1f, $"{how} was sent a command of {d.hardest:F2}, beyond full stick");
        }

        // The long straight: it gets up to speed, and still stops at the end.
        var straight = new List<Vector2> { start, start + Heading(20f) * 30f };
        Drove fast = DriveMadeUp(straight, 20f, settings);
        Hold(fast.arrived && fast.topSpeed > 0.8f * V3.topSpeed,
            $"down a clear 30-unit straight the made-up robot should get near its top speed and arrive (it reached {fast.topSpeed:F1} of {V3.topSpeed}, arrived: {fast.arrived})");
        Hold(fast.rolledPast < 0.5f && fast.endsOff <= settings.settleWithin + 0.05f,
            $"from {fast.topSpeed:F1} units/s the made-up robot should stop at the end of its route; it rolled {fast.rolledPast:F2} past and ended {fast.endsOff:F2} off");

        // THE CONTROL. Told it can brake far harder than this robot can, the follower leaves its
        // braking too late and the same robot goes straight past the end. If it did not, "rolled
        // past by less than half a unit" above would be something this made-up robot always says.
        var late = new AiPurePursuit.Settings { approachDecel = 200f };
        Drove overshot = DriveMadeUp(straight, 20f, late);
        Hold(overshot.rolledPast > 1f,
            $"CONTROL: braking far too late, the made-up robot should roll well past the end of its route, but it only went {overshot.rolledPast:F2} units past");
    }

    // --- The real fields ------------------------------------------------------------------------

    private static int OnTheFields(out int routes, out int corridors)
    {
        int scenes = 0;
        routes = 0;
        corridors = 0;
        string restoreTo = SceneManager.GetActiveScene().path;
        try
        {
            foreach (string scenePath in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
            {
                // A lite field that has not been generated yet is not a failure.
                if (!File.Exists(scenePath)) continue;
                OnField(EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single), ref routes, ref corridors);
                scenes++;
            }
            ValidationUtil.Assert(scenes > 0, "no field scene exists to plan a route on");
        }
        finally
        {
            // A field scene is never saved from here, and a menu run is not left looking at another scene.
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return scenes;
    }

    private static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);

    // The world box round everything solid on `thing`.
    private static Bounds SolidBounds(GameObject thing)
    {
        Collider[] colliders = thing.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).ToArray();
        if (colliders.Length == 0) return new Bounds(thing.transform.position, Vector3.zero);
        Bounds b = colliders[0].bounds;
        foreach (Collider c in colliders) b.Encapsulate(c.bounds);
        return b;
    }

    // Does a lane as wide as the robot's body, laid down `path`, touch anything fixed? Asked of PhysX
    // directly, one robot-width box at a time, and of nothing the grid knows: this is the check ON
    // the grid. "Fixed" is spelled out again here for the same reason — a wall, a goal, a match
    // loader; not a robot, and not a cup.
    private static string LaneTouches(List<Vector2> path, float halfWidth, float bottom, float top)
    {
        var half = new Vector3(halfWidth, (top - bottom) * 0.5f, 0.125f);
        for (int i = 1; i < path.Count; i++)
        {
            Vector2 a = path[i - 1], b = path[i];
            float length = (b - a).magnitude;
            if (length < 1e-4f) continue;
            Quaternion facing = Quaternion.LookRotation(new Vector3(b.x - a.x, 0f, b.y - a.y), Vector3.up);
            int steps = Mathf.CeilToInt(length / 0.25f);
            for (int k = 0; k <= steps; k++)
            {
                Vector2 p = Vector2.Lerp(a, b, (float)k / steps);
                foreach (Collider hit in Physics.OverlapBox(new Vector3(p.x, (top + bottom) * 0.5f, p.y), half, facing, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (hit.attachedArticulationBody != null) continue;
                    Rigidbody body = hit.attachedRigidbody;
                    if (body != null && (!body.isKinematic || GamePiece.IsPiece(body.gameObject))) continue;
                    return $"'{hit.transform.parent?.name}/{hit.name}' at ({p.x:F2}, {p.y:F2})";
                }
            }
        }
        return null;
    }

    private static void OnField(Scene scene, ref int routes, ref int corridors)
    {
        string name = scene.name;
        Physics.SyncTransforms();

        // The test AI robot's own body and spot, from the tool that puts it there.
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        AiRobotSpawner spawner = AddTestAiRobot.Add(scene, out _, out _);
        RobotSpawner playerSpawner = AddTestAiRobot.FindPlayerSpawner(scene);
        var so = new SerializedObject(spawner);
        Bounds stands = AddTestAiRobot.PlacedFootprint(prefab, so.FindProperty("spawnPosition").vector3Value,
            so.FindProperty("spawnEuler").vector3Value, playerSpawner);
        var player = new SerializedObject(playerSpawner);
        Bounds playerStands = AddTestAiRobot.PlacedFootprint(prefab, player.FindProperty("spawnPosition").vector3Value,
            player.FindProperty("spawnEuler").vector3Value, playerSpawner);
        Physics.SyncTransforms();
        // It stands square to the field, so the short side of its footprint is its width.
        float halfWidth = Mathf.Min(stands.extents.x, stands.extents.z);
        float bottom = stands.min.y + 0.15f, top = stands.max.y;

        var settings = new GameObject("AiNavigationValidation settings") { hideFlags = HideFlags.HideAndDontSave };
        AiDriver defaults = settings.AddComponent<AiDriver>();
        float clearance = defaults.clearance, cellSize = defaults.cellSize, pieceCost = defaults.pieceCost;
        Object.DestroyImmediate(settings);

        AiNavGrid grid = AiNavGrid.FromScene(halfWidth + clearance, cellSize, bottom, top);
        Hold(grid != null, $"{name}: no planning grid could be built — the scene has no Perimeter/WallColliders");
        Vector2 aiSpot = Flat(stands.center), playerSpot = Flat(playerStands.center);

        RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);
        Vector2 centre = new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
        GoalStackMagnet[] goals = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<GoalStackMagnet>()).ToArray();
        Hold(goals.Length > 0, $"{name}: the field has no goals to plan round");

        // Round every goal, out along the four ways its flat faces point. `radius` is how close the
        // middle of the robot may come to something fixed: its half-width and its clearance.
        float radius = halfWidth + clearance;
        float needs = radius * 2f + cellSize;
        foreach (GoalStackMagnet goal in goals)
        {
            Bounds g = SolidBounds(goal.gameObject);
            Vector2 at = Flat(g.center);
            Hold(grid.IsBlocked(at), $"{name}: the middle of goal '{goal.name}' is not blocked");

            foreach ((float gap, Vector2 face, Vector2 outward) in new[]
                     {
                         (g.min.x - minX, new Vector2(g.min.x, at.y), Vector2.left), (maxX - g.max.x, new Vector2(g.max.x, at.y), Vector2.right),
                         (g.min.z - minZ, new Vector2(at.x, g.min.z), Vector2.down), (maxZ - g.max.z, new Vector2(at.x, g.max.z), Vector2.up),
                     })
            {
                if (gap < needs) continue; // no room for a robot between this face and the wall

                // Open floor starts about where the robot's side would just clear the goal. Not
                // nearer than a quarter of a cell short of that (the robot would touch), and not
                // further than a cell and a half beyond it, which is as wide as growing whole cells
                // can err. Walked out towards the wall — so where the wall is only just far enough
                // away for a robot to pass, a gap that had shut would have no open floor to find, and
                // this is the check that it has not.
                //
                // The face is found with a ray, low down where every goal has its outer wall: the
                // corner of a goal's bounding box is not somewhere the goal is.
                Vector2 surface = face;
                var origin = new Vector3(at.x + outward.x * 8f, bottom + 0.1f, at.y + outward.y * 8f);
                foreach (RaycastHit ray in Physics.RaycastAll(origin, new Vector3(-outward.x, 0f, -outward.y), 8f, ~0, QueryTriggerInteraction.Ignore))
                    if (ray.collider.transform.IsChildOf(goal.transform) && ray.distance < Vector2.Dot(Flat(origin) - surface, outward))
                        surface = Flat(ray.point);
                float step = cellSize * 0.1f, starts = 0f;
                while (starts < gap && grid.IsBlocked(surface + outward * starts)) starts += step;
                Hold(starts >= radius - cellSize * 0.5f - 0.02f && starts <= radius + cellSize * 1.5f + step + 0.02f,
                    $"{name}: open floor starts {starts:F2} units out from goal '{goal.name}' towards the wall {gap:F2} units away; " +
                    $"it should start between {radius - cellSize * 0.5f:F2} and {radius + cellSize * 1.5f:F2} out — the robot's half-width and its clearance are {radius:F2}");
                if (gap <= needs + 2f) corridors++;
            }
        }

        Hold(!grid.IsBlocked(aiSpot) && !grid.IsBlocked(playerSpot),
            $"{name}: the spot a robot spawns on should be somewhere a robot can stand (AI spot blocked: {grid.IsBlocked(aiSpot)}, player's: {grid.IsBlocked(playerSpot)})");

        var path = new List<Vector2>();
        var straight = new List<Vector2>();

        // The Drive Target the menu item adds for watching the robot by hand: somewhere a robot can
        // stand, with something in the way, so that pressing Play shows a route that bends. And one
        // of them, however many times it is asked for.
        AddTestAiRobot.Add(scene, out _, out _, true);
        AiRobotSpawner again = AddTestAiRobot.Add(scene, out _, out _, true);
        Transform[] targets = spawner.GetComponentsInChildren<Transform>(true).Where(t => t.name == AddTestAiRobot.DriveTargetName).ToArray();
        Hold(again == spawner && targets.Length == 1 &&
             new SerializedObject(spawner).FindProperty("driveTarget").objectReferenceValue == targets[0],
            $"{name}: asked twice for a drive target, the test AI robot's spawner should hold one '{AddTestAiRobot.DriveTargetName}' of its own; it has {targets.Length}");
        Vector2 targetAt = Flat(targets[0].position);
        Hold(!grid.IsBlocked(targetAt), $"{name}: the drive target at ({targetAt.x:F2}, {targetAt.y:F2}) is not somewhere a robot can stand");
        Hold(grid.FindPath(aiSpot, targetAt, path) && path.Count > 2,
            $"{name}: the route from the AI robot's spot to its drive target should have to bend round something; it has {path.Count} points");
        string onTheWay = LaneTouches(path, halfWidth, bottom, top);
        Hold(onTheWay == null, $"{name}: a robot driving to its drive target would touch {onTheWay}");
        routes++;

        foreach (GoalStackMagnet goal in goals)
        {
            Bounds g = SolidBounds(goal.gameObject);
            Vector2 at = Flat(g.center);

            // Straight through the goal, from 6 units one side of it to 6 units the other: the first
            // line through it, trying every 30 degrees, that has open floor at both ends.
            bool tried = false;
            for (int i = 0; i < 6 && !tried; i++)
            {
                Vector2 line = Heading(i * 30f + 10f), from = at + line * 6f, to = at - line * 6f;
                if (grid.IsBlocked(from) || grid.IsBlocked(to)) continue;
                tried = true;
                Hold(grid.FindPath(from, to, path), $"{name}: no route was found past goal '{goal.name}'");
                Hold(path.Count > 2, $"{name}: the route past goal '{goal.name}' is a straight line through it");
                string touched = LaneTouches(path, halfWidth, bottom, top);
                Hold(touched == null, $"{name}: a robot driving the route past goal '{goal.name}' would touch {touched}");
                // THE CONTROL: the straight line through the same goal, which the lane check must see hit it.
                straight.Clear();
                straight.Add(from);
                straight.Add(to);
                Hold(LaneTouches(straight, halfWidth, bottom, top) != null,
                    $"{name}: the lane check found nothing in the way of a straight line through goal '{goal.name}', so it would not notice a route that hit one");
                routes++;
            }
            Hold(tried, $"{name}: no line through goal '{goal.name}' has open floor at both ends, so no route past it was tried");
        }

        // From where the AI robot spawns to where the player's does, which is the length of the field.
        Hold(grid.FindPath(aiSpot, playerSpot, path), $"{name}: no route from the AI robot's spot to the player's");
        string hit = LaneTouches(path, halfWidth, bottom, top);
        Hold(hit == null, $"{name}: a robot driving from the AI robot's spot to the player's would touch {hit}");
        routes++;

        // A cup on the floor: priced, and gone round.
        Rigidbody cup = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Rigidbody>())
            .Where(r => !r.isKinematic && r.name.StartsWith("Cup", StringComparison.Ordinal) && SolidBounds(r.gameObject).min.y < bottom)
            .OrderBy(r => (Flat(SolidBounds(r.gameObject).center) - centre).sqrMagnitude).FirstOrDefault();
        Hold(cup != null, $"{name}: there is no cup standing on the floor to plan round");
        Vector2 cupAt = Flat(SolidBounds(cup.gameObject).center);
        grid.PriceLoosePieces(halfWidth, pieceCost, bottom, top);
        Hold(Mathf.Approximately(grid.ExtraCost(cupAt), pieceCost), $"{name}: the floor under cup '{cup.name}' costs {grid.ExtraCost(cupAt)} extra, not {pieceCost}");
        // A line through the cup with nothing else on it, found by trying directions.
        bool crossed = false;
        for (int i = 0; i < 12 && !crossed; i++)
        {
            Vector2 d = Heading(i * 30f + 15f), from = cupAt + d * 5f, to = cupAt - d * 5f;
            grid.PriceLoosePieces(halfWidth, 0f, bottom, top);
            if (!grid.FindPath(from, to, straight) || straight.Count != 2) continue; // something fixed is on this line
            Hold(Mathf.Approximately(grid.ExtraCost(cupAt), 0f) && Nearest(straight, cupAt) < 0.05f,
                $"{name}: with pieces costing nothing, the route should be the straight line through cup '{cup.name}'");
            grid.PriceLoosePieces(halfWidth, pieceCost, bottom, top);
            if (grid.ExtraCost(from) > 0f || grid.ExtraCost(to) > 0f) continue; // another piece at one end
            Hold(grid.FindPath(from, to, path) && Nearest(path, cupAt) >= halfWidth,
                $"{name}: the route past cup '{cup.name}' comes within {Nearest(path, cupAt):F2} units of its middle; the robot is {halfWidth:F2} wide each side");
            crossed = true;
        }
        Hold(crossed, $"{name}: no clear line through cup '{cup.name}' was found to try a route along");

        // A cup being CARRIED is kinematic (IntakePull holds it that way). It must not be taken for
        // part of the field — a grid built at that moment would keep an obstacle where it was. And
        // the same body under another name IS one, which is what shows the rule is about the piece.
        grid.CellAt(cupAt, out int cx, out int cz);
        cup.isKinematic = true;
        AiNavGrid carrying = AiNavGrid.FromScene(halfWidth + clearance, cellSize, bottom, top);
        Hold(!carrying.IsSolid(cx, cz), $"{name}: a cup that is being carried was built into the planning grid as part of the field");
        string was = cup.name;
        cup.name = "Crate";
        AiNavGrid crated = AiNavGrid.FromScene(halfWidth + clearance, cellSize, bottom, top);
        cup.name = was;
        cup.isKinematic = false;
        Hold(crated.IsSolid(cx, cz), $"{name}: CONTROL: a fixed (kinematic) body that is not a game piece should be part of the field");
    }

    // --- The driver's rules ---------------------------------------------------------------------

    // Anything that moves a body other than by commanding the drivetrain.
    private static readonly Regex WritesMotion = new Regex(
        @"\.(position|rotation|localPosition|localRotation|eulerAngles|linearVelocity|angularVelocity|velocity)\s*=[^=]" +
        @"|\b(TeleportRoot|SetPositionAndRotation|MovePosition|MoveRotation|AddForce|AddTorque|AddRelativeForce|SetDriveTargetVelocity|SetDriveTarget)\s*\(");

    private static void DriverIsHeldToItsRules(out int files)
    {
        // Before the drivetrain, or every command is one physics step stale.
        int driver = typeof(AiDriver).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        int motor = typeof(RobotMotorController).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        Hold(driver < motor,
            $"AiDriver runs at execution order {driver} and RobotMotorController at {motor}: the driver has to come first, or its command is used a step late");

        // Every AI robot gets a driver, and exactly one.
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        GameObject robot = Object.Instantiate(prefab);
        robot.hideFlags = HideFlags.HideAndDontSave;
        try
        {
            Hold(robot.GetComponentsInChildren<AiDriver>(true).Length == 0, "a robot straight off its prefab should have no AiDriver");
            AiRobot.MakeAi(robot);
            AiRobot.MakeAi(robot);
            Hold(robot.GetComponentsInChildren<AiDriver>(true).Length == 1 && robot.GetComponent<AiDriver>() != null,
                $"an AI robot should have one AiDriver, on its root; it has {robot.GetComponentsInChildren<AiDriver>(true).Length}");
        }
        finally { Object.DestroyImmediate(robot); }

        // The AI drives through SetManualInput and nothing else.
        Hold(WritesMotion.IsMatch("root.transform.position = p;") && WritesMotion.IsMatch("body.AddForce(push);") &&
             WritesMotion.IsMatch("root.linearVelocity=v;") && !WritesMotion.IsMatch("if (a.position == b) motor.SetManualInput(0f, 0f);"),
            "the scan for code that moves a body directly does not recognise the things it is looking for");
        string[] sources = Directory.GetFiles(AiFolder, "*.cs", SearchOption.AllDirectories);
        files = sources.Length;
        Hold(files >= 3, $"expected the AI's driving code under {AiFolder}, found {files} file(s)");
        Hold(sources.Any(f => File.ReadAllText(f).Contains("SetManualInput(")),
            $"nothing under {AiFolder} calls SetManualInput, so the scan is not looking at the code that drives the robot");
        foreach (string file in sources)
        {
            string[] lines = File.ReadAllLines(file);
            var offending = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string code = lines[i];
                int comment = code.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) code = code.Substring(0, comment);
                if (WritesMotion.IsMatch(code)) offending.Add($"line {i + 1}: {lines[i].Trim()}");
            }
            Hold(offending.Count == 0,
                $"{file} moves a body directly ({string.Join("; ", offending)}). The AI drives through RobotMotorController.SetManualInput only.");
        }
    }
}
