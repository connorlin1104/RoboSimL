using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// The joint-authoring core, split out so the headless validator can drive it without the window.
public static class AddMechanismJoint
{
    public enum JointType { Revolute, Continuous, Prismatic, Fixed }

    // How a mechanism is actuated from its button(s), independent of the joint's DOF type. Auto
    // classifies by joint type (revolute/continuous -> hold-to-run motor, prismatic -> pneumatic
    // toggle); Toggle forces a binary snap between the limits (a piston-driven pivot/flipper);
    // HoldToRun forces a velocity motor.
    public enum Actuation { Auto, HoldToRun, Toggle }

    // Optional authoring extras for Apply. All default to "single picked part, forward direction,
    // auto actuation", so the legacy 7-arg overload keeps working unchanged.
    public struct Options
    {
        public GameObject[] alsoMove;   // plain parts to fold into the one driven link
        public bool reverseDirection;   // flip motor sense / swap pneumatic endpoints
        public Actuation actuation;
    }

    // Authoring extras for ApplyPassiveArm. No direction to reverse and no actuation to choose:
    // nothing drives a passive arm.
    public struct PassiveArmOptions
    {
        public GameObject[] alsoMove;   // plain parts to fold into the one hinged link
        public bool returnToRest;       // the rubber band
        public float bandStrength;      // x the arm's own weight; <= 0 takes the component default
    }

    private const float WorldScaleFactor = 10f;  // this project's world: 1 scaled unit = 0.1 m
    private const float DefaultLinkMass = 1f;     // fallback mass for a split link with no closed mesh
    private const float MinSplitMass = 1e-3f;     // below this the geometry mass is treated as absent

    // Configures the link's ArticulationBody as the requested joint (type -> DOF locks -> anchors
    // -> limits, matching the URDF importer's AdjustMovement and the post-processor's anchor
    // re-derivation), then wires (or removes) the mechanism and refreshes the catalog. When the link
    // is a plain mesh part with no body, first splits a new link off the chassis (adds the body + a
    // geometry-derived mass). Throws on any precondition failure. useUndo=false for batch/headless callers.
    public static void Apply(GameObject link, JointType type, Vector3 axis, Vector3 anchor,
        float lowerLimit, float upperLimit, bool useUndo)
        => Apply(link, type, axis, anchor, lowerLimit, upperLimit, default, useUndo);

    // Full overload: adds part-grouping (the driven link co-rotates a whole axle while the unlisted
    // motor housing stays welded), a reverse-direction flip, and an actuation override (drive a
    // revolute as a pneumatic toggle — a piston-driven pivot). See Options.
    public static void Apply(GameObject link, JointType type, Vector3 axis, Vector3 anchor,
        float lowerLimit, float upperLimit, Options options, bool useUndo)
    {
        if (link == null) throw new ArgumentNullException(nameof(link));

        RobotMechanisms registry = link.GetComponentInParent<RobotMechanisms>();
        if (registry == null)
            throw new InvalidOperationException(
                $"'{link.name}' is not under a set-up robot (no RobotMechanisms). Run " +
                "Set Up Imported Robot first.");
        GameObject root = registry.gameObject;

        ArticulationBody body = ConfigureJointLink(link, type, axis, anchor, lowerLimit, upperLimit, options, registry, useUndo);

        string id = MechanismRegistry.Slugify(link.name);
        if (type == JointType.Fixed)
        {
            MechanismRegistry.RemoveMechanism(registry, id, useUndo);
            // A weld has nothing to spring back to. WireMechanism strips a band on the powered
            // paths; this is the one path that never reaches it.
            MechanismBuildUtil.RemoveComponents<PassiveArm>(link, useUndo);
        }
        else
        {
            MechanismRegistry.MechKind kind = ResolveKind(body, options.actuation);
            RobotMechanisms.Mechanism mech = MechanismRegistry.WireMechanism(body, link, kind, useUndo);
            ApplyDirection(mech, body, options.reverseDirection, useUndo);
            MechanismRegistry.RegisterMechanism(registry, mech, useUndo);
        }
        MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, root.name, registry);

