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
using Look = PieceHalves.Look;
using Object = UnityEngine.Object;

// Slice 3a of Docs/Autonomous-Opponents.md: what the goal task has to know before it is written.
// A PROBE. It measures, and claims nothing about the game (only that it found what it measures
// with). Not in validate-all.
//
//   - RunBatchCensus, edit mode: every pin and cup on SampleScene and LiteScene. On a goal, in or on
//     another piece, standing loose, lying, and which half is up. Every goal: where it is, its
//     quadrant, its stack and the halves that stack shows.
//   - RunBatch, a REAL Play session, headless: the test AI v3 on LiteScene fetches a pin and a cup,
//     each laid on open floor in several ways, and scores it on the central goal. The pin on the
//     goal emptied, the cup on a pin the test stands there. For each: did it get it, did it score,
//     how long each took, which way up it rode in each intake, and which half landed DOWN. That
//     last is the FLIP MAP the goal task plans with.
//
// The "marked" half is the one that decides the points: a pin's YELLOW half, a cup's OPAQUE half.
//
//   Unity -batchmode -quit -projectPath . -executeMethod AiPieceProbe.RunBatchCensus -logFile <log>
//   Unity -batchmode -nographics -projectPath . -executeMethod AiPieceProbe.RunBatch -aiPlayOut <file> -logFile <log>
//
// The field scenes are opened and never saved. The Play session MOVES PIECES (lays them on the floor,
// takes the central goal's pin off): that is the probe arranging the field.
[InitializeOnLoad]
public static class AiPieceProbe
{
    private const string Name = "AiPieceProbe";
    private const float FetchSeconds = 25f;  // game time a pickup is given
    private const float ScoreSeconds = 60f;  // ...and a score, all of it
    private const float Settle = 1.5f;       // seconds a laid piece is left to settle before it is asked for
    private const float Standing = 30f;      // degrees from upright: standing below, lying above Lying
    private const float Lying = 60f;

    static AiPieceProbe() => Register(Name, Session, Restore, 2400);

    private const string StacksOnlyKey = Name + ".StacksOnly";

    public static void RunBatch()
    {
        SessionState.SetBool(StacksOnlyKey, false);
        StartAiSession(Name);
        Begin(Name);
    }

