using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// The match score, live: what each alliance would have if the match ended now (game manual v2.1,
// SC2 to SC6), worked out from the field four times a second.
//
// One per field scene, made at runtime by the player's RobotSpawner (Begin) on an object of its own,
// with the match clock (MatchClock) and the HUD that shows both (MatchHud). Nothing is authored into
// the field scenes or the robots.
//
// Each time it looks:
//   - every quadrant goal's stack (PieceHalves.ReadGoal), its yellow owned by the colour that
//     quadrant's Toggle is set to (ToggleReading);
//   - the Midfield goal's stack, its yellow owned by the alliance with more robots in the Midfield;
//   - 8 for every robot in the Midfield. The manual counts them at the end of the match; while it
//     runs, the score shows what they would earn if it ended now.
// In SKILLS (the clock's MatchClock.Skills) a quadrant's yellow is owned by MatchRules.SkillsOwnerOf instead: the
// alliance whose alliance goal is in it, while its Toggle shows that colour. Total is the one Skills score, red's
// and blue's points added.
// As a match's autonomous period ends, MatchClock has it work out the Autonomous Bonus (AwardAutonomous), which is
// part of each alliance's score from then on.
// When a timed match ends, MatchClock freezes it (Freeze): one last look, and that is the final score.
// MatchRules does the arithmetic. Four times a second is quicker than a person reads a changing
// number, and keeps the overlap queries (one per Toggle panel, one for the Midfield) off most frames.
public sealed class MatchScoreboard : MonoBehaviour
{
    public const float LookEverySeconds = 0.25f;

    // One goal and what it is worth now, for a breakdown.
    public struct GoalEntry
    {
        public GoalStack Goal;
        public int Quadrant;                 // index into Layout.Quadrants; -1 for the Midfield goal
        public MatchRules.GoalScore Score;
    }

    // One alliance's points by where they came from, for the final score.
    public struct Tally
    {
        public int PinHalves;     // Scored halves in the alliance's own colour
        public int YellowHalves;  // Scored yellow halves it owns
        public int Robots;        // its robots in the Midfield
        public int Bonus;         // its Autonomous Bonus, in points

        public int Points => PinHalves * MatchRules.AlliancePinHalfPoints + YellowHalves * MatchRules.YellowPinHalfPoints +
                             Robots * MatchRules.MidfieldRobotPoints + Bonus;
    }

    public int Red { get; private set; }
    public int Blue { get; private set; }
    // Skills' one score: both alliances' points (MatchRules.SkillsTotal).
    public int Total => MatchRules.SkillsTotal(Red, Blue);
    // Scored by Skills' rule for yellow, as of the last look: the field's clock is running Skills.
    public bool Skills { get; private set; }
    // Each alliance's Autonomous Bonus, in Red and Blue already: 0 until the autonomous period has ended.
    public int RedBonus { get; private set; }
    public int BlueBonus { get; private set; }
    public int RedRobotsInMidfield { get; private set; }
    public int BlueRobotsInMidfield { get; private set; }
    public IReadOnlyList<GoalEntry> Goals => goals;
    public FieldLayout Layout { get; private set; }
    public bool Frozen { get; private set; }

    private GoalEntry[] goals = new GoalEntry[0];
    private Alliance[] owners = new Alliance[0];
    private readonly List<MatchRules.StackPiece> stack = new List<MatchRules.StackPiece>();
    private float nextLook;
    private MatchClock clock;

    // Called by the player's RobotSpawner as its field scene wakes. In Skills the field is made ready for it
    // (SkillsSetup), before anything has stepped.
    public static MatchScoreboard Begin(Scene scene)
    {
        var host = new GameObject("Match");
        SceneManager.MoveGameObjectToScene(host, scene);
        if (GameModeSettings.Skills) host.AddComponent<SkillsSetup>();
        MatchScoreboard board = host.AddComponent<MatchScoreboard>();
        host.AddComponent<MatchClock>();
        host.AddComponent<MatchHud>();
        return board;
    }

