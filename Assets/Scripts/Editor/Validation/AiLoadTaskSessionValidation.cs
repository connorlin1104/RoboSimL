using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static HeadlessPlaySession;
using static PlayRobot;
using static MatchRules;
using Object = UnityEngine.Object;

// A REAL Play session, headless: the test AI robot takes match loads from the lite field's red loader
// to the goals, on its own, and slice 3e of Docs/Autonomous-Opponents.md is checked on what the loader,
// the field and the scoreboard say.
//
// AiLoadTaskValidation checks the arithmetic in edit mode. This is the half that cannot be argued: a
// real v3 parking under the real loader, the load dropped into it, and carried to a goal.
//
//   - THE FIELD. It plays for red (the lite field's one loader is red). The test drops a red and yellow
//     pin into the red goal first, so every goal is topped by a pin, and no load it may choose is a pin
//     alone into the empty pocket (which falls back out 3 times in 11; AiLoadTask's header).
//   - LOADS until two have scored, at most four: some fall off, as measured (a stack's pin, 3 in 30).
//     Every load, scored or not:
//       - it chose one of its candidate loads for a goal it may score on, worth something;
//       - the loader's gate rose for it and the loader saw a robot on its tape, though the AI robot is
//         not tagged as the player's; the player's Match Load button was never offered all session;
//       - the loader dropped exactly the load it chose: the pieces, each the way up, in the order;
//       - its floor intake caught the whole load: those very pieces, and nothing else;
//       - what it held in its scoring intake, read the way it lands, is what Lands predicted;
//       - what it reckoned the load worth is the scoreboard's own sums for that.
//     Every load AiScore says it scored: the goal now holds what it held before plus that landing, in
//     that order and each the way up, and the scoreboard counts the halves that makes there. Every load
//     it says fell off: the goal does NOT hold that, and it left that goal alone.
//   - A LOAD THAT CANNOT STAY. As the next load is lowered, the test takes the goal's top piece away, so
//     what lands meets a cup or the empty pocket: AiScore says it did not stay, and the task leaves that
//     goal alone and does not choose it again. (Without this the miss path is only seen by chance.)
//   - NO LOADER OF OURS. Switched to blue (the lite field has no blue loader) and begun afresh: it says
//     so and does not move. (Its CONTROL is the first part: as red, it went.)
//
// HOW IT RUNS. In batch mode, WITHOUT -quit (see HeadlessPlaySession):
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiLoadTaskSessionValidation.RunBatch
//         [-aiPlayOut <file>]     every claim, one per line, and the task's own log as notes
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor).
//
// Sets the selected robot for the session and puts it back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class AiLoadTaskSessionValidation
{
    private const string Name = "AiLoadTaskSessionValidation";
    private const float LoadLimit = 120f;   // game time each load is given, from the choice to the score
    private const int Scores = 2;           // loads it must score...
    private const int MostLoads = 4;        // ...in at most this many
    private const float GateUp = 2.5f;      // units the gate must have risen (it rises 2.8)
    private const float Afterwards = 3f;    // seconds watched for not moving

    static AiLoadTaskSessionValidation() => Register(Name, Session, Restore, 1800);

    public static void RunBatch()
    {
        AiRobotSpawner spawner = StartAiSession(Name);
        var so = new SerializedObject(spawner);
        so.FindProperty("playOnItsOwn").boolValue = false;
        so.FindProperty("setToggles").boolValue = false;
        so.FindProperty("loadMatchLoads").boolValue = true;
        so.FindProperty("alliance").enumValueIndex = (int)Alliance.Red;
        so.ApplyModifiedPropertiesWithoutUndo();
        Begin(Name);
    }

    private static void Restore() => RestoreSelectedModel(Name);

    private const FieldColour Y = FieldColour.Yellow, R = FieldColour.Red;

    // One load, as watched every physics step.
    private class Take
    {
        public MatchLoadKind Kind;
        public GoalStack Chosen;
        public float GateRise;
        public bool Dropped;
        public bool AnyOnTape;
        public readonly List<StackPiece> InLoader = new List<StackPiece>();   // bottom first, read along up
        public string DroppedNames = "";
        public float DroppedAt = float.NaN;
        public readonly List<Rigidbody> Fresh = new List<Rigidbody>();
        public int Caught = -1;         // of the pieces dropped, how many the floor intake held when it stopped
        public int Held = -1;           // ...and how many pieces it held in all
        public float CaughtIn = float.NaN;
        public bool Scoring;
        public GoalStack Goal;
        public Alliance Owner;
        public readonly List<StackPiece> Before = new List<StackPiece>();
    }

    private static AiLoadTask task;
    private static int noted;

    private static void NoteLog()
    {
        IReadOnlyList<string> log = task.Log;
        for (; noted < log.Count; noted++) Note("task: " + log[noted]);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "starting";
        foreach (object _ in Hold(0.3f)) yield return null;

        Doing = "the field";
        RobotMotorController[] robots = Object.FindObjectsByType<RobotMotorController>(FindObjectsInactive.Exclude);
        RobotMotorController ai = robots.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        GameObject robot = ai != null ? ai.GetComponentInParent<AiRobot>().gameObject : null;
        AiDriver driver = robot != null ? robot.GetComponent<AiDriver>() : null;
        task = robot != null ? robot.GetComponent<AiLoadTask>() : null;
        IntakePull floorIntake = robot != null ? AiPickup.FloorIntake(robot) : null;
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude);
        GoalStack[] goals = Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude);
        GoalStack redGoal = goals.FirstOrDefault(g => g.name == "GoalRedSouth");
        Claim(robots.Length == 2 && driver != null && task != null && floorIntake != null && board != null && loaders.Length == 1 &&
              loaders[0].Alliance == Alliance.Red && redGoal != null && RobotAlliance.Of(ai) == Alliance.Red,
            $"two robots are on the field, an AI one playing for red with a match-load task, the match is scored, there is one loader, " +
            $"red, and a red goal ({robots.Length} robots, {loaders.Length} loaders{(loaders.Length > 0 ? ", " + loaders[0].Alliance : "")}; " +
            $"the AI plays for {(ai != null ? RobotAlliance.Of(ai).ToString() : "-")})");
        if (task == null || floorIntake == null || board == null || loaders.Length != 1 || redGoal == null || !FieldLayout.TryBuild(out FieldLayout layout))
            yield break;
        MatchLoaderController loader = loaders[0];
        var gate = new SerializedObject(loader).FindProperty("movingAssembly").objectReferenceValue as Transform;
        Claim(gate != null, "the loader has a gate");
        if (gate == null) yield break;
        float gateDown = gate.position.y;

        // --- A pin on the red goal ------------------------------------------------------------------
        // A red and yellow pin, the kind the red loader drops. Dropped in by the test, a field pin rests
        // 0.88 to 0.93 up rather than the 0.85 the field's own pins and every pin AiScore drops in rest at:
        // noted, not claimed (loads stayed on it as often as anywhere, 12-10).
        Doing = "a pin on the red goal";
        task.Stop();
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
            .Where(p => GamePiece.IsPiece(p.gameObject) && p.name.StartsWith("PinRedYellow", StringComparison.Ordinal) &&
                        IntakePull.CarrierOf(p) == null && !goals.Any(g => g.IsSeated(p)))
            .OrderBy(p => Planar(p.worldCenterOfMass, FieldLayout.PositionOf(redGoal))).FirstOrDefault();
        bool put = pin != null && DropIn(redGoal, pin);
        foreach (object _ in Hold(2f)) yield return null;
        float rests = pin != null ? Vector3.Dot(pin.worldCenterOfMass - redGoal.stackAnchor.position, redGoal.stackAnchor.up) : float.NaN;
        Claim(put && redGoal.SeatedCount == 1 && goals.All(g => g.SeatedCount >= 1),
            $"the test drops a red and yellow pin ({(pin != null ? pin.name : "none")}) into the red goal, so every goal is topped by a pin " +
            $"({string.Join("; ", goals.Select(g => g.name + ": " + g.DescribeStack()))})");
        Note($"the test's pin rests {rests:F2} up in the red goal");
        if (redGoal.SeatedCount != 1) yield break;

        // --- Watched every step ---------------------------------------------------------------------
        var takes = new List<Take>();
        Take t = null;
        var known = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).Where(p => GamePiece.IsPiece(p.gameObject)));
        bool buttonOffered = false, playerOnTape = false;
        AiLoadTask.TaskState last = AiLoadTask.TaskState.Off;
        AiScore scorer = robot.GetComponent<AiScore>();
        bool pullTop = false;
        string pulled = null;
        var seatedNow = new List<Rigidbody>();
        EachStep(() =>
        {
            AiLoadTask.TaskState now = task.State;
            // A load that cannot stay: as the load is lowered, the goal's top piece goes.
            if (pullTop && pulled == null && now == AiLoadTask.TaskState.Scoring && scorer.State == AiScore.ScoreState.Lowering && task.Goal != null)
            {
                task.Goal.SeatedPieces(seatedNow);
                if (seatedNow.Count > 0)
                {
                    Rigidbody top = seatedNow[seatedNow.Count - 1];
                    pulled = $"{top.name} off {task.Goal.name}";
                    top.gameObject.SetActive(false);
                    Object.Destroy(top.gameObject);
                }
            }
            if (loader.CanManualSpawn) buttonOffered = true;
            if (loader.RobotOnTape) playerOnTape = true;
            if (now == AiLoadTask.TaskState.Parking && last != now)
            {
                t = new Take { Kind = task.Kind, Chosen = task.Goal };
                takes.Add(t);
            }
            if (t != null && (now == AiLoadTask.TaskState.Parking || now == AiLoadTask.TaskState.Loading))
                t.GateRise = Mathf.Max(t.GateRise, gate.position.y - gateDown);
            if (t != null && now == AiLoadTask.TaskState.Loading && !t.Dropped)
            {
                List<Rigidbody> fresh = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
                    .Where(p => GamePiece.IsPiece(p.gameObject) && !known.Contains(p)).ToList();
                if (fresh.Count > 0)
                {
                    t.Dropped = true;
                    t.DroppedAt = Time.time;
                    t.AnyOnTape = loader.AnyRobotOnTape;
                    fresh.Sort((a, b) => a.worldCenterOfMass.y.CompareTo(b.worldCenterOfMass.y));
                    foreach (Rigidbody p in fresh)
                    {
                        known.Add(p);
                        if (PieceHalves.TryStackPiece(p, Vector3.up, out StackPiece read)) t.InLoader.Add(read);
                    }
                    t.DroppedNames = string.Join(", ", fresh.Select(p => p.name.Split(' ')[0]));
                    t.Fresh.AddRange(fresh);
                }
            }
            if (t != null && last == AiLoadTask.TaskState.Loading && now != AiLoadTask.TaskState.Loading)
            {
                t.Caught = t.Fresh.Count(p => p != null && IntakePull.CarrierOf(p) == floorIntake);
                t.Held = floorIntake.HeldCount;
                t.CaughtIn = Time.time - t.DroppedAt;
            }
            if (t != null && now == AiLoadTask.TaskState.Scoring && last != now && task.Goal != null)
            {
                t.Scoring = true;
                t.Goal = task.Goal;
                t.Owner = layout.YellowOwner(task.Goal);
                PieceHalves.ReadGoal(task.Goal, t.Before);
            }
            last = now;
        });

        task.Begin();
        int scored = 0, n0 = 0;
        for (int n = 0; scored < Scores && n < MostLoads; n++, n0 = n)
        {
            Doing = $"load {n + 1}";
            float started = Time.time;
            while (task.Loads.Count <= n && Time.time - started < LoadLimit) { NoteLog(); yield return null; }
            foreach (object _ in Hold(0.5f)) yield return null;
            NoteLog();
            if (task.Loads.Count <= n || takes.Count == 0)
            {
                Claim(false, $"load {n + 1}: it took a load to a goal within {LoadLimit} s ({task.Loads.Count} taken, {takes.Count} parked; {task.State})");
                yield break;
            }
            AiLoadTask.Record record = task.Loads[n];
            t = takes[takes.Count - 1];
            CheckTake(n + 1, t, record, board);
            if (record.Scored) scored++;
        }
        Claim(scored == Scores, $"it scored {Scores} loads in {n0} ({n0 - scored} fell off, as AiScore found)");

        Claim(!buttonOffered && !playerOnTape,
            $"all that time the player's Match Load button was never offered, nor the player's robot seen on the tape " +
            $"(offered {buttonOffered}, player on the tape {playerOnTape})");

        // --- A load that cannot stay ----------------------------------------------------------------
        // The goal's top piece taken away as the load is lowered onto it: what lands meets a cup or the
        // empty pocket, which nothing it may choose goes on. AiScore must say so, and the task leave that
        // goal alone and not go back to it.
        Doing = "a load that cannot stay";
        int had = task.Loads.Count;
        pullTop = true;
        float since = Time.time;
        while (task.Loads.Count <= had && Time.time - since < LoadLimit) { NoteLog(); yield return null; }
        foreach (object _ in Hold(0.5f)) yield return null;
        NoteLog();
        if (task.Loads.Count <= had || pulled == null)
        {
            Claim(false, $"the test takes the goal's top piece away as the next load is lowered ({(pulled ?? "nothing taken")}; " +
                         $"{task.Loads.Count - had} more loads; {task.State})");
            yield break;
        }
        AiLoadTask.Record missed = task.Loads[had];
        Note($"the test took {pulled} as the load was lowered");
        CheckTake(had + 1, takes[takes.Count - 1], missed, board);
        List<string> lines = task.Log.ToList();
        int missAt = lines.FindLastIndex(l => l.Contains("did not score"));
        List<string> chosenSince = missAt >= 0 ? lines.Skip(missAt + 1).Where(l => l.Contains(" chose ")).ToList() : new List<string>();
        bool wentBack = missed.Goal != null && chosenSince.Any(l => l.Contains("for " + missed.Goal.name + ":"));
        string next = chosenSince.FirstOrDefault() ?? (missAt >= 0 && missAt + 1 < lines.Count ? lines[missAt + 1] : "(nothing said)");
        Claim(!missed.Scored && missed.Goal != null && task.IsLeftAlone(missed.Goal) && !wentBack,
            $"with the goal's top piece taken away, the load did not stay: AiScore said so, and the task left that goal alone and did not " +
            $"choose it again (scored {missed.Scored}; left alone {missed.Goal != null && task.IsLeftAlone(missed.Goal)}; next: '{next}')");

        // --- No loader of ours ----------------------------------------------------------------------
        Doing = "no loader of ours";
        StopEachStep();
        task.Stop();
        foreach (object _ in Hold(1.5f)) yield return null;
        RobotAlliance.Set(robot, Alliance.Blue);
        Vector2 was = driver.Position;
        task.Begin();
        foreach (object _ in Hold(Afterwards)) yield return null;
        NoteLog();
        float moved = (driver.Position - was).magnitude;
        string said = task.Log.Count > 0 ? task.Log[task.Log.Count - 1] : "";
        Claim(RobotAlliance.Of(ai) == Alliance.Blue && task.State == AiLoadTask.TaskState.Waiting && moved < Still * 3f &&
              said.Contains("there is no Blue loader"),
            $"switched to blue, with no blue loader on the field, it says so and does not go ({RobotAlliance.Of(ai)}; {task.State}, " +
            $"moved {moved:F2}; last said '{said}')");
    }

    private static void CheckTake(int n, Take t, AiLoadTask.Record record, MatchScoreboard board)
    {
        Note($"load {n}: '{t.Kind}' for {(record.Goal != null ? record.Goal.name : "-")}, {(record.Scored ? "scored" : "fell off")}");
        string kind = t.Kind.ToString();
        bool candidate = AiLoadTask.Candidates.Any(k => SameKind(k, t.Kind));
        bool allowed = t.Chosen != null && AiGoalValue.MayScoreOn(t.Chosen.name, Alliance.Red);
        Claim(candidate && allowed && record.Planned > 0 && !record.Leftover,
            $"load {n}: it chose '{kind}', one of its candidates, for {(t.Chosen != null ? t.Chosen.name : "no goal")}, a goal it may score on, " +
            $"worth {record.Planned}");

        Claim(t.GateRise >= GateUp && t.AnyOnTape,
            $"load {n}: the loader's gate rose for it and the loader saw a robot on its tape, though the AI robot is not the player's " +
            $"(rose {t.GateRise:F2}; on the tape {t.AnyOnTape})");

        List<StackPiece> expected = InLoader(t.Kind);
        Claim(t.Dropped && Same(t.InLoader, expected),
            $"load {n}: the loader dropped exactly the load it chose, bottom first: {AiLoadTask.Describe(expected)} " +
            $"(dropped {t.DroppedNames}: {AiLoadTask.Describe(t.InLoader)})");

        int pieces = expected.Count;
        Claim(t.Caught == pieces && t.Held == pieces,
            $"load {n}: its floor intake caught the whole load, those very pieces and nothing else ({t.Caught} of the {pieces} dropped, " +
            $"{t.Held} held in all, {t.CaughtIn:F2} s after the drop)");

        var lands = new List<StackPiece>();
        AiLoadTask.Lands(t.Kind, R, lands);
        string predicted = AiLoadTask.Describe(lands);
        Claim(record.Landing == predicted,
            $"load {n}: what it held, read the way it lands, is what it predicted: {predicted} (held {record.Landing})");

        var after = new List<StackPiece>();
        if (t.Goal != null) PieceHalves.ReadGoal(t.Goal, after);
        var sum = new List<StackPiece>(t.Before);
        sum.AddRange(lands);
        board.Look();
        MatchScoreboard.GoalEntry entry = board.Goals.FirstOrDefault(e => e.Goal == t.Goal);
        GoalScore want = ScoreGoal(sum, t.Owner);
        string goalName = t.Goal != null ? t.Goal.name : "the goal";
        if (record.Scored)
            Claim(t.Scoring && t.Goal == record.Goal && Same(after, sum) &&
                  entry.Score.RedHalves == want.RedHalves && entry.Score.BlueHalves == want.BlueHalves && entry.Score.YellowHalves == want.YellowHalves,
                $"load {n}: it scored, and {goalName} now holds what it held plus that landing " +
                $"({AiLoadTask.Describe(t.Before)} + {predicted}; holds {AiLoadTask.Describe(after)}), and the scoreboard counts the halves that makes " +
                $"(red {entry.Score.RedHalves}/{want.RedHalves}, blue {entry.Score.BlueHalves}/{want.BlueHalves}, yellow {entry.Score.YellowHalves}/{want.YellowHalves})");
        else
            Claim(t.Scoring && t.Goal == record.Goal && !Same(after, sum) && task.IsLeftAlone(record.Goal),
                $"load {n}: it fell off, as AiScore says: {goalName} does not hold what it held plus that landing " +
                $"({AiLoadTask.Describe(t.Before)} + {predicted}; holds {AiLoadTask.Describe(after)}), and it left that goal alone " +
                $"({(record.Goal != null && task.IsLeftAlone(record.Goal) ? "left alone" : "NOT left alone")})");

        int sums = AiGoalValue.OfAdding(t.Before, lands, t.Owner, Alliance.Red).Net;
        Claim(record.Planned == sums && sums == (want.Red - ScoreGoal(t.Before, t.Owner).Red) - (want.Blue - ScoreGoal(t.Before, t.Owner).Blue),
            $"load {n}: what it reckoned the load worth is the scoreboard's own sums for it, red's gain and blue's loss ({record.Planned} vs {sums}; " +
            $"yellow {t.Owner}'s)");
    }

    // Each piece of `kind` from a red loader, as it stands in the loader, bottom first. Worked out here
    // from MatchLoadKind's own words, not from AiLoadTask.
    private static List<StackPiece> InLoader(MatchLoadKind kind)
    {
        StackPiece pin = kind.ColourUp ? StackPiece.Pin(Y, R) : StackPiece.Pin(R, Y);
        StackPiece cup = StackPiece.Cup(opaqueBelow: !kind.GreyUp);
        if (kind.Pieces == MatchLoadPieces.Pin) return new List<StackPiece> { pin };
        if (kind.Pieces == MatchLoadPieces.Cup) return new List<StackPiece> { cup };
        return kind.PinBottom ? new List<StackPiece> { pin, cup } : new List<StackPiece> { cup, pin };
    }

    private static bool SameKind(MatchLoadKind a, MatchLoadKind b)
        => a.Pieces == b.Pieces && a.ColourUp == b.ColourUp && a.GreyUp == b.GreyUp && a.PinBottom == b.PinBottom;

    private static bool Same(IReadOnlyList<StackPiece> a, IReadOnlyList<StackPiece> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].IsPin != b[i].IsPin) return false;
            if (a[i].IsPin ? a[i].Lower != b[i].Lower || a[i].Upper != b[i].Upper : a[i].OpaqueBelow != b[i].OpaqueBelow) return false;
        }
        return true;
    }

    // Drops `piece` upright into the next place up on `goal` from DropFrom above it, to find its place
    // as a scored pin does. False if it does not go there.
    private const float DropFrom = 0.5f;
    private static bool DropIn(GoalStack goal, Rigidbody piece)
    {
        if (!goal.TryGetSeat(piece, out Vector3 seat)) return false;
        Vector3 local = PieceGeometry.MeasureUpAxis(piece);
        Quaternion upright = local == Vector3.zero ? piece.rotation
            : Quaternion.FromToRotation(piece.rotation * local, goal.stackAnchor.up) * piece.rotation;
        PutAtRest(piece, Flat(seat), seat.y + DropFrom, upright);
        return true;
    }
}
