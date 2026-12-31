using System;
using System.Collections.Generic;
using UnityEngine;

// Follows a line on the floor: given where a robot is and the route it is on, says what throttle and
// turn to give it this step. The other half of Layer 2 of Docs/Autonomous-Opponents.md — AiNavGrid
// finds the route, this drives it.
//
// PURE PURSUIT. Pick the point on the route a little way ahead (the lookahead), and steer the one
// circle that passes through the robot, along its heading, and through that point. Its curvature is
// 2 x (how far the point is to the side) / (how far away it is) squared. Do that every step and the
// robot is drawn onto the route and round its corners without ever being told where the corners are.
//
// The curvature becomes a TURN command through the drivetrain's own arithmetic, read backwards.
// RobotMotorController mixes left = throttle + turn x rate, right = throttle - turn x rate, as
// fractions of top wheel speed, so two rails that far apart drive a circle of curvature
// (turn x rate) / (throttle x half the track): the turn for a wanted curvature is
// curvature x throttle x halfTrack / rate. No gain to tune — and the tyres slipping only means the
// robot is not quite where that predicts, which the next step's lookahead sees and corrects.
//
// Except that this robot does NOT turn as fast as that arithmetic says. Its six wheels have to scrub
// to yaw at all, and a small turn command delivers about half the yaw it works out to (measured:
// asked for 72 degrees/s through a corner, it turned at 36 and ran a unit wide). So the turn command
// is topped up by how far the robot's actual yaw rate is short of the one asked for
// (Settings.steerFeedback).
//
// FOUR THINGS IT ADDS, each for something measured on 654V_v3:
//
//   1. It slows down BEFORE it has to. This robot rolls on 12 units from a half-second push, so the
//      speed asked for at any point is the speed it can still stop from by the end of the route, at
//      a deceleration it is told it has (Settings.approachDecel): v = sqrt(2 x decel x distance).
//   2. It slows for corners and for tight arcs. An omni wheel has a twentieth of its grip sideways,
//      so a robot that turns at speed keeps sliding the way it WAS going. Each corner of the route
//      gets a speed that limits that slide to Settings.cornerSlide, braked for like the end is; and
//      it never drives an arc faster than the tyres can hold it (speed^2 x curvature = their
//      sideways grip). Without the second half a robot launched at 30 degrees to its route ran 1.8
//      units wide of it before it came round.
//   3. It turns on the spot when the route is behind it — or, from a standstill, merely off to one
//      side. Pure pursuit steers a circle, and the circle to a point behind the robot is a long way
//      round.
//   4. It aims PAST the end. Steering at the end point itself, the "how far away" in the curvature
//      shrinks to nothing and the last unit is a hard swerve: the robot arrived spun 80 degrees off
//      the way it came in. So on the last stretch the aim runs on down the line of the last leg,
//      and the robot arrives ON that line, pointing along it.
//
// AND THE LAST FEW UNITS ARE A DIFFERENT JOB (Reach, at the bottom). A route ends NEAR a cup; picking
// it up means putting one particular point of the robot — the mouth of its intake — over one
// particular point of the floor. So there is no route in that: the robot rolls slowly forward,
// turning towards the thing as it goes, until that point of it is level with the thing. Or slowly
// BACKWARDS, when the point is behind its wheels: this robot scores from its tail, and the stack
// it is carrying has to be backed over the goal.
//
// Everything here is arithmetic on plain numbers: no scene, no physics, no robot. AiDriver is what
// reads a real robot's pose into it and hands the answer to SetManualInput, and a validator can run
// it against a made-up robot at a thousand steps a second.
//
// Points are (x, z) on the floor, as Vector2. Angles are radians, positive to the robot's RIGHT
// (clockwise seen from above), which is also the sign of a positive turn command.
public static class AiPurePursuit
{
    [Serializable]
    public class Settings
    {
        [Tooltip("The most throttle the AI ever asks for, as a fraction of full stick. The speed cap.")]
        [Range(0.1f, 1f)] public float maxThrottle = 1f;

