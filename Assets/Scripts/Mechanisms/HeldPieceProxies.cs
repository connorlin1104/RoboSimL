using System.Collections.Generic;
using UnityEngine;

// SOLID HELD PIECES (2026-11-22, Connor: "if just the pin and cup clips something it should clip it
// instead of phasing through, but in the robot's internal stuff it can phase thru for simplicity of
// intaking"). A held piece is kinematic with its colliders OFF, so it passes through the robot's CAD —
// and, until now, through goals, walls, other robots and loose pieces too.
//
// Turning the piece's own colliders back on would not do it: a kinematic body makes no contact with
// static colliders (the goals and walls), and against dynamic ones it is an immovable object that
// would bat other robots across the field. So a seated piece gets a COPY of its colliders parented
// under the robot link that carries it. The copy is part of that link's body: it hits everything the
// robot hits, the robot feels it, and it is muted against every collider of its own robot so the
// stack still passes through the intake. The visible piece is unchanged — still kinematic and ghosted.
//
// Copies never carry a Rigidbody, so every trigger and overlap scan that looks for pieces by
// attachedRigidbody (intake mouths, the goals' GoalStack reader) cannot mistake one for a piece,
// and their names do not start with Cup/Pin for GamePiece.IsPiece.
//
// Held pieces stay WEIGHTLESS (Connor kept that on 11-03: "the stack weighs almost nothing irl"):
// the carrying link's centre of mass and inertia are frozen before the first copy is added, because
// an ArticulationBody on automatic recomputes both from its colliders.
//
// Exempt pieces — the owner says which (a loose piece entering its mouth, one it just let go of) —
// are muted against every copy, so the stack never blocks the next pickup or traps a dropped piece.
// The owner keeps a piece exempt for as long as it Overlaps a copy: switched back on inside one, the
// copy hooks it and carries it off with the stack (12-08).
public sealed class HeldPieceProxies
{
    public const string ProxyName = "HeldPieceProxy";

    private readonly Dictionary<Rigidbody, List<Collider>> proxies = new Dictionary<Rigidbody, List<Collider>>();
    private readonly HashSet<(Collider, Collider)> muted = new HashSet<(Collider, Collider)>();
    private readonly List<Collider> robotScratch = new List<Collider>();
    private readonly List<Collider> pieceScratch = new List<Collider>();
    private readonly List<(Collider, Collider)> pairScratch = new List<(Collider, Collider)>();
    private readonly HashSet<Collider> exemptScratch = new HashSet<Collider>();

    public bool Has(Rigidbody piece) => piece != null && proxies.ContainsKey(piece);
    public int Count => proxies.Count;

    // Copy the piece's solid colliders under `parent`, posed as if the piece's pivot sat at
    // pivotPos/pivotRot (where it rides once seated). Muted against every collider of the robot that
    // owns `parent`, earlier copies included.
    public void Add(Rigidbody piece, Transform parent, Vector3 pivotPos, Quaternion pivotRot)
    {
        if (piece == null || parent == null || proxies.ContainsKey(piece)) return;
        ArticulationBody link = parent.GetComponentInParent<ArticulationBody>();
        if (link == null) return;   // not on a robot: nothing to be part of
        FreezeMassProperties(link);

        // The piece's own TRANSFORM, not rb.position/rotation: the child colliders' transforms are what
        // the offsets are read from, and with interpolation on the two can differ by a step.
        Transform pivot = piece.transform;
        Quaternion toLocal = Quaternion.Inverse(pivot.rotation);
        var made = new List<Collider>();
        piece.GetComponentsInChildren(true, pieceScratch);
        foreach (Collider src in pieceScratch)
        {
            if (src == null || src.isTrigger || !src.gameObject.activeInHierarchy) continue;
            Transform t = src.transform;
            var go = new GameObject(ProxyName);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(
                pivotPos + pivotRot * (toLocal * (t.position - pivot.position)),
                pivotRot * (toLocal * t.rotation));
            go.transform.localScale = Divide(t.lossyScale, parent.lossyScale);
            Collider copy = CopyShape(src, go);
            if (copy == null) { Kill(go); continue; }
            copy.sharedMaterial = src.sharedMaterial;
            made.Add(copy);
        }
        if (made.Count == 0) return;
        proxies[piece] = made;

        ArticulationBody root = RootOf(link);
        root.GetComponentsInChildren(true, robotScratch);
        foreach (Collider copy in made)
            foreach (Collider r in robotScratch)
                if (r != null && r != copy && !r.isTrigger && r.enabled && r.gameObject.activeInHierarchy)
                    Physics.IgnoreCollision(copy, r, true);   // robot-internal: never added to `muted`
    }

    public void Remove(Rigidbody piece)
    {
        if ((object)piece == null || !proxies.TryGetValue(piece, out List<Collider> list)) return;
        proxies.Remove(piece);
        foreach (Collider c in list)
        {
            muted.RemoveWhere(p => p.Item1 == c);
            if (c != null) Kill(c.gameObject);
        }
    }

    // Drop the copies of every piece `keep` says no to (released, handed off, shifted to a new slot).
    public void Retain(System.Predicate<Rigidbody> keep)
    {
        var drop = new List<Rigidbody>();
        foreach (Rigidbody rb in proxies.Keys) if (rb == null || !keep(rb)) drop.Add(rb);
        foreach (Rigidbody rb in drop) Remove(rb);
    }

