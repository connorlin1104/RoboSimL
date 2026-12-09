using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PhysicalScoringProbe;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

// PROBE: WHAT HAPPENS WHEN A LIFT PRESSES A HELD PIECE INTO A GOAL STACK, AND WHAT A FALLING TOWER COSTS.
// Built 2026-12-07 for Connor's first drive on the physical goals. Asserts nothing; prints a report to the
// log and to Logs/StackLoadProbe.txt. Runs on SampleScene's own neutral goal and pieces in edit mode,
// stepped by hand; the scene is reopened from disk for each part and never saved.
//
// A. "when i have a stack and go all the way down far into the stack the robot ... and game objects go
//    flying everywhere", and "the cup can still go through cups" (lowering a held cup onto the stack).
//    v3's cascade stages are POSITION drives with forceLimit 5000 (stiffness 20000, damping 500), and the
//    hidden motor behind them keeps moving their target down for as long as the button is held, blocked
//    or not. So a held stack meets the goal stack with up to 5000: about 50 pieces' weight, and about 4x
//    the whole robot's (11.8 mass). The press here is one prismatic link carrying the held piece's
//    solid copies (HeldPieceProxies, as the intake makes them), driven the same way: target down at
//    6 u/s (v3 lowers its 6.1 units in 1 s) to 3 units below where it starts, then held there 2 s.
//    First run (12-07): the cap made NO difference (100 to 5000 all sink a cup through a cup), so each
//    case now runs per pieces' CCD mode x the press link's CCD mode x lowering speed (6 and 1 u/s), at
//    the shipped 5000 and at 500.
//
// B. "when knocking the tower over, it makes it lag a lot and its like falling in slow motion like its
//    trying to stay together". A five-piece stack hit by a box at 3 and 9 u/s, per CCD mode: the cost of
//    every physics step while it falls (a frame that can't keep up runs the game slower than real time:
//    the Maximum Allowed Timestep is 0.333 s), how far the top piece has fallen, and how many nested pairs
//    are still nested at the end. Knocked by a kinematic box and by a robot-like pusher (a driven
//    articulation link, ContinuousSpeculative like the robots').
public static class StackLoadProbe
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Stack Load", Run);

    private const string ReportPath = "Logs/StackLoadProbe.txt";
    private const float StartGap = 0.3f;        // the held piece's bottom above the stack top at the start
    private const float RunsOnBelow = 3f;       // target keeps going this far below the start
    private const float HoldSeconds = 2f;
    private const float Stiffness = 20000f, Damping = 500f, LinkMass = 0.5f;
    // Second run (12-07): CCD mode decided it for the tower and for pieces flying (ContinuousDynamic sticks a
    // stack together and flings pressed pieces at 100+ u/s; Speculative does neither), but two contacts
    // fail at ANY cap and speed: a cup pressed rim to rim onto a cup, and a pin pressed into a cup. So the
    // third run is Speculative pieces, the press at 6 u/s, caps down to 0 (the carriage's own weight), per
    // candidate fix applied to the probe's cups in memory.
    // Third run: lips and a wide floor did nothing; 24/4 solver iterations on the pieces held every case at
    // caps of 100 and 0, not at 250+. Fourth run: 12/2 vs 24/4, and a heavier carriage (the weight that rests
    // on the stack when the lift cannot push down) at caps 100 and 0.
    // Fourth run: 24/4 held a 0.5 carriage, not 2.0; v3's top stage + outtake is 1.4, all three stages 3.2,
    // so the lift's weight alone is too much. Fifth run: the lift STALLS on the stack and holds itself up
    // (the press link weightless: its drive carries it), pushing down with at most 50 or 0, carriage 1.4.
    private static readonly float[] Caps = { 50f, 0f };
    private const float Speed = 6f;
    private static readonly string[] Fixes = { "none", "iter12", "iter24" };
    private static readonly float[] LinkMasses = { 1.4f };
    private static float linkMass = LinkMass;
    private const float LipIn = 0.29f, LipOut = 0.38f, LipThick = 0.03f;   // the drawn rim stands to about 0.40
    private const float FloorHalf = 0.19f;                                 // the waist's walls are 0.204 from the axis

    private static string Run()
    {
        var report = new StringBuilder();
        try
        {
            foreach (string fix in Fixes) report.Append(PartA(fix));
            report.Append(PartB(CollisionDetectionMode.ContinuousSpeculative, 24));
        }
        finally
        {
            Physics.simulationMode = SimulationMode.FixedUpdate;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        File.WriteAllText(ReportPath, report.ToString());
        Debug.Log(report.ToString());
        return "Stack Load probe: PASSED (report in " + ReportPath + ")\n" + report;
    }

    // ---- A. Pressing ------------------------------------------------------------------------------

    private struct Press
    {
        public float sinkPastRest, intoStack, stackInside, afterInside, fastest, msMean, msMax;
        public int moved, thrown;
    }

    private static string PartA(string fix)
    {
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        Physics.simulationMode = SimulationMode.Script;
        CollisionDetectionMode pieceMode = CollisionDetectionMode.ContinuousSpeculative;
        World w = Setup(new Variant { name = pieceMode.ToString(), label = pieceMode.ToString(), mode = pieceMode });
        foreach (Rigidbody rb in w.pins.Concat(w.cups))
        {
            if (fix == "iter12") { rb.solverIterations = 12; rb.solverVelocityIterations = 2; }
            if (fix == "iter24") { rb.solverIterations = 24; rb.solverVelocityIterations = 4; }
            if (fix.Contains("floor") && rb.name.StartsWith("Cup")) Floor(w, rb);
            if (fix.Contains("lips") && rb.name.StartsWith("Cup")) Lips(w, rb);
            rb.ResetCenterOfMass();
            rb.ResetInertiaTensor();
        }
        Physics.SyncTransforms();
        for (int i = 0; i < 150; i++) Physics.Simulate(Dt);

        Rigidbody p0 = w.pins[0], p1 = w.pins[1], hp = w.pins[3];
        Rigidbody c0 = w.cups[0], hc = w.cups[2];
        float pocketTop = MaxUp(w.pocket, w.up);
        float pinInPocket = Lower(w, hp, false, 0f, pocketTop).height; Park(w, hp);

        // The stacks under the press, lowered gently, and where each held piece rests on them by itself.
        Lower(w, p0, false, 0f, pocketTop);
        Snap[] pin = Take(p0);
        float pinTop = MaxUp(Solid(p0), w.up);
        float cupOnPin = Lower(w, hc, false, 0f, pinTop).height; Park(w, hc); Restore(w, pin);
        Lower(w, c0, false, 0f, pinTop);
        Snap[] pinCup = Take(p0, c0);
        float cupTop = MaxUp(Solid(c0), w.up);
        float cupOnCup = Lower(w, hc, false, 0f, cupTop).height; Park(w, hc); Restore(w, pinCup);
        float pinInCup = Lower(w, hp, false, 0f, cupTop).height; Park(w, hp); Restore(w, pinCup);
        Lower(w, p1, false, 0f, cupTop);
        Snap[] three = Take(p0, c0, p1);
        float threeTop = MaxUp(Solid(p1), w.up);
        float cupOnThree = Lower(w, hc, false, 0f, threeTop).height; Park(w, hc);

        var cases = new (string what, Rigidbody held, Snap[] under, float top, float rest, float roll)[]
        {
            ("held cup onto a cup (pin, cup in the goal)", hc, pinCup, cupTop, cupOnCup, 0f),
            ("...the held cup turned 30 deg about its axis", hc, pinCup, cupTop, cupOnCup, 30f),
            ("held cup onto a pin (pin in the goal)", hc, pin, pinTop, cupOnPin, 0f),
            ("held pin into a cup (pin, cup in the goal)", hp, pinCup, cupTop, pinInCup, 0f),
            ("held cup onto a pin (pin, cup, pin in the goal)", hc, three, threeTop, cupOnThree, 0f),
            ("held pin into the empty pocket", hp, new Snap[0], pocketTop, pinInPocket, 0f),
        };

        var sb = new StringBuilder($"=== A. A held piece pressed into the goal stack, pieces {pieceMode}, press {Speed} u/s, fix: {fix} ===\n");
        sb.AppendLine($"  goal {w.goalName}; press: target down to {RunsOnBelow} below the start, held {HoldSeconds} s; " +
                      $"stiffness {Stiffness}, damping {Damping}; a piece weighs {-Physics.gravity.y:0}, v3 about {11.84f * -Physics.gravity.y:0}");
        sb.AppendLine("  sink = how far the held piece ends below where it rests on that stack by itself; into = deepest the held copy " +
                      "sits inside a stack piece; stack = deepest a stack piece sits inside another or the goal, while pressed / after;");
        sb.AppendLine("  moved = stack pieces moved > 0.15 or turned > 10 deg after the press lets go; thrown = moved > 1.5");
        foreach (var c in cases)
        {
            sb.AppendLine($"  {c.what}: rests by itself at {c.rest:+0.000}");
            foreach (float mass in LinkMasses)
            foreach (float cap in Caps)
            {
                linkMass = mass;
                Press r = PressOnce(w, c.held, c.under, c.top, c.rest, c.roll, cap, Speed, CollisionDetectionMode.ContinuousSpeculative);
                sb.AppendLine($"    carriage {mass:0.0} cap {cap,5:0}: sink {r.sinkPastRest,6:+0.000;-0.000}  into {r.intoStack:0.000}  stack {r.stackInside:0.000} / {r.afterInside:0.000}  " +
                              $"fastest {r.fastest,5:0.0} u/s  moved {r.moved}/{c.under.Length}  thrown {r.thrown}  step {r.msMean:0.00} ms (max {r.msMax:0.00})");
            }
        }
        return sb.ToString();
    }

    private static Press PressOnce(World w, Rigidbody held, Snap[] under, float top, float rest, float roll, float cap, float speed,
                                   CollisionDetectionMode linkMode)
    {
        ParkAll(w);
        Restore(w, under);
        for (int i = 0; i < 20; i++) Physics.Simulate(Dt);
        Snap[] start = Take(under.Select(s => s.rb).ToArray());

        // The held piece upright over the axis, its bottom StartGap above the stack; its copies on the press.
        Pose(w, held, false, roll, 0f, w.anchor.position + w.up * (top + 3f - Vector3.Dot(w.anchor.position, w.up)));
        held.transform.position -= w.up * (MinUp(Solid(held), w.up) - (top + StartGap));
        Physics.SyncTransforms();
        var rootGo = new GameObject("ProbePressRoot");
        rootGo.transform.position = held.worldCenterOfMass;
        ArticulationBody root = rootGo.AddComponent<ArticulationBody>();
        root.immovable = true;
        root.useGravity = false;
        var linkGo = new GameObject("ProbePressLink");
        linkGo.transform.SetParent(rootGo.transform, false);
        ArticulationBody link = linkGo.AddComponent<ArticulationBody>();
        link.jointType = ArticulationJointType.PrismaticJoint;
        link.linearLockX = ArticulationDofLock.FreeMotion;
        link.anchorRotation = Quaternion.FromToRotation(Vector3.right, w.up);
        link.mass = linkMass;
        link.useGravity = false;   // stalled: the drive holds the lift up
        link.collisionDetectionMode = linkMode;
        ArticulationDrive d = link.xDrive;
        d.driveType = ArticulationDriveType.Target;
        d.stiffness = Stiffness;
        d.damping = Damping;
        d.forceLimit = cap;
        d.target = 0f;
        link.xDrive = d;
        var proxies = new HeldPieceProxies();
        proxies.Add(held, linkGo.transform, held.transform.position, held.transform.rotation);
        Vector3 comLocal = linkGo.transform.InverseTransformPoint(held.worldCenterOfMass);
        List<Collider> copies = linkGo.GetComponentsInChildren<Collider>().ToList();
        Park(w, held);

        var stackCols = new List<Collider>();
        foreach (Snap s in under) stackCols.AddRange(Solid(s.rb));
        var r = new Press();
        int lowerSteps = Mathf.CeilToInt((StartGap + RunsOnBelow) / (speed * Dt));
        int total = lowerSteps + Mathf.RoundToInt(HoldSeconds / Dt);
        double ms = 0;
        var clock = new Stopwatch();
        for (int i = 1; i <= total; i++)
        {
            link.SetDriveTarget(ArticulationDriveAxis.X, -Mathf.Min(i, lowerSteps) * speed * Dt);
            clock.Restart();
            Physics.Simulate(Dt);
            double t = clock.Elapsed.TotalMilliseconds;
            ms += t;
            r.msMax = Mathf.Max(r.msMax, (float)t);
            foreach (Snap s in under) r.fastest = Mathf.Max(r.fastest, s.rb.linearVelocity.magnitude);
            if (i % 5 == 0)
            {
                r.intoStack = Mathf.Max(r.intoStack, MaxPenetration(copies, stackCols));
                r.stackInside = Mathf.Max(r.stackInside, Inside(w, under));
            }
        }
        r.msMean = (float)(ms / total);
        r.sinkPastRest = rest - Vector3.Dot(linkGo.transform.TransformPoint(comLocal) - w.anchor.position, w.up);

        proxies.Clear();
        Object.DestroyImmediate(rootGo);
        Physics.SyncTransforms();
        for (int i = 0; i < 150; i++)
        {
            Physics.Simulate(Dt);
            foreach (Snap s in under) r.fastest = Mathf.Max(r.fastest, s.rb.linearVelocity.magnitude);
        }
        r.afterInside = Inside(w, under);
        for (int k = 0; k < start.Length; k++)
        {
            float went = (start[k].rb.worldCenterOfMass - start[k].com).magnitude;
            if (went > 0.15f || Quaternion.Angle(start[k].rot, start[k].rb.rotation) > 10f) r.moved++;
            if (went > 1.5f) r.thrown++;
        }
        return r;
    }

    // ---- Candidate fixes, on the probe's cups, in memory ----

    // A flat ring at each rim, like the drawn cup's lip: six boxes on the walls' own flats, flush with the
    // rim's end, from just inside the wall out to LipOut.
    private static void Lips(World w, Rigidbody cup)
    {
        CupFrame(w, cup, out Vector3 waist, out Vector3 axis, out float top, out float bottom, out List<Vector3> flats);
        float width = 2f * LipOut * Mathf.Tan(30f * Mathf.Deg2Rad);
        foreach ((float rim, float sign, string end) in new[] { (top, 1f, "Top"), (bottom, -1f, "Bottom") })
            for (int i = 0; i < flats.Count; i++)
                AddBox(cup, $"CupLip_{end}_{i}", waist + axis * (rim - sign * LipThick / 2f) + flats[i] * ((LipIn + LipOut) / 2f),
                       Quaternion.LookRotation(axis, flats[i]), new Vector3(width, LipOut - LipIn, LipThick));
    }

    // The waist's floor made wide enough to catch a pin's tip: two squares, square and at 45 degrees, an
    // octagon FloorHalf from the axis, as thick as the plate it replaces.
    private static void Floor(World w, Rigidbody cup)
    {
        CupFrame(w, cup, out Vector3 waist, out Vector3 axis, out _, out _, out List<Vector3> flats);
        BoxCollider plate = cup.GetComponentsInChildren<BoxCollider>().First(b => b.name.StartsWith("CupFloor"));
        float thick = plate.size.z * plate.transform.lossyScale.z;
        for (int k = 0; k < 2; k++)
            AddBox(cup, $"CupFloor_Wide_{k}", waist, Quaternion.LookRotation(axis, Quaternion.AngleAxis(45f * k, axis) * flats[0]),
                   new Vector3(2f * FloorHalf, 2f * FloorHalf, thick));
    }

    private static void CupFrame(World w, Rigidbody cup, out Vector3 waist, out Vector3 axis, out float top, out float bottom,
                                 out List<Vector3> flats)
    {
        BoxCollider[] boxes = cup.GetComponentsInChildren<BoxCollider>();
        BoxCollider plate = boxes.First(b => b.name.StartsWith("CupFloor"));
        waist = plate.transform.TransformPoint(plate.center);
        axis = cup.transform.TransformDirection(w.frames[cup].axis).normalized;
        top = float.MinValue;
        bottom = float.MaxValue;
        flats = new List<Vector3>();
        foreach (BoxCollider b in boxes.Where(b => b.name.StartsWith("CupWall_")))
        {
            for (int c = 0; c < 8; c++)
            {
                Vector3 corner = b.transform.TransformPoint(b.center + Vector3.Scale(b.size * 0.5f,
                    new Vector3((c & 1) == 0 ? -1f : 1f, (c & 2) == 0 ? -1f : 1f, (c & 4) == 0 ? -1f : 1f)));
                float along = Vector3.Dot(corner - waist, axis);
                top = Mathf.Max(top, along);
                bottom = Mathf.Min(bottom, along);
            }
            if (b.name.StartsWith("CupWall_Top_"))
                flats.Add(Vector3.ProjectOnPlane(b.transform.TransformPoint(b.center) - waist, axis).normalized);
        }
    }

    private static void AddBox(Rigidbody cup, string name, Vector3 at, Quaternion rotation, Vector3 size)
    {
        var go = new GameObject(name);
        go.transform.SetParent(cup.transform, true);
        go.transform.SetPositionAndRotation(at, rotation);
        go.transform.localScale = Vector3.one;
        BoxCollider box = go.AddComponent<BoxCollider>();
        Vector3 scale = go.transform.lossyScale;
        box.size = new Vector3(size.x / scale.x, size.y / scale.y, size.z / scale.z);
        box.sharedMaterial = cup.GetComponentsInChildren<BoxCollider>().First(b => b.name.StartsWith("CupWall_")).sharedMaterial;
    }

    // The deepest any of the stack's pieces sits inside another or inside the goal.
    private static float Inside(World w, Snap[] under)
    {
        float worst = 0f;
        for (int a = 0; a < under.Length; a++)
        {
            var others = new List<Collider>(w.goalColliders);
            for (int b = a + 1; b < under.Length; b++) others.AddRange(Solid(under[b].rb));
            worst = Mathf.Max(worst, MaxPenetration(Solid(under[a].rb), others));
        }
        return worst;
    }

    // ---- B. Knocking a tower over ---------------------------------------------------------------

    private static string PartB(CollisionDetectionMode mode, int iterations = 0)
    {
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        Physics.simulationMode = SimulationMode.Script;
        World w = Setup(new Variant { name = mode.ToString(), label = mode.ToString(), mode = mode });
        if (iterations > 0)
            foreach (Rigidbody rb in Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).Where(b => GamePiece.IsPiece(b.gameObject)))
            {
                rb.solverIterations = iterations;
                rb.solverVelocityIterations = iterations / 6;
            }
        for (int i = 0; i < 150; i++) Physics.Simulate(Dt);

        Rigidbody p0 = w.pins[0], c0 = w.cups[0], p1 = w.pins[1], c1 = w.cups[1], p2 = w.pins[2];
        Lower(w, p0, false, 0f, MaxUp(w.pocket, w.up));
        Lower(w, c0, false, 0f, MaxUp(Solid(p0), w.up));
        Lower(w, p1, false, 0f, MaxUp(Solid(c0), w.up));
        Lower(w, c1, false, 0f, MaxUp(Solid(p1), w.up));
        Lower(w, p2, false, 0f, MaxUp(Solid(c1), w.up));
        Rigidbody[] stack = { p0, c0, p1, c1, p2 };
        for (int i = 0; i < 100; i++) Physics.Simulate(Dt);
        Snap[] t5 = Take(stack);

        var sb = new StringBuilder($"=== B. A five-piece tower knocked over, pieces {mode}, solver iterations " +
                                   $"{(iterations > 0 ? $"{iterations}/{iterations / 6}" : "project default 6/1")} ===\n");
        var rest = new Stopwatch();
        rest.Start();
        for (int i = 0; i < 100; i++) Physics.Simulate(Dt);
        sb.AppendLine($"  at rest: {rest.Elapsed.TotalMilliseconds / 100.0:0.000} ms per step (the whole field, asleep)");
        foreach (bool robot in new[] { false, true })
        foreach (float speed in new[] { 3f, 9f }) sb.AppendLine("  " + Knock(w, stack, t5, speed, robot));
        return sb.ToString();
    }

    private static string Knock(World w, Rigidbody[] stack, Snap[] t5, float speed, bool robot)
    {
        ParkAll(w);
        Restore(w, t5);
        float h = Vector3.Dot(stack[2].worldCenterOfMass - w.anchor.position, w.up);
        Vector3 start = w.anchor.position + w.up * h + w.side * 2.5f;
        var box = new GameObject("ProbeBumpBox");
        box.transform.SetPositionAndRotation(start, Quaternion.LookRotation(-w.side, w.up));
        Rigidbody body = null;
        ArticulationBody pusher = null;
        if (robot)
        {
            // An immovable root with a prismatic link sliding toward the stack, its drive stiff and strong.
            ArticulationBody root = box.AddComponent<ArticulationBody>();
            root.immovable = true;
            root.useGravity = false;
            var linkGo = new GameObject("ProbePusher");
            linkGo.transform.SetParent(box.transform, false);
            linkGo.AddComponent<BoxCollider>().size = new Vector3(2.0f, 0.6f, 0.5f);
            pusher = linkGo.AddComponent<ArticulationBody>();
            pusher.jointType = ArticulationJointType.PrismaticJoint;
            pusher.linearLockX = ArticulationDofLock.FreeMotion;
            pusher.anchorRotation = Quaternion.FromToRotation(Vector3.right, Vector3.forward);   // slides along the box's forward
            pusher.mass = 4f;
            pusher.useGravity = false;
            pusher.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            ArticulationDrive d = pusher.xDrive;
            d.driveType = ArticulationDriveType.Target;
            d.stiffness = Stiffness;
            d.damping = Damping;
            d.forceLimit = 5000f;
            pusher.xDrive = d;
        }
        else
        {
            box.AddComponent<BoxCollider>().size = new Vector3(2.0f, 0.6f, 0.5f);
            body = box.AddComponent<Rigidbody>();
            body.isKinematic = true;
        }
        Physics.SyncTransforms();

        int travel = Mathf.CeilToInt(3.5f / (speed * Dt)), steps = 400;
        var ms = new List<double>();
        var clock = new Stopwatch();
        float topStart = Height(w, stack[4]);
        var topAt = new List<string>();
        int awakeMax = 0;
        for (int i = 1; i <= steps; i++)
        {
            if (i <= travel)
            {
                if (robot) pusher.SetDriveTarget(ArticulationDriveAxis.X, speed * Dt * i);
                else body.MovePosition(start - w.side * (speed * Dt * i));
            }
            clock.Restart();
            Physics.Simulate(Dt);
            ms.Add(clock.Elapsed.TotalMilliseconds);
            awakeMax = Mathf.Max(awakeMax, stack.Count(rb => !rb.IsSleeping()));
            if (i % 50 == 0) topAt.Add($"{i * Dt:0.0}s {Height(w, stack[4]) - topStart:+0.0;-0.0}");
            if (i == steps) topAt.Add("each piece's height from where it stood: " +
                                      string.Join(" ", stack.Select((rb, k) => $"{Height(w, rb) - Vector3.Dot(t5[k].com - w.anchor.position, w.up):+0.0;-0.0}")));
        }
        Object.DestroyImmediate(box);
        Physics.SyncTransforms();

        // Still nested: neighbours within a piece's length of each other along both their axes.
        int nested = 0;
        for (int k = 0; k + 1 < stack.Length; k++)
        {
            Vector3 between = stack[k + 1].worldCenterOfMass - stack[k].worldCenterOfMass;
            Vector3 axis = stack[k].transform.TransformDirection(w.frames[stack[k]].axis);
            float along = Mathf.Abs(Vector3.Dot(between, axis)), across = Vector3.ProjectOnPlane(between, axis).magnitude;
            if (along < 1.0f && across < 0.2f && Tilt(w, stack[k]) - Tilt(w, stack[k + 1]) < 15f) nested++;
        }
        var sorted = ms.OrderBy(x => x).ToList();
        double collapse = ms.Take(200).Average();
        return $"{(robot ? "robot-like pusher" : "kinematic box    ")} at {speed:0} u/s: step {collapse:0.00} ms mean over the first 2 s (p95 {sorted[(int)(sorted.Count * 0.95)]:0.00}, " +
               $"max {sorted.Last():0.00}), {ms.Count(x => x > 10.0)} steps over 10 ms; top piece's height from where it stood: " +
               $"{string.Join(", ", topAt)}; still nested pairs {nested}/4; awake pieces at most {awakeMax}";
    }
}
