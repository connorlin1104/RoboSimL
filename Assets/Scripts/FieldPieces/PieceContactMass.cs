using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

// A loose game piece PINNED against something fixed (a wall, a goal's outside) counts as Heavier times its own mass
// in its contacts with a robot. Nowhere else, and not while it is free or sitting in a goal.
//
// WHY. Connor, 12-26: "pieces stick onto all of the bots. like if you drive into a wall that has a cup right in
// front it, that cup will stick to the bot." A 0.07 cup squeezed between an 11-mass robot and a wall is a 157:1
// mass ratio, and the solver cannot hold the robot back through so light a body in its iterations. A robot part
// goes 0.1-0.4 through the cup's 0.01 wall, ends up inside the cup, and the cup rides along when it backs off.
// PieceStickProbe (12-26), a robot driven into a cup at a wall and backed off 3 units, 16 presses a robot:
//                       as shipped   cup 30x heavier against robots
//     654V_v3             10-13         3-6
//     360RpmDrivetrain    10-12         0
//     654V_v1              8-12         2-6
//     654V_v2             10-12         0-3
// (Those are with the rule on for every robot-piece contact; pinned only, 12-26: see PieceStickValidation.)
// Measured out on the way: the cup's maxDepenetrationVelocity 1 -> 10 (no change); 10x (half the gain); 100x
// (no better than 30x); the scale on side contacts only (worse than on all of them). A solid core inside each
// cup did better again, but it must touch robots only, which needs physics layers of its own.
//
// WHY ONLY PINNED. A free piece heavier against robots broke picking it up: an intake roller has to pull the piece
// in, and against 30x the mass its motor could not. AiPickupSession's first cup was pushed 2.24 units before the
// intake had it (0.31 with the rule off). Leaving the wheels and rollers out instead fixed that but undid v3,
// whose front is all rollers (10 of 16 stuck, as shipped). A free piece is not squeezed, so it does not need it.
//
// WHAT IT CHANGES. Only how the SOLVER shares out a robot-piece contact while the piece is pinned: the piece's
// inverse mass and inertia in that pair are scaled by 1/Heavier, as if it were that much heavier there. Gravity is
// untouched, and so is the piece against the floor, a goal or another piece. A carried piece is kinematic, so
// nothing changes for it.
//
// WHY NOT IN A GOAL (12-27). A piece sitting in a goal touches the goal's pocket walls side-on, so it read as pinned
// for as long as it sat there, and every robot that scored on it met a stack 30x heavier than before. The full suite
// on the Step 3 code found it: AiScoreSession let its second cup go 0.42 above its place (-0.03 with the rule off),
// AiGoalTaskSession and AiFollowSession went red, and all three were green with the rule off. A tally of the scaled
// pairs put nearly all of AiScore's and AiGoalTask's on a piece against GoalWall_Inner_Pocket and v3's
// HeldPieceProxy. So a goal's inside (GoalWall_Inner*, GoalFloor*, registered by each GoalStack) never pins a piece.
// Its outside (GoalWall_Outer*, GoalWall_Lower*) still does, as a field wall does: a cup squeezed there is the same
// squeeze.
//
// HOW. Contact modification on its own subscription, as NonSupportingLinkModel does it. Each piece's colliders are
// flagged (a pair comes here when either collider is), so every pair a piece is in comes here. In each call:
//   1. A piece touching side-on (the normal within about 45 degrees of level, so not the floor under it) a body
//      that is neither a piece nor a robot is PINNED, for the next PinnedFor calls.
//   2. A pair of a pinned piece and a robot link is scaled, and the piece stays pinned for as long as it keeps
//      touching a robot. A cup wedged in v2's open claw at the wall comes away with it as the robot backs off, off
//      the wall: let go there, the rule let 9 of v2's 16 presses stick (0-3 kept on).
// Pieces register from MinHeightClamp (every piece has one), robots from RobotMotorController. Both are kept by
// BODY id (one a piece, one a link), sorted for a binary search, because the callback runs on the physics worker
// threads and may not touch Unity objects.
public static class PieceContactMass
{
    // How much heavier a pinned piece counts against a robot. 30 from PieceStickProbe: 10 left half the stuck cups,
    // 100 was no better.
    public const float Heavier = 30f;

    // |normal.y| under this is side-on: a wall or a goal's side, not the floor or a shelf under the piece.
    private const float SideOn = 0.7f;

    // Calls (about one a physics step) a piece stays pinned after it last touched something fixed side-on, so a
    // pair met in an earlier batch of the same step, or a cup bouncing off the wall for a step, still counts.
    private const int PinnedFor = 10;

    private struct Piece
    {
        public EntityId id;
        public Collider[] colliders;
    }

    private struct Robot
    {
        public EntityId[] links;
    }

