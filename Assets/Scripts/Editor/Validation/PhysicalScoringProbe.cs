using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

// PROBE: CAN REAL COLLIDERS HOLD SCORED PIECES WITHOUT THE MAGNETS? Built 2026-12-05 for Connor, who
// wants the goal and cup magnets gone ("just use the colliders we made for them to score"). Step 1 of
// that plan: measure before anything in the game changes. Asserts nothing; prints one block per
// collider variant to the log and to Logs/PhysicalScoringProbe.txt.
//
// Runs on SampleScene's own neutral goal and pieces, in edit mode, stepped by hand. NO magnet is ever
// stepped, so neither magnet acts. A variant changes the colliders IN MEMORY only: the scene is
// reopened from disk for every variant and never saved.
//
// Per variant:
//   - where a piece comes to rest when LOWERED gently (1 u/s, held upright): a pin in the empty pocket,
//     a cup on that pin (both ways up, and turned 30 degrees about its axis), a pin in that cup, a pin
//     on a pin, a cup on the empty pocket;
//   - 72 DROPS from rest: 3 targets x let go 1.0 / 3.2 above the seat x 0 / 0.1 / 0.2 off centre x
//     tilt 0 / 10 degrees x both ways up. 3.2 is where the AI lets go; it arrives at about 25 u/s;
//   - a five-piece stack left alone for 10 s, then hit at its third piece by a box at 3 and 9 u/s;
//   - a pin that turns solid INSIDE the stack top, as the intake's 0.15 s drop ghost can make it;
//   - rough cost per physics step.
// Drop codes: S seated (on the axis, upright, at its lowered height), C on the goal but not in place,
// M off the goal, X clipped (overlapping something by more than two walls, or lower than the shapes
// allow). A '*' means the pieces underneath were knocked.
// Env: ROBOSIM_PROBE_VARIANT=V0,V3s runs only those.
// Its rig (Setup with AsSaved, Lower, DropOne, LowerThenRelease) is also what PhysicalScoringValidation
// checks the shipped colliders with.
public static class PhysicalScoringProbe
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Physical Scoring", Run);

    internal const float Dt = ValidationUtil.StepSeconds;
    private const string ReportPath = "Logs/PhysicalScoringProbe.txt";
    private const float LowerSpeed = 1f;       // u/s: a careful hand
    private const float QuietMove = 0.0005f;   // per step = 0.05 u/s
    private const float QuietTurn = 0.05f;     // degrees per step = 5 deg/s
    internal const float ClipDepth = 0.02f;    // two 0.01 walls
    private static readonly Vector3 ParkAt = new Vector3(0f, -400f, 0f);

    internal struct Variant
    {
        public string name, label;
        public CollisionDetectionMode mode;
        public float wall;
        public bool solidPins;
        public bool loftPocket, loftCups;   // V5: inner surfaces lofted from the DRAWN mesh (see Loft)
        public bool funnel;                 // V6: pocket = the wider of today's collider and the mesh, rim chamfer included
        public bool asSaved;                // the scene's own colliders and collision modes, untouched (PhysicalScoringValidation)
        public int iterations;              // solver position iterations per piece (velocity = 1/6 of it); 0 = the project's 6/1
    }

    // One physics step as Play takes it: the goal's magnet first (GoalStack.StepPull, its FixedUpdate in Play), then
    // the simulation. PullOff leaves the magnet out, to see what the colliders do on their own. Parking, posing or
    // restoring a piece lets the magnet go of it (and of what it holds above it) first, as an intake taking it does.
    internal static bool PullOff;
    private static GoalStack pullGoal;
    internal static void Step()
    {
        if (!PullOff && pullGoal != null) pullGoal.StepPull(Dt);
        Physics.Simulate(Dt);
    }

    internal static readonly Variant AsSaved = new Variant { name = "saved", label = "the scene as saved", asSaved = true };

    private static readonly Variant[] Variants =
    {
        new Variant { name = "V0", label = "as shipped: 0.01 walls, Discrete", mode = CollisionDetectionMode.Discrete },
        new Variant { name = "V1", label = "0.01 walls, ContinuousSpeculative", mode = CollisionDetectionMode.ContinuousSpeculative },
        new Variant { name = "V2", label = "0.01 walls, ContinuousDynamic", mode = CollisionDetectionMode.ContinuousDynamic },
        // 12-07 (StackLoadProbe): Speculative pieces with 12/2 solver iterations hold a pressed stack together.
        new Variant { name = "V1i", label = "0.01 walls, ContinuousSpeculative, 12/2 solver iterations on the pieces",
                      mode = CollisionDetectionMode.ContinuousSpeculative, iterations = 12 },
        new Variant { name = "V3s", label = "cup + pocket walls 0.04 (grown outward), solid pins, ContinuousSpeculative",
                      mode = CollisionDetectionMode.ContinuousSpeculative, wall = 0.04f, solidPins = true },
        new Variant { name = "V3d", label = "cup + pocket walls 0.04 (grown outward), solid pins, ContinuousDynamic",
                      mode = CollisionDetectionMode.ContinuousDynamic, wall = 0.04f, solidPins = true },
        new Variant { name = "V4s", label = "cup + pocket walls 0.08 (grown outward), solid pins, ContinuousSpeculative",
                      mode = CollisionDetectionMode.ContinuousSpeculative, wall = 0.08f, solidPins = true },
        new Variant { name = "V4d", label = "cup + pocket walls 0.08 (grown outward), solid pins, ContinuousDynamic",
                      mode = CollisionDetectionMode.ContinuousDynamic, wall = 0.08f, solidPins = true },
        // Connor 12-06, "probe mesh-matched first": the drawn goal flares into a funnel at the rim and the
        // drawn cup mouths are round and wider than the hexagon colliders.
        new Variant { name = "V5a", label = "goal pockets lofted from the drawn mesh (funnel lip), cups as shipped, ContinuousDynamic",
                      mode = CollisionDetectionMode.ContinuousDynamic, loftPocket = true },
        new Variant { name = "V5b", label = "goal pockets AND cup insides lofted from the drawn mesh, ContinuousDynamic",
                      mode = CollisionDetectionMode.ContinuousDynamic, loftPocket = true, loftCups = true },
        // V5 lost the funnel (the profile reader stopped at the chamfer's jump) and took the mesh's narrower
        // pocket bottom, so the pin rode 0.08 higher. V6 keeps today's pocket wherever it is wider and adds
        // only what the mesh has beyond it: the chamfer at the rim.
        new Variant { name = "V6", label = "today's colliders + the goal rim's funnel chamfer from the drawn mesh, ContinuousDynamic",
                      mode = CollisionDetectionMode.ContinuousDynamic, funnel = true },
    };

    // A piece's own axis (from its Bottom half to its Top half, as the collider names say) and one
    // direction across it, in its local frame. "A" = Top half up, "B" = turned over.
    internal struct Frame { public Vector3 axis, radial; }

    internal sealed class World
    {
        public GoalStack goal;
        public string goalName, fieldStart, loftReport = "";
        public Transform anchor;
        public Vector3 up, side, lean;
        public List<Collider> goalColliders, pocket;
        public Rigidbody[] pins, cups;
        public readonly Dictionary<Rigidbody, Frame> frames = new Dictionary<Rigidbody, Frame>();
        public readonly HashSet<Rigidbody> parked = new HashSet<Rigidbody>();
        public readonly Dictionary<Rigidbody, int> parkSlots = new Dictionary<Rigidbody, int>();
    }

    internal struct Rest
    {
        public float height, axisDist, tilt, depth;
        public int steps;
        public bool still;

        public override string ToString() =>
            $"{height:+0.000;-0.000} (off axis {axisDist:0.000}, tilt {tilt:0.0} deg, " +
            (still ? $"still after {steps * Dt:0.00} s" : "STILL MOVING after 3 s") +
            (depth > ClipDepth ? $", INSIDE something by {depth:0.000}" : "") + ")";
    }

    internal struct Drop
    {
        public string code;
        public float err, ax, tilt, depth, bounce;
        public int steps;
        public bool still, knocked;
    }

    internal struct Snap { public Rigidbody rb; public Vector3 pos, com; public Quaternion rot; }

    private static string Run()
    {
        string only = Environment.GetEnvironmentVariable("ROBOSIM_PROBE_VARIANT");
        HashSet<string> wanted = string.IsNullOrEmpty(only) ? null : new HashSet<string>(only.Split(','));
        var summary = new StringBuilder(
            "Physical scoring probe: magnets OFF, real colliders only. Heights are the piece's centre above the goal's pocket floor.\n" +
            "Drops: S seated, C on the goal but not in place, M off the goal, X clipped; * = pieces underneath knocked.\n");
        var detail = new StringBuilder();
        SimulationMode previous = Physics.simulationMode;
        try
        {
            foreach (Variant v in Variants)
            {
                if (wanted != null && !wanted.Contains(v.name)) continue;
                Stopwatch clock = Stopwatch.StartNew();
                detail.Append(RunVariant(v, summary));
                detail.AppendLine($"  ({clock.Elapsed.TotalSeconds:0} s of wall time)");
                detail.AppendLine();
            }
        }
        finally
        {
            Physics.simulationMode = previous;
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);   // discard every simulated pose
        }
        string report = summary + "\n" + detail;
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report);
        return report.TrimEnd();
    }

    private static string RunVariant(Variant v, StringBuilder summary)
    {
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        Physics.simulationMode = SimulationMode.Script;
        World w = Setup(v);
        for (int i = 0; i < 150; i++) Step();   // let the freshly loaded field fall asleep

        var sb = new StringBuilder($"=== {v.name}: {v.label} ===\n");
        sb.AppendLine($"  goal {w.goalName}. In it at the start of the saved field: {w.fieldStart}");
        sb.Append(w.loftReport);

        Rigidbody p0 = w.pins[0], p1 = w.pins[1], p2 = w.pins[2], pd = w.pins[3];
        Rigidbody c0 = w.cups[0], c1 = w.cups[1], cd = w.cups[2];
        float pocketTop = MaxUp(w.pocket, w.up);

        // --- A. Lowered gently ------------------------------------------------------------------
        Rest pinA = LowerAndPark(w, pd, false, 0f, pocketTop);
        Rest pinB = LowerAndPark(w, pd, true, 0f, pocketTop);
        Rest cupEmpty = LowerAndPark(w, cd, false, 0f, pocketTop);
        Rest base1 = Lower(w, p0, false, 0f, pocketTop);
        Snap[] t2 = Take(p0);
        float pinTop = MaxUp(Solid(p0), w.up);
        Rest cupA = LowerAndPark(w, cd, false, 0f, pinTop); Restore(w, t2);
        Rest cupB = LowerAndPark(w, cd, true, 0f, pinTop); Restore(w, t2);
        Rest cupA30 = LowerAndPark(w, cd, false, 30f, pinTop); Restore(w, t2);
        Rest cupB30 = LowerAndPark(w, cd, true, 30f, pinTop); Restore(w, t2);
        Rest pinOnPin = LowerAndPark(w, pd, false, 0f, pinTop); Restore(w, t2);
        Rest base2 = Lower(w, c0, false, 0f, pinTop);
        Snap[] t3 = Take(p0, c0);
        float cupTop = MaxUp(Solid(c0), w.up);
        Rest pinInCupA = LowerAndPark(w, pd, false, 0f, cupTop); Restore(w, t3);
        Rest pinInCupB = LowerAndPark(w, pd, true, 0f, cupTop); Restore(w, t3);

        sb.AppendLine("  Lowered gently:");
        sb.AppendLine($"    pin in the empty pocket   A {pinA}");
        sb.AppendLine($"                              B {pinB}");
        sb.AppendLine($"    cup on that pin           A {cupA}   = {cupA.height - base1.height:+0.000} above the pin");
        sb.AppendLine($"                              B {cupB}   = {cupB.height - base1.height:+0.000} above the pin");
        sb.AppendLine($"      turned 30 deg           A {cupA30}");
        sb.AppendLine($"                              B {cupB30}");
        sb.AppendLine($"    pin in that cup           A {pinInCupA}   = {pinInCupA.height - base2.height:+0.000} above the cup");
        sb.AppendLine($"                              B {pinInCupB}   = {pinInCupB.height - base2.height:+0.000} above the cup");
        sb.AppendLine($"    pin on a pin                {pinOnPin}");
        sb.AppendLine($"    cup on the empty pocket     {cupEmpty}");

        // --- B. Drops ---------------------------------------------------------------------------
        var all = new List<Drop>();
        var aiLike = new StringBuilder();
        Stopwatch dropClock = Stopwatch.StartNew();
        int dropSteps = 0;
        DropSet(w, sb, "pin into the empty pocket", pd, new Snap[0], pinA.height, pinB.height, all, aiLike, ref dropSteps);
        DropSet(w, sb, "cup onto a seated pin", cd, t2, cupA.height, cupB.height, all, aiLike, ref dropSteps);
        DropSet(w, sb, "pin into a cup on a pin", pd, t3, pinInCupA.height, pinInCupB.height, all, aiLike, ref dropSteps);
        double dropMs = dropClock.Elapsed.TotalMilliseconds / Mathf.Max(1, dropSteps);

        // --- C. A five-piece stack, left alone ---------------------------------------------------
        ParkAll(w);
        Restore(w, t3);
        Rest s3 = Lower(w, p1, false, 0f, MaxUp(Solid(c0), w.up));
        Rest s4 = Lower(w, c1, false, 0f, MaxUp(Solid(p1), w.up));
        Rest s5 = Lower(w, p2, false, 0f, MaxUp(Solid(c1), w.up));
        Rigidbody[] stack = { p0, c0, p1, c1, p2 };
        Snap[] t5 = Take(stack);
        var path = new float[5];
        var turned = new float[5];
        Stopwatch stillClock = new Stopwatch();
        for (int i = 0; i < 1000; i++)
        {
            Vector3[] pos = stack.Select(rb => rb.worldCenterOfMass).ToArray();
            Quaternion[] rot = stack.Select(rb => rb.rotation).ToArray();
            if (i == 800) stillClock.Start();
            Step();
            for (int k = 0; k < 5; k++)
            {
                path[k] += (stack[k].worldCenterOfMass - pos[k]).magnitude;
                turned[k] += Quaternion.Angle(rot[k], stack[k].rotation);
            }
        }
        double stillMs = stillClock.Elapsed.TotalMilliseconds / 200.0;
        int asleep = stack.Count(rb => rb.IsSleeping());
        sb.AppendLine("  Five-piece stack (pin, cup, pin, cup, pin, all A), lowered gently, heights: " +
                      string.Join("  ", new[] { base1, base2, s3, s4, s5 }.Select(r => $"{r.height:+0.000}")));
        sb.AppendLine("    left 10 s: moved " + string.Join(" ", path.Select(p => $"{p:0.000}")) +
                      " u, turned " + string.Join(" ", turned.Select(t => $"{t:0.0}")) + $" deg, asleep {asleep}/5");

        // --- D. Bumped -------------------------------------------------------------------------
        string bump3 = Bump(w, stack, t5, 3f, out double bumpMs, out int inPlace3);
        string bump9 = Bump(w, stack, t5, 9f, out _, out int inPlace9);
        sb.AppendLine($"    {bump3}");
        sb.AppendLine($"    {bump9}");

        // --- E. Turning solid inside the stack top ------------------------------------------------
        string ghost2 = GhostInside(w, pd, t3, pinInCupA.height, 0.2f, out string g2);
        string ghost5 = GhostInside(w, pd, t3, pinInCupA.height, 0.5f, out string g5);
        sb.AppendLine("  A pin let go with its colliders off for 0.15 s (the intake's drop ghost), turning solid inside the cup:");
        sb.AppendLine($"    {ghost2}");
        sb.AppendLine($"    {ghost5}");

        // --- F. Lowered into the goal, then let go (Connor's v3 technique, 12-06) -------------------
        sb.AppendLine("  Lowered upright into place at 1 u/s until it stops, THEN let go (a real v3 lowers the held stack");
        sb.AppendLine("  into the goal, then outtakes while the cascade lifts). stiff = the robot does not give sideways;");
        sb.AppendLine("  gives = the shapes can push it sideways. Off centre:   " +
                      string.Join("  ", LowerOffs.Select(o => $"{o:0.00}")));
        var lowered = new StringBuilder();
        LowerSet(w, sb, "pin into the empty pocket ", pd, new Snap[0], pinA.height, pocketTop, lowered);
        LowerSet(w, sb, "cup onto a seated pin     ", cd, t2, cupA.height, pinTop, lowered);
        LowerSet(w, sb, "pin into a cup on a pin   ", pd, t3, pinInCupA.height, cupTop, lowered);

        // --- G. Where the colliders sit against the meshes you see -----------------------------------
        sb.Append(Profiles(w, pd, cd));

        sb.AppendLine($"  Step cost (rough, editor): {dropMs:0.00} ms during drops, {bumpMs:0.00} ms while bumped, " +
                      $"{stillMs:0.00} ms with the stack at rest");

        int S = all.Count(d => d.code == "S"), C = all.Count(d => d.code == "C");
        string cost = $" | step ms: drops {dropMs:0.00}, bumped {bumpMs:0.00}, at rest {stillMs:0.00}";
        int M = all.Count(d => d.code == "M"), X = all.Count(d => d.code == "X");
        summary.AppendLine(
            $"{v.name,-4} drops S{S,3} C{C,3} M{M,3} X{X,3} | flipped cup {cupB.height - cupA.height:+0.000;-0.000} vs right way up | " +
            $"stack 10 s: moved <= {path.Max():0.000}, asleep {asleep}/5 | bumped 3 u/s: {inPlace3}/5 in place, 9 u/s: {inPlace9}/5 | " +
            $"ghost inside 0.2: {g2}, 0.5: {g5} | AI-like (3.2 up, 0.2 off):{aiLike}| lowered then let go, " +
            $"widest off centre that seats (stiff/gives): {lowered}{cost}");
        return sb.ToString();
    }

    // --- Setting up -------------------------------------------------------------------------------

    internal static World Setup(Variant v)
    {
        GoalStack goal = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude)
            .Where(g => g.stackAnchor != null && g.name.Contains("Neutral")).OrderBy(g => g.name).FirstOrDefault();
        if (goal == null) throw new InvalidOperationException("SampleScene has no neutral goal with a stack anchor.");

        var w = new World { goal = goal, goalName = goal.name, anchor = goal.stackAnchor };
        pullGoal = goal;
        w.up = w.anchor.up;
        w.side = Vector3.ProjectOnPlane(Vector3.right, w.up).normalized;
        w.lean = Vector3.Cross(w.up, w.side).normalized;
        w.goalColliders = goal.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();
        w.pocket = w.goalColliders.Where(c => c.name.StartsWith("GoalWall_Inner_Pocket")).ToList();
        if (w.pocket.Count == 0) throw new InvalidOperationException($"{goal.name} has no GoalWall_Inner_Pocket colliders.");

        List<Rigidbody> pieces = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(rb => GamePiece.IsPiece(rb.gameObject) && !rb.isKinematic).OrderBy(rb => rb.name).ToList();

        var starts = new List<string>();
        foreach (Rigidbody rb in pieces)
        {
            Vector3 com = rb.worldCenterOfMass;
            float ax = AxisDist(w, com), h = Vector3.Dot(com - w.anchor.position, w.up);
            if (ax < 0.3f && h > -0.5f && h < 4f) starts.Add($"{rb.name} at {h:+0.000} (off axis {ax:0.000})");
        }
        w.fieldStart = starts.Count == 0 ? "nothing" : string.Join(", ", starts);

        // Clear the goal's surroundings, then take the probe's own pieces from elsewhere on the field.
        foreach (Rigidbody rb in pieces) if (AxisDist(w, rb.worldCenterOfMass) < 3f) Park(w, rb);
        w.pins = pieces.Where(rb => rb.name.StartsWith("Pin") && !w.parked.Contains(rb)).Take(4).ToArray();
        w.cups = pieces.Where(rb => rb.name.StartsWith("Cup") && !w.parked.Contains(rb)).Take(3).ToArray();
        if (w.pins.Length < 4 || w.cups.Length < 3) throw new InvalidOperationException("Not enough loose pins and cups on the field.");
        foreach (Rigidbody rb in Probe(w)) w.frames[rb] = FrameOf(rb);

        if (v.asSaved) TestRobot.WakePieces();   // what Play gives each piece as it starts: its solver iterations
        else foreach (Rigidbody rb in pieces) rb.collisionDetectionMode = v.mode;
        if (v.iterations > 0)
            foreach (Rigidbody rb in pieces) { rb.solverIterations = v.iterations; rb.solverVelocityIterations = v.iterations / 6; }
        if (v.wall > 0f)
        {
            ThickenRing(w.pocket.OfType<BoxCollider>(), w.anchor.position, w.up, v.wall);
            foreach (Rigidbody cup in w.cups)
            {
                List<BoxCollider> walls = Boxes(cup, "CupWall_");
                Vector3 middle = Vector3.zero;
                foreach (BoxCollider b in walls) middle += Centre(b);
                middle /= walls.Count;
                ThickenRing(walls, middle, cup.transform.TransformDirection(w.frames[cup].axis), v.wall);
            }
        }
        if (v.solidPins) foreach (Rigidbody pin in w.pins) MakeSolid(pin);
        if (v.loftPocket || v.loftCups || v.funnel) w.loftReport = LoftFromMesh(w, goal, v);
        if (!v.asSaved) w.loftReport += AxialFit(w);
        Physics.SyncTransforms();
        foreach (Rigidbody rb in Probe(w)) { rb.ResetCenterOfMass(); rb.ResetInertiaTensor(); }
        ParkAll(w);
        return w;
    }

    private static Frame FrameOf(Rigidbody rb)
    {
        List<BoxCollider> all = Boxes(rb, rb.name.StartsWith("Cup") ? "CupWall_" : "PinCollider_");
        List<BoxCollider> top = all.Where(b => b.name.Contains("_Top_")).ToList();
        List<BoxCollider> bottom = all.Where(b => !b.name.Contains("_Top_")).ToList();
        if (top.Count == 0 || bottom.Count == 0)
            throw new InvalidOperationException($"{rb.name}: cannot find its two collider halves.");
        Vector3 tc = Mean(top), bc = Mean(bottom);
        Vector3 axis = (tc - bc).normalized;
        Vector3 radial = Vector3.ProjectOnPlane(Centre(top[0]) - tc, axis).normalized;
        return new Frame { axis = rb.transform.InverseTransformDirection(axis), radial = rb.transform.InverseTransformDirection(radial) };
    }

    // Grow each thin panel to `wall` on its OUTWARD side (away from `axisPoint` along `axisDir`), so
    // the face a pin touches stays exactly where it is, and widen it enough that neighbours meet at
    // the corners: a regular hexagon's outer faces meet if each panel grows by 2 x tan(30) x wall.
    private static void ThickenRing(IEnumerable<BoxCollider> panels, Vector3 axisPoint, Vector3 axisDir, float wall)
    {
        foreach (BoxCollider b in panels)
        {
            Vector3 s = b.transform.lossyScale;
            float sx = Mathf.Abs(s.x), sy = Mathf.Abs(s.y);
            float now = b.size.y * sy;
            if (now >= wall) continue;
            Vector3 radial = Vector3.ProjectOnPlane(Centre(b) - axisPoint, axisDir).normalized;
            float outward = Mathf.Sign(Vector3.Dot(b.transform.up, radial));
            b.center += Vector3.up * (outward * (wall - now) * 0.5f / sy);
            b.size = new Vector3(b.size.x + (1.155f * wall + 0.03f) / sx, wall / sy, b.size.z);
        }
    }

    // --- V5: colliders lofted from the drawn mesh ---------------------------------------------------
    //
    // Measure the drawn mesh's INNER radius up the axis (the innermost of 24 rays at each height, i.e.
    // what a tip meets first), turn that profile into a few straight bands, and build each band as a
    // ring of LoftSides thin panels whose inner FACES sit on the measured radius. Each panel is as wide
    // as the chord at the band's wide end, plus the thickness: that closes the corners at the wide end,
    // and at the narrow end the extra width sits behind the neighbour's face, never in front of it.
    private const int LoftSides = 12;
    private const float LoftWall = 0.01f;          // the shipped panels' thickness: change the SHAPE only
    private const float LoftStep = 0.02f;          // profile sample spacing
    private const float LoftBandDr = 0.04f;        // a band's radius may change this much at most
    private const float LoftFit = 0.004f;          // ...and stray this far from the samples it spans

    private static string LoftFromMesh(World w, GoalStack goal, Variant v)
    {
        var sb = new StringBuilder();
        var temps = new List<GameObject>();
        try
        {
            if (v.funnel)
            {
                List<Collider> mesh = MeshColliders(goal.transform, temps);
                List<Vector2> meshProf = InnerProfile(mesh, w.anchor.position, w.up, 0.01f, 1.4f, true, 1f, 0.45f, 0.005f);
                List<Vector2> colProf = InnerProfile(w.pocket, w.anchor.position, w.up, 0.01f, 1.4f, true, 1f, 0.45f, 0.005f);
                var prof = new List<Vector2>();
                foreach (Vector2 m in meshProf)
                {
                    float r = m.y;
                    if (m.x <= colProf[colProf.Count - 1].x) r = Mathf.Max(r, Interp(colProf, m.x));
                    if (prof.Count > 0) r = Mathf.Max(r, prof[prof.Count - 1].y);
                    prof.Add(new Vector2(m.x, r));
                }
                foreach (Collider c in w.pocket) c.enabled = false;
                PhysicsMaterial mat = w.pocket[0].sharedMaterial;
                List<Collider> made = Loft(goal.transform, w.anchor.position, w.up, prof, mat, "GoalFunnel");
                w.goalColliders = w.goalColliders.Where(c => !w.pocket.Contains(c)).Concat(made).ToList();
                w.pocket = made;
                sb.AppendLine("  Rim of the drawn pocket (height above floor : radius): " +
                              string.Join(" ", meshProf.Where(p => p.x > 0.6f).Select(p => $"{p.x:0.000}:{p.y:0.000}")));
                sb.AppendLine($"  Today's pocket collider ends at {colProf[colProf.Count - 1].x:0.000} (flats {colProf[colProf.Count - 1].y:0.000}). " +
                              $"Funnel pocket: {made.Count} panels, bands " + string.Join(" ", Bands(prof).Select(p => $"{p.x:0.00}:{p.y:0.000}")));
            }
            if (v.loftPocket)
            {
                List<Collider> mesh = MeshColliders(goal.transform, temps);
                float floor = Vector3.Dot(w.anchor.position, w.up);
                List<Vector2> prof = InnerProfile(mesh, w.anchor.position, w.up, 0.01f, 1.4f, true);
                foreach (Collider c in w.pocket) c.enabled = false;
                PhysicsMaterial mat = w.pocket[0].sharedMaterial;
                List<Collider> made = Loft(goal.transform, w.anchor.position, w.up, prof, mat, "GoalLoft");
                w.goalColliders = w.goalColliders.Where(c => !w.pocket.Contains(c)).Concat(made).ToList();
                w.pocket = made;
                sb.AppendLine($"  Pocket lofted from the mesh: {made.Count} panels, profile (height above floor : radius) " +
                              string.Join(" ", Bands(prof).Select(p => $"{p.x:0.00}:{p.y:0.000}")));
            }
            if (v.loftCups)
            {
                foreach (Rigidbody cup in w.cups)
                {
                    List<Collider> mesh = MeshColliders(cup.transform, temps);
                    Vector3 axis = cup.transform.TransformDirection(w.frames[cup].axis);
                    Vector3 waist = Mean(Boxes(cup, "CupWall_"));
                    PhysicsMaterial mat = Boxes(cup, "CupWall_")[0].sharedMaterial;
                    int panels = 0;
                    string halves = "";
                    foreach (float sign in new[] { 1f, -1f })
                    {
                        List<Vector2> prof = InnerProfile(mesh, waist, axis * sign, 0.03f, 1.0f, false);
                        panels += Loft(cup.transform, waist, axis * sign, prof, mat, sign > 0 ? "CupLoft_Top" : "CupLoft_Bottom").Count;
                        halves += (sign > 0 ? " top " : " bottom ") + string.Join(" ", Bands(prof).Select(p => $"{p.x:0.00}:{p.y:0.000}"));
                    }
                    foreach (BoxCollider b in Boxes(cup, "CupWall_")) b.enabled = false;
                    if (cup == w.cups[0])
                        sb.AppendLine($"  Cup insides lofted from the mesh: {panels} panels per cup (was 12 walls + floor); " +
                                      $"profile from the floor (height : radius){halves}");
                }
            }
        }
        finally
        {
            foreach (GameObject t in temps) Object.DestroyImmediate(t);
        }
        return sb.ToString();
    }

    // (height along `axis` from `centre`, innermost radius) every LoftStep from `from`, until the rays stop
    // finding the surface or it jumps outward (the rim is behind us). `widening`: never let it narrow on
    // the way up — a pocket only opens; noise must not make a ledge.
    private static List<Vector2> InnerProfile(List<Collider> mesh, Vector3 centre, Vector3 axis, float from, float to, bool widening,
                                              float jump = 0.05f, float maxR = 1f, float step = LoftStep)
    {
        Vector3 across = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.right)) < 0.9f ? Vector3.right : Vector3.forward).normalized;
        var prof = new List<Vector2>();
        for (float h = from; h <= to; h += step)
        {
            Vector3 at = centre + axis * h;
            float lo = float.MaxValue;
            int hits = 0;
            for (int i = 0; i < 24; i++)
            {
                var ray = new Ray(at, Quaternion.AngleAxis(15f * i, axis) * across);
                float best = float.MaxValue;
                foreach (Collider c in mesh) if (c.Raycast(ray, out RaycastHit hit, 1f)) best = Mathf.Min(best, hit.distance);
                if (best == float.MaxValue) continue;
                lo = Mathf.Min(lo, best);
                hits++;
            }
            if (hits < 20 || lo > maxR) break;
            if (prof.Count > 0 && lo - prof[prof.Count - 1].y > jump) break;
            if (widening && prof.Count > 0) lo = Mathf.Max(lo, prof[prof.Count - 1].y);
            prof.Add(new Vector2(h, lo));
        }
        if (prof.Count < 2) throw new InvalidOperationException("Loft: the drawn mesh gave no inner profile.");
        return prof;
    }

    private static float Interp(List<Vector2> prof, float h)
    {
        if (h <= prof[0].x) return prof[0].y;
        for (int i = 1; i < prof.Count; i++)
            if (h <= prof[i].x) return Mathf.Lerp(prof[i - 1].y, prof[i].y, (h - prof[i - 1].x) / (prof[i].x - prof[i - 1].x));
        return prof[prof.Count - 1].y;
    }

    // Does each piece's collider sit where its drawn mesh is, ALONG the axis? Extents measured from the
    // middle of the collider walls; for a cup, also where the mesh's inside is narrowest (its floor).
    private static string AxialFit(World w)
    {
        var sb = new StringBuilder("  Along the axis, from the middle of the collider walls (+ = the end the colliders call Top):\n");
        foreach (Rigidbody rb in Probe(w))
        {
            bool isCup = rb.name.StartsWith("Cup");
            List<BoxCollider> walls = Boxes(rb, isCup ? "CupWall_" : "PinCollider_");
            Vector3 mid = Mean(walls), axis = rb.transform.TransformDirection(w.frames[rb].axis);
            float cLo = float.MaxValue, cHi = float.MinValue, mLo = float.MaxValue, mHi = float.MinValue;
            foreach (BoxCollider b in walls)
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.transform.TransformPoint(b.center + Vector3.Scale(b.size * 0.5f,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
                    float d = Vector3.Dot(corner - mid, axis);
                    cLo = Mathf.Min(cLo, d); cHi = Mathf.Max(cHi, d);
                }
            foreach (MeshFilter mf in rb.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                foreach (Vector3 vtx in mf.sharedMesh.vertices)
                {
                    float d = Vector3.Dot(mf.transform.TransformPoint(vtx) - mid, axis);
                    mLo = Mathf.Min(mLo, d); mHi = Mathf.Max(mHi, d);
                }
            }
            string extra = "";
            if (isCup)
            {
                var temps = new List<GameObject>();
                try
                {
                    List<Collider> mesh = MeshColliders(rb.transform, temps);
                    Vector3 across = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.right)) < 0.9f ? Vector3.right : Vector3.forward).normalized;
                    float bestR = float.MaxValue, bestH = 0f;
                    for (float h = -0.5f; h <= 0.5f; h += 0.01f)
                    {
                        float hi = 0f; int hits = 0;
                        for (int i = 0; i < 24; i++)
                        {
                            var ray = new Ray(mid + axis * h, Quaternion.AngleAxis(15f * i, axis) * across);
                            float best = float.MaxValue;
                            foreach (Collider c in mesh) if (c.Raycast(ray, out RaycastHit hit, 1f)) best = Mathf.Min(best, hit.distance);
                            if (best == float.MaxValue) continue;
                            hi = Mathf.Max(hi, best); hits++;
                        }
                        if (hits >= 20 && hi < bestR) { bestR = hi; bestH = h; }
                    }
                    extra = $"; the drawn inside is narrowest (outermost of 24 rays {bestR:0.000}) at {bestH:+0.00;-0.00}";
                }
                finally { foreach (GameObject t in temps) Object.DestroyImmediate(t); }
            }
            sb.AppendLine($"    {rb.name,-22} colliders {cLo:+0.000;-0.000} to {cHi:+0.000;-0.000}, drawn mesh {mLo:+0.000;-0.000} to {mHi:+0.000;-0.000}{extra}");
        }
        return sb.ToString();
    }

    // The profile cut into straight bands: greedy, each as long as it can be within LoftBandDr / LoftFit.
    private static List<Vector2> Bands(List<Vector2> prof)
    {
        var ends = new List<Vector2> { prof[0] };
        int start = 0;
        while (start < prof.Count - 1)
        {
            int end = start + 1;
            for (int j = start + 2; j < prof.Count; j++)
            {
                if (Mathf.Abs(prof[j].y - prof[start].y) > LoftBandDr) break;
                bool fits = true;
                for (int k = start + 1; k < j && fits; k++)
                {
                    float t = (prof[k].x - prof[start].x) / (prof[j].x - prof[start].x);
                    fits = Mathf.Abs(Mathf.Lerp(prof[start].y, prof[j].y, t) - prof[k].y) <= LoftFit;
                }
                if (!fits) break;
                end = j;
            }
            ends.Add(prof[end]);
            start = end;
        }
        return ends;
    }

    private static List<Collider> Loft(Transform parent, Vector3 centre, Vector3 axis, List<Vector2> prof, PhysicsMaterial mat, string name)
    {
        List<Vector2> ends = Bands(prof);
        Vector3 across = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.right)) < 0.9f ? Vector3.right : Vector3.forward).normalized;
        float half = Mathf.PI / LoftSides;
        var made = new List<Collider>();
        for (int b = 0; b + 1 < ends.Count; b++)
        {
            Vector2 a = ends[b], z = ends[b + 1];
            float width = 2f * (Mathf.Max(a.y, z.y) + LoftWall) * Mathf.Tan(half) + 0.004f;
            for (int k = 0; k < LoftSides; k++)
            {
                Vector3 n = Quaternion.AngleAxis(360f / LoftSides * k, axis) * across;
                Vector3 p0 = centre + axis * a.x + n * a.y, p1 = centre + axis * z.x + n * z.y;
                Vector3 slant = (p1 - p0).normalized;
                Vector3 face = Vector3.ProjectOnPlane(n, slant).normalized;   // the panel's outward normal
                var go = new GameObject($"{name}_{b}_{k}");
                go.transform.SetParent(parent, true);
                go.transform.SetPositionAndRotation((p0 + p1) * 0.5f + face * (LoftWall * 0.5f), Quaternion.LookRotation(slant, face));
                Vector3 s = go.transform.lossyScale;
                var box = go.AddComponent<BoxCollider>();
                box.size = new Vector3(width / Mathf.Abs(s.x), LoftWall / Mathf.Abs(s.y), ((p1 - p0).magnitude + 0.01f) / Mathf.Abs(s.z));
                box.sharedMaterial = mat;
                made.Add(box);
            }
        }
        return made;
    }

    private static readonly int[] BoxTris =
        { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 };

    // Each pin half becomes ONE convex hull of its six panels' corners: the same outer surface, now
    // solid. Nothing ever goes inside a pin, so it does not need to be hollow.
    private static void MakeSolid(Rigidbody pin)
    {
        List<BoxCollider> panels = Boxes(pin, "PinCollider_");
        foreach (bool topHalf in new[] { false, true })
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            foreach (BoxCollider b in panels.Where(p => p.name.Contains("_Top_") == topHalf))
            {
                int first = verts.Count;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.size * 0.5f,
                        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    verts.Add(pin.transform.InverseTransformPoint(b.transform.TransformPoint(corner)));
                }
                foreach (int t in BoxTris) tris.Add(first + t);
            }
            var mesh = new Mesh { name = pin.name + (topHalf ? "_HullTop" : "_HullBottom") };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            var holder = new GameObject(topHalf ? "PinHull_Top" : "PinHull_Bottom");
            holder.transform.SetParent(pin.transform, false);
            var hull = holder.AddComponent<MeshCollider>();
            hull.convex = true;
            hull.sharedMesh = mesh;
            hull.sharedMaterial = panels[0].sharedMaterial;
        }
        foreach (BoxCollider b in panels) b.enabled = false;
    }

    // --- Lowering, dropping, bumping --------------------------------------------------------------

    internal static Rest LowerAndPark(World w, Rigidbody rb, bool flipped, float roll, float targetTop)
    {
        Rest r = Lower(w, rb, flipped, roll, targetTop);
        Park(w, rb);
        return r;
    }

    // Upright over the axis, bottom 0.05 above `targetTop`, then down at 1 u/s (no spin) until
    // something stops it; then let go and wait for everything to be still.
    internal static Rest Lower(World w, Rigidbody rb, bool flipped, float roll, float targetTop)
    {
        Unpark(w, rb);
        Pose(w, rb, flipped, roll, 0f, w.anchor.position + w.up * (targetTop - Vector3.Dot(w.anchor.position, w.up) + 3f));
        float shift = MinUp(Solid(rb), w.up) - (targetTop + 0.05f);
        rb.transform.position -= w.up * shift;
        Physics.SyncTransforms();
        int blocked = 0;
        for (int i = 0; i < 400 && blocked < 3; i++)
        {
            Vector3 before = rb.worldCenterOfMass;
            rb.linearVelocity = -w.up * LowerSpeed;
            rb.angularVelocity = Vector3.zero;
            Step();
            float went = Vector3.Dot(before - rb.worldCenterOfMass, w.up);
            blocked = went < 0.3f * LowerSpeed * Dt ? blocked + 1 : 0;
        }
        int steps = RunUntilQuiet(Active(w), 300, out bool still, null);
        return new Rest
        {
            height = Height(w, rb), axisDist = AxisDist(w, rb.worldCenterOfMass), tilt = Tilt(w, rb),
            steps = steps, still = still, depth = MaxPenetration(Solid(rb), OthersOf(w, rb)),
        };
    }

    private static void DropSet(World w, StringBuilder sb, string title, Rigidbody piece, Snap[] under,
                                float seatA, float seatB, List<Drop> all, StringBuilder aiLike, ref int steps)
    {
        var rows = new List<string>();
        var drops = new List<Drop>();
        foreach (float height in new[] { 1.0f, 3.2f })
            foreach (float off in new[] { 0f, 0.1f, 0.2f })
            {
                var line = new StringBuilder($"      {height:0.0} up, {off:0.0} off    ");
                foreach (float tilt in new[] { 0f, 10f })
                {
                    foreach (bool flip in new[] { false, true })
                    {
                        Drop d = DropOne(w, piece, under, flip ? seatB : seatA, flip, height, off, tilt);
                        drops.Add(d);
                        steps += d.steps;
                        line.Append($"{d.code + (d.knocked ? "*" : " "),-3}");
                        if (height > 3f && off > 0.15f) aiLike.Append(d.code);
                    }
                    line.Append("   ");
                }
                rows.Add(line.ToString().TrimEnd());
            }
        aiLike.Append(' ');
        all.AddRange(drops);

        sb.AppendLine($"  Drops: {title} (seat A {seatA:+0.000}, B {seatB:+0.000}): " +
                      $"S {drops.Count(d => d.code == "S")}  C {drops.Count(d => d.code == "C")}  " +
                      $"M {drops.Count(d => d.code == "M")}  X {drops.Count(d => d.code == "X")}  " +
                      $"pieces underneath knocked {drops.Count(d => d.knocked)}");
        sb.AppendLine("                          tilt 0: A  B     tilt 10: A  B");
        foreach (string r in rows) sb.AppendLine(r);
        List<Drop> seated = drops.Where(d => d.code == "S").ToList();
        if (seated.Count > 0)
            sb.AppendLine($"      seated: height {seated.Min(d => d.err):+0.000;-0.000} to {seated.Max(d => d.err):+0.000;-0.000} " +
                          $"from the lowered seat, still after {seated.Min(d => d.steps) * Dt:0.00}-{seated.Max(d => d.steps) * Dt:0.00} s");
        sb.AppendLine($"      highest bounce {drops.Max(d => d.bounce):0.0} u/s; not still after 3 s: {drops.Count(d => !d.still)}");
        foreach (Drop d in drops.Where(d => d.code == "X"))
            sb.AppendLine($"      clipped: inside by {d.depth:0.000}, {d.err:+0.000;-0.000} from the seat, {d.ax:0.000} off axis, tilt {d.tilt:0.0}");
        foreach (Drop d in drops.Where(d => d.code == "C"))
            sb.AppendLine($"      not in place: {d.err:+0.000;-0.000} from the seat, {d.ax:0.000} off axis, tilt {d.tilt:0.0}");
    }

    // Let go from rest at `height` above the seat (a v3 let go 3.2 up is the same thing: its ghost
    // ends 1.1 down, in open air), `off` to one side, leaning `tilt` degrees.
    internal static Drop DropOne(World w, Rigidbody piece, Snap[] under, float seat, bool flipped, float height, float off, float tilt,
                                 Action each = null)
    {
        ParkAll(w);
        Restore(w, under);
        Unpark(w, piece);
        Pose(w, piece, flipped, 0f, tilt, w.anchor.position + w.up * (seat + height) + w.side * off);
        float bounce = 0f;
        int steps = RunUntilQuiet(Active(w), 300, out bool still,
            () => { bounce = Mathf.Max(bounce, Vector3.Dot(piece.linearVelocity, w.up)); each?.Invoke(); });

        var others = new List<Collider>(w.goalColliders);
        foreach (Snap s in under) others.AddRange(Solid(s.rb));
        float h = Height(w, piece);
        var d = new Drop
        {
            err = h - seat, ax = AxisDist(w, piece.worldCenterOfMass), tilt = Tilt(w, piece),
            depth = MaxPenetration(Solid(piece), others), bounce = bounce, steps = steps, still = still,
            knocked = Moved(under),
        };
        d.code = Classify(d, h);
        return d;
    }

    // A kinematic box, robot-sized across, driven through the stack at its third piece's height.
    internal static string Bump(World w, Rigidbody[] stack, Snap[] t5, float speed, out double msPerStep, out int inPlace)
    {
        ParkAll(w);
        Restore(w, t5);
        float h = Vector3.Dot(stack[2].worldCenterOfMass - w.anchor.position, w.up);
        var box = new GameObject("ProbeBumpBox");
        box.AddComponent<BoxCollider>().size = new Vector3(2.0f, 0.6f, 0.5f);
        var body = box.AddComponent<Rigidbody>();
        body.isKinematic = true;
        Vector3 start = w.anchor.position + w.up * h + w.side * 2.5f;
        box.transform.SetPositionAndRotation(start, Quaternion.LookRotation(-w.side, w.up));
        Physics.SyncTransforms();

        int travel = Mathf.CeilToInt(3.5f / (speed * Dt));
        float peak = 0f;
        Stopwatch clock = Stopwatch.StartNew();
        for (int i = 1; i <= travel + 200; i++)
        {
            if (i <= travel) body.MovePosition(start - w.side * (speed * Dt * i));
            Step();
            foreach (Rigidbody rb in stack) peak = Mathf.Max(peak, rb.linearVelocity.magnitude);
        }
        msPerStep = clock.Elapsed.TotalMilliseconds / (travel + 200);
        Object.DestroyImmediate(box);
        Physics.SyncTransforms();

        var marks = new StringBuilder();
        inPlace = 0;
        for (int k = 0; k < stack.Length; k++)
        {
            bool stays = (stack[k].worldCenterOfMass - t5[k].com).magnitude < 0.1f && Quaternion.Angle(t5[k].rot, stack[k].rotation) < 5f;
            if (stays) inPlace++;
            marks.Append(stays ? "in " : "out ");
        }
        int clipped = 0;
        for (int a = 0; a < stack.Length; a++)
        {
            var others = new List<Collider>(w.goalColliders);
            for (int b = a + 1; b < stack.Length; b++) others.AddRange(Solid(stack[b]));
            if (MaxPenetration(Solid(stack[a]), others) > ClipDepth) clipped++;
        }
        return $"hit by a box at {speed:0} u/s at its third piece: bottom to top {marks}({inPlace}/5 in place), " +
               $"pieces left inside something {clipped}, fastest piece {peak:0.0} u/s";
    }

    // Colliders off for 15 steps from rest (the intake's 0.15 s ghost), placed so it turns solid
    // `inside` below its own seat, i.e. overlapping the cup it should be sitting in.
    private static string GhostInside(World w, Rigidbody pin, Snap[] under, float seat, float inside, out string code)
    {
        ParkAll(w);
        Restore(w, under);
        Unpark(w, pin);
        const int ghostSteps = 15;
        float fall = -Physics.gravity.y * Dt * Dt * ghostSteps * (ghostSteps + 1) / 2f;   // as PhysX integrates it
        Pose(w, pin, false, 0f, 0f, w.anchor.position + w.up * (seat + fall - inside));
        List<Collider> mine = Solid(pin);
        foreach (Collider c in mine) c.enabled = false;
        for (int i = 0; i < ghostSteps; i++) Step();
        foreach (Collider c in mine) c.enabled = true;
        Physics.SyncTransforms();
        var others = new List<Collider>(w.goalColliders);
        foreach (Snap s in under) others.AddRange(Solid(s.rb));
        float atOnce = MaxPenetration(mine, others);
        float startErr = Height(w, pin) - seat;

        float peak = 0f;
        RunUntilQuiet(Active(w), 300, out bool still, () =>
        {
            peak = Mathf.Max(peak, pin.linearVelocity.magnitude);
            foreach (Snap s in under) peak = Mathf.Max(peak, s.rb.linearVelocity.magnitude);
        });
        float err = Height(w, pin) - seat, ax = AxisDist(w, pin.worldCenterOfMass), tilt = Tilt(w, pin);
        float depth = MaxPenetration(mine, others);
        code = depth > ClipDepth || (ax < 0.2f && err < -0.1f) ? "X"
             : ax <= 0.1f && tilt <= 5f && Mathf.Abs(err) <= 0.08f ? "S"
             : ax <= 0.6f && Height(w, pin) > 0f ? "C" : "M";
        bool knocked = Moved(under);
        return $"turns solid {startErr:+0.00;-0.00} from its seat, overlapping by {atOnce:0.000}: ends {code}, " +
               $"{err:+0.000;-0.000} from the seat, tilt {tilt:0.0}, inside by {depth:0.000}, fastest {peak:0.0} u/s, " +
               $"cup and pin under it {(knocked ? "KNOCKED" : "undisturbed")}{(still ? "" : ", still moving")}";
    }

    private static readonly float[] LowerOffs = { 0f, 0.05f, 0.1f, 0.15f, 0.2f, 0.25f, 0.3f, 0.35f };

    private static void LowerSet(World w, StringBuilder sb, string title, Rigidbody piece, Snap[] under, float seat,
                                 float targetTop, StringBuilder widest)
    {
        foreach (bool gives in new[] { false, true })
        {
            var codes = new StringBuilder();
            var depths = new StringBuilder();
            float best = -1f;
            bool unbroken = true;
            foreach (float off in LowerOffs)
            {
                Drop d = LowerThenRelease(w, piece, under, seat, targetTop, off, gives, out float stoppedAt);
                codes.Append($"{d.code + (d.knocked ? "*" : " "),-6}");
                depths.Append($"{stoppedAt,6:+0.00;-0.00}");
                if (d.code == "S" && unbroken) best = off; else unbroken = false;
            }
            sb.AppendLine($"    {title} {(gives ? "gives" : "stiff")}: {codes.ToString().TrimEnd()}");
            sb.AppendLine($"      stopped at (from the seat): {depths}");
            widest.Append(best < 0f ? "none" : $"{best:0.00}").Append(gives ? " " : "/");
        }
    }

    // Upright over the target, `off` to one side, bottom 0.05 above `targetTop`; lowered at 1 u/s with its
    // rotation locked (held rigidly) until something stops it, then let go. `gives` lets contacts push it
    // sideways while it is held (the robot yields); otherwise it is pinned in X/Z (the robot does not).
    internal static Drop LowerThenRelease(World w, Rigidbody piece, Snap[] under, float seat, float targetTop, float off,
                                         bool gives, out float stoppedAt, bool flipped = false, float roll = 0f)
    {
        if (Vector3.Angle(w.up, Vector3.up) > 1f)
            throw new InvalidOperationException("LowerThenRelease pins X/Z, so it needs a goal standing straight up.");
        ParkAll(w);
        Restore(w, under);
        Unpark(w, piece);
        Pose(w, piece, flipped, roll, 0f, w.anchor.position + w.up * (targetTop - Vector3.Dot(w.anchor.position, w.up) + 3f) + w.side * off);
        piece.transform.position -= w.up * (MinUp(Solid(piece), w.up) - (targetTop + 0.05f));
        Physics.SyncTransforms();
        piece.constraints = gives
            ? RigidbodyConstraints.FreezeRotation
            : RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionX | RigidbodyConstraints.FreezePositionZ;
        int blocked = 0;
        for (int i = 0; i < 400 && blocked < 3; i++)
        {
            Vector3 before = piece.worldCenterOfMass;
            piece.linearVelocity = Vector3.ProjectOnPlane(piece.linearVelocity, w.up) - w.up * LowerSpeed;
            Step();
            float went = Vector3.Dot(before - piece.worldCenterOfMass, w.up);
            blocked = went < 0.3f * LowerSpeed * Dt ? blocked + 1 : 0;
        }
        stoppedAt = Height(w, piece) - seat;
        piece.constraints = RigidbodyConstraints.None;
        piece.linearVelocity = Vector3.zero;
        piece.angularVelocity = Vector3.zero;
        int steps = RunUntilQuiet(Active(w), 300, out bool still, null);

        var others = new List<Collider>(w.goalColliders);
        foreach (Snap s in under) others.AddRange(Solid(s.rb));
        float h = Height(w, piece);
        var d = new Drop
        {
            err = h - seat, ax = AxisDist(w, piece.worldCenterOfMass), tilt = Tilt(w, piece),
            depth = MaxPenetration(Solid(piece), others), steps = steps, still = still, knocked = Moved(under),
        };
        d.code = Classify(d, h);
        return d;
    }

    private static string Classify(Drop d, float height) =>
        d.depth > ClipDepth || (d.ax < 0.2f && d.err < -0.1f) ? "X"
        : d.ax <= 0.1f && d.tilt <= 5f && Mathf.Abs(d.err) <= 0.08f ? "S"
        : d.ax <= 0.6f && height > 0f ? "C" : "M";

    // The radius of each surface at heights along the axis: the colliders PhysX uses against the meshes
    // drawn. Rays from the axis outward find an INNER surface (a cup's socket, the pocket); rays from 1 u
    // out inward find an OUTER one. 24 directions; min and max over them. The meshes get a throwaway
    // non-convex MeshCollider each, on objects of their own, so the bodies' physics are not touched.
    private static string Profiles(World w, Rigidbody pin, Rigidbody cup)
    {
        var sb = new StringBuilder("  Radius from the axis, colliders vs the drawn mesh (min-max over 24 directions):\n");
        var temps = new List<GameObject>();
        try
        {
            foreach (Rigidbody rb in new[] { pin, cup })
            {
                Unpark(w, rb);
                Pose(w, rb, false, 0f, 0f, ParkAt + Vector3.forward * 20f + Vector3.right * (rb == pin ? 0f : 5f));
                rb.constraints = RigidbodyConstraints.FreezeAll;
                Physics.SyncTransforms();
                List<Collider> cols = Solid(rb);
                List<Collider> mesh = MeshColliders(rb.transform, temps);
                Vector3 axis = rb.transform.TransformDirection(w.frames[rb].axis);
                Vector3 mid = Mean(Boxes(rb, rb == pin ? "PinCollider_" : "CupWall_"));
                AppendProfile(sb, rb == pin ? "pin" : "cup", mid, axis, cols, mesh, MinUp(cols, axis), MaxUp(cols, axis));
                Park(w, rb);
            }
            List<Collider> goalMesh = MeshColliders(w.anchor.parent, temps);
            float floor = Vector3.Dot(w.anchor.position, w.up);
            AppendProfile(sb, "pocket", w.anchor.position, w.up, w.pocket, goalMesh, floor, MaxUp(w.pocket, w.up), innerOnly: true);
        }
        finally
        {
            foreach (GameObject t in temps) Object.DestroyImmediate(t);
            Physics.SyncTransforms();
        }
        return sb.ToString();
    }

    private static List<Collider> MeshColliders(Transform root, List<GameObject> temps)
    {
        var made = new List<Collider>();
        foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>())
        {
            if (mf.sharedMesh == null) continue;
            var go = new GameObject("ProbeMeshShape");
            temps.Add(go);
            go.transform.SetPositionAndRotation(mf.transform.position, mf.transform.rotation);
            go.transform.localScale = mf.transform.lossyScale;
            var mc = go.AddComponent<MeshCollider>();
            mc.sharedMesh = mf.sharedMesh;
            made.Add(mc);
        }
        Physics.SyncTransforms();
        return made;
    }

    private static void AppendProfile(StringBuilder sb, string what, Vector3 centre, Vector3 axis, List<Collider> cols,
                                      List<Collider> mesh, float low, float high, bool innerOnly = false)
    {
        Vector3 across = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.right)) < 0.9f ? Vector3.right : Vector3.forward).normalized;
        float c0 = Vector3.Dot(centre, axis);
        sb.AppendLine($"    {what}: {high - low:0.000} tall. height from its bottom: collider inner | mesh inner" +
                      (innerOnly ? "" : " || collider outer | mesh outer"));
        for (int k = 0; k <= 10; k++)
        {
            float h = Mathf.Lerp(low + 0.01f, high - 0.01f, k / 10f);
            Vector3 at = centre + axis * (h - c0);
            string row = $"      {h - low:0.000}:  {Span(at, axis, across, cols, false)} | {Span(at, axis, across, mesh, false)}";
            if (!innerOnly) row += $" || {Span(at, axis, across, cols, true)} | {Span(at, axis, across, mesh, true)}";
            sb.AppendLine(row);
        }
    }

    private static string Span(Vector3 at, Vector3 axis, Vector3 across, List<Collider> cols, bool outer)
    {
        const float Far = 1f;
        float lo = float.MaxValue, hi = float.MinValue;
        int hits = 0;
        for (int i = 0; i < 24; i++)
        {
            Vector3 dir = Quaternion.AngleAxis(15f * i, axis) * across;
            Ray ray = outer ? new Ray(at + dir * Far, -dir) : new Ray(at, dir);
            float best = float.MaxValue;
            foreach (Collider c in cols)
                if (c.Raycast(ray, out RaycastHit hit, Far)) best = Mathf.Min(best, hit.distance);
            if (best == float.MaxValue) continue;
            float r = outer ? Far - best : best;
            lo = Mathf.Min(lo, r); hi = Mathf.Max(hi, r); hits++;
        }
        return hits == 0 ? "   none    " : $"{lo:0.000}-{hi:0.000}{(hits < 24 ? "*" : " ")}";
    }

    // --- Small helpers ----------------------------------------------------------------------------

    internal static int RunUntilQuiet(List<Rigidbody> watch, int max, out bool still, Action each)
    {
        var pos = watch.Select(rb => rb.worldCenterOfMass).ToArray();
        var rot = watch.Select(rb => rb.rotation).ToArray();
        int quiet = 0;
        for (int i = 1; i <= max; i++)
        {
            Step();
            each?.Invoke();
            bool calm = true;
            for (int k = 0; k < watch.Count; k++)
            {
                Vector3 p = watch[k].worldCenterOfMass;
                Quaternion r = watch[k].rotation;
                if ((p - pos[k]).magnitude > QuietMove || Quaternion.Angle(r, rot[k]) > QuietTurn) calm = false;
                pos[k] = p;
                rot[k] = r;
            }
            quiet = calm ? quiet + 1 : 0;
            if (quiet >= 20 && i >= 30) { still = true; return i - quiet; }
        }
        still = false;
        return max;
    }

    internal static void Pose(World w, Rigidbody rb, bool flipped, float roll, float tilt, Vector3 com)
    {
        GoalStack.ReleaseIfHeld(rb);
        Frame f = w.frames[rb];
        Vector3 axis = flipped ? -w.up : w.up;
        Vector3 radial = Quaternion.AngleAxis(roll, w.up) * w.side;
        Quaternion rot = Quaternion.LookRotation(radial, axis) * Quaternion.Inverse(Quaternion.LookRotation(f.radial, f.axis));
        rb.transform.rotation = Quaternion.AngleAxis(tilt, w.lean) * rot;
        rb.transform.position += com - rb.transform.TransformPoint(rb.centerOfMass);
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
    }

    // Out of the way: frozen far below the field. Freezing (not kinematic) keeps the CCD mode legal.
    internal static void Park(World w, Rigidbody rb)
    {
        GoalStack.ReleaseIfHeld(rb);
        if (!w.parkSlots.TryGetValue(rb, out int slot)) w.parkSlots[rb] = slot = w.parkSlots.Count;
        w.parked.Add(rb);
        rb.constraints = RigidbodyConstraints.FreezeAll;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.transform.position = ParkAt + Vector3.right * (4f * slot);
        Physics.SyncTransforms();
    }

    internal static void Unpark(World w, Rigidbody rb)
    {
        w.parked.Remove(rb);
        rb.constraints = RigidbodyConstraints.None;
        rb.WakeUp();
    }

    internal static void ParkAll(World w) { foreach (Rigidbody rb in Probe(w)) Park(w, rb); }

    private static IEnumerable<Rigidbody> Probe(World w) => w.pins.Concat(w.cups);

    internal static List<Rigidbody> Active(World w) => Probe(w).Where(rb => !w.parked.Contains(rb)).ToList();

    internal static Snap[] Take(params Rigidbody[] bodies) => bodies.Select(rb => new Snap
        { rb = rb, pos = rb.transform.position, rot = rb.transform.rotation, com = rb.worldCenterOfMass }).ToArray();

    internal static void Restore(World w, Snap[] snaps)
    {
        foreach (Snap s in snaps) GoalStack.ReleaseIfHeld(s.rb);
        foreach (Snap s in snaps)
        {
            Unpark(w, s.rb);
            s.rb.transform.SetPositionAndRotation(s.pos, s.rot);
            s.rb.linearVelocity = Vector3.zero;
            s.rb.angularVelocity = Vector3.zero;
        }
        Physics.SyncTransforms();
    }

    private static bool Moved(Snap[] snaps) => snaps.Any(s =>
        (s.rb.worldCenterOfMass - s.com).magnitude > 0.05f || Quaternion.Angle(s.rot, s.rb.rotation) > 3f);

    private static List<Collider> OthersOf(World w, Rigidbody rb)
    {
        var others = new List<Collider>(w.goalColliders);
        foreach (Rigidbody o in Active(w)) if (o != rb) others.AddRange(Solid(o));
        return others;
    }

    internal static List<Collider> Solid(Rigidbody rb) =>
        rb.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();

    private static List<BoxCollider> Boxes(Rigidbody rb, string prefix) =>
        rb.GetComponentsInChildren<BoxCollider>(true).Where(b => b.name.StartsWith(prefix)).ToList();

    private static Vector3 Centre(BoxCollider b) => b.transform.TransformPoint(b.center);

    private static Vector3 Mean(List<BoxCollider> boxes)
    {
        Vector3 sum = Vector3.zero;
        foreach (BoxCollider b in boxes) sum += Centre(b);
        return sum / boxes.Count;
    }

    internal static float Height(World w, Rigidbody rb) => Vector3.Dot(rb.worldCenterOfMass - w.anchor.position, w.up);

    internal static float AxisDist(World w, Vector3 point) => Vector3.ProjectOnPlane(point - w.anchor.position, w.up).magnitude;

    internal static float Tilt(World w, Rigidbody rb)
    {
        Vector3 axis = rb.transform.TransformDirection(w.frames[rb].axis);
        return Mathf.Min(Vector3.Angle(axis, w.up), Vector3.Angle(axis, -w.up));
    }

    internal static float MaxUp(IEnumerable<Collider> colliders, Vector3 up) => colliders.Max(c => Extreme(c.bounds, up, true));

    internal static float MinUp(IEnumerable<Collider> colliders, Vector3 up) => colliders.Min(c => Extreme(c.bounds, up, false));

    private static float Extreme(Bounds b, Vector3 up, bool max)
    {
        float centre = Vector3.Dot(b.center, up);
        float reach = Mathf.Abs(b.extents.x * up.x) + Mathf.Abs(b.extents.y * up.y) + Mathf.Abs(b.extents.z * up.z);
        return max ? centre + reach : centre - reach;
    }

    internal static float MaxPenetration(List<Collider> mine, List<Collider> others)
    {
        float max = 0f;
        foreach (Collider a in mine)
            foreach (Collider b in others)
            {
                if (a == b || !a.bounds.Intersects(b.bounds)) continue;
                if (Physics.ComputePenetration(a, a.transform.position, a.transform.rotation,
                                               b, b.transform.position, b.transform.rotation, out _, out float d))
                    max = Mathf.Max(max, d);
            }
        return max;
    }
}