    // Only the field stacks (Connor 12-13: "irl its better to grab a stack"): what v3 does with a cup standing with
    // a pin in it, as 16 stand on the field.
    public static void RunBatchStacks()
    {
        SessionState.SetBool(StacksOnlyKey, true);
        StartAiSession(Name);
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    // ============================================================================================
    // The census (edit mode)
    // ============================================================================================

    public static void RunBatchCensus() => ValidationUtil.RunBatch("AI Piece Census", Census);

    private static string Census()
    {
        var r = new StringBuilder();
        foreach (string path in new[] { RoboSimPaths.MainScene, RoboSimPaths.LiteScene })
        {
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
            Physics.SyncTransforms();
            CensusOf(path, r);
        }
        return r.ToString();
    }

    private static void CensusOf(string scene, StringBuilder r)
    {
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude).OrderBy(g => g.name).ToArray();
        FieldLayout.TryBuild(out FieldLayout layout);
        var onGoal = new Dictionary<Rigidbody, string>();
        var seated = new List<Rigidbody>();
        var stack = new List<MatchRules.StackPiece>();
        r.AppendLine($"== {scene}: {goals.Length} goals");
        foreach (GoalStack g in goals)
        {
            g.SeatedPieces(seated);
            for (int i = 0; i < seated.Count; i++) onGoal[seated[i]] = $"{g.name} place {i}";
            Vector3 at = FieldLayout.PositionOf(g);
            string where = layout == null ? "?" : layout.MidfieldGoal == g ? "Midfield" : layout.QuadrantAt(at).Name;
            PieceHalves.ReadGoal(g, stack);
            MatchRules.GoalScore s = MatchRules.ScoreGoal(stack, Alliance.None);
            r.AppendLine($"  goal {g.name} ({where}) at ({at.x:F1}, {at.z:F1}), anchor {at.y:F2} up: {g.DescribeStack()}; " +
                         $"shows {s.RedHalves} red, {s.BlueHalves} blue, {s.YellowHalves} yellow halves");
        }
        if (layout != null)
            foreach (FieldLayout.Quadrant q in layout.Quadrants)
                r.AppendLine($"  quadrant {q.Name}: goals {string.Join(", ", q.Goals.Select(g => g.name))}; Toggle " +
                             $"{(q.Toggle != null ? q.Toggle.name + " set to " + q.ToggleColour : "none")}");

        Rigidbody[] pieces = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(p => GamePiece.IsPiece(p.gameObject)).OrderBy(p => p.name).ToArray();
        if (pieces.Length == 0) { r.AppendLine("  no pieces"); return; }
        float floor = pieces.Min(p => SolidBounds(p.gameObject).min.y);
        var tally = new SortedDictionary<string, int>();
        var lines = new StringBuilder();
        foreach (Rigidbody p in pieces)
        {
            string kind = p.name.StartsWith("Pin", StringComparison.Ordinal) ? "pin" : "cup";
            PieceHalves.TryRead(p, Vector3.up, out Look lower, out Look upper);
            float tilt = GoalStack.TiltFrom(p, Vector3.up);
            Bounds b = SolidBounds(p.gameObject);
            Rigidbody under = pieces.FirstOrDefault(o => o != p && GoalStack.InPlaceOn(p, o));
            string state, detail;
            if (onGoal.TryGetValue(p, out string g)) { state = "on a goal"; detail = g; }
            else if (under != null) { state = $"in/on a {(under.name.StartsWith("Pin", StringComparison.Ordinal) ? "pin" : "cup")}"; detail = under.name; }
            else if (b.min.y > floor + 0.1f) { state = "off the floor"; detail = $"{b.min.y - floor:F2} up"; }
            else if (tilt < Standing) { state = "standing"; detail = ""; }
            else if (tilt > Lying) { state = "lying"; detail = ""; }
            else { state = "leaning"; detail = ""; }
            bool upright = state != "lying" && state != "leaning";
            string halves = upright ? $"{lower} down, {upper} up" : $"{Colours(lower, upper)}";
            tally[$"{kind}, {state}, {halves}"] = tally.TryGetValue($"{kind}, {state}, {halves}", out int n) ? n + 1 : 1;
            Vector3 c = p.worldCenterOfMass;
            lines.AppendLine($"    {p.name}: {kind} {state} {detail} | {halves} | tilt {tilt:F0} | at ({c.x:F1}, {c.z:F1})" +
                             (layout != null ? $" {(layout.InMidfield(c) ? "Midfield" : layout.QuadrantAt(c).Name)}" : ""));
        }
        r.AppendLine($"  {pieces.Count(p => p.name.StartsWith("Pin", StringComparison.Ordinal))} pins, " +
                     $"{pieces.Count(p => p.name.StartsWith("Cup", StringComparison.Ordinal))} cups:");
        foreach (KeyValuePair<string, int> t in tally) r.AppendLine($"    {t.Value,3} x {t.Key}");
        r.Append(lines);
    }

    private static string Colours(Look a, Look b) => string.Join("+", new[] { a, b }.OrderBy(l => l.ToString()));

    // ============================================================================================
    // The flip map (a Play session)
    // ============================================================================================

    private static RobotMotorController ai;
    private static AiDriver driver;
    private static AiPickup picker;
    private static AiScore scorer;
    private static IntakePull ground, scoring;
    private static GameObject robot;
    private static float floor;

    private sealed class Pose
    {
        public string label;
        public bool lying;
        public bool markedUp;   // standing: the marked half on top
        public float yaw;       // lying: degrees round from the marked end pointing at the robot
    }

