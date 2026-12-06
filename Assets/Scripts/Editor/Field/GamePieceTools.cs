using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using System.Collections.Generic;
using System.IO;

// Game-piece editor tools, grouped under Tools > RoboSim > Field & Pieces:
//   • RebuildCupColliders         — Rebuild Cup Colliders
//   • RebuildPinColliders      — Rebuild Pin Colliders (Any Color)
//   • AddPieceFloorClamps  — Add Floor Clamp to Pieces
//   • TunePiecePhysics— Tune Mass, Roll and Friction
// One-shot tools that build/tune the cup & pin game pieces. Independent of each other; merged into
// one file to tidy the Editor folder.

public static class RebuildCupColliders
{
    [MenuItem("Tools/RoboSim/Field & Pieces/Rebuild Cup Colliders", false, 3)]
    public static void CleanAndOptimizeCups()
    {
        GameObject selectedParent = Selection.activeGameObject;

        if (selectedParent == null)
        {
            EditorUtility.DisplayDialog("Selection Error", "Please select the 'Cups' parent object first.", "OK");
            return;
        }

        // ===================================================================
        // MANUAL CONTROLS: ADJUST HEIGHT, GAP, AND MASTER ROTATION
        // ===================================================================

        // 1. MASTER ASSEMBLY ROTATION
        // This rotates the ENTIRE collider system together around the cup's pivot point.
        // Change these values to find which axis snaps it to the cup length!
        // Try configurations like: (90f, 0f, 0f), (0f, 90f, 0f), or (0f, 0f, 90f)
        Vector3 assemblyRotationOffset = new Vector3(90f, 0f, 0f);

        // 2. OVERALL HEIGHT SHIFT (Moves the whole assembly along its corrected axis)
        float globalVerticalShift = -0.45f;

        // 3. EXTRA BOTTOM GAP (Pushes the bottom row further down away from the top)
        float extraBottomSeparation = 0.80f;

        // 4. COLLIDER BOX DIMENSIONS
        float cupHeight = 0.8f;
        float wallThickness = 0.01f;

        // 5. RADIAL FIT
        float outerRadius = 0.25f;
        float innerRadius = 0.25f;
        float taperAngle = 6.5f;

        // ===================================================================

        int fixedCount = 0;
        Undo.RegisterCompleteObjectUndo(selectedParent, "Fix Cups Spacing and Orientation");

        foreach (Transform child in selectedParent.transform)
        {
            Collider[] oldColliders = child.GetComponents<Collider>();
            foreach (var col in oldColliders) Undo.DestroyObjectImmediate(col);

            List<GameObject> oldGeneratedChildren = new List<GameObject>();
            foreach (Transform subChild in child)
            {
                if (subChild.name.StartsWith("CupWall_")) oldGeneratedChildren.Add(subChild.gameObject);
            }
            foreach (GameObject oldChild in oldGeneratedChildren) Undo.DestroyObjectImmediate(oldChild);

            Transform meshInstanceChild = null;
            foreach (Transform subChild in child)
            {
                if (subChild.name.StartsWith("MeshInstance"))
                {
                    meshInstanceChild = subChild;
                    break;
                }
            }

            if (meshInstanceChild == null) continue;

            Vector3 meshBaseCenter = meshInstanceChild.position;

            // FIX: Calculate a master corrected orientation using your manual offset variable
            Quaternion correctedOrientation = meshInstanceChild.rotation * Quaternion.Euler(assemblyRotationOffset);

            // Calculate direction vectors using the corrected unit matrix
            Vector3 worldUpDirection = correctedOrientation * Vector3.forward;

            // Apply placement offsets along the synchronized axis
            Vector3 worldTopCenter = meshBaseCenter + (worldUpDirection * globalVerticalShift);
            Vector3 worldBottomCenter = worldTopCenter - (worldUpDirection * extraBottomSeparation);

            int sides = 6;

            GenerateCupWalls(child, "Top", worldTopCenter, correctedOrientation, sides, outerRadius, innerRadius, -taperAngle, wallThickness, cupHeight);

            GenerateCupWalls(child, "Bottom", worldBottomCenter, correctedOrientation, sides, outerRadius, innerRadius, taperAngle, wallThickness, cupHeight);

            fixedCount++;
        }

        EditorUtility.SetDirty(selectedParent);
        EditorUtility.DisplayDialog("Success!", $"Successfully processed {fixedCount} cups!", "Awesome");
    }

