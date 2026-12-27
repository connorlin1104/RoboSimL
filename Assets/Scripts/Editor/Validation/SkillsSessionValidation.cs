using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Look = PieceHalves.Look;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the full field: Skills (Connor 12-26), played as the Home screen plays it.
//
//   - The field opened straight in the Editor plays a Match: no clock (Match Timer off), a pin on each of the 5
//     neutral goals, a red and a blue score.
//   - Home's Skills button (HomeScreenController.OnSkillsPressed) loads the field in Skills:
//       - a 1:00 clock of driver control, no autonomous, though Match Timer is off;
//       - one pool of 7 pins and 7 cups; the 5 pins on the goals taken off the field and nothing else, so no goal
//         holds a pin; one robot, the player's, red, with its preload;
//       - one SKILLS score in red's place and no blue one, the counter at 7 and 7.
//   - The pool is shared: a pin from a red loader and a cup from a blue one both come out of it.
//   - The score, worked out by hand: a yellow/yellow pin on a red alliance goal is 0 with its quadrant's Toggle
//     yellow, 10 with it red, and 0 with it blue (a match would give blue 10). A red/blue pin on a blue alliance
//     goal, blue half up, adds 5. A yellow/yellow pin on that quadrant's neutral goal adds nothing until its Toggle
//     is blue, then 10.
//   - A short Skills run to its final: the Skills final panel, its total and its rows.
//   - Reset plays Skills again, the goals emptied again. Home's Match button (OnMatchPressed) plays a Match again.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod SkillsSessionValidation.RunBatch [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). Gives the player the test AI
// robot's model and puts the selection back. The field scene is opened and never saved.
[InitializeOnLoad]
public static class SkillsSessionValidation
{
    private const string Name = "SkillsSessionValidation";
    private const float SettleSeconds = 2f;
    private const float LoadSeconds = 15f;        // the longest a field load is waited for
    private const float ArriveSeconds = 8f;       // a dropped pin to come to rest, a knocked Toggle to stop
    private const float KnockRadPerSec = 45f;     // one face on a Toggle (MatchPlaySession)
    private const float LastSkillsSeconds = 0.5f; // the short run to the final
    private const float FinalWithin = MatchClock.FinalWithinSeconds + 2f;
    private const int NeutralGoals = 5;

    private static readonly MatchLoadKind PinLoad = MatchLoadKind.All[4], CupLoad = MatchLoadKind.All[6];

