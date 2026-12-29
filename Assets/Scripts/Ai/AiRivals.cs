using System.Collections.Generic;
using UnityEngine;

// The opponents, as an AI robot's prices see them (slice 5c of Docs/Autonomous-Opponents.md): how much less a piece or
// a Toggle counts because one of them will probably be there first.
//   - A PIECE: an opponent with room for it is nearer to it than this robot, and on its way past it (Closing).
//   - A TOGGLE: an opponent is at it, nearer than this robot.
// It is only ever a guess from where they are and how they move, the player's robot and an AI's alike. So the thing
// counts for less and is never ruled out: a wrong guess costs little.
// A robot standing still is after nothing. One at a Toggle stands still between strikes, so there it is one that has
// moved in the last MovedWithin seconds.
public sealed class AiRivals
{
    // One opponent, read this step.
    public struct Rival
    {
        public Vector2 At, Velocity;
        public bool Room;           // it can take another piece
        public float StillFor;      // seconds since it last moved
    }

    public const int CarriesAtMost = 2;         // pieces: every robot's intakes hand on two at the most
    public const float MovingAbove = 1f;        // units/s: AiBlockTask's own line between moving and standing
    public const float PassesWithin = 2.5f;     // units its line may miss a piece by: half a robot, and a bit to steer
    public const float ToggleWithin = 7f;       // units from its middle to the Toggle's: v3 strikes from 5.5 out, and backs off to there
    public const float MovedWithin = 3f;        // seconds: a strike's settling (2) and a turn
    public const float MostLess = 0.9f;         // never all of it: a discount, not a ban

    // Will `r`, going as it is now, pass over `spot`, and get there before a robot at `me`?
    public static bool Closing(Rival r, Vector2 spot, Vector2 me)
    {
        if (!r.Room || r.Velocity.magnitude < MovingAbove) return false;
        Vector2 to = spot - r.At, way = r.Velocity.normalized;
        if (to.sqrMagnitude >= (spot - me).sqrMagnitude) return false;
        float ahead = Vector2.Dot(to, way);
        return ahead > 0f && (to - way * ahead).magnitude <= PassesWithin;
    }

    // Is `r` busy at the Toggle whose middle is `spot`, and nearer to it than a robot at `me`?
    public static bool AtToggle(Rival r, Vector2 spot, Vector2 me)
    {
        float d = (spot - r.At).magnitude;
        return r.StillFor <= MovedWithin && d <= ToggleWithin && d < (spot - me).magnitude;
    }

    // The part of a thing's points taken off, 0 to MostLess.
    public static float Less(bool contested, float less) => contested ? Mathf.Clamp(less, 0f, MostLess) : 0f;

    // --- Reading them ---------------------------------------------------------------------------

    private const float FindEvery = 1f;     // seconds between looks for a robot that has come or gone

    private sealed class Seen
    {
        public AiRobotBody Body;
        public IntakePull[] Intakes;
        public ClawGrab[] Claws;
        public float MovedAt = float.NegativeInfinity;
    }
    private readonly List<Seen> seen = new List<Seen>();
    private float foundAt = float.NegativeInfinity;
    private Alliance us;

    public void Begin(Alliance alliance)
    {
        us = alliance;
        seen.Clear();
        foundAt = float.NegativeInfinity;
    }

    // Every physics step: who has moved.
    public void Look()
    {
        if (Time.time - foundAt >= FindEvery) Find();
        foreach (Seen s in seen)
            if (s.Body.There && s.Body.Velocity.magnitude >= MovingAbove) s.MovedAt = Time.time;
    }

    private void Find()
    {
        foundAt = Time.time;
        seen.RemoveAll(s => !s.Body.There);
        foreach (RobotAlliance robot in Object.FindObjectsByType<RobotAlliance>(FindObjectsSortMode.None))
        {
            if (robot.Alliance == Alliance.None || robot.Alliance == us || seen.Exists(s => s.Body.Robot == robot)) continue;
            AiRobotBody body = AiRobotBody.Of(robot);
            if (body != null)
                seen.Add(new Seen { Body = body, Intakes = robot.GetComponentsInChildren<IntakePull>(true), Claws = robot.GetComponentsInChildren<ClawGrab>(true) });
        }
    }

    // Is an opponent about to take a piece at `spot`, before a robot at `me`?
    public bool AfterPiece(Vector2 spot, Vector2 me)
    {
        foreach (Seen s in seen) if (s.Body.There && Closing(Read(s), spot, me)) return true;
        return false;
    }

    // Is an opponent at the Toggle at `spot`, and nearer than a robot at `me`?
    public bool OnToggle(Vector2 spot, Vector2 me)
    {
        foreach (Seen s in seen) if (s.Body.There && AtToggle(Read(s), spot, me)) return true;
        return false;
    }

    private static Rival Read(Seen s)
    {
        int carries = 0;
        foreach (IntakePull i in s.Intakes) if (i != null) carries += i.HeldCount;
        foreach (ClawGrab c in s.Claws) if (c != null) carries += c.HeldCount;
        return new Rival { At = s.Body.Middle, Velocity = s.Body.Velocity, Room = carries < CarriesAtMost, StillFor = Time.time - s.MovedAt };
    }
}