    // Builds one taper-oriented ring of BoxCollider walls around a cup. The Top and Bottom passes
    // are identical apart from the section name, world center, and taper sign, so both call this.
    private static void GenerateCupWalls(Transform child, string section, Vector3 worldCenter, Quaternion correctedOrientation, int sides, float outerRadius, float innerRadius, float taperAngle, float wallThickness, float cupHeight)
    {
        for (int i = 0; i < sides; i++)
        {
            bool isWing = (i % 2 == 0);
            string sideType = isWing ? "Outer" : "Inner";

            GameObject colHolder = new GameObject($"CupWall_{section}_{sideType}_{i}");
            Undo.RegisterCreatedObjectUndo(colHolder, $"Create Cup {section} Wall");

            colHolder.transform.SetParent(child);
            colHolder.transform.position = worldCenter;
            colHolder.transform.rotation = correctedOrientation * Quaternion.Euler(0f, 0f, i * (360f / sides));

            float currentRadius = isWing ? outerRadius : innerRadius;
            float currentWidth = isWing ? 0.38f : 0.30f;

            colHolder.transform.Translate(0f, currentRadius, 0f, Space.Self);
            colHolder.transform.Rotate(taperAngle, 0f, 180f, Space.Self);

            BoxCollider box = colHolder.AddComponent<BoxCollider>();
            box.size = new Vector3(currentWidth, wallThickness, cupHeight);
        }
    }
}

public static class RebuildPinColliders
{
    private struct CustomColliderDef
    {
        public string name;
        public Vector3 position;
        public Vector3 rotation;
    }

