using System.Collections.Generic;
using UnityEngine;

// Safety net that stops a game piece from being crushed down through the floor — e.g. when the
// heavy robot drives over a knocked-over cup, the solver can't eject the light piece fast enough
// and it wedges into the ground. This keeps the piece's LOWEST collider point at or above the
// floor surface each physics step, regardless of how the piece is lying, so it can never sink
// through. It only acts when the piece is actually below the floor, so normal resting/tumbling
// is untouched.
//
// It also carries the piece's cosmetic lift. The drawn cup and pin are wider than the box colliders
// that hold them up, so a piece lying on its SIDE on the ground still LOOKS half-buried. `visualLift`
// raises the mesh children by that much when the piece lies on its side, by nothing when it stands
// on either end (on a goal, in a stack), and in between when it is tilted, so a scored stack is drawn
// exactly where its colliders sit. It is purely visual: no Rigidbody, collider or contact is touched,
// so friction, rolling, stacking and the clamp below all behave exactly as they did before.
//
// Until 12-06 the lift was baked into the meshes once, along the world's up in the pose the piece
// was placed in, so it turned with the piece: a cup placed upright carried its mesh 0.1 along its
// own axis forever (drawn 0.1 high in a stack, 0.1 low flipped) and one placed lying down carried
// it 0.1 sideways. Fit Piece Meshes (AddPieceFloorClamps) puts the meshes back on the colliders.
[RequireComponent(typeof(Rigidbody))]
public class MinHeightClamp : MonoBehaviour
{
    [Header("Floor (physics)")]
    [Tooltip("World Y of the floor surface. The piece's lowest point is pushed back to this when it sinks well below. ~0.72 for RoboSim's field.")]
    public float floorY = 0.72f;

    [Tooltip("Dead zone: only correct once the piece is this far BELOW floorY. Keeps normal resting contact (which penetrates slightly) from triggering constant micro-corrections that shake stacked pieces apart.")]
    public float tolerance = 0.05f;

    [Header("Visual only")]
    [Tooltip("How far to raise this piece's meshes above its colliders while it lies on its SIDE, in world units (1 unit ≈ 0.10 m, so 0.03 ≈ 3 mm real). Standing on either end the meshes sit exactly on the colliders; tilted, in between. Drag this up until a cup lying down stops looking sunk into the floor. Does not affect physics.")]
    public float visualLift = CupLift;

    // The lift each kind of piece gets (tuned by eye on pieces lying on the floor).
    public const float CupLift = 0.1f;
    public const float PinLift = 0.03f;
    public static float LiftFor(string pieceName) => pieceName.StartsWith("Pin") ? PinLift : CupLift;

    // The piece's long axis (body-local, unit) and its meshes' local positions with NO lift. Written
    // by the field tool for pieces placed in a scene; captured on Awake for pieces added at run time
    // (match loads come out of their prefab unlifted). The lift is always written as rest + offset,
    // never added to whatever is there, so applying it twice can never stack.
    [SerializeField, HideInInspector] private Vector3 pieceAxis;
    [SerializeField, HideInInspector] private Vector3[] meshRest;

    private Rigidbody rb;
    private Collider[] cols;
    private Transform[] visualRoots;

    void Awake()
    {
        rb = GetComponent<Rigidbody>();
        // Every piece carries this component and nothing else of its own, so it is where a piece gets the
        // solver iterations Unity does not save (see GamePiece.ApplySolver).
        if (GamePiece.IsPiece(gameObject)) GamePiece.ApplySolver(rb);
        // ...and where it counts as heavier against robots (PieceContactMass). Here as well as in OnEnable so an
        // edit-mode rig, which runs this Awake by hand (TestRobot.WakePieces), gets it too.
        RegisterContactMass();
        cols = GetComponentsInChildren<Collider>();
        if (meshRest == null || meshRest.Length != VisualRoots().Length) CaptureRest();
        ApplyVisualLift();
    }

    void OnEnable() => RegisterContactMass();

    void OnDisable() => PieceContactMass.UnregisterPiece(rb);

    private void RegisterContactMass()
    {
        if (rb != null && GamePiece.IsPiece(gameObject)) PieceContactMass.RegisterPiece(rb);
    }