    // Is any of `piece`'s solid colliders inside a copy? Read from the piece's BODY pose: a released piece
    // keeps the interpolation it was carried with, so in FixedUpdate its transform can trail by a step.
    public bool Overlaps(Rigidbody piece)
    {
        if (piece == null || proxies.Count == 0) return false;
        piece.GetComponentsInChildren(false, pieceScratch);
        Quaternion fix = piece.rotation * Quaternion.Inverse(piece.transform.rotation);
        foreach (Collider c in pieceScratch)
        {
            if (c == null || c.isTrigger || !c.enabled) continue;
            Vector3 pos = piece.position + fix * (c.transform.position - piece.transform.position);
            Quaternion rot = fix * c.transform.rotation;
            Bounds near = c.bounds;
            near.center += pos - c.transform.position;
            near.Expand(0.1f);
            foreach (List<Collider> list in proxies.Values)
                foreach (Collider copy in list)
                    if (Live(copy) && copy.bounds.Intersects(near) &&
                        Physics.ComputePenetration(copy, copy.transform.position, copy.transform.rotation, c, pos, rot, out _, out _))
                        return true;
        }
        return false;
    }

    public void Clear()
    {
        foreach (List<Collider> list in proxies.Values)
            foreach (Collider c in list) if (c != null) Kill(c.gameObject);
        proxies.Clear();
        UnmuteAll();
    }

    // Mute every copy against every enabled solid collider of the exempt pieces, and unmute pairs whose
    // piece is no longer exempt. Disabled (ghosted) colliders are skipped — IgnoreCollision errors on
    // them, and they collide with nothing anyway; they are picked up on the step they come back.
    public void Reconcile(IEnumerable<Rigidbody> exempt)
    {
        exemptScratch.Clear();
        foreach (Rigidbody rb in exempt)
        {
            if (rb == null) continue;
            rb.GetComponentsInChildren(true, pieceScratch);
            foreach (Collider c in pieceScratch)
                if (c != null && !c.isTrigger && c.enabled && c.gameObject.activeInHierarchy) exemptScratch.Add(c);
        }

        pairScratch.Clear();
        foreach ((Collider proxy, Collider piece) pair in muted)
            if (pair.proxy == null || pair.piece == null || !exemptScratch.Contains(pair.piece)) pairScratch.Add(pair);
        foreach ((Collider proxy, Collider piece) pair in pairScratch)
        {
            muted.Remove(pair);
            if (Live(pair.proxy) && Live(pair.piece)) Physics.IgnoreCollision(pair.proxy, pair.piece, false);
        }

        if (exemptScratch.Count == 0) return;
        foreach (List<Collider> list in proxies.Values)
            foreach (Collider proxy in list)
            {
                if (!Live(proxy)) continue;
                foreach (Collider piece in exemptScratch)
                    if (muted.Add((proxy, piece))) Physics.IgnoreCollision(proxy, piece, true);
            }
    }

    private void UnmuteAll()
    {
        foreach ((Collider proxy, Collider piece) pair in muted)
            if (Live(pair.proxy) && Live(pair.piece)) Physics.IgnoreCollision(pair.proxy, pair.piece, false);
        muted.Clear();
    }

    // Destroy works only in play mode; the headless validators step these components in edit mode.
    private static void Kill(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Object.Destroy(o); else Object.DestroyImmediate(o);
    }

    private static bool Live(Collider c) => c != null && c.enabled && c.gameObject.activeInHierarchy;

    private static ArticulationBody RootOf(ArticulationBody link)
    {
        ArticulationBody root = link;
        while (!root.isRoot)
        {
            Transform up = root.transform.parent;
            ArticulationBody next = up != null ? up.GetComponentInParent<ArticulationBody>() : null;
            if (next == null) break;
            root = next;
        }
        return root;
    }

    // Read the link's current mass properties and pin them, so adding colliders cannot move them.
    private static void FreezeMassProperties(ArticulationBody link)
    {
        if (link.automaticCenterOfMass)
        {
            Vector3 com = link.centerOfMass;
            link.automaticCenterOfMass = false;
            link.centerOfMass = com;
        }
        if (link.automaticInertiaTensor)
        {
            Vector3 inertia = link.inertiaTensor;
            Quaternion rotation = link.inertiaTensorRotation;
            link.automaticInertiaTensor = false;
            link.inertiaTensor = inertia;
            link.inertiaTensorRotation = rotation;
        }
    }

    private static Vector3 Divide(Vector3 a, Vector3 b) => new Vector3(
        Mathf.Abs(b.x) > 1e-9f ? a.x / b.x : a.x,
        Mathf.Abs(b.y) > 1e-9f ? a.y / b.y : a.y,
        Mathf.Abs(b.z) > 1e-9f ? a.z / b.z : a.z);

    private static Collider CopyShape(Collider src, GameObject go)
    {
        switch (src)
        {
            case BoxCollider b:
            {
                BoxCollider c = go.AddComponent<BoxCollider>();
                c.center = b.center; c.size = b.size;
                return c;
            }
            case SphereCollider s:
            {
                SphereCollider c = go.AddComponent<SphereCollider>();
                c.center = s.center; c.radius = s.radius;
                return c;
            }
            case CapsuleCollider k:
            {
                CapsuleCollider c = go.AddComponent<CapsuleCollider>();
                c.center = k.center; c.radius = k.radius; c.height = k.height; c.direction = k.direction;
                return c;
            }
            case MeshCollider m when m.sharedMesh != null:
            {
                MeshCollider c = go.AddComponent<MeshCollider>();
                c.sharedMesh = m.sharedMesh;
                c.convex = true;   // a non-convex mesh cannot sit on a moving body
                return c;
            }
            default:
                return null;
        }
    }
}
