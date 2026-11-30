using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static MechanismBuildUtil;

// Headless-runnable core (window/core split like Dr4bLiftSetup).
public static class PneumaticSetup
{
    private const string UndoName = "Build Pneumatic";
    public const float MmPerUnit = 100f; // 1 world unit = 0.1 m = 100 mm

    public struct Options
    {
        public GameObject link;              // the rod (Linear) or the rotating part (Rotary)
        public PneumaticRig.RigMode mode;
        public GameObject barrel;            // Linear only; validation + Auto axis
        public List<GameObject> alsoMove;
        public float strokeMm;               // Linear
        public float retractedDeg, extendedDeg; // Rotary
        public PneumaticRig.RigAxis axisPreset;
        public Vector3 customAxis;
        public Vector3 anchor;
        public Transform pivotMarker;        // Rotary: the moving metal's hinge (anchor override)
        public GameObject pneumaticBody;     // Rotary: optional cosmetic cylinder body (swivels)
        public GameObject cylinderRod;       // Rotary: optional cosmetic cylinder rod (swivels + extends)
        public Transform pneumaticPivot;     // Rotary: optional cylinder mount (its swivel pivot)
        public bool flipRod;                 // Rotary: flip the cosmetic rod's slide direction
        public bool reverse;
        public bool startExtended;
        public bool autoAssignButton;
        public string displayName;
    }

    // Build or UPDATE (same link → replaced in place; AddMechanismJoint.Apply retypes the existing
    // joint, WireMechanism strips the stale actuator, RegisterMechanism replaces by id — so no
    // manual clean step exists in this workflow). Throws on any precondition failure.
    public static string Build(Options o, bool useUndo)
    {
        if (o.link == null)
            throw new InvalidOperationException("Assign the moving part (the rod / the rotating part) first.");
        RobotMechanisms registry = o.link.GetComponentInParent<RobotMechanisms>();
        if (registry == null)
            throw new InvalidOperationException(
                $"'{o.link.name}' is not under a set-up robot (no RobotMechanisms). Run Set Up Imported Robot first.");

        bool linear = o.mode == PneumaticRig.RigMode.Linear;
        if (linear)
        {
            if (o.strokeMm <= 0f)
                throw new InvalidOperationException("Stroke must be positive (millimeters — a VEX cylinder is ~50).");
            if (o.barrel != null && (o.barrel == o.link || o.barrel.transform.IsChildOf(o.link.transform)))
                throw new InvalidOperationException(
                    $"The barrel '{o.barrel.name}' is (inside) the rod '{o.link.name}' — it would slide out with it. " +
                    "The barrel is the STATIONARY body; pick the rod as the moving part.");
        }
        else if (Mathf.Abs(o.extendedDeg - o.retractedDeg) < 1e-3f)
        {
            throw new InvalidOperationException("Retracted and extended angles are the same — nothing would move.");
        }

        // Rotary cosmetic cylinder parts (optional): each must be a separate chassis mesh, not the metal.
        if (!linear)
        {
            ValidateCosmetic(o.pneumaticBody, o.link, "cylinder body");
            ValidateCosmetic(o.cylinderRod, o.link, "cylinder rod");
            if (o.pneumaticBody != null && o.cylinderRod == o.pneumaticBody)
                throw new InvalidOperationException("The cylinder body and cylinder rod are the same object — " +
                    "pick the barrel as the body and the extending part as the rod.");
        }

        // Mechanism ids come from the link's name; a second link slugging to the same id would
        // silently replace the first mechanism's registration.
        string id = MechanismRegistry.Slugify(o.link.name);
        RobotMechanisms.Mechanism clash = registry.Find(id);
        GameObject clashHolder = clash == null ? null
            : clash.motor != null ? clash.motor.gameObject
            : clash.pneumatic != null ? clash.pneumatic.gameObject : null;
        if (clashHolder != null && clashHolder != o.link)
            throw new InvalidOperationException(
                $"Another mechanism already uses the id '{id}' (on '{clashHolder.name}'). Rename " +
                $"'{o.link.name}' so the ids stay unique, then Build again.");

        int group = 0;
        if (useUndo)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            group = Undo.GetCurrentGroup();
        }

