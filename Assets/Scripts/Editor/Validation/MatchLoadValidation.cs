using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Look = PieceHalves.Look;

// The match loads the loaders drop: each of MatchLoadKind's eight, and the four stacks flipped (pin at
// the bottom), from each of the full field's four loaders, made by the loader's own Spawn (the prefab,
// then MatchLoadShaper).
//
//   - The kinds: four stacks, two pins, two cups, every way up once; the choice survives a save. The
//     flip switch turns the stacks over and only the stacks, and survives a save too.
//   - A flipped stack has the pin under the cup, its bottom at the loader's mouth where the stack's was.
//   - Each spawn holds the pieces asked for, each the way up asked for (read off the halves' materials,
//     PieceHalves), the pin in the loader's colour.
//   - A pin or a cup alone starts at the loader's mouth, where the stack's bottom was.
//   - A stack turned over overlaps itself no more than the prefab's own stack does: the turn maps each
//     piece's six-sided boxes onto themselves (MatchLoadShaper.Turn), and the wrong turn puts a pin box
//     up to 0.18 units inside a cup wall.
//   - After 3 s of physics where it was dropped (no robot under the loader), every load still reads
//     the way it was asked for and has not tipped over, and a stack is still nested: the pin on the
//     cup's axis with its lower end inside the cup.
//   - The gate (12-26): with nothing under it, it goes up and comes all the way down. Let down with a lone
//     cup left under it (dropped from the manual height, the gate starting down 0.5 s later), it waits instead
//     of running into the cup: never more than 0.02 into the gate, where before 12-26 the cup ended 0.10-0.22
//     inside it 5 times of 5 at each gated loader (PieceStickProbe). Once the cup is taken, it comes down.
//   - The gate's rule on a made-up loader (a box gate over a floor): a loose piece under it holds it up; one resting
//     on top of it, one just beside it and a carried (kinematic) one under it do not.
//   - The match-load supply (MatchLoadSupply, Connor 12-26), worked by hand: 10 pins and 10 cups for each alliance in
//     a match; a stack takes one of each, a pin or a cup alone one, every kind and flip; each alliance's its own; a load
//     needing a piece run out is refused and takes nothing; a loader of no alliance and no match on have no limit.
//     MatchLoadSupplySessionValidation checks the loaders, the button, the picker, the counter and the AI in Play.
//
// Tools > RoboSim > Validate > Validate Match Loads. Batch: -executeMethod MatchLoadValidation.RunBatchValidate.
public static class MatchLoadValidation
{
    private const string Title = "Validate Match Loads";
    private const int SettleSteps = 300;            // 3 s at 100 Hz
    // Units past the prefab's own overlap a turned stack may sit. The blue pin's boxes are a little less
    // even than the red's, so its best turn still leaves 0.043-0.047 against the prefab's 0.019-0.022;
    // the wrong line leaves 0.09 and more.
    private const float OverlapAllowance = 0.04f;
    private const float AtMouth = 0.02f;            // units a lone piece's bottom may sit from the stack's
    // Degrees from upright a piece may settle at and still be standing. A pin alone rests about 22
    // degrees over against the loader whichever end is down; one that has fallen over lies near 90.
    // Was 35 and 0.25 below. Raised 12-09 (Connor's pick): since the pieces went ContinuousSpeculative
    // 12/2 (e6a8723), BlueSouth's 'blue up pin, clear up cup' settles leaning on the loader, cup 45,
    // pin 0.27 off the cup's axis and still 0.86 inside it. Every other solver setting tried leaned a
    // different ONE load instead: the drop is chaotic and the loads were settled under Discrete 6/1.
    private const float Upright = 50f;
    private const float OnAxis = 0.3f;              // units the pin's middle may sit off the cup's axis
    private const float InsideCup = 0.3f;           // units the pin's lower end must reach below the cup's top