        [Tooltip("How hard the robot is planned to slow down, in units/s^2. The speed asked for at any " +
                 "point is the speed it can stop from, at this rate, in the distance left. Lower starts " +
                 "braking earlier and arrives more gently.")]
        public float approachDecel = 14f;

        [Tooltip("How far ahead on its route the robot aims when it is standing still, in units. " +
                 "Shorter follows the line more tightly and wobbles more.")]
        public float lookahead = 2f;
        [Tooltip("Extra lookahead per unit/s of speed, in seconds: the faster it goes, the further ahead it aims.")]
        public float lookaheadSeconds = 0.2f;
        [Tooltip("The furthest ahead it ever aims, in units.")]
        public float lookaheadMax = 5f;

        [Tooltip("How hard the turn command is topped up when the robot is not yawing as fast as it was " +
                 "asked to: this many times the shortfall. 0 trusts the drivetrain's arithmetic, which " +
                 "this robot's scrubbing wheels fall well short of in a gentle turn.")]
        public float steerFeedback = 2f;

        [Tooltip("How far the robot may slide wide of a corner, in units. Its omni wheels barely grip " +
                 "sideways, so a turn taken at speed carries on the way it was going. Smaller takes " +
                 "corners slower and tidier.")]
        public float cornerSlide = 0.6f;

        [Tooltip("The route counts as behind the robot, and it turns on the spot rather than driving " +
                 "an arc, once the lookahead is this many degrees off its heading.")]
        public float pivotAbove = 60f;
        [Tooltip("The same, for a robot that is standing still: it turns to face its route before it " +
                 "sets off if the route is this many degrees off its heading.")]
        public float pivotAboveFromRest = 10f;
        [Tooltip("Slower than this, in units/s, counts as standing still for that.")]
        public float restSpeed = 1.5f;
        [Tooltip("...and it drives on again once the lookahead is back within this many degrees.")]
        public float pivotBelow = 5f;
        [Tooltip("How fast it turns on the spot per degree it is off, in degrees/s per degree. Higher " +
                 "is snappier and overshoots more.")]
        public float pivotGain = 7f;
        [Tooltip("The fastest it turns on the spot, in degrees/s.")]
        public float pivotMaxRate = 200f;
        [Tooltip("The least turn command a pivot ever uses, so the last few degrees still move the robot.")]
        [Range(0f, 0.5f)] public float pivotMinTurn = 0.1f;

        [Tooltip("How close to the end of the route counts as there, in units.")]
        public float arriveWithin = 0.4f;
        [Tooltip("A robot that comes level with the end of its route a little to one side of it stops " +
                 "there, if it is within this many units, rather than shuffling round to close the gap: " +
                 "the turn on the spot that would take moves it further than the gap.")]
        public float settleWithin = 0.6f;
        [Tooltip("The least throttle it uses while still short of the end, so it always closes the last gap.")]
        [Range(0f, 0.5f)] public float crawlThrottle = 0.06f;
        [Tooltip("If the robot rolls past the end by no more than this, it backs up to it instead of turning round. Units.")]
        public float backUpWithin = 2f;

        [Header("Reaching (the last few units onto a piece or over a goal)")]
        [Tooltip("How fast the robot turns towards what it is reaching for, in degrees/s per degree " +
                 "it is off. Higher lines up sooner and wobbles more.")]
        public float reachGain = 8f;
        [Tooltip("Reaching for something this many degrees off its heading or more, the robot stops " +
                 "rolling forward and only turns; closer to straight ahead than that, it rolls " +
                 "forward faster the straighter ahead the thing is.")]
        public float reachTurnOnly = 30f;
    }

    // What the follower needs to know about the drivetrain, all of it read off RobotMotorController.
    public struct Drive
    {
        public float topSpeed;      // units/s at full throttle
        public float halfTrack;     // half the distance between the left and right wheels
        public float pivotRate;     // RobotMotorController.pivotTurnRate
        public float movingRate;    // RobotMotorController.turnRate
        public float lateralGrip;   // units/s^2 the tyres can hold sideways: gravity x their sideways friction
        public float spinCoast;     // RobotMotorController.spinCoastSeconds: a released turn fades on this time constant
    }

