using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// PROBE: PIECES STICKING TO ROBOTS. Connor, 2026-12-26: "pieces stick onto all of the bots. like if you
// drive into a wall that has a cup right in front it, that cup will stick to the bot."
//
// On the bare floor, a static wall (a 2-thick box, like the field's wall colliders) with one cup against
// it, on the robot's line. The robot drives into it at full throttle for 2.5 s, its intakes idle, then
// backs off until 3 units away (up to 3 s) and coasts 0.6 s. What it reports, per case:
//   - inside: a robot collider on the cup's own axis while pressed and after backing off. A cup's
//     walls are a hollow ring, so a robot part on its axis has got INSIDE the ring (threaded);
//   - came: how far the cup moved with the robot as it backed off (0 if it stayed at the wall);
//   - deep: the deepest overlap of a cup collider with a robot collider while pressed.
//   STUCK = the cup came more than 1 unit with the robot, or is still threaded after backing off.
// Cases: each robot, driving forward and in reverse, the wall square and 30 degrees off, the cup
// standing either way up and lying across or along the robot's line. Each case is run as shipped
// (PieceContactMass off) and as built (on), so the two can be compared on the same subject. Printed,
// asserted nowhere, not in validate-all: PieceStickValidation asserts on the same presses.
public static class PieceStickProbe
{
    private const int SettleSteps = 100;
    private const int PressSteps = 250;     // 2.5 s at full throttle: reach the wall, then press
    private const int BackStepsMax = 300;   // up to 3 s backing off...
    private const float BackOff = 3f;       // ...until this many units away
    private const int CoastSteps = 60;      // 0.6 s stopped
    private const float Gap = 4f;           // units from the robot's front to the wall face
    private const float CameWith = 1f;      // units: the cup moved this far with the robot = stuck
    private static readonly string[] Robots = { "654V_v3", "360RpmDrivetrain", "654V_v1", "654V_v2" };
    private static readonly float[] Angles = { 0f, 30f };
    // What is tried on each case. 12-26 run 1: F1 changed nothing (v3 11/16 both ways, 360 13 -> 12, v1 10, v2 12 -> 13),
    // so it is left out; F3 is a solid convex core in each cup (its walls' hull), which a robot part cannot get inside.
    // Run 2: F3 helped v3 only (11 -> 4; 360 11 -> 11, v1 8 -> 9, v2 12 -> 9), and the cup still lay 0.3 deep in the
    // robot. PhysX clamps a pair's push apart at the SMALLER of its two bodies' limits, so F1 alone could not matter:
    // F5 raises the robot's links too (a diagnosis, not a fix: the robot's 1 stops jammed parts firing apart), and
    // F6 makes the solver treat the cup as 10x heavier in its contacts with a robot only (contact modification).
    // Run 3 (stuck of 16, v3 / 360 / v1 / v2): as shipped 11 11 8 10; F5 5 9 5 5; F6 4 1 5 5; F3 + F6 2 0 2 2.
    // Run 4: F3 + F6 at 10x and 30x, and what each does to a robot pushing a free cup across open floor.
    // Run 4: F3 + F6 10x 5 1 3 1, 30x 0 0 2 0 (as shipped 10 12 11 10); on open floor no fix changed the robot's speed
    // (v3 17.3 -> 17.2 u/s) or how far it pushed the cup. Run 5: F6 alone (no core, so no layers) at 30x and 100x.
    // Run 5 (as shipped 12 10 11 12): F6 30x 4 0 2 0, F6 100x 4 0 0 0, F3 + F6 30x 1 0 3 0. But v3 never got away from
    // the wall in 0.4 s (see the back-off below), so its numbers were re-run (run 6).
    // Run 6 (fair back-off; as shipped 11 11 12 12): F6 30x 6 0 6 2, F3 + F6 30x 2 0 5 2. Open floor unchanged.
    // Run 7: F6 on SIDE contacts only (a cup lying on top of a robot would otherwise press on it with 30x its
    // weight), and what holds each stuck cup at the end. Run 7 (as shipped 13 11 12 12): sides only 7 0 4 9, worse
    // than on every contact. Connor picked F6 on every contact, 30x: built as PieceContactMass, which is what fix 1
    // now is. The F1/F5 and probe-side F6 code is gone; fix 2 keeps the solid core (F3) for a layers decision.
    internal static readonly int[] Fixes = { 0, 1 };
    internal static readonly string[] FixNames = { "as shipped", "PieceContactMass (30x)", "PieceContactMass + a solid core" };
    private static bool openFloor;
    private static readonly string[] Poses = { "standing, grey down", "standing, grey up", "lying across", "lying along" };

    [MenuItem("Tools/RoboSim/Validate/Probe Pieces Sticking To Robots", false, 64)]
    public static void Probe() => ValidationUtil.RunInteractive("Piece Stick", Run);

    public static void RunBatchProbe() => ValidationUtil.RunBatch("Piece Stick", Run);

    internal struct Result
    {
        public bool Stuck;
        public string Line, Push;
        public float Speed, Pushed;
        public int ScaledResting, ScaledPress;   // PieceContactMass pairs before the robot reached the cup, and after
    }

