using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Headless-runnable core (window/core split like Dr4bLiftSetup and ClawSetup), so the validation
// harness can build and tear down a cascade in batch mode.
public static class CascadeSetup
{
    public const string DriverName = "CascadeMotor";
    public const string StagePrefix = "CascadeStage";
    // VEX C-channel holes are 0.5 in apart = 0.0127 m; this project's world is 10x (1 unit = 0.1 m).
    public const float DefaultHolePitch = 0.127f;

    private const string UndoName = "Build Cascade Lift";
    // The hidden driver's internal travel. Only the 0->1 progress matters — per-bar travel is set
    // directly in world units — so this number never changes how the lift looks.
    private const float DriverSweepDeg = 60f;
    private const float WorldScaleFactor = 10f;   // 1 scaled unit = 0.1 m, as everywhere else here

    public struct Options
    {
        public string displayName;
        public List<CascadeRig.Bar> bars;
        public List<GameObject> ridesAlong;
        public int attachToBarIndex;        // -1 = the top bar
        public bool oneAtATime, topFirst;
        public float overlapHoles, holePitch;
        public bool reverseDirection;
        public float raiseSeconds;
        public float stageStiffness, stageDamping, stageForceLimit;
        public bool autoAssignButtons;
    }

    public static string Build(Options o, bool useUndo)
    {
        RobotMechanisms registry = ResolveRegistry(o);
        if (registry == null)
            throw new InvalidOperationException(
                "No set-up robot found from the assigned parts (no RobotMechanisms). Assign the bars " +
                "and run Set Up Imported Robot first.");
        Transform chassis = registry.transform;

        // Everything is checked BEFORE anything moves — a half-reparented cascade is far worse than a
        // refused build.
        List<CascadeRig.Bar> bars = UsableBars(o.bars);
        Validate(o, bars);

        int group = 0;
        if (useUndo)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            group = Undo.GetCurrentGroup();
        }

        // Full strip-then-rebuild, the same way the DR4B builder cleans first: parts move between bars
        // between runs, and anything left in an old stage would keep riding a joint nobody lists any
        // more. Strip also drops the lift's button bindings, so snapshot them when auto-assign is off
        // ("kept" behaviour) and put them back.
        string driverId = MechanismRegistry.Slugify(DriverName);
        List<ButtonAssignment> keptBindings = o.autoAssignButtons
            ? null : MechanismBuildUtil.SnapshotBindings(registry.robotId, driverId);
        CascadeRig previous = registry.GetComponentInChildren<CascadeRig>(true);
        if (previous != null) Strip(registry, previous, useUndo, refreshCatalog: false);
        if (keptBindings != null) MechanismBuildUtil.RestoreBindings(registry.robotId, keptBindings);

        CascadeRig rig = MechanismBuildUtil.AddOrGet<CascadeRig>(registry.gameObject, useUndo);
        if (useUndo) Undo.RecordObject(rig, UndoName);
        rig.moved = new List<CascadeRig.Moved>();

        // 1) The hidden driver: one revolute joint, hold-to-run, whose angle is the lift's progress.
        GameObject driver = BuildDriver(chassis, o, useUndo, out ArticulationBody driverBody);

        // 2) The bars, bottom up — each one a real prismatic link nested inside the one below it.
        var stages = new List<CascadeLift.Stage>();
        Transform parentLink = chassis;
        float previousChannel = 0f;
        var warnings = new List<string>();