    public struct Pose
    {
        public Vector2 position;
        public Vector2 forward;     // unit, the way a positive throttle drives
        public float speed;         // units/s along forward
        public float yawRate;       // rad/s, positive turning right
    }

    // What carries over from one step to the next.
    public struct Progress
    {
        public float along;         // how far down the route the robot has got, in units
        public bool pivoting;
    }

    public struct Command
    {
        public float throttle;
        public float turn;
        public bool arrived;        // within arriveWithin of the end: the command is the brake
        public Vector2 aim;         // the point being steered at
        public float offRoute;      // how far the robot is from the nearest point of the route
        public float speedLimit;    // units/s it was allowed this step
    }

    // --- The route as a line --------------------------------------------------------------------

    public static float Length(IReadOnlyList<Vector2> path)
    {
        float length = 0f;
        for (int i = 1; i < path.Count; i++) length += (path[i] - path[i - 1]).magnitude;
        return length;
    }

    // The point `distance` along the route from its start, held at the ends.
    public static Vector2 PointAt(IReadOnlyList<Vector2> path, float distance)
    {
        if (path.Count == 0) return Vector2.zero;
        for (int i = 1; i < path.Count; i++)
        {
            float leg = (path[i] - path[i - 1]).magnitude;
            if (distance <= leg && leg > 0f) return Vector2.Lerp(path[i - 1], path[i], Mathf.Max(distance, 0f) / leg);
            distance -= leg;
        }
        return path[path.Count - 1];
    }

    // How far along the route its nearest point to `position` is, looking only between `from` and
    // `from + window` — so a route that doubles back near itself cannot jump the robot ahead onto
    // the later stretch. `off` is the distance to that nearest point.
    public static float Nearest(IReadOnlyList<Vector2> path, Vector2 position, float from, float window, out float off)
    {
        float best = from, start = 0f;
        off = float.PositiveInfinity;
        for (int i = 1; i < path.Count; i++)
        {
            Vector2 a = path[i - 1], leg = path[i] - a;
            float length = leg.magnitude;
            float lo = Mathf.Max(from - start, 0f), hi = Mathf.Min(from + window - start, length);
            if (lo <= hi && length > 0f)
            {
                float t = Mathf.Clamp(Vector2.Dot(position - a, leg) / length, lo, hi);
                float d = (a + leg * (t / length) - position).magnitude;
                if (d < off) { off = d; best = start + t; }
            }
            start += length;
        }
        if (float.IsPositiveInfinity(off)) off = path.Count > 0 ? (path[path.Count - 1] - position).magnitude : 0f;
        return best;
    }

    // The way the route is heading as it ends, as a unit vector. Zero for a route with no length.
    public static Vector2 LastLeg(IReadOnlyList<Vector2> path)
    {
        for (int i = path.Count - 1; i > 0; i--)
        {
            Vector2 leg = path[i] - path[i - 1];
            if (leg.sqrMagnitude > 1e-8f) return leg.normalized;
        }
        return Vector2.zero;
    }

    // Cuts the end off a route so that it stops `distance` short of `target`: at the last place
    // the route is still that far from it. A route that ends at a cup, cut like this, ends with the
    // robot standing back from the cup. It is FACING the cup only if the leg that is left points at
    // it, which a route that turned its last corner inside `distance` of the cup does not.
    //
    // `target` need not be the route's end (the planner ends a route at the nearest floor a robot
    // can stand on, which for a cup against a wall is not the cup). A route that never gets
    // `distance` away from the target at all is cut down to its first point: the robot is already
    // closer than that, and stays where it is.
    public static void StopShort(List<Vector2> path, Vector2 target, float distance)
    {
        if (path == null || path.Count == 0 || distance <= 0f) return;
        for (int i = path.Count - 1; i >= 1; i--)
        {
            Vector2 a = path[i - 1], b = path[i];
            if ((b - target).magnitude >= distance) return;         // the route ends far enough away as it is
            if ((a - target).magnitude < distance) { path.RemoveAt(i); continue; } // this whole leg is too close

            // a is far enough and b is not: the leg crosses the circle of that radius round the
            // target once on the way in. |a + t (b - a) - target| = distance, for the t in 0..1.
            Vector2 leg = b - a, from = a - target;
            float qa = leg.sqrMagnitude, qb = 2f * Vector2.Dot(from, leg), qc = from.sqrMagnitude - distance * distance;
            float root = Mathf.Sqrt(Mathf.Max(qb * qb - 4f * qa * qc, 0f));
            float t = qa > 1e-12f ? Mathf.Clamp01((-qb - root) / (2f * qa)) : 0f;
            path[i] = a + leg * t;
            return;
        }
    }

