using System.Collections.Generic;
using UnityEngine;
using static MatchRules;

// The field's Load Zones, as every task reads them, and what the AI may do in them.
//
// A Load Zone is a loader's tape out to the walls it stands against (AiBlockTask.LoadZone has the sums).
// The rules (the public manual v1.1, SG13), and Connor's call for teammates:
//   - In the OTHER alliance's Load Zone a robot may only pass through, and may not take anything from their
//     loader (SG13b, d). So the AI never fetches a piece lying in one: that is what it looked like when it
//     went to the red loader for blue (Connor 12-24: "the opponent was trying to matchload from the red side
//     matchloads, thats shouldn't be the case").
//   - In its OWN alliance's Load Zone with another robot of its own alliance in it (the player matchloading,
//     most likely), it leaves that zone to that robot (Connor 12-24: "If it was my teammate, they shouldn't get
//     in my way and do something else"): no piece fetched from there, and not that loader.
public static class AiLoadZones
{
    public struct Area
    {
        public MatchLoaderController Loader;
        public Alliance Alliance;
        public Rect Zone;       // world x across, world z up
        public float Floor;     // the tape's lowest point: the floor
    }

    // How high above the floor a robot is looked for in a zone, in units: more than any lift reaches.
    public const float Height = 30f;

    // Every Load Zone on the field. Nothing when the field has no perimeter to measure from.
    public static void Read(List<Area> into)
    {
        into.Clear();
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return;
        foreach (MatchLoadTrigger tape in Object.FindObjectsByType<MatchLoadTrigger>(FindObjectsSortMode.None))
        {
            if (tape.Loader == null) continue;
            foreach (Collider c in tape.GetComponentsInChildren<Collider>())
                into.Add(new Area
                {
                    Loader = tape.Loader,
                    Alliance = tape.Loader.Alliance,
                    Zone = AiBlockTask.LoadZone(c.bounds, minX, maxX, minZ, maxZ),
                    Floor = c.bounds.min.y,
                });
        }
    }

    // The robots with any part in a zone, each once.
    public static void RobotsIn(Area area, List<RobotAlliance> into)
    {
        Vector3 centre = new Vector3(area.Zone.center.x, area.Floor + Height * 0.5f, area.Zone.center.y);
        Vector3 half = new Vector3(area.Zone.width * 0.5f, Height * 0.5f, area.Zone.height * 0.5f);
        RobotAlliance.InBox(centre, half, Quaternion.identity, into);
    }

    // The first robot other than `self` in a zone, playing for `alliance` (None: any alliance), or null.
    private static readonly List<RobotAlliance> Found = new List<RobotAlliance>();
    public static RobotAlliance OtherIn(Area area, RobotAlliance self, Alliance alliance)
    {
        RobotsIn(area, Found);
        foreach (RobotAlliance r in Found)
            if (r != null && r != self && (alliance == Alliance.None || r.Alliance == alliance)) return r;
        return null;
    }

    // For each zone, the robot of `us` other than `self` in it, or null: what MayFetchAt needs.
    public static void OursIn(IReadOnlyList<Area> zones, RobotAlliance self, Alliance us, List<RobotAlliance> into)
    {
        into.Clear();
        for (int i = 0; i < zones.Count; i++)
            into.Add(zones[i].Alliance == us ? OtherIn(zones[i], self, us) : null);
    }

    // Whether a robot of `us` may fetch a piece lying at `at` (world x, z): not in the other alliance's Load
    // Zone, nor in one of ours with another robot of ours in it (`oursIn`, per zone: that robot or null).
    // `why` says which, when it may not.
    public static bool MayFetchAt(Vector2 at, Alliance us, IReadOnlyList<Area> zones, IReadOnlyList<RobotAlliance> oursIn,
                                  out string why)
    {
        why = null;
        for (int i = 0; i < zones.Count; i++)
        {
            if (!zones[i].Zone.Contains(at)) continue;
            if (zones[i].Alliance != us)
            {
                why = $"it lies in {zones[i].Alliance}'s Load Zone (SG13)";
                return false;
            }
            if (i < oursIn.Count && oursIn[i] != null)
            {
                why = $"it lies in the Load Zone {oursIn[i].name} is in";
                return false;
            }
        }
        return true;
    }
}
