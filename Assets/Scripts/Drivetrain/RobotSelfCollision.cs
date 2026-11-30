using System.Collections.Generic;
using UnityEngine;

// The collision pairs inside one robot that PhysX must be told to ignore: parts built into each
// other, and a wheel against the link above its droop joint. RobotMotorController.Initialise runs
// both, as Awake does.
public static class RobotSelfCollision
{
    // Stop the robot's own parts fighting each other.
    //
    // A robot is one articulation, and PhysX collides any two links that are not parent and child.
    // GeneratePartColliders wraps every component in its own tight box, and on a real assembly
    // neighbouring components are bolted THROUGH one another — so a handful of those boxes
    // interpenetrate in the robot's rest pose and never stop. That is not a collision, it is a
    // permanent contact the solver pushes apart every single step.
    //
    // WHAT IT COSTS, measured on a clean floor at full throttle into a full-stick turn:
    //   654V_v3 had its 34 g goal aligner permanently 6.5 mm inside TWO drive wheels, plus two
    //   outtake links inside each other. Clearing four pairs took the roll direction from 115
    //   reversals in 3 s to ZERO, the accumulated rocking from 7.4 degrees to 0.0, and the speed it
    //   kept through the turn from 1.83 u/s to 5.86. That chatter is what "wobbling all over the
    //   place" is, and the two dragged wheels are why the same robot turned so badly.
    //   654V_v1 had five pairs: its turn went from 62 to 162 degrees and 0.76 to 5.98 u/s.
    //   654V_v2 and 360RpmDrivetrain have none, and measure bit-for-bit identically either way —
    //   which is the control that says this changes nothing on a robot that was already clean.
    //
    // ONLY pairs that already overlap in the REST POSE are ignored, and that scoping is the whole
    // argument for doing it at all: parts built into each other are parts real hardware bolts
    // together, and bolted parts do not push each other apart. Anything that collides only once a
    // mechanism moves — a claw closing onto the frame — still collides, because it does not overlap
    // here. Robots arrive from player CAD (see the upload pipeline), so this has to be automatic
    // rather than a note in a README. Pass a report list to get the
    // offending pairs back, so the geometry can be corrected at the source.
    public static int IgnoreBuiltInSelfOverlaps(ArticulationBody root, List<string> report = null)
    {
        if (root == null) return 0;
        Physics.SyncTransforms();

        var colliders = new List<Collider>();
        foreach (Collider c in root.GetComponentsInChildren<Collider>(true))
            if (c != null && c.enabled && !c.isTrigger && c.gameObject.activeInHierarchy) colliders.Add(c);

        // The owning link of each collider, resolved once. GetComponentInParent walks the hierarchy
        // and this is an O(n^2) pass over a few hundred colliders.
        var owners = new ArticulationBody[colliders.Count];
        for (int i = 0; i < colliders.Count; i++)
            owners[i] = colliders[i].GetComponentInParent<ArticulationBody>(true);

        // The link each one is JOINTED to — its nearest ancestor body, which is not the same thing
        // as its nearest ancestor. See the exemption below.
        var jointParents = new Dictionary<ArticulationBody, ArticulationBody>();
        foreach (ArticulationBody body in root.GetComponentsInChildren<ArticulationBody>(true))
        {
            ArticulationBody parent = null;
            for (Transform t = body.transform.parent; t != null && parent == null; t = t.parent)
                parent = t.GetComponent<ArticulationBody>();
            jointParents[body] = parent;
        }

        int ignored = 0;
        for (int i = 0; i < colliders.Count; i++)
        {
            for (int j = i + 1; j < colliders.Count; j++)
            {
                ArticulationBody a = owners[i], b = owners[j];
                if (a == null || b == null || a == b) continue;
                // Parent and child of the same JOINT are never collided by PhysX anyway. This used
                // to ask whether one was a hierarchy descendant of the other, which is a different
                // question and was only accidentally the same one: every link was jointed straight
                // to the chassis, so descendant and child coincided. The moment a link went in
                // BETWEEN — the wheel droop links, WheelDroopRig — the chassis and the wheels became
                // grandparent and grandchild, PhysX started colliding them, and this exemption
                // silently skipped exactly the pairs that needed clearing: 654V_v2 threw itself onto
                // its back inside 1.5 s, gaining height as it went.
                if (jointParents.TryGetValue(a, out ArticulationBody aParent) && aParent == b) continue;
                if (jointParents.TryGetValue(b, out ArticulationBody bParent) && bParent == a) continue;
                if (!OverlapsAtRest(colliders[i], colliders[j], out float depth)) continue;

                Physics.IgnoreCollision(colliders[i], colliders[j], true);
                ignored++;
                report?.Add($"{a.name}/{colliders[i].name} <-> {b.name}/{colliders[j].name} " +
                            $"({depth * 100f:0.0} mm)");
            }
        }
        return ignored;
    }