        // Renaming the link between edits changes its id — sweep any OTHER mechanism registered on
        // this same link (its actuator is about to be replaced anyway), or the old id's registry
        // row and button bindings would dangle forever.
        foreach (RobotMechanisms.Mechanism stale in registry.mechanisms.ToArray())
        {
            if (stale == null || stale.id == id) continue;
            GameObject holder = stale.motor != null ? stale.motor.gameObject
                : stale.pneumatic != null ? stale.pneumatic.gameObject : null;
            if (holder != o.link) continue;
            MechanismRegistry.RemoveMechanism(registry, stale.id, useUndo);
            MechanismBuildUtil.ClearMechanismBindings(registry.robotId, stale.id);
        }

        // Axis / anchor / endpoints per mode.
        ResolveAxisAnchor(o, linear, out Vector3 axis, out Vector3 jointAnchor);
        float lower = linear ? 0f : o.retractedDeg;
        float upper = linear ? o.strokeMm / MmPerUnit : o.extendedDeg;

        // The one shared joint core: splits/retypes the link, folds alsoMove in, wires the
        // PneumaticActuator (Toggle) with the limits as its endpoints, registers it in the
        // registry + catalog. Idempotent per link.
        AddMechanismJoint.Apply(o.link, linear ? AddMechanismJoint.JointType.Prismatic : AddMechanismJoint.JointType.Revolute,
            axis, jointAnchor, lower, upper,
            new AddMechanismJoint.Options
            {
                alsoMove = (o.alsoMove != null && o.alsoMove.Count > 0) ? o.alsoMove.ToArray() : null,
                reverseDirection = o.reverse,
                actuation = AddMechanismJoint.Actuation.Toggle,
            },
            useUndo);

        // Keep the moving link from colliding with the rest of its own robot. Sibling ArticulationBody
        // links collide, so a rough-CAD rod/doinker that clips a drivetrain wheel or the chassis would
        // otherwise push the bot around (the "creeps backward while retracted" bug). It still hits pieces.
        MechanismBuildUtil.AddOrGet<IgnoreRobotSelfCollision>(o.link, useUndo);

