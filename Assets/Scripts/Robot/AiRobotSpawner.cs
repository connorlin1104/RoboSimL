using UnityEngine;

// Puts one AI robot on the field beside the player's.
//
// In the game, MatchLineup makes one for each AI robot as a match's field starts (Make). No saved scene
// carries one: a saved spawner ships its robot. Tools > RoboSim > AI > Add Test AI Robot drops one into
// the open field scene to watch, and Remove Test AI Robot takes it out again; a field with one of those
// gets no line-up of its own. Everything below but Play Whole Match is for those tests.
//
// Its own component rather than a second RobotSpawner in the scene, because the editor tools and
// the validators look up "the" RobotSpawner of a field scene and expect exactly one. The placing
// and the fall recovery are still RobotSpawner's — see RobotSpawner.Watching.
//
// TO WATCH IT DRIVE: give it a Drive Target (Add Test AI Robot makes one, "AI Drive Target"). The
// robot drives to it when the game starts and again every time it is moved, so dragging the target
// about in the Scene view while playing sends the robot after it.
//
// TO WATCH IT PICK SOMETHING UP: give it a piece to Pick Up (Add Test AI Robot picks a cup). The
// robot fetches that first, and only then goes to its Drive Target — carrying it. Drop a different
// piece into the field while playing and it goes for that one.
//
// TO WATCH IT SCORE: give it a goal to Score On as well (Add Test AI Robot picks the one nearest
// the cup). Each piece it fetches it takes to that goal and puts on, before it goes anywhere else.
//
// TO WATCH IT PLAY ON ITS OWN: tick Play On Its Own (Add Test AI Robot (On Its Own) does). It then
// chooses for itself what to fetch and where to score it, for points, for as long as the game runs
// (AiGoalTask), and Drive Target, Pick Up and Score On are not used.
//
// TO WATCH IT SET THE TOGGLES: tick Set Toggles (Add Test AI Robot (Toggles) does). It strikes each
// Toggle worth a trip until it shows its colour (AiToggleTask).
//
// TO WATCH IT TAKE MATCH LOADS: tick Load Match Loads (Add Test AI Robot (Match Loads) does, and makes
// it red: LiteScene's one loader is red). It parks under its alliance's loader, takes the load it
// chose, and scores it (AiLoadTask).
//
// TO WATCH IT BLOCK: tick Block Opponents (Add Test AI Robot (Blocks) does; it stays blue). It follows your
// robot everywhere, carrying or not, between you and the goal you are heading for, nose to you, and pushes
// you away from it all the time (AiBlockTask, following on purpose; Connor 12-12). It backs off a tile when
// you are pinned against something fixed (GG17), and follows a tile off while you are in your Load Zone
// (SG13) or at your own alliance goal (SG9). The block a whole match uses, only against a robot carrying
// something worth stopping, is Play Whole Match's.
//
// TO WATCH IT PLAY A WHOLE MATCH: tick Play Whole Match (Add Test AI Robot (Whole Match) does). It chooses
// between all four of the above for points (AiChooser), and with Match Timer on (Settings) it parks in the
// Midfield at the end when that pays more than one more score. It wins over every tick above.
//
// TO WATCH IT PIN YOU AGAINST A WALL (to record it): tick Pin Opponent (Add Test AI Robot (Pins You) does;
// it stays blue). It pushes your robot to the nearest wall, holds it there Pin Seconds, backs a tile off,
// waits 5 s and comes again (AiBlockTask, pinning on purpose). A test mode: nothing in a match does this.
public class AiRobotSpawner : MonoBehaviour
{
    [Tooltip("The robot the AI drives. 654V_v3 for now: the AI's task controllers are written " +
             "against that robot's mechanisms.")]
    [SerializeField] private GameObject prefab;

    [Tooltip("What the AI robot is drawn as: the same robot, much cheaper to draw (Build AI Robot Body). " +
             "None = its own full body.")]
    [SerializeField] private RobotLightBody lightBody;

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

    [Tooltip("A cup or pin the AI robot fetches before it goes anywhere else: it drives to it and " +
             "picks it up, then carries on to its Drive Target with it. Give it a different piece " +
             "while playing and it goes for that. None = it fetches nothing.")]
    [SerializeField] private Rigidbody pickUp;

    [Tooltip("A goal the AI robot scores each piece it fetches on, before it goes on to its Drive " +
             "Target. None = it keeps what it fetched.")]
    [SerializeField] private GoalStack scoreOn;

    [Tooltip("The alliance the AI robot plays for. The player's robot is red.")]
    [SerializeField] private Alliance alliance = Alliance.Blue;

    [Tooltip("Let the AI robot play a whole match on its own: choose between scoring, setting Toggles, taking match " +
             "loads and blocking, for points, and park in the Midfield at the end of a timed match (AiChooser). Wins " +
             "over every other tick here.")]
    [SerializeField] private bool playWholeMatch;

    [Tooltip("Let the AI robot choose for itself what to fetch and where to score it, for points " +
             "(AiGoalTask). Drive Target, Pick Up and Score On are then not used.")]
    [SerializeField] private bool playOnItsOwn;

    [Tooltip("Let the AI robot set the Toggles to its colour on its own (AiToggleTask). Not with Play " +
             "On Its Own: until there is something to choose between the two, Play On Its Own wins.")]
    [SerializeField] private bool setToggles;

    [Tooltip("Let the AI robot take match loads from its alliance's loader to the goals on its own " +
             "(AiLoadTask). Not with Play On Its Own or Set Toggles, which win. LiteScene's one loader " +
             "is red: set Alliance to Red to watch it there.")]
    [SerializeField] private bool loadMatchLoads;

