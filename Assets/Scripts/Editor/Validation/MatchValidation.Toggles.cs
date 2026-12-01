using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;

// Toggles and the Midfield: what the scoring reads off the field besides the goal stacks.
//   - Each Toggle's colour, both fields. It is turned onto each of its three stops about its axle,
//     and the colour read must be the face looking 60 degrees up into the field. That face is found
//     here by its angle above level, on the side facing the field centre. The three stops must show
//     three different colours, and the authored field shows yellow on every Toggle (the manual's
//     neutral start).
//   - Set or not (SC4), on each Toggle of the full field, with the physics stepped by hand:
//       - set where it was authored, and once it has settled on its stop;
//       - set to the new colour one stop on;
//       - not set while turning, nor 30 degrees off a stop; set 4 degrees off (inside the hook);
//       - not set with a robot resting on it; set with the robot lifted clear, or a piece (no
//         robot) resting on it.
//   - Robots in the Midfield (SC6), full field, with boxes tagged as robots standing in for them:
//       - just inside and just outside the tape, square to an edge, and at a corner 30 units up;
//       - a robot made of two colliders counts once, and untagged things (pieces, the goal) never;
//       - every robot counts when there are more colliders than the overlap query's first array holds.
public static partial class MatchValidation
{
    private static void Toggles(ValidationUtil.Checks checks, StringBuilder table)
    {
        table.Append("\nToggles (the colour shown on each stop: as authored > one stop on > two stops on):");
        ToggleColours(checks, table, RoboSimPaths.LiteScene);
        FieldLayout layout = ToggleColours(checks, table, RoboSimPaths.MainScene);
        if (layout == null) return;
        Physics.simulationMode = SimulationMode.Script;
        ToggleSet(checks, table, layout);
        MidfieldRobots(checks, table, layout);
    }

    // ---- Colour on each stop -------------------------------------------------------------------