    // --- The drivetrain, read backwards ---------------------------------------------------------

    // The turn command that drives a circle of `curvature` (1/units, positive to the right) at this
    // throttle. Not clamped: past +-1 the drivetrain cannot drive that circle at that throttle.
    public static float TurnFor(float curvature, float throttle, in Drive drive)
    {
        float rate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
        return rate > 0f ? curvature * Mathf.Abs(throttle) * drive.halfTrack / rate : 0f;
    }

    // The most throttle at which the drivetrain can still drive a circle that tight: where TurnFor
    // reaches a full turn stick. The turn rate falls as the throttle rises, so this is one crossing.
    public static float ThrottleFor(float curvature, in Drive drive)
    {
        float k = Mathf.Abs(curvature) * drive.halfTrack + drive.pivotRate - drive.movingRate;
        return k > 0f ? Mathf.Clamp01(drive.pivotRate / k) : 1f;
    }

    // The turn command that spins the robot on the spot at `yawRate` rad/s.
    public static float TurnForSpin(float yawRate, in Drive drive) =>
        drive.topSpeed > 0f && drive.pivotRate > 0f ? yawRate * drive.halfTrack / (drive.topSpeed * drive.pivotRate) : 0f;

    // The turn command that yaws the robot at `yawRate` rad/s while it is being driven at `throttle`.
    // The same arithmetic as the spin, at the turn rate the drivetrain uses at that throttle.
    public static float TurnForYaw(float yawRate, float throttle, in Drive drive)
    {
        float rate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
        return drive.topSpeed > 0f && rate > 0f ? yawRate * drive.halfTrack / (drive.topSpeed * rate) : 0f;
    }

    // The turn command for turning on the spot towards something `off` radians to the right: a yaw
    // rate in proportion to the angle, up to the most it may spin, topped up by how far short of
    // that rate the robot is, and never less than pivotMinTurn so the last few degrees still move it.
    public static float SpinFor(float off, float yawRate, Settings s, in Drive drive)
    {
        float most = s.pivotMaxRate * Mathf.Deg2Rad;
        float wanted = Mathf.Clamp(s.pivotGain * off, -most, most);
        float spin = TurnForSpin(wanted + s.steerFeedback * (wanted - yawRate), drive);
        if (Mathf.Abs(spin) < s.pivotMinTurn) spin = Mathf.Sign(off) * s.pivotMinTurn;
        return Mathf.Clamp(spin, -1f, 1f);
    }

    // Turning on the spot until `bodyPoint` of the robot (right, ahead of the middle of its wheels) is
    // in line with `target` as seen from there: no more than `within` units to either side of it.
    //
    // For the last hundredths that a Reach does not steer out. Rolling slowly, this robot hardly yaws
    // for a small turn command (654V_v3 backing in at a crawl, 12-06: asked for turn 0.14, it yawed
    // about 1 degree/s), but on the spot pivotMinTurn moves it. No faster than `maxRate` degrees/s,
    // and let go early by what it will coast on (a released turn fades over Drive.spinCoast).
    // Arrived once in line and turning slower than SwingStill.
    public static Command Swing(in Pose pose, Vector2 bodyPoint, Vector2 target, float within, float maxRate, Settings s, in Drive drive)
    {
        var command = new Command();
        Vector2 right = new Vector2(pose.forward.y, -pose.forward.x);
        Vector2 point = pose.forward * bodyPoint.y + right * bodyPoint.x, to = target - pose.position;
        float reach = Mathf.Max(point.magnitude, 0.01f);
        float off = -Vector2.SignedAngle(point, to) * Mathf.Deg2Rad;    // positive: turn right
        float coastsTo = off - pose.yawRate * drive.spinCoast;           // where it ends up if let go now
        if (Mathf.Abs(off) * reach <= within && Mathf.Abs(pose.yawRate) * Mathf.Rad2Deg < SwingStill)
        {
            command.arrived = true;
            return command;
        }
        if (Mathf.Abs(coastsTo) * reach <= within) return command;      // let go: it coasts into line
        command.offRoute = Mathf.Abs(off) * reach;

        float most = Mathf.Max(maxRate, 0f) * Mathf.Deg2Rad;
        float wanted = Mathf.Clamp(s.pivotGain * coastsTo, -most, most);
        float spin = TurnForSpin(wanted + s.steerFeedback * (wanted - pose.yawRate), drive);
        if (Mathf.Abs(spin) < s.pivotMinTurn) spin = Mathf.Sign(coastsTo) * s.pivotMinTurn;
        command.turn = Mathf.Clamp(spin, -1f, 1f);
        return command;
    }

