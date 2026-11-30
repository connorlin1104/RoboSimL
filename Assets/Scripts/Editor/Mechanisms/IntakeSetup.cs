using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering;

// The build/remove logic, separated from the window so the validators can drive it headlessly
// (useUndo: false), the same contract as ClawSetup / CascadeSetup / Dr4bLiftSetup.
internal static class IntakeSetup
{
    private const string UndoName = "Build Intake";
    private const string MouthRole = "Mouth";
    private const string HoldRole = "HoldPoint";
    private const string SlotRole = "Slot";
    private const int MaxSlotSweep = 12;   // slots are capped at 6 in the window; sweep well past it

    // A marker's name. The robot's FIRST intake keeps the historical names ("IntakeMouth",
    // "IntakeHoldPoint", "IntakeSlot1"), so no robot that already has one is renamed; a second intake
    // numbers its whole set ("Intake2Mouth", "Intake2Slot1"). Names are only used to CREATE markers and
    // to sweep leftovers — anything that already exists is found through the component's references.
    public static string MarkerName(int index, string role) =>
        index <= 1 ? "Intake" + role : $"Intake{index}{role}";

    // Which numbered set an intake belongs to, read back off its mouth's name (1 when the name says
    // nothing, including a mouth the user renamed).
    public static int IndexOf(IntakePull pull)
    {
        string name = pull != null ? pull.name : null;
        if (string.IsNullOrEmpty(name) || !name.StartsWith("Intake")) return 1;
        int digits = 0, i = "Intake".Length;
        while (i < name.Length && char.IsDigit(name[i])) { digits = digits * 10 + (name[i] - '0'); i++; }
        return digits >= 2 ? digits : 1;
    }

    // The motor on or around a picked object — parents first (the usual click on the roller
    // mesh), then children (a click on the robot root).
    public static MotorActuator ResolveMotor(GameObject picked)
    {
        if (picked == null) return null;
        MotorActuator m = picked.GetComponentInParent<MotorActuator>();
        return m != null ? m : picked.GetComponentInChildren<MotorActuator>();
    }

    // Every intake on this motor's robot. The window shows the count so "Build" can say whether it
    // updates an intake or adds another one.
    public static IntakePull[] AllOnRobot(MotorActuator motor)
    {
        if (motor == null) return new IntakePull[0];
        Transform chassis = ResolveChassis(motor);
        return chassis != null ? chassis.GetComponentsInChildren<IntakePull>(true) : new IntakePull[0];
    }

    // The intake this window edits — THIS MOTOR'S, not "the robot's". A bot can carry an intake and a
    // separate scoring mechanism, and returning the wrong one meant Build re-pointed the first intake
    // at the second motor instead of creating anything.
    public static IntakePull FindExisting(MotorActuator motor)
    {
        if (motor != null)
        {
            IntakePull[] onRobot = AllOnRobot(motor);
            foreach (IntakePull p in onRobot)
                if (p != null && p.intakeMotor == motor) return p;
            // Nobody's: hand-added, or built before this window set the field. Adopt it rather than
            // building a duplicate on top of it.
            foreach (IntakePull p in onRobot)
                if (p != null && p.intakeMotor == null) return p;
            // Everything on this robot belongs to another motor → this motor gets its own intake.
            return null;
        }
        // No motor picked yet: show whatever is open, so the Scene preview works before the first click.
        var stage = PrefabStageUtility.GetCurrentPrefabStage();
        if (stage != null && stage.prefabContentsRoot != null)
            return stage.prefabContentsRoot.GetComponentInChildren<IntakePull>(true);
        return Object.FindAnyObjectByType<IntakePull>(FindObjectsInactive.Include);
    }

    // Every marker the robot's OTHER intakes own. Build must never adopt one of these by name and
    // Remove must never delete one: with two intakes on a robot, a name sweep from the root would
    // happily hand intake 2 the markers belonging to intake 1 — and then delete them.
    public static HashSet<Transform> ClaimedByOthers(Transform chassis, IntakePull mine)
    {
        var claimed = new HashSet<Transform>();
        if (chassis == null) return claimed;
        foreach (IntakePull other in chassis.GetComponentsInChildren<IntakePull>(true))
        {
            if (other == null || other == mine) continue;
            claimed.Add(other.transform);
            if (other.holdPoint != null) claimed.Add(other.holdPoint);
            if (other.slotAnchors == null) continue;
            foreach (Transform a in other.slotAnchors) if (a != null) claimed.Add(a);
        }
        return claimed;
    }

