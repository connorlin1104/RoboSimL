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

// Slice 3d of Docs/Autonomous-Opponents.md, the part measured first: how 654V_v3 strikes a Toggle,
// and from which side. A PROBE. It measures, and claims nothing about the game (only that it found
// what it measures with). Not in validate-all.
//
//   - RunBatchShape, edit mode: every Toggle on SampleScene and LiteScene. Where its axle is, how high
//     above the floor, which colour looks which way, and its SILHOUETTE: at each height, how far into
//     the field the first solid thing stands (the Toggle, its frame, the wall), seen from the field.
//   - RunBatch, a REAL Play session, headless, on LiteScene's one Toggle: v3's own silhouette (how far
//     ahead and behind its colliders reach at each height), where it should first touch, and then real
//     strikes. Nose first and tail first, square on and at an angle, at several speeds. For each: the
//     colour before and after, how far the Toggle turned and which way, what of the robot touched it
//     and how high, and whether the wall stopped the robot first.
//
//   Unity -batchmode -quit -projectPath . -executeMethod AiToggleProbe.RunBatchShape -logFile <log>
//   Unity -batchmode -nographics -projectPath . -executeMethod AiToggleProbe.RunBatch -aiPlayOut <file> -logFile <log>
//
// The field scenes are opened and never saved.
[InitializeOnLoad]
public static class AiToggleProbe
{
    private const string Name = "AiToggleProbe";
    private const float Step = 0.05f;          // height step of the silhouettes
    private const float RunUp = 4f;            // units of floor between the robot's leading edge and the wall at the start
    private const float PushSeconds = 4f;      // the longest one strike is given
    private const float AfterTouch = 1.2f;     // ...and how long it keeps pushing once it has touched

    static AiToggleProbe() => Register(Name, Session, Restore, 1800);

