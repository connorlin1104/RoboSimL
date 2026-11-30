using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Robotics.UrdfImporter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using static MechanismRegistry;

// Post-processes a robot imported by the Unity URDF-Importer package so it fits this
// project's 10x-scale world (1 unit = 0.1 m, gravity -98.1) and drives with the same
// input wiring as the rest of the sim.
//
// Why bake the scale instead of scaling the imported root transform: ArticulationBody
// joint anchors live in link-local space and PhysX does not reliably compose a scaled
// ancestor transform into them — a scaled root stretches the meshes while the joints
// keep solving at 1x offsets and the rig tears itself apart on the first step. So we
// multiply the scale INTO the data instead: link origins (the baked joint offsets) x10,
// each link's Visuals/Collisions group x10, prismatic drive limits x10.
//
// It also rebuilds inertia for the new geometry, force-enables the root body, replaces
// the importer's legacy-input Controller with this project's RobotMotorController wired
// to the RobotControls input actions, tags everything "Player" for the match loaders,
// and registers the robot in the home-screen model catalog.
//
// Usage: import a URDF (GameObject > 3D Object > URDF Model (import)), select the imported root,
// then Tools > RoboSim > Robot > Set Up Imported Robot, which calls PostProcess.
// RunBatchValidateTestbot is the headless end-to-end check for -executeMethod runs.
public static class UrdfPostProcessor
{
    private const string UndoName = "Post-Process URDF Robot";
    private const string InputActionsPath = "Assets/RobotControls.inputactions";

    // Wheel velocity-drive tuning — matches what RobotMotorController.Awake() bakes at play
    // time, so edit-mode simulation (batch validation) behaves like play mode.
    private const float WheelDriveForceLimit = 700f;
    private const float WheelDriveDamping = 1000f;
    // Drivetrain-loss knobs — same values RobotMotorController re-applies to every wheel at play
    // (a real dt is never frictionless). Baked here so URDF wheels match in edit-mode simulation.
    private const float WheelRollingResistance = 0.3f;
    private const float WheelSpinDamping = 0.5f;

    // Core pipeline. Everything is collapsed into a single Undo group so one Ctrl+Z restores
    // the freshly imported robot.
    public static void PostProcess(GameObject root, float scaleFactor, bool replaceColliders, string wheelNameSubstring,
        bool keepUrdfInertials = false, bool massFromGeometry = true, float defaultDensity = RobotPartClassifier.DefaultDensity,
        bool mechanizeAllPoweredJoints = false,
        RobotMotorController.TractionPair tractionPair = RobotMotorController.TractionPair.None)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        UrdfLink[] links = root.GetComponentsInChildren<UrdfLink>(true);
        if (links.Length == 0)
            throw new InvalidOperationException($"'{root.name}' has no UrdfLink children — not an imported URDF robot.");

        // Idempotency guard: the scale bake is destructive (a second run turns a 10x robot into
        // a 100x one). A processed robot always carries RobotMotorController; a scaled
        // Visuals/Collisions group is the fallback signal for robots with no matched wheels.
        if (root.GetComponent<RobotMotorController>() != null)
            throw new InvalidOperationException(
                $"'{root.name}' already has a RobotMotorController — it has been post-processed. " +
                "Re-import the URDF to start over; running the scale bake twice would double it.");
        foreach (UrdfLink link in links)
        {
            foreach (Transform child in link.transform)
            {
                bool isGroup = child.GetComponent<UrdfVisuals>() != null || child.GetComponent<UrdfCollisions>() != null;
                if (isGroup && child.localScale.x >= scaleFactor * 0.9f)
                    throw new InvalidOperationException(
                        $"'{root.name}' looks already scaled ('{link.name}/{child.name}' localScale " +
                        $"{child.localScale.x:F1}) — running the scale bake twice would compound it.");
            }
        }

        Undo.IncrementCurrentGroup();
        Undo.SetCurrentGroupName(UndoName);
        int undoGroup = Undo.GetCurrentGroup();

        // -- 1) Scale bake. Never scale the articulation root transform; multiply the scale
        //       into link origins and the per-link Visuals/Collisions groups instead.
        int scaledGroups = 0;
        foreach (UrdfLink link in links)
        {
            Undo.RecordObject(link.transform, UndoName);
            link.transform.localPosition *= scaleFactor;

            foreach (Transform child in link.transform)
            {
                // The group's localScale carries both mesh size and the URDF origin offsets of
                // everything under it, so one multiply scales the whole part coherently. Child
                // links are siblings of these groups and are handled by the loop above.
                if (child.GetComponent<UrdfVisuals>() != null || child.GetComponent<UrdfCollisions>() != null)
                {
                    Undo.RecordObject(child, UndoName);
                    child.localScale *= scaleFactor;
                    scaledGroups++;
                }
            }
        }

