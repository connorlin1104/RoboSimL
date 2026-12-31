using System;
using System.Collections.Generic;
using UnityEngine;

// Every player-facing setting, in one file. All of them are PlayerPrefs-backed — not stored on any
// asset — so changing one never dirties the project, and the choice persists per device across
// restarts. Each setting is its own small static class so call sites read as
// `DriveFeelSettings.TurnSensitivity`, not a grab-bag of unrelated keys.
//
// Every write flushes immediately (PlayerPrefs.Save) so a force-quit doesn't lose the choice; the
// SettingsPrefs helper is the single place that rule lives.

// The shared read/write shapes: bools stored as 0/1 ints, floats clamped on BOTH read and write so
// a stale or hand-edited pref can't smuggle an out-of-range value into the game.
internal static class SettingsPrefs
{
    // An object kept as JSON. A missing or corrupt value reads as a fresh one: a bad pref must never
    // throw on the launch path or lock the player out of a screen.
    public static T GetJson<T>(string key) where T : new()
    {
        string json = PlayerPrefs.GetString(key, string.Empty);
        if (string.IsNullOrEmpty(json)) return new T();
        try { return JsonUtility.FromJson<T>(json) ?? new T(); }
        catch (Exception) { return new T(); }
    }

    public static void SetJson(string key, object value)
    {
        PlayerPrefs.SetString(key, JsonUtility.ToJson(value));
        PlayerPrefs.Save(); // flush now so a force-quit doesn't lose it
    }

    public static bool GetBool(string key, bool defaultValue)
        => PlayerPrefs.GetInt(key, defaultValue ? 1 : 0) != 0;

    public static void SetBool(string key, bool value)
    {
        PlayerPrefs.SetInt(key, value ? 1 : 0);
        PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the choice
    }

    public static float GetFloat(string key, float defaultValue, float min, float max)
        => Mathf.Clamp(PlayerPrefs.GetFloat(key, defaultValue), min, max);

    public static void SetFloat(string key, float value, float min, float max)
    {
        PlayerPrefs.SetFloat(key, Mathf.Clamp(value, min, max));
        PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the choice
    }
}

// The field scene's three camera views, in the order the camera button steps through them.
public enum CameraView
{
    Free = 0,     // the free-look field camera (TouchCameraController), the default
    Follow = 1,   // the robot follow camera (RobotChaseCamera)
    Driver = 2,   // where the driver stands, behind the wall, turning to follow the robot (DriverViewCamera)
}

// Which camera view is active. Stepped by the field scene's camera button, CameraViewToggle.
// PlayerPrefs-backed so the Reset button, which reloads the scene, brings you back into the view you
// were driving in.
public static class CameraViewSettings
{
    public const string ViewPrefKey = "CameraView";
    // Before the driver's view (12-26) the choice was an on/off for the follow camera. Read once, while
    // nothing is saved under ViewPrefKey, so a player who drove in the follow view still does.
    public const string FollowRobotPrefKey = "CameraFollowRobot";
    public const CameraView DefaultView = CameraView.Free;

    public static CameraView View
    {
        get
        {
            if (!PlayerPrefs.HasKey(ViewPrefKey))
                return SettingsPrefs.GetBool(FollowRobotPrefKey, false) ? CameraView.Follow : DefaultView;
            int saved = PlayerPrefs.GetInt(ViewPrefKey, (int)DefaultView);
            return saved >= (int)CameraView.Free && saved <= (int)CameraView.Driver ? (CameraView)saved : DefaultView;
        }
        set
        {
            PlayerPrefs.SetInt(ViewPrefKey, (int)value);
            PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the choice
        }
    }

    // The view the camera button goes to next: Free, Follow, Driver, then Free again.
    public static CameraView Next(CameraView view) => (CameraView)(((int)view + 1) % 3);
}

// How opaque the on-screen controls (joysticks AND controller buttons) are drawn in the field
// scene. Companion to JoystickSettings (size); ControlsAppearance applies both at scene load.
public static class ControlsOpacitySettings
{
    public const string OpacityPrefKey = "ControlsOpacity";

    // The default matches how the joysticks have always looked (their authored image alpha was
    // ~0.59). The floor keeps the controls faintly visible: a CanvasGroup at alpha 0 still
    // receives touches, and fully invisible-but-active controls are a trap.
    public const float MinOpacity = 0.2f;
    public const float MaxOpacity = 1f;
    public const float DefaultOpacity = 0.6f;