    // A wheel on a droop link has to be allowed to move up into the frame.
    //
    // PhysX never collides the two links of a joint, which is why a wheel bolted straight to the
    // chassis can sit inside the frame rails as it does on every real robot. WheelDroopRig puts a
    // link BETWEEN them, and that exemption does not reach across it: the wheel and the chassis
    // become grandchild and grandparent, and PhysX starts collidng them. Clearing the pairs that
    // already overlap at rest is not enough either, because the whole point of the droop joint is
    // that the wheel MOVES — a few millimetres up, straight into frame it did not overlap when it
    // was parked.
    //
    // So the exemption is restored explicitly across the droop: a wheel link and the link its droop
    // joints to never collide, whatever the travel does. They are millimetres apart by construction
    // and mechanically one assembly; nothing is being hidden that a real robot would feel.
    public static int IgnoreAcrossDroop(ArticulationBody root)
    {
        if (root == null) return 0;
        int cleared = 0;
        foreach (ArticulationBody droop in root.GetComponentsInChildren<ArticulationBody>(true))
        {
            if (droop == null || droop == root) continue;
            if (droop.jointType != ArticulationJointType.PrismaticJoint) continue;
            if (!droop.name.StartsWith(RobotMotorController.WheelDroopNamePrefix)) continue;

            ArticulationBody above = null;
            for (Transform t = droop.transform.parent; t != null && above == null; t = t.parent)
                above = t.GetComponent<ArticulationBody>();
            if (above == null) continue;

            foreach (Collider below in droop.GetComponentsInChildren<Collider>(true))
            {
                if (below == null || below.isTrigger) continue;
                foreach (Collider other in above.GetComponentsInChildren<Collider>(true))
                {
                    if (other == null || other.isTrigger) continue;
                    // Only colliders the LINK above owns: anything under another body of its own is
                    // that body's business, and jointing across it is not what this is about.
                    if (other.GetComponentInParent<ArticulationBody>(true) != above) continue;
                    Physics.IgnoreCollision(below, other, true);
                    cleared++;
                }
            }
        }
        return cleared;
    }

    // Below this, an "overlap" is two boxes touching at a shared face, not one part inside another.
    // 0.001 units is 0.1 mm at this project's scale.
    public const float RestPoseOverlapEpsilon = 0.001f;

    // Do these two colliders interpenetrate where the robot stands right now, by more than a
    // touching face? The AABB reject comes first because ComputePenetration is a real geometry
    // query and the pass above asks it of tens of thousands of pairs.
    public static bool OverlapsAtRest(Collider a, Collider b, out float depth)
    {
        depth = 0f;
        if (a == null || b == null || !a.bounds.Intersects(b.bounds)) return false;
        if (!Physics.ComputePenetration(a, a.transform.position, a.transform.rotation,
                b, b.transform.position, b.transform.rotation, out _, out depth)) return false;
        return depth > RestPoseOverlapEpsilon;
    }
}
