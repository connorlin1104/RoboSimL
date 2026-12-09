using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// A robot set up in edit mode the way Play sets it up, for validators and probes that step physics
// by hand.
internal static class TestRobot
{
    private static readonly MethodInfo ClampAwake =
        typeof(MinHeightClamp).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic);

    // A robot with every one-time hook a play-mode robot gets (Initialise, Configure, BakeDrive(s),
    // StabilizeAnchors, the self- and floor-collision ignores), on the bare floor or on the REAL field
    // (SampleScene as it ships, the robot where RobotSpawner would put it). Returns the same pair
    // ValidationUtil.SpawnOnBareFloor does, plus the top of whatever the robot stands on.
    internal static ArticulationBody SpawnPrepared(GameObject prefab, bool onField,
        out RobotMotorController motor, out float floorY)
    {
        ArticulationBody root;
        if (onField) root = SpawnOnField(prefab, out floorY);
        else { root = ValidationUtil.SpawnOnBareFloor(prefab, out _); floorY = 0f; }   // its floor's top is y=0
        motor = root.GetComponent<RobotMotorController>()
                ?? throw new InvalidOperationException($"'{prefab.name}' has no RobotMotorController");
        Prepare(root, motor);
        return root;
    }

    private static ArticulationBody SpawnOnField(GameObject prefab, out float floorY)
    {
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);

        RobotSpawner spawner = UnityEngine.Object.FindFirstObjectByType<RobotSpawner>(FindObjectsInactive.Include);
        Vector3 spawnAt = new Vector3(15.99f, 0.974f, 7.91f);   // RobotSpawner's serialized default
        if (spawner != null)
        {
            SerializedProperty sp = new SerializedObject(spawner).FindProperty("spawnPosition");
            if (sp != null) spawnAt = sp.vector3Value;
        }

        // The floor under the spawn point, measured rather than assumed.
        Physics.SyncTransforms();
        floorY = Physics.Raycast(spawnAt + Vector3.up * 5f, Vector3.down, out RaycastHit hit, 20f)
            ? hit.point.y : 0.72f;

        GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, SceneManager.GetActiveScene());
        instance.transform.position = spawnAt + Vector3.up * 2f;
        Physics.SyncTransforms();

        // RobotSpawner.RecenterFootprint, in miniature: footprint centre on the spawn point, lowest
        // collider just above the floor plus the drop.
        Bounds b = default; bool has = false;
        foreach (Collider c in instance.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger) continue;
            if (!has) { b = c.bounds; has = true; } else b.Encapsulate(c.bounds);
        }
        if (has)
        {
            instance.transform.position += new Vector3(spawnAt.x - b.center.x,
                (floorY + 0.05f + ValidationUtil.RigDropHeight) - b.min.y, spawnAt.z - b.center.z);
            Physics.SyncTransforms();
        }

        WakePieces();

        return instance.GetComponent<ArticulationBody>()
               ?? throw new InvalidOperationException($"'{prefab.name}' has no root ArticulationBody");
    }

    // What every piece in the open scene does as Play starts: its MinHeightClamp wakes up. The floor clamp
    // is what keeps a cup from being crushed away under a 12-mass robot (without it a beaching that
    // happens in the game cannot happen here), and it gives the piece its solver iterations, which
    // Unity does not save (GamePiece.ApplySolver).
    // Given `under`, only the pieces under it: a match load just spawned (in edit mode AddComponent runs no
    // Awake, so a spawned load would otherwise run on Unity's default solver iterations, which Play never does).
    internal static void WakePieces(GameObject under = null)
    {
        if (ClampAwake == null) throw new InvalidOperationException("MinHeightClamp has no Awake to run.");
        foreach (MinHeightClamp c in under != null ? under.GetComponentsInChildren<MinHeightClamp>()
                     : UnityEngine.Object.FindObjectsByType<MinHeightClamp>(FindObjectsInactive.Exclude))
            ClampAwake.Invoke(c, null);
    }

    private static void Prepare(ArticulationBody root, RobotMotorController motor)
    {
        motor.Initialise();   // includes IgnoreBuiltInSelfOverlaps, as Awake does
        foreach (MotorActuator m in root.GetComponentsInChildren<MotorActuator>(true)) m.Configure();
        foreach (PneumaticActuator p in root.GetComponentsInChildren<PneumaticActuator>(true)) p.BakeDrive();
        foreach (PassiveArm a in root.GetComponentsInChildren<PassiveArm>(true)) a.BakeDrive();
        foreach (CascadeLift l in root.GetComponentsInChildren<CascadeLift>(true)) l.BakeDrives();
        foreach (JointCoupler c in root.GetComponentsInChildren<JointCoupler>(true)) c.BakeDrive();
        foreach (Dr4bBallast b in root.GetComponentsInChildren<Dr4bBallast>(true)) b.BakeDrive();
        foreach (IntakePull i in root.GetComponentsInChildren<IntakePull>(true))
        {
            i.logEvents = false;
            if (i.stabilizeHoldPoint) i.StabilizeAnchors();
        }
        foreach (IgnoreRobotSelfCollision s in root.GetComponentsInChildren<IgnoreRobotSelfCollision>(true))
            s.IgnoreAgainstRobot();
        foreach (IgnoreFieldFloor f in root.GetComponentsInChildren<IgnoreFieldFloor>(true))
            f.IgnoreAgainstFloor();
        NonSupportingLinkModel.Clear();   // edit-mode NewScene destroys robots without OnDisable
        foreach (NonSupportingLink n in root.GetComponentsInChildren<NonSupportingLink>(true))
            n.RegisterNow();
    }

    // --- Stepping a robot by hand --------------------------------------------------------------

    internal static void Step(int steps)
    {
        for (int i = 0; i < steps; i++) Physics.Simulate(ValidationUtil.StepSeconds);
    }

    // Hold a stick position and advance the simulation, running the controller's own per-step work
    // in between — the edit-mode stand-in for FixedUpdate, which never fires here.
    internal static void StepDriven(RobotMotorController motor, float throttle, float turn, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            motor.SetManualInput(throttle, turn);
            motor.ApplyStep(ValidationUtil.StepSeconds);
            Step(1);
        }
    }

    // --- Finding things ------------------------------------------------------------------------

    // The robot prefab to spawn for validation: the Project selection if it's a set-up robot prefab,
    // else the catalog's selected model, else the first catalog entry with a prefab.
    internal static GameObject ResolveRobotPrefab()
    {
        GameObject selected = Selection.activeObject as GameObject;
        if (selected != null && PrefabUtility.IsPartOfPrefabAsset(selected) &&
            selected.GetComponentInChildren<ArticulationBody>(true) != null)
            return selected;

        RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
        if (catalog == null) return null;
        if (catalog.SelectedModel != null && catalog.SelectedModel.prefab != null)
            return catalog.SelectedModel.prefab;
        if (catalog.models != null)
            foreach (RobotModelCatalog.Entry entry in catalog.models)
                if (entry != null && entry.prefab != null) return entry.prefab;
        return null;
    }

    // All revolute links under the root, split by side (link names carry LS/RS; fall back to
    // the sign of their root-local X, where +X is robot right).
    internal static ArticulationBody[] FindWheels(ArticulationBody root, out ArticulationBody[] left, out ArticulationBody[] right)
    {
        // Prefer the DRIVE wheels the rig recorded on RobotMotorController. Driving only these keeps
        // the robot's other revolute joints (rollers, arms, coupled followers) out of the drive/turn
        // tests — otherwise every revolute reads as a wheel and the mechanisms get flailed, which
        // muddies the result for a robot that has any mechanism (like the 654V).
        RobotMotorController controller = root.GetComponentInChildren<RobotMotorController>(true);
        if (controller != null)
        {
            List<ArticulationBody> l = NonNull(controller.leftWheels);
            List<ArticulationBody> r = NonNull(controller.rightWheels);
            if (l.Count + r.Count > 0)
            {
                left = l.ToArray();
                right = r.ToArray();
                var driveWheels = new List<ArticulationBody>(l);
                driveWheels.AddRange(r);
                return driveWheels.ToArray();
            }
        }

        // Fallback for a hand-rigged robot with no controller wheel lists: every non-root revolute is
        // a wheel, split by side from the LS/RS name token or the sign of its root-local X. (root skip
        // is by identity — isRoot is unreliable before the articulation builds.)
        List<ArticulationBody> all = new List<ArticulationBody>();
        List<ArticulationBody> leftList = new List<ArticulationBody>();
        List<ArticulationBody> rightList = new List<ArticulationBody>();
        foreach (ArticulationBody ab in root.GetComponentsInChildren<ArticulationBody>())
        {
            if (ab == root || ab.jointType != ArticulationJointType.RevoluteJoint) continue;
            all.Add(ab);

            bool isLeft = ab.name.Contains("LS") ||
                          (!ab.name.Contains("RS") && root.transform.InverseTransformPoint(ab.transform.position).x < 0f);
            (isLeft ? leftList : rightList).Add(ab);
        }

        if (all.Count == 0)
            throw new System.InvalidOperationException(
                "the rigged robot has no revolute wheel links to test.");

        left = leftList.ToArray();
        right = rightList.ToArray();
        return all.ToArray();
    }

    private static List<ArticulationBody> NonNull(ArticulationBody[] arr)
    {
        var list = new List<ArticulationBody>();
        if (arr != null)
            foreach (ArticulationBody a in arr)
                if (a != null) list.Add(a);
        return list;
    }
}
