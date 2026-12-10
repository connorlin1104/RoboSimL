using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

// Connor, 12-08, after driving the physical goals with v3. Measured before anything changes: asserts
// nothing, not in validate-all.
//   1. "the cups and pins clip into each other and stick to each other, so when one part is still in
//      the intake the entire chain gets dragged": while SCORING, outtaking into a goal with the lift
//      going up (his answer).
//   2. "the intake for the second mouth of v3 is too much: when I'm scoring and press intake it grabs
//      the stuff under it even when it's clearly above it." He wants it to grab only what is really
//      in its rollers, and still take what the floor intake hands up.
//   3. "scoring isn't accurate when the tower is slightly leaning or pins not perfectly in the cup".
//
// S. Scoring as he does it, with the real 654V_v3 on the field as shipped: backed in at the central
//    goal (it starts with a pin), a cup under a pin in the scoring intake, wrist at its stop, the held
//    stack lowered at full speed until the lift stops on the goal, then let go in a few ways. Watched:
//    how far each piece rises after it is let go (carried up), how deep pieces go into each other and
//    into the copies of what is still held, and whether those copies were muted against them then.
// G. How far down v3's scoring mouth reaches: after scoring, the empty intake's lift rising slowly,
//    the last height at which a piece on the goal still touches the mouth's box (what grabs a loose
//    piece today) and still has its centre inside it, for the box as shipped and as it was before
//    Connor stretched it on 09-14 for the handoff.
// R. What the goal reads for a five-piece stack leaning as one, and for a pin pushed into its cup,
//    beside a reader that measures each piece against the piece under it instead of the goal's axis.
//
// Edit mode, with every v3 component that runs each physics step stepped by hand. Time.time does not
// move in edit mode, so the two timestamps IntakePull compares against it (when it last let a piece go,
// and when each piece was let go) are moved back a step each step instead: the same thing, seen from
// the other side.
//
//   Unity -batchmode -quit -projectPath . -executeMethod ScoringFeelProbe.RunBatchProbe
public static class ScoringFeelProbe
{
    public static void RunBatchProbe() => ValidationUtil.RunBatch("Scoring Feel", Run);

    private const string ReportPath = "Logs/ScoringFeelProbe.txt";
    private const string V3Path = "Assets/Robots/654V_v3.prefab";
    internal const float Dt = ValidationUtil.StepSeconds;
    private const float OverHeight = 3.2f;   // AiScore: the lead hangs this far above its place to back in
    private const float StopShort = 0.12f;   // AiScore.stopShort
    private const float SlowFrom = 1.8f;     // AiScore: lowered slowly from this far above its place
    internal const float DraggedBy = 0.15f;   // a piece that rose more than this after it was let go was carried up
    private const float ParkRadius = 9f;
    private static readonly Vector3 ParkAt = new Vector3(0f, -400f, 0f);

    // v3's Intake2Mouth before Connor stretched it on 09-14 (local position and scale).
    private static readonly Vector3 OldMouthPos = new Vector3(0.473f, 0.307f, 0.395f);
    private static readonly Vector3 OldMouthScale = new Vector3(1.476f, 1f, 0.709f);

    // The candidate reader, measured against the piece below in its own frame.
    private const float UpWithin = 0.2f, DeepWithin = 0.35f, OffWithin = 0.15f, TiltWithin = 12f;

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    internal static readonly FieldInfo ReleasedAtField = typeof(IntakePull).GetField("releasedAt", Private);
    internal static readonly FieldInfo LastEjectField = typeof(IntakePull).GetField("lastEjectTime", Private);
    private static readonly FieldInfo InMouthField = typeof(IntakePull).GetField("inMouth", Private);

    private static readonly Dictionary<Rigidbody, Vector3> Axes = new Dictionary<Rigidbody, Vector3>();