    public static float Opacity
    {
        get => SettingsPrefs.GetFloat(OpacityPrefKey, DefaultOpacity, MinOpacity, MaxOpacity);
        set => SettingsPrefs.SetFloat(OpacityPrefKey, value, MinOpacity, MaxOpacity);
    }
}

// How the drivetrain feels to drive. Unlike ReverseDriveSettings, RobotMotorController CACHES
// these at Awake rather than reading them live: they're consumed in FixedUpdate at 100 Hz, and
// entering the field scene always re-runs Awake, so a change still takes effect on the next Drive.
public static class DriveFeelSettings
{
    public const string DriveSensitivityPrefKey = "DriveSensitivity";
    public const string TurnSensitivityPrefKey = "TurnSensitivity2";

    // Scales the throttle command. Below 1 the robot simply never commands full speed — useful on
    // a phone where a small on-screen stick makes fine control hard.
    public const float MinDriveSensitivity = 0.3f;
    public const float MaxDriveSensitivity = 1f;
    public const float DefaultDriveSensitivity = 1f;

    // Scales the turn command, on TOP of the robot's own turn rates, so 1.0 means "whatever this
    // robot was built to do" — which is a standing pivot at RobotMotorController.pivotTurnRate (0.65,
    // about 225 deg/s on a 654V) blending to the calmer turnRate (0.35) at full throttle. Those two
    // came down from 1.0/0.5 on 2026-09-06: the numbers had not moved since 08-30 but the tyre
    // underneath them had, and the same command started spinning the robot half as fast again.
    //
    // 100% IS THE SNAPPY STICK, AND THE TOP (2026-11-22, Connor: the max "for some reason is at 150%
    // which doesn't exactly make sense", and he wanted the default at the max). Above 1 the multiplier
    // was only ever a stick curve, never more turn: the command is clamped to +-1 before the robot's
    // rate applies, so 1.5 just made full turn arrive at two thirds of the stick travel, partly undoing
    // the 0.55 turn expo. The slider now reads 30-100% and RobotMotorController multiplies it by
    // TurnStickGain, so 100% is that old 150% curve and the ceiling is still one full-stick turn.
    // The pref key moved from "TurnSensitivity" so every saved value (Connor saw 60% on his) starts
    // again at the new default rather than meaning something different on the new scale.
    public const float MinTurnSensitivity = 0.3f;
    public const float MaxTurnSensitivity = 1f;
    public const float DefaultTurnSensitivity = 1f;
    public const float TurnStickGain = 1.5f;

    public static float DriveSensitivity
    {
        get => SettingsPrefs.GetFloat(DriveSensitivityPrefKey, DefaultDriveSensitivity,
            MinDriveSensitivity, MaxDriveSensitivity);
        set => SettingsPrefs.SetFloat(DriveSensitivityPrefKey, value,
            MinDriveSensitivity, MaxDriveSensitivity);
    }

    public static float TurnSensitivity
    {
        get => SettingsPrefs.GetFloat(TurnSensitivityPrefKey, DefaultTurnSensitivity,
            MinTurnSensitivity, MaxTurnSensitivity);
        set => SettingsPrefs.SetFloat(TurnSensitivityPrefKey, value,
            MinTurnSensitivity, MaxTurnSensitivity);
    }

    // Retired: "Smooth Acceleration" and "Coast When You Let Go" were checkboxes here, and are now
    // unconditional — they aren't features, they're what a drivetrain does. Wipe the stored ints,
    // because a getter's default only applies when the key is ABSENT: anyone who once unticked
    // either box has a 0 on disk, and without this they would be silently stuck with the old
    // snap-throttle and locked-wheel stop forever, with no control left to turn them back on.
    // (Same DeleteKey-on-upgrade shape as ControlsLayoutSettings.)
    private const string RetiredSmoothAccelerationKey = "SmoothAcceleration";
    private const string RetiredCoastOnReleaseKey = "DriveCoastOnRelease";

    // "My Robot Has Traction Wheels" joins them. It asked the player a question about their hardware
    // that the sim cannot read off the model, and answering it wrong changed the physics — so it is
    // no longer theirs to answer, and RobotMotorController.BrakeFraction is the omni number for
    // everyone. The wipe matters for the same reason as above: anyone who ticked the box has a 1 on
    // disk, and there is no longer a control that could untick it.
    private const string RetiredTractionWheelsKey = "TractionWheels";