    // Create or update THIS MOTOR'S intake. Re-runnable: existing mouth/hold/slot objects are kept
    // where the user dragged them (only re-parented if they would spin with the roller), the trigger
    // box is only seeded on first creation, and slots beyond the new Max Held are pruned. Another
    // intake on the same robot is never read, moved, adopted or deleted.
    public static IntakePull Build(MotorActuator motor, int maxHeld, float slotSpacing,
        bool reverseDropsInPlace, bool takeFromOtherIntakes, bool useUndo)
    {
        if (motor == null) throw new System.ArgumentNullException(nameof(motor));

        GameObject link = motor.gameObject;
        Transform chassis = ResolveChassis(motor);
        // Where new markers are created, and where a spinning one is rescued to. Searching still
        // starts at the robot root, so markers an older build left up there are found and re-homed.
        Transform mount = MarkerMount(link.transform, chassis);

        // What this build is allowed to touch: its own intake (by motor), its own numbered marker
        // names, and nothing another IntakePull already holds a reference to.
        IntakePull existing = FindExisting(motor);
        HashSet<Transform> claimed = ClaimedByOthers(chassis, existing);
        int index = existing != null ? IndexOf(existing) : FirstFreeIndex(chassis);
        Transform[] previousSlots = existing != null ? existing.slotAnchors : null;

        // World bounds of the intake link's meshes → default mouth size + hold-point guess.
        Bounds bounds;
        Renderer[] rends = link.GetComponentsInChildren<Renderer>();
        if (rends.Length > 0)
        {
            bounds = rends[0].bounds;
            for (int i = 1; i < rends.Length; i++) bounds.Encapsulate(rends[i].bounds);
        }
        else bounds = new Bounds(link.transform.position, Vector3.one);

        int group = 0;
        if (useUndo)
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            group = Undo.GetCurrentGroup();
        }

        // --- Mouth (grab zone), mounted beside the roller so it does not spin with it ------------
        GameObject mouth = ResolveMarker(existing != null ? existing.transform : null, chassis, mount,
            link.transform, MarkerName(index, MouthRole), claimed, useUndo, out bool newMouth);
        if (newMouth)
            mouth.transform.SetPositionAndRotation(bounds.center, Quaternion.identity);

        BoxCollider box = mouth.GetComponent<BoxCollider>();
        bool newBox = box == null;
        if (newBox) box = useUndo ? Undo.AddComponent<BoxCollider>(mouth) : mouth.AddComponent<BoxCollider>();
        box.isTrigger = true;
        // Only seed default size/center on first creation — a re-run must not wipe a box the user
        // has already sized onto the opening.
        if (newBox)
        {
            box.center = Vector3.zero;
            Vector3 lossy = mouth.transform.lossyScale;
            Vector3 world = Vector3.Max(bounds.size, Vector3.one * 0.2f);
            box.size = new Vector3(world.x / MechanismBuildUtil.Nz(lossy.x),
                world.y / MechanismBuildUtil.Nz(lossy.y), world.z / MechanismBuildUtil.Nz(lossy.z));
        }

        // --- Hold point (slot 0), on the same mount ----------------------------------------------
        GameObject holdGo = ResolveMarker(existing != null ? existing.holdPoint : null, chassis, mount,
            link.transform, MarkerName(index, HoldRole), claimed, useUndo, out bool newHold);
        if (newHold)
            holdGo.transform.SetPositionAndRotation(
                bounds.center + Vector3.up * (bounds.size.y * 0.5f + 0.5f), Quaternion.identity);

        // --- Behavior -----------------------------------------------------------------------------
        IntakePull pull = mouth.GetComponent<IntakePull>();
        if (pull == null) pull = useUndo ? Undo.AddComponent<IntakePull>(mouth) : mouth.AddComponent<IntakePull>();
        if (useUndo) Undo.RecordObject(pull, UndoName);
        pull.intakeMotor = motor;
        pull.holdPoint = holdGo.transform;
        pull.maxHeld = Mathf.Max(1, maxHeld);
        pull.slotSpacing = slotSpacing;
        pull.reverseDropsInPlace = reverseDropsInPlace;
        pull.takeFromOtherIntakes = takeFromOtherIntakes;

