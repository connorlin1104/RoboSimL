using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// The match clock: 1:45 counting down, the buzzer at 0:00, then the final score (game manual SC1).
//
// Made at runtime beside the scoreboard (MatchScoreboard.Begin). With Match Timer on (Settings), the
// clock starts as the field wakes; with it off, it never starts and the field is free drive, as it was
// before the clock existed. StartMatch starts one by hand (the Play-session validator runs a short one).
//
// THE BUZZER stops every robot, the player's and the game's alike, and leaves them stopped:
//   1. Every ButtonRouter off. Switching one off lets go of every motor it runs, latched ones too.
//   2. The robot controls (RobotControls.inputactions) off as a whole: the sticks, the score button
//      and the piston toggles all read nothing from here on, whatever is held.
//   3. The game's drivers off: AiRobotSpawner first, so nothing hands out a new task, then the chooser
//      (AiChooser) and the four tasks, then AiPickup, AiScore and AiDriver, each of which stops what it
//      was doing as it goes off (AiDriver, the only one that drives, commands its drivetrain to 0, 0).
//   4. Every motor set to 0, whoever started it.
//   5. Every RobotSpawner off. Its fall recovery switches a robot's intake off and on again, and an
//      intake switched on enables its score button.
// So every drivetrain is let go, by a stick that reads nothing or by the AI, and brakes through its own
// slew as on a released stick. It is never switched off: its wheel targets stay on the joints when it
// is, so the robot would carry on at whatever speed it had. (Commanding each one to 0, 0 here as well
// was tried and changed nothing: the Play session passed without it.)
//
// THE FINAL SCORE comes once everything on the field is at rest, or FinalWithinSeconds after the
// buzzer, whichever is first. At rest means that over the last RestWindow every piece and Toggle (its
// Rigidbody) and every robot (its articulation root) moved its centre of mass less than RestSpeed and
// turned less than RestSpin. Judged by how far each went, not how fast it says it is going: a parked
// robot's root reports half a unit a second of contact chatter while going nowhere (measured: 0.44
// units/s on a 654V_v3 that moved 0.003 units in 2 s). And by the centre of mass, not the transform: a
// piece's transform sits at its FBX origin, 9-15 units off the piece, so a piece turning in place would
// read as one going somewhere. The scoreboard then freezes, and MatchHud shows the breakdown. Reset
// reloads the field, which starts a new match.
public sealed class MatchClock : MonoBehaviour
{
    public enum Phase { Off, Running, Buzzed, Final }

    public const float FinalWithinSeconds = 5f;
    public const float RestSpeed = 0.1f;   // world units/s (1 unit = 0.1 m), so 1 cm/s
    public const float RestSpin = 0.2f;    // rad/s
    public const float RestWindow = 0.25f; // seconds each rest is judged over

    public Phase State { get; private set; }
    public float Remaining { get; private set; }
    public float BuzzedAt { get; private set; } = -1f;   // Time.time at the buzzer
    public float FinalAt { get; private set; } = -1f;
    public bool EndedAtRest { get; private set; }       // the final came because everything stopped, not on time

    private MatchScoreboard board;
    private Component[] watched = new Component[0];   // everything that must come to rest
    private Vector3[] wasAt = new Vector3[0];
    private Quaternion[] wasTurned = new Quaternion[0];
    private float lastRestLook;

    void Start()
    {
        board = GetComponent<MatchScoreboard>();
        if (State == Phase.Off && MatchTimerSettings.On) StartMatch(MatchTimerSettings.MatchSeconds);
    }

    // A match of `seconds` from now, on a clock that has not buzzed: a buzzed field stays stopped until
    // Reset reloads it. Starting one while one runs starts it again.
    public void StartMatch(float seconds)
    {
        Remaining = Mathf.Max(0f, seconds);
        State = Phase.Running;
    }

    void Update()
    {
        if (State == Phase.Running)
        {
            Remaining = Mathf.Max(0f, Remaining - Time.deltaTime);
            if (Remaining <= 0f) Buzz();
        }
        else if (State == Phase.Buzzed)
        {
            bool atRest = Time.time - lastRestLook >= RestWindow && Settled();
            if (atRest || Time.time - BuzzedAt >= FinalWithinSeconds) End(atRest);
        }
    }

    // m:ss, rounded up, so the clock reads 1:45 at the start and 0:00 only at the buzzer.
    public static string Show(float seconds)
    {
        int whole = Mathf.CeilToInt(Mathf.Max(0f, seconds));
        return $"{whole / 60}:{whole % 60:00}";
    }

