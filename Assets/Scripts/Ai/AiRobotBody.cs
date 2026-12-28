using UnityEngine;

// Any robot on the field as an AI robot sees it: where its body is, which way it drives, how big it is and how fast
// it is going. The player's or another AI's, they are read alike: off its colliders and its root.
//
// Measured once, from its solid colliders along the way it drives: each collider's own box, turned with it. Not their
// world bounds, which are axis-aligned: seen 11 degrees off the axes, v3 measured 2.34 a side instead of 1.80, and a
// wall half a unit off read as pinning it.
public sealed class AiRobotBody
{
    public readonly RobotAlliance Robot;
    public readonly RobotMotorController Motor;
    public readonly ArticulationBody Root;
    public readonly float HalfLength, HalfWidth, Low, High;     // its footprint about its middle; Low/High above the root
    private readonly Vector3 middleLocal;                       // that middle, in its root's frame

    // Null when `robot` has no drivetrain or nothing solid.
    public static AiRobotBody Of(RobotAlliance robot)
    {
        RobotMotorController motor = robot != null ? robot.GetComponentInChildren<RobotMotorController>() : null;
        ArticulationBody root = motor != null ? motor.GetComponent<ArticulationBody>() : null;
        if (root == null) return null;
        var body = new AiRobotBody(robot, motor, root);
        return float.IsInfinity(body.HalfLength) ? null : body;
    }

    private AiRobotBody(RobotAlliance robot, RobotMotorController motor, ArticulationBody root)
    {
        Robot = robot;
        Motor = motor;
        Root = root;
        Vector3 f3 = motor.DriveForwardWorld;
        f3.y = 0f;
        f3 = f3.sqrMagnitude > 1e-6f ? f3.normalized : Vector3.forward;
        Vector3 r3 = Vector3.Cross(Vector3.up, f3);
        float fMin = float.PositiveInfinity, fMax = float.NegativeInfinity, rMin = float.PositiveInfinity, rMax = float.NegativeInfinity;
        float yMin = float.PositiveInfinity, yMax = float.NegativeInfinity;
        foreach (Collider c in robot.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger || !c.enabled) continue;
            if (!AiDriver.TryGetLocalBounds(c, out Bounds b)) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = c.transform.TransformPoint(new Vector3((i & 1) == 0 ? b.min.x : b.max.x, (i & 2) == 0 ? b.min.y : b.max.y,
                                                                   (i & 4) == 0 ? b.min.z : b.max.z));
                float pf = Vector3.Dot(p, f3), pr = Vector3.Dot(p, r3);
                fMin = Mathf.Min(fMin, pf); fMax = Mathf.Max(fMax, pf);
                rMin = Mathf.Min(rMin, pr); rMax = Mathf.Max(rMax, pr);
                yMin = Mathf.Min(yMin, p.y); yMax = Mathf.Max(yMax, p.y);
            }
        }
        if (float.IsInfinity(fMin))
        {
            HalfLength = float.PositiveInfinity;
            return;
        }
        Vector3 middle = f3 * (fMin + fMax) * 0.5f + r3 * (rMin + rMax) * 0.5f;
        middle.y = root.transform.position.y;
        middleLocal = root.transform.InverseTransformPoint(middle);
        HalfLength = (fMax - fMin) * 0.5f;
        HalfWidth = (rMax - rMin) * 0.5f;
        Low = yMin - root.transform.position.y;
        High = yMax - root.transform.position.y;
    }

    // Still on the field.
    public bool There => Robot != null && Root != null;

    public Vector2 Middle
    {
        get
        {
            Vector3 m = Root != null ? Root.transform.TransformPoint(middleLocal) : Robot.transform.position;
            return new Vector2(m.x, m.z);
        }
    }

    public Vector2 Forward
    {
        get
        {
            Vector3 f = Motor != null ? Motor.DriveForwardWorld : Robot.transform.forward;
            var flat = new Vector2(f.x, f.z);
            return flat.sqrMagnitude > 1e-6f ? flat.normalized : Vector2.up;
        }
    }

    public Vector2 Velocity => Root != null ? new Vector2(Root.linearVelocity.x, Root.linearVelocity.z) : Vector2.zero;

    public AiBlockTask.Footprint Footprint => new AiBlockTask.Footprint { Middle = Middle, Forward = Forward, Ahead = HalfLength, Behind = HalfLength, Side = HalfWidth };
}