    private const float SwingStill = 2f;    // degrees/s: slower than this counts as no longer turning

    // --- Speed ----------------------------------------------------------------------------------

    // The fastest a corner that turns the route through `angle` radians may be taken. A robot that
    // swings its nose through the corner is still travelling the old way at v sin(angle) across its
    // wheels, and slides (v sin(angle))^2 / (2 x grip) before the tyres take that off.
    public static float CornerSpeed(float angle, Settings s, in Drive drive)
    {
        float sin = Mathf.Sin(Mathf.Min(Mathf.Abs(angle), Mathf.PI * 0.5f));
        return sin > 1e-3f ? Mathf.Sqrt(2f * drive.lateralGrip * s.cornerSlide) / sin : float.PositiveInfinity;
    }

    // The fastest the robot may be going `along` the route: slow enough to stop by the end, and to
    // be down to each corner's speed by the time it gets there. `cap` is the part of full speed this
    // robot drives its routes at (AiDriver.drivingSkill); a Reach has no such cap.
    public static float SpeedLimit(IReadOnlyList<Vector2> path, float along, Settings s, in Drive drive, float cap = 1f)
    {
        float limit = s.maxThrottle * cap * drive.topSpeed;
        float at = 0f;
        for (int i = 1; i < path.Count; i++)
        {
            at += (path[i] - path[i - 1]).magnitude;
            if (at < along) continue;
            float through = 0f; // the end of the route: stopped
            if (i < path.Count - 1)
            {
                Vector2 into = path[i] - path[i - 1], outOf = path[i + 1] - path[i];
                through = CornerSpeed(Vector2.Angle(into, outOf) * Mathf.Deg2Rad, s, drive);
            }
            limit = Mathf.Min(limit, Mathf.Sqrt(through * through + 2f * s.approachDecel * (at - along)));
        }
        return limit;
    }

    // --- One step -------------------------------------------------------------------------------

