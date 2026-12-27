using UnityEngine;

// How many match loads each alliance has left (Connor 12-26): 10 pins and 10 cups per alliance in a timed match,
// 7 and 7 in Skills, and no limit in free driving (Match Timer off). A stack takes one of each, a pin or a cup alone
// one (MatchLoadKind.HasPin, HasCup).
//
// Preloads are extra and never counted. Only a load a loader FEEDS a robot takes from here (MatchLoaderController:
// the Match Load button, Automatic Matchloading, an AI robot's human player). MatchPreload spawns through the loader's
// Spawn, which takes nothing.
//
// Each alliance's loads are its own, whichever robot takes them: a loader's loads come out of its own alliance's
// supply, since it is that alliance's human player feeding it. So the player and a red teammate share red's.
//
// The field's supply is the match clock's (MatchClock.Supply), made full as each match starts. Reset reloads the
// field, so the next match starts full too. With no match on there is none: no limit.
public sealed class MatchLoadSupply
{
    public const int MatchPins = 10, MatchCups = 10;   // each alliance's, in a timed match

    public int StartPins { get; }
    public int StartCups { get; }

    private int redPins, redCups, bluePins, blueCups;

    public MatchLoadSupply(int pins, int cups)
    {
        StartPins = redPins = bluePins = Mathf.Max(0, pins);
        StartCups = redCups = blueCups = Mathf.Max(0, cups);
    }

    // The field's: the running match's, or null with no match on (free driving: no limit).
    public static MatchLoadSupply Current => MatchClock.Current != null ? MatchClock.Current.Supply : null;

    // Whether `alliance`'s loader may feed a `kind` load now: always with no match on.
    public static bool Allows(Alliance alliance, MatchLoadKind kind) => Current == null || Current.Has(alliance, kind);

    // Pins and cups `alliance` has left. A loader of no alliance has no supply of its own, so no limit.
    public int PinsLeft(Alliance alliance) =>
        alliance == Alliance.Red ? redPins : alliance == Alliance.Blue ? bluePins : int.MaxValue;
    public int CupsLeft(Alliance alliance) =>
        alliance == Alliance.Red ? redCups : alliance == Alliance.Blue ? blueCups : int.MaxValue;

    // A pin left if the load has a pin, and a cup left if it has a cup.
    public bool Has(Alliance alliance, MatchLoadKind kind) =>
        (!kind.HasPin || PinsLeft(alliance) > 0) && (!kind.HasCup || CupsLeft(alliance) > 0);

    // Takes a `kind` load out of `alliance`'s supply. False, and nothing taken, when it has not got one.
    public bool Take(Alliance alliance, MatchLoadKind kind)
    {
        if (!Has(alliance, kind)) return false;
        int pin = kind.HasPin ? 1 : 0, cup = kind.HasCup ? 1 : 0;
        if (alliance == Alliance.Red) { redPins -= pin; redCups -= cup; }
        else if (alliance == Alliance.Blue) { bluePins -= pin; blueCups -= cup; }
        return true;
    }

    public override string ToString() =>
        $"red {redPins} pins, {redCups} cups; blue {bluePins} pins, {blueCups} cups (of {StartPins} and {StartCups})";
}
