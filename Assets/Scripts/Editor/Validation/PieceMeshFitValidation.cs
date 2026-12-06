using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

// Every cup and pin is DRAWN where its colliders hold it, so a scored stack looks the way it sits.
//
// The floor clamp's cosmetic lift (MinHeightClamp.visualLift) raises a piece's meshes only while it
// lies on its side, because the drawn rims are wider than the colliders. Until 12-06 the lift was
// baked in once, along the world's up in the pose each piece was placed in. So every field cup was
// drawn 0.1 along its own axis from where it sat (0.1 high in a stack, 0.1 low flipped), and every
// pin 0.03 (PhysicalScoringProbe, then Add Floor Clamp to Pieces' report).
//
// Claims:
//   1. In both field scenes, once the clamp wakes, every piece's drawn middle is where its pose says:
//      on its colliders' middle standing on either end, raised straight up by its kind's lift lying
//      down, in between when tilted.
//   2. One cup and one pin, turned upright / flipped / 45 deg / on its side / 135 deg / back: the drawn
//      middle follows every pose, and applying the lift twice does not stack it.
//   3. A match load of every kind: each piece's clamp has its kind's lift, and its meshes sit as in 1.
//
// Edit mode only; nothing is simulated and nothing is saved.
//   Unity -batchmode -quit -projectPath . -executeMethod PieceMeshFitValidation.RunBatchValidate
public static class PieceMeshFitValidation
{
    private const string Title = "Piece Mesh Fit";
    private const float Tolerance = AddPieceFloorClamps.FitTolerance;   // 0.5 mm real; the bug was 3-10 mm

