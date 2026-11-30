using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;

// The mechanism half of setting up a robot: classify a joint, wire it as a motor or a piston,
// register it with the robot's RobotMechanisms, and keep the model catalog's list of mechanisms
// in step. Shared by the URDF post-process, the Add/Fix Mechanism Joint tool and the builders.
public static class MechanismRegistry
{
    private const string UndoName = "Post-Process URDF Robot";

    // What kind of controllable mechanism a non-wheel joint is, decided by the ArticulationBody's
    // joint TYPE (not the UrdfJoint C# subtype) so a joint authored in Unity — which carries no
    // UrdfJoint component — classifies identically to an imported one. Continuous and revolute are
    // both RevoluteJoint -> a hold-to-run motor; prismatic -> a binary pneumatic piston.
    public enum MechKind { None, Motor, Pneumatic }

    public static MechKind ClassifyMechanism(ArticulationBody body)
    {
        if (body == null) return MechKind.None;
        switch (body.jointType)
        {
            case ArticulationJointType.RevoluteJoint: return MechKind.Motor;
            case ArticulationJointType.PrismaticJoint: return MechKind.Pneumatic;
            default: return MechKind.None;
        }
    }

    // Welds a link solid at its current rest pose — the rigid-by-default fate of every powered
    // joint that isn't a named mechanism. The scale-bake pass already re-derived correct anchors and
    // FixedJoint locks all six DOF, so only the joint type changes; the weld freezes the present
    // relative pose (no simulation has run yet at edit time, so that pose is the CAD rest pose).
    public static void WeldFixed(ArticulationBody body, bool useUndo)
    {
        if (body == null) return;
        if (useUndo) Undo.RecordObject(body, UndoName);
        body.jointType = ArticulationJointType.FixedJoint;
        EditorUtility.SetDirty(body);
    }

    // Adds and bakes the actuator for one mechanism joint and returns its registry record (id +
    // displayName derived from the GameObject name). Bakes the same drive the actuator's Awake does
    // at play time, so edit-mode simulation matches. Does NOT touch the joint anchors or DOF limits
    // — the caller owns those (the importer's anchorRotation is the axis; the joint tool sets them
    // first). Does NOT touch the registry/catalog. Strips any pre-existing actuator on the
    // GameObject first, so re-wiring the same joint (the "fix" path) never stacks components.
    // Returns null for MechKind.None. useUndo=false for headless/batch callers.
    public static RobotMechanisms.Mechanism WireMechanism(ArticulationBody body, GameObject go, MechKind kind, bool useUndo)
    {
        if (body == null || kind == MechKind.None) return null;

        foreach (MotorActuator stale in go.GetComponents<MotorActuator>()) DestroyComponent(stale, useUndo);
        foreach (PneumaticActuator stale in go.GetComponents<PneumaticActuator>()) DestroyComponent(stale, useUndo);
        // A link re-kinded from a passive arm must not keep its rubber band: the band's Awake would
        // rewrite the drive this method is about to bake, and the motor would fight a spring.
        foreach (PassiveArm stale in go.GetComponents<PassiveArm>()) DestroyComponent(stale, useUndo);

        if (kind == MechKind.Motor)
        {
            MotorActuator motorActuator = AddComponent<MotorActuator>(go, useUndo);
            motorActuator.body = body;

            ArticulationDrive mechDrive = body.xDrive;
            mechDrive.driveType = ArticulationDriveType.Velocity;
            mechDrive.stiffness = 0f;
            mechDrive.damping = motorActuator.velocityDriveDamping;
            mechDrive.forceLimit = motorActuator.stallTorque;
            body.xDrive = mechDrive;
            body.maxJointVelocity = motorActuator.maxRpm * Mathf.PI * 2f / 60f * 1.1f;

            // A LIMITED revolute (an arm, not a free-spinning continuous joint) with no travel
            // can't move — surface it. Continuous joints legitimately have lower==upper==0.
            if (body.twistLock == ArticulationDofLock.LimitedMotion &&
                Mathf.Abs(body.xDrive.upperLimit - body.xDrive.lowerLimit) < 1e-4f)
                Debug.LogWarning($"WireMechanism: revolute '{go.name}' is limited-motion but has a " +
                                 "zero-range travel — check the joint limits.", go);

            return new RobotMechanisms.Mechanism
            {
                id = Slugify(go.name),
                displayName = PrettifyMechanismName(go.name),
                type = RobotMechanisms.TypeMotor,
                motor = motorActuator,
            };
        }

        // Pneumatic. Joint limits (scaled x10 in step 2, or set by the tool) ARE the two endpoints.
        PneumaticActuator piston = AddComponent<PneumaticActuator>(go, useUndo);
        piston.body = body;

        ArticulationDrive pistonDrive = body.xDrive;
        piston.retractedTarget = pistonDrive.lowerLimit;
        piston.extendedTarget = pistonDrive.upperLimit;
        pistonDrive.driveType = ArticulationDriveType.Target;
        pistonDrive.stiffness = piston.stiffness;
        pistonDrive.damping = piston.damping;
        pistonDrive.forceLimit = float.MaxValue; // uncapped: the piston always reaches its target
        pistonDrive.target = piston.retractedTarget;
        body.xDrive = pistonDrive;

        if (Mathf.Abs(piston.extendedTarget - piston.retractedTarget) < 1e-4f)
            Debug.LogWarning($"WireMechanism: pneumatic '{go.name}' has a zero-range stroke " +
                             $"[{piston.retractedTarget:F3}, {piston.extendedTarget:F3}] — check the joint limits.", go);

        return new RobotMechanisms.Mechanism
        {
            id = Slugify(go.name),
            displayName = PrettifyMechanismName(go.name),
            type = RobotMechanisms.TypePneumatic,
            pneumatic = piston,
        };
    }