    [MenuItem("Tools/RoboSim/Field & Pieces/Rebuild Pin Colliders (Any Color)", false, 4)]
    public static void CleanAndOptimizePins()
    {
        GameObject selectedParent = Selection.activeGameObject;

        if (selectedParent == null)
        {
            EditorUtility.DisplayDialog("Selection Error", "Please select a pin parent folder first.", "OK");
            return;
        }

        Vector3 templateMeshLocalPos = new Vector3(0f, -5.9f, -2.05f); //

        CustomColliderDef[] relativeBottomDefs = new CustomColliderDef[]
        {
            new CustomColliderDef { name = "PinCollider_Wing_0",   position = new Vector3(0.059f, -5.684f, -2.461f) - templateMeshLocalPos, rotation = new Vector3(-10f, 3f, -13.5f) }, //
            new CustomColliderDef { name = "PinCollider_Indent_1", position = new Vector3(-0.119f, -5.776f, -2.465f) - templateMeshLocalPos, rotation = new Vector3(-2.777f, -3.271f, 45.351f) }, //
            new CustomColliderDef { name = "PinCollider_Wing_2",   position = new Vector3(-0.209f, -5.959f, -2.477f) - templateMeshLocalPos, rotation = new Vector3(2.779f, -9.485f, 107.578f) }, //
            new CustomColliderDef { name = "PinCollider_Indent_3", position = new Vector3(-0.044f, -6.072f, -2.466f) - templateMeshLocalPos, rotation = new Vector3(4.7f, -0.8f, -195f) }, //
            new CustomColliderDef { name = "PinCollider_Wing_4",   position = new Vector3(0.15f, -6.055f, -2.465f) - templateMeshLocalPos, rotation = new Vector3(6.345f, 6.637f, -137.179f) }, //
            new CustomColliderDef { name = "PinCollider_Indent_5", position = new Vector3(0.169f, -5.856f, -2.461f) - templateMeshLocalPos, rotation = new Vector3(-1.375f, 4.725f, -73.962f) } //
        };

        Vector3 boxSize = new Vector3(0.2f, 0.01f, 0.8f);
        int fixedCount = 0;

        Undo.RegisterCompleteObjectUndo(selectedParent, "Apply Precise Rotated Pin Colliders");

        foreach (Transform child in selectedParent.transform)
        {
            if (child.name.StartsWith("Pin"))
            {
                Rigidbody rb = child.GetComponent<Rigidbody>();
                if (rb == null) rb = child.gameObject.AddComponent<Rigidbody>();
                rb.isKinematic = false;
                rb.useGravity = true;

                // Damping controls how quickly a knocked pin coasts/rolls to a stop. Keep it low so
                // pins roll a while when hit; the old 1/5 killed rolls almost instantly. The single
                // source of truth for piece feel is Tools > RoboSim > Field & Pieces > Tune Roll and Friction — keep these in sync.
                rb.linearDamping = 0.1f;   // Replaces rb.drag
                rb.angularDamping = 0.1f;  // Replaces rb.angularDrag

                Collider[] oldColliders = child.GetComponents<Collider>();
                foreach (var col in oldColliders) Undo.DestroyObjectImmediate(col);

                List<GameObject> oldGeneratedChildren = new List<GameObject>();
                foreach (Transform subChild in child)
                {
                    if (subChild.name.StartsWith("PinCollider_")) oldGeneratedChildren.Add(subChild.gameObject);
                }
                foreach (GameObject oldChild in oldGeneratedChildren) Undo.DestroyObjectImmediate(oldChild);

                Transform meshInstanceChild = null;
                foreach (Transform subChild in child)
                {
                    if (subChild.name.StartsWith("MeshInstance"))
                    {
                        meshInstanceChild = subChild;
                        break;
                    }
                }

                if (meshInstanceChild == null) continue;

                // FIX: Apply a 90-degree correction step on the local Y-axis rotation matrix to fix the perpendicular offset
                Quaternion correctedMeshRotation = meshInstanceChild.rotation * Quaternion.Euler(90f, 0f, 0f);

                foreach (var def in relativeBottomDefs)
                {
                    Vector3 worldPos = meshInstanceChild.transform.position + (correctedMeshRotation * def.position);
                    Quaternion worldRot = correctedMeshRotation * Quaternion.Euler(def.rotation);

                    CreateColliderChild(child, def.name, child.InverseTransformPoint(worldPos), (Quaternion.Inverse(child.rotation) * worldRot).eulerAngles, boxSize);
                }

                foreach (var def in relativeBottomDefs)
                {
                    Vector3 relativeMirroredPos = new Vector3(def.position.x, def.position.y, -def.position.z);
                    Vector3 worldMirroredPos = meshInstanceChild.transform.position + (correctedMeshRotation * relativeMirroredPos);

                    Vector3 mirroredRotDef = new Vector3(-def.rotation.x, -def.rotation.y, def.rotation.z);
                    Quaternion worldMirroredRot = correctedMeshRotation * Quaternion.Euler(mirroredRotDef);

                    string topHalfName = def.name.Replace("PinCollider_", "PinCollider_Top_");
                    CreateColliderChild(child, topHalfName, child.InverseTransformPoint(worldMirroredPos), (Quaternion.Inverse(child.rotation) * worldMirroredRot).eulerAngles, boxSize);
                }

                fixedCount++;
            }
        }

        EditorUtility.SetDirty(selectedParent);
        EditorUtility.DisplayDialog("Success!", $"Successfully oriented {fixedCount} pins perfectly parallel to their assets!", "Awesome");
    }

    private static void CreateColliderChild(Transform parent, string name, Vector3 localPos, Vector3 localRot, Vector3 size)
    {
        GameObject colHolder = new GameObject(name);
        Undo.RegisterCreatedObjectUndo(colHolder, "Create Precise Wall");
        colHolder.transform.SetParent(parent);
        colHolder.transform.localPosition = localPos;
        colHolder.transform.localRotation = Quaternion.Euler(localRot);
        colHolder.AddComponent<BoxCollider>().size = size;
    }
}