    private static readonly Pose[] Poses =
    {
        new Pose { label = "standing, marked half up", markedUp = true },
        new Pose { label = "standing, marked half down", markedUp = false },
        new Pose { label = "lying, marked end at the robot", lying = true, yaw = 0f },
        new Pose { label = "lying, marked end away", lying = true, yaw = 180f },
        new Pose { label = "lying, across", lying = true, yaw = 90f },
    };

    // What one case did.
    private sealed class Case
    {
        public string piece, pose;
        public string laid = "";            // how it lay once settled
        public string atClose = "";         // the marked end, from the robot, as it began to close on it
        public bool got;
        public AiPickup.PickupState pickEnded;
        public AiPickup.Failure pickWhy;
        public float pickSeconds = float.NaN;
        public string inGround = "", inScoring = "", atLetGo = "";  // which way the marked end pointed
        public AiScore.ScoreState scoreEnded;
        public AiScore.Failure scoreWhy;
        public float scoreSeconds = float.NaN;
        public bool seated;
        public string landed = "";          // the halves on the goal, lower first
        public string markedLanded = "";    // the marked half: down / up / -
        public int redPoints, bluePoints, yellowHalves;
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsInactive.Exclude);
        ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        driver = ai != null ? ai.GetComponentInParent<AiDriver>() : null;
        picker = ai != null ? ai.GetComponentInParent<AiPickup>() : null;
        scorer = ai != null ? ai.GetComponentInParent<AiScore>() : null;
        Claim(ai != null && driver != null && picker != null && scorer != null, "there is an AI robot that can drive, pick up and score");
        if (scorer == null) yield break;
        robot = driver.gameObject;
        floor = SolidBounds(robot).min.y;
        RobotMechanisms mechanisms = robot.GetComponentInChildren<RobotMechanisms>();
        MotorActuator Named(string display) => mechanisms.mechanisms.FirstOrDefault(m => m.displayName == display)?.motor;
        IntakePull On(MotorActuator motor) => motor != null ? robot.GetComponentsInChildren<IntakePull>().FirstOrDefault(i => i.intakeMotor == motor) : null;
        ground = On(Named("GroundIntake"));
        scoring = On(Named("ScoringIntake"));
        Claim(ground != null && scoring != null, "it has a floor intake and a scoring intake");
        if (ground == null || scoring == null) yield break;