    private static readonly Dictionary<Rigidbody, Piece> pieces = new Dictionary<Rigidbody, Piece>();
    private static readonly Dictionary<ArticulationBody, Robot> robots = new Dictionary<ArticulationBody, Robot>();
    private static readonly Dictionary<GoalStack, EntityId[]> goalInsides = new Dictionary<GoalStack, EntityId[]>();
    private static NativeArray<EntityId> pieceIds, linkIds, insideIds;
    private static NativeArray<int> pinnedAt;   // by pieceIds' order: the call the piece was last pinned in
    private static int calls;
    private static bool subscribed;
    private static bool enabled = true;

    // Off is the game as it was before this: no piece flagged, no subscription. For PieceStickProbe's A/B and its
    // cost check. A piece that registers while it is off is flagged when it is turned back on.
    public static bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value) return;
            enabled = value;
            if (enabled) foreach (Piece p in pieces.Values) Flag(p.colliders);
            Rebuild();
        }
    }

    // Diagnostics: what is registered, and since ResetCounters how many robot-piece pairs were scaled and how many
    // times a piece was seen pinned. A contact rule that never fires looks exactly like one that is not needed.
    public static int PieceCount => pieces.Count;
    public static int RobotLinkCount
    {
        get { int n = 0; foreach (Robot r in robots.Values) n += r.links.Length; return n; }
    }
    public static bool Subscribed => subscribed;
    private static int scaled, pinnings;
    public static int ScaledPairs => scaled;
    public static int Pinnings => pinnings;
    public static void ResetCounters() { scaled = 0; pinnings = 0; }
    public static bool IsPiece(Rigidbody body) => body != null && pieces.ContainsKey(body);
    public static bool IsRobot(ArticulationBody root) => root != null && robots.ContainsKey(root);
    public static int InsideColliderCount { get { int n = 0; foreach (EntityId[] ids in goalInsides.Values) n += ids.Length; return n; } }

    // --- Registration (main thread) ------------------------------------------------------------

    public static void RegisterPiece(Rigidbody body)
    {
        if (body == null || pieces.ContainsKey(body)) return;
        var piece = new Piece { id = body.GetEntityId(), colliders = Solid(body.GetComponentsInChildren<Collider>(true)) };
        pieces[body] = piece;
        if (enabled) Flag(piece.colliders);
        Rebuild();
    }

    // Its flags stay: it is being destroyed or disabled, and its pairs then find no piece here.
    public static void UnregisterPiece(Rigidbody body)
    {
        if (body == null || !pieces.Remove(body)) return;
        Rebuild();
    }

    // Every link of the robot under `root`. Its colliders need no flag: its pairs with pieces come through the
    // pieces' flags. Called again for the same robot it reads the robot afresh.
    public static void RegisterRobot(ArticulationBody root)
    {
        if (root == null) return;
        var links = new List<EntityId>();
        foreach (ArticulationBody link in root.GetComponentsInChildren<ArticulationBody>(true)) links.Add(link.GetEntityId());
        robots[root] = new Robot { links = links.ToArray() };
        Rebuild();
    }

    public static void UnregisterRobot(ArticulationBody root)
    {
        if (root == null || !robots.Remove(root)) return;
        Rebuild();
    }

    // The colliders inside `goal`, its pocket walls and floor: a piece touching one sits in the goal, in play, and is
    // not pinned by it. Called again for the same goal it reads the goal afresh.
    public static void RegisterGoal(GoalStack goal)
    {
        if (goal == null) return;
        var ids = new List<EntityId>();
        foreach (Collider c in goal.GetComponentsInChildren<Collider>(true))
            if (c != null && IsGoalInside(c.name)) ids.Add(c.GetEntityId());
        goalInsides[goal] = ids.ToArray();
        Rebuild();
    }

    public static void UnregisterGoal(GoalStack goal)
    {
        if (goal == null || !goalInsides.Remove(goal)) return;
        Rebuild();
    }

    // The names FieldSetupTools gives a goal's inside.
    public static bool IsGoalInside(string colliderName) =>
        colliderName.StartsWith("GoalWall_Inner", System.StringComparison.Ordinal) ||
        colliderName.StartsWith("GoalFloor", System.StringComparison.Ordinal);

    public static void Clear()
    {
        pieces.Clear();
        robots.Clear();
        goalInsides.Clear();
        Rebuild();
    }

    private static Collider[] Solid(Collider[] all)
    {
        var solid = new List<Collider>();
        foreach (Collider c in all) if (c != null && !c.isTrigger) solid.Add(c);
        return solid.ToArray();
    }

    private static void Flag(Collider[] colliders)
    {
        foreach (Collider c in colliders) if (c != null) c.hasModifiableContacts = true;
    }

    private static readonly List<Rigidbody> deadPieces = new List<Rigidbody>();
    private static readonly List<ArticulationBody> deadRobots = new List<ArticulationBody>();
    private static readonly List<GoalStack> deadGoals = new List<GoalStack>();

    private static void Rebuild()
    {
        // Edit-mode rigs destroy pieces and robots with no OnDisable, so anything destroyed is dropped here.
        deadPieces.Clear();
        foreach (Rigidbody body in pieces.Keys) if (body == null) deadPieces.Add(body);
        foreach (Rigidbody body in deadPieces) pieces.Remove(body);
        deadRobots.Clear();
        foreach (ArticulationBody root in robots.Keys) if (root == null) deadRobots.Add(root);
        foreach (ArticulationBody root in deadRobots) robots.Remove(root);
        deadGoals.Clear();
        foreach (GoalStack goal in goalInsides.Keys) if (goal == null) deadGoals.Add(goal);
        foreach (GoalStack goal in deadGoals) goalInsides.Remove(goal);

        if (pieceIds.IsCreated) pieceIds.Dispose();
        if (linkIds.IsCreated) linkIds.Dispose();
        if (insideIds.IsCreated) insideIds.Dispose();
        if (pinnedAt.IsCreated) pinnedAt.Dispose();

        var links = new List<EntityId>();
        foreach (Robot r in robots.Values) links.AddRange(r.links);
        var ids = new List<EntityId>();
        foreach (Piece p in pieces.Values) ids.Add(p.id);
        if (!enabled || ids.Count == 0 || links.Count == 0)
        {
            if (subscribed) { Physics.ContactModifyEvent -= OnContactModify; subscribed = false; }
            return;
        }

        var inside = new List<EntityId>();
        foreach (EntityId[] goalIds in goalInsides.Values) inside.AddRange(goalIds);
        pieceIds = Sorted(ids);
        linkIds = Sorted(links);
        insideIds = Sorted(inside);
        pinnedAt = new NativeArray<int>(pieceIds.Length, Allocator.Persistent);
        for (int i = 0; i < pinnedAt.Length; i++) pinnedAt[i] = int.MinValue / 2;   // never pinned
        if (!subscribed) { Physics.ContactModifyEvent += OnContactModify; subscribed = true; }
    }

    private static NativeArray<EntityId> Sorted(List<EntityId> list)
    {
        list.Sort((a, b) => a.CompareTo(b));
        var native = new NativeArray<EntityId>(list.Count, Allocator.Persistent);
        for (int i = 0; i < list.Count; i++) native[i] = list[i];
        return native;
    }

    // --- The rule (may run off the main thread) -------------------------------------------------

    // NativeArray and arithmetic only, no Unity objects.
    private static void OnContactModify(PhysicsScene scene, NativeArray<ModifiableContactPair> pairs)
    {
        if (!pieceIds.IsCreated || !linkIds.IsCreated || !pinnedAt.IsCreated || !insideIds.IsCreated) return;
        NativeArray<EntityId> piecesNow = pieceIds, linksNow = linkIds, insideNow = insideIds;
        NativeArray<int> pinned = pinnedAt;
        int now = System.Threading.Interlocked.Increment(ref calls);
        const float inverse = 1f / Heavier;

        // 1. Pieces against something that is neither a piece, a robot nor a goal's inside, side-on.
        for (int p = 0; p < pairs.Length; p++)
        {
            ModifiableContactPair pair = pairs[p];
            EntityId first = pair.bodyEntityId, second = pair.otherBodyEntityId;
            int i = IndexOf(piecesNow, first);
            EntityId other = second, otherCollider = pair.otherColliderEntityId;
            if (i < 0) { i = IndexOf(piecesNow, second); other = first; otherCollider = pair.colliderEntityId; }
            if (i < 0 || IndexOf(piecesNow, other) >= 0 || IndexOf(linksNow, other) >= 0 || !SideOnContact(pair)) continue;
            if (IndexOf(insideNow, otherCollider) >= 0) continue;   // sitting in a goal, not pinned
            pinned[i] = now;
            System.Threading.Interlocked.Increment(ref pinnings);
        }

        // 2. A pinned piece against a robot.
        for (int p = 0; p < pairs.Length; p++)
        {
            ModifiableContactPair pair = pairs[p];
            EntityId first = pair.bodyEntityId, second = pair.otherBodyEntityId;
            bool pieceFirst = true;
            int i = IndexOf(piecesNow, first);
            EntityId other = second;
            if (i < 0) { i = IndexOf(piecesNow, second); other = first; pieceFirst = false; }
            if (i < 0 || IndexOf(linksNow, other) < 0 || now - pinned[i] > PinnedFor) continue;

            ModifiableMassProperties m = pair.massProperties;
            if (pieceFirst) { m.inverseMassScale = inverse; m.inverseInertiaScale = inverse; }
            else { m.otherInverseMassScale = inverse; m.otherInverseInertiaScale = inverse; }
            pair.massProperties = m;
            pinned[i] = now;   // still pinned while it keeps touching the robot
            System.Threading.Interlocked.Increment(ref scaled);
        }
    }

    private static bool SideOnContact(ModifiableContactPair pair)
    {
        for (int i = 0; i < pair.contactCount; i++)
            if (Mathf.Abs(pair.GetNormal(i).y) < SideOn) return true;
        return false;
    }

    private static int IndexOf(NativeArray<EntityId> ids, EntityId id)
    {
        int lo = 0, hi = ids.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            int c = ids[mid].CompareTo(id);
            if (c == 0) return mid;
            if (c < 0) lo = mid + 1;
            else hi = mid - 1;
        }
        return -1;
    }
}
