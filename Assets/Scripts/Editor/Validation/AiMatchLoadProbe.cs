using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using Object = UnityEngine.Object;

// Slice 3e of Docs/Autonomous-Opponents.md, the part measured first: where a match loader puts a load,
// and how 654V_v3 can take one. A PROBE. It measures, and claims nothing about the game (only that it
// found what it measures with). Not in validate-all.
//
//   - RunBatchShape, edit mode: every loader on SampleScene and LiteScene. Where it stands, which way the
//     field is, its spawn point, its tape, its gate (the moving part), and its SILHOUETTE: at each height,
//     how far into the field the first solid thing stands, seen from the field through the spawn point.
//     Then each of the 8 loads dropped there with no robot, at the automatic height and the manual one:
//     where it comes to rest, how it lies, and what it rests on.
//
//   Unity -batchmode -quit -projectPath . -executeMethod AiMatchLoadProbe.RunBatchShape -logFile <log>
//
// The field scenes are opened and never saved.
[InitializeOnLoad]
public static class AiMatchLoadProbe
{
    private const string Name = "AiMatchLoadProbe";
    private const float Step = 0.1f;           // height step of the silhouettes
    private const int SettleSteps = 300;       // 3 s at 100 Hz

    static AiMatchLoadProbe()
    {
        Register(Name, Session, Restore, 1800);
        Register(FullName, FullSession, () => RestoreSelectedModel(FullName), 1800);
    }

    public static void RunBatch()
    {
        StartAiSession(Name);
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    // ============================================================================================
    // The shape (edit mode)
    // ============================================================================================

    public static void RunBatchShape() => ValidationUtil.RunBatch("AI Match Load Shape", () =>
    {
        var r = new StringBuilder();
        foreach (string path in new[] { RoboSimPaths.LiteScene, RoboSimPaths.MainScene })
        {
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            Physics.SyncTransforms();
            r.AppendLine($"== {path}");
            if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
            { r.AppendLine("  no perimeter walls"); continue; }
            r.AppendLine($"  field interior x {minX:F2}..{maxX:F2}, z {minZ:F2}..{maxZ:F2}");
            foreach (MatchLoaderController loader in Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
                         .OrderBy(l => l.name))
                r.Append(Describe(loader, minX, maxX, minZ, maxZ));
        }
        return r.ToString();
    });

    private static string Describe(MatchLoaderController loader, float minX, float maxX, float minZ, float maxZ)
    {
        var r = new StringBuilder();
        Transform spawn = loader.SpawnAnchor;
        Vector3 s = spawn.position;

        // The wall it stands on: the nearest of the four, and the field's side of it.
        var walls = new (float d, Vector3 inward, string name)[]
        {
            (s.x - minX, Vector3.right, "-X wall"), (maxX - s.x, Vector3.left, "+X wall"),
            (s.z - minZ, Vector3.forward, "-Z wall"), (maxZ - s.z, Vector3.back, "+Z wall"),
        };
        var wall = walls.OrderBy(w => Mathf.Abs(w.d)).First();
        Vector3 inward = wall.inward;
        float floorY = FloorUnder(s + inward * 4f);
        r.AppendLine($"  {loader.name} ({loader.Alliance}): root ({loader.transform.position.x:F2}, {loader.transform.position.z:F2}); " +
                     $"spawn at ({s.x:F2}, {s.y:F2}, {s.z:F2}), {s.y - floorY:F2} above the floor, {wall.d:F2} into the field from the {wall.name} " +
                     $"(field side ({inward.x:F0}, {inward.z:F0})); spawn up {Fmt(loader.SpawnRotation * Vector3.up)}, lean {loader.SpawnLeanDegrees:F1}, " +
                     $"tilt {loader.SpawnTiltDegrees:F1}; manual extra height {loader.ManualSpawnExtraHeight:F2}");

        // Its tape and its gate, read off the serialized fields (the game keeps them private).
        var so = new SerializedObject(loader);
        Transform gate = so.FindProperty("movingAssembly").objectReferenceValue as Transform;
        float liftHeight = so.FindProperty("liftHeight").floatValue;
        if (gate != null)
        {
            Bounds gb = BoundsOf(gate);
            Vector3 lift = gate.parent != null ? gate.parent.TransformVector(new Vector3(0f, 0f, liftHeight)) : new Vector3(0f, 0f, liftHeight);
            r.AppendLine($"    gate {gate.name}: bounds {Fmt(gb)}; lifts by {Fmt(lift)} (world) when a robot is on the tape");
        }
        foreach (MatchLoadTrigger trigger in Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsInactive.Exclude))
        {
            if (new SerializedObject(trigger).FindProperty("mainController").objectReferenceValue != loader) continue;
            foreach (Collider c in trigger.GetComponentsInChildren<Collider>())
                r.AppendLine($"    tape {trigger.name}/{c.name} ({(c.isTrigger ? "trigger" : "SOLID")}): bounds {Fmt(c.bounds)}");
        }

        // Its own solid colliders.
        Bounds all = default;
        bool any = false;
        foreach (Collider c in loader.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger) continue;
            if (!any) { all = c.bounds; any = true; } else all.Encapsulate(c.bounds);
        }
        r.AppendLine($"    loader colliders: {(any ? Fmt(all) : "none")}; under the root: {loader.GetComponentsInChildren<Collider>().Length}");

