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
using static PlayRobot;
using Look = PieceHalves.Look;
using Object = UnityEngine.Object;

// A REAL Play session, headless, on the lite field with the test AI robot: a timed match (MatchClock)
// from the first second to the final score, and Reset starting the next one.
//
//   - With Match Timer off there is no clock: free drive, as before the clock existed.
//   - A 12 s match counts down on the HUD and buzzes on time.
//   - THE BUZZER, with everything that could keep a robot going going at once: the player holding the
//     stick and a motor's button, another motor latched on with one press, and the AI robot driving
//     somewhere with its intake running. From the buzzer: every motor is at 0, every wheel's command
//     reaches 0 in the time its drivetrain takes to stop when let go (StopSeconds), and nothing on
//     either robot moves while the player goes on holding everything and presses the latch button
//     again. Before it, all of that was moving, or "nothing moved" would show nothing.
//   - THE FINAL SCORE as soon as the field is at rest (judged by this test from where everything was),
//     never before: it equals what the field is worth, the panel shows it with its breakdown, and it
//     stays put when the field changes after it (a Toggle knocked over: worth 10 to blue, and the
//     final does not move).
//   - Reset, with Match Timer on: a fresh 1:45 match, and the player's controls back.
//   - And two short matches with a piece kept turning in place, so its centre goes nowhere and only the
//     turn counts: at 2 rad/s the field never comes to rest and the final comes on time, 5 s after the
//     buzzer; at half RestSpin the field is at rest and the final does not wait for the turn.
//
// HOW IT RUNS. In batch mode, WITHOUT -quit — see HeadlessPlaySession, the harness under it:
//
//   Unity -batchmode -nographics -projectPath . -executeMethod MatchClockSessionValidation.RunBatch
//         [-aiPlayOut <file>]
//
// Exit code 0 only if every claim held. No menu item, on purpose (it exits the editor). For the session
// it gives the player the test AI robot's model and a button map of its own (one motor held on R1, one
// latched on X), and turns Match Timer on before Reset; all three are put back. The field scene is
// opened and never saved.
[InitializeOnLoad]
public static class MatchClockSessionValidation
{
    private const string Name = "MatchClockSessionValidation";
    private const string Prefix = Name + ".";
    private const string HeldKey = Prefix + "Held", LatchedKey = Prefix + "Latched";
    private const string RobotIdKey = Prefix + "RobotId", HadMapKey = Prefix + "HadMap", MapKey = Prefix + "Map";

    private const float SettleSeconds = 4f;           // the goals pull their starting pins into place (MatchPlaySession)
    private const float ArriveSeconds = 8f;
    private const float ClockSeconds = 12f;
    private const float AiGoesAt = 1.2f;              // seconds left when the AI robot is sent off and its intake started...
    private const float AiDriveUnits = 10f;           // ...this far toward the middle (it drives 10 units in 2 s)
    private const float PlayerGoesAt = 1f;            // ...and when the player starts holding the stick and R1
    private const float StopSlack = 0.1f;             // s past a drivetrain's own stop: the parking gate's last steps
    private const float WheelStopped = 1f;            // deg/s: a wheel command this small is a stop
    private const float RepressAt = 0.5f;             // seconds after the buzzer the player presses the latch button again
    private const float WatchFrom = 2.5f;             // seconds after the buzzer the robots are watched from...
    private const float WatchSeconds = 2f;            // ...for this long, with everything still held
    private const float Moved = 0.5f;                 // world units that count as "it drove"
    private const float KnockRadPerSec = 45f;         // one face on a Toggle (MatchPlaySession)
    private const float AfterReset = 2.5f;
    private const float DriveFor = 3f;                // the longest the stick is held to see the robot move after Reset
    private const float SecondMatchSeconds = 3f;
    private const float SpinRadPerSec = 2f;           // the piece kept turning through the second match's 5 s
    private const float SlowSpinRadPerSec = 0.5f * MatchClock.RestSpin;   // ...and turning slowly enough to be at rest in the third

    private static Gamepad pad;

    static MatchClockSessionValidation() => Register(Name, Session, Restore, 360);

    public static void RunBatch()
    {
        StartAiSession(Name);

        // The player's buttons, made known: the first free-spinning motor held forward on R1, the next
        // latched on X. A held lift would tip a robot braking at full speed.
        GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AddTestAiRobot.AiPrefabPath);
        RobotMechanisms mechanisms = prefab != null ? prefab.GetComponentInChildren<RobotMechanisms>(true) : null;
        if (mechanisms == null) throw new InvalidOperationException($"{AddTestAiRobot.AiPrefabPath} has no RobotMechanisms");
        RobotMechanisms.Mechanism[] motors = mechanisms.mechanisms
            .Where(m => m.type == RobotMechanisms.TypeMotor && m.motor != null)
            .OrderBy(m => Limited(m.motor) ? 1 : 0)
            .ToArray();
        if (motors.Length < 2) throw new InvalidOperationException($"{prefab.name} has {motors.Length} motors; the session needs two");