// Adds a MinHeightClamp to every pre-placed cup/pin body in the scene so they can't be crushed
// through the floor, syncs the existing ones to the values below, and fits each piece's drawn mesh
// back onto its colliders. Spawned pieces get the clamp automatically from MatchLoaderController;
// this tool covers the ~85 pieces already placed on the field. It filters by name so the robot and
// the field rollers (which also have Rigidbodies) are skipped.
//
// The fit: the drawn mesh's middle (its extent along the piece's axis, and across it) is moved onto
// the colliders' middle, then the clamp records that as the meshes' unlifted rest and adds the lift
// for the piece's pose (MinHeightClamp). Before 12-06 the lift was baked along the world's up in the
// pose each piece was placed in, so upright cups were drawn 0.1 along their own axis from where they
// sit (PhysicalScoringProbe measured +-0.1) and ones placed lying down 0.1 sideways.
//
// Re-runnable: the fit measures where the mesh is now, so a second run changes nothing. To dial a
// lift in by eye, select one piece and drag its MinHeightClamp > Visual Lift in the Inspector (it
// updates live), then put the value you liked in MinHeightClamp.CupLift / PinLift and re-run.
public class AddPieceFloorClamps
{
    private const float FloorY = 0.72f;
    private const float Tolerance = 0.05f;

    [MenuItem("Tools/RoboSim/Field & Pieces/Add Floor Clamp to Pieces", false, 13)]
    private static void AddClamps()
    {
        Debug.Log(Apply(recordUndo: true, out int bodies));
        if (bodies > 0) EditorSceneManager.MarkAllScenesDirty();
    }

    // Batch: -executeMethod AddPieceFloorClamps.RunBatch opens and SAVES both field scenes, and fits
    // the match-load prefabs' meshes. Not the menu method (see TunePiecePhysics.RunBatch).
    public static void RunBatch() => Run(save: true);

    // Batch: -executeMethod AddPieceFloorClamps.RunBatchReport changes and saves nothing: it logs how
    // far every piece's mesh sits from its colliders, in both scenes and the match-load prefabs.
    public static void RunBatchReport() => Run(save: false);

