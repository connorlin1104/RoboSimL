using UnityEngine;

// Where a part sits in its robot.
public static class RobotRoot
{
    // The robot's rigid base, for any part of it: the topmost ArticulationBody above the part (the
    // articulation root — it drives WITH the robot but never spins a joint), else the
    // RobotMechanisms holder, else the hierarchy root.
    public static Transform Chassis(Component part)
    {
        ArticulationBody top = null;
        foreach (ArticulationBody ab in part.GetComponentsInParent<ArticulationBody>(true))
            top = ab;                       // ordered nearest-first, so the last is the topmost
        if (top != null) return top.transform;
        RobotMechanisms rm = part.GetComponentInParent<RobotMechanisms>();
        return rm != null ? rm.transform : part.transform.root;
    }

    // The link a body's joint connects to: its nearest ancestor ArticulationBody, or null.
    public static ArticulationBody JointParent(ArticulationBody body)
    {
        for (Transform t = body.transform.parent; t != null; t = t.parent)
        {
            ArticulationBody ancestor = t.GetComponent<ArticulationBody>();
            if (ancestor != null) return ancestor;
        }
        return null;
    }
}
