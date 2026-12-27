using System.Collections.Generic;
using System.Text;
using UnityEngine;

// What is stacked on a goal, read off where the pieces physically are, and THE MAGNET that floats a
// piece dropped near the goal into its place and holds it there.
//
// THE MAGNET (Connor 12-24: "right now its super hard to score, just add it back. It was the thing to
// make it so that when dropping a stack to a goal it like floats towards it easier"). The old
// GoalStackMagnet's catch, float and hold (removed 12-06 in c97f846, and the gentle pull of 12-13 it
// replaces), on the heights the colliders really stack pieces at: the old magnet's were about half the
// real ones, so a piece only counted when its 3 s timer ran out. Now it counts as soon as it is in. Each goal:
//   - CATCHES a loose piece that nests on its top held piece (a pin over the empty pocket, a cup over a
//     pin, a pin over a cup) inside a funnel over the next place: CatchAtPlace across at the place,
//     widening to CatchAcross at CatchAbove over it, down to CatchBelow under it; not flying past
//     (CatchMaxDrift across or up), not falling faster than CatchMaxFall, not tumbling (CatchMaxSpin), not
//     lying down (CatchTilt). Only the lowest loose piece in the funnel, the one that lands next, one a step.
//   - FLOATS it in: takes off its sideways speed, glides it onto the axis and stands it up, and lets it
//     down only as it gets centred and upright, braked so it lands in its place, not through it.
//   - HOLDS it there: each step it is put back in its place, at most HoldPerStep u/s, so a bump barely
//     shows; a ram that carries it ReleaseRadius off knocks it, and everything above it, loose. The pin in
//     the pocket rests where the pocket puts it (PinLowest..PinHighest), held across only.
//   - A held piece does not collide with the other pieces held on its goal (as with the old magnet: pulled
//     with them solid, a piece hooks a rim, and a held one is shoved through a 0.01 wall), and above the
//     pocket pin it floats without gravity (nothing under it holds it up). It stays solid to everything
//     else, robots included. Both are undone when it is let go.
//   - Lets go of a piece an intake or claw takes (ReleaseIfHeld, called before they switch its colliders
//     off: IgnoreCollision cannot be undone on a disabled collider), one that turns kinematic, one that is
//     not in within PullInTimeout (something is in the way), and of everything above any of those.
// The count below still reads where the pieces are, so a held piece counts because it IS in its place.
// StepPull does it all; FixedUpdate calls it in Play, and a validator stepping physics by hand calls it
// before each step.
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
// second, the AI while it is confirming. The magnet runs one of its own each step, to catch.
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

    // The magnet (see the header): the old GoalStackMagnet's tuning, unless it says otherwise. Distances are from
    // the place the piece is caught for, its centre of mass in its place, along and across the goal's axis.
    public const float CatchAcross = 0.6f;      // across, CatchAbove over the place: the funnel's mouth
    public const float CatchAtPlace = 0.25f;    // across, at the place: a piece leaning on the goal's side stays loose
    public const float CatchAbove = 3.5f;       // over the place: a piece let go 3.2 up is caught as it leaves the robot
    public const float CatchBelow = 0.9f;       // under it
    public const float CatchMaxDrift = 3f;      // u/s across the axis, or up it: flying past, not landing
    public const float CatchMaxFall = 20f;      // u/s down it
    public const float CatchMaxSpin = 4f;       // rad/s
    public const float CatchTilt = 45f;         // degrees from the axis, either way up (new): a piece lying down stays loose
    public const float HoldPerStep = 25f;       // u/s (and rad/s) a held piece is put back by, at most, each step: its strength
    public const float ReleaseRadius = 1.2f;    // units a held piece is knocked from its place before it is let go
    public const float PullInTimeout = 3f;      // seconds to float in; a piece still not in has something in its way
    public const float PinLowest = 0.82f;       // the pocket pin, above the pocket floor: held across only between these
    public const float PinHighest = 0.96f;      //   (dropped it wedges in to 0.85, lowered it rests at 0.94)
    public const float ArriveWithin = 0.1f;     // units from its place: in, and held stiffly from then on
    private const float PullInPerStep = 4f;     // u/s it is steered by, at most, each step while it floats in
    private const float PullInSpeed = 4f;       // u/s onto the axis, and down the last of the way
    private const float PullInFallSpeed = 24f;  // u/s down, at most, while it has the room to stop
    private const float PullGain = 8f;          // 1/s: how fast what is left closes
    private const float TiltGain = 6f;          // 1/s standing it up as it floats in
    private const float MaxTiltSpeed = 6f;      // rad/s
    private const float MaxTiltPerStep = 3.2f;  // rad/s it is turned by, at most, each step while it floats in
    private const float UprightToDrop = 20f;    // degrees, and CatchAcross / 2 across: how ready it is to go down runs
    private const float ReadyToDrop = 0.8f;     //   from 0 there to 1 upright on the axis; it goes down only past this (new)
    private const float QuietWithin = 0.003f;   // units, and QuietSpeed u/s, QuietTurn rad: a held piece left alone, so it can sleep
    private const float QuietSpeed = 0.03f;
    private const float QuietTurn = 0.005f;
    private const float PocketPlay = 0.1f;      // units across, and PocketLean degrees: the pocket pin's play in the pocket
    private const float PocketLean = 6f;        //   (a seated pin leans 6 at most; lowered in 0.06 off, it rests there)
    private const float Reach = 1f;             // a piece's colliders lie no further than this from its centre of mass
    private const int MaxHeld = 10;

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

    // --- The magnet ---------------------------------------------------------------------------------

    // One piece the magnet holds. `held` runs bottom first; each piece's place is the one under it plus Nested.
    private sealed class Held
    {
        public Rigidbody rb;
        public bool arrived;           // in its place once: held stiffly from then on
        public float floatingFor;      // seconds spent floating in
        public bool hadGravity;        // put back when it is let go
        public Quaternion upright;     // how it is held: as it came in, stood up along the axis
        public readonly List<Collider> solid = new List<Collider>();
    }

    private readonly List<Held> held = new List<Held>();
    private readonly Collider[] catchScratch = new Collider[512];   // robots near a goal bring hundreds of colliders
    // Which goal holds each piece, so two goals never hold one, and an intake can take it from any.
    private static readonly Dictionary<Rigidbody, GoalStack> HeldBy = new Dictionary<Rigidbody, GoalStack>();

    // The piece floating in now, or null.
    public Rigidbody Pulling
    {
        get { foreach (Held h in held) if (!h.arrived) return h.rb; return null; }
    }

    // How many pieces the magnet holds, floating in or in their places.
    public int HeldCount => held.Count;

    public bool Holds(Rigidbody piece)
    {
        foreach (Held h in held) if (h.rb == piece) return true;
        return false;
    }

    // Is `piece` held by any goal's magnet?
    public static bool IsHeld(Rigidbody piece) => piece != null && HeldBy.TryGetValue(piece, out GoalStack goal) && goal != null;

    void FixedUpdate() => StepPull(Time.fixedDeltaTime);

    // Its inside never pins a piece against a robot (PieceContactMass, 12-27).
    void OnEnable() => PieceContactMass.RegisterGoal(this);

    void OnDisable()
    {
        ReleaseAll();
        PieceContactMass.UnregisterGoal(this);
    }

    // Let go of `piece`, and of everything held above it, if a goal holds it. An intake or claw taking a
    // piece calls this first, while the piece's colliders are still on (see the header).
    public static bool ReleaseIfHeld(Rigidbody piece)
    {
        if (piece == null || !HeldBy.TryGetValue(piece, out GoalStack goal)) return false;
        int i = goal != null ? goal.held.FindIndex(h => h.rb == piece) : -1;
        if (i < 0) { HeldBy.Remove(piece); return false; }
        goal.ReleaseFrom(i);
        return true;
    }

    // Let go of everything this goal holds.
    public void ReleaseAll()
    {
        if (held.Count > 0) ReleaseFrom(0);
    }

    // One physics step of the magnet (see the header): call it just before the step.
    public void StepPull(float dt)
    {
        if (stackAnchor == null) return;
        Vector3 up = stackAnchor.up, floor = stackAnchor.position;
        Kind belowKind = Kind.None;
        Vector3 under = floor;   // the place of the piece under the next one

        for (int i = 0; i < held.Count; i++)
        {
            Held h = held[i];
            Rigidbody rb = h.rb;
            if (rb == null || rb.isKinematic || !Nests(KindOf(rb), belowKind)) { ReleaseFrom(i); break; }

            Vector3 com = rb.worldCenterOfMass;
            Vector3 place = under + up * NestedHeight(belowKind);
            if (!h.arrived && (place - com).sqrMagnitude < ArriveWithin * ArriveWithin)
            {
                h.arrived = true;
                h.upright = StoodUp(rb, up);   // held turned about its axis as it came in
                if (i > 0) rb.useGravity = false;   // nothing under it holds it up: it does not touch the piece below
            }
            bool freeAlong = false;
            if (i == 0 && h.arrived)   // the pocket pin: where the pocket puts it, inside its play (see HoldIn)
            {
                Vector3 rel = com - floor;
                float height = Vector3.Dot(rel, up);
                Vector3 across = rel - up * height;
                freeAlong = height >= PinLowest && height <= PinHighest;
                place = floor + up * Mathf.Clamp(height, PinLowest, PinHighest)
                      + (across.magnitude <= PocketPlay ? across : across.normalized * PocketPlay);
            }
            float leash = h.arrived ? ReleaseRadius : CatchAbove + ReleaseRadius;
            if ((place - com).sqrMagnitude > leash * leash) { ReleaseFrom(i); break; }
            if (!h.arrived && (h.floatingFor += dt) > PullInTimeout) { ReleaseFrom(i); break; }
            if (h.arrived) HoldIn(h, place, up, dt, i == 0, freeAlong);
            else FloatIn(h, place, up, dt);
            under = place;
            belowKind = KindOf(rb);
        }

        if (held.Count < MaxHeld) TryCatch(under + up * NestedHeight(belowKind), belowKind, up, dt);
    }

    // Would the magnet catch `piece` for the place at `place` (its centre of mass in it), on top of a
    // `belowKind` (Kind.None = the empty pocket), on a goal whose axis is `up`? `above` is how far over the
    // place it is. The whole catch test in the header bar "not already held".
    public static bool InCatchZone(Rigidbody piece, Kind belowKind, Vector3 place, Vector3 up, out float above)
    {
        if (!InFunnel(piece, place, up, out above) || piece.isKinematic || !Nests(KindOf(piece), belowKind)) return false;
        if (TiltFrom(piece, up) > CatchTilt) return false;
        Vector3 v = piece.linearVelocity;
        float along = Vector3.Dot(v, up);
        if (Vector3.ProjectOnPlane(v, up).sqrMagnitude > CatchMaxDrift * CatchMaxDrift || along > CatchMaxDrift || -along > CatchMaxFall) return false;
        if (piece.angularVelocity.sqrMagnitude > CatchMaxSpin * CatchMaxSpin) return false;
        return true;
    }

    // Is `piece`'s centre of mass in the funnel over `place`, and how far over it?
    private static bool InFunnel(Rigidbody piece, Vector3 place, Vector3 up, out float above)
    {
        above = float.MaxValue;
        if (piece == null) return false;
        Vector3 rel = piece.worldCenterOfMass - place;
        float vertical = Vector3.Dot(rel, up);
        if (vertical > CatchAbove || vertical < -CatchBelow) return false;
        float funnel = Mathf.Lerp(CatchAtPlace, CatchAcross, Mathf.Clamp01(vertical / CatchAbove));
        if (Vector3.ProjectOnPlane(rel, up).sqrMagnitude > funnel * funnel) return false;
        above = vertical;
        return true;
    }

    // Catch the lowest loose piece in the funnel over `place`, if it is one the magnet catches. Only the lowest:
    // it is the one that lands next, so one that does not nest (a cup over a cup) keeps out what is over it. A
    // pin caught over a loose cup was floated down into it and stuck there (PhysicalScoring 7, 12-24).
    private void TryCatch(Vector3 place, Kind belowKind, Vector3 up, float dt)
    {
        int hits = Physics.OverlapCapsuleNonAlloc(place - up * (CatchBelow + Reach), place + up * (CatchAbove + Reach),
                                                  CatchAcross + Reach, catchScratch, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        Rigidbody best = null;
        float lowest = float.MaxValue;
        for (int i = 0; i < hits; i++)
        {
            Rigidbody rb = catchScratch[i].attachedRigidbody;
            if (rb == null || rb == best || rb.isKinematic || IsHeld(rb) || !GamePiece.IsPiece(rb.gameObject)) continue;
            if (!InFunnel(rb, place, up, out float above) || above >= lowest) continue;
            best = rb;
            lowest = above;
        }
        if (best == null || !InCatchZone(best, belowKind, place, up, out _)) return;

        // The catch, as the old magnet did it: the speed across the axis goes (that is what bounces a piece off
        // the rim), and the fall is kept up to what can still be stopped in the height it has left.
        float keepFall = Mathf.Clamp(MaxStoppableDescent(lowest, dt, up), PullInSpeed, PullInFallSpeed);
        Vector3 v = best.linearVelocity;
        float along = Vector3.Dot(v, up);
        best.linearVelocity = Vector3.ClampMagnitude(v - up * along, PullInSpeed) + up * Mathf.Clamp(along, -keepFall, PullInSpeed);
        best.angularVelocity = Vector3.ClampMagnitude(best.angularVelocity, MaxTiltSpeed);

        var h = new Held
        {
            rb = best,
            hadGravity = best.useGravity,
            upright = StoodUp(best, up),
        };
        foreach (Collider c in best.GetComponentsInChildren<Collider>())
            if (Live(c) && !c.isTrigger) h.solid.Add(c);
        foreach (Held other in held) Mute(h, other, true);
        held.Add(h);
        if (HeldBy.Count > 1024) Forget();
        HeldBy[best] = this;
    }

    // Floating in: onto the axis first, stood up, and only then down, so it goes in like a peg into a hole; a
    // piece let down off the axis jams on the rim. Until it is ready it is lifted, clear of the rim: a pin whose
    // tip has caught the pocket's rim cannot be centred or stood up where it is (PhysicalScoring 7, 12-24: let
    // down in proportion to how ready it was, 4 of 72 hung on the rim leaning 18; lifted in proportion too, 2 of
    // 72 hung where the two cancelled, leaning 16).
    private static void FloatIn(Held h, Vector3 place, Vector3 up, float dt)
    {
        Rigidbody rb = h.rb;
        float step = Mathf.Max(dt, 1e-4f);
        Vector3 rel = rb.worldCenterOfMass - place;
        float height = Vector3.Dot(rel, up);
        Vector3 across = rel - up * height;
        Vector3 acrossVel = Vector3.ClampMagnitude(-across * PullGain, PullInSpeed);
        float centred = Mathf.Clamp01(1f - across.magnitude / (CatchAcross * 0.5f));
        float upright = Mathf.Clamp01(1f - TiltFrom(rb, up) / UprightToDrop);
        // Down as fast as reads as falling, but never faster than it can still be stopped in its place.
        float descend = Mathf.Clamp(MaxStoppableDescent(height, step, up), PullInSpeed, PullInFallSpeed);
        float ready = Mathf.Min(centred, upright);
        float alongVel = height <= 0f ? Mathf.Min(-height * PullGain, PullInSpeed)                   // under its place: up
                       : ready >= ReadyToDrop ? -descend * (ready - ReadyToDrop) / (1f - ReadyToDrop)   // ready: down
                       : PullInSpeed * (1f - ready / ReadyToDrop);                                    // not yet: up, off the rim
        rb.AddForce(Vector3.ClampMagnitude(acrossVel + up * alongVel - rb.linearVelocity, PullInPerStep), ForceMode.VelocityChange);
        Turn(rb, StoodUp(rb, up), TiltGain, MaxTiltSpeed, MaxTiltPerStep);
    }

    // `rb` stood up along `up`, either way up, turned about its own axis as it is now: the magnet never turns a
    // piece about its axis, so it never argues with the pocket's hexagon over which way a pin faces. A precaution:
    // held to the way it was caught instead, the same checks come out the same (12-24).
    private static Quaternion StoodUp(Rigidbody rb, Vector3 up) => Quaternion.FromToRotation(StandingAxis(rb, up), up) * rb.rotation;

    // In its place: put back there within a step, at most HoldPerStep, and left alone once still there, so it
    // sleeps. The pocket pin is held by the pocket: its place (StepPull) is where it is, inside the pocket's play
    // (PocketPlay across, the band along the axis, `freeAlong`), so it is only put back to the edge of that, and
    // only stood up past PocketLean; the pieces above stand on it where it is. Held on the axis exactly, it
    // chattered against walls that sat it 0.006 off and 0.3 deg over, at 0.17 u/s, and never slept; held within
    // 0.03 of it, a pin lowered in 0.06 off was shoved 0.038 into the pocket's wall (PhysicalScoring 7, 12-24).
    private static void HoldIn(Held h, Vector3 place, Vector3 up, float dt, bool pocketPin, bool freeAlong)
    {
        Rigidbody rb = h.rb;
        float step = Mathf.Max(dt, 1e-4f);
        Vector3 off = place - rb.worldCenterOfMass;
        if (freeAlong) off = Vector3.ProjectOnPlane(off, up);
        float lean = Quaternion.Angle(rb.rotation, h.upright);
        if (pocketPin)
        {
            lean = TiltFrom(rb, up);   // and the pocket's hexagon turns it about its axis as it will
            if (off.sqrMagnitude < QuietWithin * QuietWithin && lean <= PocketLean) return;   // the pocket has it
        }
        else if (off.sqrMagnitude < QuietWithin * QuietWithin && rb.linearVelocity.sqrMagnitude < QuietSpeed * QuietSpeed &&
                 rb.angularVelocity.sqrMagnitude < QuietSpeed * QuietSpeed && lean * Mathf.Deg2Rad < QuietTurn)
            return;
        Vector3 change = Vector3.ClampMagnitude(off / step, HoldPerStep) - rb.linearVelocity;
        if (freeAlong) change = Vector3.ProjectOnPlane(change, up);
        rb.AddForce(Vector3.ClampMagnitude(change, HoldPerStep), ForceMode.VelocityChange);
        if (!pocketPin) Turn(rb, h.upright, 1f / step, HoldPerStep, HoldPerStep);
        else if (lean > PocketLean) Turn(rb, StoodUp(rb, up), TiltGain, MaxTiltSpeed, MaxTiltPerStep);
    }

    // Turns `rb` towards `to`: `gain` x the angle left, at most `maxSpeed`, changed by at most `perStep` a step.
    private static void Turn(Rigidbody rb, Quaternion to, float gain, float maxSpeed, float perStep)
    {
        (to * Quaternion.Inverse(rb.rotation)).ToAngleAxis(out float deg, out Vector3 axis);
        if (deg > 180f) { deg = 360f - deg; axis = -axis; }
        Vector3 want = deg > 1e-3f && axis.sqrMagnitude > 1e-8f && !float.IsInfinity(axis.x)
            ? Vector3.ClampMagnitude(axis.normalized * (deg * Mathf.Deg2Rad * gain), maxSpeed)
            : Vector3.zero;
        rb.AddTorque(Vector3.ClampMagnitude(want - rb.angularVelocity, perStep), ForceMode.VelocityChange);
    }

    // The fastest a piece `height` over its place can be coming down and still be stopped in it. The magnet
    // changes its speed by at most PullInPerStep a step, less what gravity adds: faster than this it goes
    // through its place, is hauled back, and wobbles there without ever arriving (the old magnet's lesson).
    private static float MaxStoppableDescent(float height, float step, Vector3 up)
    {
        float gravityAlong = Mathf.Max(0f, -Vector3.Dot(Physics.gravity, up));
        float brake = Mathf.Max(1f, PullInPerStep / Mathf.Max(step, 1e-4f) - gravityAlong);
        return Mathf.Sqrt(2f * brake * Mathf.Max(0f, height));
    }

    // The one way a piece leaves the magnet: held[i] and everything above it, top first, each given back its
    // collisions with the rest and its gravity.
    private void ReleaseFrom(int i)
    {
        for (int k = held.Count - 1; k >= i; k--)
        {
            Held h = held[k];
            held.RemoveAt(k);
            foreach (Held other in held) Mute(h, other, false);
            if ((object)h.rb != null) HeldBy.Remove(h.rb);
            if (h.rb == null) continue;   // destroyed
            h.rb.useGravity = h.hadGravity;
            if (!h.rb.isKinematic) h.rb.WakeUp();
        }
    }

    private static void Mute(Held a, Held b, bool ignore)
    {
        foreach (Collider ca in a.solid)
        {
            if (!Live(ca)) continue;
            foreach (Collider cb in b.solid)
                if (Live(cb)) Physics.IgnoreCollision(ca, cb, ignore);
        }
    }

    // IgnoreCollision errors on a destroyed, disabled or inactive collider.
    private static bool Live(Collider c) => c != null && c.enabled && c.gameObject.activeInHierarchy;

    // Drop the entries of pieces or goals that are gone (match loads come and go).
    private static void Forget()
    {
        var gone = new List<Rigidbody>();
        foreach (KeyValuePair<Rigidbody, GoalStack> e in HeldBy) if (e.Key == null || e.Value == null) gone.Add(e.Key);
        foreach (Rigidbody rb in gone) HeldBy.Remove(rb);
    }

    // --- The count -----------------------------------------------------------------------------------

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

    // Is `piece` in place on `below` and moving WITH it: a stack being tipped as one, as a robot rolls onto it.
    // InPlaceOn's test, but "at rest" is against `below`'s own motion there, not the ground's. IntakePull takes
    // such a piece in with the one it catches (AiPieceProbe 12-13: at the catch the pin sat 0.01 from its place
    // in the cup, leaning 1 deg from it, while the stack tipped at 5 u/s).
    public static bool RidesOn(Rigidbody piece, Rigidbody below)
    {
        if (piece == null || below == null) return false;
        Kind belowKind = KindOf(below);
        if (!Nests(KindOf(piece), belowKind)) return false;
        Vector3 axis = StandingAxis(below, Vector3.up), rel = piece.worldCenterOfMass - below.worldCenterOfMass;
        float height = Vector3.Dot(rel, axis) - NestedHeight(belowKind);
        return height <= HeightWithin && height >= -DeeperWithin && Vector3.ProjectOnPlane(rel, axis).magnitude <= NestedOffWithin
            && TiltFrom(piece, axis) <= TiltWithin
            && (piece.linearVelocity - below.GetPointVelocity(piece.worldCenterOfMass)).sqrMagnitude <= RidesWithin * RidesWithin;
    }

    // u/s a piece riding on another may move against it there: the place, lean and offset already say it is in it
    // (AiPieceProbe 12-13: at 1, one stack in four left its pin behind; at 3, none of the four).
    private const float RidesWithin = 3f;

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
        Gizmos.DrawWireSphere(stackAnchor.position + stackAnchor.up * (PinInPocket + CatchAbove), CatchAcross);   // the funnel's mouth
    }
#endif
}