    private static void Run(bool save)
    {
        var log = new System.Text.StringBuilder();
        foreach (string path in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            log.AppendLine($"== {path}");
            if (save)
            {
                log.AppendLine(Apply(recordUndo: false, out int bodies));
                if (bodies == 0) throw new System.InvalidOperationException($"Floor clamps: no Cup*/Pin* bodies in {path}.");
                if (!EditorSceneManager.SaveScene(scene)) throw new System.InvalidOperationException($"Floor clamps: failed to save {path}.");
            }
            else log.AppendLine(Report(Pieces()));
        }
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { RoboSimPaths.MatchLoadPrefabsFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var bodies = new List<Rigidbody>();
                foreach (Rigidbody b in root.GetComponentsInChildren<Rigidbody>(true)) if (IsPiece(b.name)) bodies.Add(b);
                log.AppendLine($"== {path}");
                log.AppendLine(Report(bodies));
                if (!save) continue;
                // No clamp in the prefab (the loader adds one at spawn and records the meshes' places
                // then), so the prefab's meshes themselves must sit on the colliders.
                int moved = 0;
                foreach (Rigidbody b in bodies) if (FitMesh(b.transform, recordUndo: false)) moved++;
                if (moved > 0) PrefabUtility.SaveAsPrefabAsset(root, path);
                log.AppendLine($"  moved {moved} prefab mesh(es) onto their colliders");
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        Debug.Log("Floor clamps " + (save ? "(applied)" : "(report only)") + ":\n" + log);
    }

    private static bool IsPiece(string n) => n.StartsWith("Cup") || n.StartsWith("Pin");

    private static List<Rigidbody> Pieces()
    {
        var list = new List<Rigidbody>();
        // Cup bodies are named "Cup"; pin bodies "Pin<colors>". Rollers/robot don't match.
        foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude))
            if (IsPiece(body.gameObject.name)) list.Add(body);
        return list;
    }

    private static string Apply(bool recordUndo, out int bodies)
    {
        List<Rigidbody> pieces = Pieces();
        string before = Report(pieces);
        int added = 0, synced = 0, fitted = 0;
        foreach (Rigidbody body in pieces)
        {
            // The fit moves the piece's mesh children, so record the whole hierarchy for undo.
            if (recordUndo) Undo.RegisterFullObjectHierarchyUndo(body.gameObject, "Add Height Clamp to Pieces");

            MinHeightClamp clamp = body.GetComponent<MinHeightClamp>();
            if (clamp == null) { clamp = recordUndo ? Undo.AddComponent<MinHeightClamp>(body.gameObject) : body.gameObject.AddComponent<MinHeightClamp>(); added++; }
            else synced++;

            clamp.floorY = FloorY;
            clamp.tolerance = Tolerance;
            clamp.visualLift = MinHeightClamp.LiftFor(body.name);
            if (FitMesh(body.transform, recordUndo)) fitted++;
            clamp.CaptureRest();
            clamp.ApplyVisualLift();
            EditorUtility.SetDirty(clamp);
        }
        bodies = pieces.Count;
        return $"Add Height Clamp to Pieces: added MinHeightClamp to {added} cup/pin bodies, synced {synced} existing " +
               $"(lift cup {MinHeightClamp.CupLift} / pin {MinHeightClamp.PinLift}, floorY={FloorY}, tolerance={Tolerance}), " +
               $"moved {fitted} meshes onto their colliders.\n BEFORE:\n{before}\n AFTER:\n{Report(pieces)}";
    }

    // How close counts as ON the colliders: 0.5 mm real. The meshes' own vertex layout reads up to
    // 0.002 off (the match-load cup), and the error this fixed was 0.03-0.1.
    internal const float FitTolerance = 0.005f;

    // Moves the piece's mesh-only children so the drawn mesh's middle sits on the colliders' middle.
    // False when it was already there (within FitTolerance) or the piece cannot be measured.
    private static bool FitMesh(Transform piece, bool recordUndo)
    {
        if (!TryMeshOffset(piece, out Vector3 offset, out _)) return false;
        if (offset.magnitude < FitTolerance) return false;
        foreach (Transform root in MinHeightClamp.VisualRootsOf(piece))
        {
            if (recordUndo) Undo.RecordObject(root, "Fit Piece Mesh");
            root.position -= offset;
        }
        return true;
    }

    // Where the drawn mesh's middle sits from the colliders' middle, in world units: along the piece's
    // axis by the two extents, across it by the vertices' average. NOT the extents across: a pin is
    // 3-fold (three wings, three indents), and the middle of a 3-fold shape's extent along a line moves
    // as it turns about its axis (it read a pin 0.005-0.023 off depending on its roll).
    internal static bool TryMeshOffset(Transform piece, out Vector3 offset, out Vector3 axis)
    {
        offset = Vector3.zero;
        if (!MinHeightClamp.TryWorldAxis(piece, out axis, out Vector3 onAxis)) return false;

        float cLo = float.MaxValue, cHi = float.MinValue;
        foreach (BoxCollider b in piece.GetComponentsInChildren<BoxCollider>(true))
        {
            if (!b.name.StartsWith("CupWall_") && !b.name.StartsWith("PinCollider_")) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = b.transform.TransformPoint(b.center + Vector3.Scale(b.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                float d = Vector3.Dot(corner - onAxis, axis);
                cLo = Mathf.Min(cLo, d); cHi = Mathf.Max(cHi, d);
            }
        }

        float lo = float.MaxValue, hi = float.MinValue;
        Vector3 acrossSum = Vector3.zero;
        int verts = 0;
        foreach (Transform root in MinHeightClamp.VisualRootsOf(piece))
            foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                foreach (Vector3 vtx in mf.sharedMesh.vertices)
                {
                    Vector3 d = mf.transform.TransformPoint(vtx) - onAxis;
                    float along = Vector3.Dot(d, axis);
                    lo = Mathf.Min(lo, along); hi = Mathf.Max(hi, along);
                    acrossSum += d - axis * along;
                    verts++;
                }
            }
        if (verts == 0 || cLo > cHi) return false;
        offset = axis * ((lo + hi) * 0.5f - (cLo + cHi) * 0.5f) + acrossSum / verts;
        return true;
    }

    // One line per kind of offset: how far each piece's mesh sits from its colliders, along its axis
    // (+ toward the end its colliders call Top) and across it, against what the clamp's lift should
    // make it for the piece's pose (straight up by the lift x how far it lies on its side).
    private static string Report(List<Rigidbody> pieces)
    {
        var sb = new System.Text.StringBuilder();
        float worst = 0f; string worstName = "-";
        foreach (Rigidbody body in pieces)
        {
            if (!TryMeshOffset(body.transform, out Vector3 offset, out Vector3 axis))
            { sb.AppendLine($"    {body.name,-22} cannot measure"); continue; }
            float upright = Vector3.Dot(axis, Vector3.up);
            MinHeightClamp clamp = body.GetComponent<MinHeightClamp>();
            float lift = clamp != null ? clamp.visualLift : 0f;
            Vector3 expected = Vector3.up * (lift * Mathf.Sqrt(Mathf.Max(0f, 1f - upright * upright)));
            float along = Vector3.Dot(offset, axis), across = Vector3.ProjectOnPlane(offset, axis).magnitude;
            float miss = (offset - expected).magnitude;
            if (miss > worst) { worst = miss; worstName = body.name; }
            sb.AppendLine($"    {body.name,-22} axis.up {upright:+0.00;-0.00}  mesh off colliders: along {along:+0.000;-0.000} across {across:0.000}" +
                          $"  (lift {lift:0.00} -> expected {expected.y:0.000} up)  miss {miss:0.000}");
        }
        sb.Append($"  worst miss from the expected lift: {worst:0.000} ({worstName}), {pieces.Count} pieces");
        return sb.ToString();
    }
}

