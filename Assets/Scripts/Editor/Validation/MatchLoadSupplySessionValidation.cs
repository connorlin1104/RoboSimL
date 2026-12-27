using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using static HeadlessPlaySession;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the full field with the test AI robot (blue, standing still): the match-load
// limits (Connor 12-26: 10 pins and 10 cups per alliance in a timed match, preloads extra, free driving unlimited)
// and the counter that shows them.
//
//   - Free driving: no supply and no counter.
//   - A match starts every alliance full, 10 and 10, and the counter shows red's 10 and 10.
//   - A preload (MatchPreload.Give) takes nothing.
//   - The player on a red loader's tape, a pin alone chosen, R ten times: ten loads of one pin each, red's pins
//     going 9, 8 ... 0 and the counter with them, blue's untouched. Then Match Load is grey, the counter's 0 is
//     amber, and an 11th press drops nothing.
//   - The picker: every load with a pin dimmed and refused, the cups still there, its button's drawing dimmed. A cup
//     chosen: Match Load lit again, and a cup drops (red's cups 9).
//   - Automatic Matchloading takes from the same supply: a cup on driving onto the tape, nothing once the load
//     chosen needs a pin.
//   - The AI's loads: blue's AI robot is offered a load with everything left; with blue's pins gone it is never
//     offered a pin or a stack; with its cups gone too it is offered nothing, because they ran out. Blue's loader
//     refuses an AI robot a load blue has run out of, and gives one it has, out of BLUE's supply.
//   - The counter follows the loader the robot is at: at a blue loader it shows blue's.
//   - A new match starts full again, and the counter hides when the final score comes up.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod MatchLoadSupplySessionValidation.RunBatch
//         [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). Gives the player the test AI
// robot's model and puts the selection back. Match Load's settings are put back by the harness. The field scene is
// opened and never saved.
[InitializeOnLoad]
public static class MatchLoadSupplySessionValidation
{
    private const string Name = "MatchLoadSupplySessionValidation";
    private const float SettleSeconds = 3f;       // the goals pull their starting pins into place
    private const float MatchSeconds = 60f;       // the long match everything is tried in (driver control only)
    private const float LastMatchSeconds = 0.5f;  // the short one run to its final score
    private const float FinalWithin = MatchClock.FinalWithinSeconds + 2f;
    private const int InputFrames = 5;            // editor updates for a queued press or release to reach the game

    private static readonly MatchLoadKind Stack = MatchLoadKind.All[0], Pin = MatchLoadKind.All[4], Cup = MatchLoadKind.All[6];
    private const int PinTile = 4, StackTile = 1, CupTile = 6;

    static MatchLoadSupplySessionValidation() => Register(Name, Session, () => RestoreSelectedModel(Name), 300);

    public static void RunBatch()
    {
        StartAiSession(Name, RoboSimPaths.MainScene);
        Begin(Name);
    }

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        Keyboard keys = InputSystem.AddDevice<Keyboard>("MatchLoadSupplySessionKeys");
        Doing = "letting the field settle";
        foreach (object _ in Hold(SettleSeconds)) yield return null;

        // ---- Who is here ----
        Doing = "the field";
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        MatchClock clock = board != null ? board.GetComponent<MatchClock>() : null;
        MatchHud hud = board != null ? board.GetComponent<MatchHud>() : null;
        MatchLoadPicker picker = hud != null ? hud.Picker : null;
        Button matchLoad = hud != null && hud.MatchLoad != null ? hud.MatchLoad.GetComponent<Button>() : null;
        RobotMotorController[] drives = Object.FindObjectsByType<RobotMotorController>();
        RobotMotorController player = drives.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        RobotMotorController ai = drives.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        GameObject playerRobot = Object.FindObjectsByType<RobotSpawner>()
            .Select(s => s.SpawnedRobot).FirstOrDefault(r => r != null && player != null && player.transform.IsChildOf(r.transform));
        AiLoadTask aiLoads = ai != null ? ai.GetComponentInParent<AiLoadTask>() : null;
        if (aiLoads == null && ai != null) aiLoads = RobotRoot.Chassis(ai).root.GetComponentInChildren<AiLoadTask>();
        Alliance aiAlliance = ai != null ? RobotAlliance.Of(ai) : Alliance.None;
        MatchLoaderController[] loaders = Object.FindObjectsByType<MatchLoaderController>().OrderBy(l => l.name).ToArray();
        MatchLoaderController red = loaders.FirstOrDefault(l => l.Alliance == Alliance.Red);
        MatchLoaderController blue = loaders.FirstOrDefault(l => l.Alliance == Alliance.Blue);
        Collider onTape = player != null ? RobotRoot.Chassis(player).GetComponentsInChildren<Collider>()
            .FirstOrDefault(c => !c.isTrigger && c.attachedArticulationBody != null && c.attachedArticulationBody.CompareTag("Player")) : null;
        Collider aiOnTape = ai != null ? RobotRoot.Chassis(ai).GetComponentsInChildren<Collider>()
            .FirstOrDefault(c => !c.isTrigger && c.attachedArticulationBody != null) : null;
        Claim(clock != null && hud != null && picker != null && matchLoad != null && hud.LoadCounter != null,
            "Fixture: the field has its match clock, the HUD with the match-load counter, the picker and the Match Load button");
        Claim(player != null && playerRobot != null && onTape != null && ai != null && aiLoads != null && aiOnTape != null &&
              aiAlliance == Alliance.Blue && red != null && blue != null,
            $"Fixture: the player's robot, the test AI robot (blue: {aiAlliance}) with its load task, a red loader and a blue one");
        if (clock == null || hud == null || picker == null || matchLoad == null || hud.LoadCounter == null || player == null ||
            playerRobot == null || onTape == null || ai == null || aiLoads == null || aiOnTape == null || red == null || blue == null)
            yield break;