    private static FieldLayout ToggleColours(ValidationUtil.Checks checks, StringBuilder table, string scene)
    {
        EditorSceneManager.OpenScene(scene, OpenSceneMode.Single);
        Physics.SyncTransforms();
        string sceneName = System.IO.Path.GetFileNameWithoutExtension(scene);
        bool built = FieldLayout.TryBuild(out FieldLayout layout);
        checks.That(built, $"{sceneName}: FieldLayout could not find the perimeter walls.");
        if (!built) return null;

        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            if (q.Toggle == null) continue;
            RollerSnap toggle = q.Toggle;
            string name = $"{sceneName} {q.Name} Toggle";

            Collider[] colliders = toggle.GetComponentsInChildren<Collider>(true);
            checks.That(colliders.Length > 0 && colliders.All(c => c is BoxCollider && !c.isTrigger),
                $"{name}: its colliders must all be solid boxes, the shape ToggleReading's touch test covers " +
                $"(found {string.Join(", ", colliders.Select(c => c.GetType().Name + (c.isTrigger ? " trigger" : "")))}).");

            MeshRenderer[] faces = toggle.GetComponentsInChildren<MeshRenderer>()
                .Where(r => PieceHalves.IsColour(PieceHalves.Classify(r.sharedMaterial))).ToArray();
            string colours = string.Join(", ", faces.Select(ColourOfFace).OrderBy(c => c));
            checks.That(colours == "Yellow, Red, Blue", $"{name}: expected one yellow, one red and one blue face, found {colours}.");

            HingeJoint hinge = toggle.GetComponent<HingeJoint>();
            Vector3 axle = FieldLayout.AxleOf(toggle);
            Vector3 axis = (toggle.transform.rotation * hinge.axis).normalized;
            // Into the field, measured from the field centre (not from the quadrant FieldLayout put it in).
            Vector3 inward = Vector3.ProjectOnPlane(new Vector3(layout.Centre.x - axle.x, 0f, layout.Centre.y - axle.z), axis).normalized;

            Transform t = toggle.transform;
            Vector3 position = t.position;
            Quaternion rotation = t.rotation;
            var seen = new List<FieldColour>();
            for (int stop = 0; stop < 3; stop++)
            {
                t.SetPositionAndRotation(position, rotation);
                t.RotateAround(axle, axis, stop * RollerSnap.FaceSpacingDeg);
                float[] elevations = faces.Select(f => ElevationDeg(f.bounds.center - axle, inward)).ToArray();
                MeshRenderer[] lookingUp = faces.Where((f, i) => Mathf.Abs(elevations[i] - LooksUpDeg) < 5f).ToArray();
                FieldColour read = q.ToggleColour;
                seen.Add(read);
                checks.That(lookingUp.Length == 1, $"{name}, {stop} stops on: expected one face looking 60 (+-5) degrees up " +
                    $"into the field, found {lookingUp.Length} (faces at {string.Join(", ", elevations.Select(e => e.ToString("F1")))} degrees).");
                if (lookingUp.Length == 1)
                    checks.That(read == ColourOfFace(lookingUp[0]),
                        $"{name}, {stop} stops on: reads {read}, but the face looking up into the field is {ColourOfFace(lookingUp[0])}.");
            }
            t.SetPositionAndRotation(position, rotation);
            table.Append($"\n  {name}: {string.Join(" > ", seen)}");
            checks.That(seen[0] == FieldColour.Yellow, $"{name}: reads {seen[0]} as authored; the manual's field starts with every Toggle neutral (yellow).");
            checks.That(seen.Distinct().Count() == 3, $"{name}: its three stops read {string.Join(", ", seen)}; they must be its three colours.");
        }
        return layout;
    }

    // The face that counts, from the manual's figures: the one looking up into the field. Written out
    // here, not taken from ToggleReading, so a wrong constant there cannot pass its own test.
    private const float LooksUpDeg = 60f;

    private static FieldColour ColourOfFace(MeshRenderer face) => PieceHalves.ColourOf(PieceHalves.Classify(face.sharedMaterial));

    // Degrees above level, on the field's side of the axle.
    private static float ElevationDeg(Vector3 fromAxle, Vector3 inward)
        => Mathf.Atan2(fromAxle.y, Vector3.Dot(fromAxle, inward)) * Mathf.Rad2Deg;

    // ---- Set or not ----------------------------------------------------------------------------

    private const float TurningRadPerSec = 0.3f;   // just over RollerSnap.SeatedSpinRadPerSec (0.2)...
    private const float CreepRadPerSec = 0.1f;     // ...and just under it
    private const float OffStopDeg = 30f;          // well outside the hook's 8-degree window...
    private const float NearStopDeg = 4f;          // ...and inside it
    private const float RestingGap = 0.005f;       // a robot resting on a Toggle, inside ToggleReading.TouchSkin...
    private const float ClearGap = 0.1f;           // ...and lifted clear of it

    private static void ToggleSet(ValidationUtil.Checks checks, StringBuilder table, FieldLayout layout)
    {
        table.Append("\nToggle set or not (SC4), full field:");
        FieldLayout.Quadrant[] quadrants = layout.Quadrants.Where(q => q.Toggle != null).ToArray();
        RollerSnap[] toggles = quadrants.Select(q => q.Toggle).ToArray();

        foreach (FieldLayout.Quadrant q in quadrants)
            checks.That(q.Toggle.Seated && q.ToggleColour == FieldColour.Yellow,
                $"{q.Name} Toggle: as authored it should be seated and set to yellow (seated {q.Toggle.Seated}, set to {q.ToggleColour}).");

        // PhysX gives a hinge an angle only once it has moved: nudge each one, then let the detent
        // put it back on its stop for a second.
        foreach (RollerSnap toggle in toggles) toggle.GetComponent<Rigidbody>().angularVelocity = AxisOf(toggle) * 0.5f;
        StepToggles(toggles, 2);
        StepToggles(toggles, 100);

        foreach (FieldLayout.Quadrant q in quadrants)
        {
            RollerSnap toggle = q.Toggle;
            Rigidbody rb = toggle.GetComponent<Rigidbody>();
            string name = $"{q.Name} Toggle";
            var row = new List<string>();
            void Expect(string what, bool seated, FieldColour colour)
            {
                bool gotSeated = toggle.Seated;
                FieldColour got = q.ToggleColour;
                row.Add($"{what}: {got}");
                checks.That(gotSeated == seated && got == colour,
                    $"{name}, {what}: expected {(seated ? "seated" : "not seated")} and set to {colour}, got {(gotSeated ? "seated" : "not seated")} and {got}.");
            }

            Expect("settled", true, FieldColour.Yellow);
            Turn(toggle, RollerSnap.FaceSpacingDeg);
            FieldColour next = ToggleReading.Showing(toggle, -q.Direction);
            checks.That(next != FieldColour.Yellow, $"{name}: one stop on it still shows yellow.");
            Expect("one stop on", true, next);

            rb.angularVelocity = AxisOf(toggle) * TurningRadPerSec;
            Expect($"turning {TurningRadPerSec} rad/s", false, FieldColour.Yellow);
            rb.angularVelocity = AxisOf(toggle) * CreepRadPerSec;
            Expect($"creeping {CreepRadPerSec} rad/s", true, next);
            rb.angularVelocity = Vector3.zero;

            Turn(toggle, OffStopDeg);
            Expect($"{OffStopDeg} deg off", false, FieldColour.Yellow);
            Turn(toggle, NearStopDeg - OffStopDeg);
            Expect($"{NearStopDeg} deg off", true, next);
            Turn(toggle, -NearStopDeg);

            Bounds body = toggle.GetComponentsInChildren<Collider>().Select(c => c.bounds)
                .Aggregate((a, b) => { a.Encapsulate(b); return a; });
            Vector3 Above(float gap) => new Vector3(body.center.x, body.max.y + gap + 0.5f, body.center.z);
            GameObject robot = StandIn("Stand-in robot", Alliance.Blue, Above(RestingGap), 2);
            Expect("robot resting on it", true, FieldColour.Yellow);
            checks.That(ToggleReading.TouchedByRobot(toggle), $"{name}: a robot resting {RestingGap} above it does not touch it.");
            robot.transform.position = Above(ClearGap);
            Physics.SyncTransforms();
            Expect("robot lifted clear", true, next);
            Object.DestroyImmediate(robot);
            GameObject piece = StandIn("Stand-in piece", null, Above(RestingGap), 1);
            Expect("piece resting on it", true, next);
            Object.DestroyImmediate(piece);
            Physics.SyncTransforms();

            table.Append($"\n  {name}: {string.Join("; ", row)}");
        }
    }

    internal static Vector3 AxisOf(RollerSnap toggle)
        => (toggle.transform.rotation * toggle.GetComponent<HingeJoint>().axis).normalized;

    private static void StepToggles(RollerSnap[] toggles, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            foreach (RollerSnap toggle in toggles) toggle.StepDetent(ValidationUtil.StepSeconds);
            Physics.Simulate(ValidationUtil.StepSeconds);
        }
    }

    // A teleport about the axle, then one step without the detent, so the hinge's angle follows.
    // About the axle, not the transform: the Toggles' transforms sit at the field FBX's origin.
    private static void Turn(RollerSnap toggle, float degrees)
    {
        toggle.transform.RotateAround(FieldLayout.AxleOf(toggle), AxisOf(toggle), degrees);
        Physics.SyncTransforms();
        Physics.Simulate(ValidationUtil.StepSeconds);
    }

    // A 1-unit box made of `parts` stacked colliders on child objects, as a robot's colliders sit on
    // its links. Tagged with an alliance, it is a robot; untagged (null), a piece or anything else.
    // parts -1: one collider, a trigger.
    private static GameObject StandIn(string name, Alliance? alliance, Vector3 centre, int parts, float size = 1f)
    {
        bool trigger = parts < 0;
        parts = Mathf.Abs(parts);
        var root = new GameObject(name);
        root.transform.position = centre;
        for (int i = 0; i < parts; i++)
        {
            var part = new GameObject($"{name} part {i}");
            part.transform.SetParent(root.transform, false);
            var box = part.AddComponent<BoxCollider>();
            box.size = new Vector3(size, size / parts, size);
            box.center = new Vector3(0f, size * ((i + 0.5f) / parts - 0.5f), 0f);
            box.isTrigger = trigger;
        }
        if (alliance.HasValue) RobotAlliance.Set(root, alliance.Value);
        Physics.SyncTransforms();
        return root;
    }

    // ---- Robots in the Midfield ----------------------------------------------------------------

    private static void MidfieldRobots(ValidationUtil.Checks checks, StringBuilder table, FieldLayout layout)
    {
        table.Append("\nRobots in the Midfield (SC6), full field, 1-unit boxes standing in for robots:");
        float h = FieldLayout.MidfieldInnerHalfWidth;
        float root2 = Mathf.Sqrt(2f);
        var floor = new Vector3(layout.Centre.x, 0.72f + 0.5f, layout.Centre.y);

        CountMidfield(checks, table, layout, "bare field (its goal and pieces are no robot's)", 0, 0);
        foreach (float side in new[] { -0.02f, 0.02f })
        {
            bool inside = side < 0f;
            string where = inside ? "0.02 inside" : "0.02 outside";
            // Out along a field diagonal, square to the tape's edge: the box's nearest corner sits at
            // (c - 0.5, c - 0.5), which is h + side from the centre measured square to the edge.
            float c = ((h + side) * root2 + 1f) / 2f;
            CountMidfield(checks, table, layout, $"red robot's corner {where} the tape's edge", inside ? 1 : 0, 0,
                (Alliance.Red, floor + new Vector3(c, 0f, c), 2));
            // Out along an axis, at the square's corner, 30 units up: the volume is infinitely tall.
            float d = h * root2 + side + 0.5f;
            CountMidfield(checks, table, layout, $"blue robot 30 up, its face {where} the tape's corner", 0, inside ? 1 : 0,
                (Alliance.Blue, floor + new Vector3(0f, 30f, -d), 2));
        }
        CountMidfield(checks, table, layout, "blue robot whose only part inside is a trigger (an intake's sensing box)", 0, 0,
            (Alliance.Blue, floor + new Vector3(2.5f, 0f, 0f), -1));
        CountMidfield(checks, table, layout, "two red, one blue and one piece inside, two colliders each", 2, 1,
            (Alliance.Red, floor + new Vector3(2.5f, 0f, 0f), 2), (Alliance.Red, floor + new Vector3(-2.5f, 0f, 0f), 2),
            (Alliance.Blue, floor + new Vector3(0f, 0f, 2.5f), 2), (null, floor + new Vector3(0f, 0f, -2.5f), 2));

        // More colliders in the volume than RobotAlliance's first array holds (256; a 654V_v3 alone
        // has 221). Many small one-collider robots, so the count says whether every collider was
        // seen: a robot of many colliders is counted from any one of them, whichever PhysX returns.
        const int many = 300;
        var crowd = new List<GameObject>();
        for (int i = 0; i < many; i++)
            crowd.Add(StandIn("Stand-in robot", Alliance.Red, floor + new Vector3(-1.5f + 0.15f * (i % 20), 1.5f, -1.5f + 0.2f * (i / 20)), 1, 0.1f));
        CountMidfield(checks, table, layout, $"{many} small one-collider red robots", many, 0);
        foreach (GameObject go in crowd) Object.DestroyImmediate(go);
        Physics.SyncTransforms();
    }

    private static void CountMidfield(ValidationUtil.Checks checks, StringBuilder table, FieldLayout layout, string what,
        int red, int blue, params (Alliance? alliance, Vector3 at, int parts)[] robots)
    {
        List<GameObject> made = robots.Select(r => StandIn("Stand-in robot", r.alliance, r.at, r.parts)).ToList();
        layout.RobotsInMidfield(out int gotRed, out int gotBlue);
        foreach (GameObject go in made) Object.DestroyImmediate(go);
        Physics.SyncTransforms();
        table.Append($"\n  {what}: red {gotRed}, blue {gotBlue}");
        checks.That(gotRed == red && gotBlue == blue,
            $"Midfield, {what}: expected red {red} and blue {blue}, got red {gotRed} and blue {gotBlue}.");
    }
}