        for (int i = 0; i < bars.Count; i++)
        {
            CascadeRig.Bar bar = bars[i];
            bool measured = TryBarAxis(bar, chassis, out Vector3 axisWorld, out float channelLength);
            if (!measured)
            {
                axisWorld = chassis.up;
                warnings.Add($"bar {i + 1} has no C-channel to measure — it slides straight up the robot");
            }
            else if (Mathf.Abs(Vector3.Dot(axisWorld, chassis.up)) < 0.5f)
            {
                warnings.Add($"bar {i + 1}'s channel lies more across the robot than up it — check the " +
                             "arrow in the Scene view before you trust the direction");
            }
            if (o.reverseDirection) axisWorld = -axisWorld;

            float travel = ResolveTravel(bar, channelLength, previousChannel, o.overlapHoles, o.holePitch);

            // A fresh empty is the link, rather than one of the CAD groups: the bar's parts weld into
            // it, so the joint sits at the bar's real centre instead of wherever the modeller left a
            // group's origin, and Strip has one unambiguous object to remove.
            GameObject stage = new GameObject(StagePrefix + (i + 1));
            if (useUndo) Undo.RegisterCreatedObjectUndo(stage, UndoName);
            stage.transform.SetParent(parentLink, false);
            stage.transform.rotation = chassis.rotation;
            stage.transform.position = TryBarCenter(bar, out Vector3 center) ? center : parentLink.position;

            // Record where every part came from BEFORE it moves, so Delete can put the CAD back.
            List<GameObject> roots = BarRoots(bar);
            foreach (GameObject part in roots)
                rig.moved.Add(new CascadeRig.Moved { part = part, originalParent = part.transform.parent });

            Vector3 axisLocal = stage.transform.InverseTransformDirection(axisWorld).normalized;
            ArticulationBody body = AddMechanismJoint.ConfigureJointLink(stage,
                AddMechanismJoint.JointType.Prismatic, axisLocal, Vector3.zero, 0f, travel,
                new AddMechanismJoint.Options { alsoMove = roots.ToArray() }, registry, useUndo);

            if (useUndo) Undo.RecordObject(body, UndoName);
            // ConfigureJointLink sizes the mass from the LINK's name, and a "CascadeStage2" empty
            // matches no material — so re-do it per part, where the names (C-Chan, Motor, ...) are.
            float mass = BarMass(roots, chassis);
            body.mass = Mathf.Max(mass, MechanismBuildUtil.MinLiftMass);
            body.ResetCenterOfMass();
            body.ResetInertiaTensor();
            // Telescoping bars overlap by construction — without this they shove each other, and the
            // robot, around.
            MechanismBuildUtil.AddOrGet<IgnoreRobotSelfCollision>(stage, useUndo);

            stages.Add(new CascadeLift.Stage { body = body, travel = travel, label = $"Bar {i + 1}" });
            bar.builtLink = stage;
            bar.builtTravel = travel;
            parentLink = stage.transform;
            previousChannel = channelLength;
        }

        // 3) Whatever rides the lift — the claw arm and its claw — moves onto the chosen bar. Their
        //    own joints keep working; they just hang off a link that moves now.
        Transform attach = AttachPoint(stages, o.attachToBarIndex, chassis);
        int riders = WireRiders(o.ridesAlong, attach, rig, useUndo);

        // 4) The controller. It owns every stage's drive; the stages carry no actuator and are not
        //    registered, so ButtonRouter can never fight it for them.
        CascadeLift lift = MechanismBuildUtil.AddOrGet<CascadeLift>(registry.gameObject, useUndo);
        if (useUndo) Undo.RecordObject(lift, UndoName);
        lift.driver = driverBody;
        lift.chassis = chassis;
        lift.sweepDeg = DriverSweepDeg;
        lift.raiseSeconds = o.raiseSeconds;
        lift.oneAtATime = o.oneAtATime;
        lift.topFirst = o.topFirst;
        lift.stageStiffness = o.stageStiffness;
        lift.stageDamping = o.stageDamping;
        lift.stageForceLimit = o.stageForceLimit;
        lift.stages = stages;
        lift.BakeDrives();   // so edit-mode Physics.Simulate behaves like Play, which never ran Awake