// Tunes the "ground feel" of the cup/pin game pieces so the robot knocks them into a lively roll
// instead of them stopping dead on contact. Two knobs from two different physics systems:
//
//   1) Rigidbody linear/angular DAMPING = global velocity decay, applied every frame like air drag
//      (NOT ground friction). Angular damping is the "keeps rolling" knob — the pins were left at 5
//      by RebuildPinColliders, which kills a roll almost instantly. We bring both to 0.1 so spin/coast
//      persist.
//   2) A shared low-FRICTION PhysicsMaterial assigned to every piece collider. FrictionCombine is
//      Minimum, so the piece's low friction wins regardless of what the ground uses (Unity's default
//      is a grippy 0.6) — that lets us tune the pieces without touching the field colliders at all.
//
// Applies to BOTH the pieces already placed in the scene AND the 4 match-load prefabs, so spawned
// pieces feel the same. Filters by name (Cup*/Pin*) so the robot and rollers are left alone.
// Re-runnable. Dial the feel with the constants below.
public static class TunePiecePhysics
{
    // ---- Tune the feel here ----
    // Note on values: gravity is ~-98 (10x, because the world is 10x scale), so friction decelerates
    // a piece 10x faster in world units than real life — pieces feel "sticky" and you need lower
    // coefficients than intuition suggests to get a good slide/roll.
    private const float LinearDamping = 0.05f;  // translation coast (0 = slides forever, high = stops fast)
    private const float AngularDamping = 0.05f; // roll/spin persistence — a main "rolls more" knob
    private const float DynamicFriction = 0.2f; // sliding grip against the ground — the OTHER main knob
    private const float StaticFriction = 0.2f;  // grip to start moving from rest
    private const float Bounciness = 0f;        // pieces shouldn't trampoline