        // The silhouette through the spawn point, and 0.6 either side of it along the wall.
        Vector3 side = Vector3.Cross(Vector3.up, inward);
        foreach (float off in new[] { -0.6f, 0f, 0.6f })
        {
            r.Append($"    silhouette {off:+0.0;-0.0;0.0} along the wall (height above floor: units into the field from the spawn point, what):");
            string lastWhat = null;
            float lastReach = float.NaN, bandFrom = 0f;
            int n = Mathf.CeilToInt((s.y + 3f - floorY) / Step);
            for (int k = 0; k <= n; k++)
            {
                float y = floorY + (k + 0.5f) * Step;
                string what = "nothing";
                float reach = float.NegativeInfinity;
                if (k < n)
                {
                    Vector3 from = new Vector3(s.x, y, s.z) + side * off + inward * 8f;
                    RaycastHit best = default;
                    bool hit = false;
                    foreach (RaycastHit h in Physics.RaycastAll(from, -inward, 16f, ~0, QueryTriggerInteraction.Ignore))
                    {
                        if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic) continue;   // loose things
                        if (h.collider.GetComponentInParent<RobotMotorController>() != null) continue;
                        if (!hit || h.distance < best.distance) { best = h; hit = true; }
                    }
                    if (hit) { reach = 8f - best.distance; what = Category(best.collider, loader); }
                }
                bool same = what == lastWhat && (float.IsNegativeInfinity(reach) ? float.IsNegativeInfinity(lastReach) : Mathf.Abs(reach - lastReach) < 0.06f);
                if (k > 0 && (!same || k == n))
                    r.Append($" {bandFrom:F1}-{y - Step * 0.5f - floorY:F1}: {(float.IsNegativeInfinity(lastReach) ? "-" : lastReach.ToString("F2"))} {lastWhat};");
                if (k == 0 || !same) { bandFrom = y - Step * 0.5f - floorY; lastWhat = what; lastReach = reach; }
            }
            r.AppendLine();
        }

        // Each load dropped there, nobody under it.
        foreach (float extra in new[] { 0f, loader.ManualSpawnExtraHeight })
            foreach (MatchLoadKind kind in MatchLoadKind.All)
            {
                GameObject load = loader.Spawn(kind, extra);
                TestRobot.WakePieces(load);
                Physics.SyncTransforms();
                for (int step = 0; step < SettleSteps; step++) Physics.Simulate(0.01f);
                Physics.SyncTransforms();
                r.Append($"    drop {kind} from +{extra:F1}:");
                foreach (Rigidbody body in load.GetComponentsInChildren<Rigidbody>())
                {
                    Bounds b = BoundsOf(body.transform);
                    Vector3 c = b.center;
                    Vector3 d = c - s;
                    float into = Vector3.Dot(d, inward), along = Vector3.Dot(d, side);
                    float tilt = Vector3.Angle(body.transform.up, Vector3.up);
                    string on = RestsOn(body, b);
                    r.Append($" {body.name.Split(' ')[0]} centre {into:F2} into the field, {along:+0.00;-0.00} along, bottom {b.min.y - floorY:F2} " +
                             $"above the floor, top {b.max.y - floorY:F2}, axis {Mathf.Min(tilt, 180f - tilt):F0} deg off vertical, " +
                             $"{(body.IsSleeping() ? "asleep" : $"moving {body.linearVelocity.magnitude:F2}")}, rests on {on};");
                }
                r.AppendLine();
                Object.DestroyImmediate(load);
            }
        return r.ToString();
    }

    // What is under the piece: the solid colliders a box just under its bottom touches, by category.
    private static string RestsOn(Rigidbody body, Bounds b)
    {
        var names = new SortedSet<string>();
        Collider[] hits = Physics.OverlapBox(new Vector3(b.center.x, b.min.y, b.center.z), new Vector3(b.extents.x, 0.06f, b.extents.z),
            Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
        foreach (Collider c in hits)
        {
            if (c.attachedRigidbody == body) continue;
            names.Add(c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic ? $"piece {c.attachedRigidbody.name.Split(' ')[0]}" : Category(c, null));
        }
        return names.Count == 0 ? "nothing" : string.Join("+", names);
    }

    private static string Category(Collider c, MatchLoaderController loader)
    {
        for (Transform t = c.transform; t != null; t = t.parent)
        {
            if (loader != null && t == loader.transform) return $"loader:{c.name}";
            if (t.GetComponent<MatchLoaderController>() != null) return $"a loader:{c.name}";
            if (t.name == "Perimeter") return "wall";
            if (t.name.StartsWith("Floor") || t.name.Contains("Tile")) return "floor";
        }
        return c.name;
    }

    private static Bounds BoundsOf(Transform t)
    {
        Bounds b = default;
        bool any = false;
        foreach (Collider c in t.GetComponentsInChildren<Collider>())
        {
            if (c.isTrigger) continue;
            if (!any) { b = c.bounds; any = true; } else b.Encapsulate(c.bounds);
        }
        return b;
    }

    private static float FloorUnder(Vector3 at)
    {
        float lowest = float.PositiveInfinity;
        foreach (RaycastHit h in Physics.RaycastAll(new Vector3(at.x, at.y + 20f, at.z), Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.attachedRigidbody == null || h.collider.attachedRigidbody.isKinematic) lowest = Mathf.Min(lowest, h.point.y);
        return float.IsPositiveInfinity(lowest) ? 0f : lowest;
    }

    private static string Fmt(Vector3 v) => $"({v.x:F2}, {v.y:F2}, {v.z:F2})";
    private static string Fmt(Bounds b) => $"min {Fmt(b.min)} max {Fmt(b.max)}";

    // ============================================================================================
    // The takes (Play sessions)
    // ============================================================================================

    private static AiDriver driver;
    private static AiScore scorer;
    private static IntakePull floorIntake, scoringIntake;
    private static GameObject robot;
    private static MatchLoaderController loader;
    private static Vector3 inward, side, spawnAt;
    private static float wallX;   // the wall's line along `inward`: a point's distance from the wall is Dot(p, inward) - wallX
    private static float floorY;
    private static HashSet<Rigidbody> fieldPieces;
    private static bool tracing;

    // Finds the AI robot and its parts, and `chosen` loader's wall. False (with a claim) if anything is missing.
    private static bool Setup(Func<MatchLoaderController[], MatchLoaderController> choose)
    {
        RobotMotorController ai = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None)
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        Claim(driver != null, "there is an AI robot that can drive");
        if (driver == null) return false;
        robot = ai.GetComponentInParent<AiRobot>().gameObject;
        _ = driver.Position;   // AiDriver measures the robot on first ask
        scorer = robot.GetComponent<AiScore>();
        floorIntake = AiPickup.FloorIntake(robot);
        scoringIntake = AiScore.ScoringIntake(robot);
        loader = choose(Object.FindObjectsByType<MatchLoaderController>(FindObjectsSortMode.None));
        Claim(loader != null && floorIntake != null && scoringIntake != null && scorer != null, "a loader, and v3's two intakes and scorer");
        if (loader == null || floorIntake == null || scoringIntake == null || scorer == null) return false;
        spawnAt = loader.SpawnAnchor.position;
        RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ);
        inward = spawnAt.x > maxX - 2f ? Vector3.left : spawnAt.x < minX + 2f ? Vector3.right : spawnAt.z > maxZ - 2f ? Vector3.back : Vector3.forward;
        side = Vector3.Cross(Vector3.up, inward);
        wallX = inward == Vector3.left ? -maxX : inward == Vector3.right ? minX : inward == Vector3.back ? -maxZ : minZ;
        floorY = FloorUnder(spawnAt + inward * 4f);
        Note($"the loader {loader.name} ({loader.Alliance}): spawn at ({spawnAt.x:F2}, {spawnAt.z:F2}), {FromWall(spawnAt):F2} from the wall, field side ({inward.x:F0}, {inward.z:F0})");
        Note($"v3: front reach {driver.FrontReach:F2}, rear {driver.RearReach:F2}; floor intake {MouthBox(floorIntake)}, holds {floorIntake.maxHeld}; " +
             $"scoring intake {MouthBox(scoringIntake)}, holds {scoringIntake.maxHeld}");

        // Nothing loose near the loader but what the probe puts there.
        foreach (Rigidbody p in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).Where(p => GamePiece.IsPiece(p.gameObject)))
            if (Planar(p.worldCenterOfMass, spawnAt) < 7f) { Note($"took away {p.name} at ({p.worldCenterOfMass.x:F1}, {p.worldCenterOfMass.z:F1})"); Object.Destroy(p.gameObject); }
        fieldPieces = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(p => GamePiece.IsPiece(p.gameObject) && Planar(p.worldCenterOfMass, spawnAt) >= 7f));
        return true;
    }

    // ---- LiteScene: every load into the parked robot, then onto a goal --------------------------

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        Doing = "the field";
        if (!Setup(all => all.Length == 1 ? all[0] : null)) yield break;
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None);
        GoalStack empty = goals.FirstOrDefault(g => g.name.StartsWith("GoalRed"));
        GoalStack withPin = goals.OrderBy(g => Planar(FieldLayout.PositionOf(g), FieldCentre())).First();
        Note($"goals: empty {empty?.name} {empty?.DescribeStack()}, with a pin {withPin.name} {withPin.DescribeStack()}");

        tracing = Array.IndexOf(Environment.GetCommandLineArgs(), "-loadProbeTrace") >= 0;
        // Each load, the goal it goes on, and whether to clear up after it (or build on what it left).
        // Everything turns over on the way (the top lands first), so a stack with the pin at the bottom
        // lands its cup first, and needs a pin to go on.
        var plan = new List<(MatchLoadKind kind, GoalStack goal, bool clear)>();
        if (tracing)
        {
            // Built up on the alliance goal: a pin, a cup on it, then stacks pin first on that cup.
            plan.Add((MatchLoadKind.All[4], null, false));
            plan.Add((MatchLoadKind.All[7], null, false));
            plan.Add((MatchLoadKind.All[0], null, false));
            plan.Add((MatchLoadKind.All[3], null, true));
            plan.Add((MatchLoadKind.All[5], null, false));
            plan.Add((MatchLoadKind.All[6], null, false));
            plan.Add((MatchLoadKind.All[1], null, false));
            plan.Add((MatchLoadKind.All[2], null, true));
        }
        else
            foreach (MatchLoadKind kind in MatchLoadKind.All.Concat(MatchLoadKind.All.Where(k => k.Pieces == MatchLoadPieces.Stack).Select(k => k.WithPinBottom(true))))
            {
                bool cupFirst = kind.Pieces == MatchLoadPieces.Cup || (kind.Pieces == MatchLoadPieces.Stack && kind.PinBottom);
                plan.Add((kind, cupFirst ? withPin : empty, true));
            }
        var done = new List<Take>();
        foreach (var step in plan)
        {
            MatchLoadKind kind = step.kind;
            var t = new Take { label = kind.ToString(), pieces = kind.HasPin && kind.HasCup ? 2 : 1 };
            Doing = "load: " + t.label;
            foreach (object _ in ParkNoseIn(t)) yield return null;
            foreach (object _ in DropIn(t, kind)) yield return null;
            if (t.held > 0)
            {
                foreach (object _ in BackOff()) yield return null;
                GoalStack goal = step.goal;
                if (tracing)
                {
                    foreach (object _ in HandOver(t)) yield return null;
                    var held = new List<Rigidbody>();
                    scoringIntake.HeldPieces(held);
                    goal = held.Count > 0 && empty.TryGetSeat(held[0], out _) ? empty : withPin;
                }
                foreach (object _ in ScoreIt(t, goal)) yield return null;
            }
            Note(t.Line());
            done.Add(t);
            if (step.clear) foreach (object _ in ClearUp()) yield return null;
        }
        Note("SUMMARY:");
        foreach (Take t in done) Note("  " + t.Short());
    }

    // ---- SampleScene: the gate ------------------------------------------------------------------

    private const string FullName = "AiMatchLoadProbeFull";

    public static void RunBatchFull()
    {
        RequireBatchMode(FullName);
        UnityEngine.SceneManagement.Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddFresh(scene, out List<string> blockers);
        if (blockers.Count > 0) Debug.LogWarning("AiMatchLoadProbeFull: the AI robot's spot has " + string.Join(", ", blockers));
        GiveThePlayer(FullName, AddTestAiRobot.AiPrefabPath);
        Begin(FullName);
    }

    private static IEnumerator FullSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        Doing = "the field";
        if (!Setup(all => all.Where(l => l.Alliance == Alliance.Blue)
                .OrderBy(l => Planar(l.SpawnAnchor.position, robot != null ? robot.transform.position : Vector3.zero)).FirstOrDefault()))
            yield break;
        var so = new SerializedObject(loader);
        Transform gate = so.FindProperty("movingAssembly").objectReferenceValue as Transform;
        Note($"the gate {gate?.name} starts at local {gate?.localPosition}");

        var done = new List<Take>();
        for (int k = 0; k < 4; k++)
        {
            bool tagged = k >= 2;
            if (tagged)
                foreach (Transform t2 in robot.GetComponentsInChildren<Transform>(true))
                    if (t2.GetComponent<ArticulationBody>() != null || t2.GetComponent<Rigidbody>() != null) t2.gameObject.tag = AiRobot.PlayerTag;
            var t = new Take { label = $"stack, {(tagged ? "robot tagged Player" : "robot untagged")} #{k % 2 + 1}", pieces = 2 };
            Doing = t.label;
            foreach (object _ in ParkNoseIn(t)) yield return null;
            Vector3 gateBefore = gate != null ? gate.localPosition : Vector3.zero;
            foreach (object _ in DropIn(t, MatchLoadKind.All[0])) yield return null;
            t.note += $"gate moved {(gate != null ? (gate.localPosition - gateBefore).magnitude : 0f):F2} while parked " +
                      $"(at {(gate != null ? gate.localPosition.ToString() : "-")}), robot on the tape {loader.RobotOnTape}. ";
            Note(t.Line());
            done.Add(t);
            foreach (object _ in BackOff()) yield return null;
            foreach (object _ in ClearUp()) yield return null;
        }
        Note("SUMMARY:");
        foreach (Take t in done) Note("  " + t.Short());
    }

    // ---- The moves ------------------------------------------------------------------------------

    private sealed class Take
    {
        public string label, load = "", hanging = "", scored = "", goal = "", note = "", floorOrder = "", scoringOrder = "";
        public int pieces, held;
        public float parkedAt = float.NaN, mouthAt = float.NaN, seconds = float.NaN, scoreSeconds = float.NaN;
        public string Line() => $"take {label}: parked with the wheels' middle {Fmt(parkedAt)} from the wall (mouth {Fmt(mouthAt)}); " +
                                $"holds {held} of {pieces} {Fmt(seconds)} s after the drop{(load.Length > 0 ? $" (not held: {load})" : "")}; " +
                                $"floor intake, slot 0 first (halves along up): {floorOrder}; scoring intake after the hand-over, slot 0 first " +
                                $"(halves along the robot's forward, the AHEAD half first): {scoringOrder}; " +
                                $"hanging over the goal, lowest first: {hanging}; score {scored} in {Fmt(scoreSeconds)} s; goal now {goal}. {note}";
        public string Short() => $"{label}: {held}/{pieces}; floor {floorOrder}; scoring {scoringOrder}; hanging {hanging}; {scored}; goal {goal}. {note}";
    }

    // Out in front of the loader, square on with the floor intake's mouth on the spawn point's line, then
    // in until the loader stops it.
    private static IEnumerable ParkNoseIn(Take t)
    {
        Vector2 mouth = driver.BodyPoint(floorIntake.MouthCentre);
        Vector3 spot = spawnAt + inward * (mouth.y + 4.5f) - side * mouth.x;
        driver.DriveTo(new Vector3(spot.x, 0f, spot.z));
        float t0 = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 30f) yield return null;
        driver.Swing(mouth, spawnAt, 0.05f, 90f);
        t0 = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 5f) yield return null;
        driver.Stop();
        foreach (object _ in Hold(0.3f)) yield return null;
        Vector3 beyond = spawnAt - inward * 3f;
        float started = Time.time, stillSince = Time.time;
        Vector2 last = driver.Position;
        while (Time.time - started < 6f)
        {
            driver.Reach(mouth, beyond, 2f);
            if ((driver.Position - last).magnitude > 0.02f) { last = driver.Position; stillSince = Time.time; }
            if (Time.time - stillSince > 0.4f) break;
            yield return null;
        }
        driver.Stop();
        foreach (object _ in Hold(0.4f)) yield return null;
        t.parkedAt = FromWall(Flat3(driver.Position));
        t.mouthAt = FromWall(floorIntake.MouthCentre);
    }

    // The intake running, the load dropped from the manual height, until the intake has it all or 3 s.
    private static IEnumerable DropIn(Take t, MatchLoadKind kind)
    {
        floorIntake.intakeMotor.SetInput(floorIntake.reverseDirection ? -1f : 1f);
        GameObject load = loader.Spawn(kind, loader.ManualSpawnExtraHeight);
        float dropped = Time.time;
        while (Time.time - dropped < 3f && Held() < t.pieces) yield return null;
        t.seconds = Time.time - dropped;
        foreach (object _ in Hold(0.3f)) yield return null;
        t.held = Held();
        floorIntake.intakeMotor.SetInput(0f);
        t.floorOrder = Order(floorIntake, Vector3.up);
        t.load = string.Join("; ", Bodies(load).Where(b => IntakePull.CarrierOf(b) == null).Select(b =>
        {
            Bounds bb = BoundsOf(b.transform);
            return $"{b.name.Split(' ')[0]} {FromWall(bb.center):F2} from the wall, {bb.min.y - floorY:F2}..{bb.max.y - floorY:F2} high";
        }));
    }

    // Straight back 3 units, the tail leading.
    private static IEnumerable BackOff()
    {
        Vector2 tail = new Vector2(0f, -driver.RearReach);
        Vector3 to = Flat3(driver.Position) - Flat3(driver.Forward) * (3f + driver.RearReach);
        float t0 = Time.time;
        while (Time.time - t0 < 3f && Vector2.Dot(driver.Position - new Vector2(spawnAt.x, spawnAt.z), new Vector2(inward.x, inward.z)) < 5.5f)
        {
            driver.Reach(tail, to, 3f);
            yield return null;
        }
        driver.Stop();
        foreach (object _ in Hold(0.5f)) yield return null;
    }

    private static IEnumerable ScoreIt(Take t, GoalStack goal)
    {
        var hangingRead = false;
        var list = new List<Rigidbody>();
        float t0 = Time.time, lastTrace = -1f;
        scorer.ScoreOn(goal);
        var traced = new List<Rigidbody>();
        scoringIntake.HeldPieces(traced);
        if (traced.Count == 0) floorIntake.HeldPieces(traced);
        traced = new List<Rigidbody>(traced);
        while (scorer.Busy && Time.time - t0 < 50f)
        {
            bool near = scorer.State >= AiScore.ScoreState.Lowering && scorer.State <= AiScore.ScoreState.Confirming;
            if (tracing && near && Time.time - lastTrace >= 0.05f)
            {
                lastTrace = Time.time;
                Vector3 anchor = FieldLayout.PositionOf(goal);
                var line = new StringBuilder($"  trace {Time.time - t0:F2} s {scorer.State}: lift {CascadeProgress():F2};");
                foreach (Rigidbody b in traced)
                {
                    if (b == null) { line.Append(" gone;"); continue; }
                    Vector3 c = IntakePull.CarrierOf(b) != null ? IntakePull.CarrierOf(b).CarriedCenter(b) : b.worldCenterOfMass;
                    line.Append($" {b.name.Split(' ')[0]} {(IntakePull.CarrierOf(b) != null ? "held" : "loose")} {c.y - anchor.y:F2} up, " +
                                $"{Planar(c, anchor):F2} off, v {b.linearVelocity.magnitude:F1}, seated {goal.IsSeated(b)};");
                }
                Note(line.ToString());
            }
            if (!hangingRead && scorer.State == AiScore.ScoreState.Dropping)
            {
                hangingRead = true;
                list.Clear();
                scoringIntake.HeldPieces(list);
                var mine = new List<Rigidbody>(list);
                floorIntake.HeldPieces(list);
                mine.AddRange(list.Where(b => !mine.Contains(b)));
                t.hanging = string.Join(" | ", mine.OrderBy(b => RendererBounds(b).center.y).Select(b =>
                    PieceHalves.TryRead(b, Vector3.up, out PieceHalves.Look lower, out PieceHalves.Look upper)
                        ? $"{b.name.Split(' ')[0]} {lower}/{upper}" : $"{b.name.Split(' ')[0]} ?"));
            }
            yield return null;
        }
        t.scoreSeconds = Time.time - t0;
        t.scored = $"on {goal.name}: {scorer.State} ({scorer.Why})";
        var read = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, read);
        t.goal = string.Join(" | ", read.Select(p => p.IsPin ? $"pin {p.Lower}/{p.Upper}" : $"cup {(p.OpaqueBelow ? "Opaque/Clear" : "Clear/Opaque")}")) +
                 $" ({goal.DescribeStack()})";
    }

    // The scoring intake takes what the floor intake holds, as AiScore's first step does.
    private static IEnumerable HandOver(Take t)
    {
        float t0 = Time.time;
        while (floorIntake.HeldCount > 0 && Time.time - t0 < 2f)
        {
            scoringIntake.intakeMotor.SetInput(scoringIntake.reverseDirection ? -1f : 1f);
            yield return null;
        }
        scoringIntake.intakeMotor.SetInput(0f);
        foreach (object _ in Hold(0.2f)) yield return null;
        Vector2 f = driver.Forward;
        t.scoringOrder = Order(scoringIntake, -new Vector3(f.x, 0f, f.y));
    }

    // What `intake` holds, slot 0 first, each piece's halves read along `up` (its "lower" half is the one
    // furthest along -up).
    private static string Order(IntakePull intake, Vector3 up)
    {
        var held = new List<Rigidbody>();
        intake.HeldPieces(held);
        return string.Join(" | ", held.Select(b => PieceHalves.TryRead(b, up, out PieceHalves.Look lower, out PieceHalves.Look upper)
            ? $"{b.name.Split(' ')[0]} {lower}/{upper}" : $"{b.name.Split(' ')[0]} ?"));
    }

    // Every piece the probe made, held or not, and back to where the robot is free.
    private static IEnumerable ClearUp()
    {
        foreach (Rigidbody p in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).Where(p => GamePiece.IsPiece(p.gameObject)))
            if (!fieldPieces.Contains(p)) Object.Destroy(p.gameObject);
        foreach (object _ in Hold(0.5f)) yield return null;
    }

    private static float CascadeProgress()
    {
        CascadeLift lift = robot.GetComponentInChildren<CascadeLift>();
        return lift != null ? lift.Progress : float.NaN;
    }

    private static int Held() => floorIntake.HeldCount + scoringIntake.HeldCount;

    private static IEnumerable<Rigidbody> Bodies(GameObject load) =>
        load == null ? Enumerable.Empty<Rigidbody>() : load.GetComponentsInChildren<Rigidbody>().Where(b => b != null);

    private static Bounds RendererBounds(Rigidbody b)
    {
        Renderer[] rs = b.GetComponentsInChildren<Renderer>();
        if (rs.Length == 0) return new Bounds(b.position, Vector3.zero);
        Bounds bb = rs[0].bounds;
        foreach (Renderer r in rs) bb.Encapsulate(r.bounds);
        return bb;
    }

    // The mouth's box in the robot's frame: across, ahead of the wheels' middle, and up from the floor.
    private static string MouthBox(IntakePull intake)
    {
        Collider c = intake.GetComponent<Collider>();
        if (!(c is BoxCollider box)) return $"mouth centre {Fmt(driver.BodyPoint(intake.MouthCentre))}";
        float aMin = float.PositiveInfinity, aMax = float.NegativeInfinity, xMin = float.PositiveInfinity, xMax = float.NegativeInfinity;
        float yMin = float.PositiveInfinity, yMax = float.NegativeInfinity;
        for (int k = 0; k < 8; k++)
        {
            Vector3 local = box.center + Vector3.Scale(box.size * 0.5f, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
            Vector3 w = box.transform.TransformPoint(local);
            Vector2 b = driver.BodyPoint(w);
            aMin = Mathf.Min(aMin, b.y); aMax = Mathf.Max(aMax, b.y); xMin = Mathf.Min(xMin, b.x); xMax = Mathf.Max(xMax, b.x);
            yMin = Mathf.Min(yMin, w.y - floorY); yMax = Mathf.Max(yMax, w.y - floorY);
        }
        return $"mouth box {aMin:F2}..{aMax:F2} ahead, {xMin:F2}..{xMax:F2} across, {yMin:F2}..{yMax:F2} up";
    }

    private static float FromWall(Vector3 p) => Vector3.Dot(p, inward) - wallX;
    private static Vector3 Flat3(Vector2 v) => new Vector3(v.x, 0f, v.y);
    private static string Fmt(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "-" : v.ToString("F2");
    private static string Fmt(Vector2 v) => $"({v.x:F2}, {v.y:F2})";
}