    void Start()
    {
        clock = GetComponent<MatchClock>();
        if (!FieldLayout.TryBuild(out FieldLayout layout))
        {
            Debug.LogWarning("MatchScoreboard: no perimeter walls to find the field by, so nothing is scored.", this);
            enabled = false;
            return;
        }
        Layout = layout;
        var list = new List<GoalEntry>();
        for (int q = 0; q < layout.Quadrants.Count; q++)
            foreach (GoalStack goal in layout.Quadrants[q].Goals) list.Add(new GoalEntry { Goal = goal, Quadrant = q });
        if (layout.MidfieldGoal != null) list.Add(new GoalEntry { Goal = layout.MidfieldGoal, Quadrant = -1 });
        goals = list.ToArray();
        owners = new Alliance[layout.Quadrants.Count];
        Look();
    }

    void Update()
    {
        if (!Frozen && Time.time >= nextLook) Look();
    }

    // The final score: one last look at the field, and never another.
    public void Freeze()
    {
        if (enabled && Layout != null) Look();
        Frozen = true;
    }

    // The autonomous period has just ended: the bonus, by the score the field is worth now.
    public void AwardAutonomous()
    {
        ClearBonus();
        if (!enabled || Layout == null) return;
        Look();
        MatchRules.AutonomousBonus(Red, Blue, out int red, out int blue);
        RedBonus = red;
        BlueBonus = blue;
        Look();
    }

    // A match starting: no bonus yet.
    public void ClearBonus() => RedBonus = BlueBonus = 0;

    public Tally TallyFor(Alliance alliance)
    {
        var tally = new Tally
        {
            Robots = alliance == Alliance.Red ? RedRobotsInMidfield : alliance == Alliance.Blue ? BlueRobotsInMidfield : 0,
            Bonus = alliance == Alliance.Red ? RedBonus : alliance == Alliance.Blue ? BlueBonus : 0,
        };
        foreach (GoalEntry entry in goals)
        {
            tally.PinHalves += alliance == Alliance.Red ? entry.Score.RedHalves : alliance == Alliance.Blue ? entry.Score.BlueHalves : 0;
            if (alliance != Alliance.None && entry.Score.YellowOwner == alliance) tally.YellowHalves += entry.Score.YellowHalves;
        }
        return tally;
    }

    // Works the score out from the field as it is now.
    public void Look()
    {
        nextLook = Time.time + LookEverySeconds;
        IReadOnlyList<FieldLayout.Quadrant> quadrants = Layout.Quadrants;
        Skills = clock != null && clock.Skills;
        for (int q = 0; q < quadrants.Count; q++)
            owners[q] = quadrants[q].Goals.Count == 0 ? Alliance.None
                : Skills ? MatchRules.SkillsOwnerOf(quadrants[q].AllianceGoal, quadrants[q].ToggleColour)
                : MatchRules.OwnerOf(quadrants[q].ToggleColour);
        Layout.RobotsInMidfield(out int redRobots, out int blueRobots);
        Alliance midfieldOwner = MatchRules.MidfieldOwner(redRobots, blueRobots);

        int red = MatchRules.MidfieldPoints(redRobots) + RedBonus, blue = MatchRules.MidfieldPoints(blueRobots) + BlueBonus;
        for (int i = 0; i < goals.Length; i++)
        {
            PieceHalves.ReadGoal(goals[i].Goal, stack);
            MatchRules.GoalScore score = MatchRules.ScoreGoal(stack, goals[i].Quadrant >= 0 ? owners[goals[i].Quadrant] : midfieldOwner);
            goals[i].Score = score;
            red += score.Red;
            blue += score.Blue;
        }
        RedRobotsInMidfield = redRobots;
        BlueRobotsInMidfield = blueRobots;
        Red = red;
        Blue = blue;
    }
}