    // ---- Mass (2026-08-19) ----
    // Mass in this project is KILOGRAMS, 1:1 — a wheel link is 0.5 kg, a chassis 4 kg, and a whole
    // robot 6.5-11.8 kg. The pieces were on Unity's default Rigidbody mass of 1 kg each, i.e. a cup
    // weighing as much as two drive wheels, and Connor's report after handling the real elements was
    // that they are "incredibly lightweight".
    //
    // These are DERIVED, not guessed: the piece meshes enclose 64.9 cm^3 (cup) and 67.7 cm^3 (pin),
    // measured with the same volume->density math RobotMassFromGeometry uses to mass a lift link, at
    // 1050 kg/m^3 for moulded ABS. If you put the real ones on a scale, these are the two numbers to
    // replace — re-run the menu item and every piece in the scene AND in the match-load prefabs is
    // updated together.
    //
    // NOTHING ELSE HAS TO BE RETUNED, and that is worth knowing before touching them: every piece
    // manipulation in the project is ForceMode.VelocityChange or ForceMode.Acceleration — the goal
    // and cup magnets, the intake's eject, the roller detent — all of which are mass-independent by
    // construction. Mass changes how the ROBOT and gravity move a piece, and nothing else.
    private const float CupMassKg = 0.068f;
    private const float PinMassKg = 0.071f;
    // Below this a body is light enough that PhysX contact resolution against a 12 kg robot starts to
    // jitter. Not a tuning knob — a guard, so a typo'd gram value can't quietly wreck the field.
    private const float MinPieceMassKg = 0.005f;

    private const string MaterialPath = "Assets/PiecePhysics.physicMaterial";

    // The field surfaces use this material, and it was set to FrictionCombine = Maximum — which
    // OVERRIDES the piece's friction back up (Unity uses the higher-priority combine mode of the two
    // contacting materials; priority is Average < Multiply < Minimum < Maximum). We flip it to
    // Minimum so the lower of the two wins and the piece material above becomes the single authority.
    private const string FieldMaterialPath = "Assets/ZeroBounce.physicMaterial";

    [MenuItem("Tools/RoboSim/Field & Pieces/Tune Mass, Roll and Friction", false, 20)]
    private static void Tune() => Apply();

    // Batch: -executeMethod TunePiecePhysics.RunBatch (opens and SAVES SampleScene).
    //
    // Deliberately NOT the same method as the menu item. The menu item runs against whatever scene is
    // already open and leaves it dirty for the user to save; a batch run must open the shipped scene
    // and save it itself, and a [MenuItem] on a batch method that calls EditorApplication.Exit quits
    // the editor with unsaved work — see the menu-vs-batch note in the project's tooling.
    public static void RunBatch()
    {
        var scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        int touched = Apply();
        if (touched == 0)
            throw new System.InvalidOperationException(
                $"Tune Piece Physics: no Cup*/Pin* rigidbodies found in {RoboSimPaths.MainScene}.");
        if (!EditorSceneManager.SaveScene(scene))
            throw new System.InvalidOperationException($"Tune Piece Physics: failed to save {RoboSimPaths.MainScene}.");
    }

    private static int Apply()
    {
        PhysicsMaterial mat = GetOrCreateMaterial();
        bool fieldFixed = NeutralizeFieldMaterial();

        // Pieces already placed on the field (the ones the robot mostly drives into).
        int sceneBodies = 0;
        foreach (Rigidbody body in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude))
        {
            if (!IsPiece(body.gameObject.name)) continue;
            Undo.RecordObject(body, "Tune Piece Physics");
            ApplyToBody(body, mat, recordUndo: true);
            sceneBodies++;
        }
        if (sceneBodies > 0) EditorSceneManager.MarkAllScenesDirty();

        // The prefabs, so match-load spawns inherit the same feel.
        int prefabBodies = TunePrefabs(mat);