    [MenuItem("Tools/RoboSim/Validate/Validate Match Loads", false, 68)]
    private static void RunFromMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        ValidationUtil.RunInteractive(Title, Run);
    }

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        var table = new StringBuilder();
        Kinds(checks);
        Supply(checks);
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            Physics.simulationMode = SimulationMode.Script;
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
                .OrderBy(l => l.name).ToArray();
            checks.That(loaders.Length == 4, $"Fixture: the full field has 4 match loaders, found {loaders.Length}");
            foreach (MatchLoaderController loader in loaders) Loads(checks, table, loader);
            foreach (MatchLoaderController loader in loaders) Gate(checks, table, loader);
            // Last, in a scene of its own: run first, it changed how two of the loads above settle (the drops are
            // chaotic; 12-26, with PieceContactMass on and off alike).
            GateRules(checks);
        }
        finally
        {
            Physics.simulationMode = SimulationMode.FixedUpdate;
            if (!string.IsNullOrEmpty(restoreTo)) EditorSceneManager.OpenScene(restoreTo, OpenSceneMode.Single);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return checks.Report(Title, table.ToString());
    }

    // ---- The kinds -----------------------------------------------------------------------------

    private static void Kinds(ValidationUtil.Checks checks)
    {
        MatchLoadKind[] all = MatchLoadKind.All;
        string Key(MatchLoadKind k) => $"{k.Pieces}{(k.HasPin ? (k.ColourUp ? " colour" : " yellow") : "")}{(k.HasCup ? (k.GreyUp ? " grey" : " clear") : "")}";
        var keys = all.Select(Key).ToArray();
        var wanted = new[]
        {
            "Stack colour grey", "Stack colour clear", "Stack yellow grey", "Stack yellow clear",
            "Pin colour", "Pin yellow", "Cup grey", "Cup clear",
        };
        checks.That(all.Length == 8 && keys.Distinct().Count() == 8 && wanted.All(keys.Contains),
            $"The kinds are the four stacks, two pins and two cups, each once ({string.Join(", ", keys)})");
        checks.That(all[0].Pieces == MatchLoadPieces.Stack && all[0].ColourUp && !all[0].GreyUp && !all[0].PinBottom,
            $"The first kind, the default, is the prefab's own stack: pin colour up, cup clear up, cup at the bottom (it is {Key(all[0])})");
        string flipped = string.Join(" ", all.Select(k => k.WithPinBottom(true)).Select(k => k.PinBottom ? "flip" : "same"));
        bool flipsRight = all.All(k => !k.PinBottom && k.WithPinBottom(true).PinBottom == (k.Pieces == MatchLoadPieces.Stack) &&
                                       Key(k.WithPinBottom(true)) == Key(k) && !k.WithPinBottom(true).WithPinBottom(false).PinBottom);
        checks.That(flipsRight,
            $"The flip turns the four stacks over and nothing else, keeping which way up each piece is, and turns them back ({flipped})");

        // The choice is kept: write each, read it back. The player's own choice is put back after.
        bool had = PlayerPrefs.HasKey(MatchLoadSettings.KindPrefKey);
        int was = PlayerPrefs.GetInt(MatchLoadSettings.KindPrefKey, 0);
        bool hadFlip = PlayerPrefs.HasKey(MatchLoadSettings.PinBottomPrefKey);
        int wasFlip = PlayerPrefs.GetInt(MatchLoadSettings.PinBottomPrefKey, 0);
        try
        {
            MatchLoadSettings.PinBottom = false;
            var read = new List<int>();
            for (int i = 0; i < all.Length; i++)
            {
                MatchLoadSettings.KindIndex = i;
                read.Add(PlayerPrefs.GetInt(MatchLoadSettings.KindPrefKey, -1) == i && Key(MatchLoadSettings.Kind) == keys[i] &&
                         !MatchLoadSettings.Kind.PinBottom ? i : -1);
            }
            checks.That(read.SequenceEqual(Enumerable.Range(0, all.Length)),
                $"Each kind chosen is saved and read back as itself ({string.Join(" ", read)})");

            var flips = new List<string>();
            foreach (bool on in new[] { true, false, true })
            {
                MatchLoadSettings.PinBottom = on;
                MatchLoadSettings.KindIndex = 0;
                bool stack = MatchLoadSettings.Kind.PinBottom;
                MatchLoadSettings.KindIndex = System.Array.FindIndex(all, k => k.Pieces == MatchLoadPieces.Pin);
                bool pin = MatchLoadSettings.Kind.PinBottom;
                flips.Add(PlayerPrefs.GetInt(MatchLoadSettings.PinBottomPrefKey, -1) == (on ? 1 : 0) && MatchLoadSettings.PinBottom == on &&
                          stack == on && !pin ? "ok" : $"wrong (saved {PlayerPrefs.GetInt(MatchLoadSettings.PinBottomPrefKey, -1)}, stack {stack}, pin {pin})");
            }
            checks.That(flips.All(f => f == "ok"),
                $"The flip switch is saved and read back, on, off and on again, and the load it gives is a flipped stack but never a " +
                $"flipped pin ({string.Join(", ", flips)})");
        }
        finally
        {
            if (had) PlayerPrefs.SetInt(MatchLoadSettings.KindPrefKey, was);
            else PlayerPrefs.DeleteKey(MatchLoadSettings.KindPrefKey);
            if (hadFlip) PlayerPrefs.SetInt(MatchLoadSettings.PinBottomPrefKey, wasFlip);
            else PlayerPrefs.DeleteKey(MatchLoadSettings.PinBottomPrefKey);
            PlayerPrefs.Save();
        }
    }

    // ---- The supply ----------------------------------------------------------------------------

    private static void Supply(ValidationUtil.Checks checks)
    {
        MatchLoadKind stack = MatchLoadKind.All[0], pin = MatchLoadKind.All[4], cup = MatchLoadKind.All[6];
        checks.That(MatchLoadSupply.MatchPins == 10 && MatchLoadSupply.MatchCups == 10,
            $"supply: a match gives each alliance 10 pins and 10 cups (Connor 12-26; {MatchLoadSupply.MatchPins} and {MatchLoadSupply.MatchCups})");
        var s = new MatchLoadSupply(10, 10);
        string Left(Alliance a) => $"{s.PinsLeft(a)}/{s.CupsLeft(a)}";
        checks.That(Left(Alliance.Red) == "10/10" && Left(Alliance.Blue) == "10/10",
            $"supply: a new one is full for both alliances (red {Left(Alliance.Red)}, blue {Left(Alliance.Blue)})");

        // By hand: a stack, a pin, a cup off red.
        var steps = new (MatchLoadKind kind, string after)[] { (stack, "9/9"), (pin, "8/9"), (cup, "8/8") };
        var seen = new List<string>();
        bool stepsRight = true;
        foreach (var step in steps)
        {
            bool took = s.Take(Alliance.Red, step.kind);
            seen.Add($"{step.kind.Pieces} {(took ? "taken" : "refused")} -> {Left(Alliance.Red)}");
            stepsRight &= took && Left(Alliance.Red) == step.after;
        }
        checks.That(stepsRight && Left(Alliance.Blue) == "10/10",
            $"supply: off red, a stack takes a pin and a cup, a pin alone a pin, a cup alone a cup (9/9, 8/9, 8/8), and blue keeps " +
            $"all of its own ({string.Join("; ", seen)}; blue {Left(Alliance.Blue)})");

        // Red's pins to none: then nothing with a pin, and a refused load takes nothing.
        int pinsTaken = 0;
        while (s.Take(Alliance.Red, pin) && pinsTaken < 20) pinsTaken++;
        bool refusedPin = !s.Take(Alliance.Red, pin), refusedStack = !s.Take(Alliance.Red, stack);
        checks.That(pinsTaken == 8 && Left(Alliance.Red) == "0/8" && refusedPin && refusedStack &&
                    !s.Has(Alliance.Red, pin) && !s.Has(Alliance.Red, stack) && s.Has(Alliance.Red, cup),
            $"supply: red's last 8 pins go one at a time; then a pin and a stack are refused and take nothing (the cup stays: " +
            $"{Left(Alliance.Red)}), and a cup is still there ({pinsTaken} taken)");
        int cupsTaken = 0;
        while (s.Take(Alliance.Red, cup) && cupsTaken < 20) cupsTaken++;
        checks.That(cupsTaken == 8 && Left(Alliance.Red) == "0/0" && !s.Has(Alliance.Red, cup) &&
                    s.Has(Alliance.Blue, stack) && s.Has(Alliance.Blue, pin) && s.Has(Alliance.Blue, cup),
            $"supply: then red's 8 cups, and red has nothing left while blue can still have every load ({cupsTaken} taken; red " +
            $"{Left(Alliance.Red)}, blue {Left(Alliance.Blue)})");

        // Every kind and flip, by its pieces: a stack one of each, a pin alone a pin, a cup alone a cup.
        var wrong = new List<string>();
        foreach (MatchLoadKind kind in MatchLoadKind.All.Concat(MatchLoadKind.All.Select(k => k.WithPinBottom(true))))
        {
            var one = new MatchLoadSupply(10, 10);
            string expected = kind.Pieces == MatchLoadPieces.Stack ? "9/9" : kind.Pieces == MatchLoadPieces.Pin ? "9/10" : "10/9";
            one.Take(Alliance.Blue, kind);
            string got = $"{one.PinsLeft(Alliance.Blue)}/{one.CupsLeft(Alliance.Blue)}";
            if (got != expected) wrong.Add($"'{kind}' left {got}, not {expected}");
        }
        checks.That(wrong.Count == 0, $"supply: each of the 16 (8 kinds, each flipped too) takes its own pieces" +
            (wrong.Count > 0 ? ": " + string.Join("; ", wrong) : ""));

        // No limit: a loader of no alliance, and no match on.
        int noneTaken = 0;
        for (int i = 0; i < 30; i++) if (s.Take(Alliance.None, stack)) noneTaken++;
        checks.That(noneTaken == 30 && Left(Alliance.Blue) == "10/10" && Left(Alliance.Red) == "0/0",
            $"supply: a loader of no alliance has no limit and takes from nobody ({noneTaken} of 30 stacks)");
        checks.That(MatchLoadSupply.Current == null && MatchLoadSupply.Allows(Alliance.Red, stack) && MatchLoadSupply.Allows(Alliance.Blue, cup),
            "supply: with no match on (no clock running, as in free driving) there is no supply and every load is allowed");

        // Skills: one pool of 7 and 7 for every loader. By hand: a stack at red leaves 6/6 at both; a pin at blue 5/6
        // at both; then 5 more pins at red leave 0/6, and blue is refused a pin too.
        MatchLoadSupply match = MatchLoadSupply.ForMatch(), skills = MatchLoadSupply.ForSkills();
        string Pool(Alliance a) => $"{skills.PinsLeft(a)}/{skills.CupsLeft(a)}";
        checks.That(!match.Shared && match.StartPins == 10 && match.StartCups == 10 && skills.Shared &&
                    MatchLoadSupply.SkillsPins == 7 && MatchLoadSupply.SkillsCups == 7 && Pool(Alliance.Red) == "7/7" && Pool(Alliance.Blue) == "7/7",
            $"supply: a match's is one per alliance, 10 and 10; Skills' one pool of 7 and 7 (Connor 12-26; {match}; {skills})");
        skills.Take(Alliance.Red, stack);
        string afterStack = $"{Pool(Alliance.Red)} {Pool(Alliance.Blue)}";
        skills.Take(Alliance.Blue, pin);
        string afterPin = $"{Pool(Alliance.Red)} {Pool(Alliance.Blue)}";
        int skillsPins = 0;
        while (skills.Take(Alliance.Red, pin) && skillsPins < 20) skillsPins++;
        checks.That(afterStack == "6/6 6/6" && afterPin == "5/6 5/6" && skillsPins == 5 && Pool(Alliance.Blue) == "0/6" &&
                    !skills.Has(Alliance.Blue, pin) && skills.Has(Alliance.Blue, cup),
            $"supply: Skills' loads all come out of the one pool, whichever loader (a red stack: {afterStack}; a blue pin: {afterPin}; " +
            $"then {skillsPins} red pins: blue {Pool(Alliance.Blue)}, a pin refused at blue, a cup still there)");
    }

    // ---- The spawns ----------------------------------------------------------------------------

    private static void Loads(ValidationUtil.Checks checks, StringBuilder table, MatchLoaderController loader)
    {
        Look colour = loader.Alliance == Alliance.Red ? Look.Red : loader.Alliance == Alliance.Blue ? Look.Blue : Look.Unknown;
        checks.That(colour != Look.Unknown, $"Fixture: {loader.name} is a red or a blue loader");

        // The prefab's own stack, as the yardstick for the rest.
        GameObject prefab = loader.Spawn(MatchLoadKind.All[0], 0f);
        Physics.SyncTransforms();
        Rigidbody[] prefabBodies = prefab.GetComponentsInChildren<Rigidbody>();
        Rigidbody prefabPin = prefabBodies.FirstOrDefault(b => b.name.StartsWith("Pin"));
        Rigidbody prefabCup = prefabBodies.FirstOrDefault(b => b.name.StartsWith("Cup"));
        float prefabOverlap = Overlap(prefabPin, prefabCup);
        float mouth = Mathf.Min(MatchLoadShaper.Lowest(prefabPin), MatchLoadShaper.Lowest(prefabCup));
        Object.DestroyImmediate(prefab);

        IEnumerable<MatchLoadKind> kinds = MatchLoadKind.All.Concat(MatchLoadKind.All
            .Where(k => k.Pieces == MatchLoadPieces.Stack).Select(k => k.WithPinBottom(true)));
        foreach (MatchLoadKind kind in kinds)
        {
            string name = $"{loader.name} '{kind.ToString().Replace("colour", colour.ToString().ToLower())}'";
            GameObject load = loader.Spawn(kind, 0f);
            TestRobot.WakePieces(load);   // what Play does as it spawns: the pieces' solver iterations
            Physics.SyncTransforms();
            Rigidbody[] bodies = load.GetComponentsInChildren<Rigidbody>();
            Rigidbody pin = bodies.FirstOrDefault(b => b.name.StartsWith("Pin"));
            Rigidbody cup = bodies.FirstOrDefault(b => b.name.StartsWith("Cup"));
            int pins = bodies.Count(b => b.name.StartsWith("Pin")), cups = bodies.Count(b => b.name.StartsWith("Cup"));
            checks.That(pins == (kind.HasPin ? 1 : 0) && cups == (kind.HasCup ? 1 : 0),
                $"{name}: {(kind.HasPin ? 1 : 0)} pin and {(kind.HasCup ? 1 : 0)} cup (found {pins} and {cups})");

            string asked = Asked(kind, colour), reads = Reads(pin, cup);
            checks.That(reads == asked, $"{name}: spawns {asked} (reads {reads})");

            string extra = "";
            if (kind.Pieces == MatchLoadPieces.Stack && pin != null && cup != null)
            {
                float overlap = Overlap(pin, cup);
                checks.That(overlap <= prefabOverlap + OverlapAllowance,
                    $"{name}: the pin and cup overlap {overlap:F3}, no more than the prefab's own stack ({prefabOverlap:F3}) " +
                    $"+ {OverlapAllowance}");
                extra = $"overlap {overlap:F3} (prefab {prefabOverlap:F3})";
                if (kind.PinBottom)
                {
                    float bottom = Mathf.Min(MatchLoadShaper.Lowest(pin), MatchLoadShaper.Lowest(cup));
                    float pinBelow = Middle(cup).y - Middle(pin).y;
                    checks.That(pinBelow > 0.5f && Mathf.Abs(MatchLoadShaper.Lowest(pin) - bottom) < 1e-4f && Mathf.Abs(bottom - mouth) <= AtMouth,
                        $"{name}: the pin is at the bottom, its middle {pinBelow:F2} under the cup's, its lower end the stack's bottom, " +
                        $"at the loader's mouth ({bottom:F2}, the prefab stack's {mouth:F2})");
                    extra += $", pin {pinBelow:F2} under the cup";
                }
            }
            else
            {
                Rigidbody alone = pin != null ? pin : cup;
                float bottom = alone != null ? MatchLoadShaper.Lowest(alone) : float.NaN;
                checks.That(Mathf.Abs(bottom - mouth) <= AtMouth,
                    $"{name}: starts at the loader's mouth, its bottom at {bottom:F2} where the stack's was ({mouth:F2})");
                extra = $"bottom {bottom - mouth:+0.00;-0.00} from the stack's";
            }

            // Dropped where it is: the pieces' own colliders stack them, nothing holds them.
            for (int step = 0; step < SettleSteps; step++) Physics.Simulate(0.01f);
            string settled = Reads(pin, cup);
            float pinTilt = pin != null ? Tilt(pin) : 0f, cupTilt = cup != null ? Tilt(cup) : 0f;
            bool upright = pinTilt <= Upright && cupTilt <= Upright;
            string nest = "";
            bool nested = true;
            if (kind.Pieces == MatchLoadPieces.Stack && pin != null && cup != null)
            {
                // The pin's lower end inside the cup's top or, flipped, its upper end inside the cup's bottom.
                Vector3 axis = Axis(cup), between = Middle(pin) - Middle(cup);
                float off = (between - axis * Vector3.Dot(between, axis)).magnitude;
                float into = kind.PinBottom ? MatchLoadShaper.Lowest(cup) - Top(pin) : MatchLoadShaper.Lowest(pin) - Top(cup);
                nested = off <= OnAxis && into <= -InsideCup && (Middle(pin).y < Middle(cup).y) == kind.PinBottom;
                nest = $", the pin {off:F2} off the cup's axis, {(kind.PinBottom ? "under" : "over")} it and {-into:F2} inside";
            }
            checks.That(settled == asked && upright && nested,
                $"{name}: 3 s after it spawned it still reads {asked} (reads {settled}), has not tipped over (pin {pinTilt:F0}, cup " +
                $"{cupTilt:F0} degrees from upright, at most {Upright})" +
                (kind.Pieces == MatchLoadPieces.Stack ? $" and is still nested the way it was made (at most {OnAxis} off, at least {InsideCup} inside{nest})" : ""));
            table.AppendLine($"  {name,-58} {reads,-34} {extra}; after 3 s {(settled == asked && upright && nested ? "as asked" : "NOT as asked")}" +
                             $", tilts {pinTilt:F0}/{cupTilt:F0}{nest}");
            Object.DestroyImmediate(load);
        }
    }

    // ---- The gate ------------------------------------------------------------------------------

    private const int GateSteps = 200;              // 2 s at 100 Hz, for a move or a wait
    private const int CupLandSteps = 50;            // the cup's 0.5 s to land before the gate starts down
    private const float IntoGate = 0.02f;           // units a piece may sit inside the gate: resting contact, not a jam
    private const int OnTopSteps = 5;               // steps a piece riding down on the gate may hold it, landing on it

    private static void Gate(ValidationUtil.Checks checks, StringBuilder table, MatchLoaderController loader)
    {
        Transform gate = new SerializedObject(loader).FindProperty("movingAssembly").objectReferenceValue as Transform;
        checks.That(gate != null, $"Fixture: {loader.name} has a gate");
        if (gate == null) return;
        Collider[] gateColliders = gate.GetComponentsInChildren<Collider>(true).Where(c => !c.isTrigger).ToArray();
        Vector3 rest = gate.localPosition;
        loader.StepGate(false, 0f);   // learns where the gate rests, as its Start does in Play

        int up = MoveGate(loader, true), down = MoveGate(loader, false);
        bool home = (gate.localPosition - rest).magnitude < 1e-4f;
        checks.That(up <= GateSteps && down <= GateSteps && home,
            $"{loader.name}: with nothing under it the gate goes up and comes all the way back down (up in {up} steps, down in " +
            $"{down}, at most {GateSteps}; back at its rest {home})");
        if (gateColliders.Length == 0)
        {
            table.AppendLine($"  {loader.name,-58} gate: no colliders, nothing to wait for; up {up}, down {down} steps");
            return;
        }

        MoveGate(loader, true);
        GameObject cup = loader.Spawn(MatchLoadKind.All[6], loader.ManualSpawnExtraHeight);
        TestRobot.WakePieces(cup);
        for (int i = 0; i < CupLandSteps; i++) Physics.Simulate(0.01f);
        float deepest = 0f;
        int waited = 0;
        for (int i = 0; i < GateSteps; i++)
        {
            Physics.Simulate(0.01f);
            loader.StepGate(false, 0.01f);
            if (loader.GateWaiting) waited++;
            deepest = Mathf.Max(deepest, IntoGateBy(cup, gateColliders));
        }
        checks.That(deepest <= IntoGate && waited > 0,
            $"{loader.name}: let down with a lone cup left under it, the gate waits for it ({waited} of {GateSteps} steps) and never " +
            $"runs into it (deepest {deepest:F3} inside the gate, at most {IntoGate}; before 12-26, 0.10-0.22)");

        Object.DestroyImmediate(cup);
        Physics.SyncTransforms();
        int after = MoveGate(loader, false);
        home = (gate.localPosition - rest).magnitude < 1e-4f;
        checks.That(after <= GateSteps && home,
            $"{loader.name}: once the cup is taken away the gate comes all the way down ({after} steps, at most {GateSteps})");
        table.AppendLine($"  {loader.name,-58} gate: up {up}, down {down} steps; with a cup under it waited {waited} of {GateSteps} " +
                         $"steps, deepest {deepest:F3} inside; down {after} steps once it was taken");
    }

    // ---- The gate's rule, on a made-up loader --------------------------------------------------
    // A flat gate (4 x 4, 0.5 thick) resting on a floor, lifted 3 along its parent's local Z (turned to world up, as
    // the field's loaders lift along theirs), and a box piece (1 x 1.2 x 1) named as a cup. Each case: the gate up,
    // the piece placed and left 0.5 s, then the gate let down for 2 s.
    //   - under the gate, on the floor: it waits, the whole 2 s;
    //   - resting on top of the raised gate: it comes down (the gate moves away from the piece, which rides down),
    //     held at most OnTopSteps by the piece landing on it hard as it slows (1 step; with no slack, 15);
    //   - on the floor just beside the gate (0.03 off its side): it comes down;
    //   - carried (kinematic) under the gate: it comes down (two kinematic bodies do not collide).
    private static void GateRules(ValidationUtil.Checks checks)
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.localScale = new Vector3(40f, 1f, 40f);
        floor.transform.position = new Vector3(0f, -0.5f, 0f);
        var host = new GameObject("MatchLoaderRedRuleTest");
        host.transform.rotation = Quaternion.Euler(-90f, 0f, 0f);   // its local Z is world up
        var gate = new GameObject("Gate");
        gate.transform.SetParent(host.transform, false);
        gate.transform.localPosition = new Vector3(0f, 0f, 0.25f);   // resting on the floor
        gate.AddComponent<BoxCollider>().size = new Vector3(4f, 4f, 0.5f);   // local (x, y, z) = world (x, z, y)
        MatchLoaderController loader = host.AddComponent<MatchLoaderController>();
        var so = new SerializedObject(loader);
        so.FindProperty("movingAssembly").objectReferenceValue = gate.transform;
        so.FindProperty("liftHeight").floatValue = 3f;
        so.FindProperty("liftSpeed").floatValue = 10f;
        so.ApplyModifiedPropertiesWithoutUndo();
        Physics.SyncTransforms();
        loader.StepGate(false, 0f);   // learns where it rests

        string Case(Vector3 bottom, bool kinematic, out int waited, out bool home)
        {
            MoveGate(loader, true);
            var piece = new GameObject("CupRuleTest");
            piece.transform.position = bottom + Vector3.up * 0.6f;
            piece.AddComponent<BoxCollider>().size = new Vector3(1f, 1.2f, 1f);
            var body = piece.AddComponent<Rigidbody>();
            body.mass = 0.07f;
            body.isKinematic = kinematic;
            Physics.SyncTransforms();
            for (int i = 0; i < CupLandSteps; i++) Physics.Simulate(0.01f);
            waited = 0;
            for (int i = 0; i < GateSteps; i++)
            {
                Physics.Simulate(0.01f);
                if (loader.StepGate(false, 0.01f)) break;
                if (loader.GateWaiting) waited++;
            }
            home = Mathf.Abs(gate.transform.position.y - 0.25f) < 1e-3f;
            string at = $"the piece's bottom ends {piece.GetComponent<Collider>().bounds.min.y:F2} up";
            Object.DestroyImmediate(piece);
            MoveGate(loader, false);
            return at;
        }

        string under = Case(Vector3.zero, false, out int waitedUnder, out bool homeUnder);
        checks.That(waitedUnder == GateSteps && !homeUnder,
            $"Made-up loader: a loose piece on the floor under the gate holds it up the whole {GateSteps} steps (waited {waitedUnder}; " +
            $"came down {homeUnder}; {under})");
        string onTop = Case(new Vector3(0f, 3.5f, 0f), false, out int waitedTop, out bool homeTop);
        checks.That(homeTop && waitedTop <= OnTopSteps,
            $"Made-up loader: a piece resting on top of the raised gate does not hold it up; it comes down (came down {homeTop}, " +
            $"waited {waitedTop} steps, at most {OnTopSteps}; {onTop})");
        string beside = Case(new Vector3(2.53f, 0f, 0f), false, out int waitedBeside, out bool homeBeside);
        checks.That(homeBeside && waitedBeside == 0,
            $"Made-up loader: a piece on the floor 0.03 off the gate's side does not hold it up (came down {homeBeside}, waited " +
            $"{waitedBeside} steps; {beside})");
        string carried = Case(Vector3.zero, true, out int waitedCarried, out bool homeCarried);
        checks.That(homeCarried && waitedCarried == 0,
            $"Made-up loader: a carried (kinematic) piece under the gate does not hold it up (came down {homeCarried}, waited " +
            $"{waitedCarried} steps; {carried})");
    }

    // Physics steps, then the loader's own gate step after each, as its coroutine runs; how many until it arrived
    // (GateSteps + 1 if it never did).
    private static int MoveGate(MatchLoaderController loader, bool up)
    {
        for (int i = 0; i < GateSteps; i++)
        {
            Physics.Simulate(0.01f);
            if (loader.StepGate(up, 0.01f)) return i + 1;
        }
        return GateSteps + 1;
    }

    private static float IntoGateBy(GameObject load, Collider[] gateColliders)
    {
        float deepest = 0f;
        foreach (Collider mine in load.GetComponentsInChildren<Collider>())
        {
            if (mine.isTrigger) continue;
            foreach (Collider g in gateColliders)
                if (Physics.ComputePenetration(mine, mine.transform.position, mine.transform.rotation,
                                               g, g.transform.position, g.transform.rotation, out _, out float d))
                    deepest = Mathf.Max(deepest, d);
        }
        return deepest;
    }

    private static string Asked(MatchLoadKind kind, Look colour)
    {
        var parts = new List<string>();
        if (kind.HasPin) parts.Add(kind.ColourUp ? $"pin Yellow/{colour}" : $"pin {colour}/Yellow");
        if (kind.HasCup) parts.Add(kind.GreyUp ? "cup Clear/Opaque" : "cup Opaque/Clear");
        return string.Join(", ", parts);
    }

    // Each piece's halves, lower/upper.
    private static string Reads(Rigidbody pin, Rigidbody cup)
    {
        var parts = new List<string>();
        foreach ((string what, Rigidbody body) in new[] { ("pin", pin), ("cup", cup) })
            if (body != null)
                parts.Add(PieceHalves.TryRead(body, Vector3.up, out Look lower, out Look upper) ? $"{what} {lower}/{upper}" : $"{what} ?");
        return string.Join(", ", parts);
    }

    // The piece's long axis, from one half's middle to the other's, pointing up.
    private static Vector3 Axis(Rigidbody piece)
    {
        MeshRenderer[] halves = piece.GetComponentsInChildren<MeshRenderer>()
            .Where(r => PieceHalves.Classify(r.sharedMaterial) != Look.Unknown).ToArray();
        if (halves.Length != 2) return Vector3.down;   // reads as tipped over
        Vector3 axis = (halves[1].bounds.center - halves[0].bounds.center).normalized;
        return Vector3.Dot(axis, Vector3.up) < 0f ? -axis : axis;
    }

    private static float Tilt(Rigidbody piece) => Vector3.Angle(Axis(piece), Vector3.up);

    private static Vector3 Middle(Rigidbody piece)
    {
        MeshRenderer[] renderers = piece.GetComponentsInChildren<MeshRenderer>();
        Bounds bounds = renderers[0].bounds;
        foreach (MeshRenderer r in renderers) bounds.Encapsulate(r.bounds);
        return bounds.center;
    }

    private static float Top(Rigidbody piece) => piece.GetComponentsInChildren<Collider>().Max(c => c.bounds.max.y);

    // The deepest any of a's colliders sits inside any of b's.
    private static float Overlap(Rigidbody a, Rigidbody b)
    {
        if (a == null || b == null) return float.NaN;
        float worst = 0f;
        foreach (Collider ca in a.GetComponentsInChildren<Collider>())
        foreach (Collider cb in b.GetComponentsInChildren<Collider>())
            if (Physics.ComputePenetration(ca, ca.transform.position, ca.transform.rotation, cb, cb.transform.position, cb.transform.rotation,
                    out _, out float depth))
                worst = Mathf.Max(worst, depth);
        return worst;
    }
}