    private static readonly string[] RetiredKeys =
    {
        RetiredSmoothAccelerationKey, RetiredCoastOnReleaseKey, RetiredTractionWheelsKey,
    };

    public static void ClearRetiredKeys()
    {
        bool any = false;
        foreach (string key in RetiredKeys) any |= PlayerPrefs.HasKey(key);
        if (!any) return;

        foreach (string key in RetiredKeys) PlayerPrefs.DeleteKey(key);
        PlayerPrefs.Save();
    }
}

// RETIRED: WheelTypeSettings lived here. It stored whether the player's robot ran traction wheels
// rather than omnis — the one thing about a drivetrain the sim cannot read off the model, since
// every wheel is a sphere collider with one friction coefficient — and it picked between
// DrivetrainTuning's two brake fractions.
//
// It is gone because it was a physics switch dressed as a preference: a player who ticked it (or
// left it ticked from a robot they no longer drive) got a different stop with no way to tell that
// was why. Every robot brakes on the omni number. The per-robot answer came back where it belongs —
// RobotMotorController.tractionPair, set by whoever rigs the robot — and it changes the TYRE
// (WheelTyreModel: a traction wheel keeps its sideways grip), never the brake.
// DriveFeelSettings.ClearRetiredKeys wipes the stored value.

// The field the game plays on: the full field, always. The lite field is out of the game (Connor 12-26): no
// setting, and not in the build. LiteScene and its builder stay, for the checks that run on it: one of each
// field feature, which exercises every mechanism an order of magnitude cheaper than the full field's ~4,000
// GameObjects and 73 loose pieces. Build it with Tools > RoboSim > Scenes > Build Lite Field Scene.
public static class FieldSceneSettings
{
    // Scene names as registered in Build Settings (SceneManager.LoadScene takes the name, not path).
    public const string FullFieldSceneName = "SampleScene";
    public const string LiteFieldSceneName = "LiteScene";   // the checks' field only, never loaded by the game

    // The old Lite Field switch's key. Cleared at launch, so an old choice cannot outlive the switch.
    public const string RetiredUseLiteFieldPrefKey = "UseLiteField";

    public static void ClearRetiredKeys() => PlayerPrefs.DeleteKey(RetiredUseLiteFieldPrefKey);
}

// Which game the field plays (Connor 12-26): a Match, or Skills. Set by the Home screen's Match and Skills
// buttons, and kept through Reset, which reloads the field. Not saved: the game opens on the Home screen, which
// sets it, and a field opened straight in the Editor plays a Match.
//
// SKILLS is a match for one robot, on the same field:
//   - no pin in any goal at the start (SkillsSetup takes them off);
//   - a 1:00 driver-controlled clock, with no autonomous period, whether Match Timer is on or not (MatchClock);
//   - SkillsPins pins and SkillsCups cups to load in all, from any loader (MatchLoadSupply);
//   - one score, the two alliances' added, with a yellow half counting only in a quadrant whose Toggle shows
//     the colour of the alliance goal in it (MatchRules.SkillsOwnerOf).
public static class GameModeSettings
{
    public enum Mode { Match, Skills }

    public const float SkillsSeconds = 60f;

    public static Mode Current { get; set; } = Mode.Match;
    public static bool Skills => Current == Mode.Skills;

    // With the Editor's domain reload switched off, a static outlives Play: start every Play on a Match.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlay() => Current = Mode.Match;
}

// Whether Match plays a timed match (Settings > Robot > Match). On: the field opens on the 0:15
// autonomous clock, a 3-2-1 pause, then 1:45 of driver control; at 0:00 the buzzer stops every robot
// and the final score comes up (MatchClock).
// Off: free drive with no clock, as before the clock existed. Read as the field wakes, so flipping it
// takes effect on the next Match. Skills is always timed, whatever this says (GameModeSettings).
// Every robot starts the match holding its alliance's pin in its floor intake, or its claw (MatchPreload, Connor 12-13, 12-26).
// Not in the menus yet. The older Play sessions switch it off, so they start empty as they were written to.
public static class MatchPreloadSettings
{
    public const string PrefKey = "MatchPreload";
    public const bool DefaultOn = true;

    public static bool On
    {
        get => SettingsPrefs.GetBool(PrefKey, DefaultOn);
        set => SettingsPrefs.SetBool(PrefKey, value);
    }
}

