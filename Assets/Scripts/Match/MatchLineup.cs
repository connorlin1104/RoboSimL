using System;
using System.Collections.Generic;
using UnityEngine;
using Scene = UnityEngine.SceneManagement.Scene;
using SceneManager = UnityEngine.SceneManagement.SceneManager;

// Who is on the field in a Match, and where each AI robot starts (slice 4 of Docs/Autonomous-Opponents.md).
//
// The player's RobotSpawner calls Begin as the field wakes. In a Match this makes one AiRobotSpawner for each AI
// robot the player chose (MatchRobotsSettings: Alone, 1v1, 2v2), each playing a whole match, with Match Timer on or
// off (Connor 12-27). In Skills it makes none ("one robot").
//
// The AI robots are made here, at runtime, never saved in the field scene: a scene saved with a spawner in it would
// ship that robot. A field that already has a spawner (Tools > RoboSim > AI > Add Test AI Robot) gets no line-up, so
// the test menus put on the field exactly the robots they say.
//
// Blue plays at the level the player chose (AiLevelSettings: Easy, Medium, Hard); the red teammate always plays its
// best (Connor 12-30).
//
// WHERE THEY START (Plan), the same for the game and for the Editor's Add Test AI Robots (2v2), which calls it too:
//   - every robot touches a wall and stands whole in a quadrant of its own (Connor 12-31). A quadrant is a triangle
//     between the field's two diagonals, the white lines, with one wall each: red's two have the player's wall and the
//     one on the driver's right, blue's two the walls opposite;
//   - all face the way the player's robot is told to (RobotSpawner.SpawnEuler), blue the opposite way;
//   - the teammate against the wall to the driver's RIGHT, standing behind the player's own wall looking in, and
//     TeammateOut toward the player's wall from the field's middle: between the cups by the Toggle and the Load Zone;
//   - the two blue robots in the player's and the teammate's spots turned half a turn about the middle of the field;
//   - a spot something solid stands on, in a Load Zone, or too near a robot already placed moves to the nearest
//     clear one (ClearSpot).
// All three spots are worked out whatever was chosen, so a 1v1's opponent stands where the 2v2's first one does.
//
// In Start, not Awake: the search asks PhysX what stands where, and by Start every collider in the scene is in the
// physics world, while nothing has moved yet.
public sealed class MatchLineup : MonoBehaviour
{
    // The robot the AI drives, by its id in the catalog: 654V v3 (AiRobotSpawner's prefab tooltip says why).
    public const string AiRobotId = "ryan-cascaderobot";

    public const string TeammateName = "AI Robot Spawner (Red Teammate)";
    public const string BlueOneName = "AI Robot Spawner (Blue 1)";
    public const string BlueTwoName = "AI Robot Spawner (Blue 2)";

    // How far apart, in units, two robots' placed footprints must be at the start (their boxes, edge to edge).
    public const float RobotGap = 1f;
    // How far from the middle of its wall, toward the player's, the teammate starts, in units (the field is 35.7
    // across). On the main field 10.2 to 11.5 is clear of the cups on one side and the white line on the other.
    private const float TeammateOut = 11f;
    // An alliance's two robots start at least this far apart, middle to middle, in units: a clear spot nearer
    // its partner is passed over (the main field's first clear spot was 5 from the player, 12-13).
    public const float PartnerApart = 8f;
    // The search for a clear spot: a grid this fine, out to this far from the spot asked for.
    private const float SearchStep = 0.5f;
    public const float SearchReach = 12f;   // the main field's red wall is crowded near the West goal (12-13)
    // How far above the robot's lowest point the "is this spot clear" box starts. A robot is dropped from just above
    // the floor, and the field's tape and tile seams live in that sliver; pieces, goals and walls are far taller.
    private const float FloorSkim = 0.1f;

    // One AI robot's place in the line-up.
    public struct Spot
    {
        public string Name;
        public Alliance Alliance;
        public Vector3 At;
        public Vector3 Euler;
        public Bounds Stands;       // the footprint it stands in there
        public string Problem;      // why it has no clear spot, or null
    }

    // The spawners it made, in the line-up's order. Empty when it made none; Why then says why.
    public IReadOnlyList<AiRobotSpawner> Spawners => spawners;
    public string Why { get; private set; } = "not started yet";

    private readonly List<AiRobotSpawner> spawners = new List<AiRobotSpawner>();
    private RobotSpawner player;
    private RobotModelCatalog catalog;

