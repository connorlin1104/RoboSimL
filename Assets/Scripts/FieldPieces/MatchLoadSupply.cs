using UnityEngine;

// How many match loads each alliance has left (Connor 12-26): 10 pins and 10 cups per alliance in a timed match,
// 7 and 7 in Skills, and no limit in free driving (Match Timer off). A stack takes one of each, a pin or a cup alone
// one (MatchLoadKind.HasPin, HasCup).
//
// SKILLS has one pool (Shared): one robot plays both alliances' halves, so its 7 pins and 7 cups come out of any
// loader, red or blue. Two pools of 7 would give it 14 of each.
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
    public const int SkillsPins = 7, SkillsCups = 7;   // the one pool's, in Skills

    public int StartPins { get; }
    public int StartCups { get; }
    // One pool for every loader (Skills), not one per alliance.
    public bool Shared { get; }

    private int redPins, redCups, bluePins, blueCups;   // shared: the pool is red's

    public MatchLoadSupply(int pins, int cups, bool shared = false)
    {
        StartPins = redPins = bluePins = Mathf.Max(0, pins);
        StartCups = redCups = blueCups = Mathf.Max(0, cups);
        Shared = shared;
    }

    // A timed match's: 10 + 10 for each alliance.
    public static MatchLoadSupply ForMatch() => new MatchLoadSupply(MatchPins, MatchCups);
    // Skills': one pool of 7 + 7.
    public static MatchLoadSupply ForSkills() => new MatchLoadSupply(SkillsPins, SkillsCups, shared: true);

    // The field's: the running match's, or null with no match on (free driving: no limit).
    public static MatchLoadSupply Current => MatchClock.Current != null ? MatchClock.Current.Supply : null;

    // Whether `alliance`'s loader may feed a `kind` load now: always with no match on.
    public static bool Allows(Alliance alliance, MatchLoadKind kind) => Current == null || Current.Has(alliance, kind);

    // Pins and cups `alliance` has left. A loader of no alliance has no supply of its own, so no limit.
    public int PinsLeft(Alliance alliance) =>
        alliance == Alliance.None ? int.MaxValue : Pool(alliance) == Alliance.Red ? redPins : bluePins;
    public int CupsLeft(Alliance alliance) =>
        alliance == Alliance.None ? int.MaxValue : Pool(alliance) == Alliance.Red ? redCups : blueCups;

    // A pin left if the load has a pin, and a cup left if it has a cup.
    public bool Has(Alliance alliance, MatchLoadKind kind) =>
        (!kind.HasPin || PinsLeft(alliance) > 0) && (!kind.HasCup || CupsLeft(alliance) > 0);

    // Takes a `kind` load out of `alliance`'s supply. False, and nothing taken, when it has not got one.
    public bool Take(Alliance alliance, MatchLoadKind kind)
    {
        if (!Has(alliance, kind)) return false;
        int pin = kind.HasPin ? 1 : 0, cup = kind.HasCup ? 1 : 0;
        if (alliance == Alliance.None) return true;
        if (Pool(alliance) == Alliance.Red) { redPins -= pin; redCups -= cup; }
        else { bluePins -= pin; blueCups -= cup; }
        return true;
    }

    // Whose pool `alliance`'s loader takes from: its own, or the one pool.
    private Alliance Pool(Alliance alliance) => Shared ? Alliance.Red : alliance;

    public override string ToString() => Shared
        ? $"{redPins} pins, {redCups} cups for every loader (of {StartPins} and {StartCups})"
        : $"red {redPins} pins, {redCups} cups; blue {bluePins} pins, {blueCups} cups (of {StartPins} and {StartCups})";
}
