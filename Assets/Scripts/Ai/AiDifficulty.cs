using UnityEngine;

// How well an AI robot plays: the three difficulty knobs together (slice 7 of Docs/Autonomous-Opponents.md), and the
// three presets a player picks from (Connor 12-30: presets only, starting on Medium).
//
//   - Communication: how well it and its AI teammate share out the jobs (AiChooser.communication).
//   - Aggression: how much a block is worth to it (AiBlockTask.aggression).
//   - Driving: the part of full speed it drives its routes at (AiDriver.drivingSkill).
//
// Only blue gets a preset (MatchLineup); your AI teammate, and every robot the Editor's test menus add, plays with
// everything at full, as the components come. Apply takes any values, not only a preset's: the self-play runner
// (slice 8) draws its own.
public struct AiDifficulty
{
    public float Communication, Aggression, Driving;

    public AiDifficulty(float communication, float aggression, float driving)
    {
        Communication = communication;
        Aggression = aggression;
        Driving = driving;
    }

    public static readonly AiDifficulty Easy = new AiDifficulty(0f, 0f, 0.5f);
    public static readonly AiDifficulty Medium = new AiDifficulty(0.5f, 0.5f, 0.75f);
    public static readonly AiDifficulty Hard = new AiDifficulty(1f, 1f, 1f);    // the AI as it was before slice 7

    public static AiDifficulty Of(AiLevel level) => level switch
    {
        AiLevel.Easy => Easy,
        AiLevel.Hard => Hard,
        _ => Medium,
    };

    // Sets `robot`'s knobs. At any time: each is read as it is used.
    public void Apply(GameObject robot)
    {
        if (robot.TryGetComponent(out AiChooser chooser)) chooser.communication = Communication;
        if (robot.TryGetComponent(out AiBlockTask blocker)) blocker.aggression = Aggression;
        if (robot.TryGetComponent(out AiDriver driver)) driver.drivingSkill = Driving;
    }

    // What `robot` is set to.
    public static AiDifficulty On(GameObject robot) => new AiDifficulty(robot.GetComponent<AiChooser>().communication,
        robot.GetComponent<AiBlockTask>().aggression, robot.GetComponent<AiDriver>().drivingSkill);

    public override string ToString() => $"{Communication:0.##}/{Aggression:0.##}/{Driving:0.##}";
}