    // The player's RobotSpawner's call, as its field wakes.
    public static void Begin(RobotSpawner player, RobotModelCatalog catalog)
    {
        if (GameModeSettings.Skills) return;
        var host = new GameObject("Match Line-up");
        SceneManager.MoveGameObjectToScene(host, player.gameObject.scene);
        MatchLineup lineup = host.AddComponent<MatchLineup>();
        lineup.player = player;
        lineup.catalog = catalog;
    }

    void Start()
    {
        MatchRobots robots = MatchRobotsSettings.Robots;
        PerfLog.Report(PerfLog.MatchRobots, robots.ToString());
        Why = Make(robots);
        if (Why != null) Debug.Log($"MatchLineup: no AI robots: {Why}.", this);
    }

    // Makes the spawners for `robots`. Null when it did, else why there are none.
    private string Make(MatchRobots robots)
    {
        if (robots == MatchRobots.Alone) return "the player plays alone (Settings)";
        if (FindAnyObjectByType<AiRobotSpawner>() != null) return "the field already has a test AI robot's spawner";
        GameObject prefab = AiPrefab(catalog);
        if (prefab == null) return $"the catalog has no built-in robot '{AiRobotId}'";
        if (!TryGetFieldCentre(gameObject.scene, out Vector3 centre)) return "the field has no walls to find its middle by";
        foreach (Spot spot in Plan(prefab, player, centre))
        {
            if (!Plays(robots, spot.Name)) continue;
            if (spot.Problem != null) Debug.LogWarning($"MatchLineup: {spot.Name} has no clear spot: {spot.Problem}.", this);
            AiDifficulty? plays = spot.Alliance == Alliance.Blue ? AiDifficulty.Of(AiLevelSettings.Level) : (AiDifficulty?)null;
            spawners.Add(AiRobotSpawner.Make(prefab, AiEntry(catalog).aiBody, spot, gameObject.scene, plays));
        }
        return null;
    }

    // Whether the robot named `name` is on the field with `robots` chosen: in a 1v1, only blue's first.
    public static bool Plays(MatchRobots robots, string name) =>
        robots == MatchRobots.TwoVsTwo || (robots == MatchRobots.OneVsOne && name == BlueOneName);

    // The robot the AI drives, compiled into the app, or null.
    public static GameObject AiPrefab(RobotModelCatalog catalog) => AiEntry(catalog)?.prefab;

    // Its catalog entry, which also names the light body it wears (aiBody), or null.
    public static RobotModelCatalog.Entry AiEntry(RobotModelCatalog catalog)
    {
        if (catalog == null) return null;
        foreach (RobotModelCatalog.Entry entry in catalog.models)
            if (entry != null && entry.id == AiRobotId) return entry;
        return null;
    }

    // --- Where they start -----------------------------------------------------------------------

