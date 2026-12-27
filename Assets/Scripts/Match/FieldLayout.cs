using System.Collections.Generic;
using UnityEngine;

// Where the scoring places are: the Midfield, and the four Quadrants with their goals and Toggles.
//
// The manual's definitions (v2.1, glossary):
//   - Midfield: "an infinitely tall three-dimensional volume bounded by the inner edges of the
//     white tape line square" in the middle of the field. The square is turned 45 degrees.
//   - Quadrant: "one of four triangular areas of the Field. Each Quadrant contains two Goals and
//     one Toggle." The triangles lie between the field's two diagonals.
//
// Built from the scene, once per field:
//   - The field centre is the middle of the perimeter walls (RobotSpawner.TryGetFieldInterior).
//   - A goal is placed by its stackAnchor and a Toggle by its axle, the hinge anchor. Their own
//     transforms sit at the field FBX's origin, like every part of the field.
//   - The goal inside the Midfield is the Midfield goal. Every other goal and every Toggle belongs
//     to the triangle it stands in.
//
// The Midfield's size is a constant, measured from the tape mesh in the editor: field meshes cannot
// be read on a phone. MatchValidation measures it again from the mesh, so a new field FBX that
// moves the tape fails there.
//
// What it reads while a match runs: each quadrant's Toggle colour (ToggleReading) and the robots
// in the Midfield (RobotAlliance.InBox), the two things that decide who owns yellow.
public sealed class FieldLayout
{
    // The Midfield's inner tape edge, measured square to the edge from the field centre (world
    // units; 1 unit = 100 mm). Measured 11-30 off the white tape mesh: inner edge 4.134, outer 4.324.
    public const float MidfieldInnerHalfWidth = 4.134f;

    public sealed class Quadrant
    {
        public string Name;        // as the field scene names its parts: North is -Z, East -X
        public Vector2 Direction;  // world XZ, from the field centre out through this triangle
        public RollerSnap Toggle;  // null when there is none (LiteScene's south has no Toggle)
        public readonly List<GoalStack> Goals = new List<GoalStack>();
        // Whose alliance goal stands in this triangle (MatchRules.AllianceGoalOf), None if no goal here is one.
        // The full field has one in each: red in two, blue in two. Skills owns the quadrant's yellow by it.
        public Alliance AllianceGoal;

        // SC5a: the yellow in this quadrant's goals belongs to the colour its Toggle is set to.
        // Yellow (nobody) when the Toggle is not set, or there is none. The Toggle stands on the
        // far wall of its triangle, so the field lies back along Direction from it.
        public FieldColour ToggleColour => ToggleReading.SetTo(Toggle, -Direction);
    }

    public Vector2 Centre { get; }                 // world XZ
    public GoalStack MidfieldGoal { get; private set; }
    public IReadOnlyList<Quadrant> Quadrants => quadrants;

    private readonly Quadrant[] quadrants =
    {
        new Quadrant { Name = "North", Direction = new Vector2(0f, -1f) },
        new Quadrant { Name = "East", Direction = new Vector2(-1f, 0f) },
        new Quadrant { Name = "South", Direction = new Vector2(0f, 1f) },
        new Quadrant { Name = "West", Direction = new Vector2(1f, 0f) },
    };

    private FieldLayout(Vector2 centre) => Centre = centre;

    // False when the scene has no perimeter walls to find the centre from.
    public static bool TryBuild(out FieldLayout layout)
    {
        layout = null;
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return false;
        layout = new FieldLayout(new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f));

        foreach (RollerSnap toggle in Object.FindObjectsByType<RollerSnap>(FindObjectsInactive.Exclude))
            layout.QuadrantAt(AxleOf(toggle)).Toggle = toggle;
        foreach (GoalStack goal in Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude))
        {
            Vector3 at = PositionOf(goal);
            if (layout.InMidfield(at)) { layout.MidfieldGoal = goal; continue; }
            Quadrant q = layout.QuadrantAt(at);
            q.Goals.Add(goal);
            Alliance allianceGoal = MatchRules.AllianceGoalOf(goal.name);
            if (allianceGoal != Alliance.None) q.AllianceGoal = allianceGoal;
        }
        return true;
    }

    // Inside the Midfield's inner tape edge, at any height. Turned 45 degrees, the square is
    // |dx| + |dz| <= its half-width * sqrt 2.
    public bool InMidfield(Vector3 world)
        => Mathf.Abs(world.x - Centre.x) + Mathf.Abs(world.z - Centre.y) <= MidfieldInnerHalfWidth * Mathf.Sqrt(2f);

    // SC6: how many robots of each alliance are in the Midfield, any part of them inside it. The
    // volume is infinitely tall; this box reaches MidfieldHalfHeight above and below the floor.
    public void RobotsInMidfield(out int red, out int blue)
    {
        RobotsInMidfield(Robots);
        red = blue = 0;
        foreach (RobotAlliance robot in Robots)
        {
            if (robot.Alliance == Alliance.Red) red++;
            else if (robot.Alliance == Alliance.Blue) blue++;
        }
    }

    // ...and which they are, each once.
    public void RobotsInMidfield(List<RobotAlliance> into)
    {
        var half = new Vector3(MidfieldInnerHalfWidth, MidfieldHalfHeight, MidfieldInnerHalfWidth);
        RobotAlliance.InBox(new Vector3(Centre.x, 0f, Centre.y), half, Quaternion.Euler(0f, 45f, 0f), into);
    }

    private const float MidfieldHalfHeight = 1000f;
    private static readonly List<RobotAlliance> Robots = new List<RobotAlliance>();

    // The triangle a point stands in: the one whose direction it lies furthest along. Points on a
    // diagonal go to either side; nothing on the field stands there.
    public Quadrant QuadrantAt(Vector3 world)
    {
        var offset = new Vector2(world.x - Centre.x, world.z - Centre.y);
        Quadrant best = quadrants[0];
        foreach (Quadrant q in quadrants)
            if (Vector2.Dot(offset, q.Direction) > Vector2.Dot(offset, best.Direction)) best = q;
        return best;
    }

    // Who owns the yellow on `goal` now: for the Midfield goal the alliance with more robots in the
    // Midfield (SC6), for any other the colour its quadrant's Toggle is set to (SC5a). The same two
    // rules MatchScoreboard.Look applies to every goal at once, for one goal (the AI's goal task).
    public Alliance YellowOwner(GoalStack goal)
    {
        if (goal == MidfieldGoal)
        {
            RobotsInMidfield(out int red, out int blue);
            return MatchRules.MidfieldOwner(red, blue);
        }
        return MatchRules.OwnerOf(QuadrantAt(PositionOf(goal)).ToggleColour);
    }

    public static Vector3 PositionOf(GoalStack goal)
        => goal.stackAnchor != null ? goal.stackAnchor.position : goal.transform.position;

    public static Vector3 AxleOf(RollerSnap toggle)
    {
        HingeJoint hinge = toggle.GetComponent<HingeJoint>();
        return hinge != null ? toggle.transform.TransformPoint(hinge.anchor) : toggle.transform.position;
    }
}
