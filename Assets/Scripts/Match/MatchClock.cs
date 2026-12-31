using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

// The match clock (game manual SC1): the 15 s autonomous period, a 3 s pause with every robot stopped,
// the 1:45 driver-controlled period, the buzzer at 0:00, then the final score. Autonomous is driver
// control for now (Connor, 12-26): the player drives, and the AI plays as in the driver period but
// never blocks (SG7: no defence in autonomous). As it ends, the Autonomous Bonus is given (MatchScoreboard.AwardAutonomous).
//
// Made at runtime beside the scoreboard (MatchScoreboard.Begin). With Match Timer on (Settings), the
// clock starts as the field wakes; with it off, it never starts and the field is free drive, as it was
// before the clock existed. StartMatch starts one by hand: the Play-session validators run short ones,
// most of them driver control alone.
//
// SKILLS (GameModeSettings) always starts a clock as the field wakes, Match Timer on or off: 1:00 of driver
// control (GameModeSettings.SkillsSeconds), no autonomous and so no pause, then the buzzer and the final score
// as in a match. StartSkills starts one by hand.
//
// THE PAUSE holds every robot still for PauseSeconds, and then gives everything back (Hold):
//   - Every ButtonRouter off, which lets go of every motor it runs, latched ones too. Back on after,
//     with nothing latched.
//   - Every robot control that was on (the sticks, the score buttons, the piston toggles) off, and back
//     on after. A piston stays where it was.
//   - Each AI robot stopped where it is: its chooser, any pickup or score under way, its driver. A
//     chooser that was playing starts again after (AiChooser.Begin), choosing afresh.
//   - Every motor set to 0, and fall recovery off until after.
// Match loads wait for the driver period: no loader feeds anyone in the pause (LoadsOpen).
//
// MATCH LOADS are limited in a timed match: each alliance has MatchLoadSupply.MatchPins pins and MatchCups cups,
// full as the match starts (Supply). Skills has one pool of SkillsPins and SkillsCups for every loader. Free
// driving, with no match on, has no limit.
//
// THE BUZZER stops every robot, the player's and the game's alike, and leaves them stopped:
//   1. Every ButtonRouter off. Switching one off lets go of every motor it runs, latched ones too.
//   2. The robot controls (RobotControls.inputactions' Gameplay map) off as a whole: the sticks, the score
//      button and the piston toggles all read nothing from here on, whatever is held. Restart is in a map of
//      its own (ResetKey), so it works in the pause and after the buzzer.
//   3. The game's drivers off: AiRobotSpawner first, so nothing hands out a new task, then the chooser
//      (AiChooser) and the four tasks, then AiPickup, AiScore and AiDriver, each of which stops what it
//      was doing as it goes off (AiDriver, the only one that drives, commands its drivetrain to 0, 0).
//   4. Every motor set to 0, whoever started it.
//   5. Every RobotSpawner off. Its fall recovery switches a robot's intake off and on again, and an
//      intake switched on enables its score button.
// So every drivetrain is let go, by a stick that reads nothing or by the AI, and brakes through its own
// slew as on a released stick. It is never switched off: its wheel targets stay on the joints when it
// is, so the robot would carry on at whatever speed it had. (Commanding each one to 0, 0 here as well
// was tried and changed nothing: the Play session passed without it.) No loader feeds anyone after it.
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
    public enum Phase { Off, Autonomous, Pause, Running, Buzzed, Final }

    public const float FinalWithinSeconds = 5f;
    public const float RestSpeed = 0.1f;   // world units/s (1 unit = 0.1 m), so 1 cm/s
    public const float RestSpin = 0.2f;    // rad/s
    public const float RestWindow = 0.25f; // seconds each rest is judged over

    // The field's clock: the last one switched on. Null with none (a bare rig, edit mode).
    public static MatchClock Current { get; private set; }

    // Whether a loader may feed a robot now: not in the pause, and not from the buzzer on.
    public static bool LoadsOpen => Current == null || Current.State == Phase.Off || Current.State == Phase.Autonomous ||
                                    Current.State == Phase.Running;

    public Phase State { get; private set; }
    // Seconds left in this period: the autonomous period, the pause or the driver period.
    public float PhaseRemaining { get; private set; }
    // This match's driver-controlled period, in seconds.
    public float DriverSeconds { get; private set; }
    public float BuzzedAt { get; private set; } = -1f;   // Time.time at the buzzer
    public float FinalAt { get; private set; } = -1f;
    public bool EndedAtRest { get; private set; }       // the final came because everything stopped, not on time

    // A timed match is on and the buzzer is still to come.
    public bool Counting => State == Phase.Autonomous || State == Phase.Pause || State == Phase.Running;

    // This match is Skills (StartSkills), not a match (StartMatch). False with none on.
    public bool Skills { get; private set; }

    // This match's match loads, each alliance's pins and cups left (MatchLoadSupply): full as it starts. Null with no
    // match on, which is free driving and has no limit.
    public MatchLoadSupply Supply { get; private set; }

    // Seconds to the buzzer, the pause included: what the AI weighs a trip against.
    public float Remaining => State == Phase.Autonomous ? PhaseRemaining + MatchTimerSettings.PauseSeconds + DriverSeconds
                            : State == Phase.Pause ? PhaseRemaining + DriverSeconds
                            : State == Phase.Running ? PhaseRemaining : 0f;

    private MatchScoreboard board;
    private Component[] watched = new Component[0];   // everything that must come to rest
    private Vector3[] wasAt = new Vector3[0];
    private Quaternion[] wasTurned = new Quaternion[0];
    private float lastRestLook;

    // What the pause switched off, to switch back on.
    private bool holding;
    private readonly List<InputAction> heldActions = new List<InputAction>();
    private readonly List<Behaviour> heldOff = new List<Behaviour>();
    private readonly List<AiChooser> heldChoosers = new List<AiChooser>();

    void OnEnable() => Current = this;

    void OnDisable()
    {
        if (Current == this) Current = null;
        // Left in the pause (Reset, Home): the robot controls live on an asset that outlives the field, so
        // they are given back. Whatever else it switched off goes with the field.
        if (holding) foreach (InputAction action in heldActions) action?.Enable();
        holding = false;
        heldActions.Clear();
        heldOff.Clear();
        heldChoosers.Clear();
    }

    void Start()
    {
        board = GetComponent<MatchScoreboard>();
        if (State != Phase.Off) return;
        if (GameModeSettings.Skills) StartSkills(GameModeSettings.SkillsSeconds);
        else if (MatchTimerSettings.On) StartMatch(MatchTimerSettings.AutonomousSeconds, MatchTimerSettings.DriverSeconds);
    }

    // A driver-controlled period of `seconds` from now, with no autonomous period before it.
    public void StartMatch(float seconds) => StartMatch(0f, seconds);

    // A match from now: `autonomousSeconds` of autonomous (none: straight to driver control), the pause, then
    // `driverSeconds` of driver control. On a clock that has not buzzed: a buzzed field stays stopped until
    // Reset reloads it. Starting one while one runs starts it again, the field given back if it was paused, and
    // every alliance's match loads full again.
    public void StartMatch(float autonomousSeconds, float driverSeconds) =>
        Begin(autonomousSeconds, driverSeconds, MatchLoadSupply.ForMatch(), skills: false);

    // Skills from now: `seconds` of driver control, with Skills' one pool of match loads. As StartMatch otherwise.
    public void StartSkills(float seconds) => Begin(0f, seconds, MatchLoadSupply.ForSkills(), skills: true);

    private void Begin(float autonomousSeconds, float driverSeconds, MatchLoadSupply supply, bool skills)
    {
        Hold(false);
        if (board == null) board = GetComponent<MatchScoreboard>();
        if (board != null) board.ClearBonus();
        Supply = supply;
        Skills = skills;
        DriverSeconds = Mathf.Max(0f, driverSeconds);
        bool autonomous = autonomousSeconds > 0f;
        State = autonomous ? Phase.Autonomous : Phase.Running;
        PhaseRemaining = autonomous ? autonomousSeconds : DriverSeconds;
    }

    void Update()
    {
        if (Counting)
        {
            PhaseRemaining -= Time.deltaTime;
            while (Counting && PhaseRemaining <= 0f) NextPeriod();
        }
        else if (State == Phase.Buzzed)
        {
            bool atRest = Time.time - lastRestLook >= RestWindow && Settled();
            if (atRest || Time.time - BuzzedAt >= FinalWithinSeconds) End(atRest);
        }
    }

    // The period after this one, its time less what this one ran over.
    private void NextPeriod()
    {
        switch (State)
        {
            case Phase.Autonomous:
                if (board != null) board.AwardAutonomous();
                State = Phase.Pause;
                PhaseRemaining += MatchTimerSettings.PauseSeconds;
                Hold(true);
                break;
            case Phase.Pause:
                State = Phase.Running;
                PhaseRemaining += DriverSeconds;
                Hold(false);
                break;
            default:
                PhaseRemaining = 0f;
                Buzz();
                break;
        }
    }

    // m:ss, rounded up, so the clock reads 1:45 at the start and 0:00 only at the buzzer.
    public static string Show(float seconds)
    {
        int whole = Mathf.CeilToInt(Mathf.Max(0f, seconds));
        return $"{whole / 60}:{whole % 60:00}";
    }

    // The pause: every robot held still (on), or given back what was switched off (off). See the top.
    private void Hold(bool on)
    {
        if (on == holding) return;
        holding = on;
        if (!on)
        {
            foreach (InputAction action in heldActions) action?.Enable();
            for (int i = heldOff.Count - 1; i >= 0; i--) if (heldOff[i] != null) heldOff[i].enabled = true;
            foreach (AiChooser chooser in heldChoosers) if (chooser != null && chooser.isActiveAndEnabled) chooser.Begin();
            heldActions.Clear();
            heldOff.Clear();
            heldChoosers.Clear();
            return;
        }

        // The player's buttons, then the robot controls still on.
        foreach (ButtonRouter router in FindObjectsByType<ButtonRouter>()) SwitchOff(router);
        var controls = new HashSet<InputActionMap>();
        foreach (RobotMotorController drive in FindObjectsByType<RobotMotorController>())
        {
            AddMap(controls, drive.leftJoystickAction);
            AddMap(controls, drive.rightJoystickAction);
        }
        foreach (IntakePull intake in FindObjectsByType<IntakePull>()) AddMap(controls, intake.scoreAction);
        foreach (PneumaticActuator piston in FindObjectsByType<PneumaticActuator>()) AddMap(controls, piston.toggleAction);
        foreach (InputActionMap map in controls)
            foreach (InputAction action in map.actions)
                if (action.enabled)
                {
                    heldActions.Add(action);
                    action.Disable();
                }

        // The game's robots, each stopped where it is: nothing hands out a task, nothing plays, nothing picks up,
        // scores or drives.
        foreach (AiRobotSpawner spawner in FindObjectsByType<AiRobotSpawner>()) SwitchOff(spawner);
        foreach (AiChooser chooser in FindObjectsByType<AiChooser>())
        {
            if (chooser.State == AiChooser.Phase.Off) continue;
            heldChoosers.Add(chooser);
            chooser.Stop();
        }
        foreach (AiPickup pickup in FindObjectsByType<AiPickup>())
            if (pickup.State == AiPickup.PickupState.Approaching || pickup.State == AiPickup.PickupState.Closing) pickup.Cancel();
        foreach (AiScore scorer in FindObjectsByType<AiScore>()) if (scorer.Busy) scorer.Cancel();
        foreach (AiDriver driver in FindObjectsByType<AiDriver>()) driver.Stop();

        foreach (MotorActuator motor in FindObjectsByType<MotorActuator>()) motor.SetInput(0f);
        foreach (RobotSpawner spawner in FindObjectsByType<RobotSpawner>()) SwitchOff(spawner);
    }

    private void SwitchOff(Behaviour behaviour)
    {
        if (behaviour == null || !behaviour.enabled) return;
        heldOff.Add(behaviour);
        behaviour.enabled = false;
    }

    private void Buzz()
    {
        State = Phase.Buzzed;
        BuzzedAt = Time.time;

        ButtonRouter[] routers = FindObjectsByType<ButtonRouter>();
        RobotMotorController[] drives = FindObjectsByType<RobotMotorController>();

        // 1. The player's buttons.
        var controls = new HashSet<InputActionMap>();
        foreach (ButtonRouter router in routers)
        {
            if (router.buttonActions != null) foreach (InputActionReference r in router.buttonActions) AddMap(controls, r);
            router.enabled = false;
        }

        // 2. Every robot control, at the map.
        foreach (RobotMotorController drive in drives)
        {
            AddMap(controls, drive.leftJoystickAction);
            AddMap(controls, drive.rightJoystickAction);
        }
        foreach (IntakePull intake in FindObjectsByType<IntakePull>()) AddMap(controls, intake.scoreAction);
        foreach (PneumaticActuator piston in FindObjectsByType<PneumaticActuator>()) AddMap(controls, piston.toggleAction);
        foreach (InputActionMap map in controls) map.Disable();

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

    private static void AddMap(HashSet<InputActionMap> maps, InputActionReference reference)
    {
        InputActionMap map = reference != null && reference.action != null ? reference.action.actionMap : null;
        if (map != null) maps.Add(map);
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