// Who plays a Match (Settings > Robot > Match; Connor 12-27: "a choice of Alone, 1v1 or 2v2 ... starting on 2v2").
// The AI robots are there with Match Timer on or off. Skills is always one robot. Read as the field starts
// (MatchLineup), so a change lands on the next Match.
public enum MatchRobots
{
    Alone,      // the player's robot only
    OneVsOne,   // ...and one blue AI opponent
    TwoVsTwo,   // ...a red AI teammate and two blue AI opponents
}

public static class MatchRobotsSettings
{
    public const string PrefKey = "MatchRobots";
    public const MatchRobots Default = MatchRobots.TwoVsTwo;

    // Kept by name, so a robot count added between two others later cannot change what was chosen.
    public static MatchRobots Robots
    {
        get => Parse(PlayerPrefs.GetString(PrefKey, string.Empty));
        set
        {
            PlayerPrefs.SetString(PrefKey, value.ToString());
            PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the choice
        }
    }

    public static MatchRobots Parse(string stored)
    {
        foreach (MatchRobots robots in Enum.GetValues(typeof(MatchRobots)))
            if (robots.ToString() == stored) return robots;
        return Default;
    }

    // Alone, 1v1, 2v2 and round again: the button in Settings steps through them.
    public static MatchRobots Next(MatchRobots robots) => robots switch
    {
        MatchRobots.Alone => MatchRobots.OneVsOne,
        MatchRobots.OneVsOne => MatchRobots.TwoVsTwo,
        _ => MatchRobots.Alone,
    };

    // What the button says.
    public static string ButtonText(MatchRobots robots) => "Match Robots:  " + DisplayName(robots);

    public static string DisplayName(MatchRobots robots) => robots switch
    {
        MatchRobots.Alone => "Alone",
        MatchRobots.OneVsOne => "1v1",
        _ => "2v2",
    };
}

public static class MatchTimerSettings
{
    public const string PrefKey = "MatchTimer";
    public const bool DefaultOn = false;

    // A match (game manual): the 15 s autonomous period, a 3 s pause with every robot stopped, then the
    // 1:45 driver-controlled period (Connor, 12-26). Autonomous is driver control for now.
    public const float AutonomousSeconds = 15f;
    public const float PauseSeconds = 3f;
    public const float DriverSeconds = 105f;
    public const float WholeSeconds = AutonomousSeconds + PauseSeconds + DriverSeconds;   // the buzzer, 2:03 in

    public static bool On
    {
        get => SettingsPrefs.GetBool(PrefKey, DefaultOn);
        set => SettingsPrefs.SetBool(PrefKey, value);
    }
}

// How large the on-screen driving joysticks are drawn. The joysticks are authored at a fixed pixel
// size that reads fine on a large editor Game view but feels cramped on a physically small phone,
// since the canvas scales by screen size and keeps them the same *proportion* everywhere.
// ControlsAppearance applies the value in the field scene.
public static class JoystickSettings
{
    public const string ScalePrefKey = "JoystickScale";

    // 1.0 == the size the joysticks are authored at in the scene. The default leans larger than
    // authored so the sticks are comfortable on a physically small phone out of the box; the
    // bounds keep them usable: never so tiny they can't be hit, never so huge they swallow the
    // field view.
    public const float MinScale = 0.6f;
    public const float MaxScale = 2.5f;
    public const float DefaultScale = 1.4f;

    // Multiplier applied to the joysticks' authored size.
    public static float Scale
    {
        get => SettingsPrefs.GetFloat(ScalePrefKey, DefaultScale, MinScale, MaxScale);
        set => SettingsPrefs.SetFloat(ScalePrefKey, value, MinScale, MaxScale);
    }
}

// Whether the match loaders spawn automatically when the robot drives onto their tape, or — the
// DEFAULT — only when the player presses the field scene's Match Load button. Manual is the
// default because it is the one the driver is in charge of: the manual spawn drops from extra
// height so the piece falls INTO the robot, and a piece that appears the instant you touch the
// tape lands wherever the robot happened to be, whether or not it was ready for it. Ticking the
// box in Settings restores spawn-on-arrival.
public static class MatchLoadSettings
{
    public const string AutomaticPrefKey = "AutomaticMatchloading";
    public const bool DefaultAutomatic = false;