        // --- Stack slot anchors -------------------------------------------------------------------
        // Slot 0 IS the hold point; slots 1..n-1 sit on the same mount, seeded along the stack axis
        // FROM THE HOLD POINT'S OWN FRAME, so a rotated hold point seeds a rotated stack. Existing
        // slots keep their pose; surplus ones (Max Held reduced) are deleted.
        int slots = pull.maxHeld;
        Vector3 dir = pull.stackAxis.sqrMagnitude > 1e-6f ? pull.stackAxis.normalized : Vector3.up;
        Transform[] anchors = new Transform[slots];
        anchors[0] = holdGo.transform;
        for (int i = 1; i < slots; i++)
        {
            Transform known = previousSlots != null && i < previousSlots.Length ? previousSlots[i] : null;
            // A hand-edited list that names the hold point (or the mouth) twice must not turn slot 0
            // into slot i — that would later prune the hold point as surplus.
            if (known == holdGo.transform || known == mouth.transform) known = null;
            GameObject sgo = ResolveMarker(known, chassis, mount, link.transform,
                MarkerName(index, SlotRole + i), claimed, useUndo, out bool newSlot);
            if (newSlot)
                sgo.transform.SetPositionAndRotation(
                    holdGo.transform.position + holdGo.transform.rotation * (dir * (i * slotSpacing)),
                    holdGo.transform.rotation);
            anchors[i] = sgo.transform;
        }

        // Slots beyond the new Max Held: the intake's OWN surplus anchors first (they are authoritative
        // even if renamed), then any leftover carrying one of this set's names. Nothing another intake
        // holds is ever deleted, and the name sweep does not stop at the first gap.
        if (previousSlots != null)
            for (int i = slots; i < previousSlots.Length; i++)
            {
                Transform surplus = previousSlots[i];
                if (surplus != null && surplus != holdGo.transform && surplus != mouth.transform &&
                    !claimed.Contains(surplus))
                    MechanismBuildUtil.DestroyGo(surplus, useUndo);
            }
        for (int i = slots; i <= MaxSlotSweep; i++)
        {
            Transform surplus = FindUnclaimed(chassis, MarkerName(index, SlotRole + i), claimed);
            if (surplus != null) MechanismBuildUtil.DestroyGo(surplus, useUndo);
        }
        pull.slotAnchors = anchors;

