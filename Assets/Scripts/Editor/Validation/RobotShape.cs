using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Is a robot still in one piece? Every link is held to its parent by a joint, so the joint's two anchors stay together
// (but for the way a slide may slide) and a hinge's two axles stay in line. Shared by the checks on the drawn lean.
public sealed class RobotShape
{
    private sealed class Joint { public ArticulationBody link, parent; public float gap, worst; }

    private readonly List<Joint> joints;

    public RobotShape(GameObject robot) => joints = robot.GetComponentsInChildren<ArticulationBody>().Where(b => !b.isRoot)
        .Select(b => new Joint { link = b, parent = b.transform.parent.GetComponentInParent<ArticulationBody>() }).ToList();

    public int Count => joints.Count;
    public float Worst => joints.Max(j => j.worst);
    public string Furthest => string.Join(", ", joints.OrderByDescending(j => j.worst).Take(3).Select(j => $"{j.link.name} {j.worst:F4}"));

    // Read the joints as they stand after a physics step.
    public void Measure()
    {
        foreach (Joint j in joints)
        {
            Vector3 off = j.link.transform.TransformPoint(j.link.anchorPosition) - j.parent.transform.TransformPoint(j.link.parentAnchorPosition);
            if (j.link.jointType == ArticulationJointType.PrismaticJoint)
                off = Vector3.ProjectOnPlane(off, j.parent.transform.rotation * j.link.parentAnchorRotation * Vector3.right);
            j.gap = off.magnitude;
            j.worst = Mathf.Max(j.worst, j.gap);
        }
    }

    // Draws one leaned frame and puts it back, and says what was wrong with it: "" when every mesh drawn leaned by the
    // robot's lean, nothing the physics owns was written to (not even written and put back), and every part came back
    // exactly where it was.
    public static string LeanedFrameProblem(RobotMotorController motor, out int leaned, out int owned)
    {
        motor.PoseForRender();     // the first frame ever drawn makes the drawn children, which is not what is asked here
        motor.UnposeAfterRender();
        Transform[] solid = motor.GetComponentsInChildren<Collider>(true).Select(c => c.transform)
            .Concat(motor.GetComponentsInChildren<ArticulationBody>(true).Select(b => b.transform)).Distinct().ToArray();
        Renderer[] meshes = motor.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray();
        (Vector3 p, Quaternion r, Quaternion world)[] before = meshes.Select(m => (m.transform.localPosition, m.transform.localRotation, m.transform.rotation)).ToArray();
        foreach (Transform t in solid) t.hasChanged = false;
        owned = solid.Length;

        motor.PoseForRender();
        int stiff = 0;
        for (int i = 0; i < meshes.Length; i++)
            if (Mathf.Abs(Quaternion.Angle(before[i].world, meshes[i].transform.rotation) - Mathf.Abs(motor.LeanDegrees)) > 0.1f) stiff++;
        leaned = meshes.Length - stiff;
        motor.UnposeAfterRender();

        int written = solid.Count(t => t.hasChanged), astray = 0;
        for (int i = 0; i < meshes.Length; i++)
            if (!meshes[i].transform.localPosition.Equals(before[i].p) || !meshes[i].transform.localRotation.Equals(before[i].r)) astray++;
        var wrong = new List<string>();
        if (written > 0) wrong.Add($"{written} of {solid.Length} links and colliders were written to");
        if (stiff > 0) wrong.Add($"{stiff} of {meshes.Length} meshes did not lean by {motor.LeanDegrees:F2} deg");
        if (astray > 0) wrong.Add($"{astray} meshes did not come back where they were");
        return string.Join("; ", wrong);
    }
}