    [Tooltip("Let the AI robot follow the other alliance's nearest robot everywhere and push it away from the goal it " +
             "heads for, all the time, carrying or not (AiBlockTask, following on purpose). It still backs off a robot pinned " +
             "against something fixed (GG17) and leaves one alone in its Load Zone (SG13) or at its alliance goal (SG9). " +
             "In a whole match it blocks only robots carrying something worth stopping. Not with Play On Its Own, Set " +
             "Toggles or Load Match Loads, which win.")]
    [SerializeField] private bool blockOpponents;

    [Tooltip("Let the AI robot pin the other alliance's nearest robot against the nearest wall on purpose, again and " +
             "again, to watch or record it (AiBlockTask, pinning on purpose). Not with Play Whole Match or the ticks above, " +
             "which win.")]
    [SerializeField] private bool pinOpponent;

    [Tooltip("Pin Opponent: how long it holds your robot against the wall, in seconds. GG17 allows a 3-count until the " +
             "robots are a tile apart, and backing a tile off takes it about 1.5 s (measured 12-12): past 1.5 it would be a " +
             "Holding violation in a match.")]
    [SerializeField] private float pinSeconds = 1.3f;

    // The AI robot this spawner made, or null if it made none.
    public GameObject SpawnedRobot { get; private set; }

    private const float SettleSeconds = 1f;   // the robot is dropped onto the floor; let it land first
    private const float MovedBy = 0.25f;      // units the target has to move to count as moved

    private AiDriver driver;
    private AiPickup picker;
    private AiScore scorer;
    private AiGoalTask task;
    private AiToggleTask toggles;
    private AiLoadTask loader;
    private AiBlockTask blocker;
    private AiChooser chooser;
    private bool begun;
    private Rigidbody askedFor;
    private bool fetched;       // a piece has been asked for and not yet taken to the goal
    private float spawnedAt;
    private bool sent;
    private Vector3 sentTo;
    private AiDifficulty? plays;    // null: its best, as its components come

    // A spawner for one robot of a match's line-up, playing a whole match, in `scene`, as well as `plays` says (null: its
    // best). Its robot appears at its Start.
    public static AiRobotSpawner Make(GameObject prefab, RobotLightBody lightBody, MatchLineup.Spot spot,
        UnityEngine.SceneManagement.Scene scene, AiDifficulty? plays = null)
    {
        var host = new GameObject(spot.Name);
        if (host.scene != scene) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(host, scene);
        AiRobotSpawner spawner = host.AddComponent<AiRobotSpawner>();
        spawner.prefab = prefab;
        spawner.lightBody = lightBody;
        spawner.spawnPosition = spot.At;
        spawner.spawnEuler = spot.Euler;
        spawner.alliance = spot.Alliance;
        spawner.playWholeMatch = true;
        spawner.plays = plays;
        return spawner;
    }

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

        SpawnedRobot = AiRobot.Spawn(prefab, spawnPosition, RobotSpawner.SpawnRotation(spawnEuler, prefab), lightBody);
        RobotAlliance.Set(SpawnedRobot, alliance);
        plays?.Apply(SpawnedRobot);
        RobotSpawner.Watching(SpawnedRobot, spawnPosition, fieldRules, transform);
        driver = SpawnedRobot.GetComponent<AiDriver>();
        picker = SpawnedRobot.GetComponent<AiPickup>();
        scorer = SpawnedRobot.GetComponent<AiScore>();
        task = SpawnedRobot.GetComponent<AiGoalTask>();
        toggles = SpawnedRobot.GetComponent<AiToggleTask>();
        loader = SpawnedRobot.GetComponent<AiLoadTask>();
        blocker = SpawnedRobot.GetComponent<AiBlockTask>();
        chooser = SpawnedRobot.GetComponent<AiChooser>();
        spawnedAt = Time.time;
    }

    void Update()
    {
        if (driver == null || Time.time - spawnedAt < SettleSeconds) return;

        if (playWholeMatch)
        {
            if (!begun && chooser != null) chooser.Begin();
            begun = true;
            return;
        }
        if (playOnItsOwn)
        {
            if (!begun && task != null) task.Begin();
            begun = true;
            return;
        }
        if (setToggles)
        {
            if (!begun && toggles != null) toggles.Begin();
            begun = true;
            return;
        }
        if (loadMatchLoads)
        {
            if (!begun && loader != null) loader.Begin();
            begun = true;
            return;
        }
        if (blockOpponents)
        {
            if (!begun && blocker != null)
            {
                blocker.followOnPurpose = true;
                blocker.Begin();
            }
            begun = true;
            return;
        }
        if (pinOpponent)
        {
            if (!begun && blocker != null)
            {
                blocker.pinOnPurpose = true;
                blocker.pinSeconds = pinSeconds;
                blocker.Begin();
            }
            begun = true;
            return;
        }

        // The piece first, each time it is given one — and nowhere else until that is over, one way
        // or the other. Then to the Drive Target afresh, from wherever fetching the piece left it.
        if (picker != null && pickUp != null && pickUp != askedFor)
        {
            askedFor = pickUp;
            picker.PickUp(pickUp);
            fetched = true;
            sent = false;
        }
        if (picker != null && (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing)) return;

        // Then to the goal, once for each piece it went for. (If it came away with nothing, the
        // scorer says so and goes nowhere.)
        if (fetched)
        {
            fetched = false;
            if (scorer != null && scoreOn != null)
            {
                scorer.ScoreOn(scoreOn);
                sent = false;
            }
        }
        if (scorer != null && scorer.Busy) return;

        if (driveTarget == null) return;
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
