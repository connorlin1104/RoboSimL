using UnityEngine;

// Which alliance a robot plays for.
//
// Added to a robot's root when it is put on the field, never authored into a robot prefab, so the
// prefabs and their bundle layout hashes stay as they are:
//   - the player's robot is red, by RobotSpawner (its spawn is on the red side, +X);
//   - an AI robot gets its AiRobotSpawner's alliance, blue unless set otherwise.
// A robot without one plays for nobody, and scores nothing.
public class RobotAlliance : MonoBehaviour
{
    [Tooltip("Set when the robot is put on the field. Shown so it can be read in Play mode.")]
    [SerializeField] private Alliance alliance;

    public Alliance Alliance => alliance;

    public static void Set(GameObject robot, Alliance alliance)
    {
        if (robot == null) return;
        RobotAlliance tag = robot.GetComponent<RobotAlliance>();
        if (tag == null) tag = robot.AddComponent<RobotAlliance>();
        tag.alliance = alliance;
    }

    // The alliance of the robot that `part` (a collider, a link, the robot itself) belongs to.
    // None when it is no robot's, or its robot plays for nobody.
    public static Alliance Of(Component part)
    {
        RobotAlliance tag = part != null ? part.GetComponentInParent<RobotAlliance>(true) : null;
        return tag != null ? tag.alliance : Alliance.None;
    }
}
