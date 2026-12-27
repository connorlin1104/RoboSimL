using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class MatchLoaderController : MonoBehaviour
{
    [Header("Connected Objects")]
    [SerializeField] private Transform movingAssembly; // Drag "MoveableParts" folder here
    [SerializeField] private Transform spawnPoint;     // Drag your empty "SpawnPoint" child here
    [SerializeField] private GameObject elementPrefab; // Drag the matching Red/Blue North/South prefab asset here

    [Header("Trigger Settings")]
    [Tooltip("Only colliders whose Rigidbody has this tag drive the loader. Set your Robot object's tag to match so game pieces can't trigger it.")]
    [SerializeField] private string robotTag = "Player";
    [Tooltip("A spawned piece counts as 'taken' once its body moves this far from the spawn point, which allows the next spawn.")]
    [SerializeField] private float clearRadius = 1.5f;

    [Header("Toggle Settings")]
    [Tooltip("If checked, the loader stays up as long as an object is inside the tape trigger.")]
    [SerializeField] private bool stayUpWhileOccupied = true;

    [Header("Spawn Angle")]
    [Tooltip("Extra rotation given to the spawned piece, in degrees, applied in the SPAWN POINT'S OWN " +
             "frame (so it is relative to however you have the anchor aimed). This is the knob for a " +
             "scooper-style bot parked under the loader: the human feed only enters the mechanism cleanly " +
             "at the right attitude, and a few degrees of lean is usually all it needs. Keep it SMALL — a " +
             "piece that misses the robot has to be able to settle upright on the floor by itself, and " +
             "past roughly 28 degrees its centre of mass leaves its base and it stays tipped over. " +
             "SELECT THE LOADER and the Scene view draws the piece at the pose it will be born in, at " +
             "both spawn heights, with the lean in degrees — drag the rotation handle there to aim it " +
             "instead of typing numbers here.")]
    [SerializeField] private Vector3 spawnTilt;

    [Header("Manual Matchloading")]
    [Tooltip("Extra height (world units) added to a MANUAL spawn (Match Load button, when Automatic Matchloading is off in Settings) so the piece falls into the robot instead of resting on the loader. World is 10x scale, so 2 = 0.2 m.")]
    [SerializeField] private float manualSpawnExtraHeight = 2f;

    [Header("Animation Settings")]
    [SerializeField] private float liftHeight = 2.8f;    // Preserved your custom height!
    [SerializeField] private float liftSpeed = 10f;       // Preserved your custom speed!
    [SerializeField] private float stayUpDuration = 3f;  // Default time it stays up if toggle is OFF

    private Vector3 initialLocalPosition;
    private Vector3 targetLocalPosition;
    private bool gateKnown;
    private bool isMovingUp = false;
    private bool isMovingDown = false;

    // The gate's own solid colliders. Red South's gate has none, so it never waits.
    private Collider[] gateColliders;

    // True while the gate is held up because a loose piece is in its way down (PieceInGatePath).
    public bool GateWaiting { get; private set; }

    // The robot has many child colliders, so track which of them are inside the tape and
    // treat "robot present" as count > 0. This de-dupes the flicker of colliders entering
    // and leaving so we only react to the robot fully arriving / fully leaving.
    private readonly HashSet<Collider> robotColliders = new HashSet<Collider>();

    // The same for every OTHER robot: the AI's, which is untagged so the camera and the spawning here
    // leave it alone (AiRobot.MakeAi). The gate answers to any robot on the tape, the spawning (Automatic
    // Matchloading, the Match Load button) only to the player's. Without this the gate stayed down for
    // an AI robot, it stopped against the gate 3.06 from the wall, and the load sat on the gate's shelf
    // out of its reach: 0 of 2 loads (12-10, AiMatchLoadProbe.RunBatchFull; tagged, 2 of 2).
    private readonly HashSet<Collider> otherRobotColliders = new HashSet<Collider>();

    // Latch: consumed when we spawn, re-armed only when the robot fully leaves the tape.
    // This enforces "the robot must leave the trigger to get another one."
    private bool readyToSpawn = true;

    // The one live piece this loader has spawned (enforces the strict 1-item limit).
    private GameObject currentItem;

    void Start() => KnowGate();

    // Where the gate rests (as the scene has it, down) and where it lifts to. Also run by StepGate, for the
    // edit-mode checks that have no Start.
    private void KnowGate()
    {
        if (gateKnown || movingAssembly == null) return;
        gateKnown = true;
        initialLocalPosition = movingAssembly.localPosition;

        // Lift straight up on the local Z axis
        targetLocalPosition = initialLocalPosition + new Vector3(0, 0, liftHeight);

        var solid = new List<Collider>();
        foreach (Collider c in movingAssembly.GetComponentsInChildren<Collider>(true))
            if (!c.isTrigger) solid.Add(c);
        gateColliders = solid.ToArray();
    }

    // Called when something enters the tape trigger box
    public void OnTapeEntered(Collider other)
    {
        // A held piece's solid copy is destroyed without an exit event when the piece is let go, and
        // would then keep the robot "on the tape" forever. The robot's own colliders are enough.
        if (other.name == HeldPieceProxies.ProxyName) return;
        bool wasEmpty = robotColliders.Count == 0 && otherRobotColliders.Count == 0;
        if (!IsRobot(other))
        {
            if (!IsOtherRobot(other)) return; // ignore game pieces and anything that isn't a robot
            otherRobotColliders.Add(other);
            RaiseIf(wasEmpty);
            return;
        }
        robotColliders.Add(other);

        // Spawn at most one piece per robot visit, and only once the previous piece has
        // been carried out of the loader, and while its alliance has the load left (MatchLoadSupply).
        // With Automatic Matchloading off (Settings), arrival only tracks/raises the arm — spawning
        // waits for the Match Load button instead.
        if (MatchLoadSettings.Automatic && readyToSpawn && MatchClock.LoadsOpen &&
            MatchLoadSupply.Allows(Alliance, MatchLoadSettings.Kind) && !LoaderOccupied())
        {
            Feed(MatchLoadSettings.Kind, 0f);
            readyToSpawn = false;
        }

        RaiseIf(wasEmpty);
    }

    // Raise the arm when the first robot arrives.
    // A gate on its way down, or waiting at the top for a piece to clear, is called off too: otherwise it would
    // come down on this robot the moment the piece was taken.
    private void RaiseIf(bool wasEmpty)
    {
        if (!wasEmpty || isMovingUp || movingAssembly == null) return;
        if (!isMovingDown && movingAssembly.localPosition == targetLocalPosition) return;
        StopAllCoroutines();
        isMovingDown = false;
        GateWaiting = false;
        StartCoroutine(MoveGate(true));
    }

    // Called when something exits the tape trigger box
    public void OnTapeExited(Collider other)
    {
        if (IsRobot(other))
        {
            robotColliders.Remove(other);
            // The player's robot has fully left the trigger: re-arm so its next visit can spawn again.
            if (robotColliders.Count == 0) readyToSpawn = true;
        }
        else if (!otherRobotColliders.Remove(other)) return;
        if (AnyRobotOnTape) return; // part of a robot is still on the tape

        // If the toggle is active, drop the arm now that the tape is empty.
        if (stayUpWhileOccupied && !isMovingDown)
        {
            StopAllCoroutines();
            StartCoroutine(MoveGate(false));
        }
    }

    // True while any of the PLAYER's robot colliders is inside this loader's tape trigger — i.e. "the
    // robot is at this loader". The Match Load button uses this to pick which loader a manual spawn
    // comes from, so an AI robot at a loader never lights the player's button.
    public bool RobotOnTape => robotColliders.Count > 0;

    // Any robot on the tape, the player's or an AI's: what holds the gate up.
    public bool AnyRobotOnTape => robotColliders.Count > 0 || otherRobotColliders.Count > 0;

    // Could a manual spawn happen right now? Manual mode only (the button is hidden otherwise),
    // robot on the tape, the previous piece carried away, the match clock letting loads in (not in
    // the pause after autonomous, not from the buzzer on: MatchClock.LoadsOpen), and this loader's
    // alliance with the chosen load left (MatchLoadSupply: in a timed match, so many pins and cups each).
    // Deliberately does NOT consume or require the readyToSpawn leave-and-return latch: the button press
    // is the deliberate act, and leaving the latch alone means flipping the setting mid-session can't
    // wedge a loader.
    public bool CanManualSpawn =>
        !MatchLoadSettings.Automatic && RobotOnTape && MatchClock.LoadsOpen &&
        MatchLoadSupply.Allows(Alliance, MatchLoadSettings.Kind) && !LoaderOccupied()
        && elementPrefab != null && spawnPoint != null;

    // Spawn one match load from extra height so it can fall into the robot. Returns false when the
    // loader isn't ready (see CanManualSpawn) so the button can try the next loader.
    public bool RequestManualSpawn()
    {
        if (!CanManualSpawn) return false;
        Feed(MatchLoadSettings.Kind, manualSpawnExtraHeight);
        return true;
    }

    // A load for a robot whose own human player feeds this loader: an AI robot's (AiLoadTask), which
    // chooses `kind` itself and leaves the player's MatchLoadSettings choice alone. Dropped from the
    // manual height, so it falls into the robot parked under the loader. Null, and nothing spawned,
    // unless a robot is on the tape and the last load has been carried away: one live load per loader,
    // the same rule as the player's. Nor while the match clock keeps loads out (MatchClock.LoadsOpen), nor
    // once this loader's alliance has no `kind` load left (MatchLoadSupply).
    public GameObject RequestSpawn(MatchLoadKind kind)
    {
        if (!AnyRobotOnTape || !MatchClock.LoadsOpen || !MatchLoadSupply.Allows(Alliance, kind) || LoaderOccupied() ||
            elementPrefab == null || spawnPoint == null) return null;
        return Feed(kind, manualSpawnExtraHeight);
    }

    // An untagged robot: a collider on any robot's body that is not the player's.
    private static bool IsOtherRobot(Collider other) => other.GetComponentInParent<RobotMotorController>() != null;

    // A collider belongs to the robot if its owning Rigidbody OR articulation link carries the
    // robot tag (the articulation-rigged robot's colliders hang off ArticulationBody links,
    // which never report an attachedRigidbody).
    private bool IsRobot(Collider other)
    {
        Rigidbody body = other.attachedRigidbody;
        if (body != null && body.CompareTag(robotTag)) return true;

        ArticulationBody link = other.attachedArticulationBody;
        return link != null && link.CompareTag(robotTag);
    }

    // The attitude a piece is born in: the spawn anchor's aim, leaned by spawnTilt. Public so the Scene-view
    // gizmo and the validator both read the SAME number the spawn uses — a tilt that only the spawn knows
    // about is a tilt nobody can aim.
    public Quaternion SpawnRotation =>
        spawnPoint != null ? spawnPoint.rotation * Quaternion.Euler(spawnTilt) : Quaternion.Euler(spawnTilt);

    // True while our spawned piece is still sitting in the loader (not yet carried away).
    private bool LoaderOccupied()
    {
        if (currentItem == null || spawnPoint == null) return false; // destroyed / never spawned

        // The prefab root has no Rigidbody; measure the piece from its physical child body.
        Rigidbody itemBody = currentItem.GetComponentInChildren<Rigidbody>();
        Vector3 pos = itemBody != null ? itemBody.position : currentItem.transform.position;
        return Vector3.Distance(pos, spawnPoint.position) <= clearRadius;
    }

    // A load this loader feeds a robot: spawned as the one live load, and taken out of its alliance's supply. Every
    // load a loader feeds comes through here; a preload does not (MatchPreload calls Spawn), so it is never counted.
    private GameObject Feed(MatchLoadKind kind, float extraHeight)
    {
        currentItem = Spawn(kind, extraHeight);
        if (currentItem != null) MatchLoadSupply.Current?.Take(Alliance, kind);
        return currentItem;
    }

    // Spawns exactly ONE match load at the anchor position, leaning by spawnTilt, made into `kind`
    // (MatchLoadShaper: the prefab is a stack; a pin or a cup alone loses the other piece, and a piece
    // the wrong way up is turned end for end). Manual spawns add extraHeight straight up so the load
    // drops into a waiting robot. Public for the validator and for MatchPreload (each robot's pin to start
    // with); the loads the loader feeds go through Feed, which counts them. This takes nothing from the supply.
    public GameObject Spawn(MatchLoadKind kind, float extraHeight)
    {
        if (spawnPoint == null || elementPrefab == null) return null;
        GameObject item = Instantiate(elementPrefab, spawnPoint.position + Vector3.up * extraHeight, SpawnRotation);

        // Shaped before MinHeightClamp goes on: the clamp records the meshes' unlifted places when it
        // is added, so they must already be the shaped piece's.
        MatchLoadShaper.Apply(item, kind);

        // Zero out physics velocity instantly at birth so it drops cleanly, and give each body
        // a MinHeightClamp so it can't be crushed through the floor. The prefab root has no
        // Rigidbody, so reset the child bodies (cup + pin) instead.
        foreach (Rigidbody rb in item.GetComponentsInChildren<Rigidbody>())
        {
            rb.linearVelocity = Vector3.zero;
            rb.angularVelocity = Vector3.zero;
            MinHeightClamp clamp = rb.GetComponent<MinHeightClamp>();
            if (clamp == null) clamp = rb.gameObject.AddComponent<MinHeightClamp>();
            clamp.visualLift = MinHeightClamp.LiftFor(rb.name);
            clamp.ApplyVisualLift();
        }
        return item;
    }

    // Whose loader this is, from its name (MatchLoaderRedNorth, ...BlueSouth): the colour of the pins it
    // drops, and whose match loads it feeds. None for a name with neither. Read once: the Match Load button
    // asks every frame, and a loader is never renamed in play.
    public Alliance Alliance
    {
        get
        {
            if (alliance.HasValue && Application.isPlaying) return alliance.Value;
            float sign = AllianceSign(transform);
            alliance = sign > 0f ? Alliance.Red : sign < 0f ? Alliance.Blue : Alliance.None;
            return alliance.Value;
        }
    }
    private Alliance? alliance;

    // The gate moves one PHYSICS step at a time, just after the step, where its colliders are exactly where physics
    // has them, which is what PieceInGatePath needs to look along its way. It used to move once a rendered frame:
    // the same ease, but in jumps that grow as the frame rate drops (a third of the way at 30 fps).
    private IEnumerator MoveGate(bool movingUp)
    {
        if (movingUp) { isMovingUp = true; isMovingDown = false; }
        else { isMovingDown = true; isMovingUp = false; }

        // Waiting, it looks again 10 times a second, not every step: a load can sit under it for the rest of a match.
        var afterStep = new WaitForFixedUpdate();
        var lookAgain = new WaitForSeconds(0.1f);
        while (!StepGate(movingUp, Time.fixedDeltaTime))
        {
            if (GateWaiting) yield return lookAgain;
            yield return afterStep;
        }

        isMovingUp = false;

        // If we just reached the top and the toggle is OFF, run the classic timed countdown.
        if (movingUp && !stayUpWhileOccupied)
        {
            yield return new WaitForSeconds(stayUpDuration);
            // Make sure no robot drove back on in the meantime before heading down.
            if (!AnyRobotOnTape)
            {
                StartCoroutine(MoveGate(false));
            }
        }

        if (!movingUp) isMovingDown = false;
    }

    // One physics step of the gate toward the top (up) or its rest: the ease MoveGate uses, a dt's worth. On the way
    // DOWN it holds still while a loose piece is in its way, so it waits for the load to be taken instead of coming
    // down onto it. PieceStickProbe (12-26), the gate let down onto a lone cup left under it: the cup ended 0.10-0.22
    // inside the gate 5 times of 5 at each of the three loaders whose gate has colliders. True once there.
    // Public for MatchLoadValidation, which steps physics by hand in edit mode, where there is no coroutine.
    public bool StepGate(bool up, float dt)
    {
        if (movingAssembly == null) return true;
        KnowGate();
        Vector3 destination = up ? targetLocalPosition : initialLocalPosition;
        GateWaiting = !up && PieceInGatePath(destination);
        if (GateWaiting) return false;
        movingAssembly.localPosition = Vector3.Lerp(movingAssembly.localPosition, destination, dt * liftSpeed);
        if (Vector3.Distance(movingAssembly.localPosition, destination) > 0.01f) return false;
        movingAssembly.localPosition = destination;
        return true;
    }

    // Units. A piece box is looked at from this far along the sweep (up), so one ON the gate (the gate under it, about
    // to move away) is not in its way, even just after landing on it a little way in: one following the gate down
    // lands on it as the gate slows (0.02 held a made-up gate 15 steps). A gate part over the piece is still met: it
    // overlaps the box from the start. The box is also shrunk this much on each side, so a piece leaning on the
    // gate's side is not in its way either: the gate slides past those.
    private const float RestingSlack = 0.15f;
    private const float SideSlack = 0.006f;
    // Units the look reaches past the gate's rest, for a piece just under where it stops.
    private const float PastRest = 0.05f;

    private static readonly Collider[] nearGate = new Collider[256];
    private static readonly RaycastHit[] sweepHits = new RaycastHit[128];

    // Would the gate, going from where it is down to `destination`, run into a loose piece? The gate moving down
    // past a piece is the piece moving up past the gate, so each box of each loose piece near the gate is swept UP
    // the gate's remaining travel, and anything it meets on the gate is in the way. A carried piece (kinematic) is
    // not: two kinematic bodies do not collide, and it leaves with its robot.
    private bool PieceInGatePath(Vector3 destination)
    {
        if (gateColliders == null || gateColliders.Length == 0) return false;
        Vector3 local = destination - movingAssembly.localPosition;
        Vector3 travel = movingAssembly.parent != null ? movingAssembly.parent.TransformVector(local) : local;
        float distance = travel.magnitude;
        if (distance < 1e-4f) return false;
        Vector3 back = -travel / distance;

        // Everything the gate's boxes cover from here to the bottom.
        Bounds swept = default;
        bool any = false;
        foreach (Collider g in gateColliders)
        {
            if (g == null || !g.enabled) continue;
            Bounds b = g.bounds;
            if (!any) { swept = b; any = true; } else swept.Encapsulate(b);
            swept.Encapsulate(new Bounds(b.center + travel, b.size));
        }
        if (!any) return false;

        int n = Physics.OverlapBoxNonAlloc(swept.center, swept.extents + Vector3.one * PastRest, nearGate,
            Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (n == nearGate.Length) return true;   // too much to look through: wait rather than guess
        for (int i = 0; i < n; i++)
        {
            Collider c = nearGate[i];
            Rigidbody body = c.attachedRigidbody;
            if (body == null || body.isKinematic || !GamePiece.IsPiece(body.gameObject)) continue;
            if (MeetsGate(c, back, distance + PastRest)) return true;
        }
        return false;
    }

    private bool MeetsGate(Collider piece, Vector3 dir, float distance)
    {
        Vector3 centre, half;
        Quaternion turn;
        if (piece is BoxCollider box)
        {
            Transform t = box.transform;
            centre = t.TransformPoint(box.center);
            Vector3 s = Vector3.Scale(box.size, t.lossyScale) * 0.5f;
            half = new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            turn = t.rotation;
        }
        else
        {
            Bounds b = piece.bounds;
            centre = b.center;
            half = b.extents;
            turn = Quaternion.identity;
        }
        half = new Vector3(Mathf.Max(half.x - SideSlack, 0.001f), Mathf.Max(half.y - SideSlack, 0.001f),
                           Mathf.Max(half.z - SideSlack, 0.001f));
        int n = Physics.BoxCastNonAlloc(centre + dir * RestingSlack, half, dir, sweepHits, turn, distance,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (n == sweepHits.Length) return true;
        for (int i = 0; i < n; i++)
            if (System.Array.IndexOf(gateColliders, sweepHits[i].collider) >= 0) return true;
        return false;
    }

    // What the Scene-view preview needs to draw the spawn, without making the tuning fields public.
    // MatchLoaderControllerEditor is the only caller; everything it shows comes from the SAME values
    // Spawn uses, so the preview can't promise a pose the spawn doesn't produce.
    public Transform SpawnAnchor => spawnPoint;
    public GameObject ElementPrefab => elementPrefab;
    public float ManualSpawnExtraHeight => manualSpawnExtraHeight;

    // Past this lean a cup's centre of mass leaves its base, so one that misses the robot stays tipped
    // over on the floor instead of settling upright — Connor's stated limit on how far this may go.
    public const float SelfRightingLimitDegrees = 28f;

    // How far the spawn is rotated from the anchor's own aim, in degrees — ALL of it, yaw included.
    // For display. Do not test self-righting against this; see SpawnLeanDegrees.
    public float SpawnTiltDegrees =>
        spawnPoint != null ? Quaternion.Angle(spawnPoint.rotation, SpawnRotation)
                           : Quaternion.Angle(Quaternion.identity, Quaternion.Euler(spawnTilt));

    // How far the spawn is LEANED — the angle between the anchor's up and the spawn's up, which is
    // the only part of the rotation that can tip a piece over.
    //
    // Yaw does not tip anything. Spinning a cup about its own vertical axis leaves its centre of
    // mass exactly over its base at any angle, so a spawn aimed with pure yaw can never fail to
    // self-right however far it is turned. SpawnTiltDegrees cannot tell the two apart — it is a
    // whole-rotation magnitude — so testing the self-righting limit against it charges a harmless
    // yaw against a budget meant for lean, and would warn about (or refuse) an aim that is
    // physically fine. The shipped loaders are aimed with exactly that: 13 degrees of pure yaw.
    public float SpawnLeanDegrees
    {
        get
        {
            Vector3 aimUp = spawnPoint != null ? spawnPoint.rotation * Vector3.up : Vector3.up;
            return Vector3.Angle(aimUp, SpawnRotation * Vector3.up);
        }
    }

    // The aim a freshly-added loader starts with, so rebuilding the field (or removing and re-adding
    // this component) reproduces the shipped setup instead of a zeroed one nobody remembers to
    // re-aim. Pure YAW: the feed enters the robot squarely, and yaw cannot tip a piece.
    public const float DefaultSpawnYawDegrees = 13f;

    // Unity calls this when the component is first added and on Inspector > Reset. Alliance comes
    // from the object's own name (MatchLoaderRedNorth / ...BlueSouth), walking up the parents as a
    // fallback, because the field CAD is what names these and there is no alliance type in the
    // project to ask. An unrecognised name leaves the aim at zero rather than guessing a side — a
    // wrong sign aims the feed away from the robot, which is worse than an obvious no-op.
    private void Reset()
    {
        float sign = AllianceSign(transform);
        spawnTilt = new Vector3(0f, DefaultSpawnYawDegrees * sign, 0f);
    }

    // +1 red, -1 blue, 0 unknown.
    private static float AllianceSign(Transform t)
    {
        for (Transform p = t; p != null; p = p.parent)
        {
            string n = p.name.ToLowerInvariant();
            if (n.Contains("red")) return 1f;
            if (n.Contains("blue")) return -1f;
        }
        return 0f;
    }
}