    public static Command Step(IReadOnlyList<Vector2> path, in Pose pose, ref Progress progress, Settings s, in Drive drive, float cap = 1f)
    {
        var command = new Command();
        if (path == null || path.Count == 0 || drive.topSpeed <= 0f)
        {
            command.arrived = true;
            return command;
        }

        float total = Length(path);
        Vector2 end = path[path.Count - 1];
        // Never backwards: the robot is as far along as it has ever been.
        progress.along = Mathf.Max(progress.along,
            Nearest(path, pose.position, progress.along, s.lookaheadMax * 2f, out command.offRoute));

        // There: at the end, or level with it and close enough beside it.
        float endDistance = (end - pose.position).magnitude;
        float remaining = total - progress.along;
        bool past = remaining <= 1e-3f;
        if (endDistance <= s.arriveWithin || (past && endDistance <= s.settleWithin))
        {
            progress.pivoting = false;
            command.arrived = true;
            command.aim = end;
            return command;
        }

        // Aim. On the last stretch the lookahead would run off the end of the route, so it runs on
        // down the line of the last leg instead; and a robot already level with the end, or beyond
        // it, aims at the end itself.
        float look = Mathf.Clamp(s.lookahead + s.lookaheadSeconds * Mathf.Abs(pose.speed), s.lookahead, s.lookaheadMax);
        bool lastStretch = remaining <= look;
        if (past) command.aim = end;
        else if (lastStretch) command.aim = end + LastLeg(path) * (look - remaining);
        else command.aim = PointAt(path, progress.along + look);

        Vector2 right = new Vector2(pose.forward.y, -pose.forward.x);
        Vector2 toAim = command.aim - pose.position;
        float ahead = Vector2.Dot(toAim, pose.forward), side = Vector2.Dot(toAim, right);
        float distance = Mathf.Max(toAim.magnitude, 1e-3f);

        // Rolled a little past the end: back up to it. Everything below then works in the frame of a
        // robot whose front is its back.
        bool backing = past && ahead < 0f && endDistance <= s.backUpWithin && Mathf.Abs(side) <= Mathf.Abs(ahead);
        if (backing) { ahead = -ahead; side = -side; }

        // Behind, or far off to one side: turn to face it first. A robot standing still does that
        // for a much smaller angle, because setting off across its route is how it runs wide of it.
        float off = Mathf.Atan2(side, ahead);
        float offDegrees = Mathf.Abs(off) * Mathf.Rad2Deg;
        float pivotAbove = Mathf.Abs(pose.speed) < s.restSpeed ? Mathf.Min(s.pivotAboveFromRest, s.pivotAbove) : s.pivotAbove;
        if (progress.pivoting) { if (offDegrees < s.pivotBelow) progress.pivoting = false; }
        else if (offDegrees > pivotAbove) progress.pivoting = true;

        if (progress.pivoting)
        {
            command.turn = SpinFor(off, pose.yawRate, s, drive);
            return command; // throttle 0: whatever speed it has is braked off while it turns
        }

        float curvature = 2f * side / (distance * distance);

        float limit = past
            ? Mathf.Min(s.maxThrottle * cap * drive.topSpeed, Mathf.Sqrt(2f * s.approachDecel * endDistance))
            : SpeedLimit(path, progress.along, s, drive, cap);
        // No faster than the tyres can hold this arc.
        if (Mathf.Abs(curvature) > 1e-4f && drive.lateralGrip > 0f)
            limit = Mathf.Min(limit, Mathf.Sqrt(drive.lateralGrip / Mathf.Abs(curvature)));
        command.speedLimit = limit;

        float throttle = Mathf.Min(limit / drive.topSpeed, ThrottleFor(curvature, drive));
        throttle = Mathf.Clamp(Mathf.Max(throttle, s.crawlThrottle), 0f, s.maxThrottle * cap);

        // The turn for that arc, plus a top-up for however far the robot's yaw is short of it. The
        // rate asked for goes with whichever is faster, the speed commanded or the speed it is doing.
        float turn = TurnFor(curvature, throttle, drive);
        float turnRate = RobotMotorController.TurnRateFor(throttle, drive.pivotRate, drive.movingRate);
        if (s.steerFeedback > 0f && turnRate > 0f)
        {
            float wantedYaw = curvature * Mathf.Max(throttle * drive.topSpeed, Mathf.Abs(pose.speed));
            turn += s.steerFeedback * (wantedYaw - pose.yawRate) * drive.halfTrack / (drive.topSpeed * turnRate);
        }
        command.turn = Mathf.Clamp(turn, -1f, 1f);
        command.throttle = backing ? -throttle : throttle;
        return command;
    }

    // --- The last few units ---------------------------------------------------------------------