        string robotId = mechanisms.robotId, key = ControllerMapSettings.PrefKey(robotId);
        SessionState.SetString(RobotIdKey, robotId);
        SessionState.SetBool(HadMapKey, PlayerPrefs.HasKey(key));
        SessionState.SetString(MapKey, PlayerPrefs.GetString(key, string.Empty));
        var map = new ButtonMap();
        ControllerMapSettings.SetAssignment(map, ControllerButton.R1, motors[0].id, ControllerMapSettings.ModeForward);
        ControllerMapSettings.SetAssignment(map, ControllerButton.X, motors[1].id, ControllerMapSettings.ModeToggle);
        ControllerMapSettings.Save(robotId, map);
        SessionState.SetString(HeldKey, motors[0].id);
        SessionState.SetString(LatchedKey, motors[1].id);

        Begin(Name);
    }

    private static bool Limited(MotorActuator motor)
    {
        ArticulationBody body = motor.GetComponent<ArticulationBody>();
        return body != null && body.twistLock == ArticulationDofLock.LimitedMotion;
    }

    private static void Restore()
    {
        RestoreSelectedModel(Name);
        string key = ControllerMapSettings.PrefKey(SessionState.GetString(RobotIdKey, string.Empty));
        if (SessionState.GetBool(HadMapKey, false)) PlayerPrefs.SetString(key, SessionState.GetString(MapKey, string.Empty));
        else PlayerPrefs.DeleteKey(key);
        PlayerPrefs.Save();
    }

    // The player's hands: the sticks, R1 held or not, X pressed or not.
    private static void Hands(float throttle, bool r1, bool x)
    {
        var state = new GamepadState { leftStick = new Vector2(0f, throttle) };
        if (r1) state = state.WithButton(GamepadButton.RightShoulder);
        if (x) state = state.WithButton(GamepadButton.North);
        InputSystem.QueueStateEvent(pad, state);
    }

    // --- The session ---------------------------------------------------------------------------

    private static IEnumerator Session()
    {
        KeepTheGameRunning();
        pad = InputSystem.AddDevice<Gamepad>("MatchClockSessionPad");
        Doing = "letting the field settle";
        foreach (object _ in Hold(SettleSeconds)) yield return null;

        // ---- Who is here ----
        Doing = "the field";
        MatchScoreboard board = Object.FindAnyObjectByType<MatchScoreboard>();
        MatchClock clock = board != null ? board.GetComponent<MatchClock>() : null;
        MatchHud hud = board != null ? board.GetComponent<MatchHud>() : null;
        RobotMotorController[] drives = Object.FindObjectsByType<RobotMotorController>();
        RobotMotorController ai = drives.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() != null);
        RobotMotorController player = drives.FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        AiRobotSpawner aiSpawner = Object.FindAnyObjectByType<AiRobotSpawner>();
        GameObject aiRobot = aiSpawner != null ? aiSpawner.SpawnedRobot : null;
        AiDriver aiDriver = aiRobot != null ? aiRobot.GetComponent<AiDriver>() : null;
        IntakePull aiIntake = aiRobot != null ? AiPickup.FloorIntake(aiRobot) : null;
        RobotMechanisms playerMechanisms = player != null ? player.GetComponentInParent<RobotMechanisms>() : null;
        if (playerMechanisms == null && player != null) playerMechanisms = player.GetComponentInChildren<RobotMechanisms>();
        MotorActuator held = playerMechanisms?.Find(SessionState.GetString(HeldKey, string.Empty))?.motor;
        MotorActuator latched = playerMechanisms?.Find(SessionState.GetString(LatchedKey, string.Empty))?.motor;
        Claim(board != null && clock != null && hud != null && hud.ClockText != null && hud.FinalText != null,
            "the field has a scoreboard, a match clock and the HUD with its clock slot and final panel");
        Claim(drives.Length == 2 && player != null && ai != null && aiDriver != null && aiIntake != null && aiIntake.intakeMotor != null,
            $"Fixture: the player's robot and the test AI robot, with its driver and a floor intake ({drives.Length} robots)");
        Claim(held != null && latched != null,
            $"Fixture: the player's robot has the two motors the session mapped (R1 holds '{SessionState.GetString(HeldKey, "")}', " +
            $"X latches '{SessionState.GetString(LatchedKey, "")}')");
        if (board == null || clock == null || hud == null || hud.ClockText == null || player == null || ai == null ||
            aiDriver == null || aiIntake == null || aiIntake.intakeMotor == null || held == null || latched == null) yield break;

        // ---- Free drive ----
        Claim(clock.State == MatchClock.Phase.Off && !hud.ClockPanel.gameObject.activeInHierarchy && !board.Frozen,
            $"With Match Timer off there is no match: the clock never started and its slot is hidden (clock {clock.State})");

        // ---- Something to score ----
        Doing = "scoring a pin on GoalRedSouth";
        FieldLayout layout = board.Layout;
        GoalStack redSouth = layout.Quadrants.SelectMany(q => q.Goals).FirstOrDefault(g => g.name == "GoalRedSouth");
        FieldLayout.Quadrant north = layout.Quadrants.FirstOrDefault(q => q.Name == "North");
        RollerSnap toggle = north?.Toggle;
        Rigidbody pin = Object.FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude).OrderBy(rb => rb.name).FirstOrDefault(rb =>
            rb.name.StartsWith("PinRedBlue") && MatchValidation.IsLoose(rb));
        Claim(redSouth != null && toggle != null && pin != null, "Fixture: GoalRedSouth, the North Toggle and a loose red/blue pin");
        if (redSouth == null || toggle == null || pin == null) yield break;
        MatchValidation.Drop(redSouth, pin, Look.Blue, 0.5f);
        float dropped = Time.time;
        while (!redSouth.IsSeated(pin) && Time.time - dropped < ArriveSeconds) yield return null;
        foreach (object _ in Hold(0.5f)) yield return null;
        Claim(board.Red == 5 && board.Blue == 0, $"Fixture: the pin on RedSouth makes it 5 - 0 before the match (red {board.Red}, blue {board.Blue})");

        // ---- The match ----
        Doing = "the match";
        Vector3 centre = FieldCentre();
        float inward = Vector3.Dot(player.DriveForwardWorld, centre - At(player)) >= 0f ? 1f : -1f;
        Vector3 aiTo = At(ai) + (new Vector3(centre.x, 0f, centre.z) - new Vector3(At(ai).x, 0f, At(ai).z)).normalized * AiDriveUnits;
        clock.StartMatch(ClockSeconds);
        float started = Time.time;
        yield return null;
        yield return null;
        Claim(clock.State == MatchClock.Phase.Running && hud.ClockPanel.gameObject.activeInHierarchy &&
              hud.ClockText.text == MatchClock.Show(ClockSeconds),
            $"A {ClockSeconds} s match starts at {MatchClock.Show(ClockSeconds)} in the slot under the red score (clock {clock.State}, " +
            $"slot '{hud.ClockText.text}')");

        // One press latches the second motor on, well before the buzzer.
        foreach (object _ in Hold(0.3f, () => Hands(0f, false, true))) yield return null;
        foreach (object _ in Hold(0.3f, () => Hands(0f, false, false))) yield return null;

        // Match Load and the picker a line under the clock, and STAYING there with the game running: Match
        // Load's press feedback used to spring it back to where it rested at load, up on top of the clock,
        // a frame or two after the HUD moved it (Connor, 2026-12-07).
        Rect clockAt = InCanvas(hud.ClockPanel);
        Rect loadAt = hud.MatchLoad != null ? InCanvas(hud.MatchLoad) : default;
        Rect pickerAt = hud.Picker != null ? InCanvas((RectTransform)hud.Picker.transform) : default;
        Claim(hud.MatchLoad != null && hud.Picker != null && !loadAt.Overlaps(clockAt) &&
              Mathf.Abs(clockAt.yMin - loadAt.yMax - MatchHud.Gap) < 0.5f && Mathf.Abs(clockAt.center.x - loadAt.center.x) < 0.5f &&
              Mathf.Abs(pickerAt.xMin - loadAt.xMax - MatchHud.Gap) < 0.5f && Mathf.Abs(pickerAt.yMax - loadAt.yMax) < 0.5f,
            $"{Time.time - started:0.0} s into the match, Match Load is still centred {MatchHud.Gap} under the clock and not on it, with " +
            $"the picker {MatchHud.Gap} right of it (canvas units: clock {Show(clockAt)}, Match Load {Show(loadAt)}, picker {Show(pickerAt)})");

        int wrongClock = 0, frames = 0;
        string firstWrong = null;
        bool aiSent = false, playerGoing = false;
        FieldWatch watch = null;
        Vector3 aiFrom = Vector3.zero, playerFrom = Vector3.zero;
        float heldInput = 0f, latchedInput = 0f, aiIntakeInput = 0f;
        AiDriver.DriveState aiState = AiDriver.DriveState.Idle;
        Vector3 aiAtBuzzer = Vector3.zero, playerAtBuzzer = Vector3.zero;
        while (clock.State == MatchClock.Phase.Running && Time.time - started < ClockSeconds + 2f)
        {
            if (!aiSent && clock.Remaining <= AiGoesAt)
            {
                aiSent = true;
                aiFrom = At(ai);
                aiDriver.DriveTo(aiTo);
                aiIntake.intakeMotor.SetInput(aiIntake.reverseDirection ? -1f : 1f);
            }
            if (!playerGoing && clock.Remaining <= PlayerGoesAt)
            {
                playerGoing = true;
                playerFrom = At(player);
                watch = new FieldWatch(drives);
            }
            watch?.Sample();
            Hands(playerGoing ? inward : 0f, playerGoing, false);

            frames++;
            string shown = hud.ClockText.text;
            if (shown != MatchClock.Show(clock.Remaining) && shown != MatchClock.Show(clock.Remaining + Time.deltaTime))
            {
                wrongClock++;
                firstWrong ??= $"'{shown}' with {clock.Remaining:0.00} s left";
            }
            // The last look before the buzzer.
            heldInput = held.CurrentInput;
            latchedInput = latched.CurrentInput;
            aiIntakeInput = aiIntake.intakeMotor.CurrentInput;
            aiState = aiDriver.State;
            aiAtBuzzer = At(ai);
            playerAtBuzzer = At(player);
            yield return null;
        }
        float buzzedAfter = clock.BuzzedAt - started;
        Claim(clock.State != MatchClock.Phase.Running && Mathf.Abs(buzzedAfter - ClockSeconds) < Mathf.Max(0.1f, 3f * Time.deltaTime),
            $"The buzzer goes on time: {buzzedAfter:0.00} s of game time after the {ClockSeconds} s match started");
        Claim(wrongClock == 0, $"...and the slot showed the time left on every frame of it ({wrongClock} of {frames} frames wrong" +
            $"{(firstWrong != null ? ", first " + firstWrong : string.Empty)})");

        // ---- What was going at the buzzer ----
        float playerDrove = Along(playerFrom, playerAtBuzzer, player.DriveForwardWorld * inward);
        float aiDrove = Planar(aiFrom, aiAtBuzzer);
        Claim(playerDrove > Moved && Mathf.Abs(heldInput) > 0.5f && Mathf.Abs(latchedInput) > 0.5f,
            $"Control: up to the buzzer the player was driving ({playerDrove:0.00} units in the last {PlayerGoesAt} s), holding " +
            $"one motor (input {heldInput:0.0}) and running another latched (input {latchedInput:0.0})");
        Claim(aiState == AiDriver.DriveState.Driving && aiDrove > Moved && Mathf.Abs(aiIntakeInput) > 0.5f,
            $"Control: ...and the AI robot was driving ({aiState}, {aiDrove:0.00} units in the last {AiGoesAt} s) with its intake " +
            $"running (input {aiIntakeInput:0.0})");

        // ---- The buzzer ----
        Doing = "the buzzer";
        if (hud.Picker != null) hud.Picker.Open();   // left open, for the final score to close
        MotorActuator[] motors = Object.FindObjectsByType<MotorActuator>();
        MotorActuator[] running = motors.Where(m => Mathf.Abs(m.CurrentInput) > 1e-4f).ToArray();
        Claim(running.Length == 0, $"At the buzzer every motor on the field is set to 0 ({running.Length} of {motors.Length} still " +
            $"running{(running.Length > 0 ? ": " + string.Join(", ", running.Select(m => m.name)) : string.Empty)})");
        InputActionAsset controls = player.leftJoystickAction != null ? player.leftJoystickAction.action.actionMap.asset : null;
        InputAction[] live = controls != null ? controls.actionMaps.SelectMany(m => m.actions).Where(a => a.enabled).ToArray() : new InputAction[0];
        Claim(controls != null && live.Length == 0,
            $"...the robot controls are off, every action in {(controls != null ? controls.name : "none")} " +
            $"({live.Length} still on{(live.Length > 0 ? ": " + string.Join(", ", live.Select(a => a.name)) : string.Empty)})");
        string[] stillOn = Object.FindObjectsByType<MonoBehaviour>()
            .Where(b => b.enabled && (b is ButtonRouter || b is AiDriver || b is AiPickup || b is AiScore || b is AiRobotSpawner || b is RobotSpawner))
            .Select(b => b.GetType().Name).ToArray();
        Claim(stillOn.Length == 0, $"...and every ButtonRouter, AI driver and spawner is off ({string.Join(", ", stillOn)})");
        Claim(drives.All(d => d.enabled), "...while both drivetrains stay on, braking (a switched-off one would leave its wheel targets on the joints)");

        Snapshot playerWas = null, aiWas = null;
        float playerStopped = -1f, aiStopped = -1f, restAt = -1f;
        string atFinal = null;
        // Each frame from the buzzer: where everything is, when it first all stood still (by this
        // test's own measure, with the clock's allowances), and whether the final, once it comes, came
        // when it should.
        void Track()
        {
            watch?.Sample();
            float since = Time.time - clock.BuzzedAt;
            if (watch != null && restAt < 0f && since >= MatchClock.RestWindow)
            {
                watch.Fastest(Time.time - MatchClock.RestWindow, out float went, out float turned);
                if (went <= MatchClock.RestSpeed && turned <= MatchClock.RestSpin) restAt = since;
            }
            if (atFinal == null) atFinal = FinalCameRightly(clock, watch);
        }
        while (Time.time - clock.BuzzedAt < WatchFrom + WatchSeconds)
        {
            float since = Time.time - clock.BuzzedAt;
            Hands(inward, true, since >= RepressAt && since < RepressAt + 0.3f);
            if (playerStopped < 0f && WheelCommands(player) < WheelStopped) playerStopped = since;
            if (aiStopped < 0f && WheelCommands(ai) < WheelStopped) aiStopped = since;
            if (playerWas == null && since >= WatchFrom)
            {
                playerWas = new Snapshot(player);
                aiWas = new Snapshot(ai);
            }
            Track();
            yield return null;
        }
        Claim(Stopped(playerStopped, player) && Stopped(aiStopped, ai),
            $"Every wheel's command on each robot reaches a stop within the time its own drivetrain takes to stop when let go " +
            $"(StopSeconds) plus {StopSlack} s: player {StopText(playerStopped, player)}, AI {StopText(aiStopped, ai)}");
        string detail = "not watched";
        Claim(playerWas != null && playerWas.StayedPut(out detail),
            $"After the buzzer nothing on the player's robot moves, with the stick and R1 still held and the latch button pressed again ({detail})");
        detail = "not watched";
        Claim(aiWas != null && aiWas.StayedPut(out detail), $"...and nothing on the AI robot moves ({detail})");

        // ---- The final score ----
        Doing = "the final score";
        while (atFinal == null && Time.time - clock.BuzzedAt < MatchClock.FinalWithinSeconds + 1f)
        {
            Hands(inward, true, false);
            yield return null;
            Track();
        }
        Hands(0f, false, false);
        Claim(clock.State == MatchClock.Phase.Final && clock.FinalAt - clock.BuzzedAt <= MatchClock.FinalWithinSeconds + 0.1f,
            $"The score is final by {MatchClock.FinalWithinSeconds} s after the buzzer ({clock.State}, " +
            $"{(clock.FinalAt >= 0f ? $"{clock.FinalAt - clock.BuzzedAt:0.00} s" : "not yet")}{(atFinal != null ? $", {(clock.EndedAtRest ? "at rest" : "on time")}" : string.Empty)})");
        if (clock.State != MatchClock.Phase.Final) yield break;
        float finalAfter = clock.FinalAt - clock.BuzzedAt;
        Claim(restAt >= 0f && restAt < MatchClock.FinalWithinSeconds && finalAfter <= restAt + 2f * MatchClock.RestWindow + 0.05f,
            $"...and it came as soon as the field was at rest: everything stood still {(restAt >= 0f ? $"{restAt:0.00} s" : "never")} " +
            $"after the buzzer by this test's own measure, and the final came {finalAfter:0.00} s after it (the clock looks every " +
            $"{MatchClock.RestWindow} s)");
        yield return null;

        int red = board.Red, blue = board.Blue;
        MatchScoreboard.Tally redTally = board.TallyFor(Alliance.Red), blueTally = board.TallyFor(Alliance.Blue);
        Claim(board.Frozen && redTally.Points == red && blueTally.Points == blue,
            $"The scoreboard is frozen at {red} - {blue}, and the breakdown adds up to it (red: {redTally.PinHalves} pin halves, " +
            $"{redTally.YellowHalves} yellow, {redTally.Robots} robots = {redTally.Points}; blue: {blueTally.PinHalves}, " +
            $"{blueTally.YellowHalves}, {blueTally.Robots} = {blueTally.Points})");
        Claim(hud.FinalPanel.gameObject.activeInHierarchy && hud.FinalText.text == MatchHud.Final(redTally, blueTally) &&
              hud.FinalText.text.Contains($"RED {red}<") && hud.FinalText.text.Contains($"BLUE {blue}<") &&
              hud.ClockText.text == MatchClock.Show(0f),
            $"...the final panel shows it and the clock reads {MatchClock.Show(0f)} (panel up {hud.FinalPanel.gameObject.activeInHierarchy}, " +
            $"clock '{hud.ClockText.text}')");
        Claim(hud.Picker != null && !hud.Picker.IsOpen,
            "...and the match-load picker's panel, open at the buzzer, has closed for it: it opens where the final panel goes");
        board.Look();
        Claim(board.Red == red && board.Blue == blue,
            $"...and it is what the field is worth at rest: a fresh look says {board.Red} - {board.Blue}");
        Note($"final {red} - {blue}, {clock.FinalAt - clock.BuzzedAt:0.00} s after the buzzer, " +
             $"{(clock.EndedAtRest ? "the field at rest" : "on time")}; wheels stopped {playerStopped:0.00} s (player) and {aiStopped:0.00} s (AI) after it; " +
             $"Midfield robots red {board.RedRobotsInMidfield}, blue {board.BlueRobotsInMidfield}; player at {At(player)} " +
             $"(drove from {playerFrom}), AI at {At(ai)} (sent from {aiFrom} to {aiTo})");

        // ---- Final means final ----
        Doing = "knocking the North Toggle after the final";
        // Look froze nothing back: it is the field, not the final. Freeze again, as the clock did.
        board.Freeze();
        red = board.Red;
        blue = board.Blue;
        Rigidbody toggleBody = toggle.GetComponent<Rigidbody>();
        FieldColour before = ToggleReading.Showing(toggle, -north.Direction);
        toggleBody.angularVelocity = MatchValidation.AxisOf(toggle) * KnockRadPerSec;
        float knocked = Time.time;
        yield return null;
        while (!(toggle.Seated && ToggleReading.Showing(toggle, -north.Direction) != before) && Time.time - knocked < ArriveSeconds)
            yield return null;
        foreach (object _ in Hold(1f)) yield return null;
        bool unchanged = board.Red == red && board.Blue == blue && hud.FinalText.text.Contains($"BLUE {blue}<");
        board.Look();
        Claim(unchanged && board.Blue > blue,
            $"After the final the score does not move: the North Toggle knocked from {before} to " +
            $"{ToggleReading.Showing(toggle, -north.Direction)} makes the field {board.Red} - {board.Blue}, and the final stays {red} - {blue}");

        // ---- Reset: the next match ----
        Doing = "Reset";
        MatchTimerSettings.On = true;
        Claim(GameObject.Find(MatchHud.ResetButtonName)?.GetComponent<Button>() != null, "Fixture: the Reset button");
        var reloaded = new Reloaded();
        foreach (object _ in PressReset(clock, reloaded)) yield return null;
        MatchClock next = reloaded.Clock;
        float pressed = reloaded.PressedAt;
        MatchHud nextHud = next != null ? next.GetComponent<MatchHud>() : null;
        float expected = MatchTimerSettings.MatchSeconds - (Time.time - pressed);
        Claim(next != null && next.State == MatchClock.Phase.Running && next.Remaining <= MatchTimerSettings.MatchSeconds &&
              next.Remaining >= expected - 0.5f && nextHud != null && nextHud.ClockPanel.gameObject.activeInHierarchy &&
              !nextHud.FinalPanel.gameObject.activeInHierarchy,
            $"With Match Timer on, Reset starts a new {MatchClock.Show(MatchTimerSettings.MatchSeconds)} match by itself " +
            $"({(next != null ? $"{next.State}, {next.Remaining:0.0} s left, slot '{nextHud?.ClockText?.text}'" : "no new clock")}; " +
            $"the final panel gone)");

        RobotMotorController again = Object.FindObjectsByType<RobotMotorController>()
            .FirstOrDefault(m => m.GetComponentInParent<AiRobot>() == null);
        Claim(again != null && again != player, "Fixture: the player's robot, put on the field again by the reload");
        if (again == null || again == player) yield break;
        // Held until the robot has gone somewhere, rather than for a set time: the frames straight after a
        // scene load can be long enough to swallow a short push (one 0.5 s push went 0.92 units here,
        // against 12 on every other run).
        float push = Vector3.Dot(again.DriveForwardWorld, centre - At(again)) >= 0f ? 1f : -1f;
        Vector3 from = At(again), facing = again.DriveForwardWorld * push;
        bool stickOn = again.leftJoystickAction != null && again.leftJoystickAction.action.enabled;
        float pushed = Time.time;
        while (Along(from, At(again), facing) < Moved && Time.time - pushed < DriveFor)
        {
            Hands(push, false, false);
            yield return null;
        }
        float drove = Along(from, At(again), facing), took = Time.time - pushed;
        foreach (object _ in Hold(Rest, () => Hands(0f, false, false))) yield return null;
        Claim(stickOn && drove >= Moved, $"...and the player's stick drives the robot again ({drove:0.00} units in {took:0.00} s of " +
            $"holding it; stick action {(stickOn ? "on" : "off")})");

        // ---- Two more short matches, a piece turning in place in each ----
        // Turned fast, the field never settles and the final waits for the 5 s cap...
        Doing = "a match with a piece turning fast";
        var fast = new TurnedMatch();
        foreach (object _ in TurnAPiece(next, SpinRadPerSec, fast)) yield return null;
        Claim(fast.Piece != null, "Fixture: a loose piece to keep turning");
        Note(fast.Seen);
        Claim(next.State == MatchClock.Phase.Final && !next.EndedAtRest && fast.FinalAfter >= MatchClock.FinalWithinSeconds - 0.02f &&
              fast.FinalAfter <= MatchClock.FinalWithinSeconds + 0.1f && fast.PieceSpin >= 0.9f * SpinRadPerSec,
            $"A {SecondMatchSeconds} s match started over the running one, with {fast.Piece?.name} turning in place at " +
            $"{SpinRadPerSec} rad/s after its buzzer: the field never settles, so the final comes on time, " +
            $"{MatchClock.FinalWithinSeconds} s after the buzzer ({fast.Ended(next)}; the piece turning {fast.PieceSpin:0.00} rad/s)");

        // ...turned at half RestSpin, it is at rest, and the final does not wait. Judged by the centre of
        // mass, the turn is all there is to see; judged by its transform, 9-15 units off the piece, the
        // same turn would read as going somewhere at about a unit a second.
        Doing = "Reset again";
        var reloadedAgain = new Reloaded();
        foreach (object _ in PressReset(next, reloadedAgain)) yield return null;
        MatchClock third = reloadedAgain.Clock;
        Claim(third != null, "Fixture: the clock on the field Reset loaded again");
        if (third == null) yield break;
        Doing = "a match with a piece turning slowly";
        var slow = new TurnedMatch();
        foreach (object _ in TurnAPiece(third, SlowSpinRadPerSec, slow)) yield return null;
        Note(slow.Seen);
        Claim(slow.Piece != null && third.State == MatchClock.Phase.Final && third.EndedAtRest &&
              slow.FinalAfter < MatchClock.FinalWithinSeconds - 0.5f && slow.PieceSpin >= 0.5f * SlowSpinRadPerSec,
            $"...and with {slow.Piece?.name} turning in place at {SlowSpinRadPerSec} rad/s, half of RestSpin " +
            $"({MatchClock.RestSpin} rad/s), the field is at rest: the final comes before the cap, the piece still turning " +
            $"({slow.Ended(third)}; the piece turning {slow.PieceSpin:0.000} rad/s)");
    }

    // Presses Reset, and waits for the reloaded field's clock and then AfterReset more. The clock stays
    // null if none came.
    private sealed class Reloaded { public MatchClock Clock; public float PressedAt; }

    private static IEnumerable<object> PressReset(MatchClock old, Reloaded got)
    {
        Button reset = GameObject.Find(MatchHud.ResetButtonName)?.GetComponent<Button>();
        if (reset == null) yield break;
        reset.onClick.Invoke();
        got.PressedAt = Time.time;
        while (got.Clock == null && Time.time - got.PressedAt < 10f)
        {
            yield return null;
            MatchClock found = Object.FindAnyObjectByType<MatchClock>();
            if (found != null && found != old) got.Clock = found;
        }
        foreach (object _ in Hold(AfterReset)) yield return null;
    }

    // A SecondMatchSeconds match on `clock`, with the first loose piece turned in place, about its centre
    // of mass, at `radPerSec` from the buzzer to the final: nothing goes anywhere, so a turn is all that
    // can keep the field from rest. By hand, because set spinning on the floor a piece stops dead within
    // one physics step (its rim's friction takes more than 2 rad/s out of it per step: one run's Cup1
    // turned 0.0 degrees in 6 s with its spin set every frame), so it is made kinematic and posed.
    private sealed class TurnedMatch
    {
        public Rigidbody Piece;
        public float FinalAfter = -1f;   // s from the buzzer to the final
        public float PieceSpin;          // rad/s the piece turned over the RestWindow before the final
        public string Seen = "no loose piece";

        public string Ended(MatchClock clock) =>
            $"{clock.State}, {(clock.FinalAt >= 0f ? $"{FinalAfter:0.00} s after the buzzer, {(clock.EndedAtRest ? "at rest" : "on time")}" : "not yet")}";
    }

    private static IEnumerable<object> TurnAPiece(MatchClock clock, float radPerSec, TurnedMatch seen)
    {
        Rigidbody piece = seen.Piece = Object.FindObjectsByType<Rigidbody>().OrderBy(rb => rb.name).FirstOrDefault(rb =>
            MatchValidation.IsLoose(rb));
        if (piece == null) yield break;
        clock.StartMatch(SecondMatchSeconds);
        float started = Time.time;
        while (clock.State == MatchClock.Phase.Running && Time.time - started < SecondMatchSeconds + 2f) yield return null;
        var watch = new FieldWatch(Object.FindObjectsByType<RobotMotorController>());
        piece.isKinematic = true;
        Vector3 pivot = piece.worldCenterOfMass, offset = piece.position - pivot;
        Quaternion turnedFrom = piece.rotation;
        float turnStarted = Time.time;
        while (clock.State == MatchClock.Phase.Buzzed && Time.time - clock.BuzzedAt < MatchClock.FinalWithinSeconds + 1f)
        {
            Quaternion turn = Quaternion.AngleAxis((Time.time - turnStarted) * radPerSec * Mathf.Rad2Deg, Vector3.up);
            piece.MovePosition(pivot + turn * offset);
            piece.MoveRotation(turn * turnedFrom);
            watch.Sample();
            yield return null;
        }
        if (clock.State != MatchClock.Phase.Final) { seen.Seen = $"{piece.name}: no final"; yield break; }
        seen.FinalAfter = clock.FinalAt - clock.BuzzedAt;
        seen.PieceSpin = watch.SpinOf(piece, clock.FinalAt - MatchClock.RestWindow);
        seen.Seen = $"{piece.name} turned at {radPerSec} rad/s: its centre went {(piece.worldCenterOfMass - pivot).magnitude:0.000} " +
                    $"units; over the {MatchClock.RestWindow} s before the final " +
                    watch.Fastest(clock.FinalAt - MatchClock.RestWindow, out _, out _);
    }

    // Null until the score is final; then says whether it came when it should have: once the field
    // was at rest, judged here by how far everything went over the RestWindow before it (with twice
    // the clock's allowance, for a frame's difference), or on time. Called on the first frame it is final.
    private static string FinalCameRightly(MatchClock clock, FieldWatch watch)
    {
        if (clock.State != MatchClock.Phase.Final) return null;
        float speed = float.MaxValue, spin = float.MaxValue;
        string fastest = watch != null ? watch.Fastest(clock.FinalAt - MatchClock.RestWindow, out speed, out spin) : "no watch";
        float after = clock.FinalAt - clock.BuzzedAt;
        Claim(watch != null && (clock.EndedAtRest
                ? speed <= 2f * MatchClock.RestSpeed && spin <= 2f * MatchClock.RestSpin
                : after >= MatchClock.FinalWithinSeconds - 0.02f),
            $"The final comes once the field is at rest or {MatchClock.FinalWithinSeconds} s after the buzzer, never before: " +
            $"{after:0.00} s after it, {(clock.EndedAtRest ? "at rest" : "on time")}; over the {MatchClock.RestWindow} s before it {fastest}");
        return fastest;
    }

    // Where everything that has to come to rest had its centre of mass, and how it was turned, every
    // SampleEvery seconds: each loose piece and Toggle, and each robot's articulation root. Gathered
    // here, not asked of the clock.
    private sealed class FieldWatch
    {
        private const float SampleEvery = 0.02f;
        private readonly Component[] things;
        private readonly List<(float time, Vector3[] at, Quaternion[] turned)> samples = new List<(float, Vector3[], Quaternion[])>();

        public FieldWatch(RobotMotorController[] drives)
        {
            things = Object.FindObjectsByType<Rigidbody>().Where(b => !b.isKinematic).Cast<Component>()
                .Concat(drives.Select(Root)).ToArray();
            Sample();
        }

        private static Component Root(RobotMotorController drive)
        {
            ArticulationBody root = RobotRoot.Chassis(drive).GetComponent<ArticulationBody>();
            return root != null ? root : drive.transform;
        }

        private static Vector3 Centre(Component c) =>
            c is Rigidbody b ? b.worldCenterOfMass : c is ArticulationBody a ? a.worldCenterOfMass : c.transform.position;

        private static Quaternion Turn(Component c) => c is Rigidbody b ? b.rotation : c.transform.rotation;

        public void Sample()
        {
            if (samples.Count > 0 && Time.time - samples[samples.Count - 1].time < SampleEvery) return;
            samples.Add((Time.time, things.Select(t => t != null ? Centre(t) : Vector3.zero).ToArray(),
                things.Select(t => t != null ? Turn(t) : Quaternion.identity).ToArray()));
        }

        // The last sample at or before `since`, and the seconds from it to now.
        private (float time, Vector3[] at, Quaternion[] turned) From(float since, out float seconds)
        {
            var from = samples.LastOrDefault(x => x.time <= since);
            if (from.at == null) from = samples[0];
            seconds = Mathf.Max(Time.time - from.time, 1e-3f);
            return from;
        }

        // How fast one of them turned, from the last sample at or before `since` to now.
        public float SpinOf(Component thing, float since)
        {
            var from = From(since, out float seconds);
            int i = System.Array.IndexOf(things, thing);
            return i < 0 ? 0f : Quaternion.Angle(Turn(thing), from.turned[i]) * Mathf.Deg2Rad / seconds;
        }

        // The fastest anything went, and turned, from the last sample at or before `since` to now.
        public string Fastest(float since, out float speed, out float spin)
        {
            var from = From(since, out float seconds);
            speed = 0f;
            spin = 0f;
            string far = "nothing", turned = "nothing";
            for (int i = 0; i < things.Length; i++)
            {
                if (things[i] == null) continue;
                float v = (Centre(things[i]) - from.at[i]).magnitude / seconds;
                float w = Quaternion.Angle(Turn(things[i]), from.turned[i]) * Mathf.Deg2Rad / seconds;
                if (v > speed) { speed = v; far = things[i].name; }
                if (w > spin) { spin = w; turned = things[i].name; }
            }
            return $"the fastest thing went {speed:0.000} units/s ({far}) and turned {spin:0.000} rad/s ({turned}), over {seconds:0.00} s";
        }
    }

    // The longest a let-go drivetrain takes to bring its wheel commands to 0 from full, by its own
    // constants. A full throttle command falls at its brake deceleration (brakeG over its top speed)
    // while it coasts, or at its throttle's fall rate when it does not; a turn it was making when let
    // go fades on spinCoastSeconds until it is under SpinCoastEnd. Whichever is slowest. (Measured: a
    // straight brake is 1.11 s on this robot, and a robot turning at the buzzer took 1.34-1.47 s.)
    private static float StopSeconds(RobotMotorController robot)
    {
        float brake = robot.Tuning.brakeG > 0f
            ? robot.Tuning.topSpeed / (robot.Tuning.brakeG * Mathf.Abs(Physics.gravity.y)) : float.PositiveInfinity;
        float slew = 1f / robot.ThrottleRate(robot.throttleFallPerSec);
        float turn = robot.spinCoastSeconds * Mathf.Log(1f / RobotMotorController.SpinCoastEnd);
        return Mathf.Max(brake, slew, turn);
    }

    private static bool Stopped(float stoppedAt, RobotMotorController robot) =>
        stoppedAt >= 0f && stoppedAt <= StopSeconds(robot) + StopSlack;

    private static string StopText(float stoppedAt, RobotMotorController robot) =>
        (stoppedAt >= 0f ? $"{stoppedAt:0.00} s" : $"not by {WatchFrom + WatchSeconds} s ({WheelCommands(robot):0.0} deg/s)") +
        $" against {StopSeconds(robot):0.00} s";

    // The largest wheel command on either robot, in deg/s.
    private static float WheelCommands(params RobotMotorController[] robots) =>
        robots.SelectMany(r => r.leftWheels.Concat(r.rightWheels)).Where(w => w != null)
            .Select(w => Mathf.Abs(w.xDrive.targetVelocity)).DefaultIfEmpty(0f).Max();

    // Where a HUD element is on its Canvas, in canvas units.
    private static Rect InCanvas(RectTransform rect)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        Transform canvas = rect.GetComponentInParent<Canvas>().rootCanvas.transform;
        Vector3 min = canvas.InverseTransformPoint(corners[0]), max = canvas.InverseTransformPoint(corners[2]);
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private static string Show(Rect r) => $"x {r.xMin:0} to {r.xMax:0}, y {r.yMin:0} to {r.yMax:0}";
}
