using System.Collections.Generic;
using UnityEngine;

// Whose turn it is to ask its tasks what they offer (AiChooser), when several AI robots are on the field.
//
// Slice 4c of Docs/Autonomous-Opponents.md. Asking a task reads the whole field, and the clock starts every
// chooser on the same step: measured 12-27 with three AI robots at 30 frames a second, one drawn frame held
// 9 askings and took 199 ms. So:
//   - ONE asking a drawn frame, between all the robots. Not one a physics step: at 30 frames a second a frame
//     holds 3 or 4 steps, and three robots taking a step each would still land in one frame.
//   - The robot waiting longest goes first. A robot that has had its turn goes to the back.
//   - A robot that stops wanting its turn (it began something it may not be stopped in, or it was switched off)
//     loses its place, so it holds nobody up.
//
// No Unity objects and no clock of its own, so a check can run it by hand.
public sealed class AiPriceTurn
{
    // The one every AI robot on the field shares.
    public static AiPriceTurn Shared { get; private set; } = new AiPriceTurn();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Fresh() => Shared = new AiPriceTurn();

    private sealed class Waiting
    {
        public object Who;
        public float AskedAt;   // the last step it asked in
    }

    private readonly List<Waiting> queue = new List<Waiting>();     // longest-waiting first
    private int takenIn = -1;   // the drawn frame the last turn was taken in

    // `who` wants to ask one task, in drawn frame `frame`, on the physics step at `now` (`step` long). True: it is
    // its turn, now taken. False: ask again next step.
    public bool Take(object who, int frame, float now, float step)
    {
        queue.RemoveAll(w => w.Who != who && now - w.AskedAt > step * 1.5f);
        Waiting mine = queue.Find(w => w.Who == who);
        if (mine == null) queue.Add(mine = new Waiting { Who = who });
        mine.AskedAt = now;
        if (frame == takenIn || queue[0] != mine) return false;
        takenIn = frame;
        queue.RemoveAt(0);
        return true;
    }
}