        if (useUndo) Undo.CollapseUndoOperations(group);
        EditorUtility.SetDirty(mouth);
        if (link.scene.IsValid()) EditorSceneManager.MarkSceneDirty(link.scene);
        return pull;
    }

    // Delete everything Build created FOR THIS INTAKE; the mechanism itself, and any other intake on
    // the robot, are untouched.
    public static void Remove(IntakePull pull, bool useUndo)
    {
        if (pull == null) return;
        // Strays are swept from the ROBOT ROOT, not from the mouth's parent: markers built before they
        // moved next to the roller are still sitting up there, and a Remove that misses them leaves
        // IntakeSlot2 orphaned on the robot forever. But only this set's names, and only objects no
        // other IntakePull claims — the old sweep hit "IntakeSlot1" by name and so would have deleted
        // the first intake's stack while removing the second.
        RobotMechanisms registry = pull.GetComponentInParent<RobotMechanisms>();
        Transform chassis = registry != null ? registry.transform : pull.transform.root;
        HashSet<Transform> claimed = ClaimedByOthers(chassis, pull);
        int index = IndexOf(pull);
        UnityEngine.SceneManagement.Scene scene = pull.gameObject.scene;

        if (pull.holdPoint != null && pull.holdPoint.gameObject != pull.gameObject &&
            !claimed.Contains(pull.holdPoint))
            MechanismBuildUtil.DestroyGo(pull.holdPoint, useUndo);
        if (pull.slotAnchors != null)
            foreach (Transform a in pull.slotAnchors)
                if (a != null && a != pull.transform && !claimed.Contains(a))
                    MechanismBuildUtil.DestroyGo(a, useUndo);
        if (chassis != null)
        {
            Transform strayHold = FindUnclaimed(chassis, MarkerName(index, HoldRole), claimed);
            if (strayHold != null && strayHold != pull.transform)
                MechanismBuildUtil.DestroyGo(strayHold, useUndo);
            for (int i = 1; i <= MaxSlotSweep; i++)
            {
                Transform stray = FindUnclaimed(chassis, MarkerName(index, SlotRole + i), claimed);
                if (stray != null && stray != pull.transform) MechanismBuildUtil.DestroyGo(stray, useUndo);
            }
        }
        MechanismBuildUtil.DestroyGo(pull.transform, useUndo); // the mouth, taking IntakePull with it

        if (scene.IsValid()) EditorSceneManager.MarkSceneDirty(scene);
    }

    // Where the mouth/hold/slot markers live: one step up from the roller, so they sit with the
    // intake in the CAD's own structure instead of loose on the robot root, and ride whatever the
    // intake is bolted to. Falls back to the chassis for a roller that has no parent (or one parked
    // outside the robot).
    public static Transform MarkerMount(Transform rollerLink, Transform chassis)
    {
        Transform parent = rollerLink != null ? rollerLink.parent : null;
        if (parent == null) return chassis;
        // Only inside the robot: a roller dragged out from under the chassis would otherwise scatter
        // markers into whatever else is in the scene. (IsChildOf is true for the chassis itself.)
        return chassis != null && !parent.IsChildOf(chassis) ? chassis : parent;
    }

    // The robot's non-spinning frame: the RobotMechanisms holder (lives on the root), else the
    // root ArticulationBody, else the top of the hierarchy.
    public static Transform ResolveChassis(MotorActuator motor)
    {
        RobotMechanisms rm = motor.GetComponentInParent<RobotMechanisms>();
        if (rm != null) return rm.transform;
        foreach (ArticulationBody ab in motor.GetComponentsInParent<ArticulationBody>(true))
            if (ab.isRoot) return ab.transform;
        return motor.transform.root;
    }

    // Resolve one marker, in priority order:
    //   1. the reference the intake already holds — authoritative, because names are cosmetic and the
    //      user may have renamed anything (this is also what keeps two intakes from swapping markers),
    //   2. an object of that name anywhere on the robot that no OTHER intake claims — how markers an
    //      older build left on the robot root get re-homed instead of duplicated,
    //   3. a new empty on `mount`.
    // World pose is preserved in every case.
    //
    // An existing marker is re-homed ONLY if it sits inside the roller link, where it would spin.
    // Anywhere else is somebody's decision — the DR4B builder deliberately re-parents these onto its
    // carriage so the stack rides the lift, and a rebuild that dragged them back would silently undo
    // that. (The old code re-homed anything whose parent wasn't the chassis, which did exactly that.)
    private static GameObject ResolveMarker(Transform known, Transform searchRoot, Transform mount,
        Transform rollerLink, string name, HashSet<Transform> claimed, bool useUndo, out bool created)
    {
        Transform t = known != null ? known : FindUnclaimed(searchRoot, name, claimed);
        created = t == null;
        GameObject go;
        if (created)
        {
            go = new GameObject(name);
            if (useUndo) Undo.RegisterCreatedObjectUndo(go, UndoName);
            go.transform.SetParent(mount, true);
        }
        else
        {
            go = t.gameObject;
            if (useUndo) Undo.RegisterFullObjectHierarchyUndo(go, UndoName);
            if (rollerLink != null && go.transform.IsChildOf(rollerLink))
                MechanismBuildUtil.EnsureChildOf(go.transform, mount, useUndo);
        }
        return go;
    }

    // MechanismBuildUtil.FindChild, minus anything another intake owns.
    private static Transform FindUnclaimed(Transform root, string name, HashSet<Transform> claimed)
    {
        if (root == null) return null;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == name && (claimed == null || !claimed.Contains(t))) return t;
        return null;
    }

    // The lowest marker-set number free on this robot: 1 for a robot's first intake, so it keeps the
    // historical names; 2 for the scoring mechanism built next to it.
    private static int FirstFreeIndex(Transform chassis)
    {
        for (int n = 1; n <= 99; n++)
            if (MechanismBuildUtil.FindChild(chassis, MarkerName(n, MouthRole)) == null) return n;
        return 1;
    }
}
