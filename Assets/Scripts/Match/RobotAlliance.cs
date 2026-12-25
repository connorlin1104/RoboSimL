using System.Collections.Generic;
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
        // Its name plate, in the alliance's colour (Play only: RobotNamePlate).
        RobotNamePlate.For(robot, alliance);
    }

    // The alliance of the robot that `part` (a collider, a link, the robot itself) belongs to.
    // None when it is no robot's, or its robot plays for nobody.
    public static Alliance Of(Component part)
    {
        RobotAlliance tag = part != null ? part.GetComponentInParent<RobotAlliance>(true) : null;
        return tag != null ? tag.alliance : Alliance.None;
    }

    // Every robot with any part inside a box, each once, whichever alliance it plays for. A part is
    // a collider: the Midfield rule (SC6) counts a robot with any part in the volume, and a Toggle
    // touched by any part is not set (SC4). Trigger volumes are not part of the robot's body (an
    // intake's sensing box), so they are left out.
    public static void InBox(Vector3 centre, Vector3 halfExtents, Quaternion rotation, List<RobotAlliance> into)
    {
        into.Clear();
        int found;
        // A full array may have dropped colliders (654V_v3 alone has 221), so grow it and ask again.
        while ((found = Physics.OverlapBoxNonAlloc(centre, halfExtents, hits, rotation, ~0, QueryTriggerInteraction.Ignore)) == hits.Length)
            hits = new Collider[hits.Length * 2];
        for (int i = 0; i < found; i++)
        {
            RobotAlliance robot = hits[i].GetComponentInParent<RobotAlliance>(true);
            if (robot != null && !into.Contains(robot)) into.Add(robot);
        }
    }

    private static Collider[] hits = new Collider[256];
}