    public static bool Automatic
    {
        get => SettingsPrefs.GetBool(AutomaticPrefKey, DefaultAutomatic);
        set => SettingsPrefs.SetBool(AutomaticPrefKey, value);
    }

    // What the loaders drop: one of MatchLoadKind.All, by its place in that list, picked on the field
    // screen (MatchLoadPicker) and kept through Reset and the next session. The default is what the
    // loaders always dropped, a stack as the match-load prefabs hold it.
    public const string KindPrefKey = "MatchLoadKind";

    public static int KindIndex
    {
        get => Mathf.Clamp(PlayerPrefs.GetInt(KindPrefKey, 0), 0, MatchLoadKind.All.Length - 1);
        set
        {
            PlayerPrefs.SetInt(KindPrefKey, Mathf.Clamp(value, 0, MatchLoadKind.All.Length - 1));
            PlayerPrefs.Save();
        }
    }

    // The picker's flip switch: every stack the pin-at-the-bottom way (MatchLoadKind.PinBottom). Kept
    // like the kind. Off by default, the cup at the bottom as the prefabs hold it.
    public const string PinBottomPrefKey = "MatchLoadPinBottom";

    public static bool PinBottom
    {
        get => PlayerPrefs.GetInt(PinBottomPrefKey, 0) != 0;
        set
        {
            PlayerPrefs.SetInt(PinBottomPrefKey, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    public static MatchLoadKind Kind => MatchLoadKind.All[KindIndex].WithPinBottom(PinBottom);
}

// Which end of the robot the drive controls treat as "front". Off (default): forward stick drives
// the robot's normal front. On: the control frame is flipped 180°, so the opposite end becomes
// front — some drivers want the intake in front, others the scoring end. RobotMotorController
// reads it live in FixedUpdate, so no spawner wiring is needed.
public static class ReverseDriveSettings
{
    public const string ReversedPrefKey = "ReverseDriveDirection";
    public const bool DefaultReversed = false;

    public static bool Reversed
    {
        get => SettingsPrefs.GetBool(ReversedPrefKey, DefaultReversed);
        set => SettingsPrefs.SetBool(ReversedPrefKey, value);
    }
}

// Per-device saved positions for the on-screen control groups, edited on the home screen's
// "Edit Control Layout" preview and applied in the field scene by ControlsAppearance.
//
// Each control's saved value is an OFFSET (dx, dy) in 1920x1080 reference pixels from its
// authored position (x right, y up — the same axes as RectTransform.anchoredPosition), keyed by
// the control's field-scene GameObject name (see ControlsLayout). Storing a delta rather than an
// absolute position means a Reset just clears the keys, and re-running the Build Drive Controls
// tool (which re-authors the base positions) doesn't strand a saved layout.
public static class ControlsLayoutSettings
{
    private const string KeyPrefix = "ControlsPos_";

    public static Vector2 GetOffset(string controlName)
    {
        return new Vector2(
            PlayerPrefs.GetFloat(KeyPrefix + controlName + "_x", 0f),
            PlayerPrefs.GetFloat(KeyPrefix + controlName + "_y", 0f));
    }

    public static void SetOffset(string controlName, Vector2 offset)
    {
        PlayerPrefs.SetFloat(KeyPrefix + controlName + "_x", offset.x);
        PlayerPrefs.SetFloat(KeyPrefix + controlName + "_y", offset.y);
        PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the layout
    }

    // Clears every saved control position so the layout returns to the authored defaults.
    public static void Reset()
    {
        foreach (ControlsLayout.ControlInfo control in ControlsLayout.Controls)
        {
            PlayerPrefs.DeleteKey(KeyPrefix + control.name + "_x");
            PlayerPrefs.DeleteKey(KeyPrefix + control.name + "_y");
        }
        PlayerPrefs.Save();
    }
}

// The owner codes entered on THIS device, which is what unlocks private robots in the model picker.
//
// Why codes rather than accounts: teams don't want their designs hole-counted, but the app has no
// backend and no sign-in. A private robot still ships inside the app — it's just filtered out of the
// picker until its owner types the code they were given. That stops casual copying between players;
// it is NOT protection against someone digging through the app's files, and it isn't meant to be.
// Real privacy needs the robot to live on a server and download only after the uploader is verified.
//
// Stored in PlayerPrefs as one JSON string, following the ControllerBindings convention (JsonUtility
// can't serialize a Dictionary or a bare List, so it goes through a small [Serializable] holder).
public static class RobotOwnerSettings
{
    public const string CodesPrefKey = "UnlockedRobotCodes";

    [Serializable]
    private class CodeList
    {
        public List<string> codes = new List<string>();
    }

    // Codes are compared case- and whitespace-insensitively: they get read off a screenshot or a
    // Discord message and typed on a phone keyboard, so "654v-8213 " must match "654V-8213".
    public static string Normalize(string code)
    {
        return string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim().ToUpperInvariant();
    }

    public static bool HasCode(string code)
    {
        string wanted = Normalize(code);
        if (wanted.Length == 0) return false;

        foreach (string held in Load().codes)
        {
            if (Normalize(held) == wanted) return true;
        }
        return false;
    }

    // A catalog entry may name SEVERAL codes that reveal it — typically its own one-off code plus the
    // code for the team that owns it — so one team code can open every robot that team uploaded.
    //
    // Separators are comma, semicolon and whitespace. '-' is deliberately NOT one: codes look like
    // "654V-8213", and splitting on the dash would turn one code into two that match nothing.
    private static readonly char[] Separators = { ',', ';', ' ', '\t', '\n', '\r' };

    // The normalized, de-duplicated codes named by `codes`. Empty for a null/blank field.
    public static List<string> SplitCodes(string codes)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(codes)) return result;

        foreach (string part in codes.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            string normalized = Normalize(part);
            if (normalized.Length > 0 && !result.Contains(normalized)) result.Add(normalized);
        }
        return result;
    }

    // True when ANY of the codes named by `codes` is held on this device — holding the team code is
    // as good as holding the robot's own code.
    public static bool HasAnyCode(string codes)
    {
        foreach (string code in SplitCodes(codes))
        {
            if (HasCode(code)) return true;
        }
        return false;
    }

    public static List<string> AllCodes()
    {
        return Load().codes;
    }

    // Returns false when the code is blank or already held, so the UI can say so instead of silently
    // appearing to work.
    public static bool AddCode(string code)
    {
        string normalized = Normalize(code);
        if (normalized.Length == 0) return false;
        if (HasCode(normalized)) return false;

        CodeList list = Load();
        list.codes.Add(normalized);
        Save(list);
        return true;
    }

    public static bool RemoveCode(string code)
    {
        string normalized = Normalize(code);
        CodeList list = Load();
        int removed = list.codes.RemoveAll(held => Normalize(held) == normalized);
        if (removed == 0) return false;

        Save(list);
        return true;
    }

    private static CodeList Load()
    {
        CodeList list = SettingsPrefs.GetJson<CodeList>(CodesPrefKey);
        if (list.codes == null) list.codes = new List<string>();
        return list;
    }

    private static void Save(CodeList list) => SettingsPrefs.SetJson(CodesPrefKey, list);
}

// Which inbox notices this device has already read.
//
// A notice that hands over an owner code needs no memory of its own: once the code is held, the item
// filters itself out on the next launch. A notice that is only a MESSAGE — "I couldn't get your robot
// running, here's what went wrong" — leaves no such trace, so without this it would reappear every
// single launch, forever, with no way to make it stop.
//
// Keyed by RobotInboxService.KeyFor, which is the item's own id when it has one and a fingerprint of
// its text otherwise. Fingerprinting on purpose: rewriting a message SHOULD show it again, because a
// rewritten message is a new thing to say.
public static class RobotInboxSettings
{
    public const string SeenPrefKey = "SeenInboxNotices";