    // Adds or replaces (by id) a mechanism in a robot's registry, stripping the actuator of any
    // record it replaces. Scene-side only — pair with RefreshCatalogMechanisms to update the
    // home-screen catalog.
    public static void RegisterMechanism(RobotMechanisms registry, RobotMechanisms.Mechanism mechanism, bool useUndo)
    {
        if (registry == null || mechanism == null) return;
        if (useUndo) Undo.RecordObject(registry, UndoName);
        for (int i = registry.mechanisms.Count - 1; i >= 0; i--)
        {
            RobotMechanisms.Mechanism existing = registry.mechanisms[i];
            if (existing == null || existing.id != mechanism.id) continue;
            // WireMechanism already stripped/replaced the actuator on the same GameObject, so only
            // destroy an actuator the new record isn't reusing.
            if (existing.motor != null && existing.motor != mechanism.motor) DestroyComponent(existing.motor, useUndo);
            if (existing.pneumatic != null && existing.pneumatic != mechanism.pneumatic) DestroyComponent(existing.pneumatic, useUndo);
            registry.mechanisms.RemoveAt(i);
        }
        registry.mechanisms.Add(mechanism);
        EditorUtility.SetDirty(registry);
    }

    // Removes a mechanism (by id) and destroys its actuator — the "make this link Fixed / not a
    // mechanism" path. Returns true if one was removed.
    public static bool RemoveMechanism(RobotMechanisms registry, string id, bool useUndo)
    {
        if (registry == null || string.IsNullOrEmpty(id)) return false;
        bool removed = false;
        if (useUndo) Undo.RecordObject(registry, UndoName);
        for (int i = registry.mechanisms.Count - 1; i >= 0; i--)
        {
            RobotMechanisms.Mechanism existing = registry.mechanisms[i];
            if (existing == null || existing.id != id) continue;
            if (existing.motor != null) DestroyComponent(existing.motor, useUndo);
            if (existing.pneumatic != null) DestroyComponent(existing.pneumatic, useUndo);
            registry.mechanisms.RemoveAt(i);
            removed = true;
        }
        if (removed) EditorUtility.SetDirty(registry);
        return removed;
    }

    // Rebuilds a robot's catalog entry mechanism metadata from its live registry, so the
    // home-screen controller-config UI matches after RegisterMechanism/RemoveMechanism.
    public static bool RefreshCatalogMechanisms(string robotId, string displayName, RobotMechanisms registry)
    {
        return UpsertCatalogEntry(robotId, displayName, BuildMechanismInfos(registry));
    }

    // Ensures the robot root carries a RobotMechanisms registry with a stable id, cleared and ready
    // to be repopulated. Shared by this post-processor and the mesh-robot setup so both produce a
    // first-class set-up robot — the Add/Fix Mechanism Joint tool and the home-screen picker both
    // key on this component being present.
    public static RobotMechanisms EnsureRegistry(GameObject root, bool useUndo)
    {
        RobotMechanisms registry = root.GetComponent<RobotMechanisms>();
        if (registry == null) registry = AddComponent<RobotMechanisms>(root, useUndo);
        if (useUndo) Undo.RecordObject(registry, UndoName);
        registry.robotId = Slugify(root.name);
        registry.mechanisms.Clear();
        return registry;
    }