    private static string Run()
    {
        if (ReleasedAtField == null || LastEjectField == null || InMouthField == null)
            throw new InvalidOperationException("IntakePull's releasedAt / lastEjectTime have moved: the probe ages them in place of Time.time.");
        var sb = new StringBuilder("Scoring feel probe (Connor 12-08). World units. 'Above its place' = the lead's centre above where it nests on the goal.\n\n");
        string parts = Environment.GetEnvironmentVariable("ROBOSIM_PROBE_PARTS");
        bool Want(string part) => string.IsNullOrEmpty(parts) || parts.Contains(part);
        SimulationMode previous = Physics.simulationMode;
        try
        {
            if (Want("S"))
            {
                sb.AppendLine("=== S. Scoring as Connor does: the held cup+pin lowered into the central goal (pin on it) until the lift stops, then let go ===");
                sb.Append(Score("A: outtake while lifting at 0.5 (as the AI lets go)", 0f, false, LetGo.Together, 0.5f));
                sb.Append(Score("B: outtake while lifting at full speed", 0f, false, LetGo.Together, 1f));
                sb.Append(Score("C: one piece out, then lift at full speed with the other still held", 0f, false, LetGo.TapThenLift, 1f));
                sb.Append(Score("D: as A, the stack 0.06 to the side of the goal's axis", 0.06f, false, LetGo.Together, 0.5f));
                sb.Append(Score("E: as A, lowered the AI's way (0.3 for the last 1.8)", 0f, true, LetGo.Together, 0.5f));
            }
            if (Want("W"))
            {
                sb.Append(Score("C2: one piece out, wait 0.8 s, then lift at full speed with the other still held", 0f, false, LetGo.TapWaitLift, 1f));
                sb.Append(Score("C3: one piece out, wait 0.8 s, then lift at 0.3 with the other still held", 0f, false, LetGo.TapWaitLift, 0.3f));
                sb.Append(Score("C4: as C2, the stack 0.06 to the side", 0.06f, false, LetGo.TapWaitLift, 1f));
            }
            if (Want("O"))
            {
                sb.AppendLine();
                sb.AppendLine("=== O. How deep the held cup's copy goes into the goal's pin, by how far off the axis it is lowered (full speed, held down 0.3 s) ===");
                foreach ((float shortBy, float sideways) in new[] { (0.05f, 0f), (0.08f, 0f), (0.12f, 0f), (0.16f, 0f), (0.05f, 0.06f), (0.05f, 0.1f), (0.12f, 0.1f) })
                {
                    try
                    {
                        Rig r = Setup(sideways);
                        Raise(r);
                        Place(r, shortBy);
                        sb.Append($"   {shortBy:0.00} short, {sideways:0.00} to the side (hangs {Off(r, Lead(r)):0.000} off): ");
                        sb.Append(Lower(r, false).TrimStart());
                    }
                    catch (Exception e) { sb.AppendLine($"   DID NOT RUN: {e.Message}"); }
                }
            }
            if (Want("G"))
            {
                sb.AppendLine();
                sb.AppendLine("=== G. How far v3's scoring mouth reaches (after scoring A, the empty intake's lift rising at 0.2) ===");
                sb.Append(Reach(false));
                sb.Append(Reach(true));
            }
            if (Want("R"))
            {
                sb.AppendLine();
                sb.AppendLine("=== R. What the goal reads ===");
                sb.Append(Reader());
            }
        }
        finally
        {
            Physics.simulationMode = previous;
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);   // throw every simulated pose away
        }
        string report = sb.ToString();
        Directory.CreateDirectory(Path.GetDirectoryName(ReportPath));
        File.WriteAllText(ReportPath, report);
        return report.TrimEnd();
    }

    private enum LetGo { Together, TapThenLift, TapWaitLift }

    internal sealed class Rig
    {
        public ArticulationBody root;
        public RobotMotorController motor;
        public CascadeLift lift;
        public MotorActuator liftMotor, wrist;
        public IntakePull ground, scoring;
        public readonly List<(MonoBehaviour who, MethodInfo step)> stepped = new List<(MonoBehaviour, MethodInfo)>();
        public GoalStack goal;
        public Rigidbody goalPin, cup, pin;
        public Vector3 seat;
        public float sideways;
        public int backedOff;
        public Action each;
        public readonly List<Collider> goalColliders = new List<Collider>();
    }

    // --- S. Scoring ---------------------------------------------------------------------------------

    private static string Score(string label, float sideways, bool aiLowering, LetGo how, float liftUp)
    {
        var sb = new StringBuilder($"-- {label}\n");
        try
        {
            Rig r = Ready(sideways);
            sb.AppendLine($"   central goal {r.goal.name}: {r.goal.DescribeStack()}; carrying {r.cup.name} under {r.pin.name}; " +
                          $"stopped {StopShort + r.backedOff * 0.01f:0.00} short of the axis to clear the goal; the lead hangs " +
                          $"{Off(r, Lead(r)):0.000} off the axis, {Lead(r).y - r.seat.y:+0.00} above its place");
            sb.Append(Lower(r, aiLowering));
            sb.Append(Release(r, how, liftUp));
            sb.Append(Read(r.goal, new[] { r.goalPin, r.cup, r.pin }));
        }
        catch (Exception e) { sb.AppendLine($"   DID NOT RUN: {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
        return sb.ToString();
    }

    // v3 on the field, carrying a cup under a pin, wrist turned, lift up, backed in over the central goal.
    internal static Rig Ready(float sideways)
    {
        Rig r = Setup(sideways);
        Raise(r);
        Place(r);
        return r;
    }

    internal static Rig Setup(float sideways)
    {
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(V3Path);
        if (prefab == null) throw new InvalidOperationException($"no robot at {V3Path}");
        Axes.Clear();
        var r = new Rig { sideways = sideways };
        r.root = TestRobot.SpawnPrepared(prefab, true, out r.motor, out _);   // opens SampleScene
        Physics.simulationMode = SimulationMode.Script;
        GameObject robot = r.root.gameObject;

        RobotMechanisms mechanisms = robot.GetComponentInChildren<RobotMechanisms>();
        MotorActuator Named(string n) => mechanisms != null ? mechanisms.mechanisms.FirstOrDefault(m => m.displayName == n)?.motor : null;
        IntakePull On(MotorActuator m) => m != null ? robot.GetComponentsInChildren<IntakePull>().FirstOrDefault(i => i.intakeMotor == m) : null;
        r.ground = On(Named("GroundIntake"));
        r.scoring = On(Named("ScoringIntake"));
        r.lift = robot.GetComponentInChildren<CascadeLift>();
        r.liftMotor = Named("CascadeLift");
        r.wrist = Named("ArmRotate");
        if (r.ground == null || r.scoring == null || r.lift == null || r.liftMotor == null || r.wrist == null)
            throw new InvalidOperationException("654V_v3 lacks its GroundIntake / ScoringIntake intakes, CascadeLift or ArmRotate motor.");

        // Play's per-step work on this robot. The drivetrain is stepped through its own API, as every validator does.
        foreach (MonoBehaviour b in robot.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (b == null || b is RobotMotorController || !b.enabled) continue;
            MethodInfo m = b.GetType().GetMethod("FixedUpdate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (m != null) r.stepped.Add((b, m));
        }
        r.stepped.Sort((a, b) => Rank(a.who).CompareTo(Rank(b.who)));

        Vector3 centre = PlayRobot.FieldCentre();
        r.goal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).Where(g => g.stackAnchor != null)
            .OrderBy(g => Flat(g.stackAnchor.position - centre).sqrMagnitude).First();
        var seated = new List<Rigidbody>();
        r.goal.SeatedPieces(seated);
        if (seated.Count != 1 || GoalStack.KindOf(seated[0]) != GoalStack.Kind.Pin)
            throw new InvalidOperationException($"the central goal {r.goal.name} should start with one pin: {r.goal.DescribeStack()}");
        r.goalPin = seated[0];
        r.goalColliders.AddRange(r.goal.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger));

        // Clear round the goal; the two pieces it carries come from as far away as there are any.
        List<Rigidbody> loose = LoosePieces(r.goalPin);
        Vector3 axis = r.goal.stackAnchor.position;
        var parked = new HashSet<Rigidbody>();
        foreach (Rigidbody rb in loose)
            if (Flat(rb.worldCenterOfMass - axis).magnitude < ParkRadius) { Park(rb, parked.Count); parked.Add(rb); }
        r.pin = loose.Where(rb => rb.name.StartsWith("Pin") && !parked.Contains(rb)).OrderByDescending(rb => Flat(rb.worldCenterOfMass - axis).sqrMagnitude).First();
        r.cup = loose.Where(rb => rb.name.StartsWith("Cup") && !parked.Contains(rb)).OrderByDescending(rb => Flat(rb.worldCenterOfMass - axis).sqrMagnitude).First();

        // Bottom-fed: the first one in rides on top.
        if (!r.scoring.TryCapture(r.pin) || !r.scoring.TryCapture(r.cup))
            throw new InvalidOperationException("the scoring intake would not take the pin and the cup.");
        Hold(r, 0f, 0f, 0f, 250);
        var held = new List<Rigidbody>();
        r.scoring.HeldPieces(held);
        if (held.Count != 2 || held[0] != r.cup)
            throw new InvalidOperationException($"the scoring intake should hold the cup under the pin: {string.Join(", ", held.Select(h => h.name))}");
        if (!r.goal.TryGetSeat(r.cup, out r.seat)) throw new InvalidOperationException("the cup has no place on the central goal.");
        return r;
    }

    private static int Rank(MonoBehaviour b) => b is MotorActuator ? 0 : b is JointCoupler ? 1 : b is CascadeLift ? 2 : b is IntakePull ? 4 : 3;

    // Wrist to its stop and the lead up to OverHeight above its place, as AiScore.Raise does.
    internal static void Raise(Rig r)
    {
        for (int i = 0; i < 800; i++)
        {
            bool turned = WristDeg(r) >= r.wrist.body.xDrive.upperLimit - 1f;
            float shortBy = r.seat.y + OverHeight - Lead(r).y;
            bool there = Mathf.Abs(shortBy) <= 0.1f;
            if (turned && there) break;
            Step(r, there ? 0f : Mathf.Clamp(shortBy * 2f, -1f, 1f), turned ? 0f : 1f, 0f);
        }
        Hold(r, 0f, 0f, 0f, 30);
    }

    // Turn and move the whole robot so its lead hangs StopShort short of the goal's axis on the side it
    // came from (backed off further, a hundredth at a time, until nothing of it touches the goal).
    internal static void Place(Rig r, float shortBy = StopShort)
    {
        Vector3 axis = r.goal.stackAnchor.position;
        Transform t = r.root.transform;
        Vector3 rootPos = t.position;
        Quaternion rootRot = t.rotation;
        Vector3 hang = Lead(r);
        Vector3 toGoal = Flat(axis - rootPos).normalized;
        Quaternion turn = Quaternion.FromToRotation(Flat(hang - rootPos).normalized, toGoal);
        Vector3 side = Vector3.Cross(Vector3.up, toGoal);
        Quaternion rot = turn * rootRot;
        Vector3 hangOff = turn * (hang - rootPos);
        List<Collider> body = r.root.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();
        for (int back = 0; back <= 100; back++)
        {
            Vector3 target = axis - toGoal * (shortBy + back * 0.01f) + side * r.sideways;
            Vector3 pos = new Vector3(target.x - hangOff.x, rootPos.y, target.z - hangOff.z);
            if (back < 100 && Touches(body, rootPos, rootRot, pos, rot, r.goalColliders)) continue;
            r.root.TeleportRoot(pos, rot);
            r.backedOff = back;
            break;
        }
        Hold(r, 0f, 0f, 0f, 50);
    }

    private static bool Touches(List<Collider> body, Vector3 fromPos, Quaternion fromRot, Vector3 toPos, Quaternion toRot, List<Collider> others)
    {
        Quaternion d = toRot * Quaternion.Inverse(fromRot);
        foreach (Collider c in body)
        {
            Vector3 p = toPos + d * (c.transform.position - fromPos);
            Vector3 centre = toPos + d * (c.bounds.center - fromPos);
            float reach = c.bounds.extents.magnitude;
            Quaternion q = d * c.transform.rotation;
            foreach (Collider o in others)
            {
                if (o.bounds.SqrDistance(centre) > reach * reach) continue;
                if (Physics.ComputePenetration(c, p, q, o, o.transform.position, o.transform.rotation, out _, out float depth) && depth > 1e-4f)
                    return true;
            }
        }
        return false;
    }

    internal static string Lower(Rig r, bool ai)
    {
        List<Collider> pinCols = Solid(r.goalPin);
        float into = 0f, pinFrom = r.goalPin.worldCenterOfMass.y;
        float lowest = float.MaxValue;
        int steps = 0, lowestAt = 0;
        for (; steps < 500; steps++)
        {
            float y = Lead(r).y, above = y - r.seat.y;
            if (y < lowest - 0.005f) { lowest = y; lowestAt = steps; }
            if (r.lift.Stalled || r.lift.Progress <= 0.01f) break;
            if (ai && (above <= 0f || steps - lowestAt > 15)) break;
            Step(r, ai && above <= SlowFrom ? -0.3f : -1f, 0f, 0f);
            into = Mathf.Max(into, MaxPen(Proxies(r), pinCols));
        }
        bool stalled = r.lift.Stalled;
        float progress = r.lift.Progress;
        Hold(r, ai ? 0f : -1f, 0f, 0f, 30, () => into = Mathf.Max(into, MaxPen(Proxies(r), pinCols)));
        return $"   lowered {(ai ? "the AI's way" : "at full speed")} for {steps * Dt:0.00} s: lift {(stalled ? "STALLED" : "not stalled")} at progress {progress:0.00}, then " +
               $"{(ai ? "let be" : "held down")} 0.3 s: the lead {Lead(r).y - r.seat.y:+0.000;-0.000} above its place, {Off(r, Lead(r)):0.000} off the axis; " +
               $"the goal's pin moved {r.goalPin.worldCenterOfMass.y - pinFrom:+0.000;-0.000}; the held copies went {into:0.000} into it at most\n";
    }

    private static string Release(Rig r, LetGo how, float up)
    {
        Rigidbody[] watch = { r.goalPin, r.cup, r.pin };
        var from = new float[3];
        var rise = new float[3];
        var freed = new bool[3];
        var freedAt = new int[3];
        from[0] = r.goalPin.worldCenterOfMass.y;
        freed[0] = true;
        float cupInPin = 0f, pinInCup = 0f, liveInCopy = 0f, mutedInCopy = 0f;
        string liveWhat = "", mutedWhat = "";
        int step = 0;
        LastEjectField.SetValue(r.scoring, -10f);   // nothing let go of lately
        r.each = () =>
        {
            step++;
            for (int i = 0; i < 3; i++)
            {
                if (!freed[i] && IntakePull.CarrierOf(watch[i]) == null) { freed[i] = true; freedAt[i] = step; from[i] = watch[i].worldCenterOfMass.y; }
                if (freed[i]) rise[i] = Mathf.Max(rise[i], watch[i].worldCenterOfMass.y - from[i]);
            }
            cupInPin = Mathf.Max(cupInPin, MaxPen(Solid(r.cup), Solid(r.goalPin)));
            pinInCup = Mathf.Max(pinInCup, MaxPen(Solid(r.pin), Solid(r.cup)));
            List<Collider> copies = Proxies(r);
            for (int i = 0; i < 3; i++)
            {
                if (!freed[i]) continue;
                foreach (Collider a in Solid(watch[i]))
                    foreach (Collider b in copies)
                    {
                        if (!a.bounds.Intersects(b.bounds)) continue;
                        if (!Physics.ComputePenetration(a, a.transform.position, a.transform.rotation, b, b.transform.position, b.transform.rotation, out _, out float d)) continue;
                        bool muted = Physics.GetIgnoreCollision(a, b);
                        string what = $"{watch[i].name} {d:0.000} at {step * Dt:0.00} s";
                        if (muted && d > mutedInCopy) { mutedInCopy = d; mutedWhat = what; }
                        if (!muted && d > liveInCopy) { liveInCopy = d; liveWhat = what; }
                    }
            }
        };
        string sequence;
        if (how == LetGo.Together)
        {
            int n = 0;
            while (r.scoring.HeldCount > 0 && n++ < 200) Step(r, up, 0f, -1f);
            Hold(r, up, 0f, 0f, 100);
            sequence = $"outtake + lift {up:0.0} until empty ({n * Dt:0.00} s), lift {up:0.0} 1 s more";
        }
        else
        {
            int n = 0;
            while (r.scoring.HeldCount > 1 && n++ < 50) Step(r, 0f, 0f, -1f);
            int wait = how == LetGo.TapWaitLift ? 80 : 0;
            Hold(r, 0f, 0f, 0f, wait);
            Hold(r, up, 0f, 0f, 150);
            sequence = $"outtake until one is out ({n * Dt:0.00} s), {(wait > 0 ? $"wait {wait * Dt:0.0} s, " : "")}then lift {up:0.0} for 1.5 s still holding {(r.scoring.HeldCount > 0 ? "the pin" : "nothing")}";
        }
        Hold(r, 0f, 0f, 0f, 150);
        r.each = null;
        var sb = new StringBuilder($"   let go: {sequence}, then 1.5 s still\n");
        for (int i = 0; i < 3; i++)
            sb.AppendLine($"     {watch[i].name,-10} {(i == 0 ? "on the goal" : freed[i] ? $"let go at {freedAt[i] * Dt:0.00} s" : "STILL HELD")}: rose {rise[i]:0.000} after{(rise[i] > DraggedBy ? "  <-- CARRIED UP" : "")}, ends {watch[i].worldCenterOfMass.y - from[i]:+0.000;-0.000} from there");
        sb.AppendLine($"     deepest: cup in the goal's pin {cupInPin:0.000}, pin in the cup {pinInCup:0.000}; a loose piece in a held copy: live {liveInCopy:0.000} ({liveWhat}), muted {mutedInCopy:0.000} ({mutedWhat})");
        return sb.ToString();
    }

    // --- G. The scoring mouth's reach ----------------------------------------------------------------

    private static string Reach(bool intakeOn)
    {
        var sb = new StringBuilder($"-- {(intakeOn ? "intake held IN while the lift rises" : "intake idle")}\n");
        GameObject oldGo = null;
        try
        {
            Rig r = Ready(0f);
            Lower(r, false);
            LastEjectField.SetValue(r.scoring, -10f);
            int n = 0;
            while (r.scoring.HeldCount > 0 && n++ < 200) Step(r, 0f, 0f, -1f);
            Hold(r, 0f, 0f, 0f, 100);
            Rigidbody[] onGoal = { r.goalPin, r.cup, r.pin };
            sb.AppendLine($"   scored: {r.goal.DescribeStack()}");

            BoxCollider mouth = (BoxCollider)r.scoring.GetComponent<Collider>();
            Transform mouthT = mouth.transform, parent = mouthT.parent;
            oldGo = new GameObject("ProbeOldMouth");
            BoxCollider oldBox = oldGo.AddComponent<BoxCollider>();
            oldBox.isTrigger = true;
            oldBox.center = mouth.center;
            oldBox.size = mouth.size;
            oldGo.transform.localScale = Vector3.Scale(parent.lossyScale, OldMouthScale);

            // Per test: the last step (rising) it held, as the box's bottom above the touched piece's top
            // and the hold point above that piece's centre.
            string[] names = { "box as shipped, any part touching (today's loose-piece rule)", "box as shipped, centre inside",
                               "box before 09-14, any part touching", "box before 09-14, centre inside" };
            var lastGap = new float[4];
            var lastHold = new float[4];
            var lastWho = new string[4];
            var ever = new bool[4];
            string took = "";
            int heldBefore = r.scoring.HeldCount;
            for (int i = 0; i < 600 && r.lift.Progress < 0.99f; i++)
            {
                Step(r, 0.2f, 0f, intakeOn ? 1f : 0f);
                oldGo.transform.SetPositionAndRotation(parent.TransformPoint(OldMouthPos), parent.rotation * mouthT.localRotation);
                if (intakeOn && r.scoring.HeldCount > heldBefore)
                {
                    var now = new List<Rigidbody>();
                    r.scoring.HeldPieces(now);
                    foreach (Rigidbody p in now)
                        if (!took.Contains(p.name)) took += $"{p.name} (box bottom {Lowest(mouth) - Top(p):+0.00;-0.00} above its top, hold point {r.scoring.holdPoint.position.y - p.worldCenterOfMass.y:+0.00;-0.00} above its centre) ";
                    heldBefore = r.scoring.HeldCount;
                }
                foreach (Rigidbody p in onGoal)
                {
                    if (IntakePull.CarrierOf(p) != null) continue;
                    bool[] holds =
                    {
                        Overlaps(mouth, mouthT.position, mouthT.rotation, p), Inside(mouth, mouthT.position, mouthT.rotation, mouthT.lossyScale, p.worldCenterOfMass),
                        Overlaps(oldBox, oldGo.transform.position, oldGo.transform.rotation, p), Inside(oldBox, oldGo.transform.position, oldGo.transform.rotation, oldGo.transform.lossyScale, p.worldCenterOfMass),
                    };
                    for (int k = 0; k < 4; k++)
                    {
                        if (!holds[k]) continue;
                        ever[k] = true;
                        lastGap[k] = Lowest(k < 2 ? mouth : oldBox) - Top(p);
                        lastHold[k] = r.scoring.holdPoint.position.y - p.worldCenterOfMass.y;
                        lastWho[k] = p.name;
                    }
                }
            }
            for (int k = 0; k < 4; k++)
                sb.AppendLine(ever[k]
                    ? $"     {names[k]}: still holds with the box's bottom {lastGap[k]:+0.00;-0.00} above the top of {lastWho[k]}, hold point {lastHold[k]:+0.00;-0.00} above its centre"
                    : $"     {names[k]}: never, from scored to the lift at the top");
            if (intakeOn) sb.AppendLine($"     taken off the goal while rising: {(took.Length > 0 ? took : "nothing")}");
            sb.AppendLine($"     mouth box world size {Vector3.Scale(mouth.size, mouthT.lossyScale)}; before 09-14 {Vector3.Scale(oldBox.size, oldGo.transform.lossyScale)}; lift at {r.lift.Progress:0.00} at the end");
        }
        catch (Exception e) { sb.AppendLine($"   DID NOT RUN: {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
        finally { if (oldGo != null) Object.DestroyImmediate(oldGo); }
        return sb.ToString();
    }

    internal static bool Overlaps(BoxCollider box, Vector3 pos, Quaternion rot, Rigidbody piece)
    {
        foreach (Collider c in Solid(piece))
            if (Physics.ComputePenetration(box, pos, rot, c, c.transform.position, c.transform.rotation, out _, out _)) return true;
        return false;
    }

    internal static bool Inside(BoxCollider box, Vector3 pos, Quaternion rot, Vector3 scale, Vector3 point)
    {
        Vector3 local = Quaternion.Inverse(rot) * (point - pos);
        local = new Vector3(local.x / scale.x, local.y / scale.y, local.z / scale.z) - box.center;
        Vector3 half = box.size * 0.5f;
        return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
    }

    internal static float Lowest(BoxCollider box)
    {
        Physics.SyncTransforms();
        return box.bounds.min.y;
    }

    internal static float Top(Rigidbody piece) => Solid(piece).Max(c => c.bounds.max.y);

    // --- R. The reader --------------------------------------------------------------------------------

    private static string Reader()
    {
        var sb = new StringBuilder();
        try
        {
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            Axes.Clear();
            TestRobot.WakePieces();
            Vector3 centre = PlayRobot.FieldCentre();
            GoalStack goal = Object.FindObjectsByType<GoalStack>(FindObjectsSortMode.None).Where(g => g.stackAnchor != null)
                .OrderBy(g => Flat(g.stackAnchor.position - centre).sqrMagnitude).First();
            var seated = new List<Rigidbody>();
            goal.SeatedPieces(seated);
            Rigidbody goalPin = seated[0];
            Vector3 axis = goal.stackAnchor.position, up = goal.stackAnchor.up;
            List<Rigidbody> loose = LoosePieces(goalPin);
            var parked = new HashSet<Rigidbody>();
            foreach (Rigidbody rb in loose)
                if (Flat(rb.worldCenterOfMass - axis).magnitude < ParkRadius) { Park(rb, parked.Count); parked.Add(rb); }
            List<Rigidbody> pins = loose.Where(rb => rb.name.StartsWith("Pin") && !parked.Contains(rb)).Take(2).ToList();
            List<Rigidbody> cups = loose.Where(rb => rb.name.StartsWith("Cup") && !parked.Contains(rb)).Take(2).ToList();
            var stack = new List<Rigidbody> { goalPin };
            foreach (Rigidbody next in new[] { cups[0], pins[0], cups[1], pins[1] })
            {
                goal.TryGetSeat(next, out Vector3 seat);
                Stand(next, up, seat + up * 0.05f);
                for (int i = 0; i < 150; i++) Physics.Simulate(Dt);
                stack.Add(next);
            }
            for (int i = 0; i < 200; i++) Physics.Simulate(Dt);
            sb.AppendLine("-- a five-piece stack put on the central goal piece by piece, settled");
            sb.Append(Read(goal, stack.ToArray()));

            // Leaning as one, about the pocket floor (a pure read: nothing is simulated).
            Vector3 side = Vector3.Cross(up, Vector3.forward).normalized;
            sb.AppendLine("-- the same stack leaned as one about the pocket floor (read only)");
            foreach (float lean in new[] { 0f, 3f, 6f, 9f, 12f, 15f, 20f })
            {
                Snap[] was = Take(stack);
                Quaternion q = Quaternion.AngleAxis(lean, side);
                foreach (Rigidbody rb in stack)
                {
                    rb.transform.SetPositionAndRotation(axis + q * (rb.transform.position - axis), q * rb.transform.rotation);
                    rb.linearVelocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                }
                Physics.SyncTransforms();
                sb.AppendLine($"     {lean,2:0} deg: counted today {goal.SeatedCount} of 5, candidate {Candidate(goal, stack)} of 5");
                Put(was);
            }

            // The top pin pushed into its cup (read only), then let go from two of those poses.
            Rigidbody top = stack[4], under = stack[3];
            Vector3 cupAxis = AxisUp(under, up), across = Vector3.Cross(cupAxis, Vector3.forward).normalized;
            sb.AppendLine("-- the top pin pushed d further into its cup and s to the side (read only)");
            foreach (float d in new[] { 0.1f, 0.2f, 0.3f, 0.45f })
                foreach (float s in new[] { 0f, 0.1f, 0.2f })
                {
                    Snap[] was = Take(stack);
                    top.transform.position += -cupAxis * d + across * s;
                    Physics.SyncTransforms();
                    float clip = MaxPen(Solid(top), Solid(under));
                    sb.AppendLine($"     d {d:0.00} s {s:0.0}: in the cup's walls {clip:0.000}; counted today {goal.SeatedCount} of 5, candidate {Candidate(goal, stack)} of 5");
                    Put(was);
                }
            foreach (float depen in new[] { 1f, 5f, 10f })
            foreach ((float d, float s) in new[] { (0.2f, 0f), (0.3f, 0.1f), (0.45f, 0.2f) })
            {
                if (d == 0.2f) sb.AppendLine($"-- pushed in and let go for 1 s, pieces' maxDepenetrationVelocity {depen} (project {Physics.defaultMaxDepenetrationVelocity})");
                foreach (Rigidbody rb in stack) rb.maxDepenetrationVelocity = depen;
                Snap[] was = Take(stack);
                top.transform.position += -cupAxis * d + across * s;
                Physics.SyncTransforms();
                for (int i = 0; i < 100; i++) Physics.Simulate(Dt);
                Vector3 rel = top.worldCenterOfMass - under.worldCenterOfMass;
                Vector3 a = AxisUp(under, up);
                float h = Vector3.Dot(rel, a);
                sb.AppendLine($"     d {d:0.00} s {s:0.0}: ends {h:0.000} above the cup along its axis ({h - GoalStack.Nested:+0.000;-0.000} from nested), " +
                              $"{Vector3.ProjectOnPlane(rel, a).magnitude:0.000} off it, in its walls {MaxPen(Solid(top), Solid(under)):0.000}, " +
                              $"{top.linearVelocity.magnitude:0.00} u/s; counted today {goal.SeatedCount} of 5, candidate {Candidate(goal, stack)} of 5");
                Put(was);
                for (int i = 0; i < 50; i++) Physics.Simulate(Dt);
            }
        }
        catch (Exception e) { sb.AppendLine($"   DID NOT RUN: {e.GetType().Name}: {e.Message}\n{e.StackTrace}"); }
        return sb.ToString();
    }

    // Each piece of `stack` (bottom first) against the one under it: in the goal's frame, as GoalStack reads
    // it today, and in the frame of the piece under it, as the candidate reads it.
    private static string Read(GoalStack goal, Rigidbody[] stack)
    {
        var sb = new StringBuilder($"     the goal counts: {goal.DescribeStack()}; candidate {Candidate(goal, stack.ToList())} of {stack.Length}\n");
        Vector3 up = goal.stackAnchor.up;
        for (int i = 0; i < stack.Length; i++)
        {
            Rigidbody p = stack[i], below = i > 0 ? stack[i - 1] : null;
            GoalStack.Kind belowKind = GoalStack.KindOf(below);
            Vector3 under = below != null ? below.worldCenterOfMass : goal.stackAnchor.position;
            Vector3 rel = p.worldCenterOfMass - under;
            float h = Vector3.Dot(rel, up);
            Vector3 a = below != null ? AxisUp(below, up) : up;
            float hb = Vector3.Dot(rel, a);
            float relTilt = Vector3.Angle(AxisUp(p, up), a);
            bool today = GoalStack.InPlaceOn(p, belowKind, under, up, out _);
            float clip = below != null ? MaxPen(Solid(p), Solid(below)) : 0f;
            sb.AppendLine($"     {p.name,-10} goal frame: {h - GoalStack.NestedHeight(belowKind):+0.000;-0.000} from nested, {Vector3.ProjectOnPlane(rel, up).magnitude:0.000} off, " +
                          $"tilt {GoalStack.TiltFrom(p, up):0.0} | under's frame: {hb - GoalStack.NestedHeight(belowKind):+0.000;-0.000}, {Vector3.ProjectOnPlane(rel, a).magnitude:0.000} off, " +
                          $"tilt {relTilt:0.0} | in it {clip:0.000} | {p.linearVelocity.magnitude:0.00} u/s {p.angularVelocity.magnitude:0.00} rad/s | today {(today ? "IN" : "out")}, candidate {(InPlaceCandidate(p, below, goal) ? "IN" : "out")}");
        }
        return sb.ToString();
    }

    // How many of `stack`, bottom first, the candidate counts before the first it does not.
    private static int Candidate(GoalStack goal, List<Rigidbody> stack)
    {
        for (int i = 0; i < stack.Count; i++)
            if (!InPlaceCandidate(stack[i], i > 0 ? stack[i - 1] : null, goal)) return i;
        return stack.Count;
    }

    private static bool InPlaceCandidate(Rigidbody p, Rigidbody below, GoalStack goal)
    {
        Vector3 up = goal.stackAnchor.up;
        GoalStack.Kind belowKind = GoalStack.KindOf(below);
        if (!GoalStack.Nests(GoalStack.KindOf(p), belowKind)) return false;
        Vector3 under = below != null ? below.worldCenterOfMass : goal.stackAnchor.position;
        Vector3 a = below != null ? AxisUp(below, up) : up;
        Vector3 rel = p.worldCenterOfMass - under;
        float miss = Vector3.Dot(rel, a) - GoalStack.NestedHeight(belowKind);
        return miss <= UpWithin && miss >= -DeepWithin
            && Vector3.ProjectOnPlane(rel, a).magnitude <= OffWithin
            && Vector3.Angle(AxisUp(p, up), a) <= TiltWithin
            && p.linearVelocity.sqrMagnitude <= GoalStack.MaxSpeed * GoalStack.MaxSpeed
            && p.angularVelocity.sqrMagnitude <= GoalStack.MaxSpin * GoalStack.MaxSpin;
    }

    // A piece's standing axis in the world, pointing the same way as `up`.
    private static Vector3 AxisUp(Rigidbody rb, Vector3 up)
    {
        if (!Axes.TryGetValue(rb, out Vector3 local)) Axes[rb] = local = PieceGeometry.MeasureUpAxis(rb);
        Vector3 a = rb.rotation * local;
        if (a.sqrMagnitude < 1e-6f) return up;
        return Vector3.Dot(a, up) < 0f ? -a.normalized : a.normalized;
    }

    private static void Stand(Rigidbody rb, Vector3 up, Vector3 com)
    {
        Vector3 a = AxisUp(rb, up);
        rb.transform.rotation = Quaternion.FromToRotation(a, up) * rb.transform.rotation;
        rb.transform.position += com - rb.transform.TransformPoint(rb.centerOfMass);
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        Physics.SyncTransforms();
    }

    private struct Snap { public Rigidbody rb; public Vector3 pos; public Quaternion rot; }

    private static Snap[] Take(IEnumerable<Rigidbody> bodies) =>
        bodies.Select(rb => new Snap { rb = rb, pos = rb.transform.position, rot = rb.transform.rotation }).ToArray();

    private static void Put(Snap[] snaps)
    {
        foreach (Snap s in snaps)
        {
            s.rb.transform.SetPositionAndRotation(s.pos, s.rot);
            s.rb.linearVelocity = Vector3.zero;
            s.rb.angularVelocity = Vector3.zero;
        }
        Physics.SyncTransforms();
    }

    // --- Stepping and small helpers -------------------------------------------------------------------

    // One step as FixedUpdate runs it: the inputs, the drivetrain braked, every per-step component, physics.
    internal static void Step(Rig r, float lift, float wrist, float intake)
    {
        Set(r.liftMotor, lift);
        Set(r.wrist, wrist);
        Set(r.scoring.intakeMotor, r.scoring.reverseDirection ? -intake : intake);
        r.motor.SetManualInput(0f, 0f);
        r.motor.ApplyStep(Dt);
        Physics.SyncTransforms();
        Feel(r.scoring);
        Feel(r.ground);
        foreach ((MonoBehaviour who, MethodInfo step) in r.stepped) step.Invoke(who, null);
        Physics.Simulate(Dt);
        Age(r.scoring);
        Age(r.ground);
        r.each?.Invoke();
    }

    internal static void Hold(Rig r, float lift, float wrist, float intake, int steps, Action each = null)
    {
        for (int i = 0; i < steps; i++) { Step(r, lift, wrist, intake); each?.Invoke(); }
    }

    private static void Set(MotorActuator m, float input)
    {
        if (!Mathf.Approximately(m.CurrentInput, input)) m.SetInput(input);
    }

    // Edit-mode simulation sends no trigger messages, so the mouth's count of the loose pieces touching it
    // is filled in here from the overlaps themselves, as OnTriggerEnter/Exit keep it in Play.
    private static void Feel(IntakePull intake)
    {
        var inMouth = (Dictionary<Rigidbody, int>)InMouthField.GetValue(intake);
        inMouth.Clear();
        Collider mouth = intake.GetComponent<Collider>();
        Bounds zone = mouth.bounds;
        foreach (Collider c in Physics.OverlapBox(zone.center, zone.extents, Quaternion.identity, Physics.AllLayers, QueryTriggerInteraction.Ignore))
        {
            Rigidbody rb = c.attachedRigidbody;
            if (rb == null || !GamePiece.IsPiece(rb.gameObject) || inMouth.ContainsKey(rb)) continue;
            if (Physics.ComputePenetration(mouth, mouth.transform.position, mouth.transform.rotation, c, c.transform.position, c.transform.rotation, out _, out _))
                inMouth[rb] = 1;
        }
    }

    // Time.time stands still in edit mode: move IntakePull's own timestamps back a step instead.
    private static void Age(IntakePull intake)
    {
        LastEjectField.SetValue(intake, (float)LastEjectField.GetValue(intake) - Dt);
        var released = (Dictionary<Rigidbody, float>)ReleasedAtField.GetValue(intake);
        foreach (Rigidbody rb in released.Keys.ToList()) released[rb] -= Dt;
    }

    private static float WristDeg(Rig r) => r.wrist.body.jointPosition[0] * Mathf.Rad2Deg;

    internal static Vector3 Lead(Rig r) => r.scoring.CarriedCenter(r.cup);

    internal static float Off(Rig r, Vector3 point) => Flat(point - r.goal.stackAnchor.position).magnitude;

    internal static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    private static List<Rigidbody> LoosePieces(Rigidbody except) => Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
        .Where(rb => GamePiece.IsPiece(rb.gameObject) && !rb.isKinematic && rb != except).OrderBy(rb => rb.name).ToList();

    private static void Park(Rigidbody rb, int slot)
    {
        rb.constraints = RigidbodyConstraints.FreezeAll;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        rb.transform.position = ParkAt + Vector3.right * (4f * slot);
        Physics.SyncTransforms();
    }

    internal static List<Collider> Solid(Rigidbody rb) =>
        rb.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger).ToList();

    internal static List<Collider> Proxies(Rig r) =>
        r.root.GetComponentsInChildren<Collider>().Where(c => c.enabled && c.name == HeldPieceProxies.ProxyName).ToList();

    internal static float MaxPen(List<Collider> mine, List<Collider> others)
    {
        float max = 0f;
        foreach (Collider a in mine)
            foreach (Collider b in others)
            {
                if (a == b || !a.bounds.Intersects(b.bounds)) continue;
                if (Physics.ComputePenetration(a, a.transform.position, a.transform.rotation, b, b.transform.position, b.transform.rotation, out _, out float d))
                    max = Mathf.Max(max, d);
            }
        return max;
    }
}