        ArticulationBody[] bodies = root.GetComponentsInChildren<ArticulationBody>(true);
        foreach (ArticulationBody body in bodies)
        {
            Undo.RecordObject(body, UndoName);
            // Anchors are link-local offsets, so they must scale with the link origins or the
            // joints snap back when the origins spread 10x. The importer leaves anchorPosition
            // at (0,0,0) and only sets anchorRotation (UrdfJoint*.AdjustMovement), but scale it
            // anyway in case the robot was hand-tweaked after import.
            body.anchorPosition *= scaleFactor;

            // The parent-side anchor is what PhysX actually enforces when it builds the
            // articulation — matchAnchors does NOT recompute it from the transforms, and the
            // importer serializes it inconsistently (stale 1x link offsets on revolute/
            // continuous joints, plain (0,0,0) on prismatic ones). Trusting or merely scaling
            // it let the first Simulate() snap every link back to those poses: the whole robot
            // collapsed to 1x link spacing under 10x geometry, and pistons teleported into the
            // chassis (both caught by RunBatchValidateMechanisms). Re-derive it from the joint
            // frame's actual scaled pose instead, and pin matchAnchors off so nothing recomputes
            // it behind our back — the two sides are exactly consistent by construction.
            ArticulationBody parentBody = FindParentBody(body);
            if (parentBody != null)
            {
                Transform parentTransform = parentBody.transform;
                Transform childTransform = body.transform;
                body.matchAnchors = false;
                body.parentAnchorPosition =
                    parentTransform.InverseTransformPoint(childTransform.TransformPoint(body.anchorPosition));
                body.parentAnchorRotation =
                    Quaternion.Inverse(parentTransform.rotation) * (childTransform.rotation * body.anchorRotation);
            }
        }

        // -- 2) Prismatic joints: linear limits and max linear velocity are lengths -> scale.
        //       (Revolute limits are degrees and angular velocities are rad/s: scale-free.)
        int prismaticCount = 0;
        foreach (UrdfJointPrismatic prismatic in root.GetComponentsInChildren<UrdfJointPrismatic>(true))
        {
            ArticulationBody body = prismatic.GetComponent<ArticulationBody>();
            if (body == null) continue;
            ArticulationDrive drive = body.xDrive;
            drive.lowerLimit *= scaleFactor;
            drive.upperLimit *= scaleFactor;
            body.xDrive = drive;
            body.maxLinearVelocity *= scaleFactor;
            prismaticCount++;
        }

        // -- 3) Optionally replace the imported colliders (convex hulls / VHACD output) with
        //       the project's tight per-part boxes + wheel spheres.
        int removedColliders = 0;
        if (replaceColliders)
        {
            foreach (UrdfCollisions collisions in root.GetComponentsInChildren<UrdfCollisions>(true))
            {
                foreach (Collider collider in collisions.GetComponentsInChildren<Collider>(true))
                {
                    Undo.DestroyObjectImmediate(collider);
                    removedColliders++;
                }
            }
            GeneratePartColliders.Generate(root);
        }

        // -- 3.5) Mass from geometry: size each link's mass from its visual mesh volume x a density
        //         looked up from the part name, so a part exported without a Fusion physical material
        //         doesn't stay at the importer's silent 0.1 kg clamp. Mutually exclusive with
        //         keepUrdfInertials (which trusts the CAD masses); runs before step 4 so the inertia
        //         reset there rebuilds each tensor from the new mass.
        bool computeMass = massFromGeometry && !keepUrdfInertials;
        RobotMassFromGeometry.Report massReport = default;
        if (computeMass)
            massReport = RobotMassFromGeometry.Apply(root, scaleFactor, defaultDensity, useUndo: true);

