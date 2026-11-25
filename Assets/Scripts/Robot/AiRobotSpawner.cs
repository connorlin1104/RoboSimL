using UnityEngine;

// Puts one AI robot on the field beside the player's.
//
// A TEST FIXTURE for now — slice 1 of Docs/Autonomous-Opponents.md, "one AI robot scores on its
// own". No shipped scene carries one: Tools > RoboSim > AI > Add Test AI Robot drops it into the
// open field scene and Remove Test AI Robot takes it out again. The real thing is the four-slot
// match spawner (alliances, start poses, AI or human per slot), which replaces this.
//
// Its own component rather than a second RobotSpawner in the scene, because the editor tools and
// the validators look up "the" RobotSpawner of a field scene and expect exactly one. The placing
// and the fall recovery are still RobotSpawner's — see RobotSpawner.Watching.
//
// TO WATCH IT DRIVE: give it a Drive Target (Add Test AI Robot makes one, "AI Drive Target"). The
// robot drives to it when the game starts and again every time it is moved, so dragging the target
// about in the Scene view while playing sends the robot after it.
public class AiRobotSpawner : MonoBehaviour
{
    [Tooltip("The robot the AI drives. 654V_v3 for now: the AI's task controllers are written " +
             "against that robot's mechanisms.")]
    [SerializeField] private GameObject prefab;

    [Tooltip("World position the AI robot's footprint is centred on. Y is ignored — the robot is " +
             "dropped onto the floor by its own lowest collider, the way RobotSpawner places the " +
             "player's.")]
    [SerializeField] private Vector3 spawnPosition;

    [Tooltip("Extra world rotation (Euler degrees) applied on top of the prefab root's own rotation, " +
             "as on RobotSpawner.")]
    [SerializeField] private Vector3 spawnEuler;

    [Tooltip("Where the AI robot drives to once it is on the field, and again whenever this is " +
             "moved: drag it about in the Scene view while playing. None = the robot waits where it spawned.")]
    [SerializeField] private Transform driveTarget;

    // The AI robot this spawner made, or null if it made none.
    public GameObject SpawnedRobot { get; private set; }

    private const float SettleSeconds = 1f;   // the robot is dropped onto the floor; let it land first
    private const float MovedBy = 0.25f;      // units the target has to move to count as moved

    private AiDriver driver;
    private float spawnedAt;
    private bool sent;
    private Vector3 sentTo;

    // Start, not Awake: every Awake in the scene has run by now, the player's RobotSpawner among
    // them, so the player's robot is the first one on the field whichever order Unity picked.
    void Start()
    {
        if (prefab == null)
        {
            Debug.LogWarning("AiRobotSpawner: no prefab assigned — no AI robot spawned.", this);
            return;
        }

        // Any spawner on the field will do as the template: one made by Watching carries the numbers
        // of the spawner it was made from.
        RobotSpawner fieldRules = FindAnyObjectByType<RobotSpawner>();

        SpawnedRobot = AiRobot.Spawn(prefab, spawnPosition, RobotSpawner.SpawnRotation(spawnEuler, prefab));
        RobotSpawner.Watching(SpawnedRobot, spawnPosition, fieldRules, transform);
        driver = SpawnedRobot.GetComponent<AiDriver>();
        spawnedAt = Time.time;
    }

    void Update()
    {
        if (driveTarget == null || driver == null || Time.time - spawnedAt < SettleSeconds) return;
        Vector3 to = driveTarget.position;
        if (sent && (to - sentTo).magnitude < MovedBy) return;
        sent = true;
        sentTo = to;
        driver.DriveTo(to);
    }

    void OnDrawGizmos()
    {
        if (driveTarget == null) return;
        Gizmos.color = Color.magenta;
        Gizmos.DrawWireSphere(driveTarget.position, 0.5f);
        Gizmos.DrawLine(driveTarget.position, driveTarget.position + Vector3.up * 3f);
    }
}