    public static void RunBatch()
    {
        StartAiSession(Name);
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    // ============================================================================================
    // The shape (edit mode)
    // ============================================================================================

    public static void RunBatchShape() => ValidationUtil.RunBatch("AI Toggle Shape", () =>
    {
        var r = new StringBuilder();
        foreach (string path in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            Physics.SyncTransforms();
            r.AppendLine($"== {path}");
            if (!FieldLayout.TryBuild(out FieldLayout layout)) { r.AppendLine("  no perimeter walls"); continue; }
            foreach (FieldLayout.Quadrant q in layout.Quadrants)
            {
                if (q.Toggle == null) { r.AppendLine($"  {q.Name}: no Toggle"); continue; }
                r.AppendLine($"  {q.Name}: {Describe(q.Toggle, -q.Direction, out _)}");
            }
        }
        return r.ToString();
    });

    // The Toggle's axle, which colour looks which way, its panels, and its silhouette from the field.
    // `inward` is world XZ from the Toggle toward the field. `reach` gets, for each height step from the
    // floor, how far into the field (from the axle line) the first solid thing stands; NegativeInfinity
    // where nothing does.
    private static string Describe(RollerSnap toggle, Vector2 inward2, out Silhouette silhouette)
    {
        var r = new StringBuilder();
        Vector3 inward = new Vector3(inward2.x, 0f, inward2.y).normalized;
        HingeJoint hinge = toggle.GetComponent<HingeJoint>();
        Vector3 axle = FieldLayout.AxleOf(toggle);
        Vector3 axis = (toggle.transform.rotation * hinge.axis).normalized;
        float floorY = FloorUnder(axle + inward * 3f);
        Transform rollerRoot = RollerRoot(toggle);

        // The panels in the plane across the axle: (into the field, up) from the axle, and their length along it.
        float inMost = float.NegativeInfinity, outMost = float.PositiveInfinity, upMost = float.NegativeInfinity, downMost = float.PositiveInfinity;
        float alongMin = float.PositiveInfinity, alongMax = float.NegativeInfinity, radius = 0f;
        foreach (Vector3 c in PanelCorners(toggle))
        {
            Vector3 d = c - axle;
            float i = Vector3.Dot(d, inward), u = d.y, a = Vector3.Dot(d, axis);
            inMost = Mathf.Max(inMost, i); outMost = Mathf.Min(outMost, i);
            upMost = Mathf.Max(upMost, u); downMost = Mathf.Min(downMost, u);
            alongMin = Mathf.Min(alongMin, a); alongMax = Mathf.Max(alongMax, a);
            radius = Mathf.Max(radius, new Vector2(i, u).magnitude);
        }
        Vector3 middle = axle + axis * ((alongMin + alongMax) * 0.5f);
        r.Append($"{toggle.name} under {rollerRoot.name}: axle at ({axle.x:F2}, {axle.y:F2}, {axle.z:F2}), {axle.y - floorY:F2} above the floor; " +
                 $"axis ({axis.x:F2}, {axis.y:F2}, {axis.z:F2}); field side ({inward.x:F0}, {inward.z:F0}); " +
                 $"panels reach {inMost:F2} into the field, {-outMost:F2} out, {upMost:F2} up, {-downMost:F2} down, radius {radius:F2}; " +
                 $"{alongMax - alongMin:F2} long along the axle, middle at ({middle.x:F2}, {middle.z:F2}). ");
        r.Append($"Colours: up into the field {FaceToward(toggle, axle, inward, 60f)} (shows: {ToggleReading.Showing(toggle, inward2)}), " +
                 $"down into the field {FaceToward(toggle, axle, inward, -60f)}, out over the wall {FaceToward(toggle, axle, -inward, 0f)}; " +
                 $"seated {toggle.Seated}.");

        silhouette = new Silhouette { floorY = floorY, axleY = axle.y };
        int n = Mathf.CeilToInt((axle.y + 1f - floorY) / Step);
        silhouette.reach = new float[n];
        silhouette.what = new string[n];
        for (int k = 0; k < n; k++)
        {
            float y = floorY + (k + 0.5f) * Step;
            Vector3 from = new Vector3(middle.x, y, middle.z) + inward * 4f;
            silhouette.reach[k] = float.NegativeInfinity;
            silhouette.what[k] = "nothing";
            RaycastHit best = default;
            bool hit = false;
            foreach (RaycastHit h in Physics.RaycastAll(from, -inward, 8f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (h.collider.attachedRigidbody != null && !h.collider.attachedRigidbody.isKinematic && !h.collider.transform.IsChildOf(toggle.transform)) continue;   // loose things
                if (h.collider.GetComponentInParent<RobotMotorController>() != null) continue;
                if (!hit || h.distance < best.distance) { best = h; hit = true; }
            }
            if (!hit) continue;
            silhouette.reach[k] = 4f - best.distance;
            silhouette.what[k] = Category(best.collider, toggle, rollerRoot);
        }
        r.Append(" Silhouette from the field (height above the floor: how far into the field from the axle line, what):");
        foreach (string band in Bands(silhouette.reach, silhouette.what, floorY, floorY)) r.Append(" ").Append(band).Append(";");
        return r.ToString();
    }

    private sealed class Silhouette
    {
        public float floorY, axleY;
        public float[] reach;   // per height step from floorY
        public string[] what;
    }

    // The heights grouped into bands of the same thing at nearly the same reach.
    private static IEnumerable<string> Bands(float[] reach, string[] what, float floorY, float zeroY)
    {
        int start = 0;
        for (int k = 1; k <= reach.Length; k++)
        {
            bool end = k == reach.Length || what[k] != what[start] ||
                       (float.IsNegativeInfinity(reach[k]) != float.IsNegativeInfinity(reach[start])) ||
                       (!float.IsNegativeInfinity(reach[k]) && Mathf.Abs(reach[k] - reach[start]) > 0.04f);
            if (!end) continue;
            float lo = floorY + start * Step - zeroY, hi = floorY + k * Step - zeroY;
            float most = float.NegativeInfinity;
            for (int j = start; j < k; j++) most = Mathf.Max(most, reach[j]);
            yield return float.IsNegativeInfinity(most) ? $"{lo:F2}..{hi:F2} {what[start]}" : $"{lo:F2}..{hi:F2} {most:F2} {what[start]}";
            start = k;
        }
    }

    private static Transform RollerRoot(RollerSnap toggle)
    {
        Transform t = toggle.transform;
        while (t.parent != null && t.parent.name != "Rollers") t = t.parent;
        return t;
    }

    private static string Category(Collider c, RollerSnap toggle, Transform rollerRoot)
    {
        if (c.transform.IsChildOf(toggle.transform)) return "TOGGLE";
        if (c.transform.IsChildOf(rollerRoot)) return "frame:" + c.name;
        for (Transform t = c.transform; t != null; t = t.parent)
            if (t.name.Contains("Wall") || t.name.Contains("Perimeter")) return "wall";
        if (c.attachedRigidbody != null && GamePiece.IsPiece(c.attachedRigidbody.gameObject)) return "piece:" + c.attachedRigidbody.name;
        return c.name;
    }

    private static IEnumerable<Vector3> PanelCorners(RollerSnap toggle)
    {
        foreach (BoxCollider panel in toggle.GetComponentsInChildren<BoxCollider>())
        {
            if (panel.isTrigger || !panel.enabled) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = panel.center + Vector3.Scale(panel.size * 0.5f,
                    new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                yield return panel.transform.TransformPoint(corner);
            }
        }
    }

    // The colour of the face whose centre lies most nearly `elevation` degrees up from `level`, from the axle.
    private static FieldColour FaceToward(RollerSnap toggle, Vector3 axle, Vector3 level, float elevation)
    {
        float e = elevation * Mathf.Deg2Rad;
        Vector3 looks = level.normalized * Mathf.Cos(e) + Vector3.up * Mathf.Sin(e);
        FieldColour best = FieldColour.Yellow;
        float most = float.NegativeInfinity;
        foreach (MeshRenderer face in toggle.GetComponentsInChildren<MeshRenderer>())
        {
            PieceHalves.Look look = PieceHalves.Classify(face.sharedMaterial);
            if (!PieceHalves.IsColour(look)) continue;
            float along = Vector3.Dot((face.bounds.center - axle).normalized, looks);
            if (along > most) { most = along; best = PieceHalves.ColourOf(look); }
        }
        return best;
    }

    private static float FloorUnder(Vector3 at)
    {
        float lowest = float.PositiveInfinity;
        foreach (RaycastHit h in Physics.RaycastAll(new Vector3(at.x, at.y + 20f, at.z), Vector3.down, 60f, ~0, QueryTriggerInteraction.Ignore))
            if (h.collider.attachedRigidbody == null || h.collider.attachedRigidbody.isKinematic) lowest = Mathf.Min(lowest, h.point.y);
        return float.IsPositiveInfinity(lowest) ? 0f : lowest;
    }

    // ============================================================================================
    // The strikes (a Play session)
    // ============================================================================================

    private static RobotMotorController ai;
    private static AiDriver driver;
    private static GameObject robot;
    private static RollerSnap toggle;
    private static Transform rollerRoot;
    private static readonly Dictionary<EntityId, Collider> Colliders = new Dictionary<EntityId, Collider>();
    private static readonly HashSet<EntityId> RobotIds = new HashSet<EntityId>();
    private static Strike current;

    private sealed class Profile
    {
        public float floorY;
        public float[] front, rear;  // per height step from the floor: how far ahead / behind the wheels' middle
        public string[] frontWhat, rearWhat;
    }

    private sealed class Strike
    {
        public string label;
        public bool tail;
        public float angle, speed;
        public FieldColour before, after, setTo;
        public float turned;                 // degrees, signed: + is the way a high hit from the field turns it
        public float touchSpeed = float.NaN; // the robot's speed along its approach the step it first touched the Toggle
        public float firstTouchAt = float.NaN;
        public string firstContact = "";     // the first non-robot thing the robot touched on the way in
        public float lowest = float.PositiveInfinity, highest = float.NegativeInfinity; // Toggle contact heights from the axle
        public readonly Dictionary<string, int> robotParts = new Dictionary<string, int>();
        public readonly Dictionary<string, int> others = new Dictionary<string, int>();
        public bool reached, seated;
        public float startError;             // how far off its line the robot stood at the start
        public string note = "";
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsSortMode.None);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        Claim(ai != null && driver != null, "there is an AI robot that can drive");
        if (driver == null) yield break;
        robot = ai.GetComponentInParent<AiRobot>().gameObject;
        RollerSnap[] toggles = Object.FindObjectsByType<RollerSnap>(FindObjectsSortMode.None);
        Claim(toggles.Length == 1 && FieldLayout.TryBuild(out _), $"the lite field has one Toggle (found {toggles.Length})");
        if (toggles.Length != 1 || !FieldLayout.TryBuild(out FieldLayout layout)) yield break;
        toggle = toggles[0];
        rollerRoot = RollerRoot(toggle);
        FieldLayout.Quadrant quadrant = layout.QuadrantAt(FieldLayout.AxleOf(toggle));
        Vector2 inward2 = -quadrant.Direction;
        Vector3 inward = new Vector3(inward2.x, 0f, inward2.y);
        Note($"the Toggle: {Describe(toggle, inward2, out Silhouette field)}");
        Note($"quadrant {quadrant.Name}: goals {string.Join(", ", quadrant.Goals.Select(g => g.name + " " + g.DescribeStack()))}; set to {quadrant.ToggleColour}");
        if (player != null) Note($"the player's robot at ({Flat(WheelMiddle(player)).x:F1}, {Flat(WheelMiddle(player)).y:F1})");
        Note($"the AI robot at ({driver.Position.x:F1}, {driver.Position.y:F1}), front reach {driver.FrontReach:F2}, rear {driver.RearReach:F2}, " +
             $"half width {driver.HalfWidth:F2}, top speed {driver.Drive.topSpeed:F2}");

        // v3's silhouette, and where it should first touch, nose first and tail first.
        Profile profile = ProfileOf();
        var lines = new StringBuilder("v3 silhouette (height above the floor: reach ahead of the wheels' middle, part | behind, part):");
        for (int k = 0; k < profile.front.Length; k += 2)
            lines.Append($" {k * Step:F2} {Fmt(profile.front[k])} {profile.frontWhat[k]} | {Fmt(profile.rear[k])} {profile.rearWhat[k]};");
        Note(lines.ToString());
        Note(FirstTouch("nose first", profile.front, profile.frontWhat, profile.floorY, field));
        Note(FirstTouch("tail first", profile.rear, profile.rearWhat, profile.floorY, field));

        // What is near the Toggle on the floor.
        Vector3 axle = FieldLayout.AxleOf(toggle);
        foreach (Rigidbody p in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).Where(p => GamePiece.IsPiece(p.gameObject)))
            if (Planar(p.worldCenterOfMass, axle) < 9f) Note($"piece near the Toggle: {p.name} at ({p.worldCenterOfMass.x:F1}, {p.worldCenterOfMass.z:F1}), {Planar(p.worldCenterOfMass, axle):F1} off");

        // Contacts, every step, between the robot and anything else.
        Colliders.Clear(); RobotIds.Clear();
        foreach (Collider c in Object.FindObjectsByType<Collider>(FindObjectsSortMode.None))
        {
            Colliders[c.GetEntityId()] = c;
            if (c.transform.IsChildOf(robot.transform)) { RobotIds.Add(c.GetEntityId()); c.providesContacts = true; }
            if (c.transform.IsChildOf(rollerRoot)) c.providesContacts = true;
        }
        Physics.ContactEvent += OnContact;

        var strikes = new List<Strike>
        {
            new Strike { label = "nose, square, 2 u/s", speed = 2f },
            new Strike { label = "nose, square, 3 u/s", speed = 3f },
            new Strike { label = "nose, square, 4.5 u/s", speed = 4.5f },
            new Strike { label = "nose, square, 4.5 u/s again", speed = 4.5f },
            new Strike { label = "nose, square, 6 u/s", speed = 6f },
            new Strike { label = "tail, square, 3 u/s", tail = true, speed = 3f },
            new Strike { label = "tail, square, 4.5 u/s", tail = true, speed = 4.5f },
            new Strike { label = "tail, square, 4.5 u/s again", tail = true, speed = 4.5f },
            new Strike { label = "tail, square, 6 u/s", tail = true, speed = 6f },
            new Strike { label = "nose, 30 degrees, 4.5 u/s", angle = 30f, speed = 4.5f },
            new Strike { label = "nose, 60 degrees, 4.5 u/s", angle = 60f, speed = 4.5f },
            new Strike { label = "tail, 30 degrees, 4.5 u/s", tail = true, angle = 30f, speed = 4.5f },
        };
        foreach (Strike s in strikes)
        {
            Doing = "strike: " + s.label;
            foreach (object _ in Run(s, inward)) yield return null;
            Note(Line(s));
        }
        Physics.ContactEvent -= OnContact;
        current = null;

        Note("SUMMARY:");
        foreach (Strike s in strikes)
            Note($"  {s.label}: {s.before} -> {s.after} ({s.turned:+0;-0} deg), touch at {Fmt(s.touchSpeed)} u/s, first touched {s.firstContact}, " +
                 $"Toggle contact {Fmt(s.lowest)}..{Fmt(s.highest)} from the axle");
    }