        Vector2 centre = Flat(FieldCentre());
        GoalStack central = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude)
            .OrderBy(g => (Flat(g.stackAnchor.position) - centre).sqrMagnitude).First();
        var seated = new List<Rigidbody>();
        central.SeatedPieces(seated);
        Claim(seated.Count == 1 && seated[0].name.StartsWith("Pin", StringComparison.Ordinal),
            $"the central goal '{central.name}' has one pin on it ({central.DescribeStack()})");
        if (seated.Count != 1) yield break;
        Rigidbody goalPin = seated[0];
        // The pin tried: one whose halves differ, red and yellow, as most loose pins on the field are
        // (the goal's own pin is yellow both ends, so it cannot show which end went down).
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(p => p.name.StartsWith("PinRedYellow", StringComparison.Ordinal) && MatchValidation.IsLoose(p))
            .OrderBy(p => (Flat(p.worldCenterOfMass) - centre).sqrMagnitude).FirstOrDefault();
        Claim(pin != null, $"there is a loose red and yellow pin ({(pin != null ? pin.name : "none")})");
        if (pin == null) yield break;
        Rigidbody cup = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(p => p.name.StartsWith("Cup", StringComparison.Ordinal) && MatchValidation.IsLoose(p))
            .OrderBy(p => (Flat(p.worldCenterOfMass) - centre).sqrMagnitude).FirstOrDefault();
        Claim(cup != null, $"there is a loose cup ({(cup != null ? cup.name : "none")})");
        if (cup == null) yield break;

        // Where the pieces are laid: open floor near where the robot spawned. Where the central goal's
        // pin is parked while the pins are tried: open floor too, well away from that.
        List<Vector2> open = OpenSpots(Flat(WheelMiddle(ai)), FacingOf(ai));
        Claim(open.Count >= 2, $"there are two clear spots on the floor to lay pieces on (found {open.Count})");
        if (open.Count < 2) yield break;
        Vector2 spot = open[0];
        Note($"AI robot at ({Flat(WheelMiddle(ai)).x:F1}, {Flat(WheelMiddle(ai)).y:F1}); central goal '{central.name}' at " +
             $"({central.stackAnchor.position.x:F1}, {central.stackAnchor.position.z:F1}); pieces laid at ({spot.x:F1}, {spot.y:F1}); " +
             $"pin '{pin.name}', cup '{cup.name}'");

        // The goal's own pin parked on open floor, standing, so the pins go onto an empty goal.
        OnFloor(goalPin, open[1], goalPin.rotation);
        foreach (object _ in Hold(Settle)) yield return null;
        Claim(central.SeatedCount == 0, $"the central goal is empty once its pin is parked ({central.DescribeStack()})");

        var cases = new List<Case>();
        bool stacksOnly = SessionState.GetBool(StacksOnlyKey, false);

        // The pin, every way, onto the emptied central goal.
        foreach (Pose pose in stacksOnly ? new Pose[0] : Poses)
        {
            var c = new Case { piece = "pin", pose = pose.label };
            foreach (object _ in Try(c, pin, Look.Yellow, pose, spot, central)) yield return null;
            cases.Add(c);
            Note(Line(c));
        }

        // The cup, every way, onto the goal's own pin, stood back on it by the probe. The tried pin
        // goes to lie on open floor beside where the goal's pin was parked.
        if (!stacksOnly)
        {
            foreach (object _ in Clear()) yield return null;
            OnFloor(pin, open[1] + new Vector2(0f, 2.5f), Quaternion.FromToRotation(MarkedEnd(pin, Look.Yellow), Vector3.right) * pin.rotation);
            bool stood = PutOn(central, goalPin);
            foreach (object _ in Hold(Settle)) yield return null;
            Claim(stood && central.SeatedCount == 1 && central.IsSeated(goalPin), $"the probe stands the goal's own pin back on the central goal ({central.DescribeStack()})");
        }
        foreach (Pose pose in stacksOnly ? new Pose[0] : Poses)
        {
            if (central.SeatedCount != 1 || !central.IsSeated(goalPin))
            {
                foreach (object _ in Clear()) yield return null;
                if (central.IsSeated(cup)) OnFloor(cup, spot, cup.rotation);
                PutOn(central, goalPin);
                foreach (object _ in Hold(Settle)) yield return null;
            }
            var c = new Case { piece = "cup", pose = pose.label };
            foreach (object _ in Try(c, cup, Look.Opaque, pose, spot, central)) yield return null;
            cases.Add(c);
            Note(Line(c));
        }

        if (cases.Count > 0)
        {
            var table = new StringBuilder("THE FLIP MAP (marked half = a pin's yellow, a cup's opaque)\n");
            foreach (Case c in cases) table.AppendLine("  " + Line(c));
            Note(table.ToString());
        }

        // The field stacks, every way up, onto the emptied central goal.
        var stacks = new List<string>();
        foreach (bool opaqueUp in new[] { true, false })
            foreach (bool yellowUp in new[] { true, false })
                foreach (object line in TryStack(cup, pin, goalPin, opaqueUp, yellowUp, spot, open[1], central))
                {
                    if (line is string done) { stacks.Add(done); Note(done); }
                    yield return null;
                }
        Note("FIELD STACKS (marked half = a pin's yellow, a cup's opaque)\n  " + string.Join("\n  ", stacks));
    }

    // A field stack: a cup standing, a pin in its upper end, each either way up. The robot is sent for the CUP:
    // what it ends up holding and in which order, then how each piece lands on the emptied goal. Yields its
    // report line last.
    private static IEnumerable TryStack(Rigidbody cup, Rigidbody pin, Rigidbody goalPin, bool opaqueUp, bool yellowUp,
                                        Vector2 spot, Vector2 park, GoalStack goal)
    {
        string pose = $"cup opaque {(opaqueUp ? "up" : "down")}, pin yellow {(yellowUp ? "up" : "down")}";
        Doing = "stack, " + pose;
        foreach (object _ in Clear()) yield return null;
        for (int i = 0; i < 4 && (ground.HeldCount > 0 || scoring.HeldCount > 0); i++)
        {
            ground.EjectOneNow();
            scoring.EjectOneNow();
            foreach (object _ in Hold(0.5f)) yield return null;
        }
        var on = new List<Rigidbody>();
        goal.SeatedPieces(on);
        int k = 0;
        foreach (Rigidbody rb in on) OnFloor(rb, park + new Vector2(0f, 2.5f * k++), rb.rotation);
        if (goalPin != null && !on.Contains(goalPin) && (Flat(goalPin.worldCenterOfMass) - Flat(goal.stackAnchor.position)).magnitude < 3f)
            OnFloor(goalPin, park - new Vector2(0f, 2.5f), goalPin.rotation);
        // Laid ahead of wherever the robot is now: a refused score leaves it parked on the last spot.
        List<Vector2> here = OpenSpots(Flat(WheelMiddle(ai)), FacingOf(ai));
        if (here.Count > 0) spot = here[0];
        Lay(cup, Look.Opaque, spot, opaqueUp ? Poses[0] : Poses[1], Flat(WheelMiddle(ai)));
        foreach (object _ in Hold(Settle)) yield return null;
        Quaternion pinTurn = Quaternion.FromToRotation(MarkedEnd(pin, Look.Yellow), yellowUp ? Vector3.up : Vector3.down) * pin.rotation;
        Vector3 seat = cup.worldCenterOfMass + GoalStack.StandingAxis(cup, Vector3.up) * GoalStack.Nested;
        PutAtRest(pin, Flat(seat), seat.y + 0.03f, pinTurn);
        foreach (object _ in Hold(Settle)) yield return null;
        string line = $"{pose}: laid {(GoalStack.InPlaceOn(pin, cup) ? "nested" : "NOT nested")}";

        float started = Time.time;
        picker.PickUp(cup);
        while ((picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) && Time.time - started < FetchSeconds)
            yield return null;
        if (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) picker.Cancel();
        line += $"; pickup {picker.State}/{picker.Why} in {Time.time - started:F1} s";
        // The pin, as the cup is caught, and with the floor intake left running (AiPickup stops it the moment the cup is in).
        Vector3 fromMouth = pin.worldCenterOfMass - ground.MouthCentre;
        line += $"; the pin then {IntakePull.CarrierOf(pin)?.name ?? "loose"}, {fromMouth.magnitude:F2} from the mouth, {FromRobot(fromMouth).Split(' ')[0]}, " +
                $"moving {pin.linearVelocity.magnitude:F1}";
        float ran = 0f;
        if (IntakePull.CarrierOf(cup) == ground && IntakePull.CarrierOf(pin) == null)
        {
            ground.intakeMotor.SetInput(GrabInput(ground));
            float from = Time.time;
            while (Time.time - from < 1.5f && IntakePull.CarrierOf(pin) == null) yield return null;
            ran = Time.time - from;
            ground.intakeMotor.SetInput(0f);
            line += $"; intake left running: the pin {(IntakePull.CarrierOf(pin) == ground ? $"caught after {ran:F2} s" : $"NOT caught in {ran:F1} s, " + $"{(pin.worldCenterOfMass - ground.MouthCentre).magnitude:F2} from the mouth")}";
        }
        foreach (object _ in Hold(1f)) yield return null;   // a second piece may still be coming in
        var held = new List<Rigidbody>();
        ground.HeldPieces(held);
        line += $"; the floor intake holds {Describe(held, pin)}";
        if (held.Count == 0) { yield return line; yield break; }

        started = Time.time;
        bool setOff = scorer.ScoreOn(goal);
        string inScoring = "";
        var scoringHeld = new List<Rigidbody>();
        while (scorer.Busy && Time.time - started < ScoreSeconds)
        {
            if (inScoring.Length == 0)
            {
                scoring.HeldPieces(scoringHeld);
                if (scoringHeld.Count == held.Count) inScoring = Describe(scoringHeld, pin);
            }
            yield return null;
        }
        if (scorer.Busy) scorer.Cancel();
        line += $"; the scoring intake held {(inScoring.Length > 0 ? inScoring : "not both")}; score {(setOff ? "" : "REFUSED ")}{scorer.State}/{scorer.Why} in {Time.time - started:F1} s";
        foreach (object _ in Hold(2f)) yield return null;
        var stack = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, stack);
        MatchRules.GoalScore s = MatchRules.ScoreGoal(stack, Alliance.None);
        yield return line + $"; the goal: {goal.DescribeStack()}; pin {Landed(goal, pin, Look.Yellow)}, cup {Landed(goal, cup, Look.Opaque)}; " +
                     $"it shows red {s.Red}, blue {s.Blue}, yellow halves {s.YellowHalves}";
    }

    // Held pieces, slot 0 first, each with its marked end's way from the robot.
    private static string Describe(List<Rigidbody> held, Rigidbody pin) =>
        held.Count == 0 ? "nothing" : string.Join(", ", held.Select((rb, i) =>
            $"slot {i} {(rb == pin ? "pin" : rb.name)} (marked end {FromRobot(MarkedEnd(rb, rb.name.StartsWith("Pin", StringComparison.Ordinal) ? Look.Yellow : Look.Opaque)).Split(' ')[0]})"));

    // On the goal or not, and its marked half down or up.
    private static string Landed(GoalStack goal, Rigidbody piece, Look mark)
    {
        string where = goal.IsSeated(piece) ? "counted" : "NOT counted";
        if (!PieceHalves.TryRead(piece, goal.stackAnchor.up, out Look lower, out Look upper)) return where;
        return $"{where}, marked half {(lower == mark ? "DOWN" : upper == mark ? "UP" : "-")}";
    }

    private static string Line(Case c) =>
        $"{c.piece}, {c.pose}: laid {c.laid}; closing with the marked end {c.atClose}; " +
        $"pickup {c.pickEnded}/{c.pickWhy} in {c.pickSeconds:F1} s; marked end in the floor intake {c.inGround}, " +
        $"in the scoring intake {c.inScoring}, at let-go {c.atLetGo}; score {c.scoreEnded}/{c.scoreWhy} in {c.scoreSeconds:F1} s; " +
        $"on the goal {(c.seated ? "yes" : "no")}, halves {c.landed}, marked half {c.markedLanded}; " +
        $"the goal then shows red {c.redPoints}, blue {c.bluePoints}, yellow halves {c.yellowHalves}";

    // One case: lay the piece, fetch it, score it, read the goal.
    private static IEnumerable Try(Case c, Rigidbody piece, Look mark, Pose pose, Vector2 spot, GoalStack goal)
    {
        Doing = $"{c.piece}, {c.pose}";
        foreach (object _ in Clear()) yield return null;
        Lay(piece, mark, spot, pose, Flat(WheelMiddle(ai)));
        foreach (object _ in Hold(Settle)) yield return null;
        float tilt = GoalStack.TiltFrom(piece, Vector3.up);
        c.laid = tilt < Standing ? $"standing (tilt {tilt:F0}), marked half {(MarkedEnd(piece, mark).y > 0f ? "up" : "down")}"
                                 : $"lying (tilt {tilt:F0})";

        // Fetch.
        float started = Time.time;
        picker.PickUp(piece);
        bool closing = false;
        while ((picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) && Time.time - started < FetchSeconds)
        {
            if (!closing && picker.State == AiPickup.PickupState.Closing)
            {
                closing = true;
                c.atClose = FromRobot(MarkedEnd(piece, mark));
            }
            if (c.inGround.Length == 0 && IntakePull.CarrierOf(piece) == ground) c.inGround = FromRobot(MarkedEnd(piece, mark));
            yield return null;
        }
        if (picker.State == AiPickup.PickupState.Approaching || picker.State == AiPickup.PickupState.Closing) picker.Cancel();
        c.pickEnded = picker.State;
        c.pickWhy = picker.Why;
        c.pickSeconds = Time.time - started;
        foreach (object _ in Hold(0.5f)) yield return null;
        c.got = IntakePull.CarrierOf(piece) == ground;
        if (c.inGround.Length == 0 && c.got) c.inGround = FromRobot(MarkedEnd(piece, mark));
        if (!c.got) yield break;

        // Score.
        started = Time.time;
        scorer.ScoreOn(goal);
        Vector3 lastEnd = Vector3.zero;
        bool carried = true;
        while (scorer.Busy && Time.time - started < ScoreSeconds)
        {
            IntakePull carrier = IntakePull.CarrierOf(piece);
            if (c.inScoring.Length == 0 && carrier == scoring) c.inScoring = FromRobot(MarkedEnd(piece, mark));
            if (carrier != null) lastEnd = MarkedEnd(piece, mark);
            else if (carried && c.inScoring.Length > 0) { carried = false; c.atLetGo = FromRobot(lastEnd); }
            yield return null;
        }
        if (scorer.Busy) scorer.Cancel();
        c.scoreEnded = scorer.State;
        c.scoreWhy = scorer.Why;
        c.scoreSeconds = Time.time - started;
        foreach (object _ in Hold(1f)) yield return null;

        c.seated = goal.IsSeated(piece);
        if (PieceHalves.TryRead(piece, goal.stackAnchor.up, out Look lower, out Look upper))
        {
            c.landed = $"{lower} down, {upper} up";
            c.markedLanded = lower == mark ? "DOWN" : upper == mark ? "UP" : "-";
        }
        var stack = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, stack);
        MatchRules.GoalScore s = MatchRules.ScoreGoal(stack, Alliance.None);
        c.redPoints = s.Red;
        c.bluePoints = s.Blue;
        c.yellowHalves = s.YellowHalves;
    }

    // Both intakes run backwards until neither holds anything, the way a player empties the robot.
    private static IEnumerable Clear()
    {
        if (ground.HeldCount == 0 && scoring.HeldCount == 0) yield break;
        Doing = "emptying the robot";
        ground.intakeMotor.SetInput(-1f * Mathf.Sign(GrabInput(ground)));
        scoring.intakeMotor.SetInput(-1f * Mathf.Sign(GrabInput(scoring)));
        float until = Time.time + 3f;
        while ((ground.HeldCount > 0 || scoring.HeldCount > 0) && Time.time < until) yield return null;
        foreach (object _ in Hold(0.5f)) yield return null;
        ground.intakeMotor.SetInput(0f);
        scoring.intakeMotor.SetInput(0f);
        foreach (object _ in Hold(1f)) yield return null;
    }

    // The motor input that runs an intake inwards.
    private static float GrabInput(IntakePull intake) => intake.reverseDirection ? -1f : 1f;

    // Lays `piece` at `spot` as `pose` says, its lowest point a touch off the floor, at rest.
    private static void Lay(Rigidbody piece, Look mark, Vector2 spot, Pose pose, Vector2 robotAt)
    {
        Quaternion markedUp = Quaternion.FromToRotation(MarkedEnd(piece, mark), Vector3.up) * piece.rotation;
        Quaternion rotation;
        if (!pose.lying)
            rotation = pose.markedUp ? markedUp : Quaternion.AngleAxis(180f, Vector3.right) * markedUp;
        else
        {
            Vector2 toRobot = (robotAt - spot).normalized;
            Vector2 d = (Vector2)(Quaternion.Euler(0f, 0f, pose.yaw) * toRobot);
            rotation = Quaternion.FromToRotation(Vector3.up, new Vector3(d.x, 0f, d.y)) * markedUp;
        }
        OnFloor(piece, spot, rotation);
    }

    // Puts `piece` at `spot` turned to `rotation`, its lowest point a touch off the floor, at rest.
    private static void OnFloor(Rigidbody piece, Vector2 spot, Quaternion rotation)
    {
        PutAtRest(piece, spot, floor + 5f, rotation);
        float above = SolidBounds(piece.gameObject).min.y - (floor + 0.02f);
        PutAtRest(piece, spot, piece.worldCenterOfMass.y - above, rotation);
    }

    // The marked half's direction from the other half, in the world.
    private static Vector3 MarkedEnd(Rigidbody piece, Look mark)
    {
        Vector3 marked = Vector3.zero, other = Vector3.zero;
        foreach (MeshRenderer r in piece.GetComponentsInChildren<MeshRenderer>())
        {
            Look look = PieceHalves.Classify(r.sharedMaterial);
            if (look == Look.Unknown) continue;
            if (look == mark) marked = r.bounds.center;
            else other = r.bounds.center;
        }
        return (marked - other).normalized;
    }

    // A world direction in the robot's terms: up/down if it is mostly vertical, else ahead/behind/left/right.
    private static string FromRobot(Vector3 d)
    {
        Vector3 f = ai.DriveForwardWorld;
        f.y = 0f;
        f.Normalize();
        Vector3 right = new Vector3(f.z, 0f, -f.x);
        float up = d.y, ahead = Vector3.Dot(d, f), side = Vector3.Dot(d, right);
        string word = Mathf.Abs(up) >= Mathf.Max(Mathf.Abs(ahead), Mathf.Abs(side)) ? (up > 0f ? "up" : "down")
                    : Mathf.Abs(ahead) >= Mathf.Abs(side) ? (ahead > 0f ? "ahead" : "behind (at the robot)")
                    : (side > 0f ? "right" : "left");
        return $"{word} ({up:+0.0;-0.0} up, {ahead:+0.0;-0.0} ahead, {side:+0.0;-0.0} right)";
    }

    // Spots on open floor round `from`, nearest first: nothing but floor within 1.8 units.
    private static List<Vector2> OpenSpots(Vector2 from, Vector2 facing)
    {
        var spots = new List<Vector2>();
        foreach (float range in new[] { 6f, 8f, 10f })
            for (int i = 0; i < 8; i++)
            {
                Vector2 d = (Vector2)(Quaternion.Euler(0f, 0f, i * 45f) * facing);
                Vector2 s = from + d * range;
                bool clear = Physics.OverlapSphere(new Vector3(s.x, floor + 1.5f, s.y), 1.8f, ~0, QueryTriggerInteraction.Ignore)
                    .All(k => k.bounds.max.y < floor + 0.05f);
                if (clear && spots.All(o => (o - s).magnitude > 4f)) spots.Add(s);
            }
        return spots;
    }

    // Stands `piece` in the next place up on `goal`, upright and at rest (as AiScoreSessionValidation does).
    private static bool PutOn(GoalStack goal, Rigidbody piece)
    {
        if (!goal.TryGetSeat(piece, out Vector3 seat)) return false;
        Vector3 local = PieceGeometry.MeasureUpAxis(piece);
        Quaternion upright = local == Vector3.zero ? piece.rotation
            : Quaternion.FromToRotation(piece.rotation * local, goal.stackAnchor.up) * piece.rotation;
        PutAtRest(piece, Flat(seat), seat.y + 0.03f, upright);
        return true;
    }
}