    // One step of bringing a point of the robot over a point of the floor: the command that rolls it
    // forward, no faster than `speed` units/s, turning towards `target` as it goes, until `bodyPoint`
    // is level with it.
    //
    // `bodyPoint` is where that point of the robot is from the middle of its wheels: x units to its
    // right, y units ahead. A point AHEAD of the wheels is driven onto the target forwards. A point
    // BEHIND them (y below zero) is backed onto it: everything below is worked out for the robot
    // facing the other way, and the throttle that comes out of it is turned round. The turn is not —
    // a turn to the right is the same turn whichever end of the robot is leading.
    //
    // The robot steers its own centre line at where that line has to pass for the body point to pass
    // over the target: the target, moved back across by the point's own offset to the side. It turns
    // towards that at a rate in proportion to how far off it is (Settings.reachGain), topped up for
    // the yaw this robot fails to deliver, exactly as a route is followed; and the further off it
    // is, the slower it rolls, down to turning where it stands (Settings.reachTurnOnly). So a robot
    // that arrives a little to one side of the line, or pointing a little off it, is lined up well
    // before it gets there, and one that is pointing somewhere else entirely turns round first.
    //
    // `speed` holds for the faster SIDE of the robot, so it holds however hard it is turning.
    //
    // It brakes for the target like the end of a route, and `arrived` is the body point level with
    // the target or beyond it. What the caller is really waiting for is usually something else — the
    // intake reporting that it has the cup — and `arrived` without that is a miss.
    //
    // In the command: `aim` is the point being steered at, `offRoute` how far to one side of the
    // target the body point would pass on the robot's present heading, and `speedLimit` the speed
    // allowed this step.
    public static Command Reach(in Pose pose, Vector2 bodyPoint, Vector2 target, float speed, Settings s, in Drive drive)
    {
        if (bodyPoint.y < 0f)
        {
            var facingBack = new Pose { position = pose.position, forward = -pose.forward, speed = -pose.speed, yawRate = pose.yawRate };
            Command backwards = Reach(facingBack, -bodyPoint, target, speed, s, drive);
            backwards.throttle = -backwards.throttle;
            return backwards;
        }

        var command = new Command();
        if (drive.topSpeed <= 0f)
        {
            command.arrived = true;
            return command;
        }

        Vector2 right = new Vector2(pose.forward.y, -pose.forward.x);
        command.aim = target - right * bodyPoint.x;
        Vector2 toAim = command.aim - pose.position;
        float ahead = Vector2.Dot(toAim, pose.forward), side = Vector2.Dot(toAim, right);
        command.offRoute = Mathf.Abs(side);

        // How far off: the angle from the robot's heading to the aim, positive to the right. Measured
        // from the middle of the wheels, which the body point's distance ahead keeps well back from
        // the aim, so the angle does not swing wildly as the robot closes in.
        float off = Mathf.Atan2(side, ahead);
        float straight = s.reachTurnOnly > 0f ? Mathf.Clamp01(1f - Mathf.Abs(off) * Mathf.Rad2Deg / s.reachTurnOnly) : 1f;

        // Level with the target, or beyond it — but only once the robot is FACING it. Something
        // behind the robot is also "not ahead of the body point", and that is not having got there:
        // that is not having turned round yet.
        float left = ahead - bodyPoint.y; // how far the body point still has to go to be level with the target
        if (left <= 0f && straight > 0f)
        {
            command.arrived = true;
            return command;
        }

        float limit = Mathf.Min(Mathf.Max(speed, 0f), Mathf.Sqrt(2f * s.approachDecel * Mathf.Max(left, 0f)));
        command.speedLimit = limit * straight;
        float throttle = Mathf.Clamp(Mathf.Max(limit / drive.topSpeed, s.crawlThrottle), 0f, s.maxThrottle) * straight;

        float most = s.pivotMaxRate * Mathf.Deg2Rad;
        float wanted = Mathf.Clamp(s.reachGain * off, -most, most);
        float turn = TurnForYaw(wanted + s.steerFeedback * (wanted - pose.yawRate), throttle, drive);
        command.turn = Mathf.Clamp(turn, -1f, 1f);

        // The speed allowed is the speed of the FASTER side of the robot, not of its middle. A turn
        // command adds to one side what it takes off the other, and on this robot a gentle one
        // leaves the slower side rolling along with the floor rather than holding the robot back
        // (the same thing that makes it yaw less than it is told): it then travels at the faster
        // side's speed. Measured: told to close at 3 units/s while still turning, it met the cup at
        // 3.8. So the throttle gives up what the turn will add, at the most the turn can add.
        command.throttle = Mathf.Max(throttle - Mathf.Abs(command.turn) * drive.pivotRate, 0f);
        return command;
    }
}
