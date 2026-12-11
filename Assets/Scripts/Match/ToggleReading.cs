using System.Collections.Generic;
using UnityEngine;
using Look = PieceHalves.Look;

// What colour a Toggle is set to (game manual v2.1, SC4), read off the field.
//
// A Toggle is a three-faced prism on top of the wall, turning on an axle that runs along it. When it
// sits on one of its stops, one face lies flat on its mounts and looks out over the wall. The other
// two look into the field, one 60 degrees up and one 60 degrees down. The colour it is SET to is the
// face looking up into the field: that is the face the manual's figures show (SC5-1, T-1). On the
// authored field that face is yellow on all four Toggles, the neutral start.
//
// SC4: a Toggle is set only when
//   (a) it is fully seated, at rest on a face (RollerSnap.Seated), and
//   (b) no robot is touching it.
// Otherwise it counts as yellow, and owns nothing.
//
// Faces are found by their material, as pin halves are (PieceHalves), and placed by their renderer
// bounds: a phone cannot read the field meshes, but it can read bounds.
public static class ToggleReading
{
    // How far above level the face that counts looks, when the Toggle sits on a stop.
    public const float ShowingFaceElevationDeg = 60f;

    // A robot collider this close to a Toggle panel touches it. PhysX makes a contact once two
    // shapes are within the sum of their contact offsets, 0.01 each by default.
    public const float TouchSkin = 0.02f;

    private static readonly List<MeshRenderer> Faces = new List<MeshRenderer>();
    private static readonly List<BoxCollider> Panels = new List<BoxCollider>();
    private static readonly List<RobotAlliance> Robots = new List<RobotAlliance>();

    // The colour the Toggle is set to: the face looking up into the field, when the Toggle is
    // seated and no robot touches it; yellow otherwise, or when there is no Toggle.
    // `inward` is world XZ, level, from the Toggle toward the field.
    public static FieldColour SetTo(RollerSnap toggle, Vector2 inward)
        => toggle != null && toggle.Seated && !TouchedByRobot(toggle) ? Showing(toggle, inward) : FieldColour.Yellow;

    // The face looking up into the field, seated or not: the one whose centre lies most nearly that
    // way from the axle. On a stop it lies right along it and the other two lie 120 degrees away.
    public static FieldColour Showing(RollerSnap toggle, Vector2 inward) => Facing(toggle, inward, ShowingFaceElevationDeg);

    // The face looking DOWN into the field, 60 degrees below level: the one a turn that takes the top
    // away from the field brings up next (the AI's Toggle task strikes it that way).
    public static FieldColour LookingDown(RollerSnap toggle, Vector2 inward) => Facing(toggle, inward, -ShowingFaceElevationDeg);

    // The face looking `elevationDeg` above level toward the field (below level if negative). The face
    // looking out over the wall is Facing(toggle, -inward, 0).
    public static FieldColour Facing(RollerSnap toggle, Vector2 inward, float elevationDeg)
    {
        Vector3 axle = FieldLayout.AxleOf(toggle);
        float up = elevationDeg * Mathf.Deg2Rad;
        Vector3 looks = new Vector3(inward.x, 0f, inward.y).normalized * Mathf.Cos(up) + Vector3.up * Mathf.Sin(up);

        toggle.GetComponentsInChildren(false, Faces);
        FieldColour showing = FieldColour.Yellow;
        float best = float.NegativeInfinity;
        foreach (MeshRenderer face in Faces)
        {
            Look look = PieceHalves.Classify(face.sharedMaterial);
            if (!PieceHalves.IsColour(look)) continue;
            float along = Vector3.Dot((face.bounds.center - axle).normalized, looks);
            if (along > best) { best = along; showing = PieceHalves.ColourOf(look); }
        }
        return showing;
    }

    // Any part of any robot within TouchSkin of the Toggle's panels.
    public static bool TouchedByRobot(RollerSnap toggle)
    {
        toggle.GetComponentsInChildren(false, Panels);
        foreach (BoxCollider panel in Panels)
        {
            if (panel.isTrigger) continue;
            Transform t = panel.transform;
            Vector3 half = Vector3.Scale(panel.size * 0.5f, t.lossyScale);
            half = new Vector3(Mathf.Abs(half.x), Mathf.Abs(half.y), Mathf.Abs(half.z)) + Vector3.one * TouchSkin;
            RobotAlliance.InBox(t.TransformPoint(panel.center), half, t.rotation, Robots);
            if (Robots.Count > 0) return true;
        }
        return false;
    }
}
