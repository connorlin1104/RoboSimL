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
        string restoreTo = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
        try
        {
            EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
            Physics.simulationMode = SimulationMode.Script;
            MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>(FindObjectsInactive.Exclude)
                .OrderBy(l => l.name).ToArray();
            checks.That(loaders.Length == 4, $"Fixture: the full field has 4 match loaders, found {loaders.Length}");
            foreach (MatchLoaderController loader in loaders) Loads(checks, table, loader);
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
