#if UNITY_EDITOR
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

// Writes down what the AI teammate makes of the player at each look (slice 6b of Docs/Autonomous-Opponents.md), beside
// what the player did, so a real drive can be held against the guesses. In the editor only.
//   - Logs/AiPlayerGuess.txt, added to each Play. A headless run writes Logs/AiPlayerGuess-batch.txt, afresh each time.
//   - A line a look: the time, where the player is and what it holds, the three likeliest things with their chances (SURE
//     when one is, LIKELY when one leads: both are left to the player), and what the teammate is doing.
//   - A line when a goal's pieces or a Toggle's colour change: that is where the player, or another, really went.
public static class AiGuessLog
{
    private static StreamWriter file;
    private static string field = "";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Close()
    {
        file?.Dispose();
        file = null;
        field = "";
    }

    public static void Write(AiPlayerGuess guess, FieldLayout layout, AiChooser mate)
    {
        if (file == null)
        {
            Directory.CreateDirectory("Logs");
            bool batch = Application.isBatchMode;
            file = new StreamWriter(batch ? "Logs/AiPlayerGuess-batch.txt" : "Logs/AiPlayerGuess.txt", !batch) { AutoFlush = true };
            file.WriteLine($"=== {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}, the player in {guess.Robot.name}");
        }
        string now = Field(layout);
        if (now != field) file.WriteLine($"{Time.time:F1} field: {now}");
        field = now;

        var top = Enumerable.Range(0, guess.Chances.Count).Where(i => guess.Chances[i] > 0f).OrderByDescending(i => guess.Chances[i]).Take(3);
        AiAssignment.Job job = mate.Job;
        string on = string.Join(" ", new[] { job.Goal, job.Piece, job.Also, job.Toggle, job.Loader, job.Opponent }.OfType<Object>().Where(o => o != null).Select(o => o.name));
        file.WriteLine($"{Time.time:F1} at {guess.At.x:F1}, {guess.At.y:F1} holding [{string.Join(" ", guess.Holds.Where(p => p != null).Select(p => p.name))}]: " +
                       $"{(guess.Job.Any ? "SURE " : guess.Likely.Any ? "LIKELY " : "")}{string.Join(", ", top.Select(i => $"{AiPlayerGuess.NameOf(guess.Things[i])} {guess.Chances[i]:F2}"))}" +
                       $"{(guess.Toggle.Any ? " AT the Toggle" : "")} | teammate {mate.DoingName} [{on}]");
    }

    private static string Field(FieldLayout layout)
    {
        var said = new StringBuilder();
        foreach (FieldLayout.Quadrant q in layout.Quadrants)
        {
            if (q.Toggle != null) said.Append($"{q.Name} Toggle {q.ToggleColour}; ");
            foreach (GoalStack g in q.Goals) Say(g);
        }
        Say(layout.MidfieldGoal);
        return said.ToString();

        void Say(GoalStack goal)
        {
            if (goal == null) return;
            goal.SeatedPieces(seated);
            if (seated.Count > 0) said.Append($"{goal.name} [{string.Join(" ", seated.Select(p => p.name))}]; ");
        }
    }
    private static readonly System.Collections.Generic.List<Rigidbody> seated = new System.Collections.Generic.List<Rigidbody>();
}
#endif