    [Serializable]
    private class KeyList
    {
        public List<string> keys = new List<string>();
    }

    public static bool HasSeen(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;

        foreach (string seen in Load().keys)
        {
            if (seen == key) return true;
        }
        return false;
    }

    // False when the key is blank or already recorded, so a caller can count what it actually did.
    public static bool MarkSeen(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (HasSeen(key)) return false;

        KeyList list = Load();
        list.keys.Add(key);
        Save(list);
        return true;
    }

    public static void Forget()
    {
        if (!PlayerPrefs.HasKey(SeenPrefKey)) return;

        PlayerPrefs.DeleteKey(SeenPrefKey);
        PlayerPrefs.Save();
    }

    private static KeyList Load()
    {
        KeyList list = SettingsPrefs.GetJson<KeyList>(SeenPrefKey);
        if (list.keys == null) list.keys = new List<string>();
        return list;
    }

    private static void Save(KeyList list) => SettingsPrefs.SetJson(SeenPrefKey, list);
}

// Whether the performance readout (PerfOverlay) is on: frame times, heat and memory in the corner of every screen,
// and logged to a file in the app's Files folder. Off by default — it is for measuring the app on a phone, not for
// playing it. Settings > Robot > Performance. The overlay reads it at launch, so a launch is measured from its first
// frame when the switch was left on.
public static class PerformanceStatsSettings
{
    public const string ShowPrefKey = "ShowPerformanceStats";
    public const bool DefaultShow = false;