        // ---- Free driving ----
        Claim(clock.State == MatchClock.Phase.Off && clock.Supply == null && MatchLoadSupply.Current == null &&
              !hud.LoadCounter.gameObject.activeInHierarchy,
            $"With no match on there is no limit: no supply, and no counter on the screen (clock {clock.State})");

        // ---- A match ----
        Doing = "starting the match";
        red.OnTapeEntered(onTape);
        picker.Choose(PinTile);
        clock.StartMatch(MatchSeconds);
        foreach (object _ in Frames(2)) yield return null;
        MatchLoadSupply supply = clock.Supply;
        Claim(supply != null && MatchLoadSupply.Current == supply && Left(supply, Alliance.Red) == "10/10" && Left(supply, Alliance.Blue) == "10/10",
            $"A match starts every alliance with 10 pins and 10 cups to load ({supply})");
        Claim(hud.LoadCounter.gameObject.activeInHierarchy && hud.CounterAlliance == Alliance.Red && Counter(hud) == "10/10" &&
              hud.PinsLeftText.color == Color.white && hud.CupsLeftText.color == Color.white,
            $"...and the counter shows red's, 10 and 10, in white (shows {hud.CounterAlliance}'s {Counter(hud)})");
        Claim(picker.Available.Length == MatchLoadKind.All.Length && picker.Available.All(a => a) && picker.Tiles.All(t => t.interactable) &&
              matchLoad.interactable,
            $"...every load in the picker can be had, and Match Load is lit with the player on {red.name}'s tape");

        // A preload is extra.
        Rigidbody preload = MatchPreload.Give(playerRobot, out string why);
        Claim(preload != null && Left(supply, Alliance.Red) == "10/10" && Left(supply, Alliance.Blue) == "10/10",
            $"A preload takes nothing: the player's robot was given its pin ({why ?? "given"}) and red still has {Left(supply, Alliance.Red)}");