    void FixedUpdate()
    {
        if (cols == null || cols.Length == 0) return;

        // A SLEEPING body has nothing to clamp. It cannot have sunk since it fell asleep — it is not
        // being integrated — and it cannot have been sunk BEFORE, because this ran every step while it
        // was awake and lifted it then. Anything that does move a sleeping piece (rb.position, a
        // contact) wakes it, so the check below is back on the very step it could matter.
        //
        // This is the whole reason the check is here: on a settled field all 73 pieces are asleep and
        // every one of them was still reading bounds on 12-13 colliders every step — ~950
        // Collider.bounds calls and 73 managed FixedUpdate crossings per step, 100 times a second, to
        // conclude nothing had happened.
        if (rb == null || rb.IsSleeping()) return;

        ApplyVisualLift();

        float bottom = float.PositiveInfinity;
        foreach (Collider c in cols) bottom = Mathf.Min(bottom, c.bounds.min.y);

        // Only act when genuinely sunk through the floor — normal resting/tumbling stays untouched,
        // so pieces stacked on each other (e.g. a pin standing in a cup) aren't jittered apart.
        if (bottom < floorY - tolerance)
        {
            rb.position += new Vector3(0f, floorY - bottom, 0f);
            Vector3 v = rb.linearVelocity;
            if (v.y < 0f) { v.y = 0f; rb.linearVelocity = v; }
        }
    }

    // Puts the meshes at their rest positions plus the lift for the piece's CURRENT pose: the full
    // visualLift straight up while it lies on its side, none standing on either end.
    public void ApplyVisualLift()
    {
        Transform[] roots = VisualRoots();
        if (meshRest == null || meshRest.Length != roots.Length) return;

        float lift = visualLift;
        if (pieceAxis != Vector3.zero)
        {
            float upright = Vector3.Dot(transform.TransformDirection(pieceAxis), Vector3.up);
            lift *= Mathf.Sqrt(Mathf.Max(0f, 1f - upright * upright));
        }
        Vector3 offset = transform.InverseTransformVector(Vector3.up * lift);
        for (int i = 0; i < roots.Length; i++)
            if (roots[i] != null) roots[i].localPosition = meshRest[i] + offset;
    }

    // Records where the meshes are NOW as their unlifted rest, and the piece's axis from its colliders.
    // Public for the field tool, which first moves the meshes onto the colliders and then calls this.
    public void CaptureRest()
    {
        Transform[] roots = VisualRoots();
        meshRest = new Vector3[roots.Length];
        for (int i = 0; i < roots.Length; i++) meshRest[i] = roots[i].localPosition;
        pieceAxis = TryWorldAxis(transform, out Vector3 axis, out _) ? transform.InverseTransformDirection(axis).normalized : Vector3.zero;
    }

    // A cup's or pin's long axis, from its two collider halves: the walls named *_Top_* against the
    // rest (CupWall_Top_* vs CupWall_Bottom_*, PinCollider_Top_* vs PinCollider_*). `middle` is a point
    // on the axis between the two halves. False for anything else.
    public static bool TryWorldAxis(Transform piece, out Vector3 axis, out Vector3 middle)
    {
        Vector3 top = Vector3.zero, bottom = Vector3.zero;
        int nTop = 0, nBottom = 0;
        foreach (BoxCollider b in piece.GetComponentsInChildren<BoxCollider>(true))
        {
            string n = b.name;
            if (!n.StartsWith("CupWall_") && !n.StartsWith("PinCollider_")) continue;
            Vector3 c = b.transform.TransformPoint(b.center);
            if (n.Contains("_Top_")) { top += c; nTop++; } else { bottom += c; nBottom++; }
        }
        axis = middle = Vector3.zero;
        if (nTop == 0 || nBottom == 0) return false;
        top /= nTop; bottom /= nBottom;
        if ((top - bottom).sqrMagnitude < 1e-8f) return false;
        axis = (top - bottom).normalized;
        middle = (top + bottom) * 0.5f;
        return true;
    }

    // The piece's mesh-only children (the imported MeshInstance_* groups). Children that carry a
    // collider are left alone — moving those would be a physics change, not a visual one.
    private Transform[] VisualRoots() => visualRoots ??= VisualRootsOf(transform);

    public static Transform[] VisualRootsOf(Transform piece)
    {
        List<Transform> roots = new List<Transform>();
        foreach (Transform child in piece)
        {
            if (child.GetComponentInChildren<Renderer>(true) == null) continue;
            if (child.GetComponentInChildren<Collider>(true) != null) continue;
            roots.Add(child);
        }
        return roots.ToArray();
    }

#if UNITY_EDITOR
    // Lets you drag visualLift in the Inspector and watch the piece rise without entering play mode.
    // Harmless to save: the lift is rest + offset, and Awake writes it again for the pose at the time.
    void OnValidate()
    {
        if (Application.isPlaying) return;
        visualRoots = null; // the hierarchy may have changed since we last looked
        ApplyVisualLift();
    }
#endif
}