    public static bool Show
    {
        get => SettingsPrefs.GetBool(ShowPrefKey, DefaultShow);
        set => SettingsPrefs.SetBool(ShowPrefKey, value);
    }
}

// What the home screen does with the selected robot (RobotStageView.StageMode): Drift turns it slowly and lets a finger
// spin it, Still shows it without moving, Off shows the app's chassis mark instead and draws no robot at all. Settings >
// Robot > Performance, under the performance switch, because what the turning robot costs is the first thing that
// readout measures, and Off is the cheapest home screen there is. Stored by NAME, so reordering the enum can't turn an old
// choice into a different one; anything unreadable is Drift.
public static class HomeStageSettings
{
    public const string ModePrefKey = "HomeStageMode";
    public const RobotStageView.StageMode DefaultMode = RobotStageView.StageMode.Drift;

    public static RobotStageView.StageMode Mode
    {
        get => Parse(PlayerPrefs.GetString(ModePrefKey, string.Empty));
        set
        {
            PlayerPrefs.SetString(ModePrefKey, value.ToString());
            PlayerPrefs.Save(); // flush now so a force-quit doesn't lose the choice
        }
    }

    // A stored name back to its mode, by exact name: Enum.TryParse would also take "1", "drift" or "Drift, Off".
    public static RobotStageView.StageMode Parse(string stored)
    {
        foreach (RobotStageView.StageMode mode in Enum.GetValues(typeof(RobotStageView.StageMode)))
            if (mode.ToString() == stored) return mode;
        return DefaultMode;
    }

    // Drift, Still, Off and round again: the button in Settings steps through them.
    public static RobotStageView.StageMode Next(RobotStageView.StageMode mode) => mode switch
    {
        RobotStageView.StageMode.Drift => RobotStageView.StageMode.Still,
        RobotStageView.StageMode.Still => RobotStageView.StageMode.Off,
        _ => RobotStageView.StageMode.Drift,
    };

    // What the button says.
    public static string ButtonText(RobotStageView.StageMode mode) => "Home Screen Robot:  " + DisplayName(mode);

    // "Turning" rather than the code's "Drift", a word that means something else to a driver.
    public static string DisplayName(RobotStageView.StageMode mode) => mode switch
    {
        RobotStageView.StageMode.Drift => "Turning",
        RobotStageView.StageMode.Still => "Still",
        _ => "Off",
    };
}

// How well the blue AI robots play a Match (AiDifficulty; Connor 12-30: "Easy, Medium, Hard", starting on Medium). The
// red AI teammate always plays its best. Read as the field starts (MatchLineup), so a change lands on the next Match.
public enum AiLevel { Easy, Medium, Hard }

public static class AiLevelSettings
{
    public const string PrefKey = "AiDifficulty";
    public const AiLevel Default = AiLevel.Medium;

    // Kept by name, as MatchRobotsSettings is.
    public static AiLevel Level
    {
        get => Parse(PlayerPrefs.GetString(PrefKey, string.Empty));
        set
        {
            PlayerPrefs.SetString(PrefKey, value.ToString());
            PlayerPrefs.Save();
        }
    }

    public static AiLevel Parse(string stored)
    {
        foreach (AiLevel level in Enum.GetValues(typeof(AiLevel)))
            if (level.ToString() == stored) return level;
        return Default;
    }

    // Easy, Medium, Hard and round again: the button in Settings steps through them.
    public static AiLevel Next(AiLevel level) => level switch
    {
        AiLevel.Easy => AiLevel.Medium,
        AiLevel.Medium => AiLevel.Hard,
        _ => AiLevel.Easy,
    };

    // What the button says.
    public static string ButtonText(AiLevel level) => "AI Difficulty:  " + level;
}