        EditorUtility.SetDirty(body);
        EditorUtility.SetDirty(registry);
        if (root.scene.IsValid()) EditorSceneManager.MarkSceneDirty(root.scene);
    }

    // The passive-arm counterpart of Apply: the same joint core, and then — instead of the actuator
    // and registry record that make a link a button mechanism — a PassiveArm with its band sized
    // and baked. Public, and useUndo=false capable, so PassiveArmValidation drives the path the
    // window drives. Returns the arm. Throws on any precondition failure.
    public static PassiveArm ApplyPassiveArm(GameObject link, Vector3 axis, Vector3 anchor,
        float lowerLimit, float upperLimit, PassiveArmOptions options, bool useUndo)
    {
        if (link == null) throw new ArgumentNullException(nameof(link));

        RobotMechanisms registry = link.GetComponentInParent<RobotMechanisms>();
        if (registry == null)
            throw new InvalidOperationException(
                $"'{link.name}' is not under a set-up robot (no RobotMechanisms). Run " +
                "Set Up Imported Robot first.");
        GameObject root = registry.gameObject;

        ArticulationBody body = ConfigureJointLink(link, JointType.Revolute, axis, anchor, lowerLimit, upperLimit,
            new Options { alsoMove = options.alsoMove }, registry, useUndo);

        // Whatever powered this link before goes, record first: a passive arm is not on the button
        // router's list, and a stale record would keep offering the config screen a button whose
        // actuator is about to be destroyed. Swept by WHERE the actuator lives, not by slugged
        // name, for the reason Build Chain gives — duplicate CAD names would let a name-keyed
        // removal destroy some other mechanism's motor.
        if (registry.mechanisms != null)
        {
            foreach (RobotMechanisms.Mechanism stale in registry.mechanisms.ToArray())
            {
                if (stale == null || MechanismBuildUtil.MechanismLink(stale) != link) continue;
                MechanismRegistry.RemoveMechanism(registry, stale.id, useUndo);
                MechanismBuildUtil.ClearMechanismBindings(registry.robotId, stale.id);
                // The player's style choice for a mechanism that no longer exists — the cleanup
                // Delete Mechanism does, so entries cannot accumulate under a dead id. Saved only
                // when something was actually dropped, so a build never writes an empty map.
                ButtonMap map = ControllerMapSettings.Load(registry.robotId);
                int stylesBefore = map.styles != null ? map.styles.Count : 0;
                ControllerMapSettings.RemoveStyle(map, stale.id);
                if ((map.styles != null ? map.styles.Count : 0) != stylesBefore)
                    ControllerMapSettings.Save(registry.robotId, map);
            }
        }
        // Any actuator on the link goes — a passive arm is not powered.
        MechanismBuildUtil.RemoveComponents<MotorActuator>(link, useUndo);
        MechanismBuildUtil.RemoveComponents<PneumaticActuator>(link, useUndo);
        // The blanket STAYS (added if it was not there): the arm must not collide with the rest of
        // its own robot, so the band only ever moves this one part and a returning arm can never
        // shove the chassis or another mechanism. It still collides with everything OUTSIDE the
        // robot — pieces, walls, the floor — which is the whole point of a deflector.
        MechanismBuildUtil.AddOrGet<IgnoreRobotSelfCollision>(link, useUndo);

        PassiveArm arm = MechanismBuildUtil.AddOrGet<PassiveArm>(link, useUndo);
        if (useUndo) Undo.RecordObject(arm, "Add or Fix Mechanism Joint");
        arm.body = body;
        arm.returnToRest = options.returnToRest;
        arm.bandStrength = options.bandStrength > 0f ? options.bandStrength : PassiveArm.DefaultBandStrength;

        // The band is sized against gravity's torque on the arm held out: mass x g x the
        // PERPENDICULAR distance from the hinge line to the centre of what it moves. The hinge is
        // read back off the body's anchor frame — the frame Set Starting Pose reads, and the joint
        // itself — rather than off the axis this was handed, which the core normalises and
        // re-anchors on the way in.
        if (!StartingPose.TryJointFrame(body, out Vector3 axisW, out Vector3 pivotW))
            throw new InvalidOperationException($"'{link.name}' did not come out of the joint core as a hinge.");
        Vector3 centreW = MechanismBuildUtil.BoundsCenterOrOrigin(link);
        float leverArm = Vector3.ProjectOnPlane(centreW - pivotW, axisW).magnitude;
        arm.SizeBand(leverArm, Mathf.Abs(Physics.gravity.y));
        arm.BakeDrive();

        Debug.Log($"Passive arm '{link.name}': {arm.DescribeBand()}, cap {arm.bandForceLimit:0.#} " +
                  $"(mass {body.mass:0.###} kg, {leverArm:0.##} u lever arm). It is muted against its own " +
                  "robot and collides only with game pieces, walls and the floor.", link);

        MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, root.name, registry);

        EditorUtility.SetDirty(body);
        EditorUtility.SetDirty(registry);
        EditorUtility.SetDirty(arm);
        if (root.scene.IsValid()) EditorSceneManager.MarkSceneDirty(root.scene);
        return arm;
    }

    // Turns `link` into a configured ArticulationBody joint of `type` (DOF locks, axis anchorRotation,
    // parent-anchor re-derivation, travel limits) WITHOUT wiring an actuator or touching the
    // registry/catalog — the reusable core shared by Apply (which then wires/registers a button
    // mechanism) and the Build Chain tool (which then attaches a JointCoupler instead). When
    // the link is a plain mesh part with no body, first splits a new link off the chassis (adds the
    // body + a geometry-derived mass). `registry` supplies the robot root (mass frame, tag,
    // drivetrain-wheel guard). Throws on any precondition failure. Returns the configured body.
    internal static ArticulationBody ConfigureJointLink(GameObject link, JointType type, Vector3 axis,
        Vector3 anchor, float lowerLimit, float upperLimit, Options options, RobotMechanisms registry, bool useUndo)
    {
        GameObject root = registry.gameObject;

        // Fold any "parts that move together" into this link BEFORE it gets a body, so the driven
        // link is the whole axle (its mass covers them) while the unlisted motor housing stays welded
        // to the chassis. Only meaningful for a moving joint.
        bool mergedExtras = type != JointType.Fixed && MergeIntoLink(link, options.alsoMove, useUndo);

        // A URDF link already carries an ArticulationBody; a plain FBX part does not. When it
        // doesn't, split a new moving link off its rigid parent: adding the body moves this part's
        // colliders/meshes out of the chassis body into their own link, jointed to the nearest
        // ancestor body below. Needs a rigged chassis above it, and there's no mechanism to remove
        // yet, so Fixed is meaningless here.
        ArticulationBody body = link.GetComponent<ArticulationBody>();
        if (body == null)
        {
            if (FindParentBodyOf(link.transform) == null)
                throw new InvalidOperationException(
                    $"'{link.name}' has no ArticulationBody and no rigged chassis above it. Run Set Up " +
                    "Imported Robot first, then pick the part that should move.");
            if (type == JointType.Fixed)
                throw new InvalidOperationException(
                    $"'{link.name}' isn't a moving link yet, so there's nothing to make Fixed. Pick " +
                    "Revolute, Continuous, or Prismatic to split it off as a mechanism.");

            // Size the new link's mass from its geometry (part name -> density) before it gets a body.
            float density = RobotPartClassifier.TryGetDensity(link.name, out float d)
                ? d : RobotPartClassifier.DefaultDensity;
            float massKg = RobotMassFromGeometry.MassForLinkNode(link, root.transform, WorldScaleFactor, density);

            body = useUndo ? Undo.AddComponent<ArticulationBody>(link) : link.AddComponent<ArticulationBody>();
            body.mass = massKg > MinSplitMass ? massKg : DefaultLinkMass;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            body.angularDamping = 0.05f;
            body.ResetCenterOfMass();
            body.ResetInertiaTensor(); // from the colliders that just became this link's

            // The split-off geometry must keep the robot's tag so the match loaders still see it.
            if (useUndo) Undo.RecordObject(link, "Add or Fix Mechanism Joint");
            link.tag = root.tag;
        }
        else if (mergedExtras)
        {
            // Extra geometry just joined an existing link — refresh its mass distribution.
            if (useUndo) Undo.RecordObject(body, "Add or Fix Mechanism Joint");
            body.ResetCenterOfMass();
            body.ResetInertiaTensor();
        }

        // Drivetrain wheels belong to the joysticks via RobotMotorController, not the buttons.
        RobotMotorController motor = root.GetComponent<RobotMotorController>();
        if (motor != null && ((motor.leftWheels != null && Array.IndexOf(motor.leftWheels, body) >= 0) ||
                              (motor.rightWheels != null && Array.IndexOf(motor.rightWheels, body) >= 0)))
            throw new InvalidOperationException(
                $"'{link.name}' is a drivetrain wheel wired to the joysticks — it can't be a button mechanism.");

        if (type != JointType.Fixed)
            axis = axis.sqrMagnitude < 1e-8f ? Vector3.right : axis.normalized;

        if (useUndo) Undo.RecordObject(body, "Add or Fix Mechanism Joint");

        // Type first (changing it resets the drives), then the DOF locks + anchor rotation exactly
        // as the importer's AdjustMovement would set them for a joint of this type.
        switch (type)
        {
            case JointType.Revolute:
            case JointType.Continuous:
                body.jointType = ArticulationJointType.RevoluteJoint;
                body.linearLockX = ArticulationDofLock.LockedMotion;
                body.linearLockY = ArticulationDofLock.LockedMotion;
                body.linearLockZ = ArticulationDofLock.LockedMotion;
                body.twistLock = type == JointType.Continuous
                    ? ArticulationDofLock.FreeMotion : ArticulationDofLock.LimitedMotion;
                body.anchorRotation = Quaternion.FromToRotation(Vector3.right, -axis);
                break;
            case JointType.Prismatic:
                body.jointType = ArticulationJointType.PrismaticJoint;
                body.linearLockX = ArticulationDofLock.LimitedMotion;
                body.linearLockY = ArticulationDofLock.LockedMotion;
                body.linearLockZ = ArticulationDofLock.LockedMotion;
                body.anchorRotation = Quaternion.FromToRotation(Vector3.right, axis);
                break;
            case JointType.Fixed:
                body.jointType = ArticulationJointType.FixedJoint;
                break;
        }

        body.anchorPosition = anchor;

        // Re-derive the parent-side anchor from the actual (already-scaled) transforms with
        // matchAnchors off — the same fix the post-processor's scale bake uses, or PhysX snaps the
        // link back on the first Simulate().
        MechanismBuildUtil.RederiveParentAnchors(body);

        // Travel limits (degrees for revolute, scaled units for prismatic; set BEFORE WireMechanism
        // because the pneumatic reads these as its endpoints).
        if (type == JointType.Revolute || type == JointType.Prismatic)
        {
            ArticulationDrive drive = body.xDrive;
            drive.lowerLimit = Mathf.Min(lowerLimit, upperLimit);
            drive.upperLimit = Mathf.Max(lowerLimit, upperLimit);
            body.xDrive = drive;
        }

        return body;
    }

    // Nearest ArticulationBody strictly above a transform — the parent link a joint connects to.
    // Used before the split link has its own body, to confirm there's a rigged chassis to joint it to.
    private static ArticulationBody FindParentBodyOf(Transform t)
    {
        for (Transform p = t.parent; p != null; p = p.parent)
        {
            ArticulationBody ancestor = p.GetComponent<ArticulationBody>();
            if (ancestor != null) return ancestor;
        }
        return null;
    }

    // Reparents each extra part under the driven link so the whole axle co-rotates as one body.
    // Only plain (un-rigged) parts can join — a part that's already its own link can't be absorbed.
    // Reparenting keeps world position, so the geometry doesn't jump. Returns true if anything moved.
    private static bool MergeIntoLink(GameObject link, GameObject[] alsoMove, bool useUndo)
    {
        if (alsoMove == null) return false;

        // Validate EVERY entry before moving anything, so a bad one can't leave the hierarchy
        // half-reparented. Skip entries already inside the link (idempotent re-apply) before the
        // rigged-link check, or a nested link already part of this driven subtree would false-trip it.
        var toMove = new List<Transform>();
        foreach (GameObject part in alsoMove)
        {
            if (part == null || part == link) continue;
            if (part.transform.IsChildOf(link.transform)) continue; // already part of the link
            if (part.GetComponentInChildren<ArticulationBody>(true) != null)
                throw new InvalidOperationException(
                    $"'{part.name}' already contains a rigged link, so it can't be merged into " +
                    $"'{link.name}'. Add only plain, un-rigged parts to a driven link.");
            if (link.transform.IsChildOf(part.transform))
                throw new InvalidOperationException(
                    $"'{part.name}' is above the driven link '{link.name}' in the hierarchy. Pick the " +
                    "axle/output as the moving link, then add the parts attached to it — not the reverse.");
            toMove.Add(part.transform);
        }

        foreach (Transform t in toMove)
        {
            if (useUndo) Undo.SetTransformParent(t, link.transform, "Add or Fix Mechanism Joint");
            else t.SetParent(link.transform, worldPositionStays: true);
        }
        return toMove.Count > 0;
    }

    // The actuator kind for a driven joint: Toggle drives it as a binary pneumatic (snap between the
    // limits — a piston-driven pivot), HoldToRun as a velocity motor, Auto by the joint's DOF type.
    private static MechanismRegistry.MechKind ResolveKind(ArticulationBody body, Actuation actuation)
    {
        switch (actuation)
        {
            case Actuation.Toggle:    return MechanismRegistry.MechKind.Pneumatic;
            case Actuation.HoldToRun: return MechanismRegistry.MechKind.Motor;
            default:                  return MechanismRegistry.ClassifyMechanism(body);
        }
    }

    // Applies the reverse-direction flip to the freshly-wired actuator: motors invert their input
    // sense; pistons swap their two endpoints (and re-seat the rest target) so they start at the
    // other end.
    private static void ApplyDirection(RobotMechanisms.Mechanism mech, ArticulationBody body, bool reverse, bool useUndo)
    {
        if (mech == null) return;
        if (mech.motor != null)
        {
            if (useUndo) Undo.RecordObject(mech.motor, "Add or Fix Mechanism Joint");
            mech.motor.invert = reverse;
        }
        else if (mech.pneumatic != null && reverse)
        {
            PneumaticActuator p = mech.pneumatic;
            if (useUndo) Undo.RecordObject(p, "Add or Fix Mechanism Joint");
            (p.retractedTarget, p.extendedTarget) = (p.extendedTarget, p.retractedTarget);
            ArticulationDrive d = body.xDrive;
            d.target = p.startExtended ? p.extendedTarget : p.retractedTarget;
            body.xDrive = d;
        }
    }
}
