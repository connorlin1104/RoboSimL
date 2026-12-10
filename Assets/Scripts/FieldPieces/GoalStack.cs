using System.Collections.Generic;
using System.Text;
using UnityEngine;

// What is stacked on a goal, read off where the pieces physically are. It holds nothing and moves
// nothing: the goal's colliders and the pieces' own colliders do the stacking, as in real life
// (Connor, 12-05: "remove the ghost objects stuff and actually just use the colliders").
//
// A goal is a hex POCKET that widens upward (no post). A pin's tip goes into the pocket, a cup goes
// over a pin, and a pin goes into a cup, so a stack always runs pin, cup, pin, cup... A cup cannot
// get into an empty pocket (its taper runs the other way) and a pin cannot nest on a pin.
//
// A piece counts as IN ITS PLACE when, walking up from the pocket:
//   - it nests on what is below it (a pin into the pocket or a cup, a cup over a pin),
//   - its middle is the nested height above the one below it (PinInPocket from the pocket floor,
//     Nested from the piece below), up to HeightWithin higher or DeeperWithin lower,
//   - it is near the axis of what is below it (OffAxisWithin of the pocket's, NestedOffWithin of the
//     piece's), stands within TiltWithin of that axis either way up, and is not falling or tumbling
//     (not faster than MaxSpeed / MaxSpin),
//   - and nothing is carrying it (a held piece is kinematic).
// "The axis of what is below it" is the goal's for a pin in the pocket and the piece's OWN for a piece
// on a piece (12-08). Read off the goal's axis, a stack leaning 9 deg as one lost its top pieces (each
// sat 0.835 x sin 9 = 0.13 across from the one under it) though every piece was nested; and a pin pushed
// 0.3 into its cup or a cup clipped 0.16 across its pin stopped counting though it was plainly in it
// (Connor: "scoring isn't accurate when the tower is slightly leaning or pins not perfectly in the cup";
// ScoringFeelProbe). Deeper and further across than nesting allows is a piece pushed INTO the one under
// it: still in it, so it counts.
// Heights were measured with PhysicalScoringProbe on the saved field (12-06): a pin lowered gently
// rests 0.94 above the pocket floor and a dropped one wedges in to 0.85; a cup on a pin and a pin in a
// cup sit 0.80-0.84 above it, and a cup turned 30 deg on its axis 0.05 higher. The pieces that do NOT
// nest sit 1.57-1.62 up (a cup on the empty pocket, a pin on a pin), well outside the window.
//
// Every read runs one overlap query, so it is done only when asked: the scoreboard asks 4 times a
// second, the AI while it is confirming.
//
// One on every goal, with its GoalStackAnchor child: Tools > RoboSim > Field & Pieces > Add Goal Stacks.
public class GoalStack : MonoBehaviour
{
    [Tooltip("Base of the stack: position = the goal's pocket floor on its axis, up = the stack axis. Created and aimed by the Add Goal Stacks tool.")]
    public Transform stackAnchor;

    // Measured, see the header. Heights are between centres of mass, along the goal's axis.
    public const float PinInPocket = 0.90f;     // a pin above the pocket floor: 0.85 dropped .. 0.94 lowered
    public const float Nested = 0.835f;         // a cup over a pin, or a pin in a cup, above the one below
    public const float HeightWithin = 0.2f;     // higher than nested: the pieces that do not nest are 0.7 further up
    public const float DeeperWithin = 0.5f;     // lower than nested: pushed into the piece under it (0.39 seen), still in it
    public const float OffAxisWithin = 0.15f;   // a pin in the pocket can lean 0.1; past 0.15 it is on the rim
    public const float NestedOffWithin = 0.25f; // across a piece's own axis: its centre still inside the rim (0.29)
    public const float TiltWithin = 12f;        // degrees from that axis; a seated piece leans 6 at most
    public const float MaxSpeed = 1f;           // u/s: settled pieces read ~0, a dropped one arrives at 10+
    public const float MaxSpin = 2f;            // rad/s

    private const float ScanRadius = 0.6f;      // a piece's centre is never further out than this and still in place
    private const float ScanHeight = 12f;       // up the axis from the pocket floor: 14 pieces

