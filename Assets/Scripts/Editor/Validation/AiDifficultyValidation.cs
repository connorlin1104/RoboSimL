using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// AI Difficulty (AiDifficulty, AiLevelSettings; slice 7c), with no scene and no physics: what each level is, that a robot
// is given it, and how the choice is kept. Who is given it in a match: MatchLineupSessionValidation. How the levels
// play: AiDifficultyProbe.
//
//   Unity -batchmode -nographics -projectPath . -executeMethod AiDifficultyValidation.RunBatchValidate -quit
public static class AiDifficultyValidation
{
    private const string Title = "Validate AI Difficulty";

    [MenuItem("Tools/RoboSim/Validate/Validate AI Difficulty", false, 70)]
    private static void RunFromMenu() => ValidationUtil.RunInteractive(Title, Run);

    public static void RunBatchValidate() => ValidationUtil.RunBatch(Title, Run);

    private static string Run()
    {
        var checks = new ValidationUtil.Checks();
        AiDifficulty[] levels = { AiDifficulty.Of(AiLevel.Easy), AiDifficulty.Of(AiLevel.Medium), AiDifficulty.Of(AiLevel.Hard) };
        checks.That(levels[2].Equals(new AiDifficulty(1f, 1f, 1f)), $"Hard is everything at full, the AI as it was ({levels[2]})");
        for (int i = 0; i < 2; i++)
        {
            AiDifficulty low = levels[i], high = levels[i + 1];
            checks.That(low.Communication < high.Communication && low.Aggression < high.Aggression && low.Driving < high.Driving,
                $"{(AiLevel)i} ({low}) is below {(AiLevel)(i + 1)} ({high}) in every knob");
        }
        checks.That(levels.All(l => l.Driving >= AiDriver.LeastSkill && l.Communication >= 0f && l.Aggression >= 0f),
            "no level asks for less than a knob goes down to");

        // A robot as its components come, then with three numbers no preset has, each on its own knob.
        var robot = new GameObject("AiDifficulty test robot") { hideFlags = HideFlags.HideAndDontSave };
        robot.SetActive(false);
        try
        {
            robot.AddComponent<AiChooser>();
            if (robot.GetComponent<AiBlockTask>() == null) robot.AddComponent<AiBlockTask>();
            if (robot.GetComponent<AiDriver>() == null) robot.AddComponent<AiDriver>();
            checks.That(AiDifficulty.On(robot).Equals(new AiDifficulty(1f, 1f, 1f)), $"a robot nobody set plays at its best ({AiDifficulty.On(robot)})");
            new AiDifficulty(0.31f, 0.62f, 0.83f).Apply(robot);
            checks.That(robot.GetComponent<AiChooser>().communication == 0.31f && robot.GetComponent<AiBlockTask>().aggression == 0.62f &&
                        robot.GetComponent<AiDriver>().drivingSkill == 0.83f, $"Apply sets each knob to its own number ({AiDifficulty.On(robot)})");
        }
        finally { Object.DestroyImmediate(robot); }

        // The choice, kept by name. This machine's own is put back.
        bool had = PlayerPrefs.HasKey(AiLevelSettings.PrefKey);
        string was = PlayerPrefs.GetString(AiLevelSettings.PrefKey, "");
        try
        {
            PlayerPrefs.DeleteKey(AiLevelSettings.PrefKey);
            checks.That(AiLevelSettings.Level == AiLevel.Medium, $"a player who chose nothing plays Medium ({AiLevelSettings.Level})");
            foreach (AiLevel level in Enum.GetValues(typeof(AiLevel)))
            {
                AiLevelSettings.Level = level;
                checks.That(AiLevelSettings.Level == level && PlayerPrefs.GetString(AiLevelSettings.PrefKey) == level.ToString(),
                    $"{level} is kept, by name ('{PlayerPrefs.GetString(AiLevelSettings.PrefKey)}' read as {AiLevelSettings.Level})");
            }
            PlayerPrefs.SetString(AiLevelSettings.PrefKey, "Impossible");
            checks.That(AiLevelSettings.Level == AiLevel.Medium, $"a level this version does not know plays Medium ({AiLevelSettings.Level})");
        }
        finally
        {
            if (had) PlayerPrefs.SetString(AiLevelSettings.PrefKey, was);
            else PlayerPrefs.DeleteKey(AiLevelSettings.PrefKey);
            PlayerPrefs.Save();
        }
        return checks.Report(Title, $"\nEasy {levels[0]}, Medium {levels[1]}, Hard {levels[2]} (Communication/Aggression/Driving)");
    }
}