    // The three AI robots' spots on the loaded field: the teammate, then the blue two. The player's robot is counted
    // as `prefab` standing at its spawner's spot: its own model may not be on the field yet (a downloaded one).
    public static List<Spot> Plan(GameObject prefab, RobotSpawner player, Vector3 centre)
    {
        Vector3 p = player.SpawnPosition, facing = player.SpawnEuler;
        Vector3 away = facing + new Vector3(0f, 180f, 0f);
        Vector3 off = p - centre;
        bool byAnXWall = Mathf.Abs(off.x) >= Mathf.Abs(off.z);
        // Looking in from the player's wall, and the driver's right along it (+Z on red's +X wall).
        Vector3 inward = byAnXWall ? new Vector3(-Mathf.Sign(off.x), 0f, 0f) : new Vector3(0f, 0f, -Mathf.Sign(off.z));
        Vector3 right = Vector3.Cross(Vector3.up, inward);
        Physics.SyncTransforms();   // the tapes' bounds are only as fresh as the last sync
        var areas = new List<AiLoadZones.Area>();
        AiLoadZones.Read(areas);
        var zones = new List<Rect>();
        foreach (AiLoadZones.Area area in areas) zones.Add(area.Zone);
        Vector3 Turned(Vector3 v) => new Vector3(2f * centre.x - v.x, v.y, 2f * centre.z - v.z);

        var taken = new List<Bounds> { Placed(SizeOf(prefab, facing), p, player) };
        var spots = new List<Spot>();
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ)) return spots;
        float reach = 0.5f * Mathf.Max(maxX - minX, maxZ - minZ);
        // `wall`: out from the middle of the field to the wall the robot is to stand against, in that wall's quadrant.
        void Add(string name, Alliance alliance, Vector3 ask, Vector3 euler, Vector3? partner, Vector3 wall)
        {
            Vector3 at = ClearSpot(SizeOf(prefab, euler), ask, player, taken, out Bounds stands, out string problem,
                partner, PartnerApart, zones, b => AtWall(b, wall, centre, minX, maxX, minZ, maxZ, player.WallClearance));
            taken.Add(stands);
            spots.Add(new Spot { Name = name, Alliance = alliance, At = at, Euler = euler, Stands = stands, Problem = problem });
        }
        Vector3 mate = centre - inward * TeammateOut + right * reach;   // on the wall: the field's rules pull it in to touch
        mate.y = p.y;
        Add(TeammateName, Alliance.Red, mate, facing, p, right);
        Add(BlueOneName, Alliance.Blue, Turned(p), away, null, inward);
        // Asked for where the teammate ended up, turned: two searches from mirrored spots can break ties differently.
        Add(BlueTwoName, Alliance.Blue, Turned(spots[0].At), away, spots[1].At, -right);
        return spots;
    }

    // Whether a robot standing in `b` touches the wall out along `wall` from the middle of the field, and is whole inside
    // that wall's quadrant: every corner of it further along `wall` than across it.
    private static bool AtWall(Bounds b, Vector3 wall, Vector3 centre, float minX, float maxX, float minZ, float maxZ, float clearance)
    {
        float gap = wall.x > 0.5f ? maxX - b.max.x : wall.x < -0.5f ? b.min.x - minX : wall.z > 0f ? maxZ - b.max.z : b.min.z - minZ;
        if (gap > clearance + 0.01f) return false;
        Vector3 off = b.center - centre;
        bool alongX = Mathf.Abs(wall.x) > 0.5f;
        float nearest = Vector3.Dot(off, wall) - (alongX ? b.extents.x : b.extents.z);
        float across = Mathf.Abs(alongX ? off.z : off.x) + (alongX ? b.extents.z : b.extents.x);
        return nearest > across;
    }

    // The clear spot nearest `at` for a robot `size` big: nothing solid inside where it would stand (BlockersIn), at
    // least RobotGap from every footprint in `taken`, at least `atLeast` from `keepFrom` (middle to middle) when there
    // is one, no part in any of `keepOut` (world x, z), and `allowed` when given. A SearchStep grid out to SearchReach, nearest
    // first. `stands` is where it would stand there. `at` itself when nothing is clear, `problem` saying why.
    public static Vector3 ClearSpot(Vector3 size, Vector3 at, RobotSpawner fieldRules, List<Bounds> taken, out Bounds stands,
        out string problem, Vector3? keepFrom = null, float atLeast = 0f, IReadOnlyList<Rect> keepOut = null,
        Func<Bounds, bool> allowed = null)
    {
        problem = null;
        foreach (Vector3 shift in Tries())
        {
            Vector3 spot = at + shift;
            if (keepFrom.HasValue && new Vector2(spot.x - keepFrom.Value.x, spot.z - keepFrom.Value.z).magnitude < atLeast) continue;
            Bounds moved = Placed(size, spot, fieldRules);
            if (allowed != null && !allowed(moved)) continue;
            if (!Apart(moved, taken) || InAZone(moved, keepOut) || BlockersIn(moved).Count > 0) continue;
            stands = moved;
            return spot;
        }
        stands = Placed(size, at, fieldRules);
        List<string> blockers = BlockersIn(stands);
        problem = blockers.Count > 0 ? "it would spawn inside " + string.Join(", ", blockers)
            : "it would spawn too near another robot or its partner, in a Load Zone, or off its wall or out of its quadrant";
        return at;
    }

    // The search's shifts, nearest first, ties by x then z.
    private static List<Vector3> Tries()
    {
        int steps = Mathf.RoundToInt(SearchReach / SearchStep);
        var tries = new List<Vector3>();
        for (int i = -steps; i <= steps; i++)
            for (int j = -steps; j <= steps; j++)
                tries.Add(new Vector3(i * SearchStep, 0f, j * SearchStep));
        tries.Sort((a, b) =>
        {
            int c = a.sqrMagnitude.CompareTo(b.sqrMagnitude);
            if (c == 0) c = a.x.CompareTo(b.x);
            return c != 0 ? c : a.z.CompareTo(b.z);
        });
        return tries;
    }

    // Where a robot `size` big told to spawn at `at` stands, by the field's own rules (centred on the spot, dropped to
    // the floor, pulled in clear of the walls).
    public static Bounds Placed(Vector3 size, Vector3 at, RobotSpawner fieldRules)
    {
        var box = new Bounds(at, size);
        box.center += fieldRules.PlacementMove(box, at);
        return box;
    }

    // How big a robot is, heading `euler`: the world box round its solid colliders. Read off the prefab itself, with
    // no copy made: a copy that wakes at runtime would be a robot on the field for a moment. A mesh collider counts as
    // its own box, turned, so this can come out a little bigger than the robot, never smaller.
    public static Vector3 SizeOf(GameObject prefab, Vector3 euler)
    {
        Matrix4x4 turned = Matrix4x4.Rotate(RobotSpawner.SpawnRotation(euler, prefab)) * prefab.transform.worldToLocalMatrix;
        var box = new Bounds();
        bool any = false;
        foreach (Collider c in prefab.GetComponentsInChildren<Collider>(true))
        {
            if (c.isTrigger || !c.enabled || !IsOn(c.transform) || !AiDriver.TryGetLocalBounds(c, out Bounds local)) continue;
            Matrix4x4 place = turned * c.transform.localToWorldMatrix;
            if (c is SphereCollider sphere)
            {
                // A ball is as big whichever way it is turned.
                Vector3 s = c.transform.lossyScale;
                float across = 2f * sphere.radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
                Grow(new Bounds(place.MultiplyPoint3x4(sphere.center), Vector3.one * across));
                continue;
            }
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? local.min.x : local.max.x, (i & 2) == 0 ? local.min.y : local.max.y,
                    (i & 4) == 0 ? local.min.z : local.max.z);
                Grow(new Bounds(place.MultiplyPoint3x4(corner), Vector3.zero));
            }
        }
        return any ? box.size : Vector3.zero;

        void Grow(Bounds b)
        {
            if (any) box.Encapsulate(b);
            else box = b;
            any = true;
        }

        // A prefab is in no scene, so nothing on it is activeInHierarchy: every parent's own switch, up to the root.
        bool IsOn(Transform t)
        {
            for (; t != null && t != prefab.transform; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }
    }

    private static bool Apart(Bounds box, List<Bounds> taken)
    {
        foreach (Bounds t in taken)
            if (Apart(t, box) < RobotGap) return false;
        return true;
    }

    // Edge to edge, in the floor plane: 0 when the boxes touch or overlap.
    public static float Apart(Bounds a, Bounds b)
    {
        float dx = Mathf.Max(0f, Mathf.Abs(a.center.x - b.center.x) - a.extents.x - b.extents.x);
        float dz = Mathf.Max(0f, Mathf.Abs(a.center.z - b.center.z) - a.extents.z - b.extents.z);
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    // Whether any part of a footprint is in any of `zones` (world x, z; null: none).
    private static bool InAZone(Bounds footprint, IReadOnlyList<Rect> zones)
    {
        if (zones == null || footprint.size == Vector3.zero) return false;
        Rect flat = Rect.MinMaxRect(footprint.min.x, footprint.min.z, footprint.max.x, footprint.max.z);
        foreach (Rect zone in zones)
            if (zone.Overlaps(flat)) return true;
        return false;
    }

    // Everything solid a robot standing in `footprint` would start inside, by name, in order.
    //
    // The box asked is axis-aligned, so it errs towards reporting a near miss: the right way round for a robot that
    // would otherwise be launched by whatever it spawned inside.
    public static List<string> BlockersIn(Bounds footprint)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (footprint.size == Vector3.zero) return new List<string>();
        footprint.min = new Vector3(footprint.min.x, footprint.min.y + FloorSkim, footprint.min.z);
        foreach (Collider hit in Physics.OverlapBox(footprint.center, footprint.extents, Quaternion.identity,
                     ~0, QueryTriggerInteraction.Ignore))
        {
            Transform t = hit.transform;
            names.Add(t.parent != null ? $"{t.parent.name}/{t.name}" : t.name);
        }
        return new List<string>(names);
    }

    // The middle of the field: the mean of the perimeter wall boxes, the same walls RobotSpawner clamps a footprint
    // inside. From the transforms rather than Collider.bounds, which in edit mode is only as fresh as the last
    // Physics.SyncTransforms.
    public static bool TryGetFieldCentre(Scene scene, out Vector3 centre)
    {
        centre = Vector3.zero;
        foreach (GameObject root in scene.GetRootGameObjects())
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name != "WallColliders" || t.parent == null || t.parent.name != "Perimeter") continue;
                BoxCollider[] walls = t.GetComponentsInChildren<BoxCollider>();
                if (walls.Length == 0) return false;
                foreach (BoxCollider wall in walls) centre += wall.transform.TransformPoint(wall.center);
                centre /= walls.Length;
                return true;
            }
        return false;
    }
}
