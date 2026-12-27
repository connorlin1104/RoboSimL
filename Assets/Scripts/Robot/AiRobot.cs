using UnityEngine;

// Marks a robot the GAME drives, and is the one place a player-ready robot prefab becomes one.
//
// WHY. Every robot prefab comes wired to the shared RobotControls.inputactions asset: the drive
// sticks on RobotMotorController, the 12 buttons on ButtonRouter, the score button on IntakePull,
// the toggle on PneumaticActuator. Those are references to ONE set of actions, not a set per robot,
// so a second robot dropped on the field reads the same left stick the player is pushing and drives
// off alongside them. Switching its input off afterwards is worse: three of those components
// Disable() their action in OnDisable, and it is the player's action too — the AI robot goes quiet
// and takes the player's controls with it.
//
// So the cut has to happen BEFORE the robot ever wakes. Spawn instantiates it under an inactive
// parent, where no Awake or OnEnable can run, MakeAi removes every route from the controls into it,
// and only then is it let out. From there the only way to move it is the way a player's input
// arrives, called from code: RobotMotorController.SetManualInput and the actuators
// (MotorActuator.SetInput, PneumaticActuator.Extend/Retract, IntakePull.ScoreDrop).
//
// AiInputIsolationValidation holds MakeAi to "no input reference left anywhere on the robot" by
// reflection, so a FIFTH component that grows an InputActionReference fails there instead of
// quietly handing the AI robot back to the player.
public class AiRobot : MonoBehaviour
{
    // What every robot prefab is tagged, on the wrapper and on each articulation link, and what
    // RobotChaseCamera and MatchLoaderController look for when they want THE robot.
    public const string PlayerTag = "Player";

    // Instantiates `prefab` as an AI robot at a world pose. The returned robot is awake, and was
    // never awake as anything else. It wears `lightBody` when given one that fits, else its own.
    public static GameObject Spawn(GameObject prefab, Vector3 position, Quaternion rotation, RobotLightBody lightBody = null)
    {
        if (prefab == null) return null;

        // Under an INACTIVE parent, so nothing on the robot wakes while it still points at the
        // player's controls (RobotStage builds its showcases the same way). The parent sits at the
        // origin, unrotated and unscaled, so the world pose passed in is exactly the local one and
        // letting the robot out below moves nothing.
        var staging = new GameObject("AiRobotStaging");
        staging.SetActive(false);

        GameObject robot = Instantiate(prefab, position, rotation, staging.transform);
        // Told apart from the player's own robot in the Hierarchy, which is the same prefab whenever
        // the player picked the model the AI drives.
        robot.name = prefab.name + " (AI)";
        MakeAi(robot);
        if (lightBody != null && !lightBody.PutOn(robot, out string why))
            Debug.LogWarning($"AiRobot: '{robot.name}' keeps its full body: {why}. Run Tools > RoboSim > AI > Build AI Robot Body.", lightBody);

        // Out to the scene root, where a plain Instantiate would have put it. THIS is the moment it
        // wakes: Awake and OnEnable run inside this call, on a robot that is already cut off.
        robot.transform.SetParent(null, true);
        Destroy(staging);
        return robot;
    }

    // Cuts `robot` off from the player's controls and marks it as AI. Must run before the robot's
    // first OnEnable — see the header. Separate from Spawn so an edit-mode validator, where nothing
    // wakes at all, can run the real cut on an instance of its own.
    public static void MakeAi(GameObject robot)
    {
        if (robot == null) return;

        // The router goes entirely. Its whole job is turning the player's buttons into actuator
        // calls, and with nothing held it still writes its sum — zero — to every mapped motor on any
        // frame the motor is doing something else, which would stop an AI-run intake a frame after
        // the AI started it. Immediate, not Destroy: a deferred destroy leaves it in place when the
        // robot wakes later this same frame, and one OnEnable is all it takes to subscribe.
        foreach (ButtonRouter router in robot.GetComponentsInChildren<ButtonRouter>(true))
            DestroyImmediate(router);

        foreach (RobotMotorController motor in robot.GetComponentsInChildren<RobotMotorController>(true))
        {
            motor.leftJoystickAction = null;
            motor.rightJoystickAction = null;
            // Under command from the first step: centred, which is the brake. Also what tells the
            // controller its missing stick actions are deliberate.
            motor.SetManualInput(0f, 0f);
        }

        foreach (IntakePull intake in robot.GetComponentsInChildren<IntakePull>(true))
            intake.scoreAction = null;

        foreach (PneumaticActuator pneumatic in robot.GetComponentsInChildren<PneumaticActuator>(true))
            pneumatic.toggleAction = null;

        // "The robot" means the player's to everything that finds one by tag. Left tagged, the AI
        // robot is a coin-toss away from being the one the follow camera chases, and would trip the
        // match loaders by parking on their tape.
        foreach (Transform t in robot.GetComponentsInChildren<Transform>(true))
            if (t.CompareTag(PlayerTag)) t.gameObject.tag = "Untagged";

        if (robot.GetComponent<AiRobot>() == null) robot.AddComponent<AiRobot>();

        // And what the game drives it WITH. Idle until told to go somewhere, and while idle it
        // leaves the drivetrain alone (see AiDriver).
        if (robot.GetComponent<AiDriver>() == null) robot.AddComponent<AiDriver>();

        // And the things it can be told to DO once it can get about. Each is idle until asked.
        if (robot.GetComponent<AiPickup>() == null) robot.AddComponent<AiPickup>();
        if (robot.GetComponent<AiScore>() == null) robot.AddComponent<AiScore>();
        // And what decides which of those to do: off until Begin.
        if (robot.GetComponent<AiGoalTask>() == null) robot.AddComponent<AiGoalTask>();
        if (robot.GetComponent<AiToggleTask>() == null) robot.AddComponent<AiToggleTask>();
        if (robot.GetComponent<AiLoadTask>() == null) robot.AddComponent<AiLoadTask>();
        if (robot.GetComponent<AiBlockTask>() == null) robot.AddComponent<AiBlockTask>();
        // And what chooses between them for a whole match: off until Begin.
        if (robot.GetComponent<AiChooser>() == null) robot.AddComponent<AiChooser>();
    }
}
