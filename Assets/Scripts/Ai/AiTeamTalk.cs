using System.Collections.Generic;
using UnityEngine;
using Job = AiAssignment.Job;

// What one AI robot has heard of the job its teammate is on (slice 5d of Docs/Autonomous-Opponents.md): always a job
// it really had, but told late, and some never told. No scene; the caller says what time it is.
//   - The Communication level, 0 to 1, sets both. Late by LateBy (1: at once; lower: up to LatestNews seconds), and
//     each new job missed with MissChance (1: never; 0: always).
//   - A job missed is not known at all: it believes its teammate is on nothing.
//   - One draw for each new job. A job that only uses less than before (a piece now in its intake) is the same job,
//     told or missed as it was. A job ending is always heard, late like the rest.
//   - The same seed and the same jobs give the same words.
public class AiTeamTalk
{
    public const float LatestNews = 4f;     // seconds late as the level nears 0. A guess: a trip takes 10 to 20

    public static float LateBy(float level) => LatestNews * (1f - Mathf.Clamp01(level));
    public static float MissChance(float level) => 1f - Mathf.Clamp01(level);

    private struct Word { public float At; public Job Job; public bool Missed; }
    private readonly Queue<Word> onTheWay = new Queue<Word>();
    private System.Random rng = new System.Random(0);
    private Job said, drawnFor;     // the job it is really on; and the last new one, told or missed
    private bool missing;           // that one was missed
    private Word heard;

    // What it believes its teammate is on: empty for nothing, or for a job it never heard of.
    public Job Heard => heard.Missed ? default : heard.Job;
    // Whether that is the job its teammate is really on (`job`), nothing newer on the way and nothing missed.
    public bool Knows(Job job) => !heard.Missed && heard.Job.Same(job);
    // New jobs its teammate has started on, and how many of them it missed.
    public int NewJobs { get; private set; }
    public int Misses { get; private set; }

    public void Begin(int seed)
    {
        rng = new System.Random(seed);
        onTheWay.Clear();
        said = drawnFor = default;
        heard = default;
        missing = false;
        NewJobs = Misses = 0;
    }

    // Every physics step: the job its teammate is really on.
    public void Listen(Job job, float now, float level)
    {
        if (!job.Same(said))
        {
            said = job;
            if (!job.Within(drawnFor))
            {
                drawnFor = job;
                missing = rng.NextDouble() < MissChance(level);
                NewJobs++;
                if (missing) Misses++;
            }
            onTheWay.Enqueue(new Word { At = now, Job = job, Missed = missing && job.Any });
        }
        while (onTheWay.Count > 0 && now - onTheWay.Peek().At >= LateBy(level)) heard = onTheWay.Dequeue();
    }
}
