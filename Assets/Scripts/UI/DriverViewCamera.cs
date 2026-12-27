using UnityEngine;

// The field scene's third view: where the driver stands (Connor 12-26: "in real life the human would be
// standing a little off center to the wall where our robot is currently starting. Add a fixed view from
// that point that rotates only to follow the robot").
//   - Placed when the view is switched on: behind the wall the player's robot starts by, BehindWall out
//     from that wall's inner face, level with the robot's start along it, EyeHeight above the floor.
//     The start is the spawner's, not where the robot is now, so switching to this view mid-match puts
//     you where you stood at the start.
//   - Each frame it turns to look at the robot's centre of mass, lightly damped. It never moves.
// No drag and no zoom: a driver's head turns, it does not fly about.
//
// Distances are in the project's ~10x world scale: 1 unit = 0.1 m.
//
// Added to the DriverCamera object by Tools > RoboSim > Scenes > Build Drive Controls; the on-screen
// CameraViewToggle enables one view at a time.
[RequireComponent(typeof(Camera))]
public class DriverViewCamera : MonoBehaviour
{
    private const string RobotTag = "Player";
    private const float SearchInterval = 0.5f;

    public const float BehindWall = 6f;    // 0.6 m back from the field's edge
    public const float EyeHeight = 16f;    // 1.6 m: a standing driver's eyes
    public const float FloorY = 0.72f;     // the field floor (RobotSpawner, MinHeightClamp)
    private const float AimSmoothTime = 0.09f;   // seconds, as the follow camera's

    private Transform robot;
    private ArticulationBody[] bodies;
    private Vector3 aim, aimVelocity;
    private bool anchored;
    private float nextSearchTime;

    // The robot it is looking at (its articulation root), null before it has found one.
    public Transform Following => robot;

    void OnEnable()
    {
        // Found again on every switch into this view: Reset spawns a new robot.
        robot = null;
        bodies = null;
        anchored = false;
        nextSearchTime = 0f;
    }

    void LateUpdate()
    {
        if (robot == null) FindRobot();
        if (robot == null) return; // no robot yet: hold still

        Vector3 target = AimPoint();
        if (!anchored)
        {
            aim = target;
            aimVelocity = Vector3.zero;
            anchored = true;
        }
        else aim = Vector3.SmoothDamp(aim, target, ref aimVelocity, AimSmoothTime);

        Vector3 look = aim - transform.position;
        if (look.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(look, Vector3.up);
    }

    // Where the driver stands for a robot starting at `start` on a field whose walls' inner faces are at
    // minX, maxX, minZ and maxZ: behind the nearest wall, level with `start` along it.
    public static Vector3 Place(Vector3 start, float minX, float maxX, float minZ, float maxZ)
    {
        float[] to = { start.x - minX, maxX - start.x, start.z - minZ, maxZ - start.z };
        int wall = 0;
        for (int i = 1; i < to.Length; i++)
            if (to[i] < to[wall]) wall = i;
        float x = start.x, z = start.z;
        switch (wall)
        {
            case 0: x = minX - BehindWall; break;
            case 1: x = maxX + BehindWall; break;
            case 2: z = minZ - BehindWall; break;
            default: z = maxZ + BehindWall; break;
        }
        return new Vector3(x, FloorY + EyeHeight, z);
    }

    // The robot is spawned at runtime from the catalog, so it is found by tag, as the follow camera does.
    private void FindRobot()
    {
        if (Time.unscaledTime < nextSearchTime) return;
        nextSearchTime = Time.unscaledTime + SearchInterval;
        GameObject tagged = GameObject.FindGameObjectWithTag(RobotTag);
        if (tagged == null) return;

        robot = RobotChaseCamera.ResolveRoot(tagged.transform);
        bodies = robot.GetComponentsInChildren<ArticulationBody>(true);
        anchored = false;

        // Its start, from the spawner that placed it. Without one (or without walls), the camera stays where
        // the scene put it and only turns.
        Vector3 start = robot.position;
        foreach (RobotSpawner spawner in FindObjectsByType<RobotSpawner>(FindObjectsSortMode.None))
        {
            GameObject spawned = spawner.SpawnedRobot;
            if (spawned != null && (spawned.transform == robot || robot.IsChildOf(spawned.transform)))
            {
                start = spawner.SpawnPosition;
                break;
            }
        }
        if (RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
            transform.position = Place(start, minX, maxX, minZ, maxZ);
    }

    // The robot's centre of mass; its root before PhysX has one (the first frame after a spawn).
    private Vector3 AimPoint() =>
        DrivetrainTuning.TryMeasureCompositeCom(bodies, out Vector3 centre) ? centre : robot.position;
}
