using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static AiTwoVsTwoSessionValidation;
using static HeadlessPlaySession;
using Job = AiAssignment.Job;
using Object = UnityEngine.Object;
using Scene = UnityEngine.SceneManagement.Scene;

// The red AI teammate leaves the player's target to them (slice 6b): AiChooser with AiPlayerGuess, headless, on the full field.
//
// RunBatch: each reaction, with the guess SET by the test so what it is sure of is known, blue switched off:
//   - Driving to a goal with a piece, that goal becomes the player's: it leaves at once, keeps the piece, stays off.
//   - Past the drive, at the goal: it finishes the score.
//   - Fetching a piece, or on its way to a Toggle, that becomes the player's: it leaves that, and stays off.
//   - The match load task scoring what it holds: the same as the goal task.
//   - What the player may be after counts for less, by that chance, in every task's price.
//   - `leaveToPlayer` off: it goes on as if alone. A parked player takes nothing off anything.
// RunBatchMatch: a 2v2 with a stand-in for the player, which does goals and Toggles for itself and pays its teammate no
// heed. Its robot has the AI's driver and tasks but no AiRobot, so the teammate takes it for the player.
//   - Whenever the teammate is sure of something, or the player is working a Toggle, and may stop what it is on, it is off that within LeavesWithin seconds.
//   - Never a look at the player in the same drawn frame as an asking.
//   - Notes the seconds the two were on the same target, trips given up, the cost of looking, and the score.
// RunBatchAside: it moves out of the player's way (slice 6c). The test drives the player's robot at it, with the sticks:
//   - From the side, slowly and flat out, waiting about and on a route: not touched, and the player gets through. CONTROL: moveAside off.
//   - Nose to nose, and held against it: it gives way. On a route it still gets there.
//   - Not for a parked player or one driving past, and not in the middle of a score, a pickup or a Toggle strike.
// RunBatchWord: its job in a word on its name plate (slice 6d), with made-up tasks: each word, only on the teammate's plate,
//   "Waiting" only once it lasts, the words fitting the plate. RunBatchMatch reads the plate against the real job at every step.
//   [-aiPlateShot <file>]    RunBatchWord, without -nographics: a picture of the plates
//   [-aiStay]                moveAside off, in RunBatchMatch
//   [-aiAllyOff]             leaveToPlayer off: the teammate as it was before
//   [-aiNudge <seconds>]     blue starts playing this much later: another match
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiAllySessionValidation.RunBatch [-aiPlayOut <file>]
[InitializeOnLoad]
public static class AiAllySessionValidation
{
    private const string Name = "AiAllySessionValidation", MatchName = "AiAllyMatchValidation", AsideName = "AiAllyAsideValidation", WordName = "AiAllyWordValidation";
    private const float PlaySeconds = 60f;
    private const float LeavesWithin = 2.5f;    // seconds: two looks of the block task, and the turns to ask
    private const float StaysOff = 4f;          // seconds it is watched for going back
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    static AiAllySessionValidation()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 2700);
        Register(AsideName, AsideSession, () => RestoreSelectedModel(AsideName), 1200);
        Register(WordName, WordSession, () => RestoreSelectedModel(WordName), 600);
        Register(MatchName, MatchSession, () => RestoreSelectedModel(MatchName), 2700);
    }

    public static void RunBatch() => Start(Name);
    public static void RunBatchMatch() => Start(MatchName);
    public static void RunBatchAside() => Start(AsideName);
    public static void RunBatchWord() => Start(WordName);

    private static void Start(string name)
    {
        RequireBatchMode(name);
        Scene scene = EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        AddTestAiRobot.AddTwoVsTwo(scene, out List<string> problems);
        if (problems.Count > 0) throw new InvalidOperationException("No clear spot: " + string.Join("; ", problems));
        GiveThePlayer(name, AddTestAiRobot.AiPrefabPath);
        Begin(name, preload: true);
    }

    private static AiChooser[] Choosers() => Object.FindObjectsByType<AiChooser>(FindObjectsSortMode.None).OrderBy(c => c.name).ToArray();
    private static RobotAlliance Player() => Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None)
        .FirstOrDefault(r => r.Alliance == Alliance.Red && r.GetComponentInChildren<AiRobot>(true) == null);

    private static T Get<T>(object of, string field) => (T)of.GetType().GetField(field, Hidden).GetValue(of);
    private static void Set(object of, string field, object value) => of.GetType().GetField(field, Hidden).SetValue(of, value);

    // From now on the guess is `job`, sure, and looks no more. Default: after nothing.
    private static void Force(AiPlayerGuess guess, Job job)
    {
        Set(guess, "lookedAt", float.PositiveInfinity);
        Set(guess, "<Job>k__BackingField", job);
        Set(guess, "<Likely>k__BackingField", job);
        Set(guess, "<Toggle>k__BackingField", default(Job));
        List<float> chances = Get<List<float>>(guess, "chances");
        for (int i = 0; i < chances.Count; i++) chances[i] = 0f;
    }

    private static string Names(Job j) => string.Join(" ", new[] { j.Goal, j.Piece, j.Also, j.Toggle, j.Loader, j.Opponent }.OfType<Object>().Where(o => o != null).Select(o => o.name));

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] all = Choosers();
        AiChooser mate = all.FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        RobotAlliance player = Player();
        Claim(all.Length == 3 && mate != null && player != null && FieldLayout.TryBuild(out _), "a red teammate, the player's robot and two blue ones");
        if (mate == null || player == null) yield break;
        FieldLayout.TryBuild(out FieldLayout layout);
        foreach (AiChooser c in all) c.Stop();
        var goalTask = mate.GetComponent<AiGoalTask>();
        var toggleTask = mate.GetComponent<AiToggleTask>();
        var loadTask = mate.GetComponent<AiLoadTask>();
        var scorer = mate.GetComponent<AiScore>();
        var picker = mate.GetComponent<AiPickup>();
        IntakePull[] intakes = mate.GetComponentsInChildren<IntakePull>(true);
        int Held() => intakes.Sum(i => i.HeldCount);
        toggleTask.earlyShare = 1f;     // Toggles worth going for now, not only at the end
        foreach (FieldLayout.Quadrant q in layout.Quadrants.Where(q => q.Toggle != null))    // so its pin is worth something
            foreach (object _ in Turn(q, FieldColour.Red)) yield return null;

        // The teammate playing with only these tasks, the guess its own until Force.
        void Play(params int[] tasks)
        {
            mate.Stop();
            mate.Begin();
            var mine = Get<AiChooser.ITask[]>(mate, "tasks");
            for (int t = 0; t < mine.Length; t++) if (!tasks.Contains(t)) mine[t] = null;
            NotAtAGoal();
        }
        // The player's robot is parked at GoalRedWest where it spawns, one of red's two goals that take a pin at the start:
        // from here on it counts as at none, so there is another goal to go for.
        void NotAtAGoal()
        {
            Set(mate, "playerLookedAt", float.PositiveInfinity);
            Get<HashSet<GoalStack>>(mate, "playersGoals").Clear();
        }
        IEnumerable Until(Func<bool> so, float seconds)
        {
            float from = Time.time;
            while (!so() && Time.time - from < seconds) yield return null;
        }
        // It is on `thing`; that is the player's now. How long until it is off it, and whether it goes back.
        float leftAfter = 0f, from0 = 0f; bool wentBack = false; int leastHeld = 0;
        IEnumerable TakeIt(object thing, Job job)
        {
            Force(mate.Guess, job);
            float from = Time.time;
            leftAfter = float.PositiveInfinity; wentBack = false; leastHeld = Held();
            EachStep(() =>
            {
                bool on = mate.Job.Uses(thing);
                if (!on && float.IsInfinity(leftAfter)) leftAfter = Time.time - from;
                if (on && !float.IsInfinity(leftAfter)) wentBack = true;
                if (scorer.State != AiScore.ScoreState.Dropping && scorer.State != AiScore.ScoreState.Leaving) leastHeld = Mathf.Min(leastHeld, Held());
            });
            while (Time.time - from < LeavesWithin + 1f && float.IsInfinity(leftAfter)) yield return null;
            foreach (object _ in Hold(StaysOff)) yield return null;
            StopEachStep();
        }

        // --- Its goal, with a pin in its hands ---
        Doing = "its goal becomes the player's";
        Play(0);
        foreach (object _ in Until(() => mate.Guess != null && mate.Guess.Looks > 0, 5f)) yield return null;
        Claim(mate.Guess != null && mate.Guess.Robot == player && mate.Guess.Looks > 0, $"the teammate watches the player's robot ({mate.Guess?.Looks ?? 0} looks)");
        if (mate.Guess == null) yield break;
        Force(mate.Guess, default);
        bool Driving() => goalTask.State == AiGoalTask.TaskState.Scoring && scorer.State == AiScore.ScoreState.Approaching;
        foreach (object _ in Until(Driving, 20f)) yield return null;
        foreach (object _ in Hold(0.3f)) yield return null;     // past choosing the goal again off the pin in its intake
        GoalStack goal = goalTask.Goal;
        bool was = Driving();
        int before = Held();
        foreach (object _ in TakeIt(goal, new Job { Goal = goal })) yield return null;
        Claim(was && leftAfter <= 0.1f && !wentBack && leastHeld == before,
            $"driving to {goal?.name} with a pin, it becomes the player's: it leaves after {leftAfter:F2} s{(wentBack ? ", and WENT BACK" : " and stays off")}, still holding {leastHeld} of {before}; " +
            $"then on [{Names(mate.Job)}], {goalTask.State}");
        Claim(goalTask.Log.Any(l => l.Contains("is the player's: leaving it")) && mate.Job.Goal is GoalStack other && other != goal, "it says why, and is on another goal");

        // --- Off: the same, and it carries on ---
        Doing = "leaveToPlayer off";
        goalTask.Stop();
        Play(0);
        mate.leaveToPlayer = false;
        foreach (object _ in Until(Driving, 20f)) yield return null;
        GoalStack kept = goalTask.Goal;
        was = Driving();
        mate.leaveToPlayer = true;
        foreach (object _ in Until(() => mate.Guess != null, 5f)) yield return null;    // it looks for the player once a second
        Force(mate.Guess, default);
        mate.leaveToPlayer = false;
        Force(mate.Guess, new Job { Goal = kept });
        float left = 0f;
        EachStep(() => { if (!mate.Job.Uses(kept)) left = 1f; });
        foreach (object _ in Hold(1f)) yield return null;
        StopEachStep();
        Claim(was && left == 0f, $"leaveToPlayer off: it goes on to {kept?.name} all the same");
        mate.leaveToPlayer = true;
        Force(mate.Guess, default);

        // --- At the goal already: it finishes ---
        Doing = "past the drive";
        // The score above goes on: it is let finish.
        foreach (object _ in Until(() => scorer.State == AiScore.ScoreState.LiningUp || scorer.State == AiScore.ScoreState.Raising, 25f)) yield return null;
        AiScore.ScoreState at = scorer.State;
        GoalStack end = goalTask.Goal;
        int scores = goalTask.Scores;
        Force(mate.Guess, new Job { Goal = end });
        foreach (object _ in Until(() => goalTask.Scores > scores || goalTask.State != AiGoalTask.TaskState.Scoring, 25f)) yield return null;
        Claim((at == AiScore.ScoreState.LiningUp || at == AiScore.ScoreState.Raising) && goalTask.Scores == scores + 1 && goalTask.Scored[^1].Goal == end,
            $"already {at} at {end?.name} when that becomes the player's: it finishes the score ({goalTask.Scores - scores} scored, on {(goalTask.Scores > scores ? goalTask.Scored[^1].Goal.name : "nothing")})");
        Force(mate.Guess, default);

        // --- A piece it is fetching ---
        Doing = "its piece becomes the player's";
        foreach (object _ in Until(() => goalTask.State == AiGoalTask.TaskState.Fetching && picker.State == AiPickup.PickupState.Approaching, 25f)) yield return null;
        was = goalTask.State == AiGoalTask.TaskState.Fetching && picker.State == AiPickup.PickupState.Approaching;
        Rigidbody piece = goalTask.Piece;
        foreach (object _ in TakeIt(piece, new Job { Piece = piece, Also = goalTask.Job.Also })) yield return null;
        Claim(was && leftAfter <= LeavesWithin && !wentBack,
            $"on its way to {piece?.name}, that becomes the player's: it leaves after {leftAfter:F2} s (at most {LeavesWithin}){(wentBack ? ", and WENT BACK" : " and stays off")}; then on [{Names(mate.Job)}]");

        // --- A Toggle ---
        Doing = "its Toggle becomes the player's";
        Force(mate.Guess, default);
        foreach (object _ in Until(() => !scorer.Busy && goalTask.MayStop, 20f)) yield return null;
        mate.Stop();
        foreach (FieldLayout.Quadrant q in layout.Quadrants.Where(q => q.Toggle != null).Take(2))
            foreach (object _ in Turn(q, FieldColour.Blue)) yield return null;
        Play(1);
        foreach (object _ in Until(() => mate.Guess != null, 5f)) yield return null;
        Force(mate.Guess, default);
        foreach (object _ in Until(() => toggleTask.State == AiToggleTask.TaskState.Going, 15f)) yield return null;
        was = toggleTask.State == AiToggleTask.TaskState.Going;
        var toggle = toggleTask.Toggle;
        foreach (object _ in TakeIt(toggle, new Job { Toggle = toggle })) yield return null;
        Claim(was && leftAfter <= LeavesWithin && !wentBack,
            $"on its way to {toggle?.name}, that becomes the player's: it leaves after {leftAfter:F2} s (at most {LeavesWithin}){(wentBack ? ", and WENT BACK" : " and stays off")}; then on [{Names(mate.Job)}]");

        // --- The Toggle it is on now: the player is at it, working it ---
        Doing = "the player works its Toggle";
        Force(mate.Guess, default);
        foreach (object _ in Until(() => toggleTask.State == AiToggleTask.TaskState.Going, 15f)) yield return null;
        was = toggleTask.State == AiToggleTask.TaskState.Going;
        toggle = toggleTask.Toggle;
        bool free = !mate.Taken(toggle);
        Set(mate.Guess, "<Toggle>k__BackingField", new Job { Toggle = toggle });
        from0 = Time.time;
        foreach (object _ in Until(() => !mate.Job.Uses(toggle), LeavesWithin + 1f)) yield return null;
        Claim(was && free && mate.Taken(toggle) && Time.time - from0 <= LeavesWithin,
            $"on its way to {toggle?.name}, the player there working it: it leaves after {Time.time - from0:F2} s; then on [{Names(mate.Job)}]");

        // --- What the player may be after counts for less ---
        Doing = "the player may be after it";
        Force(mate.Guess, default);
        foreach (object _ in Until(() => toggleTask.MayStop, 20f)) yield return null;
        mate.Stop();
        Quiet(mate);
        Set(mate, "guess", new AiPlayerGuess(player, mate.GetComponent<AiDriver>().FieldGrid(), layout));
        AiPlayerGuess guess = mate.Guess;
        guess.Look(Time.time);
        Force(guess, default);
        // Each way a task lists, its rate with no chance, and with 0.4 for one thing it uses.
        string wrong = "";
        int looked = 0;
        const float Maybe = 0.4f;
        void Discount(AiChooser.ITask task, string what, Func<Job, object> thingOf)
        {
            Force(guess, default);
            task.Price();
            var plain = task.Ways.ToDictionary(w => w.What, w => w.Rate);
            object thing = task.Ways.Select(w => thingOf(w.Job)).FirstOrDefault(t => t != null && guess.Things.Any(s => s.Job.Uses(t)));
            if (thing == null) { wrong += $"no {what} on offer; "; return; }
            int i = Enumerable.Range(0, guess.Things.Count).First(k => guess.Things[k].Job.Uses(thing));
            Get<List<float>>(guess, "chances")[i] = Maybe;
            float less = mate.PlayersChance(thing);
            task.Price();
            int less4 = 0;
            if (task is AiGoalTask)
            {
                bool isGoal = thing is GoalStack;
                var goals = Get<List<GoalStack>>(goalTask, "goals");
                less4 = isGoal ? (Mathf.Approximately(Get<List<AiGoalChoice.Goal>>(goalTask, "goalData")[goals.IndexOf((GoalStack)thing)].Less, Maybe) ? 1 : 0)
                               : (Mathf.Approximately(Get<List<AiGoalChoice.Piece>>(goalTask, "pieceData")[Get<List<Rigidbody>>(goalTask, "candidates").IndexOf((Rigidbody)thing)].Less, Maybe) ? 1 : 0);
            }
            else
                foreach (AiChooser.Offer w in task.Ways)
                {
                    string name = w.What.Contains(" (40% off") ? w.What.Substring(0, w.What.IndexOf(" (40% off", StringComparison.Ordinal)) : w.What;
                    if (!w.Job.Uses(thing) || !plain.TryGetValue(name, out float full)) continue;
                    if (Mathf.Abs(w.Rate / full - (1f - Maybe)) < 0.02f) less4++;
                }
            looked++;
            if (!Mathf.Approximately(less, Maybe) || less4 == 0) wrong += $"a {what} with a chance of {Maybe}: {less:F2} off, {less4} ways priced so; ";
        }
        if (Held() > 0)
        {
            Private(typeof(AiGoalTask), "StartEmptying").Invoke(goalTask, new object[] { "for the test" });
            foreach (object _ in Until(() => Held() == 0, 3f)) yield return null;
            Private(typeof(AiGoalTask), "RunIntakes").Invoke(goalTask, new object[] { 0f });
            goalTask.Stop();
            foreach (object _ in Hold(1f)) yield return null;
        }
        Discount(goalTask, "goal", j => j.Goal);
        Discount(goalTask, "piece", j => j.Piece);
        Discount(toggleTask, "Toggle", j => j.Toggle);
        Discount(loadTask, "loader", j => j.Loader);
        Claim(looked == 4 && wrong == "", $"a goal, a piece, a Toggle and a loader the player may be after each count {Maybe * 100f:F0}% less ({(wrong == "" ? "so" : wrong)})");

        // --- The match load task, taking what it holds to a goal ---
        Doing = "the match load task's goal";
        Force(guess, default);
        Rigidbody loose = Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None)
            .Where(b => GamePiece.IsPiece(b.gameObject) && b.name.StartsWith("PinYellowYellow") && IntakePull.CarrierOf(b) == null).OrderBy(b => b.name).First();
        AiScore.ScoringIntake(mate.gameObject).TryCapture(loose);
        foreach (object _ in Hold(0.5f)) yield return null;
        before = Held();
        NotAtAGoal();
        loadTask.Begin();
        bool Loaded() => loadTask.State == AiLoadTask.TaskState.Scoring && scorer.State == AiScore.ScoreState.Approaching;
        foreach (object _ in Until(Loaded, 10f)) yield return null;
        was = Loaded();
        GoalStack loadGoal = loadTask.Goal;
        Force(guess, new Job { Goal = loadGoal });
        leftAfter = float.PositiveInfinity;
        float since = Time.time;
        EachStep(() => { if (!loadTask.Job.Uses(loadGoal) && float.IsInfinity(leftAfter)) leftAfter = Time.time - since; });
        foreach (object _ in Hold(1f)) yield return null;
        StopEachStep();
        Claim(was && leftAfter <= 0.1f && Held() == before && !loadTask.Job.Uses(loadGoal),
            $"the match load task driving to {loadGoal?.name}: it leaves after {leftAfter:F2} s, still holding {Held()} of {before} ({loadTask.State} [{Names(loadTask.Job)}]; {loadTask.Log.LastOrDefault()})");
        loadTask.Stop();

        // --- A parked player ---
        Doing = "a parked player";
        Set(guess, "lookedAt", float.NegativeInfinity);
        foreach (object _ in Hold(AiPlayerGuess.ParkedAfter + 1f, () => guess.Look(Time.time))) yield return null;
        Claim(guess.Things.Count > 10 && !guess.Likely.Any && !guess.Toggle.Any && guess.Things.All(s => mate.PlayersChance(s.Job.Goal ?? s.Job.Piece ?? s.Job.Toggle ?? s.Job.Loader) == 0f),
            $"the player parked, it takes nothing off any of {guess.Things.Count} things");
        foreach (string line in mate.Log.Concat(goalTask.Log)) Note(line);
    }

    // ---- Moving aside ----------------------------------------------------------------------------

    private static IEnumerator AsideSession()
    {
        KeepTheGameRunning();
        Time.captureDeltaTime = 1f / 30f;
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] all = Choosers();
        AiChooser mate = all.FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        RobotAlliance player = Player();
        Claim(all.Length == 3 && mate != null && player != null && FieldLayout.TryBuild(out _), "a red teammate, the player's robot and two blue ones");
        if (mate == null || player == null) yield break;
        FieldLayout.TryBuild(out FieldLayout layout);
        foreach (AiChooser c in all) c.Stop();
        AiRobot.MakeAi(player.gameObject);      // for its driver, to put it down and read it by; nothing plays it
        Object.DestroyImmediate(player.GetComponent<AiChooser>());
        Object.DestroyImmediate(player.GetComponent<AiRobot>());
        yield return null;
        var you = new BlockPlay.Bot("the player", player.gameObject);
        var it = new BlockPlay.Bot("the teammate", mate.gameObject);
        var goalTask = mate.GetComponent<AiGoalTask>();
        mate.leaveToPlayer = false;             // only the moving aside

        // An open lane: the widest there is, looked for on the grid, and the loose pieces in it taken off the field.
        AiNavGrid grid = it.Driver.FieldGrid();
        Vector2 spot = Vector2.zero;
        float room = 0f;
        for (int z = 0; z < grid.Height; z += 2)
            for (int x = 0; x < grid.Width; x += 2)
            {
                Vector2 c = grid.CellCentre(x, z);
                float clear = 0f;
                while (clear < 12f && !grid.IsBlocked(c + Vector2.left * clear) && !grid.IsBlocked(c + Vector2.right * clear)) clear += 0.5f;
                float up = 0f;
                while (up < 7f && !grid.IsBlocked(c + Vector2.up * up) && !grid.IsBlocked(c + Vector2.down * up)) up += 0.5f;
                if (Mathf.Min(clear, up * 1.7f) > room) { room = Mathf.Min(clear, up * 1.7f); spot = c; }
            }
        foreach (Rigidbody b in Object.FindObjectsByType<Rigidbody>(FindObjectsSortMode.None))
        {
            if (!GamePiece.IsPiece(b.gameObject) || IntakePull.CarrierOf(b) != null) continue;
            Vector2 at = PlayRobot.Flat(AiPickup.Where(b)) - spot;
            if (Mathf.Abs(at.x) > 13f || Mathf.Abs(at.y) > 9f || layout.MidfieldGoal != null && layout.MidfieldGoal.IsSeated(b)) continue;
            b.isKinematic = true;
            b.position += Vector3.up * 60f;
        }
        Note($"the open lane: middle {spot}, {room:F1} units clear");
        foreach (AiChooser c in all.Where(c => c != mate)) Object.Destroy(c.gameObject);
        yield return null;

        Vector2 east = Vector2.right, north = Vector2.up;
        float least = 0f, went = 0f, movedIt = 0f; int times = 0;
        // Puts both down, `begins` it, holds the player's stick at `throttle` for `drives` seconds, and watches on `after` more.
        IEnumerable Drive(string what, Vector2 itAt, Vector2 itFacing, Vector2 youAt, Vector2 youFacing, float throttle, float drives, float after, Action begins, bool aside)
        {
            Doing = what;
            mate.Stop();
            mate.moveAside = false;
            it.Motor.SetManualInput(0f, 0f);
            IEnumerator a = AiFollowSessionValidation.PutDown(it, itAt, itFacing).GetEnumerator(), b = AiFollowSessionValidation.PutDown(you, youAt, youFacing).GetEnumerator();
            while (a.MoveNext() | b.MoveNext()) yield return null;
            Quiet(mate);
            mate.moveAside = aside;
            foreach (object _ in Hold(0.2f)) yield return null;
            begins?.Invoke();
            Vector2 from = you.Position, itFrom = it.Position;
            int before = it.Driver.MadeWay;
            least = float.PositiveInfinity;
            string ways = "";
            float topYou = 0f;
            EachStep(() =>
            {
                least = Mathf.Min(least, AiBlockTask.Gap(it.Footprint, you.Footprint));
                topYou = Mathf.Max(topYou, you.Motor.GetComponent<ArticulationBody>().linearVelocity.magnitude);
                string now = it.Driver.MakingWay ? it.Driver.WayOut.ToString() : "";
                if (now != "" && !ways.EndsWith(now)) ways += (ways == "" ? "" : " > ") + now;
            });
            foreach (object _ in Hold(drives, () => you.Motor.SetManualInput(throttle, 0f))) yield return null;
            you.Motor.SetManualInput(0f, 0f);
            float said = 0f;
            foreach (object _ in Hold(after, () =>
                     {
                         if (Time.time - said < 1f || after < 3f) return;
                         said = Time.time;
                         Note($"      it {it.Position} yaw {it.Yaw:F0} {it.Driver.State}{(it.Driver.MakingWay ? " ASIDE" : "")}{(it.Driver.HeldBy != null ? " held by " + it.Driver.HeldBy.name : "")}{(it.Driver.BackingOff ? " BACK" : "")}, you {you.Position} yaw {you.Yaw:F0}, {mate.DoingName}");
                     })) yield return null;
            StopEachStep();
            went = Vector2.Dot(you.Position - from, youFacing.normalized) * Mathf.Sign(throttle);
            movedIt = (it.Position - itFrom).magnitude;
            times = it.Driver.MadeWay - before;
            Note($"  {what}: least gap {least:F2}, player went {went:F1} at up to {topYou:F1}, it moved {movedIt:F1}, aside {times} times ({ways}), then {it.Driver.State}");
        }

        // --- From the side, waiting ---
        float slowWent;
        // 12.5 apart: from nearer, no robot is out of the way in time. Driven on for long enough to be right past: let go
        // alongside, the player's robot swings as it rolls to a stop.
        spot += east * 3.5f;
        Vector2 off = east * 12.5f;
        foreach (object _ in Drive("from the side", spot, north, spot - off, east, 0.45f, 2.3f, 1f, null, true)) yield return null;
        Claim(least > 0f && times == 1 && went > 11f, $"waiting, driven at from the side: it moves aside once, is not touched, and the player drives through ({least:F2}, {times}, {went:F1})");
        slowWent = went;
        foreach (object _ in Drive("CONTROL from the side", spot, north, spot - off, east, 0.45f, 2.3f, 1f, null, false)) yield return null;
        Claim(least <= 0f && times == 0 && movedIt > 1f && went < slowWent, $"CONTROL: not moving aside, the same drive hits it and shoves it {movedIt:F1} ({least:F2}, the player went {went:F1})");
        foreach (object _ in Drive("flat out", spot, north, spot - off, east, 1f, 0.8f, 1f, null, true)) yield return null;
        // 8 units between them at 17 a second is half a second: v3 needs 0.65 to be wholly out of the way.
        Claim(least > -0.7f && times == 1 && went > 18f, $"flat out: a brush at the most, and the player gets through ({least:F2}, {went:F1})");
        foreach (object _ in Drive("tail first", spot, north, spot - off, -east, -0.45f, 2.3f, 1f, null, true)) yield return null;
        Claim(least > 0f && times == 1 && went > 11f, $"the player backing at it: the same ({least:F2})");

        // --- Nose to nose ---
        foreach (object _ in Drive("nose to nose", spot, -east, spot - off, east, 0.45f, 2.3f, 1f, null, true)) yield return null;
        Claim(least > 0f && times >= 1, $"driven at nose to nose: it gets clear without being touched ({least:F2})");

        // --- Held against it ---
        foreach (object _ in Drive("from touching", spot, north, spot - east * (it.Driver.HalfWidth + you.Driver.FrontReach + 0.1f), east, 0.4f, 2f, 0.5f, null, true)) yield return null;
        float freeWent = went;
        foreach (object _ in Drive("CONTROL from touching", spot, north, spot - east * (it.Driver.HalfWidth + you.Driver.FrontReach + 0.1f), east, 0.4f, 2f, 0.5f, null, false)) yield return null;
        Claim(times == 0 && freeWent > went + 2f, $"set against it and pushed: it lets the player by, {freeWent:F1} units on against {went:F1} without");

        // --- On a route ---
        Vector2 end = spot + north * 6f;
        void Go() => it.Driver.DriveTo(new Vector3(end.x, 0f, end.y));
        foreach (object _ in Drive("on a route", spot - north * 6f, north, spot - east * 7f, east, 0.5f, 1.5f, 7f, Go, true)) yield return null;
        Claim(least > 0f && (it.Position - end).magnitude < 1f, $"on a route across the player's: not touched, and it still gets there ({least:F2}, {(it.Position - end).magnitude:F2} off, aside {times} times)");
        // The route runs straight at the player's nose, from standing.
        end = spot - east * 12f;
        foreach (object _ in Drive("on a route, head on", spot, -east, spot - off, east, 0.25f, 3.2f, 8f, Go, true)) yield return null;
        Claim(least > 0f && times >= 1 && (it.Position - end).magnitude < 1.5f, $"on a route head on: it moves aside, is not touched, then goes on and gets there ({least:F2}, {times}, {(it.Position - end).magnitude:F2} off)");

        // --- Nothing to move for ---
        foreach (object _ in Drive("parked", spot, north, spot - east * 4.6f, east, 0f, 2f, 0f, null, true)) yield return null;
        Claim(times == 0 && movedIt < 0.1f, $"the player parked beside it: it stays ({movedIt:F2})");
        foreach (object _ in Drive("driving past", spot, north, spot + new Vector2(-9f, it.Driver.FrontReach + you.Driver.HalfWidth + 1f), east, 0.45f, 2f, 0.5f, null, true)) yield return null;
        Claim(times == 0 && movedIt < 0.1f && went > 11f, $"the player driving past its nose: it stays ({movedIt:F2})");

        // --- In the middle of something ---
        Doing = "in the middle of a score";
        mate.Stop();
        var scorer = mate.GetComponent<AiScore>();
        GoalStack goal = layout.Quadrants.SelectMany(q => q.Goals).OrderBy(g => (PlayRobot.Flat(FieldLayout.PositionOf(g)) - spot).magnitude).First();
        Vector2 goalAt = PlayRobot.Flat(FieldLayout.PositionOf(goal)), inward = (layout.Centre - goalAt).normalized;
        IEnumerator down = AiFollowSessionValidation.PutDown(it, goalAt + inward * 9f, -inward).GetEnumerator(), out_ = AiFollowSessionValidation.PutDown(you, spot - off, east).GetEnumerator();
        while (down.MoveNext() | out_.MoveNext()) yield return null;
        Quiet(mate);
        mate.moveAside = true;
        bool begun = scorer.ScoreOn(goal);
        string wrong = "";
        var seen = new HashSet<AiScore.ScoreState>();
        int madeWay = it.Driver.MadeWay, coming = 0;
        EachStep(() =>
        {
            if (!scorer.Busy) return;
            seen.Add(scorer.State);
            // Whatever the player did, it could not be moved: the driver is told of nobody to make way for.
            bool may = it.Driver.MakeWayFor != null;
            if (may && scorer.State != AiScore.ScoreState.Approaching && ++coming > 3) wrong = $"{scorer.State}: it would move aside; ";
        });
        float since = Time.time;
        while (scorer.Busy && Time.time - since < 30f) yield return null;
        StopEachStep();
        Claim(begun && seen.Contains(AiScore.ScoreState.Lowering) && seen.Contains(AiScore.ScoreState.LiningUp) && wrong == "",
            $"scoring, it may be moved aside only on the drive to the goal ({string.Join(", ", seen)}; {scorer.State}; {wrong})");
        // Each task's own middle: a made-up one says what it is doing.
        var mine = Get<AiChooser.ITask[]>(mate, "tasks");
        bool May(int doing) { Set(mate, "<Doing>k__BackingField", doing); return mate.MayMoveAside; }
        var made = new Made();
        for (int t = 0; t < mine.Length; t++) mine[t] = made;
        it.Driver.Stop();
        bool waiting = May(0), none = May(-1);
        made.Busy = true;
        bool standing = May(0), standingToggle = May(1), blocking = May(3);
        Go();
        bool driving = May(0), drivingToggle = May(1);
        it.Driver.Reach(Vector2.up * it.Driver.FrontReach, new Vector3(spot.x, 0f, spot.y), 1f);
        bool reaching = May(0), striking = May(1), loading = May(2);
        made.MayStop = false;
        bool pinning = May(3);
        it.Driver.Stop();
        Claim(waiting && none && blocking && driving && drivingToggle && !standing && !standingToggle && !reaching && !striking && !loading && !pinning,
            "it may when waiting, driving somewhere or blocking; not standing at or closing on a piece, a Toggle or a loader, nor holding an opponent");
        Set(mate, "<Doing>k__BackingField", -1);
        Set(mate, "<State>k__BackingField", AiChooser.Phase.Parked);
        bool parked = mate.MayMoveAside;
        Set(mate, "<State>k__BackingField", AiChooser.Phase.Parking);
        Claim(!parked && !mate.MayMoveAside, "nor parking, or parked, in the Midfield");
        Set(mate, "<State>k__BackingField", AiChooser.Phase.Choosing);
        for (int t = 0; t < mine.Length; t++) mine[t] = null;
        yield return null;
        yield return null;
        Claim(it.Driver.MakeWayFor == player, "playing, the robot it makes way for is the player's");
        mate.Stop();
        Claim(it.Driver.MakeWayFor == null, "stopped, it makes way for nobody");
    }

    private sealed class Made : AiChooser.ITask
    {
        public bool Busy, MayStop = true;
        public Job Has;
        bool AiChooser.ITask.MayStop => MayStop;
        public bool Idle => !Busy;
        public bool Begin(bool forget) => true;
        public void Stop() { }
        public AiChooser.Offer Price() => AiChooser.Offer.Nothing("made up");
        public IReadOnlyList<AiChooser.Offer> Ways => Array.Empty<AiChooser.Offer>();
        public Job Job => Has;
    }

    // ---- The word on its plate -------------------------------------------------------------------

    private static string OtherWords(RobotNamePlate its) =>
        string.Join(", ", RobotNamePlate.Live.Where(p => p != its && (p.Word != "" || Texts(p) != p.Team)).Select(p => $"{p.Robot.name} says '{Texts(p)}'"));

    // Everything written on a plate, top line first.
    private static string Texts(RobotNamePlate p) => string.Join(" ", p.GetComponentsInChildren<TMPro.TextMeshProUGUI>().Where(t => t.text != "")
        .OrderByDescending(t => t.rectTransform.anchorMax.y).Select(t => t.text));

    private static IEnumerator WordSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] all = Choosers();
        AiChooser mate = all.FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        RobotNamePlate plate = mate != null ? RobotNamePlate.Find(mate.GetComponentInParent<RobotAlliance>().gameObject) : null;
        Claim(all.Length == 3 && plate != null && RobotNamePlate.Live.Count == 4 && FieldLayout.TryBuild(out _), "a red teammate with a name plate, among four");
        if (plate == null) yield break;
        FieldLayout.TryBuild(out FieldLayout layout);
        foreach (AiChooser c in all) c.Stop();
        yield return null;
        var rect = (RectTransform)plate.transform;
        float plain = rect.sizeDelta.y;
        Claim(plate.Word == "" && Texts(plate) == plate.Team, $"not playing, its plate has only its number ('{Texts(plate)}')");

        // Every robot playing, each with the same made-up tasks.
        var made = Enumerable.Range(0, 4).Select(_ => new Made()).ToArray();
        void Quieten(AiChooser c)
        {
            Quiet(c);
            var its = Get<AiChooser.ITask[]>(c, "tasks");
            for (int t = 0; t < its.Length; t++) its[t] = made[t];
        }
        foreach (AiChooser c in all) Quieten(c);
        GoalStack goal = layout.MidfieldGoal;
        FieldLayout.Quadrant quadrant = layout.Quadrants.First(q => q.Toggle != null);
        object loader = Object.FindAnyObjectByType<MatchLoaderController>();
        string wrong = "", others = "", spill = "";
        float bottomLeast = float.PositiveInfinity;
        void Read(string what, string word)
        {
            if (plate.Word != word || Texts(plate) != $"{plate.Team} {word}") wrong += $"{what}: '{Texts(plate)}', not {word}; ";
            others += OtherWords(plate);
            foreach (TMPro.TextMeshProUGUI t in plate.GetComponentsInChildren<TMPro.TextMeshProUGUI>())
            {
                Vector2 needs = t.GetPreferredValues(t.text), has = t.rectTransform.rect.size;
                if (needs.x > has.x || t.fontSize * 0.75f > has.y) spill += $"'{t.text}' {needs.x:F0} wide in {has.x:F0} by {has.y:F0}; ";
            }
        }
        IEnumerable Show(string what, int doing, bool busy, Job job, string word, float wait = 0.1f)
        {
            foreach (Made m in made) { m.Busy = false; m.Has = default; }
            if (doing >= 0) { made[doing].Busy = busy; made[doing].Has = job; }
            foreach (AiChooser c in all) Set(c, "<Doing>k__BackingField", doing);
            foreach (object _ in Hold(wait)) yield return null;
            Read(what, word);
        }
        Doing = "each word";
        foreach (object _ in Show("a goal trip", 0, true, new Job { Goal = goal }, "Goal")) yield return null;
        foreach (object _ in Show("a Toggle", 1, true, new Job { Toggle = quadrant.Toggle }, "Toggle")) yield return null;
        foreach (object _ in Show("at a loader", 2, true, new Job { Goal = goal, Loader = loader }, "Loading")) yield return null;
        foreach (object _ in Show("taking the load to a goal", 2, true, new Job { Goal = goal }, "Goal")) yield return null;
        foreach (object _ in Show("blocking", 3, true, new Job { Opponent = all.First(c => c != mate).gameObject }, "Blocking")) yield return null;
        foreach (object _ in Show("putting down what it holds", 0, true, default, "Goal")) yield return null;
        float tall = rect.sizeDelta.y;
        Doing = "between jobs";
        foreach (object _ in Show("a Toggle again", 1, true, new Job { Toggle = quadrant.Toggle }, "Toggle")) yield return null;
        foreach (object _ in Show("a moment with none", 1, false, default, "Toggle", AiChooser.WaitsBeforeSaying * 0.5f)) yield return null;
        foreach (object _ in Show("waiting", 1, false, default, "Waiting", AiChooser.WaitsBeforeSaying * 1.5f)) yield return null;
        foreach (object _ in Show("a goal trip after", 0, true, new Job { Goal = goal }, "Goal")) yield return null;
        foreach (object _ in Show("nothing worth doing", -1, false, default, "Waiting", AiChooser.WaitsBeforeSaying * 1.5f)) yield return null;
        made[0].Has = new Job { Goal = goal };
        foreach (object _ in Hold(0.1f)) yield return null;
        Read("a score still finishing", "Goal");
        Doing = "parking";
        foreach (Made m in made) m.Has = default;
        Set(mate, "<Doing>k__BackingField", -1);
        foreach (AiChooser.Phase phase in new[] { AiChooser.Phase.Parking, AiChooser.Phase.Parked })
        {
            Set(mate, "<State>k__BackingField", phase);
            Set(mate, "since", Time.time);
            foreach (object _ in Hold(0.1f)) yield return null;
            Read(phase.ToString(), "Parking");
        }
        Claim(wrong == "", $"the plate has the word for its job, under its number, in each of 14 cases ({(wrong == "" ? "so" : wrong)})");
        Claim(others == "", $"no other plate says anything, the two blue AI robots doing the same ({(others == "" ? "so" : others)})");
        // Team numbers are drawn at random: the widest there can be, on a plate of its own.
        const string Widest = "88888W";
        var spare = new GameObject("Widest plate", typeof(RectTransform)).AddComponent<RobotNamePlate>();
        Private(typeof(RobotNamePlate), "Build").Invoke(spare, new object[] { mate.gameObject, Widest });
        TMPro.TextMeshProUGUI number = spare.GetComponentsInChildren<TMPro.TextMeshProUGUI>().First(t => t.text == Widest);
        float numberNeeds = number.GetPreferredValues(Widest).x, numberHas = number.rectTransform.rect.width;
        Object.DestroyImmediate(spare.gameObject);
        Claim(numberNeeds < numberHas, $"the widest team number, {Widest}, fits the plate ({numberNeeds:F0} in {numberHas:F0})");
        Claim(spill == "", $"each word fits its line ({(spill == "" ? "so" : spill)})");
        Claim(tall > plain + 1f, $"the plate is taller with a word on it ({tall:F0} against {plain:F0})");

        // Without its two ways of working round the player it still says it.
        Doing = "its settings off";
        mate.Stop();
        mate.leaveToPlayer = mate.moveAside = false;
        wrong = "";
        Quieten(mate);
        foreach (object _ in Show("a goal trip", 0, true, new Job { Goal = goal }, "Goal", 0.2f)) yield return null;
        Claim(wrong == "", $"leaveToPlayer and moveAside off, it still says it ({plate.Word})");

        string shot = Arg("-aiPlateShot");
        if (shot != null)
        {
            Doing = "a picture";
            Camera cam = Camera.allCameras.Where(c => c.targetTexture == null).OrderByDescending(c => c.depth).First();
            foreach (object _ in Show("for the picture", 3, true, default, "Blocking")) yield return null;
            var into = new RenderTexture(1390, 642, 24);
            cam.targetTexture = into;
            cam.Render();
            cam.targetTexture = null;
            RenderTexture.active = into;
            var picture = new Texture2D(into.width, into.height, TextureFormat.RGB24, false);
            picture.ReadPixels(new Rect(0, 0, into.width, into.height), 0, 0);
            RenderTexture.active = null;
            System.IO.File.WriteAllBytes(shot, picture.EncodeToPNG());
        }

        Doing = "stopped";
        mate.Stop();
        yield return null;
        Claim(plate.Word == "" && Texts(plate) == plate.Team && Mathf.Approximately(rect.sizeDelta.y, plain), $"stopped, it is its number alone again, its own size ('{Texts(plate)}', {rect.sizeDelta.y:F0})");
    }

    // What the plate should say, read off the tasks' own states.
    private static string RealWord(AiChooser mate)
    {
        if (mate.State == AiChooser.Phase.Off) return "";
        if (mate.State != AiChooser.Phase.Choosing) return "Parking";
        var load = mate.GetComponent<AiLoadTask>().State;
        bool scoring = mate.GetComponent<AiScore>().Busy;
        switch (mate.Doing)
        {
            case 0 when mate.GetComponent<AiGoalTask>().State > AiGoalTask.TaskState.Waiting: return "Goal";
            case 1 when mate.GetComponent<AiToggleTask>().State > AiToggleTask.TaskState.Waiting: return "Toggle";
            case 2 when load > AiLoadTask.TaskState.Waiting: return load >= AiLoadTask.TaskState.HandingOver ? "Goal" : "Loading";
            case 3 when mate.GetComponent<AiBlockTask>().State > AiBlockTask.TaskState.Waiting: return "Blocking";
            default: return scoring ? "Goal" : "Waiting";
        }
    }

    // ---- A match with a stand-in for the player --------------------------------------------------

    private static string Arg(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static IEnumerator MatchSession()
    {
        KeepTheGameRunning();
        Doing = "settling";
        foreach (object _ in Hold(Rest)) yield return null;
        AiChooser[] all = Choosers();
        AiChooser mate = all.FirstOrDefault(c => RobotAlliance.Of(c) == Alliance.Red);
        RobotAlliance player = Player();
        Claim(all.Length == 3 && mate != null && player != null, "a red teammate, the player's robot and two blue ones");
        if (mate == null || player == null) yield break;
        bool off = Array.IndexOf(Environment.GetCommandLineArgs(), "-aiAllyOff") >= 0;
        foreach (AiChooser c in all) c.Stop();

        AiRobot.MakeAi(player.gameObject);
        Object.DestroyImmediate(player.GetComponent<AiChooser>());
        Object.DestroyImmediate(player.GetComponent<AiRobot>());
        yield return null;
        AiChooser.ITask[] theirs = { player.GetComponent<AiGoalTask>(), player.GetComponent<AiToggleTask>() };
        var offers = new AiChooser.Offer[2];
        int doing = -1;
        bool[] begun = new bool[2];
        float askedAt = float.NegativeInfinity;

        mate.leaveToPlayer = !off;
        mate.moveAside = Array.IndexOf(Environment.GetCommandLineArgs(), "-aiStay") < 0;
        AiRobotBody one = AiRobotBody.Of(player), two = AiRobotBody.Of(mate.GetComponent<RobotAlliance>());
        AiDriver mateDriver = mate.GetComponent<AiDriver>();
        int touching = 0, touches = 0, spoiled = 0;
        RobotNamePlate plate = RobotNamePlate.Find(mate.GetComponentInParent<RobotAlliance>().gameObject);
        float wordOff = 0f, saidAt = 0f, briefest = float.PositiveInfinity;
        string wordWrong = "", othersSay = "", said = "", words = "";
        bool touched = false;
        foreach (AiChooser c in all) if (c == mate) c.Begin();
        float nudge = Arg("-aiNudge") is string n ? float.Parse(n, System.Globalization.CultureInfo.InvariantCulture) : 0f;
        Object.FindAnyObjectByType<MatchClock>()?.StartMatch(PlaySeconds + 5f);
        Doing = "playing";
        float started = Time.time;
        int same = 0, sameTimes = 0, sureLooks = 0, looks = 0, onIt = 0, prices = 0, both = 0, frame = -1, frameLooks = 0, framePrices = 0, blueOn = 0;
        prices = all.Sum(c => c.Prices);    // what they asked while settling does not count
        bool wasSame = false;
        float sureSince = -1f, longest = 0f;
        Job sure = default;
        string late = "";
        object sharedThing = null;
        float sharedFrom = 0f;
        string sharedChances = "";
        var shared = new List<string>();
        void SayShared()
        {
            if (sharedThing == null) return;
            shared.Add($"{sharedFrom - started:F1} to {Time.time - started:F1} s both on {(sharedThing as Object)?.name}, its chance and what the teammate did at each look:{sharedChances}");
            sharedThing = null;
        }
        EachStep(() =>
        {
            if (blueOn == 0 && Time.time - started >= nudge) { blueOn = 1; foreach (AiChooser c in all) if (c != mate) c.Begin(); }
            // The stand-in: the better of a goal trip and a Toggle, asked every 2 s.
            if (Time.time - askedAt >= 2f && (doing < 0 || theirs[doing].MayStop))
            {
                askedAt = Time.time;
                for (int t = 0; t < 2; t++) offers[t] = theirs[t].Price();
                int best = AiChooser.Choose(offers, doing, 0.3f);
                if (best != doing)
                {
                    if (doing >= 0) theirs[doing].Stop();
                    doing = best;
                    if (best >= 0) { theirs[best].Begin(!begun[best]); begun[best] = true; }
                }
            }
            // The plate against the real job: a step behind at the most, "Waiting" as much later as it holds back.
            string real = RealWord(mate);
            wordOff = plate.Word == real ? 0f : wordOff + Time.fixedDeltaTime;
            if (wordOff > Time.fixedDeltaTime * 2.5f + (real == "Waiting" ? AiChooser.WaitsBeforeSaying : 0f) && wordWrong == "")
                wordWrong = $"{Time.time - started:F1} s: it says '{plate.Word}', its job is {real} ({mate.DoingName})";
            if (othersSay == "") othersSay = OtherWords(plate);
            if (plate.Word != said)
            {
                if (said != "") briefest = Mathf.Min(briefest, Time.time - saidAt);
                said = plate.Word; saidAt = Time.time;
                words += $" {Time.time - started:F1} {said}";
            }
            bool touch = AiBlockTask.Gap(one.Footprint, two.Footprint) < 0.05f;
            if (touch) { touching++; if (!touched) touches++; }
            touched = touch;
            if (mateDriver.MakingWay && !mate.MayMoveAside) spoiled++;
            Job his = doing >= 0 ? theirs[doing].Job : default, its = mate.Job;
            bool clash = his.Clashes(its);
            if (clash) { same++; if (!wasSame) sameTimes++; }
            wasSame = clash;
            // What was shared, and what the guess made of it at each look.
            if (clash)
            {
                object thing = new[] { his.Goal, his.Piece, his.Also, his.Toggle, his.Loader }.First(t => its.Uses(t));
                if (!ReferenceEquals(thing, sharedThing)) { SayShared(); sharedThing = thing; sharedFrom = Time.time; sharedChances = ""; }
                if ((mate.Guess?.Looks ?? 0) != looks) sharedChances += $" {mate.Guess.ChanceOf(thing):F2}/{(mate.GetComponent<AiScore>().Busy ? mate.GetComponent<AiScore>().State.ToString() : mate.DoingName)}";
            }
            else SayShared();

            // Askings and looks in one drawn frame.
            int nowPrices = all.Sum(c => c.Prices), nowLooks = mate.Guess?.Looks ?? 0;
            if (Time.frameCount != frame) { frame = Time.frameCount; frameLooks = framePrices = 0; }
            if (nowPrices > prices) framePrices += nowPrices - prices;
            if (nowLooks > looks) { frameLooks += nowLooks - looks; if (mate.Guess.Likely.Any) sureLooks++; }
            prices = nowPrices; looks = nowLooks;
            both = Mathf.Max(both, frameLooks + framePrices);

            // Sure of a thing it is on, and free to stop.
            Job guess = mate.Guess?.Likely ?? default;
            if (mate.Guess != null && mate.Guess.Toggle.Any && !guess.Clashes(its)) guess = mate.Guess.Toggle;
            bool free = mate.State == AiChooser.Phase.Choosing && (mate.Doing < 0 || Get<AiChooser.ITask[]>(mate, "tasks")[mate.Doing].MayStop ||
                        mate.GetComponent<AiScore>().State == AiScore.ScoreState.Approaching);
            if (!guess.Any || !guess.Same(sure) || !guess.Clashes(its) || !free) { sureSince = -1f; sure = guess; return; }
            onIt++;
            if (sureSince < 0f) sureSince = Time.time;
            longest = Mathf.Max(longest, Time.time - sureSince);
            if (Time.time - sureSince > LeavesWithin && late == "") late = $"{Time.time - started:F1} s: on [{Names(its)}], sure of [{Names(guess)}]";
        });
        while (Time.time - started < PlaySeconds) yield return null;
        StopEachStep();
        AiPlayerGuess g = mate.Guess;
        if (off) Claim(looks == 0, "leaveToPlayer off: it does not look");
        else
        {
            Claim(looks >= PlaySeconds, $"it looked at the player {looks} times in {PlaySeconds} s, one thing clearly likeliest at {sureLooks} (at least once a second)");
            Claim(late == "", $"sure of what it was on itself, and free to stop: off it within {LeavesWithin} s ({onIt * Time.fixedDeltaTime:F1} s of it in all, the longest {longest:F1} s; {late})");
        }
        Claim(wordWrong == "" && words != "", $"its plate had the word for its real job at every step ({(wordWrong == "" ? "so" : wordWrong)}; the briefest word {briefest:F2} s:{words})");
        Claim(othersSay == "", $"no other plate said anything ({(othersSay == "" ? "so" : othersSay)})");
        Claim(both <= 1, $"never a look and an asking, nor two of either, in one drawn frame (the most was {both})");
        Claim(spoiled <= 2 * Mathf.Max(mateDriver.MadeWay, 1), $"never out of the way while it may not be ({spoiled} steps, moved aside {mateDriver.MadeWay} times)");
        AiGoalTask goals = mate.GetComponent<AiGoalTask>();
        string[] gaveUp = goals.Log.Concat(mate.GetComponent<AiLoadTask>().Log).Where(l => l.Contains("is the player's")).Concat(mate.Log.Where(l => l.Contains("choosing again, another robot of ours"))).ToArray();
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        Note($"MEASURED ally {(off ? "OFF" : "ON")}, nudge {nudge}: the same target {same * Time.fixedDeltaTime:F1} s in {sameTimes} goes; touching {touching * Time.fixedDeltaTime:F1} s in {touches} goes, moved aside {mateDriver.MadeWay} times; {gaveUp.Length} trips given up; " +
             $"scored: stand-in {player.GetComponent<AiGoalTask>().Scores} and {player.GetComponent<AiToggleTask>().Sets.Count} Toggles, teammate {goals.Scores} and {mate.GetComponent<AiToggleTask>().Sets.Count}; " +
             $"red {board?.Red}, blue {board?.Blue}; looks {(looks > 0 ? g.TotalLookMs / looks : 0f):F1} ms on average, the longest {(g?.LongestLookMs ?? 0f):F1}; " +
             $"asking {mate.TotalPriceMs / Mathf.Max(mate.Prices, 1):F1} ms on average, the longest {mate.LongestStepMs:F1}; waited {all.Max(c => c.LongestWait):F2} s for a turn at the most");
        SayShared();
        foreach (string line in shared.Concat(gaveUp)) Note(line);
    }
}