    // Ensures the robot root carries a ButtonRouter wired to every controller button action, so the
    // player's saved per-robot button map can reach the mechanisms. Idempotent — re-wires in place.
    public static ButtonRouter EnsureButtonRouter(GameObject root, RobotMechanisms registry, bool useUndo)
    {
        ButtonRouter router = root.GetComponent<ButtonRouter>();
        if (router == null) router = AddComponent<ButtonRouter>(root, useUndo);
        if (useUndo) Undo.RecordObject(router, UndoName);
        router.mechanisms = registry;
        string[] buttonNames = Enum.GetNames(typeof(ControllerButton));
        router.buttonActions = new InputActionReference[buttonNames.Length];
        for (int i = 0; i < buttonNames.Length; i++)
            router.buttonActions[i] = UrdfPostProcessor.LoadActionReference(buttonNames[i]);
        EditorUtility.SetDirty(router);
        return router;
    }

    private static T AddComponent<T>(GameObject go, bool useUndo) where T : Component
        => useUndo ? Undo.AddComponent<T>(go) : go.AddComponent<T>();

    private static void DestroyComponent(UnityEngine.Object obj, bool useUndo)
    {
        if (obj == null) return;
        if (useUndo) Undo.DestroyObjectImmediate(obj);
        else UnityEngine.Object.DestroyImmediate(obj);
    }

    // Upserts {id, displayName, mechanisms} into the model catalog. Returns true when a new
    // entry was added; an existing entry gets its mechanism metadata refreshed either way, so
    // re-importing a robot with new mechanisms updates the home screen's config UI. Quietly
    // does nothing when the catalog asset doesn't exist yet (it's created by the Build Home
    // Scene tool).
    internal static bool UpsertCatalogEntry(string id, string displayName,
        List<RobotModelCatalog.MechanismInfo> mechanisms)
    {
        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        if (catalog == null) return false;

        if (catalog.models == null) catalog.models = new List<RobotModelCatalog.Entry>();
        RobotModelCatalog.Entry existing = null;
        foreach (RobotModelCatalog.Entry entry in catalog.models)
        {
            if (entry != null && entry.id == id) { existing = entry; break; }
        }

        Undo.RecordObject(catalog, UndoName);
        bool added = existing == null;
        if (added)
        {
            existing = new RobotModelCatalog.Entry { id = id, displayName = displayName };
            catalog.models.Add(existing);
        }
        existing.mechanisms = mechanisms != null
            ? new List<RobotModelCatalog.MechanismInfo>(mechanisms)
            : new List<RobotModelCatalog.MechanismInfo>();
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        return added;
    }

    // Flattens a registry's mechanisms to the catalog's id/displayName/type metadata records.
    private static List<RobotModelCatalog.MechanismInfo> BuildMechanismInfos(RobotMechanisms registry)
    {
        var infos = new List<RobotModelCatalog.MechanismInfo>();
        if (registry == null) return infos;
        foreach (RobotMechanisms.Mechanism m in registry.mechanisms)
        {
            if (m == null) continue;
            infos.Add(new RobotModelCatalog.MechanismInfo { id = m.id, displayName = m.displayName, type = m.type });
        }
        return infos;
    }

    // "lift_arm" -> "Lift Arm"; a trailing "joint"/"link" token is dropped ("arm_joint" -> "Arm").
    // Used for the mechanism names the config UI shows, sourced from URDF link names.
    private static string PrettifyMechanismName(string name)
    {
        string[] words = name.Replace('_', ' ').Replace('-', ' ')
            .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var result = new List<string>(words.Length);
        foreach (string word in words)
            result.Add(char.ToUpperInvariant(word[0]) + word.Substring(1));
        if (result.Count > 1)
        {
            string last = result[result.Count - 1].ToLowerInvariant();
            if (last == "joint" || last == "link") result.RemoveAt(result.Count - 1);
        }
        return result.Count > 0 ? string.Join(" ", result) : name;
    }

    // Stable id from a display name: lowercase, runs of non-alphanumerics collapse to single
    // dashes ("My Robot v2!" -> "my-robot-v2"), so renaming for display never orphans saves.
    // Public so the Add/Fix Mechanism Joint tool derives the same id when it removes a mechanism.
    public static string Slugify(string name)
    {
        StringBuilder slug = new StringBuilder(name.Length);
        foreach (char c in name.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) slug.Append(c);
            else if (slug.Length > 0 && slug[slug.Length - 1] != '-') slug.Append('-');
        }
        return slug.ToString().TrimEnd('-');
    }
}