    static SkillsSessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 360);

    public static void RunBatch()
    {
        RequireBatchMode(Name);
        EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        GiveThePlayer(Name, AddTestAiRobot.AiPrefabPath);
        Begin(Name, preload: true);
    }

    private sealed class Field
    {
        public MatchScoreboard Board;
        public MatchClock Clock;
        public MatchHud Hud;
        public SkillsSetup Setup;
        public RobotMotorController[] Drives = new RobotMotorController[0];
        public GameObject PlayerRobot;
        public bool Complete => Board != null && Board.Layout != null && Clock != null && Hud != null && Hud.RedText != null &&
                                Hud.BluePanel != null && PlayerRobot != null;

        public static Field Find()
        {
            var f = new Field { Board = Object.FindAnyObjectByType<MatchScoreboard>() };
            f.Clock = f.Board != null ? f.Board.GetComponent<MatchClock>() : null;
            f.Hud = f.Board != null ? f.Board.GetComponent<MatchHud>() : null;
            f.Setup = Object.FindAnyObjectByType<SkillsSetup>();
            f.Drives = Object.FindObjectsByType<RobotMotorController>();
            f.PlayerRobot = Object.FindObjectsByType<RobotSpawner>().Select(s => s.SpawnedRobot).FirstOrDefault(r => r != null);
            return f;
        }
    }

    private sealed class Loaded { public Field Field; public float PressedAt; }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Doing = "a match first";
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        Field match = Field.Find();
        Claim(match.Complete, "Fixture: the field has its scoreboard, clock and HUD, and the player's robot");
        if (!match.Complete) yield break;
        string[] matchGoals = GoalsWithAPin();
        Claim(GameModeSettings.Current == GameModeSettings.Mode.Match && !match.Clock.Skills && match.Clock.State == MatchClock.Phase.Off &&
              !match.Board.Skills && match.Setup == null && match.Hud.BluePanel.gameObject.activeInHierarchy &&
              match.Hud.RedText.text.Contains("RED"),
            $"The field opened straight in the Editor plays a Match: no clock with Match Timer off ({match.Clock.State}), " +
            $"a red and a blue score ('{match.Hud.RedText.text}', blue shown {match.Hud.BluePanel.gameObject.activeInHierarchy}), no Skills setup");
        Claim(matchGoals.Length == NeutralGoals && matchGoals.All(g => g.StartsWith("GoalNeutral")),
            $"...and a pin on each of the {NeutralGoals} neutral goals ({string.Join(", ", matchGoals)})");
        List<string> pinsInMatch = FieldPins();

        // ---- Skills, from Home's Skills button ----
        Doing = "Home's Skills button";
        var loaded = new Loaded();
        foreach (object _ in PressHome(match, nameof(HomeScreenController.OnSkillsPressed), loaded)) yield return null;
        Field skills = loaded.Field;
        Claim(skills != null && skills.Complete && skills.Clock.State != MatchClock.Phase.Off && skills.Setup != null && skills.Setup.Done,
            $"Home's Skills button loads the field, and it starts ({(skills?.Clock != null ? skills.Clock.State.ToString() : "no clock")}, " +
            $"Skills setup {(skills?.Setup == null ? "none" : skills.Setup.Done ? "done" : "not done")})");
        if (skills == null || !skills.Complete || skills.Setup == null) yield break;
        MatchClock clock = skills.Clock;
        MatchScoreboard board = skills.Board;
        MatchHud hud = skills.Hud;
        float since = Time.time - loaded.PressedAt;
        Claim(GameModeSettings.Skills && clock.Skills && clock.State == MatchClock.Phase.Running && !MatchTimerSettings.On &&
              clock.DriverSeconds == GameModeSettings.SkillsSeconds && clock.PhaseRemaining <= GameModeSettings.SkillsSeconds &&
              clock.PhaseRemaining >= GameModeSettings.SkillsSeconds - since - 0.5f && Mathf.Approximately(clock.Remaining, clock.PhaseRemaining),
            $"Skills starts its own {MatchClock.Show(GameModeSettings.SkillsSeconds)} of driver control, no autonomous and no pause, " +
            $"with Match Timer off ({clock.State}, {clock.PhaseRemaining:0.0} s left {since:0.0} s after the press, driver period " +
            $"{clock.DriverSeconds} s, {clock.Remaining:0.0} s to the buzzer; Match Timer {(MatchTimerSettings.On ? "on" : "off")})");

        MatchLoadSupply supply = clock.Supply;
        Claim(supply != null && supply.Shared && Left(supply, Alliance.Red) == "7/7" && Left(supply, Alliance.Blue) == "7/7" &&
              supply.StartPins == MatchLoadSupply.SkillsPins && supply.StartCups == MatchLoadSupply.SkillsCups,
            $"...with one pool of {MatchLoadSupply.SkillsPins} pins and {MatchLoadSupply.SkillsCups} cups for every loader ({supply})");

        // The goals: the 5 pins off, nothing else.
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        List<string> pinsInSkills = FieldPins(), gone = pinsInMatch.ToList();
        foreach (string pin in pinsInSkills) gone.Remove(pin);
        string[] skillsGoals = GoalsWithAPin();
        Claim(skills.Setup.PinsTaken.Count == NeutralGoals &&
              skills.Setup.PinsTaken.OrderBy(n => n).SequenceEqual(gone.OrderBy(n => n)) && pinsInSkills.Count == pinsInMatch.Count - NeutralGoals,
            $"Skills takes the {NeutralGoals} pins off the goals and no other piece: it took {string.Join(", ", skills.Setup.PinsTaken)}; " +
            $"the field has {pinsInSkills.Count} pins to the match's {pinsInMatch.Count}, missing {string.Join(", ", gone)}");
        Claim(skillsGoals.Length == 0, $"...so no goal holds a pin ({(skillsGoals.Length == 0 ? "none" : string.Join(", ", skillsGoals))})");

        // One robot, the player's, with its preload.
        MatchPreload preload = skills.PlayerRobot.GetComponent<MatchPreload>();
        Claim(skills.Drives.Length == 1 && skills.Drives[0].transform.IsChildOf(skills.PlayerRobot.transform) &&
              RobotAlliance.Of(skills.Drives[0]) == Alliance.Red && preload != null && preload.Pin != null,
            $"One robot: the player's, red, holding its preload ({skills.Drives.Length} robot(s); " +
            $"{(skills.Drives.Length > 0 ? RobotAlliance.Of(skills.Drives[0]).ToString() : "-")}; preload {(preload == null ? "none" : preload.Pin != null ? preload.Pin.name : preload.Why)})");

        // The HUD.
        Image redBack = hud.RedPanel.GetComponent<Image>();
        float wide = hud.RedText.GetPreferredValues(MatchHud.Label(MatchHud.SkillsWord, 888)).x;
        Claim(board.Skills && board.Total == 0 && hud.RedPanel.gameObject.activeInHierarchy && !hud.BluePanel.gameObject.activeInHierarchy &&
              hud.RedText.text == MatchHud.Label(MatchHud.SkillsWord, 0) && redBack.color == MatchHud.SkillsColour,
            $"One score, SKILLS 0, in red's place and the clock's colour, and no blue one ('{hud.RedText.text}', blue shown " +
            $"{hud.BluePanel.gameObject.activeInHierarchy}, total {board.Total})");
        Claim(wide <= hud.RedText.rectTransform.rect.width,
            $"...and 'SKILLS 888' fits its panel ({wide:0} of {hud.RedText.rectTransform.rect.width:0} units)");
        string time = hud.ClockText.text;
        Claim(hud.ClockPanel.gameObject.activeInHierarchy && !time.Contains(MatchHud.AutoWord) &&
              (time == MatchClock.Show(clock.PhaseRemaining) || time == MatchClock.Show(clock.PhaseRemaining + 0.1f)) &&
              hud.LoadCounter != null && hud.LoadCounter.gameObject.activeInHierarchy && hud.PinsLeftText.text == "7" && hud.CupsLeftText.text == "7",
            $"The clock reads the driver period's time left, no AUTO, and the counter 7 and 7 ('{time}' with " +
            $"{clock.PhaseRemaining:0.0} s left; counter {hud.PinsLeftText?.text} and {hud.CupsLeftText?.text})");

        // ---- One pool ----
        Doing = "loads from both alliances' loaders";
        MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>().OrderBy(l => l.name).ToArray();
        MatchLoaderController red = loaders.FirstOrDefault(l => l.Alliance == Alliance.Red);
        MatchLoaderController blue = loaders.FirstOrDefault(l => l.Alliance == Alliance.Blue);
        Collider onTape = RobotRoot.Chassis(skills.Drives[0]).GetComponentsInChildren<Collider>()
            .FirstOrDefault(c => !c.isTrigger && c.attachedArticulationBody != null && c.attachedArticulationBody.CompareTag("Player"));
        Claim(red != null && blue != null && onTape != null, "Fixture: a red loader, a blue one, and the player's robot to stand on their tape");
        if (red == null || blue == null || onTape == null) yield break;
        red.OnTapeEntered(onTape);
        GameObject redLoad = red.RequestSpawn(PinLoad);
        red.OnTapeExited(onTape);
        string afterRed = $"{Left(supply, Alliance.Red)} at red, {Left(supply, Alliance.Blue)} at blue";
        blue.OnTapeEntered(onTape);
        GameObject blueLoad = blue.RequestSpawn(CupLoad);
        blue.OnTapeExited(onTape);
        string afterBlue = $"{Left(supply, Alliance.Red)} at red, {Left(supply, Alliance.Blue)} at blue";
        bool bothFed = redLoad != null && blueLoad != null;
        if (redLoad != null) Object.Destroy(redLoad);
        if (blueLoad != null) Object.Destroy(blueLoad);
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(bothFed && afterRed == "6/7 at red, 6/7 at blue" && afterBlue == "6/6 at red, 6/6 at blue" &&
              hud.PinsLeftText.text == "6" && hud.CupsLeftText.text == "6",
            $"Both alliances' loaders feed from the one pool: a pin from {red.name} leaves {afterRed}, then a cup from {blue.name} " +
            $"{afterBlue}; the counter {hud.PinsLeftText.text} and {hud.CupsLeftText.text}");

        // ---- The score ----
        Doing = "scoring Skills";
        FieldLayout layout = board.Layout;
        FieldLayout.Quadrant redQuadrant = layout.Quadrants.FirstOrDefault(q => q.AllianceGoal == Alliance.Red && q.Toggle != null);
        FieldLayout.Quadrant blueQuadrant = layout.Quadrants.FirstOrDefault(q => q.AllianceGoal == Alliance.Blue && q.Toggle != null);
        GoalStack redGoal = redQuadrant?.Goals.FirstOrDefault(g => g.name.StartsWith("GoalRed"));
        GoalStack blueGoal = blueQuadrant?.Goals.FirstOrDefault(g => g.name.StartsWith("GoalBlue"));
        GoalStack blueNeutral = blueQuadrant?.Goals.FirstOrDefault(g => g.name.StartsWith("GoalNeutral"));
        Claim(redGoal != null && blueGoal != null && blueNeutral != null && redQuadrant.ToggleColour == FieldColour.Yellow &&
              blueQuadrant.ToggleColour == FieldColour.Yellow,
            $"Fixture: a quadrant with a red alliance goal ({redQuadrant?.Name}: {redGoal?.name}) and one with a blue alliance goal " +
            $"and a neutral goal ({blueQuadrant?.Name}: {blueGoal?.name}, {blueNeutral?.name}), both Toggles yellow");
        if (redGoal == null || blueGoal == null || blueNeutral == null) yield break;

        var result = new List<string>();
        foreach (object _ in DropOn(redGoal, "PinYellowYellow", Look.Yellow, result)) yield return null;
        foreach (object _ in Expect(board, hud, 0,
            $"A yellow/yellow pin on {redGoal.name} with its Toggle yellow: 0, the yellow half nobody's ({result.LastOrDefault()})")) yield return null;
        foreach (object _ in Turn(redQuadrant, FieldColour.Red)) yield return null;
        foreach (object _ in Expect(board, hud, 10,
            $"...the {redQuadrant.Name} Toggle red: 10, the yellow half counts (Toggle {redQuadrant.ToggleColour})")) yield return null;
        foreach (object _ in Turn(redQuadrant, FieldColour.Blue)) yield return null;
        foreach (object _ in Expect(board, hud, 0,
            $"...the {redQuadrant.Name} Toggle blue: 0, it is a red alliance goal's quadrant (a match would give blue 10; " +
            $"Toggle {redQuadrant.ToggleColour}, red {board.Red}, blue {board.Blue})")) yield return null;
        foreach (object _ in DropOn(blueGoal, "PinRedBlue", Look.Red, result)) yield return null;
        foreach (object _ in Expect(board, hud, 5,
            $"A red/blue pin on {blueGoal.name}, its blue half up: 5, a blue half counts as a red one would ({result.LastOrDefault()}; " +
            $"red {board.Red}, blue {board.Blue})")) yield return null;
        foreach (object _ in DropOn(blueNeutral, "PinYellowYellow", Look.Yellow, result)) yield return null;
        foreach (object _ in Expect(board, hud, 5,
            $"A yellow/yellow pin on {blueNeutral.name} with the {blueQuadrant.Name} Toggle yellow: still 5 ({result.LastOrDefault()})")) yield return null;
        foreach (object _ in Turn(blueQuadrant, FieldColour.Blue)) yield return null;
        foreach (object _ in Expect(board, hud, 15,
            $"...the {blueQuadrant.Name} Toggle blue: 15, its yellow counts on the neutral goal of a blue alliance goal's quadrant " +
            $"(Toggle {blueQuadrant.ToggleColour})")) yield return null;

        // ---- The final ----
        Doing = "a short Skills run to its final";
        clock.StartSkills(LastSkillsSeconds);
        float started = Time.time;
        while (clock.State != MatchClock.Phase.Final && Time.time - started < LastSkillsSeconds + FinalWithin) yield return null;
        foreach (object _ in Hold(0.2f)) yield return null;
        string final = hud.FinalText.text;
        Claim(clock.State == MatchClock.Phase.Final && board.Frozen && hud.FinalPanel.gameObject.activeInHierarchy &&
              final.Contains("SKILLS SCORE") && final.Contains($"<b>{board.Total}</b>") && board.Total == 15 &&
              final.Contains("halves (5 each)<pos=84%>0\n") && final.Contains("halves (5 each)<pos=84%>5\n") &&
              final.Contains("Yellow halves (10 each)<pos=84%>10\n") && !final.Contains("BLUE ") &&
              !hud.BluePanel.gameObject.activeInHierarchy && !hud.LoadCounter.gameObject.activeInHierarchy,
            $"At its final Skills shows its own panel: SKILLS SCORE {board.Total}, red halves 0, blue halves 5, yellow 10; " +
            $"no blue score, no counter ({clock.State}; panel '{final.Replace("\n", " | ")}')");

        // ---- Reset: Skills again ----
        Doing = "Reset in Skills";
        var again = new Loaded();
        foreach (object _ in PressReset(skills, again)) yield return null;
        Field reset = again.Field;
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        string[] resetGoals = GoalsWithAPin();
        Claim(reset != null && reset.Complete && reset.Clock.Skills && reset.Clock.State == MatchClock.Phase.Running &&
              reset.Setup != null && reset.Setup.PinsTaken.Count == NeutralGoals && resetGoals.Length == 0 &&
              Left(reset.Clock.Supply, Alliance.Red) == "7/7",
            $"Reset plays Skills again: a new 1:00, the goals emptied again, the pool full " +
            $"({reset?.Clock?.State}; Skills {reset?.Clock?.Skills}; took {reset?.Setup?.PinsTaken.Count}; goals with a pin " +
            $"{resetGoals.Length}; {reset?.Clock?.Supply})");
        if (reset == null || !reset.Complete) yield break;

        // ---- Home's Match button ----
        Doing = "Home's Match button";
        var back = new Loaded();
        foreach (object _ in PressHome(reset, nameof(HomeScreenController.OnMatchPressed), back)) yield return null;
        Field matchAgain = back.Field;
        foreach (object _ in Hold(SettleSeconds)) yield return null;
        string[] againGoals = GoalsWithAPin();
        Claim(matchAgain != null && matchAgain.Complete && GameModeSettings.Current == GameModeSettings.Mode.Match &&
              !matchAgain.Clock.Skills && matchAgain.Clock.State == MatchClock.Phase.Off && matchAgain.Setup == null &&
              !matchAgain.Board.Skills && againGoals.Length == NeutralGoals && matchAgain.Hud.BluePanel.gameObject.activeInHierarchy &&
              matchAgain.Hud.RedText.text.Contains("RED"),
            $"Home's Match button plays a Match again: no clock with Match Timer off, a pin on each neutral goal, red and blue " +
            $"scores ({matchAgain?.Clock?.State}; goals with a pin {againGoals.Length}; '{matchAgain?.Hud?.RedText?.text}')");
    }

    // A disabled HomeScreenController's `press` (OnSkillsPressed, OnMatchPressed): the Home screen's own button
    // handler, with no Home screen to build. Disabled, its Start never runs; the press loads the field.
    private static IEnumerable<object> PressHome(Field old, string press, Loaded got)
    {
        var host = new GameObject("SkillsSessionHome");
        HomeScreenController home = host.AddComponent<HomeScreenController>();
        home.enabled = false;
        typeof(HomeScreenController).GetMethod(press).Invoke(home, null);
        foreach (object step in WaitForNewField(old, got)) yield return step;
    }

    private static IEnumerable<object> PressReset(Field old, Loaded got)
    {
        Button reset = GameObject.Find(MatchHud.ResetButtonName)?.GetComponent<Button>();
        Claim(reset != null, "Fixture: the Reset button");
        if (reset == null) yield break;
        reset.onClick.Invoke();
        foreach (object step in WaitForNewField(old, got)) yield return step;
    }

    // Until the field has loaded again and its clock and setup have started.
    private static IEnumerable<object> WaitForNewField(Field old, Loaded got)
    {
        got.PressedAt = Time.time;
        while (Time.time - got.PressedAt < LoadSeconds)
        {
            yield return null;
            MatchClock found = Object.FindAnyObjectByType<MatchClock>();
            if (found == null || found == old.Clock) continue;
            Field field = Field.Find();
            bool started = !GameModeSettings.Skills || (found.State != MatchClock.Phase.Off && field.Setup != null && field.Setup.Done);
            if (field.Complete && started) { got.Field = field; yield break; }
        }
    }

    // Stands a loose `prefix` pin over `goal`, its `down` half at the bottom, and waits for it to come to rest there.
    private static IEnumerable<object> DropOn(GoalStack goal, string prefix, Look down, List<string> result)
    {
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).OrderBy(rb => rb.name)
            .FirstOrDefault(rb => rb.name.StartsWith(prefix) && MatchValidation.IsLoose(rb));
        Claim(pin != null, $"Fixture: a loose {prefix} pin for {goal.name}");
        if (pin == null) yield break;
        MatchValidation.Drop(goal, pin, down, 0.5f);
        float dropped = Time.time;
        while (!goal.IsSeated(pin) && Time.time - dropped < ArriveSeconds) yield return null;
        foreach (object _ in Hold(0.5f)) yield return null;
        result.Add($"{goal.name} '{StackOf(goal)}'");
        Claim(goal.IsSeated(pin), $"Fixture: {pin.name} came to rest on {goal.name} ('{StackOf(goal)}')");
    }

    // Knocks `q`'s Toggle on a face at a time, at most 3, until it is set to `wanted`.
    private static IEnumerable<object> Turn(FieldLayout.Quadrant q, FieldColour wanted)
    {
        RollerSnap toggle = q.Toggle;
        Rigidbody body = toggle.GetComponent<Rigidbody>();
        for (int knock = 0; knock < 3 && q.ToggleColour != wanted; knock++)
        {
            FieldColour before = ToggleReading.Showing(toggle, -q.Direction);
            body.angularVelocity = MatchValidation.AxisOf(toggle) * KnockRadPerSec;
            float knocked = Time.time;
            yield return null;
            while (!(toggle.Seated && ToggleReading.Showing(toggle, -q.Direction) != before) && Time.time - knocked < ArriveSeconds)
                yield return null;
            foreach (object _ in Hold(0.5f)) yield return null;
        }
        Claim(q.ToggleColour == wanted, $"Fixture: the {q.Name} Toggle knocked round to {wanted} (it is {q.ToggleColour})");
    }

    // The score and the HUD agree on `total` once the scoreboard has looked again.
    private static IEnumerable<object> Expect(MatchScoreboard board, MatchHud hud, int total, string what)
    {
        foreach (object _ in Hold(MatchScoreboard.LookEverySeconds * 2f)) yield return null;
        Claim(board.Skills && board.Total == total && board.Total == board.Red + board.Blue &&
              hud.RedText.text == MatchHud.Label(MatchHud.SkillsWord, total),
            $"{what} [SKILLS {board.Total}, the HUD '{hud.RedText.text}']");
    }

    private static string StackOf(GoalStack goal)
    {
        var stack = new List<MatchRules.StackPiece>();
        PieceHalves.ReadGoal(goal, stack);
        return MatchValidation.Describe(stack);
    }

    private static string[] GoalsWithAPin()
    {
        var stack = new List<MatchRules.StackPiece>();
        return Object.FindObjectsByType<GoalStack>(FindObjectsInactive.Exclude).OrderBy(g => g.name)
            .Where(g => { PieceHalves.ReadGoal(g, stack); return stack.Any(p => p.IsPin); }).Select(g => g.name).ToArray();
    }

    // The field's own pins by name, leaving out any a loader made (a preload, a match load): those hang under a load.
    private static List<string> FieldPins() => Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude)
        .Where(rb => rb.name.StartsWith("Pin") && GamePiece.IsPiece(rb.gameObject) && rb.transform.parent != null &&
                     rb.transform.parent.name.StartsWith("Pins"))
        .Select(rb => rb.name).ToList();

    private static string Left(MatchLoadSupply supply, Alliance alliance) =>
        supply == null ? "none" : $"{supply.PinsLeft(alliance)}/{supply.CupsLeft(alliance)}";
}