        // 5) Buttons + the name the config screen shows.
        string buttonNote = "kept";
        if (o.autoAssignButtons)
        {
            MechanismBuildUtil.ClearMechanismBindings(registry.robotId, driverId);
            buttonNote = MechanismAutoDetect.AssignButtons(registry.robotId, driverId,
                AddMechanismJoint.JointType.Revolute);
        }
        RobotMechanisms.Mechanism mech = registry.Find(driverId);
        if (mech != null)
            mech.displayName = string.IsNullOrEmpty(o.displayName) ? "Cascade" : o.displayName;
        MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, registry.gameObject.name, registry);
        AssetDatabase.SaveAssets();   // flush the catalog so Configure Controller sees the lift

        // 6) The authoring record, so the window can re-open this build.
        rig.displayName = o.displayName;
        rig.bars = bars;
        rig.ridesAlong = o.ridesAlong ?? new List<GameObject>();
        rig.attachToBarIndex = o.attachToBarIndex;
        rig.oneAtATime = o.oneAtATime;
        rig.topFirst = o.topFirst;
        rig.overlapHoles = o.overlapHoles;
        rig.holePitch = o.holePitch;
        rig.reverseDirection = o.reverseDirection;
        rig.raiseSeconds = o.raiseSeconds;
        rig.stageStiffness = o.stageStiffness;
        rig.stageDamping = o.stageDamping;
        rig.stageForceLimit = o.stageForceLimit;
        rig.autoAssignButtons = o.autoAssignButtons;
        rig.builtDriver = driver;

        if (useUndo) Undo.CollapseUndoOperations(group);
        EditorUtility.SetDirty(registry);
        EditorUtility.SetDirty(rig);
        EditorUtility.SetDirty(lift);
        if (registry.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(registry.gameObject.scene);

        float total = 0f;
        foreach (CascadeLift.Stage s in stages) total += s.travel;
        return
            $"Built a {stages.Count}-bar cascade on '{registry.name}'.\n\n" +
            $"• Bars: {BarReport(stages)}  (total reach {total:F2} u)\n" +
            $"• Motion: {(o.oneAtATime ? (o.topFirst ? "one at a time, top bar first" : "one at a time, bottom bar first") : "all at the same time")}, " +
            $"{o.raiseSeconds}s to full — editable live on the CascadeLift component.\n" +
            $"• Carried onto {(o.attachToBarIndex < 0 ? "the top bar" : $"bar {o.attachToBarIndex + 1}")}: {riders} part(s).\n" +
            $"• Buttons: {buttonNote}.\n" +
            (warnings.Count > 0 ? "\nCHECK: " + string.Join("; ", warnings) + ".\n" : "") +
            "\nIMPORTANT: the field spawns the robot PREFAB at Play, not this scene object. APPLY THESE " +
            "CHANGES TO THE PREFAB (Prefab Mode, or Overrides > Apply All) or they won't spawn.\n\n" +
            "Play, then hold the lift button. Tuning:\n" +
            "• A bar slides the wrong way -> 'Slide the other way' (or check its channel bucket).\n" +
            "• A bar runs out of channel -> raise Overlap (holes), or set a travel override.\n" +
            "• The lift sags under the claw -> raise the stage force limit (Advanced).";
    }

    // Take the cascade back off the robot: every part returns to the group it came from, the stage
    // links and the hidden driver go away, and the bars are plain welded geometry again.
    public static string Strip(RobotMechanisms registry, CascadeRig rig, bool useUndo,
        bool refreshCatalog = true)
    {
        if (registry == null || rig == null)
            throw new InvalidOperationException("No robot/cascade to delete.");

        int group = 0;
        if (useUndo)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Delete Cascade Lift");
            group = Undo.GetCurrentGroup();
        }

        string label = rig.displayName;
        int restored = 0;

        // 1) Everything the build moved goes home FIRST, while the stage links still exist — pulling a
        //    part out of a link is safe, but destroying a link that still holds one would drag the
        //    part (and any joint under it) somewhere unintended.
        if (rig.moved != null)
            foreach (CascadeRig.Moved m in rig.moved)
            {
                if (m == null || m.part == null || m.originalParent == null) continue;
                MechanismBuildUtil.EnsureChildOf(m.part.transform, m.originalParent, useUndo);
                restored++;
                // A carried ARM keeps its own joint; its parent link just changed back to the chassis,
                // and a stale parent anchor snaps it on the first Simulate().
                foreach (ArticulationBody body in TopBodiesIn(m.part))
                {
                    if (useUndo) Undo.RecordObject(body, "Delete Cascade Lift");
                    MechanismBuildUtil.RederiveParentAnchors(body);
                }
            }

        // 2) The stage links, deepest first — destroying an outer one first would take the inner ones
        //    with it and leave the loop deleting objects that are already gone.
        int links = 0;
        if (rig.bars != null)
            for (int i = rig.bars.Count - 1; i >= 0; i--)
            {
                CascadeRig.Bar bar = rig.bars[i];
                if (bar?.builtLink == null) continue;
                string id = MechanismRegistry.Slugify(bar.builtLink.name);
                MechanismRegistry.RemoveMechanism(registry, id, useUndo);
                MechanismBuildUtil.ClearMechanismBindings(registry.robotId, id);
                MechanismBuildUtil.DestroyGo(bar.builtLink.transform, useUndo);
                bar.builtLink = null;
                links++;
            }
        // Belt and braces: a stage empty whose bar record was lost (a hand-edited rig) still goes.
        foreach (Transform t in registry.GetComponentsInChildren<Transform>(true))
            if (t != null && t.name.StartsWith(StagePrefix, StringComparison.Ordinal))
            {
                MechanismBuildUtil.DestroyGo(t, useUndo);
                links++;
            }

        // 3) The hidden driver, its mechanism and its buttons.
        string driverId = MechanismRegistry.Slugify(DriverName);
        MechanismRegistry.RemoveMechanism(registry, driverId, useUndo);
        MechanismBuildUtil.ClearMechanismBindings(registry.robotId, driverId);
        Transform driver = MechanismBuildUtil.FindChild(registry.transform, DriverName);
        if (driver != null) MechanismBuildUtil.DestroyGo(driver, useUndo);

        // 4) The controller and the record itself.
        foreach (CascadeLift lift in registry.GetComponentsInChildren<CascadeLift>(true))
            if (lift != null)
            {
                if (useUndo) Undo.DestroyObjectImmediate(lift);
                else UnityEngine.Object.DestroyImmediate(lift);
            }
        if (useUndo) Undo.DestroyObjectImmediate(rig);
        else UnityEngine.Object.DestroyImmediate(rig);

        if (refreshCatalog)
        {
            MechanismRegistry.RefreshCatalogMechanisms(registry.robotId, registry.gameObject.name, registry);
            AssetDatabase.SaveAssets();   // so the lift disappears from Configure Controller
        }
        if (useUndo) Undo.CollapseUndoOperations(group);
        EditorUtility.SetDirty(registry);
        if (registry.gameObject.scene.IsValid()) EditorSceneManager.MarkSceneDirty(registry.gameObject.scene);

        return $"Deleted the cascade '{label}': {links} stage link(s) removed, {restored} part(s) put " +
               "back where they came from, buttons released.\n\nThe bars are plain welded meshes again. " +
               "Remember to apply the change to the PREFAB.";
    }

    // --- Measuring a bar ---------------------------------------------------------------------------

    // The bar's slide direction (pointed UP the robot) and the length of the channel it was read from.
    // The channel is what carries this information: a bar's other parts say nothing about which way it
    // travels, and on a slightly angled cascade each bar leans its own way. `frame` supplies the
    // robot's up; null falls back to world up (the Scene preview can run before a robot is resolved).
    public static bool TryBarAxis(CascadeRig.Bar bar, Transform frame, out Vector3 axisWorld, out float length)
    {
        axisWorld = frame != null ? frame.up : Vector3.up;
        length = 0f;
        if (bar?.channels == null) return false;

        Vector3 up = frame != null ? frame.up : Vector3.up;
        bool found = false;
        foreach (GameObject channel in bar.channels)
        {
            if (channel == null) continue;
            if (!ChainBuilder.TryAxleWorldAxis(channel, out Vector3 axis, out _, out float len)) continue;
            if (len <= length) continue;
            // The long axis has no inherent sign (it's whichever way the mesh was drawn), so aim it up
            // the robot — a cascade extends upward, and the reverse toggle covers the exceptions.
            axisWorld = Vector3.Dot(axis, up) < 0f ? -axis : axis;
            length = len;
            found = true;
        }
        return found;
    }

    // Just the measured channel length (0 when there's nothing to measure) — the bar BELOW is what
    // limits how far this one can slide, so the builder needs to ask about a neighbour.
    public static float ChannelLength(CascadeRig.Bar bar)
        => TryBarAxis(bar, null, out _, out float length) ? length : 0f;

    // How far a bar slides: its channel, minus the overlap that has to stay engaged, and never more
    // than the channel BELOW it can offer (a bar can only run out along the one it sits in). An
    // explicit override wins outright.
    public static float ResolveTravel(CascadeRig.Bar bar, float ownLength, float belowLength,
        float overlapHoles, float holePitch)
    {
        if (bar != null && bar.travelOverride > 1e-4f) return bar.travelOverride;
        float limit = ownLength;
        if (belowLength > 1e-4f) limit = Mathf.Min(limit, belowLength);
        return Mathf.Max(0f, limit - Mathf.Max(0f, overlapHoles) * Mathf.Max(0f, holePitch));
    }

    // The visual centre of everything on the bar — where the stage link is seated.
    public static bool TryBarCenter(CascadeRig.Bar bar, out Vector3 center)
    {
        center = Vector3.zero;
        if (bar == null) return false;
        Bounds all = default;
        bool has = false;
        foreach (GameObject go in BarRoots(bar))
        {
            if (!MechanismBuildUtil.TryBounds(go, out Bounds b)) continue;
            if (!has) { all = b; has = true; } else all.Encapsulate(b);
        }
        if (!has)
        {
            // No renderers at all (empties): fall back to the first assigned transform.
            foreach (GameObject go in BarRoots(bar)) { center = go.transform.position; return true; }
            return false;
        }
        center = all.center;
        return true;
    }

    // --- Build helpers -----------------------------------------------------------------------------

    // The hidden revolute joint the buttons drive. Same shape as the DR4B's hidden hub: hold-to-run
    // over a fixed internal sweep, with the speed derived from the raise time, and enough mass that a
    // near-massless helper link doesn't upset the solver.
    private static GameObject BuildDriver(Transform chassis, Options o, bool useUndo,
        out ArticulationBody body)
    {
        Transform existing = MechanismBuildUtil.FindChild(chassis, DriverName);
        GameObject hub;
        if (existing != null) hub = existing.gameObject;
        else
        {
            hub = new GameObject(DriverName);
            if (useUndo) Undo.RegisterCreatedObjectUndo(hub, UndoName);
            hub.transform.SetParent(chassis, false);
        }

        Vector3 axis = MechanismBuildUtil.TryDrivetrainLateralLocal(hub, out Vector3 lateral)
            ? lateral : Vector3.right;
        AddMechanismJoint.Apply(hub, AddMechanismJoint.JointType.Revolute, axis, Vector3.zero,
            0f, DriverSweepDeg,
            new AddMechanismJoint.Options { actuation = AddMechanismJoint.Actuation.HoldToRun }, useUndo);

        body = hub.GetComponent<ArticulationBody>();
        if (body != null)
        {
            if (useUndo) Undo.RecordObject(body, UndoName);
            if (body.mass < MechanismBuildUtil.MinLiftMass) body.mass = MechanismBuildUtil.MinLiftMass;
        }
        MotorActuator motor = hub.GetComponent<MotorActuator>();
        if (motor != null)
        {
            // The same speed CascadeLift re-derives at play time, baked now so edit-mode stepping runs
            // at the authored rate too. SetMaxRpm rather than the field, because it also re-caps the
            // joint's velocity — set the field alone and a fast raise time is silently throttled.
            if (useUndo) Undo.RecordObject(motor, UndoName);
            motor.SetMaxRpm(DriverSweepDeg / (6f * Mathf.Max(0.05f, o.raiseSeconds)));
        }
        return hub;
    }

    // Move the carried parts onto the lift. A rider that is itself a joint (the claw arm) keeps its
    // own body — only its PARENT changed, so its parent-side anchor has to be re-derived or PhysX
    // snaps it back to where the chassis used to hold it. A plain part just welds into the bar.
    private static int WireRiders(List<GameObject> riders, Transform attach, CascadeRig rig, bool useUndo)
    {
        if (riders == null || attach == null) return 0;
        int moved = 0;
        bool welded = false;
        foreach (GameObject rider in riders)
        {
            if (rider == null || rider.transform == attach || attach.IsChildOf(rider.transform)) continue;
            rig.moved.Add(new CascadeRig.Moved { part = rider, originalParent = rider.transform.parent });
            MechanismBuildUtil.EnsureChildOf(rider.transform, attach, useUndo);

            var bodies = new List<ArticulationBody>(TopBodiesIn(rider));
            foreach (ArticulationBody body in bodies)
            {
                if (useUndo) Undo.RecordObject(body, UndoName);
                MechanismBuildUtil.RederiveParentAnchors(body);
            }
            if (bodies.Count == 0) welded = true;
            moved++;
        }

        ArticulationBody stageBody = attach.GetComponent<ArticulationBody>();
        if (welded && stageBody != null)
        {
            // Plain geometry that joined the bar is part of its body now.
            if (useUndo) Undo.RecordObject(stageBody, UndoName);
            stageBody.ResetCenterOfMass();
            stageBody.ResetInertiaTensor();
        }
        return moved;
    }

    // The ArticulationBodies at the TOP of a moved subtree — the ones whose parent link changed. A
    // deeper link (a claw jaw under its flip link) moved together with its own parent, so its anchors
    // are still correct and re-deriving them would be wrong.
    private static IEnumerable<ArticulationBody> TopBodiesIn(GameObject root)
    {
        if (root == null) yield break;
        Transform stop = root.transform.parent;
        foreach (ArticulationBody body in root.GetComponentsInChildren<ArticulationBody>(true))
        {
            bool nested = false;
            for (Transform p = body.transform.parent; p != null && p != stop && !nested; p = p.parent)
                nested = p.GetComponent<ArticulationBody>() != null;
            if (!nested) yield return body;
        }
    }

    private static Transform AttachPoint(List<CascadeLift.Stage> stages, int index, Transform fallback)
    {
        if (stages.Count == 0) return fallback;
        int i = index < 0 ? stages.Count - 1 : Mathf.Clamp(index, 0, stages.Count - 1);
        return stages[i].body != null ? stages[i].body.transform : fallback;
    }

    // Mass of one bar, summed part by part with each part's OWN material density — a bar is aluminium
    // channel plus motors and plastic, and one blanket density over the lot is how a lift ends up
    // weighing what a bag of screws does.
    private static float BarMass(List<GameObject> roots, Transform robotRoot)
    {
        float kg = 0f;
        foreach (GameObject go in roots)
        {
            float density = RobotPartClassifier.TryGetDensity(go.name, out float d)
                ? d : RobotPartClassifier.DefaultDensity;
            kg += RobotMassFromGeometry.MassForLinkNode(go, robotRoot, WorldScaleFactor, density);
        }
        return kg;
    }

    private static List<GameObject> BarRoots(CascadeRig.Bar bar)
    {
        var roots = new List<GameObject>();
        if (bar == null) return roots;
        foreach (List<GameObject> list in new[] { bar.parts, bar.channels })
        {
            if (list == null) continue;
            foreach (GameObject go in list)
                if (go != null && !roots.Contains(go)) roots.Add(go);
        }
        return roots;
    }

    private static List<CascadeRig.Bar> UsableBars(List<CascadeRig.Bar> bars)
    {
        var usable = new List<CascadeRig.Bar>();
        if (bars == null) return usable;
        foreach (CascadeRig.Bar bar in bars)
            if (bar != null && BarRoots(bar).Count > 0) usable.Add(bar);
        return usable;
    }

    private static string BarReport(List<CascadeLift.Stage> stages)
    {
        var parts = new List<string>();
        foreach (CascadeLift.Stage s in stages) parts.Add($"{s.travel:F2}");
        return parts.Count == 0 ? "none" : string.Join(" + ", parts) + " u";
    }

    // --- Validation ---------------------------------------------------------------------------------

    private static void Validate(Options o, List<CascadeRig.Bar> bars)
    {
        if (bars.Count == 0)
            throw new InvalidOperationException(
                "No bars assigned. Add a block per sliding bar and put its parts and its C-channel(s) " +
                "in — the channel bolted to the robot doesn't get listed.");

        // Every listed object, once, and nothing tangled up with anything else: a part inside another
        // bar's group would be pulled into one link and then yanked out into the next, which is a
        // hierarchy you can't reason about afterward.
        var seen = new List<GameObject>();
        var owner = new List<string>();
        void Claim(GameObject go, string where)
        {
            if (go == null) return;
            for (int i = 0; i < seen.Count; i++)
            {
                if (seen[i] == go)
                    throw new InvalidOperationException(
                        $"'{go.name}' is listed twice ({owner[i]} and {where}). Each part can only " +
                        "ride one bar.");
                if (go.transform.IsChildOf(seen[i].transform) || seen[i].transform.IsChildOf(go.transform))
                    throw new InvalidOperationException(
                        $"'{go.name}' ({where}) sits inside '{seen[i].name}' ({owner[i]}) in the " +
                        "hierarchy, so they can't move independently. List the individual parts, not a " +
                        "group that already contains another bar's parts.");
            }
            seen.Add(go);
            owner.Add(where);
        }

        for (int i = 0; i < bars.Count; i++)
        {
            CascadeRig.Bar bar = bars[i];
            foreach (GameObject go in bar.parts ?? new List<GameObject>()) Claim(go, $"bar {i + 1}");
            foreach (GameObject go in bar.channels ?? new List<GameObject>()) Claim(go, $"bar {i + 1}'s channels");

            float travel = ResolveTravel(bar, ChannelLength(bar),
                i > 0 ? ChannelLength(bars[i - 1]) : 0f, o.overlapHoles, o.holePitch);
            if (travel <= 1e-4f)
                throw new InvalidOperationException(
                    $"Bar {i + 1} would slide {travel:F2} units — it has no C-channel to measure (or " +
                    "the overlap eats the whole channel). Drop its channel(s) in, or set a travel " +
                    "override.");
        }
        foreach (GameObject go in o.ridesAlong ?? new List<GameObject>()) Claim(go, "the carried parts");
    }

    // --- Small helpers ------------------------------------------------------------------------------

    private static RobotMechanisms ResolveRegistry(Options o)
    {
        if (o.bars != null)
            foreach (CascadeRig.Bar bar in o.bars)
            {
                if (bar == null) continue;
                foreach (GameObject go in BarRoots(bar))
                {
                    RobotMechanisms r = go.GetComponentInParent<RobotMechanisms>();
                    if (r != null) return r;
                }
            }
        if (o.ridesAlong != null)
            foreach (GameObject go in o.ridesAlong)
            {
                if (go == null) continue;
                RobotMechanisms r = go.GetComponentInParent<RobotMechanisms>();
                if (r != null) return r;
            }
        return null;
    }
}