        // Display name + start pose on the freshly-wired actuator.
        RobotMechanisms.Mechanism mech = registry.Find(id);
        if (mech != null && mech.pneumatic != null)
        {
            if (useUndo) Undo.RecordObject(mech.pneumatic, UndoName);
            mech.pneumatic.startExtended = o.startExtended;
            if (o.startExtended)
            {
                ArticulationBody body = o.link.GetComponent<ArticulationBody>();
                ArticulationDrive d = body.xDrive;
                d.target = mech.pneumatic.extendedTarget;
                body.xDrive = d;
            }
            mech.displayName = string.IsNullOrEmpty(o.displayName) ? "Pneumatic" : o.displayName;
            MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, registry.gameObject.name, registry);
            AssetDatabase.SaveAssets(); // flush the catalog so Configure Controller shows the new name
        }

        // Buttons: always re-cleared (so an edit never stacks), re-assigned as a single toggle —
        // Prismatic forces the toggle button style for BOTH modes, same trick the Add/Fix tool
        // uses for its rotating piston. ButtonRouter then fires it with zero changes.
        MechanismBuildUtil.ClearMechanismBindings(registry.robotId, id);
        string buttonNote = "kept clear (assign in Configure Controller)";
        if (o.autoAssignButton)
            buttonNote = MechanismAutoDetect.AssignButtons(registry.robotId, id, AddMechanismJoint.JointType.Prismatic);

        // The rig record makes this pneumatic listable/editable next time the window opens.
        PneumaticRig rig = MechanismBuildUtil.AddOrGet<PneumaticRig>(o.link, useUndo);
        if (useUndo) Undo.RecordObject(rig, UndoName);

        // Clear cosmetic cylinder parts from a PRIOR build (rig fields still hold the old ones here)
        // — covers editing the cylinder, or switching a rotary build to linear.
        RemoveCylinderFollower(rig.pneumaticBody, useUndo);
        RemoveCylinderFollower(rig.cylinderRod, useUndo);

        rig.mode = o.mode;
        rig.displayName = mech != null ? mech.displayName : o.displayName;
        rig.barrel = o.barrel;
        rig.alsoMove = o.alsoMove != null ? new List<GameObject>(o.alsoMove) : new List<GameObject>();
        rig.strokeMm = o.strokeMm;
        rig.retractedDeg = o.retractedDeg;
        rig.extendedDeg = o.extendedDeg;
        rig.axisPreset = o.axisPreset;
        rig.customAxis = o.customAxis;
        rig.anchor = o.anchor;
        rig.pivotMarker = o.pivotMarker;
        rig.pneumaticBody = linear ? null : o.pneumaticBody;
        rig.cylinderRod = linear ? null : o.cylinderRod;
        rig.pneumaticPivot = linear ? null : o.pneumaticPivot;
        rig.flipRod = o.flipRod;
        rig.reverse = o.reverse;
        rig.startExtended = o.startExtended;
        rig.autoAssignButton = o.autoAssignButton;

        // Rotary: make the cylinder body/rod follow the moving metal off the two pivots (cosmetic).
        if (!linear && (o.pneumaticBody != null || o.cylinderRod != null))
            WireRotaryCylinder(o, registry, useUndo);

        if (useUndo) Undo.CollapseUndoOperations(group);
        EditorUtility.SetDirty(registry);
        EditorUtility.SetDirty(rig);
        if (registry.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(registry.gameObject.scene);

        return
            $"Built the {(linear ? "linear" : "rotary")} pneumatic '{rig.displayName}' on '{o.link.name}'.\n\n" +
            (linear
                ? $"• Rod slides 0 → {o.strokeMm} mm ({o.strokeMm / MmPerUnit:0.###} units){(o.barrel != null ? $"; barrel '{o.barrel.name}' stays put" : "")}.\n"
                : $"• Metal swings {o.retractedDeg}° → {o.extendedDeg}° about its pivot" +
                  ((o.pneumaticBody != null || o.cylinderRod != null)
                      ? $"; cylinder {(o.pneumaticBody != null ? "body" : "")}{(o.pneumaticBody != null && o.cylinderRod != null ? "+rod" : o.cylinderRod != null ? "rod" : "")} follows it"
                      : "") + ".\n") +
            $"• Button: {buttonNote}. Press toggles extend/retract; the piston always reaches its endpoint (force uncapped).\n" +
            "• The moving link no longer collides with its own wheels/chassis, so a rough-CAD part can't push the bot.\n" +
            "• Rebuild any time — this window's Edit updates it in place.\n\n" +
            "IMPORTANT: the field spawns the robot PREFAB at Play, not this scene object. APPLY THESE " +
            "CHANGES TO THE PREFAB (Prefab Mode, or Overrides > Apply All) or they won't spawn.";
    }

    // Delete one built pneumatic: mechanism + bindings + actuator gone, the link's ArticulationBody
    // removed (its colliders re-weld to the chassis), the rig record removed. Geometry is untouched;
    // alsoMove parts stay where the build reparented them (they're plain meshes on the same weld).
    public static string Strip(RobotMechanisms registry, PneumaticRig rig, bool useUndo)
    {
        if (registry == null || rig == null)
            throw new InvalidOperationException("No robot/pneumatic to delete.");
        GameObject link = rig.gameObject;
        string id = MechanismRegistry.Slugify(link.name);

        int group = 0;
        if (useUndo)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Delete Pneumatic");
            group = Undo.GetCurrentGroup();
        }

        MechanismRegistry.RemoveMechanism(registry, id, useUndo); // destroys the actuator too
        MechanismBuildUtil.ClearMechanismBindings(registry.robotId, id);
        RemoveCylinderFollower(rig.pneumaticBody, useUndo); // rotary cosmetic cylinder body, if any
        RemoveCylinderFollower(rig.cylinderRod, useUndo);   // rotary cosmetic cylinder rod, if any
        MechanismBuildUtil.RemoveComponents<IgnoreRobotSelfCollision>(link, useUndo);

        ArticulationBody body = link.GetComponent<ArticulationBody>();
        if (body != null && !body.isRoot && !IsProtected(body, registry))
        {
            if (useUndo) Undo.DestroyObjectImmediate(body);
            else UnityEngine.Object.DestroyImmediate(body);
        }

        string label = rig.displayName;
        if (useUndo) Undo.DestroyObjectImmediate(rig);
        else UnityEngine.Object.DestroyImmediate(rig);

        MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, registry.gameObject.name, registry);
        AssetDatabase.SaveAssets();
        if (useUndo) Undo.CollapseUndoOperations(group);
        EditorUtility.SetDirty(registry);
        if (registry.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(registry.gameObject.scene);

        return $"Deleted the pneumatic '{label}' on '{link.name}' — the part is a plain welded mesh " +
               "again. Remember to apply the change to the PREFAB.";
    }

    private static void ResolveAxisAnchor(Options o, bool linear, out Vector3 axis, out Vector3 anchor)
    {
        axis = Vector3.right;
        anchor = o.anchor;

        switch (o.axisPreset)
        {
            case PneumaticRig.RigAxis.X: axis = Vector3.right; break;
            case PneumaticRig.RigAxis.Y: axis = Vector3.up; break;
            case PneumaticRig.RigAxis.Z: axis = Vector3.forward; break;
            case PneumaticRig.RigAxis.Custom:
                axis = o.customAxis.sqrMagnitude > 1e-8f ? o.customAxis.normalized : Vector3.right;
                break;
            case PneumaticRig.RigAxis.Auto:
                if (linear && o.barrel != null &&
                    TryBoundsCenter(o.link, out Vector3 rodCenter) && TryBoundsCenter(o.barrel, out Vector3 barrelCenter) &&
                    (rodCenter - barrelCenter).sqrMagnitude > 1e-8f)
                {
                    // The rod extends AWAY from the barrel — much better than the generic
                    // longest-axis guess when a barrel is assigned.
                    Vector3 worldAxis = (rodCenter - barrelCenter).normalized;
                    axis = o.link.transform.InverseTransformDirection(worldAxis).normalized;
                    anchor = Vector3.zero;
                }
                else if (!linear && TryDrivetrainLateralLocal(o.link, out Vector3 lateralLocal))
                {
                    // A doinker/flipper hinges about the drivetrain's LATERAL axis (left↔right), exactly like
                    // the DR4B arms — deriving it from the wheels is right regardless of how the CAD is
                    // oriented, where the generic geometry guess (TryInferAxisAnchor) picked the wrong plane.
                    axis = lateralLocal;
                }
                else
                {
                    MechanismAutoDetect.TryInferAxisAnchor(o.link,
                        linear ? AddMechanismJoint.JointType.Prismatic : AddMechanismJoint.JointType.Revolute,
                        out axis, out anchor);
                }
                break;
        }

        // A pivot marker pinpoints the rotary hinge regardless of how the axis was chosen.
        if (!linear && o.pivotMarker != null)
            anchor = o.link.transform.InverseTransformPoint(o.pivotMarker.position);
    }

    // A cosmetic cylinder part must be a separate chassis mesh, never the moving metal (or its child).
    private static void ValidateCosmetic(GameObject part, GameObject metal, string role)
    {
        if (part == null) return;
        if (part == metal || part.transform.IsChildOf(metal.transform) || metal.transform.IsChildOf(part.transform))
            throw new InvalidOperationException(
                $"The {role} '{part.name}' overlaps the moving metal '{metal.name}' in the hierarchy. Pick the " +
                "cylinder parts (which stay on the chassis) separately from the METAL they push.");
        if (part.GetComponentInChildren<Renderer>(true) == null)
            throw new InvalidOperationException($"The {role} '{part.name}' has no mesh to move.");
    }

    // Rotary cosmetic: the moving metal (arm) is the real revolute joint; the cylinder BODY + ROD just
    // follow it, posed off the two pivots. Two shared helper empties are baked: a MOUNT in the chassis
    // frame (the parts swivel about it = the Pneumatic pivot) and a CONNECTION point parented under the
    // arm (so it rides the metal as it swings). PneumaticCylinderFollower re-aims each part from mount ->
    // connection every frame; the ROD also slides out to reach the connection (the visible stroke). The
    // parts are neutralized (no body; colliders off) so they never fight physics.
    private static void WireRotaryCylinder(Options o, RobotMechanisms registry, bool useUndo)
    {
        GameObject arm = o.link, body = o.pneumaticBody, rod = o.cylinderRod;
        Transform pivot = o.pneumaticPivot;

        RemoveCylinderFollower(body, useUndo); // idempotent: clear any leftover on these same parts
        RemoveCylinderFollower(rod, useUndo);

        GameObject anyCyl = body != null ? body : rod;

        // Mount = the Pneumatic pivot (where the cylinder is pinned to the chassis). Baked into a stable
        // empty under the robot root so the swivel frame can't drift with a moving marker.
        Vector3 mountPos = pivot != null ? pivot.position : ClosestOnBounds(anyCyl, BoundsCenterOrOrigin(arm));
        GameObject mount = new GameObject("Pneumatic Mount");
        if (useUndo) Undo.RegisterCreatedObjectUndo(mount, UndoName);
        MechanismBuildUtil.EnsureChildOf(mount.transform, registry.transform, useUndo);
        mount.transform.position = mountPos;

        // Connection = the clevis on the metal the rod reaches: the rod's far tip ALONG THE CYLINDER AXIS
        // (mount -> rod center, extended to the rod's far surface) if a rod is given, else the arm point
        // nearest the body. Using the centerline point — not an axis-aligned bounding-box corner — keeps the
        // rod's aim and slide collinear with the body, so it stays coming out of the body's end instead of
        // sliding off to one side. Parented under the arm so PhysX carries it as the metal swings.
        Vector3 connPos = rod != null ? AxisFarPoint(rod, mountPos)
                                      : ClosestOnBounds(arm, BoundsCenterOrOrigin(body));
        GameObject conn = new GameObject("Pneumatic Link");
        if (useUndo) Undo.RegisterCreatedObjectUndo(conn, UndoName);
        MechanismBuildUtil.EnsureChildOf(conn.transform, arm.transform, useUndo);
        conn.transform.position = connPos;

        // Body swivels about the mount only.
        if (body != null)
            AttachCosmetic(body, mount.transform, conn.transform, false, false, null, 0f, 0f, 0f, useUndo);

        // Rod swivels AND slides out by the chosen cylinder stroke, scaled by the metal's swing progress.
        // Keep the rod from being dragged by the body's transform (if nested) by lifting it to the chassis.
        if (rod != null)
        {
            if (body != null && (rod.transform.IsChildOf(body.transform) || body.transform.IsChildOf(rod.transform)))
                MechanismBuildUtil.EnsureChildOf(rod.transform, registry.transform, useUndo);

            // Read the resting/fired joint angles off the actuator (accounts for reverse + limit ordering)
            // so progress is 0 at rest and 1 when fired regardless of how the two angles were entered.
            PneumaticActuator act = arm.GetComponent<PneumaticActuator>();
            float lowRad = (act != null ? act.retractedTarget : o.retractedDeg) * Mathf.Deg2Rad;
            float highRad = (act != null ? act.extendedTarget : o.extendedDeg) * Mathf.Deg2Rad;
            AttachCosmetic(rod, mount.transform, conn.transform, true, o.flipRod, arm.GetComponent<ArticulationBody>(),
                o.strokeMm / MmPerUnit, lowRad, highRad, useUndo);
        }
    }

    // Neutralize a cosmetic part (strip any body, disable its colliders so a moving mesh can't wobble the
    // chassis) and wire the follower to swivel it about the mount, aimed at the connection. The rod also
    // gets its stroke + the metal joint so it slides out by the real cylinder travel as the metal swings.
    private static void AttachCosmetic(GameObject part, Transform mount, Transform connection, bool extend,
        bool flipExtend, ArticulationBody progressBody, float strokeUnits, float lowRad, float highRad, bool useUndo)
    {
        ArticulationBody stray = part.GetComponent<ArticulationBody>();
        if (stray != null)
        {
            if (useUndo) Undo.DestroyObjectImmediate(stray);
            else UnityEngine.Object.DestroyImmediate(stray);
        }
        MechanismBuildUtil.DisableColliders(part, useUndo);

        PneumaticCylinderFollower follower = MechanismBuildUtil.AddOrGet<PneumaticCylinderFollower>(part, useUndo);
        if (useUndo) Undo.RecordObject(follower, UndoName);
        follower.mount = mount;
        follower.connection = connection;
        follower.extend = extend;
        follower.flipExtend = flipExtend;
        follower.progressBody = progressBody;
        follower.maxExtendUnits = strokeUnits;
        follower.progressLowRad = lowRad;
        follower.progressHighRad = highRad;
        EditorUtility.SetDirty(follower);
    }

    // Remove a cosmetic cylinder follower + its helper empties and re-enable the colliders the build
    // disabled. Safe when the part is null or has none. Body + rod share the empties, so the first call
    // destroys them and the second sees them gone (Unity null) and no-ops.
    private static void RemoveCylinderFollower(GameObject part, bool useUndo)
    {
        if (part == null) return;
        PneumaticCylinderFollower follower = part.GetComponent<PneumaticCylinderFollower>();
        if (follower == null) return;

        DestroyGo(follower.mount, useUndo);
        DestroyGo(follower.connection, useUndo);
        if (useUndo) Undo.DestroyObjectImmediate(follower);
        else UnityEngine.Object.DestroyImmediate(follower);

        MechanismBuildUtil.EnableColliders(part, useUndo);
    }
}