    public enum Kind { None, Pin, Cup }

    public static Kind KindOf(Rigidbody piece)
    {
        if (piece == null) return Kind.None;
        string n = piece.name;
        return n.StartsWith("Pin") ? Kind.Pin : n.StartsWith("Cup") ? Kind.Cup : Kind.None;
    }

    // Does a `piece` kind go onto `below`? Kind.None below = the empty pocket.
    public static bool Nests(Kind piece, Kind below) =>
        piece == Kind.Pin ? below != Kind.Pin : piece == Kind.Cup && below == Kind.Pin;

    // Its centre's height above `below`'s, or above the pocket floor when `below` is the pocket.
    public static float NestedHeight(Kind below) => below == Kind.None ? PinInPocket : Nested;

    private readonly Collider[] scratch = new Collider[256];
    private readonly List<Rigidbody> found = new List<Rigidbody>();
    private readonly List<Rigidbody> read = new List<Rigidbody>();
    // A piece's standing axis in its own frame does not change, so it is measured once per piece.
    private static readonly Dictionary<Rigidbody, Vector3> LocalAxis = new Dictionary<Rigidbody, Vector3>();

    // The pieces in their places on this goal, bottom first, stopping at the first level nothing
    // fills. What the score counts.
    public void SeatedPieces(List<Rigidbody> into)
    {
        into.Clear();
        if (stackAnchor == null) return;
        Vector3 up = stackAnchor.up, floor = stackAnchor.position;

        found.Clear();
        int hits = Physics.OverlapCapsuleNonAlloc(floor, floor + up * ScanHeight, ScanRadius, scratch,
                                                  Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < hits; i++)
        {
            Rigidbody rb = scratch[i].attachedRigidbody;
            if (rb != null && !rb.isKinematic && KindOf(rb) != Kind.None && !found.Contains(rb)) found.Add(rb);
        }

        Kind belowKind = Kind.None;
        Vector3 below = floor;           // the centre of the piece below, or the pocket floor on the axis
        Vector3 axis = up;               // the piece below's own axis, or the goal's
        while (true)
        {
            Rigidbody next = null;
            float bestMiss = float.MaxValue;
            foreach (Rigidbody rb in found)
            {
                if (into.Contains(rb) || !InPlaceOn(rb, belowKind, below, axis, out float miss) || miss >= bestMiss) continue;
                next = rb;
                bestMiss = miss;
            }
            if (next == null) return;
            into.Add(next);
            belowKind = KindOf(next);
            below = next.worldCenterOfMass;
            axis = StandingAxis(next, up);
        }
    }

    // Is `piece` in its place on what is below it: a piece of kind `belowKind` whose centre of mass
    // is `below` and whose own axis is `axis`, or (Kind.None) the pocket floor on the goal's axis at
    // `below`? `miss` is how far its height is from the nested one. The whole test in the header, bar
    // "nothing is carrying it".
    public static bool InPlaceOn(Rigidbody piece, Kind belowKind, Vector3 below, Vector3 axis, out float miss)
    {
        miss = float.MaxValue;
        if (piece == null || !Nests(KindOf(piece), belowKind)) return false;
        Vector3 rel = piece.worldCenterOfMass - below;
        float height = Vector3.Dot(rel, axis) - NestedHeight(belowKind);
        miss = Mathf.Abs(height);
        return height <= HeightWithin && height >= -DeeperWithin
            && Vector3.ProjectOnPlane(rel, axis).magnitude <= (belowKind == Kind.None ? OffAxisWithin : NestedOffWithin)
            && TiltFrom(piece, axis) <= TiltWithin
            && piece.linearVelocity.sqrMagnitude <= MaxSpeed * MaxSpeed
            && piece.angularVelocity.sqrMagnitude <= MaxSpin * MaxSpin;
    }

    // Is `piece` standing in place on the piece `below`, anywhere on the field (a pin in a cup on the
    // floor, say)? Measured along `below`'s own axis.
    public static bool InPlaceOn(Rigidbody piece, Rigidbody below) =>
        below != null && InPlaceOn(piece, KindOf(below), below.worldCenterOfMass, StandingAxis(below, Vector3.up), out _);