        // -- 4) Inertia for the 10x geometry. URDF masses are kept in both modes; the
        //       tensors/centers must match the new size or the robot wobbles like 1x.
        if (keepUrdfInertials)
        {
            // Trust the URDF-authored mass properties (accurate CAD exports): scale the stored
            // values into the 10x world — COM is a length (x10), the tensor is mass·length²
            // (x100), rotations are scale-free — and push them onto the bodies now so edit-mode
            // simulation matches what UrdfInertial.Start() re-applies at play time.
            foreach (UrdfInertial inertial in root.GetComponentsInChildren<UrdfInertial>(true))
            {
                if (!inertial.useUrdfData) continue; // link had no <inertial> authored
                Undo.RecordObject(inertial, UndoName);
                inertial.centerOfMass *= scaleFactor;
                inertial.inertiaTensor *= scaleFactor * scaleFactor;
                inertial.UpdateLinkData();
            }
        }
        else
        {
            foreach (ArticulationBody body in bodies)
            {
                body.ResetCenterOfMass();
                body.ResetInertiaTensor();
            }
            foreach (UrdfInertial inertial in root.GetComponentsInChildren<UrdfInertial>(true))
            {
                // UrdfInertial.Start() re-applies the serialized 1x URDF tensors at play time while
                // useUrdfData is set, silently undoing the reset above — switch it to the
                // "recompute from colliders" mode instead.
                Undo.RecordObject(inertial, UndoName);
                inertial.useUrdfData = false;
            }
        }

        // -- 5) Root body must be movable (the importer/issue-#210 family of bugs can leave
        //       robots frozen), and everything gets the Player tag for the match loaders.
        ArticulationBody rootBody = FindArticulationRoot(root, bodies);
        if (rootBody != null) rootBody.immovable = false;
        else Debug.LogWarning("Post-Process URDF Robot: no ArticulationBody found under the root.", root);

        Undo.RecordObject(root, UndoName);
        root.tag = "Player";
        foreach (UrdfLink link in links)
        {
            Undo.RecordObject(link.gameObject, UndoName);
            link.gameObject.tag = "Player";
        }

        // The importer's own Controller drives joints from the legacy Input Manager (throws in
        // this New-Input-System-only project) and its Start() stomps every drive's forceLimit.
        // Remove it and its FKRobot helper; RobotMotorController takes over below.
        var importController = root.GetComponent<Unity.Robotics.UrdfImporter.Control.Controller>();
        if (importController != null) Undo.DestroyObjectImmediate(importController);
        var importFkRobot = root.GetComponent<Unity.Robotics.UrdfImporter.Control.FKRobot>();
        if (importFkRobot != null) Undo.DestroyObjectImmediate(importFkRobot);

        // -- 6) Wheel wiring: revolute/continuous links named like wheels become velocity-driven
        //       motors, split left/right by which side of the chassis they sit on.
        List<ArticulationBody> wheels = new List<ArticulationBody>();
        foreach (UrdfJoint joint in root.GetComponentsInChildren<UrdfJoint>(true))
        {
            if (!(joint is UrdfJointContinuous) && !(joint is UrdfJointRevolute)) continue;
            if (string.IsNullOrEmpty(wheelNameSubstring) ||
                joint.gameObject.name.IndexOf(wheelNameSubstring, StringComparison.OrdinalIgnoreCase) < 0) continue;
            ArticulationBody wheel = joint.GetComponent<ArticulationBody>();
            if (wheel == null) continue;

            ArticulationDrive drive = wheel.xDrive;
            drive.driveType = ArticulationDriveType.Velocity;
            drive.forceLimit = WheelDriveForceLimit;
            drive.damping = WheelDriveDamping;
            drive.stiffness = 0f; // pure velocity control — no position spring
            wheel.xDrive = drive;
            wheel.jointFriction = WheelRollingResistance; // drivetrain loss (see RobotMotorController)
            wheel.angularDamping = WheelSpinDamping;
            wheels.Add(wheel);
        }

        // If the part-box pass ran, it has just boxed the wheels too (its sphere path only
        // recognizes the FBX drivetrain's wheel names) — square low-friction wheels can't roll.
        // Give every wheel link a rolling SphereCollider sized from its renderers instead.
        if (replaceColliders)
        {
            PhysicsMaterial wheelMaterial = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>("Assets/WheelPhysics.physicMaterial");
            foreach (ArticulationBody wheel in wheels)
            {
                foreach (Collider stale in wheel.GetComponentsInChildren<Collider>(true))
                    Undo.DestroyObjectImmediate(stale);

                Renderer[] renderers = wheel.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0)
                {
                    Debug.LogWarning($"Post-Process URDF Robot: wheel '{wheel.name}' has no renderers to size a sphere from.", wheel);
                    continue;
                }
                Bounds worldBounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++) worldBounds.Encapsulate(renderers[i].bounds);