        Debug.Log($"Tune Piece Physics: cup {CupMassKg * 1000f:0.#} g, pin {PinMassKg * 1000f:0.#} g, " +
                  $"damping {LinearDamping}/{AngularDamping}, friction {DynamicFriction}, {PieceCollisionMode} " +
                  $"via '{Path.GetFileName(MaterialPath)}' → {sceneBodies} scene bodies, {prefabBodies} prefab bodies. " +
                  $"Field material combine fixed: {fieldFixed}.");
        return sceneBodies + prefabBodies;
    }

    // The field's ZeroBounce material was set to FrictionCombine = Maximum, which forces every
    // piece-on-field contact up to the field's 0.6 friction regardless of the piece material —
    // the reason lowering the piece friction "did nothing". Flip it to Minimum so the piece wins.
    private static bool NeutralizeFieldMaterial()
    {
        PhysicsMaterial field = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(FieldMaterialPath);
        if (field == null) return false;
        field.frictionCombine = PhysicsMaterialCombine.Minimum;
        EditorUtility.SetDirty(field);
        AssetDatabase.SaveAssets();
        return true;
    }

    private static bool IsPiece(string n) => GamePiece.IsPiece(n);

    // The mass a piece should carry, by type. Unknown prefixes keep whatever they have rather than
    // being given a cup's mass — GamePiece.IsPiece is a NAME test, so a future third piece type would
    // otherwise silently inherit numbers measured off a different mesh.
    private static float MassFor(string pieceName) =>
        pieceName.StartsWith("Cup") ? CupMassKg : pieceName.StartsWith("Pin") ? PinMassKg : 0f;

    // ---- Collision detection (2026-12-06) ----
    // ContinuousDynamic, because scoring is done by the real colliders now (no goal magnets) and those
    // walls are 0.01 thick. A piece let go 3.2 above a goal arrives at ~25 u/s, 0.25 per 100 Hz step:
    // with Discrete, 29 of 72 probe drops ended up inside a wall or another piece; with ContinuousDynamic,
    // 0 of 72, and a 5-piece stack sat 10 s without moving (PhysicalScoringProbe, V2). Speculative was 3.
    // The match-load prefabs already had it; the scene pieces were Discrete.
    private const CollisionDetectionMode PieceCollisionMode = CollisionDetectionMode.ContinuousDynamic;

    private static void ApplyToBody(Rigidbody body, PhysicsMaterial mat, bool recordUndo)
    {
        float mass = MassFor(body.gameObject.name);
        if (mass > 0f) body.mass = Mathf.Max(mass, MinPieceMassKg);
        body.linearDamping = LinearDamping;
        body.angularDamping = AngularDamping;
        // A kinematic body only takes Speculative, and Unity warns if told otherwise. No shipped piece is
        // kinematic at rest; skipping keeps a hand-posed one from spamming the console.
        if (!body.isKinematic) body.collisionDetectionMode = PieceCollisionMode;
        foreach (Collider c in body.GetComponentsInChildren<Collider>())
        {
            if (recordUndo) Undo.RecordObject(c, "Tune Piece Physics");
            c.sharedMaterial = mat;
        }
    }

    private static int TunePrefabs(PhysicsMaterial mat)
    {
        int count = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { RoboSimPaths.MatchLoadPrefabsFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            bool changed = false;
            foreach (Rigidbody body in root.GetComponentsInChildren<Rigidbody>(true))
            {
                if (!IsPiece(body.gameObject.name)) continue;
                ApplyToBody(body, mat, recordUndo: false);
                changed = true;
                count++;
            }
            if (changed) PrefabUtility.SaveAsPrefabAsset(root, path);
            PrefabUtility.UnloadPrefabContents(root);
        }
        return count;
    }

    private static PhysicsMaterial GetOrCreateMaterial()
    {
        PhysicsMaterial mat = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(MaterialPath);
        if (mat == null)
        {
            mat = new PhysicsMaterial("PiecePhysics");
            AssetDatabase.CreateAsset(mat, MaterialPath);
        }
        mat.dynamicFriction = DynamicFriction;
        mat.staticFriction = StaticFriction;
        mat.bounciness = Bounciness;
        // Minimum: the lower friction of the two contacting materials wins, so the piece's low value
        // applies even against the default-0.6 ground/other pieces without us editing those.
        mat.frictionCombine = PhysicsMaterialCombine.Minimum;
        mat.bounceCombine = PhysicsMaterialCombine.Minimum;
        EditorUtility.SetDirty(mat);
        AssetDatabase.SaveAssets();
        return mat;
    }
}
