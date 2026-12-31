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

// Headless checks of how an AI robot finds its way and follows it (slices 1b to 1d of
// Docs/Autonomous-Opponents.md): AiNavGrid, AiPurePursuit, and the rules AiDriver, AiPickup and
// AiScore are held to.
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
//   - Reaching:  the last few units onto a cup. A route is cut off short of the cup it leads to,
//                where it should be; the reach steers the MOUTH at the cup and not the middle of the
//                robot, turns round first for a cup behind it, brakes for the cup, and a made-up
//                robot's mouth ends up over the cup from five different starts.
//   - Backing:   a point of the robot BEHIND its wheels is backed over its target: the throttle
//                is turned round and the turn is not, and a made-up robot's tail ends up over a
//                spot from five different starts, never having rolled forwards to get there.
//   - Driver:    AiDriver runs before the drivetrain, and no file of the AI's driving writes a
//                transform or a velocity.
//   - Pickup:    AiPickup runs before AiDriver, picks the intake at the floor, refuses what it
//                cannot pick up and says why, and never drives the robot or grabs a piece itself.
//   - Scoring:   AiScore runs before AiDriver, finds the scoring intake, the lift and the wrist,
//                refuses what it cannot score and says why, and never lets go of a piece itself.
//                And the two questions it asks of the game: where a piece would sit on a goal,
//                whether it is sitting there yet, and what an intake holds, bottom first.
//
// What this cannot see is a real robot on real tyres. That is AiDriveSessionValidation,
// AiPickupSessionValidation and AiScoreSessionValidation, all Play sessions: this says the route is
// right and the arithmetic is right, those say the robot got there, came away holding the cup, and
// left it on the goal.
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
        RobotsCostFloor();
        FollowerArithmetic();
        AMadeUpRobotFollowsARoute();
        TheLastFewUnits();
        AMadeUpRobotReaches();
        AMadeUpRobotBacksUp();
        AMadeUpRobotSwings();
        WhichSideItScoresFrom();
        int scenes = OnTheFields(out int routes, out int corridors);
        DriverIsHeldToItsRules(out int files);
        PickupIsHeldToItsRules();
        WhatScoringAsksOfTheGame();
        ScoreIsHeldToItsRules();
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

    // The floor round another robot (slice 4d), by hand: a robot 2 long each way and 1 to each side at (10, 10),
    // facing along x, on an empty floor of 0.5 cells.
    private static void RobotsCostFloor()
    {
        var body = new AiBlockTask.Footprint { Middle = new Vector2(10f, 10f), Forward = Vector2.right, Ahead = 2f, Behind = 2f, Side = 1f };
        Hold(AiNavGrid.Off(body, new Vector2(11f, 10.5f)) == 0f && Mathf.Abs(AiNavGrid.Off(body, new Vector2(13f, 10f)) - 1f) < 1e-4f &&
             Mathf.Abs(AiNavGrid.Off(body, new Vector2(10f, 8f)) - 1f) < 1e-4f && Mathf.Abs(AiNavGrid.Off(body, new Vector2(15f, 15f)) - 5f) < 1e-4f,
            "how far a point is from a robot's footprint comes out wrong");
        Vector2 sweep = new Vector2(0f, 4f);
        Hold(AiNavGrid.OffSwept(body, sweep, new Vector2(10f, 14f)) == 0f && Mathf.Abs(AiNavGrid.OffSwept(body, sweep, new Vector2(10f, 16f)) - 1f) < 1e-4f &&
             Mathf.Abs(AiNavGrid.OffSwept(body, sweep, new Vector2(10f, 8f)) - 1f) < 1e-4f,
            "a robot on the move should be measured from where it is and from everywhere it is about to be");

        var grid = new AiNavGrid(Vector2.zero, new Vector2(20f, 20f), 0.5f);
        grid.AddCost(body, sweep, 1.5f, 7f);
        grid.AddCost(body, Vector2.zero, 1.5f, 3f);
        int wrong = 0;
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                Vector2 at = grid.CellCentre(x, z);
                if (grid.ExtraCost(at) != (AiNavGrid.OffSwept(body, sweep, at) <= 1.5f ? 7f : 0f) || grid.IsBlocked(x, z)) wrong++;
            }
        Hold(wrong == 0, $"the floor within reach of a robot on the move should cost, the dearer price winning, and none of it be shut ({wrong} cells are wrong)");
        var path = new List<Vector2>();
        Hold(grid.FindPath(new Vector2(4f, 12f), new Vector2(16f, 12f), path) && path.Count > 2, "a route should go round a robot standing on the straight line");
        Hold(grid.FindPath(new Vector2(4f, 12f), body.Middle, path) && (path[path.Count - 1] - body.Middle).magnitude < 0.01f,
            "a route to where a robot stands should still be found: its floor costs, it is not shut");

        Hold(AiDriver.SegmentsApart(new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(2f, -1f), new Vector2(2f, 1f)) == 0f &&
             Mathf.Abs(AiDriver.SegmentsApart(new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(0f, 2f), new Vector2(4f, 3f)) - 2f) < 1e-4f &&
             Mathf.Abs(AiDriver.SegmentsApart(new Vector2(0f, 0f), new Vector2(4f, 0f), new Vector2(7f, 4f), new Vector2(9f, 9f)) - 5f) < 1e-4f,
            "how far apart two ways ahead pass comes out wrong");
    }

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
        // Driving skill caps a route, and only a route: a Reach (lining up, pushing, backing off) is as fast as ever.
        Hold(Mathf.Abs(AiPurePursuit.SpeedLimit(route, 2f, settings, drive, 0.5f) - cruise * 0.5f) < 1e-3f,
            "capped at half, the robot should be allowed half its full speed on an open stretch");
        var on = new AiPurePursuit.Pose { position = start + along * 5f, forward = along, speed = 5f };
        var gone = new AiPurePursuit.Progress { along = 5f };
        float full = AiPurePursuit.Step(route, on, ref gone, settings, drive).throttle;
        float half = AiPurePursuit.Step(route, on, ref gone, settings, drive, 0.5f).throttle;
        Hold(full > 0.99f && Mathf.Abs(half - 0.5f) < 1e-3f, $"on an open stretch the throttle should be full, and half capped at half ({full:F2}, {half:F2})");
        Hold(AiDriver.RouteShare(1f) == 1f && AiDriver.RouteShare(2f) == 1f, "at full driving skill a trip should be reckoned exactly as before");
        Hold(AiDriver.RouteShare(0f) == AiDriver.RouteShare(AiDriver.LeastSkill) && AiDriver.RouteShare(0f) > 0.5f,
            $"below the least driving skill it should be reckoned at the least ({AiDriver.RouteShare(0f):F2})");
        // The trips measured 12-30: seconds at each skill against 18.5 at full.
        foreach ((float skill, float took) in new[] { (0.75f, 20.1f), (0.5f, 20.3f), (0.35f, 23f), (0.25f, 26.9f) })
            Hold(Mathf.Abs(AiDriver.RouteShare(skill) - 18.5f / took) < 0.05f,
                $"at driving skill {skill} a trip should be reckoned at {18.5f / took:F2} of the speed, as measured; it is {AiDriver.RouteShare(skill):F2}");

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

    // --- The last few units ---------------------------------------------------------------------

    // Where 654V_v3's floor intake has its mouth: this far to the right of the middle of its wheels,
    // and this far ahead. Measured in AiPickupSessionValidation; here it is only a point that is not
    // on the robot's centre line, so that steering the POINT and steering the ROBOT differ.
    private static readonly Vector2 Mouth = new Vector2(0.1f, 1.32f);
    // Where the piece it is about to score hangs from the middle of the robot's wheels, wrist turned:
    // behind them (measured on 654V_v3 in a Play session).
    private static readonly Vector2 Tail = new Vector2(-0.01f, -2.28f);

    private static float ToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 leg = b - a;
        float t = leg.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, leg) / leg.sqrMagnitude) : 0f;
        return (a + leg * t - p).magnitude;
    }

    private static void TheLastFewUnits()
    {
        AiPurePursuit.Drive drive = V3;
        var settings = new AiPurePursuit.Settings();
        Vector2 start = new Vector2(2.3f, -4.1f), along = Heading(20f), across = new Vector2(along.y, -along.x);

        // --- A route cut off short of what it leads to.
        Vector2 cup = start + along * 10f;
        var route = new List<Vector2> { start, cup };
        AiPurePursuit.StopShort(route, cup, 4f);
        Hold(route.Count == 2 && route[0] == start && (route[1] - (start + along * 6f)).magnitude < 1e-3f,
            $"a 10-unit straight to a cup, stopped 4 short, should end 6 units along it; it ends {Vector2.Dot(route[route.Count - 1] - start, along):F3} along, {(route[route.Count - 1] - cup).magnitude:F3} from the cup");

        // A corner nearer the cup than that: the cut goes back past it, onto the leg before, and
        // the distance is to the CUP, not along the route.
        Vector2 corner = start + along * 10f;
        cup = corner + across * 3f;
        route = new List<Vector2> { start, corner, cup };
        AiPurePursuit.StopShort(route, cup, 5f);
        Hold(route.Count == 2 && Mathf.Abs((route[1] - cup).magnitude - 5f) < 1e-3f && ToSegment(route[1], start, corner) < 1e-3f &&
             Mathf.Abs(Vector2.Dot(route[1] - start, along) - 6f) < 1e-3f,
            $"a route that turns a corner 3 units before its cup, stopped 5 short, should end on the leg before the corner, 5 units from the cup; " +
            $"it has {route.Count} points and ends {(route[route.Count - 1] - cup).magnitude:F3} from the cup");

        // A cup the route does not end at (the planner ends a route at the nearest floor a robot can stand on).
        Vector2 end = start + along * 10f;
        cup = end + across * 2f + along * 1f;
        route = new List<Vector2> { start, end };
        AiPurePursuit.StopShort(route, cup, 5f);
        Hold(route.Count == 2 && Mathf.Abs((route[1] - cup).magnitude - 5f) < 1e-3f && ToSegment(route[1], start, end) < 1e-3f,
            $"a route that ends beside its cup, stopped 5 short of the CUP, should end on the route 5 units from the cup; it ends {(route[route.Count - 1] - cup).magnitude:F3} from it");

        // Already further away than that, or asked for nothing: left alone.
        route = new List<Vector2> { start, end };
        AiPurePursuit.StopShort(route, end + along * 7f, 5f);
        Hold(route.Count == 2 && route[1] == end, "a route that ends 7 units from its cup, stopped 5 short, should not be cut at all");
        AiPurePursuit.StopShort(route, end, 0f);
        Hold(route.Count == 2 && route[1] == end, "a route stopped 0 short should not be cut at all");
        // ...including one that passes its cup at that distance or more on the way and carries on:
        // it is where the route ENDS that has to be far enough away, not its nearest point.
        route = new List<Vector2> { start, end };
        AiPurePursuit.StopShort(route, start + along * 5f + across * 6f, 5f);
        Hold(route.Count == 2 && route[1] == end,
            $"a route that passes 6 units from its cup half-way along and ends further off, stopped 5 short, should not be cut at all; it ends {Vector2.Dot(route[route.Count - 1] - start, along):F2} along");

        // Never further away than that anywhere: the robot is already too close, and stays put.
        route = new List<Vector2> { start, start + along * 1f, start + along * 1f + across * 1f };
        AiPurePursuit.StopShort(route, start + along * 2f, 5f);
        Hold(route.Count == 1 && route[0] == start,
            $"a route that is within 5 units of its cup from start to end, stopped 5 short, should be cut down to where the robot stands; it has {route.Count} points");

        // --- The turn for a yaw rate, put through the SHIPPED mix, yaws the robot at that rate.
        foreach (float yaw in new[] { 0.3f, -1.2f, 2.5f })
            foreach (float throttle in new[] { 0f, 0.15f, 0.5f })
            {
                float turn = AiPurePursuit.TurnForYaw(yaw, throttle, drive);
                if (Mathf.Abs(turn) > 1f) continue;
                float rate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
                RobotMotorController.MixArcade(throttle, turn * rate, out float l, out float r);
                float driven = (l - r) * drive.topSpeed / (2f * drive.halfTrack);
                Hold(Mathf.Abs(driven - yaw) < 1e-3f,
                    $"asked to yaw at {yaw} rad/s at throttle {throttle}, the turn command {turn:F3} yaws at {driven:F4} through RobotMotorController's mix");
            }

        // --- One step of a reach. The robot stands at `start` pointing along `along`; `at` is where
        // the cup is from the middle of its wheels, (to the right, ahead).
        AiPurePursuit.Command Reach(Vector2 at, Vector2 point, float speed = 3f, float yawRate = 0f, AiPurePursuit.Settings with = null)
        {
            var pose = new AiPurePursuit.Pose { position = start, forward = along, yawRate = yawRate };
            return AiPurePursuit.Reach(pose, point, start + across * at.x + along * at.y, speed, with ?? settings, drive);
        }

        // It is the MOUTH that is steered at the cup. A cup dead ahead of the mouth: straight on.
        AiPurePursuit.Command c = Reach(new Vector2(Mouth.x, 5f), Mouth);
        Hold(!c.arrived && c.throttle > 0.05f && Mathf.Abs(c.turn) < 0.01f,
            $"a cup dead ahead of the mouth should be rolled straight at (throttle {c.throttle:F2}, turn {c.turn:F3})");
        Hold((c.aim - (start + along * 5f)).magnitude < 1e-3f && c.offRoute < 1e-3f,
            $"...steering the middle of the wheels at the point the mouth's offset to the side puts them: the cup, moved back across by {Mouth.x}");
        c = Reach(new Vector2(Mouth.x + 0.8f, 5f), Mouth);
        Hold(!c.arrived && c.turn > 0.05f && Mathf.Abs(c.offRoute - 0.8f) < 1e-3f,
            $"a cup 0.8 to the RIGHT of the mouth's line should be turned right towards (turn {c.turn:F2}, would pass {c.offRoute:F2} wide)");
        c = Reach(new Vector2(Mouth.x - 0.8f, 5f), Mouth);
        Hold(!c.arrived && c.turn < -0.05f,
            $"a cup 0.8 to the LEFT of the mouth's line should be turned left towards (turn {c.turn:F2})");
        // ...and not the middle of the robot: with a mouth well off to one side, a cup dead ahead of
        // the WHEELS is to the left of the mouth, and one dead ahead of the mouth is not to either side.
        var offset = new Vector2(0.7f, Mouth.y);
        c = Reach(new Vector2(0f, 5f), offset);
        Hold(c.turn < -0.05f,
            $"with its mouth 0.7 to the right of its centre line, a robot with a cup dead ahead of its WHEELS should turn left to bring the mouth onto it (turn {c.turn:F2})");

        // Level with the cup: there. A little short of it: braking for it like the end of a route.
        c = Reach(new Vector2(Mouth.x, Mouth.y - 0.01f), Mouth);
        Hold(c.arrived && c.throttle == 0f && c.turn == 0f, "with its mouth level with the cup the robot should be told it has arrived, with the brake on");
        c = Reach(new Vector2(Mouth.x, Mouth.y + 0.05f), Mouth);
        Hold(!c.arrived && Mathf.Abs(c.speedLimit * c.speedLimit / (2f * settings.approachDecel) - 0.05f) < 1e-3f,
            $"0.05 units short of the cup the robot is allowed {c.speedLimit:F2} units/s, which at {settings.approachDecel} units/s^2 stops in {c.speedLimit * c.speedLimit / (2f * settings.approachDecel):F3}");
        // Straight at it, it rolls at the speed it was told it may, however far there is to go.
        foreach (float speed in new[] { 1.5f, 3f, 6f })
        {
            c = Reach(new Vector2(Mouth.x, 12f), Mouth, speed);
            Hold(Mathf.Abs(c.speedLimit - speed) < 1e-3f && Mathf.Abs(c.throttle * drive.topSpeed - speed) < 0.01f,
                $"told to reach at no more than {speed} units/s for a cup dead ahead, the robot asks for {c.throttle * drive.topSpeed:F2}");
        }

        // The further off the cup is, the less speed it is allowed; far enough off, it only turns.
        float last = float.PositiveInfinity;
        foreach (float degrees in new[] { 5f, 15f, 25f })
        {
            c = Reach(new Vector2(Mouth.x + 5f * Mathf.Tan(degrees * Mathf.Deg2Rad), 5f), Mouth);
            Hold(c.speedLimit > 0f && c.speedLimit < last && c.turn > 0.05f,
                $"reaching for a cup {degrees} degrees off, the robot should be allowed some speed, less than for one less far off (allowed {c.speedLimit:F2}, turn {c.turn:F2})");
            last = c.speedLimit;
        }
        c = Reach(new Vector2(Mouth.x + 5f * Mathf.Tan(35f * Mathf.Deg2Rad), 5f), Mouth);
        Hold(!c.arrived && c.speedLimit == 0f && c.throttle == 0f && c.turn > 0.05f,
            $"reaching for a cup 35 degrees off — more than the {settings.reachTurnOnly} it rolls for — the robot should turn where it stands (throttle {c.throttle:F3}, turn {c.turn:F2})");

        // The speed it is told is the speed of its FASTER side, through the SHIPPED mix: turning as
        // it rolls must not take the outside of the turn over it. Wherever the cup is, and whether
        // or not the robot is yet turning as fast as it was asked.
        bool rolledWhileTurning = false;
        foreach (float degrees in new[] { -20f, -6f, -2f, 0f, 1f, 3f, 8f, 14f })
            foreach (float share in new[] { 0f, 0.5f, 1f })
            {
                Vector2 at = new Vector2(Mouth.x + 6f * Mathf.Tan(degrees * Mathf.Deg2Rad), 6f);
                c = Reach(at, Mouth, 3f, share * settings.reachGain * degrees * Mathf.Deg2Rad);
                float rate = RobotMotorController.TurnRateFor(c.throttle, drive.pivotRate, drive.movingRate);
                RobotMotorController.MixArcade(c.throttle, c.turn * rate, out float l, out float r);
                float faster = Mathf.Max(Mathf.Abs(l), Mathf.Abs(r)) * drive.topSpeed;
                // Only where it is rolling at all: turning where it stands, there is no forward speed to keep down.
                Hold(c.throttle == 0f || faster <= 3f + 1e-3f,
                    $"reaching at no more than 3 units/s for a cup {degrees} degrees off, the faster side of the robot is driven at {faster:F2} (throttle {c.throttle:F3}, turn {c.turn:F2})");
                rolledWhileTurning |= c.throttle > 0.02f && Mathf.Abs(c.turn) > 0.05f;
            }
        Hold(rolledWhileTurning, "none of those reaches both rolled and turned, so none of them tested the speed of the faster side");

        // A cup BEHIND the robot is not a cup it has already passed: it turns round for it.
        c = Reach(new Vector2(0.6f, -4f), Mouth);
        Hold(!c.arrived && c.throttle == 0f && c.turn > 0.5f,
            $"a cup behind the robot and a little to its right should be turned right for, on the spot (arrived {c.arrived}, throttle {c.throttle:F2}, turn {c.turn:F2})");
        c = Reach(new Vector2(-0.6f, -4f), Mouth);
        Hold(!c.arrived && c.throttle == 0f && c.turn < -0.5f,
            $"a cup behind the robot and a little to its left should be turned left for, on the spot (arrived {c.arrived}, throttle {c.throttle:F2}, turn {c.turn:F2})");
        // Nor is one beside its nose, level with the mouth but well outside it.
        c = Reach(new Vector2(3f, Mouth.y - 0.3f), Mouth);
        Hold(!c.arrived && c.throttle == 0f && c.turn > 0.5f,
            $"a cup 3 units to the right of the mouth, level with it, has not been reached: the robot should turn towards it (arrived {c.arrived}, turn {c.turn:F2})");

        // --- A point BEHIND the wheels is backed over its target. A spot dead astern of the tail:
        // straight back at it.
        c = Reach(new Vector2(Tail.x, -7f), Tail);
        Hold(!c.arrived && c.throttle < -0.05f && Mathf.Abs(c.turn) < 0.01f,
            $"a spot dead astern of the robot's tail should be backed straight onto (throttle {c.throttle:F2}, turn {c.turn:F3})");
        Hold((c.aim - (start - along * 7f)).magnitude < 1e-3f && c.offRoute < 1e-3f,
            "...steering the middle of the wheels at the point the tail's offset to the side puts them");
        // To swing its TAIL to the right the robot turns its nose LEFT. A turn command is the same
        // turn whichever end is leading: it is only the throttle that is turned round.
        c = Reach(new Vector2(Tail.x + 0.8f, -7f), Tail);
        Hold(!c.arrived && c.throttle <= 0f && c.turn < -0.05f && Mathf.Abs(c.offRoute - 0.8f) < 1e-3f,
            $"a spot astern and 0.8 to the RIGHT of the tail's line should be backed towards turning LEFT (throttle {c.throttle:F2}, turn {c.turn:F2}, would pass {c.offRoute:F2} wide)");
        c = Reach(new Vector2(Tail.x - 0.8f, -7f), Tail);
        Hold(!c.arrived && c.throttle <= 0f && c.turn > 0.05f,
            $"a spot astern and 0.8 to the LEFT of the tail's line should be backed towards turning RIGHT (throttle {c.throttle:F2}, turn {c.turn:F2})");
        // It is the POINT that is steered, as it is for the mouth: with a point 0.7 to the right of
        // its centre line, a spot dead astern of the WHEELS is to that point's left.
        c = Reach(new Vector2(0f, -7f), new Vector2(0.7f, Tail.y));
        Hold(!c.arrived && c.turn > 0.05f,
            $"with the point it is backing in 0.7 to the right of its centre line, a robot with the spot dead astern of its WHEELS should turn right to swing that point left onto it (turn {c.turn:F2})");
        // And the top-up reads the robot's turning the right way round: one already turning as fast
        // as it was asked gets less turn than one not turning at all.
        Vector2 asternLeft = new Vector2(Tail.x - 1f, -7f);
        float asked = settings.reachGain * Mathf.Atan2(1f, 7f);
        float idle = Reach(asternLeft, Tail).turn, already = Reach(asternLeft, Tail, 3f, asked).turn;
        Hold(idle > already + 0.05f && already > 0f,
            $"backing, a robot not yet turning should be given more turn ({idle:F2}) than one already turning at the rate asked ({already:F2})");
        // Level with it: there. A little short of it: braking for it.
        c = Reach(new Vector2(Tail.x, Tail.y + 0.01f), Tail);
        Hold(c.arrived && c.throttle == 0f && c.turn == 0f, "with its tail level with the spot the robot should be told it has arrived, with the brake on");
        c = Reach(new Vector2(Tail.x, Tail.y - 0.05f), Tail);
        Hold(!c.arrived && c.throttle < 0f && Mathf.Abs(c.speedLimit * c.speedLimit / (2f * settings.approachDecel) - 0.05f) < 1e-3f,
            $"0.05 units short of the spot, backing, the robot is allowed {c.speedLimit:F2} units/s, which at {settings.approachDecel} units/s^2 stops in {c.speedLimit * c.speedLimit / (2f * settings.approachDecel):F3}");
        foreach (float speed in new[] { 1.5f, 2f, 4f })
        {
            c = Reach(new Vector2(Tail.x, -14f), Tail, speed);
            Hold(Mathf.Abs(c.speedLimit - speed) < 1e-3f && Mathf.Abs(c.throttle * drive.topSpeed + speed) < 0.01f,
                $"told to back at no more than {speed} units/s onto a spot dead astern, the robot asks for {c.throttle * drive.topSpeed:F2}");
        }
        // A spot AHEAD of the robot is not one its tail has passed: it turns round for it, the short way.
        c = Reach(new Vector2(0.6f, 4f), Tail);
        Hold(!c.arrived && c.throttle == 0f && c.turn < -0.5f,
            $"to bring its tail over a spot ahead of it and a little to its right, the robot should turn LEFT on the spot (arrived {c.arrived}, throttle {c.throttle:F2}, turn {c.turn:F2})");
        c = Reach(new Vector2(-0.6f, 4f), Tail);
        Hold(!c.arrived && c.throttle == 0f && c.turn > 0.5f,
            $"to bring its tail over a spot ahead of it and a little to its left, the robot should turn RIGHT on the spot (arrived {c.arrived}, throttle {c.throttle:F2}, turn {c.turn:F2})");

        // The top-up: a robot already turning as fast as it was asked gets less turn than one that is not turning.
        Vector2 offRight = new Vector2(Mouth.x + 1f, 5f);
        float wanted = settings.reachGain * Mathf.Atan2(1f, 5f);
        float lazy = Reach(offRight, Mouth).turn, keeping = Reach(offRight, Mouth, 3f, wanted).turn;
        Hold(lazy > keeping + 0.05f && keeping > 0f,
            $"a robot not yet turning should be given more turn ({lazy:F2}) than one already turning at the rate asked ({keeping:F2})");
    }

    private struct Reached
    {
        public bool arrived;
        public float seconds, wide, beyond, topSpeed, hardest;
        public float forwards, backwards;   // the fastest it rolled each way
    }

    // The made-up robot reaches for a cup that is `at` (to the right, ahead) of where it starts.
    // `wide` and `beyond` are where its MOUTH ended up from the cup: across its heading, and along it.
    private static Reached ReachMadeUp(Vector2 at, float speed, AiPurePursuit.Settings settings) =>
        ReachMadeUp(at, speed, settings, Mouth);

    // ...or with any other `point` of itself: `beyond` is then along the way that point was
    // travelling, which for a point behind the wheels is backwards.
    private static Reached ReachMadeUp(Vector2 at, float speed, AiPurePursuit.Settings settings, Vector2 Mouth)
    {
        AiPurePursuit.Drive drive = V3;
        var robot = new MadeUpRobot { position = new Vector2(2.3f, -4.1f), heading = 20f };
        Vector2 along = Heading(20f), across = new Vector2(along.y, -along.x);
        Vector2 cup = robot.position + across * at.x + along * at.y;
        var reached = new Reached();
        const float dt = ValidationUtil.StepSeconds;
        for (int step = 0; step < 2000; step++)
        {
            var pose = new AiPurePursuit.Pose
            {
                position = robot.position, forward = Heading(robot.heading), speed = robot.speed, yawRate = robot.yawRate,
            };
            AiPurePursuit.Command command = AiPurePursuit.Reach(pose, Mouth, cup, speed, settings, drive);
            reached.hardest = Mathf.Max(reached.hardest, Mathf.Max(Mathf.Abs(command.throttle), Mathf.Abs(command.turn)));
            reached.topSpeed = Mathf.Max(reached.topSpeed, Mathf.Abs(robot.speed));
            reached.forwards = Mathf.Max(reached.forwards, robot.speed);
            reached.backwards = Mathf.Max(reached.backwards, -robot.speed);
            if (command.arrived && Mathf.Abs(robot.speed) < 0.2f)
            {
                reached.arrived = true;
                reached.seconds = step * dt;
                break;
            }
            robot.Step(command, drive, dt);
        }
        Vector2 forward = Heading(robot.heading), right = new Vector2(forward.y, -forward.x);
        Vector2 off = robot.position + right * Mouth.x + forward * Mouth.y - cup;
        reached.wide = Mathf.Abs(Vector2.Dot(off, right));
        reached.beyond = Vector2.Dot(off, forward) * (Mouth.y < 0f ? -1f : 1f);
        return reached;
    }

    private static void AMadeUpRobotReaches()
    {
        var settings = new AiPurePursuit.Settings();
        const float speed = 3f;
        foreach ((Vector2 at, string where) in new[]
                 {
                     (new Vector2(0.1f, 6f), "dead ahead"), (new Vector2(2f, 6f), "ahead and 2 units to the right"),
                     (new Vector2(-2.5f, 5f), "ahead and 2.5 units to the left"), (new Vector2(0.5f, -4f), "behind it"),
                     (new Vector2(4f, 1f), "beside it"),
                 })
        {
            Reached r = ReachMadeUp(at, speed, settings);
            string how = $"reaching for a cup {where}, the made-up robot";
            Hold(r.arrived, $"{how} never got its mouth level with it (it ended {r.wide:F2} wide and {-r.beyond:F2} short)");
            Hold(r.wide < 0.2f, $"{how} ended with the cup {r.wide:F2} units to one side of the middle of its mouth");
            Hold(r.beyond > -0.05f && r.beyond < 0.4f, $"{how} ended with its mouth {r.beyond:F2} units beyond the cup");
            Hold(r.topSpeed <= speed * 1.1f, $"{how} reached {r.topSpeed:F2} units/s, told to keep to {speed}");
            Hold(r.hardest <= 1f, $"{how} was sent a command of {r.hardest:F2}, beyond full stick");
        }

        // THE CONTROL. With no turning towards the cup, the same reach for the cup off to the right
        // goes wide of it. If it did not, "within 0.2 of the middle of its mouth" above would be
        // something this made-up robot says wherever the cup is.
        var blind = new AiPurePursuit.Settings { reachGain = 0f };
        Reached missed = ReachMadeUp(new Vector2(2f, 6f), speed, blind);
        Hold(missed.wide > 1f || !missed.arrived,
            $"CONTROL: never turning towards it, the made-up robot should miss a cup 2 units to its right; it ended {missed.wide:F2} wide (arrived: {missed.arrived})");
    }

    private static void AMadeUpRobotBacksUp()
    {
        var settings = new AiPurePursuit.Settings();
        const float speed = 2f;
        foreach ((Vector2 at, string where) in new[]
                 {
                     (new Vector2(0f, -7f), "dead astern"), (new Vector2(2f, -7f), "astern and 2 units to the right"),
                     (new Vector2(-2.5f, -6f), "astern and 2.5 units to the left"), (new Vector2(0.5f, 5f), "ahead of it"),
                     (new Vector2(5f, -1f), "beside it"),
                 })
        {
            Reached r = ReachMadeUp(at, speed, settings, Tail);
            string how = $"backing its tail onto a spot {where}, the made-up robot";
            Hold(r.arrived, $"{how} never got its tail level with it (it ended {r.wide:F2} wide and {-r.beyond:F2} short)");
            Hold(r.wide < 0.2f, $"{how} ended with the spot {r.wide:F2} units to one side of its tail");
            Hold(r.beyond > -0.05f && r.beyond < 0.4f, $"{how} ended with its tail {r.beyond:F2} units beyond the spot");
            Hold(r.topSpeed <= speed * 1.1f, $"{how} reached {r.topSpeed:F2} units/s, told to keep to {speed}");
            Hold(r.hardest <= 1f, $"{how} was sent a command of {r.hardest:F2}, beyond full stick");
            // BACKED there. Rolling forwards to a spot and ending with the tail over it is not what
            // was asked, and not something a robot with a goal in the way could do.
            Hold(r.backwards > 1f && r.forwards < 0.2f,
                $"{how} should have rolled backwards to get there and never forwards (fastest backwards {r.backwards:F2} units/s, forwards {r.forwards:F2})");
        }

        // THE CONTROL, as for the mouth: with no turning towards it, a spot astern and off to one
        // side is missed.
        var blind = new AiPurePursuit.Settings { reachGain = 0f };
        Reached missed = ReachMadeUp(new Vector2(2f, -7f), speed, blind, Tail);
        Hold(missed.wide > 1f || !missed.arrived,
            $"CONTROL: never turning towards it, the made-up robot should miss a spot astern and 2 units to its right; it ended {missed.wide:F2} wide (arrived: {missed.arrived})");
    }

    // --- The real fields ------------------------------------------------------------------------

    // AiPurePursuit.Swing: standing, its tail turned onto a point 0.15 to one side, as AiScore does
    // with the piece hanging 2.3 behind the wheels.
    private static (bool arrived, float side, float moved, float turned, float seconds) SwingMadeUp(float startSide, AiPurePursuit.Settings settings, float within, in AiPurePursuit.Drive drive)
    {
        var robot = new MadeUpRobot { position = new Vector2(1.7f, 3.2f), heading = -35f };
        Vector2 along = Heading(-35f), right = new Vector2(along.y, -along.x), start = robot.position;
        Vector2 target = robot.position + along * Tail.y + right * (Tail.x + startSide);
        const float dt = ValidationUtil.StepSeconds;
        float seconds = float.NaN;
        for (int step = 0; step < 1000; step++)
        {
            var pose = new AiPurePursuit.Pose { position = robot.position, forward = Heading(robot.heading), speed = robot.speed, yawRate = robot.yawRate };
            AiPurePursuit.Command command = AiPurePursuit.Swing(pose, Tail, target, within, 10f, settings, drive);
            if (command.arrived) { seconds = step * dt; break; }
            robot.Step(command, drive, dt);
        }
        Vector2 f = Heading(robot.heading), r = new Vector2(f.y, -f.x);
        Vector2 to = target - robot.position, point = f * Tail.y + r * Tail.x;
        float side = Mathf.Abs(Vector2.SignedAngle(point, to)) * Mathf.Deg2Rad * point.magnitude;
        return (!float.IsNaN(seconds), side, (robot.position - start).magnitude, Mathf.DeltaAngle(-35f, robot.heading), seconds);
    }

    private static void AMadeUpRobotSwings()
    {
        var settings = new AiPurePursuit.Settings();
        AiPurePursuit.Drive drive = V3;
        const float within = 0.04f;
        foreach (float side in new[] { 0.15f, -0.15f, 0.06f })
        {
            var s = SwingMadeUp(side, settings, within, drive);
            string how = $"turning on the spot to bring its tail onto a point {side:+0.00;-0.00} to its side, the made-up robot";
            Hold(s.arrived, $"{how} never arrived (ended {s.side:F3} to the side after {s.turned:F1} degrees)");
            Hold(s.side <= within, $"{how} ended {s.side:F3} to the side, told within {within}");
            Hold(s.moved < 0.05f, $"{how} moved {s.moved:F3} units: it is to turn where it stands");
            // A point to the RIGHT of its tail is brought over by turning the tail right: the nose left.
            Hold(Mathf.Sign(s.turned) == -Mathf.Sign(side) && Mathf.Abs(s.turned) < 8f, $"{how} turned {s.turned:F1} degrees");
        }

        // Turning, and turning fast enough that it will coast into line: let go. In line but still
        // turning: not there yet.
        var coasting = drive; coasting.spinCoast = 0.4f;
        Vector2 aim = new Vector2(0f, -2.3f), ahead = new Vector2(0f, 1f);
        float lean = 0.05f / 2.3f;   // radians: the tail 0.05 to the left of the point
        var turning = new AiPurePursuit.Pose { position = Vector2.zero, forward = ahead, yawRate = -lean / 0.4f };
        Vector2 target = new Vector2(Mathf.Sin(lean), -Mathf.Cos(lean)) * 2.3f;
        AiPurePursuit.Command lettingGo = AiPurePursuit.Swing(turning, aim, target, 0.01f, 10f, settings, coasting);
        Hold(!lettingGo.arrived && lettingGo.turn == 0f,
            $"turning towards the point at {turning.yawRate * Mathf.Rad2Deg:F1} degrees/s, about to coast onto it, Swing should let go (turn {lettingGo.turn:F2}, arrived {lettingGo.arrived})");
        var spinning = new AiPurePursuit.Pose { position = Vector2.zero, forward = ahead, yawRate = 0.2f };
        AiPurePursuit.Command inLine = AiPurePursuit.Swing(spinning, aim, aim, 0.01f, 10f, settings, coasting);
        Hold(!inLine.arrived, "in line with the point but still turning at 11 degrees/s, Swing should not count it as there");

        // THE CONTROL: with no turn at all for a small error, it never gets there. If it did, the
        // made-up robot would arrive without Swing doing anything.
        var none = new AiPurePursuit.Settings { pivotGain = 0f, pivotMinTurn = 0f };
        var c = SwingMadeUp(0.15f, none, within, drive);
        Hold(!c.arrived && c.side > 0.1f, $"CONTROL: with no turn, the made-up robot should stay 0.15 off the point; it ended {c.side:F3} off (arrived {c.arrived})");
    }

    // AiScore.ComeInFrom: which side of a goal it scores from, given which way the top of the stack
    // leans. Its tail stops it short of the middle, so it must not come in with the place beyond it.
    private static void WhichSideItScoresFrom()
    {
        const float allowed = 0.02f;
        Vector2 straight = new Vector2(0.6f, 0.8f), across = new Vector2(straight.y, -straight.x);
        Hold(AiScore.ComeInFrom(straight, straight * 0.1f, allowed) == straight, "a stack leaning TOWARDS the robot should not send it round the goal");
        Hold(AiScore.ComeInFrom(straight, across * 0.1f, allowed) == straight, "a stack leaning across the robot's way in should not send it round the goal");
        Hold(AiScore.ComeInFrom(straight, -straight * 0.015f, allowed) == straight, "a place 0.015 beyond the middle, within 0.02, should not send it round the goal");
        foreach ((Vector2 lean, string what) in new[]
                 {
                     (-straight * 0.1f, "0.1 straight away from it"), (-straight * 0.06f + across * 0.03f, "0.06 away and 0.03 across"),
                     (-straight * 0.03f - across * 0.1f, "0.03 away and 0.1 across the other way"),
                 })
        {
            Vector2 side = AiScore.ComeInFrom(straight, lean, allowed);
            float beyond = -Vector2.Dot(lean, side), turned = Vector2.Angle(straight, side);
            float tightest = Vector2.Angle(straight, lean) - Mathf.Acos(Mathf.Clamp(-allowed / lean.magnitude, -1f, 1f)) * Mathf.Rad2Deg;
            Hold(Mathf.Abs(side.magnitude - 1f) < 1e-4f && beyond <= allowed,
                $"with the stack leaning {what}, it should come in from a side the place is no more than {allowed} beyond; it would be {beyond:F3} beyond");
            Hold(turned < tightest + 25f, $"with the stack leaning {what}, it went {turned:F0} degrees round the goal where {tightest:F0} would have done");
            // Round the near way: on the side of the lean that `straight` is already on.
            Hold(Mathf.Sign(Vector2.SignedAngle(lean, side)) == Mathf.Sign(Vector2.SignedAngle(lean, straight)),
                $"with the stack leaning {what}, it went round the far way");
        }
        // THE CONTROL: allowing any lean, it never goes round, however far the stack leans.
        Hold(AiScore.ComeInFrom(straight, -straight * 0.1f, 1f) == straight, "CONTROL: allowed a whole unit of lean, it should come in straight");
    }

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

        // The test AI robot's own body and spot, from the tool that puts it there. A FRESH one, the
        // way every validator asks for it: a field scene can have been saved with a test robot in
        // it, with a cup to fetch and somewhere to take it, and a validator's robot has to stand
        // still. So that this does not hang on how the scene was last saved, it is given one first.
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        AiRobotSpawner saved = AddTestAiRobot.Add(scene, out _, out _, true, true, true);
        var had = new SerializedObject(saved);
        Hold(had.FindProperty("driveTarget").objectReferenceValue != null && had.FindProperty("pickUp").objectReferenceValue != null &&
             had.FindProperty("scoreOn").objectReferenceValue != null,
            $"{name}: asked for all three, the tool should give the test AI robot a drive target, a cup to fetch and a goal to score on");
        AiRobotSpawner spawner = AddTestAiRobot.AddFresh(scene, out _);
        RobotSpawner playerSpawner = AddTestAiRobot.FindPlayerSpawner(scene);
        var so = new SerializedObject(spawner);
        int aiSpawners = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<AiRobotSpawner>(true)).Count();
        Hold(aiSpawners == 1 && so.FindProperty("driveTarget").objectReferenceValue == null && so.FindProperty("pickUp").objectReferenceValue == null &&
             so.FindProperty("scoreOn").objectReferenceValue == null,
            $"{name}: a fresh test AI robot, asked for on a field that already had one with a drive target, a cup to fetch and a goal, should be the only one there and " +
            $"have none of them — a validator's robot has to stand still (AI robot spawners in the scene: {aiSpawners}, " +
            $"drive target {(so.FindProperty("driveTarget").objectReferenceValue != null ? "set" : "none")}, cup {(so.FindProperty("pickUp").objectReferenceValue != null ? "set" : "none")}, " +
            $"goal {(so.FindProperty("scoreOn").objectReferenceValue != null ? "set" : "none")})");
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
        GoalStack[] goals = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<GoalStack>()).ToArray();
        Hold(goals.Length > 0, $"{name}: the field has no goals to plan round");

        // Round every goal, out along the four ways its flat faces point. `radius` is how close the
        // middle of the robot may come to something fixed: its half-width and its clearance.
        float radius = halfWidth + clearance;
        float needs = radius * 2f + cellSize;
        foreach (GoalStack goal in goals)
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

        foreach (GoalStack goal in goals)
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

        // The cup the menu item gives the test robot to fetch is that one — found here by this
        // file's own reading of "a loose cup standing on the floor, nearest the middle" — and asking
        // again does not change it, nor swap out a piece somebody has chosen since.
        AddTestAiRobot.Add(scene, out _, out _, false, true);
        AddTestAiRobot.Add(scene, out _, out _, false, true);
        var fetch = new SerializedObject(spawner);
        Hold(fetch.FindProperty("pickUp").objectReferenceValue == cup,
            $"{name}: the test AI robot should be given cup '{cup.name}' to fetch, the loose cup on the floor nearest the middle of the field; " +
            $"it was given '{(fetch.FindProperty("pickUp").objectReferenceValue != null ? fetch.FindProperty("pickUp").objectReferenceValue.name : "nothing")}'");
        // ON THE FLOOR is part of that: lifted two units, as if it stood on a goal, the same cup is
        // no longer the one chosen.
        var middle = new Vector3(centre.x, 0f, centre.y);
        Hold(AddTestAiRobot.CupToFetch(scene, middle) == cup, $"{name}: asked directly, the tool should choose cup '{cup.name}' to fetch");
        cup.transform.position += Vector3.up * 2f;
        Rigidbody whenRaised = AddTestAiRobot.CupToFetch(scene, middle);
        cup.transform.position -= Vector3.up * 2f;
        Physics.SyncTransforms();
        Hold(whenRaised != null && whenRaised != cup,
            $"{name}: with cup '{cup.name}' lifted off the floor, the tool should choose another cup to fetch; it chose '{(whenRaised != null ? whenRaised.name : "none")}'");

        Rigidbody other = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Rigidbody>())
            .First(r => r != cup && GamePiece.IsPiece(r.gameObject));
        fetch.FindProperty("pickUp").objectReferenceValue = other;
        fetch.ApplyModifiedPropertiesWithoutUndo();
        AddTestAiRobot.Add(scene, out _, out _, false, true);
        Hold(new SerializedObject(spawner).FindProperty("pickUp").objectReferenceValue == other,
            $"{name}: a test AI robot that already has a piece to fetch ('{other.name}') should keep it when the tool is run again");

        // The goal the menu item gives it to score that cup on is the nearest one a cup goes on — a
        // goal with a pin on top, as a cup goes over a pin — found here by where the goals' own
        // colliders are and what is standing in them, not by the anchors and the seat the tool reads.
        // A goal somebody has chosen since is kept. UNLESS a pin stands in that cup (12-13): the cup comes in WITH it,
        // and the pin lands first (IntakePull), so the goal is the nearest one a pin goes in, one with no pin on top.
        fetch.FindProperty("pickUp").objectReferenceValue = cup;
        fetch.ApplyModifiedPropertiesWithoutUndo();
        Rigidbody pinIn = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Rigidbody>())
            .FirstOrDefault(r => r != cup && r.name.StartsWith("Pin", StringComparison.Ordinal) &&
                                 (Flat(r.worldCenterOfMass) - cupAt).magnitude < 0.5f && r.worldCenterOfMass.y > cup.worldCenterOfMass.y);
        var standing = new List<Rigidbody>();
        GoalStack[] takeIt = goals.Where(g =>
        {
            g.SeatedPieces(standing);
            bool pinOnTop = standing.Count > 0 && standing[standing.Count - 1].name.StartsWith("Pin", StringComparison.Ordinal);
            return pinIn != null ? !pinOnTop : pinOnTop;
        }).ToArray();
        string wants = pinIn != null ? $"with no pin on top, for '{pinIn.name}' standing in the cup, which lands first" : "with a pin on top, for a cup to go over";
        GoalStack nearest = takeIt.OrderBy(g => (Flat(SolidBounds(g.gameObject).center) - cupAt).sqrMagnitude).FirstOrDefault();
        Hold(goals.Length >= 3 && nearest != null,
            $"{name}: expected at least three goals on the field and one {wants}; found {goals.Length} goals, {takeIt.Length} of them");
        AddTestAiRobot.Add(scene, out _, out _, false, false, true);
        var scores = new SerializedObject(spawner);
        Hold(scores.FindProperty("scoreOn").objectReferenceValue == nearest,
            $"{name}: the test AI robot should be given goal '{nearest?.name}' to score on, the one {wants} nearest cup '{cup.name}'; " +
            $"it was given '{(scores.FindProperty("scoreOn").objectReferenceValue != null ? scores.FindProperty("scoreOn").objectReferenceValue.name : "nothing")}'");
        GoalStack another = goals.First(g => g != nearest);
        scores.FindProperty("scoreOn").objectReferenceValue = another;
        scores.ApplyModifiedPropertiesWithoutUndo();
        AddTestAiRobot.Add(scene, out _, out _, false, false, true);
        Hold(new SerializedObject(spawner).FindProperty("scoreOn").objectReferenceValue == another,
            $"{name}: a test AI robot that already has a goal to score on ('{another.name}') should keep it when the tool is run again");

        // The way AiScore goes to it: the route to the goal, cut off short by how far back it
        // stands to raise its lift plus the room it lines up in. That is somewhere the robot can
        // stand, that far from the goal, and nothing fixed is touched on the way.
        var scorer = new GameObject("AiNavigationValidation score") { hideFlags = HideFlags.HideAndDontSave };
        AiScore numbers = scorer.AddComponent<AiScore>();
        float standBack = numbers.raiseAt + numbers.lineUpRoom;
        Object.DestroyImmediate(scorer);
        Vector2 goalAt = Flat(SolidBounds(nearest.gameObject).center);
        Hold(grid.FindPath(aiSpot, goalAt, path) && path.Count >= 2,
            $"{name}: there should be a route from the AI robot's spot towards goal '{nearest.name}'");
        AiPurePursuit.StopShort(path, goalAt, standBack);
        Vector2 standsOff = path[path.Count - 1];
        Hold(path.Count >= 2 && Mathf.Abs((standsOff - goalAt).magnitude - standBack) < 0.01f && !grid.IsBlocked(standsOff),
            $"{name}: stopped {standBack:F2} short of goal '{nearest.name}', the route should end that far from it on floor a robot can stand on; " +
            $"it ends {(standsOff - goalAt).magnitude:F2} away (blocked there: {grid.IsBlocked(standsOff)})");
        string toGoal = LaneTouches(path, halfWidth, bottom, top);
        Hold(toGoal == null, $"{name}: a robot driving up to where it stands back from goal '{nearest.name}' would touch {toGoal}");
        routes++;

        // The way AiPickup goes to it: the route TO the cup — priced like any other piece, which
        // does not stop a route ending on it — cut off short by the room it lines up in, plus how far
        // ahead of its wheels this robot's mouth is. That is somewhere the robot can stand, that
        // far from the cup, and nothing fixed is touched on the way.
        var picker = new GameObject("AiNavigationValidation pickup") { hideFlags = HideFlags.HideAndDontSave };
        float standOff = picker.AddComponent<AiPickup>().lineUp + Mouth.y;
        Object.DestroyImmediate(picker);
        Hold(grid.FindPath(aiSpot, cupAt, path) && (path[path.Count - 1] - cupAt).magnitude < cellSize,
            $"{name}: the route to cup '{cup.name}' should end at the cup; it ends {(path.Count > 0 ? (path[path.Count - 1] - cupAt).magnitude : -1f):F2} units from it");
        AiPurePursuit.StopShort(path, cupAt, standOff);
        Vector2 standsBack = path[path.Count - 1];
        Hold(path.Count >= 2 && Mathf.Abs((standsBack - cupAt).magnitude - standOff) < 0.01f && !grid.IsBlocked(standsBack),
            $"{name}: stopped {standOff:F2} short of cup '{cup.name}', the route should end that far from it on floor a robot can stand on; " +
            $"it ends {(standsBack - cupAt).magnitude:F2} away (blocked there: {grid.IsBlocked(standsBack)})");
        string approaching = LaneTouches(path, halfWidth, bottom, top);
        Hold(approaching == null, $"{name}: a robot driving up to cup '{cup.name}' would touch {approaching}");
        routes++;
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

        // Two robots of one size on one field share its fixed obstacles, found once (slice 4c), and nothing else.
        int built = AiNavGrid.FieldsBuilt;
        AiNavGrid one = AiNavGrid.OfField(halfWidth + clearance, cellSize, bottom, top);
        AiNavGrid two = AiNavGrid.OfField(halfWidth + clearance, cellSize, bottom, top + 0.01f);
        Hold(one != null && two != null && one != two && one.SharesFieldWith(two) && AiNavGrid.FieldsBuilt == built + 1,
            $"{name}: two robots of one size should plan on the same fixed obstacles, found once (found {AiNavGrid.FieldsBuilt - built} times)");
        int differ = 0;
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
                if (one.IsBlocked(x, z) != grid.IsBlocked(x, z) || one.IsSolid(x, z) != grid.IsSolid(x, z)) differ++;
        Hold(differ == 0 && one.Width == grid.Width && one.Height == grid.Height && one.Min == grid.Min,
            $"{name}: the shared obstacles should be the ones a robot finds for itself ({differ} cells differ)");
        one.ClearCost();
        two.ClearCost();
        one.AddCost(aiSpot, 2f, 4f);
        Hold(one.ExtraCost(aiSpot) == 4f && two.ExtraCost(aiSpot) == 0f,
            $"{name}: floor one robot prices should cost another nothing (got {one.ExtraCost(aiSpot)} and {two.ExtraCost(aiSpot)})");
        bool refused = false;
        try { one.SetSolid(cx, cz, true); } catch (System.InvalidOperationException) { refused = true; }
        Hold(refused, $"{name}: a robot should not be able to change the obstacles it shares");
        AiNavGrid wide = AiNavGrid.OfField(halfWidth + clearance + 1f, cellSize, bottom, top);
        Hold(!wide.SharesFieldWith(one) && AiNavGrid.FieldsBuilt == built + 2,
            $"{name}: a robot a unit wider should have obstacles of its own");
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

        // Where something is from the robot, the way Reach wants it: (to its right, ahead of it). On
        // a driver with no drivetrain to read, which stands where its transform does and faces its +Z.
        var stand = new GameObject("AiNavigationValidation driver") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            stand.transform.SetPositionAndRotation(new Vector3(3f, 0.4f, -2f), Quaternion.Euler(0f, 30f, 0f));
            Vector2 from = stand.AddComponent<AiDriver>().BodyPoint(stand.transform.position + stand.transform.forward * 2f + stand.transform.right * 0.5f + Vector3.up * 3f);
            Hold((from - new Vector2(0.5f, 2f)).magnitude < 1e-3f,
                $"a point 0.5 to the right of a robot and 2 ahead of it should be (0.5, 2) from it; AiDriver.BodyPoint says ({from.x:F3}, {from.y:F3})");
        }
        finally { Object.DestroyImmediate(stand); }

        // And only the driver sends that command. Anything else that wants the robot moved asks the driver.
        string[] commanders = sources.Where(f => CodeOf(f).Contains("SetManualInput(")).Select(Path.GetFileName).ToArray();
        Hold(commanders.Length == 1 && commanders[0] == "AiDriver.cs",
            $"only AiDriver.cs should command the drivetrain; SetManualInput is called from {string.Join(", ", commanders)}");
    }

    // A source file with its comments taken out.
    private static string CodeOf(string file) =>
        string.Join("\n", File.ReadAllLines(file).Select(line =>
        {
            int comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line.Substring(0, comment) : line;
        }));

    // --- The pickup's rules ---------------------------------------------------------------------

    // Taking hold of a piece, or letting go of one, other than by running the intake's motor.
    private static readonly Regex GrabsDirectly = new Regex(
        @"\b(TryCapture|TakeHandoffs|EjectOneNow|ScoreDrop)\s*\(|\.isKinematic\s*=[^=]|\.enabled\s*=[^=]");

    private static Rigidbody MadeUpPiece(string name, Vector3 at, List<GameObject> made)
    {
        var piece = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
        piece.transform.position = at;
        piece.AddComponent<BoxCollider>().size = Vector3.one * 0.6f;
        made.Add(piece);
        return piece.AddComponent<Rigidbody>();
    }

    private static void PickupIsHeldToItsRules()
    {
        // Before the driver, which is before the drivetrain: the reach it asks for is driven the same step.
        int pickup = typeof(AiPickup).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        int driver = typeof(AiDriver).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        Hold(pickup < driver, $"AiPickup runs at execution order {pickup} and AiDriver at {driver}: the pickup has to come first, or the reach it asks for is driven a step late");

        // It moves the robot through AiDriver and takes the piece through the intake's motor.
        string source = CodeOf(Path.Combine(AiFolder, "AiPickup.cs"));
        Hold(GrabsDirectly.IsMatch("intake.TryCapture(piece);") && GrabsDirectly.IsMatch("piece.isKinematic = true;") &&
             !GrabsDirectly.IsMatch("if (piece.isKinematic == false) intake.intakeMotor.SetInput(1f);"),
            "the scan for code that grabs a piece directly does not recognise the things it is looking for");
        Hold(source.Contains("intakeMotor.SetInput(") && source.Contains("driver.Reach(") && source.Contains("driver.DriveTo("),
            "AiPickup.cs should run the intake's motor and ask AiDriver for a route and a reach; the scan cannot find it doing so");
        Match grabs = GrabsDirectly.Match(source);
        Hold(!grabs.Success, $"AiPickup.cs takes hold of a piece itself ('{grabs.Value}'). It works the intake through its motor, as a player's button does, and the intake does the grabbing.");

        var made = new List<GameObject>();
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        GameObject robot = Object.Instantiate(prefab);
        robot.hideFlags = HideFlags.HideAndDontSave;
        made.Add(robot);
        IntakePull[] intakes = robot.GetComponentsInChildren<IntakePull>();
        try
        {
            Physics.SyncTransforms();
            Hold(robot.GetComponentsInChildren<AiPickup>(true).Length == 0, "a robot straight off its prefab should have no AiPickup");
            AiRobot.MakeAi(robot);
            AiRobot.MakeAi(robot);
            AiPickup picker = robot.GetComponent<AiPickup>();
            Hold(robot.GetComponentsInChildren<AiPickup>(true).Length == 1 && picker != null,
                $"an AI robot should have one AiPickup, on its root; it has {robot.GetComponentsInChildren<AiPickup>(true).Length}");
            Hold(picker.State == AiPickup.PickupState.Idle, "an AiPickup nobody has asked anything of should be idle");

            // The intake at the floor is the one this robot calls its ground intake — found by where
            // its mouth is, checked against the name its builder gave the motor.
            foreach (IntakePull intake in intakes) intake.logEvents = false;
            RobotMechanisms.Mechanism ground = robot.GetComponent<RobotMechanisms>().mechanisms.FirstOrDefault(m => m.displayName == "GroundIntake");
            IntakePull floor = AiPickup.FloorIntake(robot);
            Hold(intakes.Length == 2 && ground != null && floor != null && floor.intakeMotor == ground.motor,
                $"of this robot's {intakes.Length} intakes, the one at the floor should be the one on its GroundIntake motor; AiPickup chose '{(floor != null ? floor.name : "none")}'");
            IntakePull upper = intakes.First(i => i != floor);
            Hold(floor.MouthCentre.y < upper.MouthCentre.y - 0.5f,
                $"the floor intake's mouth ({floor.MouthCentre.y:F2}) should be well below the other one's ({upper.MouthCentre.y:F2})");

            // What it will not set off for, and why.
            Hold(!picker.PickUp(null) && picker.State == AiPickup.PickupState.Failed && picker.Why == AiPickup.Failure.NotAPiece,
                $"asked to pick up nothing, AiPickup should refuse as NotAPiece; it said {picker.State}/{picker.Why}");
            Rigidbody crate = MadeUpPiece("Crate", new Vector3(30f, 0f, 30f), made);
            Hold(!picker.PickUp(crate) && picker.Why == AiPickup.Failure.NotAPiece,
                $"asked to pick up a crate, AiPickup should refuse as NotAPiece; it said {picker.State}/{picker.Why}");

            Rigidbody theirs = MadeUpPiece("CupTheirs", new Vector3(30f, 0f, 32f), made);
            Hold(upper.TryCapture(theirs), "the validator could not put a cup in the robot's other intake");
            Hold(!picker.PickUp(theirs) && picker.State == AiPickup.PickupState.Failed && picker.Why == AiPickup.Failure.Taken,
                $"asked to pick up a cup another intake is carrying, AiPickup should refuse as Taken; it said {picker.State}/{picker.Why}");

            Rigidbody ours = MadeUpPiece("CupOurs", new Vector3(30f, 0f, 34f), made);
            Hold(floor.TryCapture(ours), "the validator could not put a cup in the robot's floor intake");
            Hold(picker.PickUp(ours) && picker.State == AiPickup.PickupState.Holding && picker.Why == AiPickup.Failure.None,
                $"asked to pick up the cup its floor intake is already carrying, AiPickup should say it is Holding it; it said {picker.State}/{picker.Why}");

            while (floor.HeldCount < floor.maxHeld)
                Hold(floor.TryCapture(MadeUpPiece("CupFill" + floor.HeldCount, new Vector3(30f, 0f, 36f + floor.HeldCount), made)),
                    "the validator could not fill the robot's floor intake");
            Rigidbody loose = MadeUpPiece("CupLoose", new Vector3(30f, 0f, 42f), made);
            Hold(!picker.PickUp(loose) && picker.State == AiPickup.PickupState.Failed && picker.Why == AiPickup.Failure.Full,
                $"asked to pick up a cup with its floor intake full ({floor.HeldCount} of {floor.maxHeld}), AiPickup should refuse as Full; it said {picker.State}/{picker.Why}");
            Hold(picker.Target == loose, "AiPickup should name the piece it was last asked for as its Target, even one it refused");

            // And a robot with no intake at all.
            var bare = new GameObject("No intake") { hideFlags = HideFlags.HideAndDontSave };
            made.Add(bare);
            bare.AddComponent<AiDriver>();
            AiPickup none = bare.AddComponent<AiPickup>();
            Hold(AiPickup.FloorIntake(bare) == null && !none.PickUp(loose) && none.Why == AiPickup.Failure.NoIntake,
                $"a robot with no intake, asked to pick up a cup, should refuse as NoIntake; it said {none.State}/{none.Why}");
        }
        finally
        {
            // Let go of everything, so no intake's list of what is being carried outlives its robot.
            foreach (IntakePull intake in intakes)
                while (intake != null && intake.EjectOneNow()) { }
            foreach (GameObject thing in made) Object.DestroyImmediate(thing);
        }
    }

    // --- Scoring's rules ------------------------------------------------------------------------

    // A goal with nothing but its stack anchor, at `at`: what the reader reads is where pieces are,
    // so no colliders are needed to ask it questions.
    private static GoalStack MadeUpGoal(string name, Vector3 at, List<GameObject> made)
    {
        var goal = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
        goal.transform.position = at;
        var anchor = new GameObject("GoalStackAnchor") { hideFlags = HideFlags.HideAndDontSave };
        anchor.transform.SetParent(goal.transform, false);
        made.Add(goal);
        GoalStack stack = goal.AddComponent<GoalStack>();
        stack.stackAnchor = anchor.transform;
        return stack;
    }

    // The two things AiScore has to be told that a player just sees: where a piece would sit on a
    // goal (and whether it is sitting there yet), and what an intake is holding, in the order it
    // would let go of it. Which pieces nest, how high and how straight is PhysicalScoringValidation's;
    // this is the arithmetic AiScore aims with.
    private static void WhatScoringAsksOfTheGame()
    {
        var made = new List<GameObject>();
        try
        {
            var foot = new Vector3(40f, 1f, 40f);
            GoalStack goal = MadeUpGoal("Goal made up", foot, made);
            Rigidbody pin = MadeUpPiece("PinFirst", new Vector3(50f, 0f, 44f), made);
            Rigidbody cup = MadeUpPiece("CupFirst", new Vector3(50f, 0f, 46f), made);
            Rigidbody pinOnPin = MadeUpPiece("PinSecond", new Vector3(50f, 0f, 48f), made);
            Rigidbody crate = MadeUpPiece("Crate", new Vector3(50f, 0f, 50f), made);
            Physics.SyncTransforms();

            // An empty goal: a pin goes into its pocket, and nothing else goes on it.
            Vector3 pinSeat = foot + Vector3.up * GoalStack.PinInPocket;
            Hold(goal.TryGetSeat(pin, out Vector3 seat) && (seat - pinSeat).magnitude < 1e-3f,
                $"an empty goal should seat a pin {GoalStack.PinInPocket} above its pocket floor, on its axis; it says {seat - foot} from the floor");
            Hold(!goal.TryGetSeat(cup, out _), "an empty goal should have no place for a cup: a cup cannot get into the pocket, the pin goes first");
            Hold(!goal.TryGetSeat(crate, out _), "a goal should have no place for something that is not a piece it stacks");
            Hold(!goal.TryGetSeat(null, out _), "a goal should have no place for nothing");
            Hold(goal.SeatedCount == 0 && !goal.IsSeated(pin), $"a goal with nothing in it should count nothing; it counts {goal.SeatedCount}");

            // Stood on its place, a pin is counted at once: nothing has to catch it first.
            pin.transform.position = pinSeat;
            Physics.SyncTransforms();
            Hold(goal.SeatedCount == 1 && goal.IsSeated(pin), $"a pin standing on its place should be counted in place at once; the goal counts {goal.DescribeStack()}");

            // With the pin in, a cup goes over it and another pin does not.
            Vector3 cupSeat = pin.worldCenterOfMass + Vector3.up * GoalStack.Nested;
            Hold(goal.TryGetSeat(cup, out seat) && (seat - cupSeat).magnitude < 1e-3f,
                $"with a pin in it, a goal should seat a cup {GoalStack.Nested} above the pin's middle; it says {seat - pin.worldCenterOfMass} from it");
            Hold(!goal.TryGetSeat(pinOnPin, out _), "a goal with a pin on top should have no place for another pin: a pin does not nest on a pin");

            // On its way down is not in place: a cup two units above its place, on the axis, is not
            // counted; let down onto it, it is.
            cup.transform.position = cupSeat + Vector3.up * 2f;
            Physics.SyncTransforms();
            Hold(goal.SeatedCount == 1 && !goal.IsSeated(cup),
                $"a cup two units above its place should NOT be counted yet; the goal counts {goal.DescribeStack()}");
            cup.transform.position = cupSeat;
            Physics.SyncTransforms();
            Hold(goal.SeatedCount == 2 && goal.IsSeated(cup), $"a cup on its place over the pin should be counted; the goal counts {goal.DescribeStack()}");
        }
        finally
        {
            foreach (GameObject thing in made) Object.DestroyImmediate(thing);
        }
    }

    private static void ScoreIsHeldToItsRules()
    {
        // Before the driver, as the pickup is: the reach it asks for is driven the same step.
        int score = typeof(AiScore).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        int driver = typeof(AiDriver).GetCustomAttribute<DefaultExecutionOrder>()?.order ?? 0;
        Hold(score < driver, $"AiScore runs at execution order {score} and AiDriver at {driver}: scoring has to come first, or the reach it asks for is driven a step late");

        // It moves the robot through AiDriver and works its mechanisms through their motors.
        string source = CodeOf(Path.Combine(AiFolder, "AiScore.cs"));
        Hold(source.Contains("intakeMotor.SetInput(") && source.Contains("liftMotor.SetInput(") && source.Contains("wrist.SetInput(") &&
             source.Contains("driver.Reach(") && source.Contains("driver.DriveTo("),
            "AiScore.cs should run the intake's, the lift's and the wrist's motors and ask AiDriver for a route and a reach; the scan cannot find it doing so");
        Match grabs = GrabsDirectly.Match(source);
        Hold(!grabs.Success, $"AiScore.cs takes hold of a piece or lets go of one itself ('{grabs.Value}'). It works the mechanisms through their motors, as a player's buttons do.");

        var made = new List<GameObject>();
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        GameObject robot = Object.Instantiate(prefab);
        robot.hideFlags = HideFlags.HideAndDontSave;
        made.Add(robot);
        IntakePull[] intakes = robot.GetComponentsInChildren<IntakePull>();
        try
        {
            Physics.SyncTransforms();
            Hold(robot.GetComponentsInChildren<AiScore>(true).Length == 0, "a robot straight off its prefab should have no AiScore");
            AiRobot.MakeAi(robot);
            AiRobot.MakeAi(robot);
            AiScore scorer = robot.GetComponent<AiScore>();
            Hold(robot.GetComponentsInChildren<AiScore>(true).Length == 1 && scorer != null,
                $"an AI robot should have one AiScore, on its root; it has {robot.GetComponentsInChildren<AiScore>(true).Length}");
            Hold(scorer.State == AiScore.ScoreState.Idle && !scorer.Busy, "an AiScore nobody has asked anything of should be idle");
            foreach (IntakePull intake in intakes) intake.logEvents = false;

            // Its mechanisms, found by where they are and checked against the names their builder gave them.
            RobotMechanisms mechanisms = robot.GetComponent<RobotMechanisms>();
            MotorActuator Named(string display) => mechanisms.mechanisms.FirstOrDefault(m => m.displayName == display)?.motor;
            IntakePull floor = AiPickup.FloorIntake(robot), upper = AiScore.ScoringIntake(robot);
            Hold(upper != null && upper != floor && upper.intakeMotor == Named("ScoringIntake"),
                $"the intake that scores should be the one on this robot's ScoringIntake motor; AiScore chose '{(upper != null ? upper.name : "none")}'");
            MotorActuator liftMotor = Named("CascadeLift");
            CascadeLift lift = robot.GetComponentInChildren<CascadeLift>();
            Hold(lift != null && liftMotor != null && lift.driver != null && lift.driver.GetComponent<MotorActuator>() == liftMotor,
                "this robot's lift should be driven by its CascadeLift motor");
            Hold(AiScore.WristOf(upper) == Named("ArmRotate") && Named("ArmRotate") != null,
                $"the wrist of the scoring intake should be this robot's ArmRotate motor; AiScore chose '{(AiScore.WristOf(upper) != null ? AiScore.WristOf(upper).name : "none")}'");
            Hold(AiScore.WristOf(floor) == null,
                $"the floor intake rides no wrist; AiScore found '{(AiScore.WristOf(floor) != null ? AiScore.WristOf(floor).name : "none")}' above it");

            // What it will not set off for, and why.
            var foot = new Vector3(30f, 0f, 50f);
            GoalStack goal = MadeUpGoal("Goal made up", foot, made);
            Hold(!scorer.ScoreOn(null) && scorer.State == AiScore.ScoreState.Failed && scorer.Why == AiScore.Failure.NoGoal,
                $"asked to score on no goal, AiScore should refuse as NoGoal; it said {scorer.State}/{scorer.Why}");
            Hold(!scorer.ScoreOn(goal) && scorer.State == AiScore.ScoreState.Failed && scorer.Why == AiScore.Failure.NothingHeld,
                $"asked to score with nothing in either intake, AiScore should refuse as NothingHeld; it said {scorer.State}/{scorer.Why}");
            Hold(scorer.Goal == goal, "AiScore should name the goal it was last asked to score on as its Goal, even one it refused");
            Hold(scorer.floorIntake == floor && scorer.scoringIntake == upper && scorer.lift == lift && scorer.wrist == Named("ArmRotate"),
                "once asked, AiScore should have found this robot's floor intake, scoring intake, lift and wrist");

            Rigidbody crate = MadeUpPiece("Crate", new Vector3(30f, 0f, 30f), made);
            Hold(floor.TryCapture(crate), "the validator could not put a crate in the robot's floor intake");
            Hold(!scorer.ScoreOn(goal) && scorer.State == AiScore.ScoreState.Failed && scorer.Why == AiScore.Failure.NoGoal,
                $"asked to score a crate, which no goal stacks, AiScore should refuse as NoGoal; it said {scorer.State}/{scorer.Why}");
            while (floor.EjectOneNow()) { }

            Rigidbody ours = MadeUpPiece("CupOurs", new Vector3(30f, 0f, 34f), made);
            Hold(floor.TryCapture(ours), "the validator could not put a cup in the robot's floor intake");
            Hold(!scorer.ScoreOn(goal) && scorer.Why == AiScore.Failure.NoGoal,
                $"asked to score a cup on an empty goal, which a cup does not go on (the pin goes first), AiScore should refuse as NoGoal; it said {scorer.State}/{scorer.Why}");
            // A pin in the goal, for the cup to go over.
            MadeUpPiece("PinInGoal", foot + Vector3.up * GoalStack.PinInPocket, made);
            Physics.SyncTransforms();

            // What an intake holds, bottom first: the order it lets go in.
            Rigidbody under = MadeUpPiece("CupUnder", new Vector3(30f, 0f, 36f), made);
            Hold(floor.TryCapture(under), "the validator could not put a second cup in the robot's floor intake");
            var held = new List<Rigidbody> { crate };
            floor.HeldPieces(held);
            Hold(held.Count == 2 && held.Contains(ours) && held.Contains(under),
                $"an intake holding two cups should list those two and nothing else; it listed {held.Count}");
            Rigidbody bottom = held[0];
            Hold(floor.EjectOneNow() && !floor.IsCarrying(bottom) && floor.IsCarrying(held[1]),
                $"the first piece an intake lists ('{bottom.name}') should be the first it lets go of");
            floor.HeldPieces(held);
            Hold(held.Count == 1 && held[0] != bottom, $"having let one go, the intake should list the one it still holds; it listed {held.Count}");

            // And a robot without the mechanisms this is written for.
            var bare = new GameObject("No mechanisms") { hideFlags = HideFlags.HideAndDontSave };
            made.Add(bare);
            bare.AddComponent<AiDriver>();
            AiScore none = bare.AddComponent<AiScore>();
            Hold(!none.ScoreOn(goal) && none.State == AiScore.ScoreState.Failed && none.Why == AiScore.Failure.NoMechanism,
                $"a robot with no intakes, lift or wrist, asked to score, should refuse as NoMechanism; it said {none.State}/{none.Why}");

            // With a cup aboard and a goal with a pin in it for the cup to go over, it sets off — and will not be
            // sent to a second goal until it is done with the first. (LAST: nothing steps it here,
            // so it stays busy.)
            Hold(scorer.ScoreOn(goal) && scorer.Busy && scorer.State == AiScore.ScoreState.HandingOver && scorer.Why == AiScore.Failure.None,
                $"asked to score the cup in its floor intake on a goal with a pin in it, AiScore should set off by handing it over; it said {scorer.State}/{scorer.Why}");
            GoalStack elsewhere = MadeUpGoal("Goal elsewhere", new Vector3(10f, 0f, 50f), made);
            Hold(!scorer.ScoreOn(elsewhere) && scorer.Goal == goal && scorer.State == AiScore.ScoreState.HandingOver,
                $"asked to score on a second goal while it is busy with the first, AiScore should refuse and carry on (goal '{scorer.Goal.name}', {scorer.State})");
        }
        finally
        {
            foreach (IntakePull intake in intakes)
                while (intake != null && intake.EjectOneNow()) { }
            foreach (GameObject thing in made) Object.DestroyImmediate(thing);
        }
    }
}
