using System;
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

        // The pieces' floor clamp runs in play and is what keeps a cup from being crushed away under
        // a 12-mass robot; without it a beaching that happens in the game cannot happen here.
        if (ClampAwake != null)
            foreach (MinHeightClamp c in UnityEngine.Object.FindObjectsByType<MinHeightClamp>(FindObjectsInactive.Exclude))
                ClampAwake.Invoke(c, null);

        return instance.GetComponent<ArticulationBody>()
               ?? throw new InvalidOperationException($"'{prefab.name}' has no root ArticulationBody");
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
}