    private static string Fmt(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "-" : v.ToString("F2");

    private static string Line(Strike s)
    {
        string parts = string.Join(", ", s.robotParts.OrderByDescending(p => p.Value).Take(4).Select(p => $"{p.Key} x{p.Value}"));
        string others = string.Join(", ", s.others.OrderByDescending(p => p.Value).Take(5).Select(p => $"{p.Key} x{p.Value}"));
        return $"strike {s.label}: {(s.reached ? "" : "DID NOT GET TO ITS START; ")}started {s.startError:F2} off its line; " +
               $"{s.before} -> {s.after} (set to {s.setTo}, seated {s.seated}), turned {s.turned:+0.0;-0.0} deg; " +
               $"first touched the Toggle at {Fmt(s.touchSpeed)} u/s, {Fmt(s.firstTouchAt)} s in; first thing touched: {s.firstContact}; " +
               $"Toggle contacts {Fmt(s.lowest)}..{Fmt(s.highest)} above the axle, by {parts}; " +
               $"robot contacts with (steps): {others}. {s.note}";
    }

    private static IEnumerable Run(Strike s, Vector3 inward)
    {
        Vector3 axle = FieldLayout.AxleOf(toggle);
        Vector3 axis = (toggle.transform.rotation * toggle.GetComponent<HingeJoint>().axis).normalized;
        float alongMin = float.PositiveInfinity, alongMax = float.NegativeInfinity;
        foreach (Vector3 c in PanelCorners(toggle)) { float a = Vector3.Dot(c - axle, axis); alongMin = Mathf.Min(alongMin, a); alongMax = Mathf.Max(alongMax, a); }
        Vector3 middle = axle + axis * ((alongMin + alongMax) * 0.5f);
        Vector2 hit = Flat(middle);
        // The approach comes in along `toward`, `angle` degrees round from square on.
        Vector2 inward2 = Flat(inward).normalized;
        Vector2 from = Rotate(inward2, s.angle);   // from the Toggle out to where the robot starts
        float reach = s.tail ? driver.RearReach : driver.FrontReach;
        Vector2 start = hit + from * (reach + RunUp);
        Vector2 bodyPoint = new Vector2(0f, s.tail ? -reach : reach);
        Vector3 beyond = new Vector3(hit.x, 0f, hit.y) - new Vector3(from.x, 0f, from.y) * 8f;

        s.before = ToggleReading.Showing(toggle, inward2);

        // To the start, then turned to face (or put its tail to) the Toggle.
        driver.DriveTo(new Vector3(start.x, 0f, start.y));
        float t0 = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 30f) yield return null;
        s.reached = driver.State == AiDriver.DriveState.Arrived;
        driver.Swing(bodyPoint, new Vector3(hit.x, 0f, hit.y), 0.05f, 90f);
        t0 = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 6f) yield return null;
        driver.Stop();
        foreach (object _ in Hold(0.5f)) yield return null;
        s.startError = Mathf.Abs(Vector2.Dot(driver.Position - hit, new Vector2(from.y, -from.x)));