        // ---- Ten pins, then none ----
        Doing = "loading pins";
        var after = new List<string>();
        var counterAfter = new List<string>();
        int loads = 0, wrongLoads = 0;
        for (int i = 0; i < MatchLoadSupply.MatchPins; i++)
        {
            var before = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>());
            foreach (object _ in PressR(keys)) yield return null;
            Rigidbody[] fresh = NewPieces(before);
            if (fresh.Length > 0) loads++;
            if (fresh.Count(IsPin) != 1 || fresh.Count(IsCup) != 0) wrongLoads++;
            after.Add(Left(supply, Alliance.Red));
            foreach (object _ in Frames(1)) yield return null;
            counterAfter.Add(Counter(hud));
            TakeAway(fresh);
            foreach (object _ in Frames(2)) yield return null;
        }
        string[] wanted = Enumerable.Range(0, MatchLoadSupply.MatchPins).Select(i => $"{MatchLoadSupply.MatchPins - 1 - i}/10").ToArray();
        Claim(loads == MatchLoadSupply.MatchPins && wrongLoads == 0 && after.SequenceEqual(wanted),
            $"R ten times with a pin chosen: ten loads of one pin each, red's pins 9 down to 0 ({loads} loads, {wrongLoads} not one " +
            $"pin; red after each {string.Join(" ", after)})");
        Claim(counterAfter.SequenceEqual(wanted), $"...and the counter showed each ({string.Join(" ", counterAfter)})");
        Claim(Left(supply, Alliance.Blue) == "10/10", $"...blue's loads are its own and untouched ({Left(supply, Alliance.Blue)})");
        Claim(!matchLoad.interactable && !red.CanManualSpawn && red.RobotOnTape && hud.PinsLeftText.color == MatchHud.RunOutColour &&
              hud.CupsLeftText.color == Color.white,
            $"...then Match Load is grey with the player still on the tape, and the counter's 0 is amber (button " +
            $"{(matchLoad.interactable ? "lit" : "grey")}, pins in {Show(hud.PinsLeftText.color)}, cups in {Show(hud.CupsLeftText.color)})");
        var beforeEleventh = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>());
        foreach (object _ in PressR(keys)) yield return null;
        Rigidbody[] eleventh = NewPieces(beforeEleventh);
        Claim(eleventh.Length == 0 && Left(supply, Alliance.Red) == "0/10" && red.RequestManualSpawn() == false,
            $"...and an 11th pin is refused: R drops nothing, nor does the loader asked directly ({eleventh.Length} new pieces, red " +
            $"{Left(supply, Alliance.Red)})");
        TakeAway(eleventh);

        // ---- The picker ----
        Doing = "the picker with no pins";
        bool[] can = picker.Available.ToArray();
        bool pinsDimmed = Enumerable.Range(0, can.Length).All(i => can[i] == !MatchLoadKind.All[i].HasPin && picker.Tiles[i].interactable == can[i]);
        picker.Choose(StackTile);
        int afterStack = MatchLoadSettings.KindIndex;
        float chipAlpha = picker.ChipArtAlpha;
        Claim(pinsDimmed && afterStack == PinTile && Mathf.Approximately(chipAlpha, MatchLoadPicker.RunOutAlpha),
            $"In the picker every load with a pin is dimmed and cannot be chosen, the cups still can (available: " +
            $"{string.Join(" ", can.Select(c => c ? "y" : "n"))}); choosing a stack leaves the pin chosen ({afterStack}); the button's " +
            $"drawing of the pin is dimmed (alpha {chipAlpha:0.00})");
        picker.Choose(CupTile);
        foreach (object _ in Frames(2)) yield return null;
        chipAlpha = picker.ChipArtAlpha;
        bool litForCup = matchLoad.interactable;
        var beforeCup = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>());
        foreach (object _ in PressR(keys)) yield return null;
        Rigidbody[] cupLoad = NewPieces(beforeCup);
        foreach (object _ in Frames(1)) yield return null;
        Claim(MatchLoadSettings.KindIndex == CupTile && litForCup && Mathf.Approximately(chipAlpha, 1f) && cupLoad.Count(IsCup) == 1 &&
              cupLoad.Count(IsPin) == 0 && Left(supply, Alliance.Red) == "0/9" && Counter(hud) == "0/9",
            $"A cup chosen: Match Load is lit again, the button's drawing bright, and R drops one cup (red {Left(supply, Alliance.Red)}, " +
            $"counter {Counter(hud)}, {cupLoad.Length} new pieces)");
        TakeAway(cupLoad);
        foreach (object _ in Frames(2)) yield return null;

        // ---- Automatic Matchloading ----
        Doing = "Automatic Matchloading";
        MatchLoadSettings.Automatic = true;
        red.OnTapeExited(onTape);
        var beforeAuto = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>());
        red.OnTapeEntered(onTape);
        Rigidbody[] autoCup = NewPieces(beforeAuto);
        int autoCups = autoCup.Count(IsCup);
        string autoLeft = Left(supply, Alliance.Red);
        TakeAway(autoCup);
        foreach (object _ in Frames(2)) yield return null;
        MatchLoadSettings.KindIndex = PinTile;
        red.OnTapeExited(onTape);
        var beforeAutoPin = new HashSet<Rigidbody>(Object.FindObjectsByType<Rigidbody>());
        red.OnTapeEntered(onTape);
        Rigidbody[] autoPin = NewPieces(beforeAutoPin);
        Claim(autoCups == 1 && autoLeft == "0/8" && autoPin.Length == 0 && Left(supply, Alliance.Red) == "0/8",
            $"Automatic Matchloading takes from the same supply: driving onto the tape drops a cup (red {autoLeft}), and nothing once " +
            $"the load chosen needs a pin ({autoPin.Length} new pieces, red {Left(supply, Alliance.Red)})");
        TakeAway(autoPin);
        MatchLoadSettings.Automatic = false;
        MatchLoadSettings.KindIndex = CupTile;
        foreach (object _ in Frames(2)) yield return null;

        // ---- The AI's loads ----
        Doing = "the AI's loads";
        AiChooser.Offer full = aiLoads.Price();
        while (supply.Take(Alliance.Blue, Pin)) { }
        AiChooser.Offer noPins = aiLoads.Price();
        Claim(full.Any, $"Control: with all of blue's loads left, the blue AI robot is offered a load ({full})");
        Claim(Left(supply, Alliance.Blue) == "0/10" && (!noPins.Any || !noPins.What.Contains("Pin:")),
            $"...with blue's pins gone, never a pin or a stack ({noPins}; first it was {(full.What != null && full.What.Contains("Pin:") ? "one with a pin" : "no pin")})");
        blue.OnTapeEntered(aiOnTape);
        GameObject refusedPin = blue.RequestSpawn(Pin);
        GameObject givenCup = blue.RequestSpawn(Cup);
        string blueAfterCup = Left(supply, Alliance.Blue);
        Claim(refusedPin == null && givenCup != null && blueAfterCup == "0/9" && Left(supply, Alliance.Red) == "0/8",
            $"...blue's loader refuses an AI robot a pin blue has none of, and gives a cup, out of blue's cups (blue {blueAfterCup}, " +
            $"red still {Left(supply, Alliance.Red)})");
        if (givenCup != null) Object.Destroy(givenCup);
        foreach (object _ in Frames(2)) yield return null;
        while (supply.Take(Alliance.Blue, Cup)) { }
        AiChooser.Offer none = aiLoads.Price();
        GameObject refusedCup = blue.RequestSpawn(Cup);
        Claim(!none.Any && none.What != null && none.What.StartsWith(AiLoadTask.LoadsRanOut) && refusedCup == null,
            $"...and with its cups gone too it is offered nothing, because they ran out ({none}), and the loader gives none");
        if (refusedCup != null) Object.Destroy(refusedCup);
        blue.OnTapeExited(aiOnTape);

        // ---- The counter follows the loader ----
        Doing = "the counter at a blue loader";
        red.OnTapeExited(onTape);
        blue.OnTapeEntered(onTape);
        foreach (object _ in Frames(2)) yield return null;
        Claim(hud.CounterAlliance == Alliance.Blue && Counter(hud) == "0/0" && picker.ShownAlliance == Alliance.Blue,
            $"At a blue loader the counter shows blue's loads, as the picker's drawings do ({hud.CounterAlliance}'s {Counter(hud)})");
        blue.OnTapeExited(onTape);

        // ---- The next match, to its final score ----
        Doing = "a short match to its final score";
        clock.StartMatch(LastMatchSeconds);
        foreach (object _ in Frames(2)) yield return null;
        MatchLoadSupply next = clock.Supply;
        Claim(next != null && next != supply && Left(next, Alliance.Red) == "10/10" && Left(next, Alliance.Blue) == "10/10" &&
              Counter(hud) == "10/10" && hud.LoadCounter.gameObject.activeInHierarchy,
            $"A new match starts every alliance full again, and the counter with it ({next}; counter {Counter(hud)})");
        float started = Time.time;
        while (clock.State != MatchClock.Phase.Final && Time.time - started < LastMatchSeconds + FinalWithin) yield return null;
        foreach (object _ in Frames(2)) yield return null;
        Claim(clock.State == MatchClock.Phase.Final && !hud.LoadCounter.gameObject.activeInHierarchy && hud.FinalPanel.gameObject.activeInHierarchy,
            $"The counter hides when the final score comes up ({clock.State})");

        InputSystem.RemoveDevice(keys);
    }

    // ---- Helpers ----

    private static string Left(MatchLoadSupply supply, Alliance alliance) => $"{supply.PinsLeft(alliance)}/{supply.CupsLeft(alliance)}";

    private static string Counter(MatchHud hud) => $"{hud.PinsLeftText.text}/{hud.CupsLeftText.text}";

    private static string Show(Color c) => $"#{ColorUtility.ToHtmlStringRGB(c)}";

    private static bool IsPin(Rigidbody body) => body.name.StartsWith("Pin");
    private static bool IsCup(Rigidbody body) => body.name.StartsWith("Cup");

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    private static Rigidbody[] NewPieces(HashSet<Rigidbody> before) =>
        Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).Where(b => !before.Contains(b) && GamePiece.IsPiece(b.gameObject)).ToArray();

    // The load taken off the field, as a robot carrying it away would: the loader is free for the next.
    private static void TakeAway(Rigidbody[] pieces)
    {
        foreach (Transform root in pieces.Where(p => p != null).Select(p => p.transform.root).Distinct())
            Object.Destroy(root.gameObject);
    }

    private static IEnumerable PressR(Keyboard keys)
    {
        keys.MakeCurrent();
        InputSystem.QueueStateEvent(keys, new KeyboardState(Key.R));
        foreach (object _ in Frames(InputFrames)) yield return null;
        InputSystem.QueueStateEvent(keys, new KeyboardState());
        foreach (object _ in Frames(InputFrames)) yield return null;
    }
}