                SphereCollider sphere = Undo.AddComponent<SphereCollider>(wheel.gameObject);
                sphere.center = wheel.transform.InverseTransformPoint(worldBounds.center);
                float maxLossy = Mathf.Max(Mathf.Abs(wheel.transform.lossyScale.x),
                                           Mathf.Abs(wheel.transform.lossyScale.y),
                                           Mathf.Abs(wheel.transform.lossyScale.z));
                sphere.radius = Mathf.Max(worldBounds.extents.x, worldBounds.extents.y, worldBounds.extents.z)
                                / Mathf.Max(maxLossy, 1e-6f);
                if (wheelMaterial != null) sphere.sharedMaterial = wheelMaterial;

                // Step 4 rebuilt inertia while this wheel still wore the part boxes. In
                // keep-inertials mode the URDF values are authoritative — don't overwrite them.
                if (!keepUrdfInertials)
                {
                    wheel.ResetCenterOfMass();
                    wheel.ResetInertiaTensor();
                }
            }
        }

        // Side split: relative to the MEAN wheel X, not the raw local-X sign — an off-center
        // root origin (the FBX drivetrain's pivot sits ~1.2 units to one side; URDF base_link
        // origins can do the same) puts every wheel on one side of x=0, but the two rails
        // always straddle their own average. (+X is the robot's right.)
        List<ArticulationBody> leftWheels = new List<ArticulationBody>();
        List<ArticulationBody> rightWheels = new List<ArticulationBody>();
        float meanWheelX = 0f;
        foreach (ArticulationBody wheel in wheels)
            meanWheelX += root.transform.InverseTransformPoint(wheel.transform.position).x;
        if (wheels.Count > 0) meanWheelX /= wheels.Count;
        foreach (ArticulationBody wheel in wheels)
        {
            float x = root.transform.InverseTransformPoint(wheel.transform.position).x;
            (x < meanWheelX ? leftWheels : rightWheels).Add(wheel);
        }

        RobotMotorController motor = root.GetComponent<RobotMotorController>();
        if (motor == null) motor = Undo.AddComponent<RobotMotorController>(root);
        Undo.RecordObject(motor, UndoName);
        motor.leftWheels = leftWheels.ToArray();
        motor.rightWheels = rightWheels.ToArray();
        motor.tractionPair = tractionPair;
        motor.leftJoystickAction = LoadActionReference("LeftStick");
        motor.rightJoystickAction = LoadActionReference("RightStick");
        EditorUtility.SetDirty(motor);
        if (leftWheels.Count == 0 && rightWheels.Count == 0)
            Debug.LogWarning($"Post-Process URDF Robot: no revolute/continuous links matching " +
                             $"'{wheelNameSubstring}' found — RobotMotorController has no wheels.", root);

        // -- 6.5) Mechanisms: every remaining powered joint becomes a controllable mechanism —
        //         non-wheel revolute/continuous joints get a hold-to-run MotorActuator, prismatic
        //         joints get a binary PneumaticActuator (sliders are pneumatic pistons per the
        //         Fusion export conventions). Drives are baked HERE, at edit time, because batch
        //         validation steps physics without Awake ever running; the components re-bake the
        //         same values at play time. The registry + ButtonRouter make the mechanisms
        //         reachable from the player's saved button map, and the id list is mirrored onto
        //         the catalog entry so the home screen can offer them without loading the scene.
        string robotId = Slugify(root.name);
        var mechanismInfos = new List<RobotModelCatalog.MechanismInfo>();
        RobotMechanisms registry = EnsureRegistry(root, useUndo: true);

        foreach (UrdfJoint joint in root.GetComponentsInChildren<UrdfJoint>(true))
        {
            ArticulationBody body = joint.GetComponent<ArticulationBody>();
            if (body == null || wheels.Contains(body)) continue;

            // Rigid-by-default: a powered joint only stays live if its NAME reads as a mechanism
            // (arm, intake, cylinder…) or the caller opts into trusting the whole URDF. Everything
            // else is welded solid so unscrewed/floating CAD parts don't droop or fly off under
            // gravity — the user turns the real movers on afterward with Add or Fix Mechanism Joint.
            bool namedMechanism = RobotPartClassifier.TryClassifyMechanism(joint.name, out _);
            if (!mechanizeAllPoweredJoints && !namedMechanism)
            {
                WeldFixed(body, useUndo: true);
                continue;
            }

            // Wire from the ArticulationBody's joint type (revolute/continuous -> motor, prismatic
            // -> pneumatic) via the shared helper the joint tool also uses.
            RobotMechanisms.Mechanism mechanism =
                WireMechanism(body, joint.gameObject, ClassifyMechanism(body), useUndo: true);
            if (mechanism == null) continue;

            registry.mechanisms.Add(mechanism);
            mechanismInfos.Add(new RobotModelCatalog.MechanismInfo
            {
                id = mechanism.id,
                displayName = mechanism.displayName,
                type = mechanism.type,
            });
        }
        EditorUtility.SetDirty(registry);

        EnsureButtonRouter(root, registry, useUndo: true);

        // -- 7) Register the robot in the home-screen catalog (if the catalog asset exists).
        bool catalogAdded = UpsertCatalogEntry(robotId, root.name, mechanismInfos);

        EditorUtility.SetDirty(root);
        if (root.scene.IsValid())
            EditorSceneManager.MarkSceneDirty(root.scene);

        Undo.CollapseUndoOperations(undoGroup);

        // -- 8) Summary.
        Debug.Log($"Post-Process URDF Robot: scaled {links.Length} link origin(s) and {scaledGroups} " +
                  $"visual/collision group(s) x{scaleFactor}, scaled {prismaticCount} prismatic joint(s), " +
                  (replaceColliders
                      ? $"replaced {removedColliders} imported collider(s) with part boxes, "
                      : "kept the imported colliders, ") +
                  (keepUrdfInertials
                      ? $"kept URDF inertials (scaled) on {bodies.Length} body(ies), "
                      : $"reset inertia on {bodies.Length} articulation body(ies), ") +
                  (computeMass ? massReport.Summarize() + ", " : "") +
                  $"wired {leftWheels.Count} left / {rightWheels.Count} right wheel(s) and " +
                  $"{registry.mechanisms.Count} mechanism(s), tagged '{root.name}' as Player" +
                  (catalogAdded ? ", added a catalog entry." : ", refreshed the catalog entry."), root);
    }

    // Nearest ancestor ArticulationBody — the parent link this body's joint connects to.
    private static ArticulationBody FindParentBody(ArticulationBody body)
    {
        for (Transform t = body.transform.parent; t != null; t = t.parent)
        {
            ArticulationBody ancestor = t.GetComponent<ArticulationBody>();
            if (ancestor != null) return ancestor;
        }
        return null;
    }

    // The root body is the one with no ArticulationBody anywhere above it. Don't trust
    // ArticulationBody.isRoot in edit mode — it reflects native state that may not exist
    // before the articulation has ever been built.
    internal static ArticulationBody FindArticulationRoot(GameObject root, ArticulationBody[] bodies)
    {
        foreach (ArticulationBody body in bodies)
        {
            bool hasBodyAbove = false;
            for (Transform parent = body.transform.parent; parent != null; parent = parent.parent)
            {
                if (parent.GetComponent<ArticulationBody>() != null) { hasBodyAbove = true; break; }
                if (parent == root.transform) break;
            }
            if (!hasBodyAbove) return body;
        }
        return null;
    }

    // Returns the persistent InputActionReference sub-asset for an action in RobotControls.
    // The InputActionImporter creates one visible InputActionReference sub-asset per action
    // (plus a hidden legacy duplicate that LoadAllAssetRepresentationsAtPath skips), and
    // referencing that existing sub-asset serializes as a stable {fileID, guid} pair — the
    // same wiring the drive controller uses. InputActionReference.Create would
    // instead make a NEW in-memory ScriptableObject that persists nowhere and goes null on
    // the next domain reload.
    // Public because the drivetrain rig tool needs the same wiring when it rigs a freshly
    // imported robot that has no old controller to lift the references from.
    public static InputActionReference LoadActionReference(string actionName)
    {
        foreach (UnityEngine.Object obj in AssetDatabase.LoadAllAssetRepresentationsAtPath(InputActionsPath))
        {
            InputActionReference reference = obj as InputActionReference;
            if (reference != null && reference.action != null && reference.action.name == actionName)
                return reference;
        }
        Debug.LogWarning($"Action '{actionName}' not found in {InputActionsPath}; " +
                         "assign it on the RobotMotorController manually.");
        return null;
    }
}
