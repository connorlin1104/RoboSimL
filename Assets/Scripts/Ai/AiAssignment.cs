using System.Collections.Generic;

// Shares the jobs out between the two robots of an alliance, so they never do the same one.
//
// Slice 5 of Docs/Autonomous-Opponents.md. Pure arithmetic, no scene, like AiGoalChoice.
//   - A JOB is what one trip uses up: a goal, the pieces it fetches, a Toggle, a loader, an opponent to
//     block. Two jobs CLASH when they share any of these.
//   - A WAY is a job a robot could do and what it is worth, in points a second. Each task lists several
//     (AiChooser.ITask.Ways), so there is a next best when the partner has the best.
//   - THE BEST PAIR is one way each that do not clash, worth the most between them. Doing nothing is a
//     way worth 0. With two robots this is what the Hungarian method would give.
//   - A robot HOLDING a piece comes before one that is not: its intake is full until it scores, while the
//     other can still go for something else. It picks first and the other takes the best of what is left.
public static class AiAssignment
{
    public struct Job
    {
        // Compared by reference; null: it uses none. `Also`: the second piece of a field stack taken whole.
        public object Goal, Piece, Also, Toggle, Loader, Opponent;

        public bool Any => Goal != null || Piece != null || Also != null || Toggle != null || Loader != null || Opponent != null;

        public bool Uses(object thing) => thing != null && (ReferenceEquals(thing, Goal) || ReferenceEquals(thing, Piece) || ReferenceEquals(thing, Also) ||
                                          ReferenceEquals(thing, Toggle) || ReferenceEquals(thing, Loader) || ReferenceEquals(thing, Opponent));

        public bool Clashes(Job other) => Uses(other.Goal) || Uses(other.Piece) || Uses(other.Also) ||
                                          Uses(other.Toggle) || Uses(other.Loader) || Uses(other.Opponent);

        // Uses nothing that `other` does not (an empty job uses nothing).
        public bool Within(Job other) => In(Goal, other) && In(Piece, other) && In(Also, other) && In(Toggle, other) && In(Loader, other) && In(Opponent, other);
        public bool Same(Job other) => Within(other) && other.Within(this);
        private static bool In(object thing, Job other) => thing == null || other.Uses(thing);
    }

    public struct Way
    {
        public Job Job;
        public float Worth;     // points a second, any bonus for carrying on already in it
        public int Task;        // an index into AiChooser.TaskNames
        public bool CarryOn;    // the job it is doing now
    }

    // One robot's side of the pair.
    public struct Side
    {
        public IReadOnlyList<Way> Ways;
        public bool Holding;    // a piece in its intakes
        public bool Fixed;      // it cannot stop what it is doing: the way marked CarryOn, whatever it is worth
    }

    // One robot's ways, into `into`: `ways[task]` is what each task listed, `best[task]` the task's best offer.
    // The job it is doing (`doing`, its live `job`) is one way worth that task's best offer, `keepBonus` more:
    // what the chooser counts it as. A task running with no job on counts all its ways that much more.
    // `stuckWithIt`: it cannot be stopped, so carrying on is there even if the task offers nothing now.
    public static void List(IReadOnlyList<AiChooser.Offer>[] ways, IReadOnlyList<AiChooser.Offer> best, int doing, Job job, bool stuckWithIt,
                            float keepBonus, List<Way> into)
    {
        into.Clear();
        float more = 1f + (keepBonus > 0f ? keepBonus : 0f);
        bool carrying = doing >= 0 && job.Any;
        if (carrying && (stuckWithIt || best[doing].Any))
            into.Add(new Way { Job = job, Worth = best[doing].Any ? best[doing].Rate * more : 0f, Task = doing, CarryOn = true });
        for (int t = 0; t < ways.Length; t++)
        {
            if (ways[t] == null) continue;
            foreach (AiChooser.Offer o in ways[t])
                if (o.Any) into.Add(new Way { Job = o.Job, Worth = o.Rate * (t == doing && !carrying ? more : 1f), Task = t });
        }
    }

    // The best pair: an index into each side's ways, -1 for nothing. On a tie, carrying on, then the first listed.
    public static void BestPair(Side mine, Side theirs, out int my, out int their)
    {
        my = their = -1;
        int myFixed = mine.Fixed ? CarryingOn(mine) : -1, theirFixed = theirs.Fixed ? CarryingOn(theirs) : -1;
        if (myFixed >= 0 && theirFixed >= 0) { my = myFixed; their = theirFixed; return; }
        if (myFixed >= 0) { my = myFixed; their = BestBeside(theirs, mine.Ways[my].Job); return; }
        if (theirFixed >= 0) { their = theirFixed; my = BestBeside(mine, theirs.Ways[their].Job); return; }
        if (mine.Holding != theirs.Holding)
        {
            if (mine.Holding) { my = BestBeside(mine, default); their = BestBeside(theirs, my >= 0 ? mine.Ways[my].Job : default); }
            else { their = BestBeside(theirs, default); my = BestBeside(mine, their >= 0 ? theirs.Ways[their].Job : default); }
            return;
        }

        float best = 0f;
        int kept = 0;
        for (int i = -1; i < mine.Ways.Count; i++)
        {
            Way a = i >= 0 ? mine.Ways[i] : default;
            for (int j = -1; j < theirs.Ways.Count; j++)
            {
                Way b = j >= 0 ? theirs.Ways[j] : default;
                float worth = a.Worth + b.Worth;
                int carry = (a.CarryOn ? 1 : 0) + (b.CarryOn ? 1 : 0);
                if (worth < best || (worth == best && carry <= kept)) continue;
                if (i >= 0 && j >= 0 && a.Job.Clashes(b.Job)) continue;
                best = worth;
                kept = carry;
                my = i;
                their = j;
            }
        }
    }

    private static int CarryingOn(Side side)
    {
        for (int i = 0; i < side.Ways.Count; i++) if (side.Ways[i].CarryOn) return i;
        return -1;
    }

    // A side's best way that does not clash with `taken`: -1 when none is worth anything.
    private static int BestBeside(Side side, Job taken)
    {
        int best = -1;
        for (int i = 0; i < side.Ways.Count; i++)
        {
            Way w = side.Ways[i];
            if (w.Worth <= 0f || w.Job.Clashes(taken)) continue;
            if (best < 0 || w.Worth > side.Ways[best].Worth || (w.Worth == side.Ways[best].Worth && w.CarryOn && !side.Ways[best].CarryOn)) best = i;
        }
        return best;
    }
}