    private static string Run()
    {
        var lines = new StringBuilder();
        var summary = new StringBuilder("\nSummary (stuck / cases):");
        GameObject load = AssetDatabase.LoadAssetAtPath<GameObject>(RoboSimPaths.MatchLoadPrefabsFolder + "/RedPreFabNorth.prefab");
        if (load == null) return "Piece Stick: no match-load prefab to take a cup from";
        foreach (string name in Robots)
        {
            GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == name);
            if (prefab == null) { lines.AppendLine($"'{name}': not found"); continue; }
            foreach (int fix in Fixes)
            {
                int stuck = 0, cases = 0;
                lines.AppendLine($"'{name}', {FixNames[fix]}:");
                foreach (int way in new[] { 1, -1 })
                    foreach (float angle in Angles)
                        for (int pose = 0; pose < Poses.Length; pose++)
                        {
                            Result r = Press(prefab, load, way, angle, pose, fix);
                            cases++;
                            if (r.Stuck) stuck++;
                            lines.AppendLine($"    {(way > 0 ? "forward" : "reverse"),-7} wall {angle,2:0} deg  {Poses[pose],-19}  {r.Line}");
                        }
                summary.Append($"\n  {name,-18} {FixNames[fix],-28}  {stuck,2} / {cases}");
            }
        }
        // The side effect: a free cup on open floor (no wall), standing, in the robot's way at full throttle. How fast
        // the robot still goes, and how far the cup is pushed, with each fix.
        var push = new StringBuilder("\nOpen floor (no wall): the robot's speed over the last 1 s of the press, and the cup's travel:");
        openFloor = true;
        try
        {
            foreach (string name in Robots)
            {
                GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == name);
                if (prefab == null) continue;
                foreach (int fix in Fixes)
                {
                    Result r = Press(prefab, load, 1, 0f, 0, fix);
                    push.Append($"\n  {name,-18} {FixNames[fix],-28} {r.Push}");
                }
            }
        }
        finally { openFloor = false; }
        return $"Piece Stick:\n{lines.ToString().TrimEnd()}{summary}{push}";
    }

    internal static readonly string[] Ways = { "forward", "reverse" };
    internal static float[] AngleList => Angles;
    internal static int PoseCount => Poses.Length;
    internal static string PoseName(int pose) => Poses[pose];

    // One press. `fix` 0 is with PieceContactMass off (no robot collider flagged, as before it), 1 with it on.
    // `wallName` set: the wall is that part of a goal (named as FieldSetupTools names them), under a GoalStack
    // registered as Play registers one, so a goal's inside or outside can be pressed into.
    internal static Result Press(GameObject prefab, GameObject loadPrefab, int way, float angleDeg, int pose, int fix, bool noWall = false,
        string wallName = null)
    {
        GoalStack goal = null;
        SimulationMode previous = Physics.simulationMode;
        bool wasOn = PieceContactMass.Enabled;
        bool wasOpen = openFloor;
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            openFloor = wasOpen || noWall;
            PieceContactMass.Enabled = fix != 0;   // before the spawn: the robot registers (and is flagged) as it spawns
            ArticulationBody root = TestRobot.SpawnPrepared(prefab, false, out RobotMotorController motor, out float floorY);
            TestRobot.StepDriven(motor, 0f, 0f, SettleSteps);

            ArticulationBody[] bodies = root.GetComponentsInChildren<ArticulationBody>(true);
            Vector3 dir = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized * way;
            Vector3 com = Com(bodies);
            float front = 0f;
            foreach (Collider c in root.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger) continue;
                Bounds b = c.bounds;
                for (int i = 0; i < 8; i++)
                    front = Mathf.Max(front, Vector3.Dot(Corner(b, i) - com, dir));
            }

            // The wall: its face Gap ahead of the robot's front, turned by angleDeg.
            const float thickness = 2f;
            Quaternion rot = Quaternion.AngleAxis(angleDeg, Vector3.up) * Quaternion.LookRotation(dir, Vector3.up);
            Vector3 normal = rot * Vector3.back;   // the face that looks at the robot
            Vector3 flat = new Vector3(com.x, floorY, com.z);
            Vector3 faceAhead = flat + dir * (front + Gap);
            var wall = new GameObject(wallName ?? "Wall");
            wall.transform.SetPositionAndRotation(faceAhead + Vector3.up * 5f - normal * (thickness / 2f), rot);
            wall.AddComponent<BoxCollider>().size = new Vector3(40f, 10f, thickness);
            if (wallName != null)
            {
                goal = new GameObject("Goal").AddComponent<GoalStack>();
                wall.transform.SetParent(goal.transform, true);
                PieceContactMass.RegisterGoal(goal);   // its OnEnable, which edit mode does not run
            }

            // The cup, from a match load, where the robot's line meets the wall face.
            var go = (GameObject)PrefabUtility.InstantiatePrefab(loadPrefab, UnityEngine.SceneManagement.SceneManager.GetActiveScene());
            MatchLoadShaper.Apply(go, MatchLoadKind.All[pose == 1 ? 7 : 6]);
            Rigidbody cup = go.GetComponentsInChildren<Rigidbody>().First(b => b.name.StartsWith("Cup"));
            // As MatchLoaderController.Spawn gives it: a floor clamp (here at the rig's floor), stepped below
            // as Play steps it, since FixedUpdate never runs in edit mode.
            MinHeightClamp clamp = cup.gameObject.AddComponent<MinHeightClamp>();
            clamp.floorY = floorY;
            clamp.visualLift = MinHeightClamp.LiftFor(cup.name);
            clamp.ApplyVisualLift();
            Physics.SyncTransforms();
            Vector3 axis = Axis(cup, out Vector3 middle, out float halfLength);
            Vector3 along = Vector3.Cross(Vector3.up, normal).normalized;
            if (pose >= 2)
            {
                Quaternion lay = Quaternion.FromToRotation(axis, pose == 2 ? along : normal);
                cup.transform.SetPositionAndRotation(middle + lay * (cup.transform.position - middle), lay * cup.transform.rotation);
                Physics.SyncTransforms();
            }
            float t = Vector3.Dot(faceAhead - flat, normal) / Vector3.Dot(dir, normal);
            Vector3 onFace = flat + dir * t;
            Bounds cb = CupBounds(cup);
            float out_ = Support(cb, -normal) - Vector3.Dot(cb.center, -normal);   // the cup's reach toward the wall
            Vector3 want = onFace + normal * (out_ + 0.02f);
            cup.transform.position += new Vector3(want.x - cb.center.x, floorY + 0.005f - cb.min.y, want.z - cb.center.z);
            Physics.SyncTransforms();
            TestRobot.WakePieces(go);   // the cup's Awake, as Play runs it: its solver, and PieceContactMass registers it
            if (fix == 2) AddCore(cup);
            if (openFloor) Object.DestroyImmediate(wall);
            cup.linearVelocity = Vector3.zero;
            cup.angularVelocity = Vector3.zero;
            PieceContactMass.ResetCounters();
            Drive(motor, clamp, 0f, 20);   // the cup comes to rest against the wall
            int scaledResting = PieceContactMass.ScaledPairs;

            // Drive into it, pressing.
            float deep = 0f;
            Vector3 cupStart = CupBounds(cup).center, robotAt = Vector3.zero;
            for (int i = 0; i < PressSteps; i++)
            {
                Drive(motor, clamp, way, 1);
                if (i % 5 == 0) deep = Mathf.Max(deep, Deepest(cup, root));
                if (i == PressSteps - 100) robotAt = Com(bodies);
            }
            float speed = Vector3.Dot(Com(bodies) - robotAt, dir) / (100 * ValidationUtil.StepSeconds);
            float cupWent = Vector3.Dot(CupBounds(cup).center - cupStart, dir);
            string insidePressed = Inside(cup, root);
            Vector3 cupPressed = CupBounds(cup).center;
            Vector3 robotPressed = Com(bodies);

            // Back off, then stop.
            // Until it is BackOff units away: v3 slows a reversal from full forward on purpose (Connor 11-16), so a
            // fixed 0.4 s backed it off only 0.03-0.13 and judged it still pressed (run 5).
            Vector3 back = -dir;
            for (int i = 0; i < BackStepsMax && Vector3.Dot(Com(bodies) - robotPressed, back) < BackOff; i++)
                Drive(motor, clamp, -way, 1);
            Drive(motor, clamp, 0f, CoastSteps);
            float came = Vector3.Dot(CupBounds(cup).center - cupPressed, back);
            float robotWent = Vector3.Dot(Com(bodies) - robotPressed, back);
            string insideAfter = Inside(cup, root);
            int scaledPress = PieceContactMass.ScaledPairs - scaledResting;
            bool stuck = came > CameWith || insideAfter != null;
            string held = stuck ? "  " + Holding(cup, root, floorY) : "";
            return new Result
            {
                Stuck = stuck,
                Speed = speed,
                Pushed = cupWent,
                ScaledResting = scaledResting,
                ScaledPress = scaledPress,
                Push = $"robot {speed,5:0.0} u/s, cup pushed {cupWent,5:0.0} u, {(insidePressed != null ? "inside " + insidePressed : "not inside")}",
                Line = $"{(stuck ? "STUCK" : "ok   ")}  inside {(insidePressed ?? "-"),-18} after {(insideAfter ?? "-"),-18} " +
                       $"came {came,5:0.00} of {robotWent,5:0.00}  deep {deep:0.000}  scaled {scaledResting}/{scaledPress}{held}",
            };
        }
        finally
        {
            if (goal != null) PieceContactMass.UnregisterGoal(goal);
            PieceContactMass.Enabled = wasOn;
            openFloor = wasOpen;
            Physics.simulationMode = previous;
        }
    }

    // ---- (b) Loads sticking in a match loader ------------------------------------------------------
    // Connor, 12-26: "sometimes the matchload when spawned in sticks to the container of the matchloader."
    // On SampleScene as it ships, each of the four loaders, three ways: a load with the gate already up; a load
    // as the gate starts up (as a robot drives onto the tape, the Match Load button is live at once); the gate
    // coming down on a load. The gate is moved as MatchLoaderController moved it before 12-26 (its transform, once
    // a rendered frame at 60 fps, never waiting), then by the loader's own StepGate (a physics step at a time,
    // waiting while a loose piece is in its way). A load is JAMMED if a piece overlaps the loader's colliders by more
    // than 0.02 after 2 s, HUNG if the whole load is at rest more than 0.3 above the floor (a pin standing in a cup
    // sits 0.75-0.8 up, so the rule is on the load's lowest point, not each piece's).
    // Run 1 (as before): gate up then a load 0 of 3 at each loader; a load as the gate rises 0 of 27; the gate down
    // onto a load Blue N 8, Blue S 5, Red N 7, Red S (no gate colliders) 0 of 15. A kinematic Rigidbody on the gate
    // moved with MovePosition (the first plan) did no better (7 5 7 0) and threw a pin 5 units up: dropped.
    public static void RunBatchLoader() => ValidationUtil.RunBatch("Loader Stick", RunLoader);

    private const int LoadSteps = 200;
    // s: a load this long after the gate starts up / the gate down this long after the load + 0.2
    private static readonly float[] RisingOffsets = { 0f, 0.02f, 0.04f, 0.06f, 0.08f, 0.1f, 0.15f, 0.2f, 0.3f };
    private static readonly float[] FallingOffsets = { 0f, 0.05f, 0.1f, 0.2f, 0.3f };
    private static readonly List<float> restSeen = new List<float>();
    private static readonly string[] LoadCases = { "gate up, then a load", "a load as the gate starts up", "the gate down onto a load" };

    private static string RunLoader()
    {
        SimulationMode previous = Physics.simulationMode;
        var lines = new StringBuilder();
        var summary = new StringBuilder("\nSummary (stuck pieces / loads):");
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            foreach (bool waits in new[] { false, true })
            {
                EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
                Physics.SyncTransforms();
                TestRobot.WakePieces();
                lines.AppendLine(waits ? "As built (StepGate: a physics step at a time, waiting for a piece in its way):"
                                       : "As before 12-26 (the gate's transform set once a frame, never waiting):");
                foreach (MatchLoaderController loader in Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude).OrderBy(l => l.name))
                {
                    var so = new SerializedObject(loader);
                    Transform gate = so.FindProperty("movingAssembly").objectReferenceValue as Transform;
                    float liftHeight = so.FindProperty("liftHeight").floatValue, liftSpeed = so.FindProperty("liftSpeed").floatValue;
                    if (gate == null) { lines.AppendLine($"  {loader.name}: no gate"); continue; }
                    Vector3 down = gate.localPosition, up = down + new Vector3(0f, 0f, liftHeight);
                    loader.StepGate(false, 0f);   // learns where the gate rests, as its Start does in Play
                    Collider[] loaderColliders = loader.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).ToArray();
                    int gateColliders = gate.GetComponentsInChildren<Collider>().Count(c => !c.isTrigger);
                    int stuck = 0, loads = 0, waited = 0;
                    restSeen.Clear();
                    for (int c = 0; c < LoadCases.Length; c++)
                        foreach (int kind in new[] { 0, 4, 6 })
                            foreach (float offset in c == 0 ? new[] { 0f } : c == 1 ? RisingOffsets : FallingOffsets)
                            {
                                string verdict = LoadOnce(loader, gate, waits, down, up, liftSpeed, c, MatchLoadKind.All[kind], offset, loaderColliders, out int bad, out bool wait);
                                loads++;
                                if (bad > 0) stuck++;
                                if (wait) waited++;
                                if (bad > 0 || wait) lines.AppendLine($"  {loader.name,-22} {LoadCases[c],-28} {MatchLoadKind.All[kind],-40} at {offset:0.00} s: {verdict}");
                            }
                    restSeen.Sort();
                    string rest = restSeen.Count == 0 ? "-" : $"{restSeen[0]:0.00} / {restSeen[restSeen.Count / 2]:0.00} / {restSeen[restSeen.Count - 1]:0.00}";
                    summary.Append($"\n  {(waits ? "as built" : "before"),-8} {loader.name,-22} ({gateColliders} gate colliders) {stuck,2} / {loads}" +
                                   $"   gate still waiting at the end {waited,2}   rest above floor min/median/max {rest}");
                }
            }
        }
        finally { Physics.simulationMode = previous; }
        return $"Loader Stick:\n{lines.ToString().TrimEnd()}{summary}";
    }

    // (b2) Only "a load as the gate starts up", finely: a cup and a stack at every 0.005 s from 0 to 0.1 s after the gate
    // starts up, at each gated loader, the gate moved as before 12-26 and as built. Run 3 of (b) found one cup jammed
    // 0.09 deep at Red North 0.02 s into the rise as built, where before had none of 81: chance, or the new cadence?
    public static void RunBatchLoaderRise() => ValidationUtil.RunBatch("Loader Rise", RunLoaderRise);

    private static string RunLoaderRise()
    {
        SimulationMode previous = Physics.simulationMode;
        var lines = new StringBuilder();
        var summary = new StringBuilder("\nSummary (jammed loads / loads):");
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            foreach (bool waits in new[] { false, true })
            {
                EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
                Physics.SyncTransforms();
                TestRobot.WakePieces();
                foreach (MatchLoaderController loader in Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude).OrderBy(l => l.name))
                {
                    var so = new SerializedObject(loader);
                    Transform gate = so.FindProperty("movingAssembly").objectReferenceValue as Transform;
                    if (gate == null || gate.GetComponentsInChildren<Collider>().All(c => c.isTrigger)) continue;
                    float liftHeight = so.FindProperty("liftHeight").floatValue, liftSpeed = so.FindProperty("liftSpeed").floatValue;
                    Vector3 down = gate.localPosition, up = down + new Vector3(0f, 0f, liftHeight);
                    loader.StepGate(false, 0f);
                    Collider[] loaderColliders = loader.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).ToArray();
                    int bad = 0, loads = 0;
                    foreach (int kind in new[] { 6, 0 })
                        for (int k = 0; k <= 20; k++)
                        {
                            float offset = k * 0.005f;
                            string verdict = LoadOnce(loader, gate, waits, down, up, liftSpeed, 1, MatchLoadKind.All[kind], offset, loaderColliders, out int b, out _);
                            loads++;
                            bad += b;
                            if (b > 0) lines.AppendLine($"  {(waits ? "as built" : "before"),-8} {loader.name,-22} {MatchLoadKind.All[kind],-40} at {offset:0.000} s: {verdict}");
                        }
                    summary.Append($"\n  {(waits ? "as built" : "before"),-8} {loader.name,-22} {bad,2} / {loads}");
                }
            }
        }
        finally { Physics.simulationMode = previous; }
        return $"Loader Rise:\n{lines.ToString().TrimEnd()}{summary}";
    }

    private static string LoadOnce(MatchLoaderController loader, Transform gate, bool waits, Vector3 down, Vector3 up, float liftSpeed,
                                   int caseIndex, MatchLoadKind kind, float offset, Collider[] loaderColliders, out int bad, out bool waiting)
    {
        Place(gate, caseIndex == 1 ? down : up);
        Vector3 dest = up;
        GameObject item = null;
        float frameClock = 0f, t = 0f;
        bool moving = caseIndex == 1;
        if (caseIndex != 1) { item = loader.Spawn(kind, loader.ManualSpawnExtraHeight); TestRobot.WakePieces(item); }
        var clamps = new List<MinHeightClamp>();
        if (item != null) clamps.AddRange(item.GetComponentsInChildren<MinHeightClamp>());
        int steps = LoadSteps + (caseIndex == 1 ? Mathf.CeilToInt(offset / ValidationUtil.StepSeconds) : 0);
        for (int i = 0; i < steps + (caseIndex == 2 ? Mathf.CeilToInt((0.2f + offset) / ValidationUtil.StepSeconds) : 0); i++)
        {
            t += ValidationUtil.StepSeconds;
            if (caseIndex == 1 && item == null && t >= offset)
            {
                item = loader.Spawn(kind, loader.ManualSpawnExtraHeight);
                TestRobot.WakePieces(item);
                clamps.AddRange(item.GetComponentsInChildren<MinHeightClamp>());
            }
            if (caseIndex == 2 && !moving && t >= 0.2f + offset) { moving = true; dest = down; }
            if (moving && !waits)
            {
                // As before 12-26: once a rendered frame at 60 fps, never waiting.
                frameClock += ValidationUtil.StepSeconds;
                if (frameClock >= 1f / 60f)
                {
                    frameClock -= 1f / 60f;
                    gate.localPosition = Vector3.Lerp(gate.localPosition, dest, liftSpeed / 60f);
                    if (Vector3.Distance(gate.localPosition, dest) <= 0.01f) { gate.localPosition = dest; moving = false; }
                    Physics.SyncTransforms();
                }
            }
            foreach (MinHeightClamp c in clamps) if (c != null) ClampStep?.Invoke(c, null);
            Physics.Simulate(ValidationUtil.StepSeconds);
            // As built: the loader's own step, just after the physics step, as its coroutine runs it.
            if (moving && waits && loader.StepGate(dest == up, ValidationUtil.StepSeconds)) moving = false;
        }
        bad = 0;
        waiting = waits && caseIndex == 2 && loader.GateWaiting;
        var said = new StringBuilder();
        if (waiting) said.Append("[the gate is waiting up] ");
        if (item != null)
        {
            bool jammedAny = false;
            float loadLowest = float.PositiveInfinity, fastest = 0f;
            foreach (Rigidbody rb in item.GetComponentsInChildren<Rigidbody>())
            {
                float deepest = 0f, intoGate = 0f;
                foreach (Collider mine in rb.GetComponentsInChildren<Collider>())
                {
                    if (mine.isTrigger) continue;
                    foreach (Collider other in loaderColliders)
                        if (Physics.ComputePenetration(mine, mine.transform.position, mine.transform.rotation,
                                                       other, other.transform.position, other.transform.rotation, out _, out float d))
                        {
                            deepest = Mathf.Max(deepest, d);
                            if (other.transform.IsChildOf(gate)) intoGate = Mathf.Max(intoGate, d);
                        }
                }
                float lowest = float.PositiveInfinity;
                foreach (Collider mine in rb.GetComponentsInChildren<Collider>()) if (!mine.isTrigger) lowest = Mathf.Min(lowest, mine.bounds.min.y);
                bool jammed = deepest > 0.02f;
                jammedAny |= jammed;
                loadLowest = Mathf.Min(loadLowest, lowest);
                fastest = Mathf.Max(fastest, rb.linearVelocity.magnitude);
                restSeen.Add(lowest - 0.72f);
                said.Append($"{rb.name}: {(jammed ? "JAMMED" : "ok")} (deep {deepest:0.000}, in the gate {intoGate:0.000}, {lowest - 0.72f:0.00} above the floor) ");
            }
            bool hung = loadLowest > 0.72f + 0.3f && fastest < 0.05f;
            if (hung) said.Append("the load HUNG ");
            if (jammedAny || hung) bad = 1;
            Object.DestroyImmediate(item);
        }
        Place(gate, down);
        return said.ToString().TrimEnd();
    }

    private static void Place(Transform gate, Vector3 local)
    {
        gate.localPosition = local;
        Physics.SyncTransforms();
    }

    // What a stuck cup is held by at the end: how high its lowest point is above the floor, and the robot links
    // whose colliders come within 0.03 of its box.
    private static string Holding(Rigidbody cup, ArticulationBody root, float floorY)
    {
        Bounds b = CupBounds(cup);
        var links = new SortedSet<string>();
        foreach (Collider c in Physics.OverlapBox(b.center, b.extents + Vector3.one * 0.03f, Quaternion.identity,
                                                  Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (c.transform.IsChildOf(root.transform))
            {
                ArticulationBody link = c.GetComponentInParent<ArticulationBody>();
                links.Add(link != null ? link.name : c.name);
            }
        return $"rests {b.min.y - floorY:0.00} up, touching {(links.Count == 0 ? "nothing" : string.Join(", ", links))}";
    }

    // ---- (c) A robot at a loader, the load dropped on it ---------------------------------------------
    // The case (b) could not see: the robot in the loader's mouth when the load drops, still pushing in, then
    // backing away. On SampleScene, each robot square in front of a gated loader (gate up), its front RollGap
    // short of the spawn point's line, rolls in at full throttle for 1 s, the load drops (the manual height),
    // it keeps pressing 1.5 s, backs off 3 units and coasts. A load is STUCK if a piece is JAMMED in the loader
    // (overlapping it by more than 0.02), CAME more than 1 unit with the robot, or has a robot part inside it.
    public static void RunBatchLoaderRobot() => ValidationUtil.RunBatch("Loader Robot Stick", RunLoaderRobot);

    private static readonly string[] RobotLoaders = { "MatchLoaderRedNorth", "MatchLoaderBlueSouth" };
    private const float RollGap = 3f;
    private const int RollSteps = 100, HoldSteps = 150;

    private static string RunLoaderRobot()
    {
        var lines = new StringBuilder();
        var summary = new StringBuilder("\nSummary (stuck loads / loads):");
        foreach (string name in Robots)
        {
            GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == name);
            if (prefab == null) { lines.AppendLine($"'{name}': not found"); continue; }
            foreach (int fix in Fixes)
            {
                int stuck = 0, n = 0;
                lines.AppendLine($"'{name}', {FixNames[fix]}:");
                foreach (string loaderName in RobotLoaders)
                    foreach (int way in new[] { 1, -1 })
                        foreach (int kind in new[] { 0, 6 })
                        {
                            Result r = AtLoader(prefab, loaderName, way, MatchLoadKind.All[kind], fix);
                            n++;
                            if (r.Stuck) stuck++;
                            lines.AppendLine($"    {loaderName,-22} {(way > 0 ? "forward" : "reverse"),-8} {MatchLoadKind.All[kind],-40} {r.Line}");
                        }
                summary.Append($"\n  {name,-18} {FixNames[fix],-28} {stuck,2} / {n}");
            }
        }
        return $"Loader Robot Stick:\n{lines.ToString().TrimEnd()}{summary}";
    }

    private static Result AtLoader(GameObject prefab, string loaderName, int way, MatchLoadKind kind, int fix)
    {
        SimulationMode previous = Physics.simulationMode;
        bool wasOn = PieceContactMass.Enabled;
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            PieceContactMass.Enabled = fix != 0;
            ArticulationBody root = TestRobot.SpawnPrepared(prefab, true, out RobotMotorController motor, out float floorY);
            MatchLoaderController loader = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
                .FirstOrDefault(l => l.name == loaderName);
            if (loader == null) return new Result { Line = "no such loader" };
            var so = new SerializedObject(loader);
            if (so.FindProperty("movingAssembly").objectReferenceValue is Transform gate)
                gate.localPosition += new Vector3(0f, 0f, so.FindProperty("liftHeight").floatValue);
            Physics.SyncTransforms();
            if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
                return new Result { Line = "no perimeter" };
            Vector3 s = loader.SpawnAnchor.position;
            var walls = new (float d, Vector3 inward)[]
                { (s.x - minX, Vector3.right), (maxX - s.x, Vector3.left), (s.z - minZ, Vector3.forward), (maxZ - s.z, Vector3.back) };
            Vector3 inward = walls.OrderBy(w => w.d).First().inward;

            // Turn the robot so its line points at the loader, and put its front RollGap short of the spawn line.
            TestRobot.StepDriven(motor, 0f, 0f, 50);
            ArticulationBody[] bodies = root.GetComponentsInChildren<ArticulationBody>(true);
            Vector3 dir = Vector3.ProjectOnPlane(motor.DriveForwardWorld, Vector3.up).normalized * way;
            Quaternion turn = Quaternion.FromToRotation(dir, -inward);
            Vector3 com = Com(bodies);
            float front = 0f;
            foreach (Collider c in root.GetComponentsInChildren<Collider>())
            {
                if (c.isTrigger) continue;
                for (int i = 0; i < 8; i++) front = Mathf.Max(front, Vector3.Dot(Corner(c.bounds, i) - com, dir));
            }
            Vector3 rel = turn * (com - root.transform.position);
            Vector3 frontAt = new Vector3(s.x, 0f, s.z) + inward * RollGap;
            Vector3 rootAt = frontAt + inward * front - new Vector3(rel.x, 0f, rel.z);
            rootAt.y = root.transform.position.y;
            root.TeleportRoot(rootAt, turn * root.transform.rotation);
            Physics.SyncTransforms();
            TestRobot.StepDriven(motor, 0f, 0f, SettleSteps);
            dir = -inward;

            // Roll in, the load drops, keep pressing.
            var clamps = new List<MinHeightClamp>();
            for (int i = 0; i < RollSteps; i++) Step(motor, clamps, way);
            GameObject item = loader.Spawn(kind, loader.ManualSpawnExtraHeight);
            TestRobot.WakePieces(item);
            clamps.AddRange(item.GetComponentsInChildren<MinHeightClamp>());
            for (int i = 0; i < HoldSteps; i++) Step(motor, clamps, way);
            Rigidbody[] pieces = item.GetComponentsInChildren<Rigidbody>();
            Vector3[] pressedAt = pieces.Select(p => p.worldCenterOfMass).ToArray();
            Vector3 robotPressed = Com(bodies);

            Vector3 back = -dir;
            for (int i = 0; i < BackStepsMax && Vector3.Dot(Com(bodies) - robotPressed, back) < BackOff; i++) Step(motor, clamps, -way);
            for (int i = 0; i < CoastSteps; i++) Step(motor, clamps, 0f);

            Collider[] loaderColliders = loader.GetComponentsInChildren<Collider>().Where(c => !c.isTrigger).ToArray();
            float robotWent = Vector3.Dot(Com(bodies) - robotPressed, back);
            bool stuck = false;
            var said = new StringBuilder();
            for (int k = 0; k < pieces.Length; k++)
            {
                Rigidbody p = pieces[k];
                float deep = 0f;
                foreach (Collider mine in p.GetComponentsInChildren<Collider>())
                {
                    if (mine.isTrigger) continue;
                    foreach (Collider other in loaderColliders)
                        if (Physics.ComputePenetration(mine, mine.transform.position, mine.transform.rotation,
                                                       other, other.transform.position, other.transform.rotation, out _, out float d))
                            deep = Mathf.Max(deep, d);
                }
                float came = Vector3.Dot(p.worldCenterOfMass - pressedAt[k], back);
                string inside = Inside(p, root);
                bool jammed = deep > 0.02f, with = came > CameWith;
                stuck |= jammed || with || inside != null;
                said.Append($"{p.name}: {(jammed ? "JAMMED" : with ? "CAME" : inside != null ? "INSIDE " + inside : "ok")} " +
                            $"(deep {deep:0.000}, came {came:0.00}{(jammed || with || inside != null ? ", " + Holding(p, root, floorY) : "")})  ");
            }
            return new Result { Stuck = stuck, Line = $"{(stuck ? "STUCK" : "ok   ")}  robot back {robotWent:0.0}  {said.ToString().TrimEnd()}" };
        }
        finally
        {
            PieceContactMass.Enabled = wasOn;
            Physics.simulationMode = previous;
        }
    }

    // ---- (d) What PieceContactMass costs ---------------------------------------------------------------
    // On SampleScene with every piece registered, 654V_v3 drives the same script out into the field's pieces with
    // PieceContactMass off and on, twice each (off, on, off, on), and only Physics.Simulate is timed. Off is the
    // game before it: no robot collider flagged, no subscription.
    public static void RunBatchCost() => ValidationUtil.RunBatch("Piece Stick Cost", RunCost);

    private static readonly (float throttle, float turn, int steps)[] CostDrive =
        { (1f, 0f, 250), (0.6f, 1f, 120), (1f, 0f, 250), (-1f, 0f, 150), (0.8f, -1f, 150), (1f, 0f, 300) };

    private static string RunCost()
    {
        var lines = new StringBuilder("Piece Stick Cost: ms per physics step, the same drive with PieceContactMass off and on");
        GameObject prefab = RoboSimPaths.RobotPrefabs().FirstOrDefault(p => p.name == "654V_v3");
        if (prefab == null) return "Piece Stick Cost: no 654V_v3";
        SimulationMode previous = Physics.simulationMode;
        bool wasOn = PieceContactMass.Enabled;
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            foreach (bool on in new[] { false, true, false, true })
            {
                PieceContactMass.Enabled = on;
                TestRobot.SpawnPrepared(prefab, true, out RobotMotorController motor, out _);
                TestRobot.StepDriven(motor, 0f, 0f, SettleSteps);
                List<MinHeightClamp> clamps = Object.FindObjectsByType<MinHeightClamp>(FindObjectsInactive.Exclude).ToList();
                PieceContactMass.ResetCounters();
                var watch = new System.Diagnostics.Stopwatch();
                int steps = 0;
                foreach ((float throttle, float turn, int n) in CostDrive)
                    for (int i = 0; i < n; i++)
                    {
                        motor.SetManualInput(throttle, turn);
                        motor.ApplyStep(ValidationUtil.StepSeconds);
                        foreach (MinHeightClamp c in clamps) if (c != null) ClampStep?.Invoke(c, null);
                        watch.Start();
                        Physics.Simulate(ValidationUtil.StepSeconds);
                        watch.Stop();
                        steps++;
                    }
                lines.Append($"\n  {(on ? "on " : "off")}  {watch.Elapsed.TotalMilliseconds / steps:0.000} ms a step over {steps} steps; " +
                             $"{PieceContactMass.PieceCount} pieces and {PieceContactMass.RobotLinkCount} robot links registered, " +
                             $"{PieceContactMass.ScaledPairs} robot-piece pairs scaled");
            }
        }
        finally
        {
            PieceContactMass.Enabled = wasOn;
            Physics.simulationMode = previous;
        }
        return lines.ToString();
    }

    private static void Step(RobotMotorController motor, List<MinHeightClamp> clamps, float throttle)
    {
        motor.SetManualInput(throttle, 0f);
        motor.ApplyStep(ValidationUtil.StepSeconds);
        foreach (MinHeightClamp c in clamps) if (c != null) ClampStep?.Invoke(c, null);
        Physics.Simulate(ValidationUtil.StepSeconds);
    }

    // F3: a convex MeshCollider over the cup's own collider corners, on the cup, so the cup is solid. Its mass,
    // centre of mass and inertia are kept as they were, so only the shape changes.
    private static void AddCore(Rigidbody cup)
    {
        var points = new List<Vector3>();
        foreach (BoxCollider box in cup.GetComponentsInChildren<BoxCollider>())
            for (int i = 0; i < 8; i++)
            {
                Vector3 local = box.center + Vector3.Scale(box.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                points.Add(cup.transform.InverseTransformPoint(box.transform.TransformPoint(local)));
            }
        var tris = new List<int>();
        for (int i = 1; i + 1 < points.Count; i++) { tris.Add(0); tris.Add(i); tris.Add(i + 1); }
        var mesh = new Mesh { name = "CupCore" };
        mesh.SetVertices(points);
        mesh.SetTriangles(tris, 0);
        Vector3 com = cup.centerOfMass, inertia = cup.inertiaTensor;
        Quaternion inertiaRot = cup.inertiaTensorRotation;
        var core = new GameObject("CupCore");
        core.transform.SetParent(cup.transform, false);
        var mc = core.AddComponent<MeshCollider>();
        mc.sharedMesh = mesh;
        mc.convex = true;
        mc.sharedMaterial = cup.GetComponentInChildren<BoxCollider>().sharedMaterial;
        cup.centerOfMass = com;
        cup.inertiaTensor = inertia;
        cup.inertiaTensorRotation = inertiaRot;
        Physics.SyncTransforms();
    }

    private static readonly MethodInfo ClampStep =
        typeof(MinHeightClamp).GetMethod("FixedUpdate", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    // TestRobot.StepDriven, with the cup's floor clamp stepped too.
    private static void Drive(RobotMotorController motor, MinHeightClamp clamp, float throttle, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            motor.SetManualInput(throttle, 0f);
            motor.ApplyStep(ValidationUtil.StepSeconds);
            ClampStep?.Invoke(clamp, null);
            Physics.Simulate(ValidationUtil.StepSeconds);
        }
    }

    // A robot collider on the cup's axis, through its middle 80%, or null. The cup's walls are a hollow
    // ring, so a robot part there is inside it.
    private static string Inside(Rigidbody cup, ArticulationBody root)
    {
        Vector3 axis = Axis(cup, out Vector3 middle, out float halfLength);
        var hits = new Collider[16];
        for (int k = -3; k <= 3; k++)
        {
            Vector3 p = middle + axis * (k / 3f * 0.8f * halfLength);
            int n = Physics.OverlapSphereNonAlloc(p, 0.05f, hits, ~0, QueryTriggerInteraction.Ignore);
            for (int h = 0; h < n; h++)
                if (hits[h].attachedArticulationBody != null && hits[h].transform.IsChildOf(root.transform))
                    return hits[h].attachedArticulationBody.name;
        }
        return null;
    }

    // The deepest overlap of any cup collider with any robot collider.
    private static float Deepest(Rigidbody cup, ArticulationBody root)
    {
        float deepest = 0f;
        Collider[] mine = cup.GetComponentsInChildren<Collider>();
        Bounds b = CupBounds(cup);
        foreach (Collider other in Physics.OverlapBox(b.center, b.extents + Vector3.one * 0.05f, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
        {
            if (other.attachedArticulationBody == null || !other.transform.IsChildOf(root.transform)) continue;
            foreach (Collider c in mine)
            {
                if (c.isTrigger) continue;
                if (Physics.ComputePenetration(c, c.transform.position, c.transform.rotation,
                                               other, other.transform.position, other.transform.rotation, out _, out float d))
                    deepest = Mathf.Max(deepest, d);
            }
        }
        return deepest;
    }

    // The cup's long axis: the longest direction of its collider corners (power iteration on their spread).
    private static Vector3 Axis(Rigidbody cup, out Vector3 middle, out float halfLength)
    {
        var corners = new List<Vector3>();
        foreach (BoxCollider box in cup.GetComponentsInChildren<BoxCollider>())
            for (int i = 0; i < 8; i++)
            {
                Vector3 local = box.center + Vector3.Scale(box.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                corners.Add(box.transform.TransformPoint(local));
            }
        middle = Vector3.zero;
        foreach (Vector3 c in corners) middle += c;
        middle /= Mathf.Max(corners.Count, 1);
        Vector3 v = Vector3.up;
        for (int it = 0; it < 30; it++)
        {
            Vector3 next = Vector3.zero;
            foreach (Vector3 c in corners) { Vector3 d = c - middle; next += d * Vector3.Dot(d, v); }
            if (next.sqrMagnitude < 1e-12f) break;
            v = next.normalized;
        }
        halfLength = 0f;
        foreach (Vector3 c in corners) halfLength = Mathf.Max(halfLength, Mathf.Abs(Vector3.Dot(c - middle, v)));
        return v;
    }

    private static Bounds CupBounds(Rigidbody cup)
    {
        Bounds b = default;
        bool has = false;
        foreach (Collider c in cup.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger) continue;
            if (!has) { b = c.bounds; has = true; } else b.Encapsulate(c.bounds);
        }
        return b;
    }

    private static float Support(Bounds b, Vector3 d)
    {
        float best = float.NegativeInfinity;
        for (int i = 0; i < 8; i++) best = Mathf.Max(best, Vector3.Dot(Corner(b, i), d));
        return best;
    }

    private static Vector3 Corner(Bounds b, int i) => b.center + Vector3.Scale(b.extents,
        new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));

    private static Vector3 Com(ArticulationBody[] bodies)
    {
        Vector3 sum = Vector3.zero;
        float mass = 0f;
        foreach (ArticulationBody b in bodies) { sum += b.worldCenterOfMass * b.mass; mass += b.mass; }
        return mass > 0f ? sum / mass : Vector3.zero;
    }
}