    private void Buzz()
    {
        State = Phase.Buzzed;
        BuzzedAt = Time.time;

        ButtonRouter[] routers = FindObjectsByType<ButtonRouter>();
        RobotMotorController[] drives = FindObjectsByType<RobotMotorController>();

        // 1. The player's buttons.
        var controls = new HashSet<InputActionAsset>();
        foreach (ButtonRouter router in routers)
        {
            if (router.buttonActions != null) foreach (InputActionReference r in router.buttonActions) AddAsset(controls, r);
            router.enabled = false;
        }

        // 2. Every robot control, at the asset.
        foreach (RobotMotorController drive in drives)
        {
            AddAsset(controls, drive.leftJoystickAction);
            AddAsset(controls, drive.rightJoystickAction);
        }
        foreach (IntakePull intake in FindObjectsByType<IntakePull>()) AddAsset(controls, intake.scoreAction);
        foreach (PneumaticActuator piston in FindObjectsByType<PneumaticActuator>()) AddAsset(controls, piston.toggleAction);
        foreach (InputActionAsset asset in controls) asset.Disable();

        // 3. The game's drivers. The chooser and the tasks before what they drive: each stops what it was doing
        // as it goes off.
        foreach (AiRobotSpawner spawner in FindObjectsByType<AiRobotSpawner>()) spawner.enabled = false;
        foreach (AiChooser chooser in FindObjectsByType<AiChooser>()) chooser.enabled = false;
        foreach (AiGoalTask task in FindObjectsByType<AiGoalTask>()) task.enabled = false;
        foreach (AiToggleTask task in FindObjectsByType<AiToggleTask>()) task.enabled = false;
        foreach (AiLoadTask task in FindObjectsByType<AiLoadTask>()) task.enabled = false;
        foreach (AiBlockTask task in FindObjectsByType<AiBlockTask>()) task.enabled = false;
        foreach (AiPickup pickup in FindObjectsByType<AiPickup>()) pickup.enabled = false;
        foreach (AiScore scorer in FindObjectsByType<AiScore>()) scorer.enabled = false;
        foreach (AiDriver driver in FindObjectsByType<AiDriver>()) driver.enabled = false;

        // 4. Every motor.
        foreach (MotorActuator motor in FindObjectsByType<MotorActuator>()) motor.SetInput(0f);

        // 5. Fall recovery.
        foreach (RobotSpawner spawner in FindObjectsByType<RobotSpawner>()) spawner.enabled = false;

        // What has to come to rest before the score is final: every loose piece and Toggle, and the robots.
        var bodies = new List<Component>();
        foreach (Rigidbody body in FindObjectsByType<Rigidbody>())
            if (!body.isKinematic) bodies.Add(body);
        foreach (RobotMotorController drive in drives)
        {
            ArticulationBody root = RobotRoot.Chassis(drive).GetComponent<ArticulationBody>();
            bodies.Add(root != null ? root : drive.transform);
        }
        watched = bodies.ToArray();
        wasAt = new Vector3[watched.Length];
        wasTurned = new Quaternion[watched.Length];
        for (int i = 0; i < watched.Length; i++) Pose(watched[i], out wasAt[i], out wasTurned[i]);
        lastRestLook = Time.time;
    }

    private static void AddAsset(HashSet<InputActionAsset> assets, InputActionReference reference)
    {
        InputActionAsset asset = reference != null && reference.action != null ? reference.action.actionMap?.asset : null;
        if (asset != null) assets.Add(asset);
    }

    // Whether everything went less than RestSpeed and turned less than RestSpin since the last look,
    // which becomes the start of the next one.
    private bool Settled()
    {
        float window = Time.time - lastRestLook;
        lastRestLook = Time.time;
        float far = RestSpeed * window, turn = RestSpin * window * Mathf.Rad2Deg;
        bool still = true;
        for (int i = 0; i < watched.Length; i++)
        {
            if (watched[i] == null) continue;
            Pose(watched[i], out Vector3 at, out Quaternion turned);
            if ((at - wasAt[i]).sqrMagnitude > far * far || Quaternion.Angle(turned, wasTurned[i]) > turn) still = false;
            wasAt[i] = at;
            wasTurned[i] = turned;
        }
        return still;
    }

    // Where a watched thing's mass is centred, and which way it is turned.
    private static void Pose(Component thing, out Vector3 at, out Quaternion turned)
    {
        switch (thing)
        {
            case Rigidbody body: at = body.worldCenterOfMass; turned = body.rotation; return;
            case ArticulationBody link: at = link.worldCenterOfMass; turned = link.transform.rotation; return;
            default: thing.transform.GetPositionAndRotation(out at, out turned); return;
        }
    }

    private void End(bool atRest)
    {
        State = Phase.Final;
        FinalAt = Time.time;
        EndedAtRest = atRest;
        if (board != null) board.Freeze();
    }
}