    // The game wakes a clamp on load or AddComponent; edit mode never does, so the check calls it.
    private static readonly MethodInfo ClampAwake =
        typeof(MinHeightClamp).GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic);

    [MenuItem("Tools/RoboSim/Validate/Validate Piece Mesh Fit", false, 69)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        ValidationUtil.Assert(ClampAwake != null, "MinHeightClamp has no Awake to call.");
        int checks = 0;
        var report = new StringBuilder();
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            // 1. Every placed piece, Lite first so the full field is left open for 2 and 3.
            List<MinHeightClamp> clamps = null;
            foreach (string path in new[] { RoboSimPaths.LiteScene, RoboSimPaths.MainScene })
            {
                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                clamps = Object.FindObjectsByType<MinHeightClamp>(FindObjectsInactive.Exclude)
                    .OrderBy(c => c.name).ToList();
                ValidationUtil.Assert(clamps.Count >= 10, $"Fixture: {path} has {clamps.Count} clamped pieces, expected the field's.");
                float worst = 0f;
                int upright = 0;
                foreach (MinHeightClamp c in clamps)
                {
                    ClampAwake.Invoke(c, null);
                    worst = Mathf.Max(worst, Miss(c, $"{path}: {c.name}"));
                    if (MinHeightClamp.TryWorldAxis(c.transform, out Vector3 axis, out _) && Mathf.Abs(axis.y) > 0.99f) upright++;
                    checks++;
                }
                report.AppendLine($"  1. {path}: {clamps.Count} pieces ({upright} on an end) drawn where their pose says, worst {worst:0.0000}");
            }

            // 2. Turned through the poses that matter, then back.
            foreach (string kind in new[] { "Cup", "Pin" })
            {
                MinHeightClamp c = clamps.FirstOrDefault(x => x.name.StartsWith(kind));
                ValidationUtil.Assert(c != null, $"Fixture: no clamped {kind} on the full field.");
                float lift = MinHeightClamp.LiftFor(c.name);
                ValidationUtil.Assert(Mathf.Approximately(c.visualLift, lift),
                    $"{c.name}: its lift is {c.visualLift}, a {kind.ToLower()}'s is {lift} (re-run Add Floor Clamp to Pieces).");
                checks++;
                foreach (float tilt in new[] { 0f, 180f, 45f, 90f, 135f, 0f })
                {
                    Turn(c.transform, tilt);
                    c.ApplyVisualLift();
                    c.ApplyVisualLift();
                    string what = $"{c.name} turned {tilt:0} deg from upright";
                    Miss(c, what);
                    ValidationUtil.Assert(AddPieceFloorClamps.TryMeshOffset(c.transform, out Vector3 offset, out _), what);
                    float want = lift * Mathf.Abs(Mathf.Sin(tilt * Mathf.Deg2Rad));
                    ValidationUtil.Assert(Mathf.Abs(offset.y - want) <= Tolerance,
                        $"{what}: drawn {offset.y:+0.000;-0.000} above its colliders, should be {want:0.000}.");
                    checks += 2;
                }
                report.AppendLine($"  2. {c.name} upright/flipped/45/side/135/back: lift follows the pose, applied twice it does not stack");
            }

            // 3. Match loads, every kind, from the first loader (they all spawn the same way).
            MatchLoaderController loader = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
                .OrderBy(l => l.name).FirstOrDefault();
            ValidationUtil.Assert(loader != null, "Fixture: the full field has no match loader.");
            int loadPieces = 0;
            foreach (MatchLoadKind kind in MatchLoadKind.All)
            {
                GameObject load = loader.Spawn(kind, 0f);
                ValidationUtil.Assert(load != null, $"{loader.name} spawned nothing for '{kind}'.");
                try
                {
                    MinHeightClamp[] spawned = load.GetComponentsInChildren<MinHeightClamp>();
                    ValidationUtil.Assert(spawned.Length == (kind.HasPin ? 1 : 0) + (kind.HasCup ? 1 : 0),
                        $"'{kind}': {spawned.Length} clamped pieces.");
                    foreach (MinHeightClamp c in spawned)
                    {
                        float lift = MinHeightClamp.LiftFor(c.name);
                        ValidationUtil.Assert(Mathf.Approximately(c.visualLift, lift),
                            $"'{kind}' {c.name}: the loader gave it a lift of {c.visualLift}, a {(c.name.StartsWith("Pin") ? "pin" : "cup")}'s is {lift}.");
                        ClampAwake.Invoke(c, null);
                        Miss(c, $"'{kind}' {c.name}");
                        checks += 2;
                        loadPieces++;
                    }
                }
                finally { Object.DestroyImmediate(load); }
            }
            report.AppendLine($"  3. {MatchLoadKind.All.Length} match-load kinds, {loadPieces} pieces: their kind's lift, drawn where their pose says");
        }
        finally
        {
            if (!Application.isBatchMode && !string.IsNullOrEmpty(restoreTo))
                EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
        }
        return $"{Title} PASSED ({checks} checks)\n{report}";
    }

    // Turns the piece about a level line through its middle until its axis is `tilt` degrees from up.
    private static void Turn(Transform piece, float tilt)
    {
        ValidationUtil.Assert(MinHeightClamp.TryWorldAxis(piece, out Vector3 axis, out Vector3 middle), $"{piece.name}: no axis.");
        Vector3 want = Quaternion.AngleAxis(tilt, Vector3.right) * Vector3.up;
        Quaternion turn = Quaternion.FromToRotation(axis, want);
        piece.SetPositionAndRotation(middle + turn * (piece.position - middle), turn * piece.rotation);
    }

    // How far the drawn middle is from where the pose says it should be; fails past the tolerance.
    private static float Miss(MinHeightClamp c, string what)
    {
        ValidationUtil.Assert(AddPieceFloorClamps.TryMeshOffset(c.transform, out Vector3 offset, out Vector3 axis),
            $"{what}: cannot measure its mesh against its colliders.");
        float upright = Vector3.Dot(axis, Vector3.up);
        Vector3 expected = Vector3.up * (c.visualLift * Mathf.Sqrt(Mathf.Max(0f, 1f - upright * upright)));
        float miss = (offset - expected).magnitude;
        ValidationUtil.Assert(miss <= Tolerance,
            $"{what}: drawn {Vector3.Dot(offset, axis):+0.000;-0.000} along its axis and " +
            $"{Vector3.ProjectOnPlane(offset, axis).magnitude:0.000} across from its colliders; its pose " +
            $"(axis {upright:+0.00;-0.00} up) says {expected.y:0.000} straight up. Miss {miss:0.000}.");
        return miss;
    }
}
