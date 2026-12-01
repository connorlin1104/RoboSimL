using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;

// Layout: FieldLayout on both field scenes.
//   - Each quadrant's Toggle and goals, against the names the field CAD gave them: RollerNorth,
//     GoalBlueNorth and GoalNeutralNorth stand in one triangle, and so on round the field. The goal
//     in the Midfield is GoalNeutralCentral. LiteScene keeps one of each, so its south quadrant has
//     a goal (GoalRedSouth) and no Toggle.
//   - The Midfield's size, measured again off the white tape mesh (the editor can read it; a phone
//     cannot, which is why FieldLayout carries it as a constant). Then points just inside and just
//     outside that tape, square to an edge and at a corner, must land on the right side.
public static partial class MatchValidation
{
    private static void Layout(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nLayout (each quadrant's Toggle and goals):");
        LayoutOf(checks, table, RoboSimPaths.MainScene, new[]
        {
            "North: RollerNorth; GoalBlueNorth, GoalNeutralNorth",
            "East: RollerEast; GoalBlueEast, GoalNeutralEast",
            "South: RollerSouth; GoalNeutralSouth, GoalRedSouth",
            "West: RollerWest; GoalNeutralWest, GoalRedWest",
        });
        LayoutOf(checks, table, RoboSimPaths.LiteScene, new[]
        {
            "North: RollerNorth; GoalNeutralNorth",
            "East: no Toggle; no goals",
            "South: no Toggle; GoalRedSouth",
            "West: no Toggle; no goals",
        });
    }

    private static void LayoutOf(ValidationUtil.Checks checks, StringBuilder table, string scene, string[] expected)
    {
        EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
        Physics.SyncTransforms();
        string sceneName = System.IO.Path.GetFileNameWithoutExtension(scene);
        bool built = FieldLayout.TryBuild(out FieldLayout layout);
        checks.That(built, $"{sceneName}: FieldLayout could not find the perimeter walls to centre itself on.");
        if (!built) return;

        string midfield = layout.MidfieldGoal != null ? layout.MidfieldGoal.name : "none";
        table.Append($"\n  {sceneName}: centre ({layout.Centre.x:F3}, {layout.Centre.y:F3}); Midfield goal {midfield}");
        checks.That(midfield == "GoalNeutralCentral", $"{sceneName}: the Midfield goal should be GoalNeutralCentral, got {midfield}.");

        for (int i = 0; i < expected.Length; i++)
        {
            FieldLayout.Quadrant q = layout.Quadrants[i];
            string toggle = q.Toggle == null ? "no Toggle"
                : q.Toggle.transform.parent != null ? q.Toggle.transform.parent.name : q.Toggle.name;
            string goalNames = q.Goals.Count == 0 ? "no goals" : string.Join(", ", q.Goals.Select(g => g.name).OrderBy(n => n));
            string got = $"{q.Name}: {toggle}; {goalNames}";
            table.Append($"\n    {got}");
            checks.That(got == expected[i], $"{sceneName}: quadrant reads '{got}', the field's names say '{expected[i]}'.");
        }

        Midfield(checks, table, sceneName, layout);
    }

    // The inner edge of the tape square, in the square's own measure: turned 45 degrees about the
    // field centre, the square is |u| <= a, |w| <= a. No tape lies inside it, so `a` is the smallest
    // max(|u|, |w|) over the tape's vertices — and the four corners of a square around the centre
    // must all sit at it, or it is some other line.
    private static void Midfield(ValidationUtil.Checks checks, StringBuilder table, string sceneName, FieldLayout layout)
    {
        GameObject decals = GameObject.Find(RebuildFieldBounds.StaticObjectsName);
        MeshFilter[] tapes = decals == null ? new MeshFilter[0] : decals.GetComponentsInChildren<MeshRenderer>(true)
            .Where(r => r.sharedMaterial != null && r.sharedMaterial.name.Contains("Opaque255255255") && r.bounds.size.y < 0.05f)
            .Select(r => r.TryGetComponent(out MeshFilter f) && f.sharedMesh != null ? f : null)
            .Where(f => f != null).ToArray();
        checks.That(tapes.Length == 1, $"{sceneName}: expected one white tape sheet under {RebuildFieldBounds.StaticObjectsName}, found {tapes.Length}.");
        if (tapes.Length != 1) return;

        float s = 1f / Mathf.Sqrt(2f);
        var square = new List<Vector2>();
        foreach (Vector3 v in tapes[0].sharedMesh.vertices)
        {
            Vector3 w = tapes[0].transform.TransformPoint(v);
            float dx = w.x - layout.Centre.x, dz = w.z - layout.Centre.y;
            square.Add(new Vector2((dx + dz) * s, (dx - dz) * s));
        }
        float inner = square.Min(p => Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y)));
        int corners = square.Where(p => Mathf.Abs(Mathf.Abs(p.x) - inner) < 0.005f && Mathf.Abs(Mathf.Abs(p.y) - inner) < 0.005f)
            .Select(p => (p.x > 0, p.y > 0)).Distinct().Count();
        table.Append($"\n    Midfield: tape's inner edge {inner:F3} from the centre (FieldLayout uses {FieldLayout.MidfieldInnerHalfWidth:F3}), {corners} of 4 corners");
        checks.That(corners == 4, $"{sceneName}: the tape nearest the centre ({inner:F3}) is not the four corners of a square round it ({corners} found).");
        checks.That(Mathf.Abs(inner - FieldLayout.MidfieldInnerHalfWidth) < 0.005f,
            $"{sceneName}: the Midfield tape's inner edge is {inner:F3} from the centre, but FieldLayout.MidfieldInnerHalfWidth is {FieldLayout.MidfieldInnerHalfWidth:F3}.");

        // Square to an edge (along a diagonal of the field) and at a corner (along an axis), 0.02
        // inside and 0.02 outside the measured tape, and high above it: the volume is infinitely tall.
        var floor = new Vector3(layout.Centre.x, 0.72f, layout.Centre.y);
        foreach (float side in new[] { -0.02f, 0.02f })
        {
            float edge = inner + side;
            bool inside = side < 0f;
            Vector3 toEdge = floor + new Vector3(edge * s, 0f, edge * s);
            Vector3 toCorner = floor + new Vector3(0f, 30f, -edge * Mathf.Sqrt(2f));
            checks.That(layout.InMidfield(toEdge) == inside,
                $"{sceneName}: a point {Mathf.Abs(side)} {(inside ? "inside" : "outside")} the Midfield tape, square to its edge, reads as {(inside ? "out" : "in")}.");
            checks.That(layout.InMidfield(toCorner) == inside,
                $"{sceneName}: a point {Mathf.Abs(side)} {(inside ? "inside" : "outside")} the Midfield tape's corner, 30 units up, reads as {(inside ? "out" : "in")}.");
        }
    }
}