    // Is `piece` in its place on any goal? A scene search: for tests and tools, not every step.
    public static bool IsOnAnyGoal(Rigidbody piece)
    {
        foreach (GoalStack goal in FindObjectsByType<GoalStack>(FindObjectsSortMode.None))
            if (goal.enabled && goal.gameObject.activeInHierarchy && goal.IsSeated(piece)) return true;
        return false;
    }

    public int SeatedCount
    {
        get { SeatedPieces(read); return read.Count; }
    }

    public bool IsSeated(Rigidbody piece)
    {
        if (piece == null) return false;
        SeatedPieces(read);
        return read.Contains(piece);
    }

    // Where `piece` would rest if it were put on this goal now: the centre of mass of the next place
    // up, over the top piece on the GOAL's axis. Not along a leaning top piece's own axis, though that is
    // where it nests: AiScore aims a held piece here, its tail already touches the goal when backed in,
    // and the aim moving 0.05 out with the lean put it past lineUpWithin (AiScoreSession, 12-08). Lowered
    // held rigid, the shapes guide it in from there. False if it does not nest there: a cup on an
    // empty goal, a pin on a pin, a cup on a cup. What something scoring from code aims at.
    public bool TryGetSeat(Rigidbody piece, out Vector3 seat)
    {
        seat = default;
        if (piece == null || stackAnchor == null) return false;
        SeatedPieces(read);
        Rigidbody top = read.Count > 0 ? read[read.Count - 1] : null;
        Kind topKind = KindOf(top);
        if (!Nests(KindOf(piece), topKind)) return false;
        Vector3 under = top != null ? top.worldCenterOfMass : stackAnchor.position;
        seat = under + stackAnchor.up * NestedHeight(topKind);
        return true;
    }

    // "Pin3@0.88, Cup7@1.71": each piece in its place and its height above the pocket floor.
    public string DescribeStack()
    {
        SeatedPieces(read);
        if (read.Count == 0) return "(empty)";
        var sb = new StringBuilder();
        foreach (Rigidbody rb in read)
        {
            if (sb.Length > 0) sb.Append(", ");
            sb.Append(rb.name).Append('@')
              .Append(Vector3.Dot(rb.worldCenterOfMass - stackAnchor.position, stackAnchor.up).ToString("0.00"));
        }
        return sb.ToString();
    }

    // Degrees between the piece's standing axis and `up`, whichever way up it is.
    public static float TiltFrom(Rigidbody rb, Vector3 up)
    {
        Vector3 local = LocalAxisOf(rb);
        if (local == Vector3.zero) return 0f;
        float cos = Mathf.Abs(Vector3.Dot((rb.rotation * local).normalized, up.normalized));
        return Mathf.Acos(Mathf.Clamp01(cos)) * Mathf.Rad2Deg;
    }

    // The piece's standing axis in the world, pointing the way `up` does (so either way up reads the
    // same). `up` itself if the piece has no mesh to measure.
    public static Vector3 StandingAxis(Rigidbody rb, Vector3 up)
    {
        Vector3 local = LocalAxisOf(rb);
        if (local == Vector3.zero) return up;
        Vector3 axis = (rb.rotation * local).normalized;
        return Vector3.Dot(axis, up) < 0f ? -axis : axis;
    }

    private static Vector3 LocalAxisOf(Rigidbody rb)
    {
        if (!LocalAxis.TryGetValue(rb, out Vector3 local))
        {
            if (LocalAxis.Count > 1024) LocalAxis.Clear();   // match loads come and go
            local = PieceGeometry.MeasureUpAxis(rb);
            LocalAxis[rb] = local;
        }
        return local;
    }

#if UNITY_EDITOR
    void OnDrawGizmosSelected()
    {
        if (stackAnchor == null) return;
        Gizmos.color = new Color(1f, 0.3f, 0.9f, 0.8f);
        Gizmos.DrawLine(stackAnchor.position, stackAnchor.position + stackAnchor.up * 6f);
        Gizmos.DrawWireSphere(stackAnchor.position + stackAnchor.up * PinInPocket, OffAxisWithin);
    }
#endif
}