        // The strike: straight at it, its leading point aimed 8 units past it, so nothing slows it.
        Rigidbody body = toggle.GetComponent<Rigidbody>();
        Vector3 localAxis = toggle.GetComponent<HingeJoint>().axis.normalized;
        Vector3 localPerp = Vector3.Cross(localAxis, Mathf.Abs(localAxis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 lastSpoke = body.rotation * localPerp;
        // + is the way a hit ABOVE the axle from the field turns it: the top goes away from the field.
        Vector3 plus = Vector3.Cross(Vector3.up, -inward).normalized;   // the axle direction for which "top away from the field" is a positive rotation
        float sign = Mathf.Sign(Vector3.Dot(axis, plus));
        Vector2 lastAt = driver.Position;
        current = s;
        float startedAt = Time.time;
        bool touched = false;
        float touchedAt = float.NaN;
        EachStep(() =>
        {
            Vector3 spoke = body.rotation * localPerp;
            s.turned += Vector3.SignedAngle(lastSpoke, spoke, axis) * sign;
            lastSpoke = spoke;
            Vector2 at = driver.Position;
            float speed = Vector2.Dot(at - lastAt, -from) / Time.fixedDeltaTime;
            lastAt = at;
            if (!touched && ToggleReading.TouchedByRobot(toggle))
            {
                touched = true;
                touchedAt = Time.time;
                s.touchSpeed = speed;
                s.firstTouchAt = Time.time - startedAt;
            }
        });
        driver.Reach(bodyPoint, beyond, s.speed);
        while (Time.time - startedAt < PushSeconds && (!touched || Time.time - touchedAt < AfterTouch))
        {
            driver.Reach(bodyPoint, beyond, s.speed);
            yield return null;
        }
        driver.Stop();
        current = null;
        foreach (object _ in Hold(0.4f)) yield return null;
        StopEachStep();
        if (!touched) s.note += "never touched the Toggle. ";

        // Back off to the start and let it settle.
        driver.DriveTo(new Vector3(start.x, 0f, start.y));
        t0 = Time.time;
        while (driver.State == AiDriver.DriveState.Driving && Time.time - t0 < 15f) yield return null;
        if (driver.State != AiDriver.DriveState.Arrived) s.note += $"backing off ended {driver.State}. ";
        driver.Stop();
        t0 = Time.time;
        while ((!toggle.Seated || ToggleReading.TouchedByRobot(toggle)) && Time.time - t0 < 3f) yield return null;
        s.seated = toggle.Seated && !ToggleReading.TouchedByRobot(toggle);
        s.after = ToggleReading.Showing(toggle, inward2);
        s.setTo = ToggleReading.SetTo(toggle, inward2);
    }

    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float r = degrees * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    private static void OnContact(PhysicsScene scene, Unity.Collections.NativeArray<ContactPairHeader>.ReadOnly headers)
    {
        Strike s = current;
        if (s == null) return;
        Vector3 axle = FieldLayout.AxleOf(toggle);
        var seen = new HashSet<string>();
        for (int h = 0; h < headers.Length; h++)
            for (int p = 0; p < headers[h].pairCount; p++)
            {
                ContactPair pair = headers[h].GetContactPair(p);
                bool a = RobotIds.Contains(pair.colliderEntityId), b = RobotIds.Contains(pair.otherColliderEntityId);
                if (a == b) continue;   // robot on robot, or nothing of the robot
                Colliders.TryGetValue(a ? pair.colliderEntityId : pair.otherColliderEntityId, out Collider mine);
                Colliders.TryGetValue(a ? pair.otherColliderEntityId : pair.colliderEntityId, out Collider other);
                if (other == null || mine == null) continue;
                string what = Category(other, toggle, rollerRoot);
                if (what.StartsWith("Floor", StringComparison.OrdinalIgnoreCase) || other.name.Contains("Floor") || other.name.Contains("Tile")) continue;
                if (pair.contactCount == 0) continue;
                if (s.firstContact == "") s.firstContact = what;
                if (seen.Add(what)) s.others[what] = s.others.TryGetValue(what, out int n) ? n + 1 : 1;
                if (what != "TOGGLE") continue;
                s.robotParts[mine.name] = s.robotParts.TryGetValue(mine.name, out int m) ? m + 1 : 1;
                for (int i = 0; i < pair.contactCount; i++)
                {
                    float y = pair.GetContactPoint(i).position.y - axle.y;
                    s.lowest = Mathf.Min(s.lowest, y);
                    s.highest = Mathf.Max(s.highest, y);
                }
            }
    }

    // How far ahead of and behind the middle of the wheels v3's colliders reach, at each height.
    private static Profile ProfileOf()
    {
        Bounds b = SolidBounds(robot);
        Vector2 at = driver.Position, f = driver.Forward, right = new Vector2(f.y, -f.x);
        var p = new Profile { floorY = b.min.y };
        int n = Mathf.CeilToInt(b.size.y / Step) + 1;
        p.front = new float[n]; p.rear = new float[n]; p.frontWhat = new string[n]; p.rearWhat = new string[n];
        float far = Mathf.Max(driver.FrontReach, driver.RearReach) + 3f;
        for (int k = 0; k < n; k++)
        {
            float y = p.floorY + (k + 0.5f) * Step;
            p.front[k] = p.rear[k] = float.NegativeInfinity;
            p.frontWhat[k] = p.rearWhat[k] = "";
            for (float x = -driver.HalfWidth - 0.2f; x <= driver.HalfWidth + 0.2f; x += 0.1f)
            {
                foreach (int dir in new[] { 1, -1 })
                {
                    Vector2 o = at + right * x + f * (dir * far);
                    var origin = new Vector3(o.x, y, o.y);
                    var ray = new Vector3(-f.x * dir, 0f, -f.y * dir);
                    float nearest = float.PositiveInfinity;
                    string part = "";
                    foreach (RaycastHit h in Physics.RaycastAll(origin, ray, 2f * far, ~0, QueryTriggerInteraction.Ignore))
                        if (h.collider.transform.IsChildOf(robot.transform) && h.distance < nearest) { nearest = h.distance; part = h.collider.name; }
                    if (float.IsPositiveInfinity(nearest)) continue;
                    float reach = far - nearest;
                    if (dir == 1 && reach > p.front[k]) { p.front[k] = reach; p.frontWhat[k] = part; }
                    if (dir == -1 && reach > p.rear[k]) { p.rear[k] = reach; p.rearWhat[k] = part; }
                }
            }
        }
        return p;
    }

    // Driven straight at the wall, which part of the robot meets what first: the height where the
    // robot's reach plus the field's reach into the field is greatest.
    private static string FirstTouch(string how, float[] robotReach, string[] robotWhat, float robotFloor, Silhouette field)
    {
        float best = float.NegativeInfinity, bestY = 0f;
        string bestWhat = "", bestPart = "";
        var toggleBest = (gap: float.NegativeInfinity, y: 0f, part: "");
        for (int k = 0; k < field.reach.Length; k++)
        {
            if (float.IsNegativeInfinity(field.reach[k])) continue;
            float y = field.floorY + (k + 0.5f) * Step;
            int j = Mathf.FloorToInt((y - robotFloor) / Step);
            if (j < 0 || j >= robotReach.Length || float.IsNegativeInfinity(robotReach[j])) continue;
            float sum = robotReach[j] + field.reach[k];
            if (sum > best) { best = sum; bestY = y; bestWhat = field.what[k]; bestPart = robotWhat[j]; }
            if (field.what[k] == "TOGGLE" && sum > toggleBest.gap) toggleBest = (sum, y, robotWhat[j]);
        }
        string toggleLine = float.IsNegativeInfinity(toggleBest.gap)
            ? "no part of the robot is at the Toggle's height"
            : $"its nearest approach to the Toggle is at {toggleBest.y - field.axleY:+0.00;-0.00} from the axle ({toggleBest.part}), " +
              $"{best - toggleBest.gap:F2} units short of the first touch";
        return $"{how}: it first touches {bestWhat} at {bestY - field.floorY:F2} above the floor ({bestY - field.axleY:+0.00;-0.00} from the axle) with {bestPart}, " +
               $"its wheels' middle {best:F2} from the axle line; {toggleLine}";
    }
}
