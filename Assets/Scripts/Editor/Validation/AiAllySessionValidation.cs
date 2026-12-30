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
//   [-aiAllyOff]             leaveToPlayer off: the teammate as it was before
//   [-aiNudge <seconds>]     blue starts playing this much later: another match
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiAllySessionValidation.RunBatch [-aiPlayOut <file>]
[InitializeOnLoad]
public static class AiAllySessionValidation
{
    private const string Name = "AiAllySessionValidation", MatchName = "AiAllyMatchValidation";
    private const float PlaySeconds = 60f;
    private const float LeavesWithin = 2.5f;    // seconds: two looks of the block task, and the turns to ask
    private const float StaysOff = 4f;          // seconds it is watched for going back
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    static AiAllySessionValidation()
    {
        Register(Name, Session, () => RestoreSelectedModel(Name), 2700);
        Register(MatchName, MatchSession, () => RestoreSelectedModel(MatchName), 2700);
    }

    public static void RunBatch() => Start(Name);
    public static void RunBatchMatch() => Start(MatchName);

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
        Claim(both <= 1, $"never a look and an asking, nor two of either, in one drawn frame (the most was {both})");
        AiGoalTask goals = mate.GetComponent<AiGoalTask>();
        string[] gaveUp = goals.Log.Concat(mate.GetComponent<AiLoadTask>().Log).Where(l => l.Contains("is the player's")).Concat(mate.Log.Where(l => l.Contains("choosing again, another robot of ours"))).ToArray();
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        Note($"MEASURED ally {(off ? "OFF" : "ON")}, nudge {nudge}: the same target {same * Time.fixedDeltaTime:F1} s in {sameTimes} goes; {gaveUp.Length} trips given up; " +
             $"scored: stand-in {player.GetComponent<AiGoalTask>().Scores} and {player.GetComponent<AiToggleTask>().Sets.Count} Toggles, teammate {goals.Scores} and {mate.GetComponent<AiToggleTask>().Sets.Count}; " +
             $"red {board?.Red}, blue {board?.Blue}; looks {(looks > 0 ? g.TotalLookMs / looks : 0f):F1} ms on average, the longest {(g?.LongestLookMs ?? 0f):F1}; " +
             $"asking {mate.TotalPriceMs / Mathf.Max(mate.Prices, 1):F1} ms on average, the longest {mate.LongestStepMs:F1}; waited {all.Max(c => c.LongestWait):F2} s for a turn at the most");
        SayShared();
        foreach (string line in shared.Concat(gaveUp)) Note(line);
    }
}
