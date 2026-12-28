using System.Collections.Generic;
using UnityEngine;

// Where on the field a robot's centre may be, and the way from one such place to another.
//
// Layer 2 of Docs/Autonomous-Opponents.md. The field is cut into square cells on the floor. A cell
// is BLOCKED when a robot centred in it would be touching something it cannot push out of the way:
// a wall, a goal, a match loader. That is the obstacle grown by the robot's own half-width, so the
// search below can treat the robot as a point. Loose pieces do not block — a robot can shove a cup —
// but driving through one is how a robot ends up beached on it, so the cells around a piece carry a
// COST instead and a route goes round whenever round is not much further.
//
// BUILT AT RUNTIME, from whatever colliders the loaded scene has (FromScene), because the two field
// scenes are not the same field: LiteScene has three goals where SampleScene has nine. Nothing here
// knows what a goal is. The rule is only "solid, and not on a body that moves".
//
// ONE FIELD, SEVERAL ROBOTS (OfField, slice 4c): finding what is fixed asks PhysX about every cell (~20 ms), and
// is the same for every robot of a size. So it is done once a field and the robots share it, read only. The costs
// and the search's working arrays are each robot's own: a task keeps its grid and floods it again and again, and
// one robot's snags are nothing to another.
//
// The grid and the search are plain arrays with no Unity objects in them, so a validator can build
// one by hand (the constructor, SetSolid, Inflate) and ask it for a route with no scene at all.
//
// Points are (x, z) on the floor, as Vector2.
public sealed class AiNavGrid
{
    public readonly Vector2 Min;        // the corner of cell (0, 0)
    public readonly float CellSize;
    public readonly int Width;          // cells along X
    public readonly int Height;         // cells along Z

    private readonly bool[] solid;      // something fixed is IN this cell
    private readonly bool[] blocked;    // a robot centred here would touch something fixed
    private readonly bool shared;       // those two belong to other robots too: not to be changed
    private readonly float[] extra;     // cost multiplier added to the cell: 0 is open floor

    // The search's own working arrays, kept so that a route costs no garbage.
    private readonly float[] reached;   // cheapest known cost to each cell, this search
    private readonly int[] cameFrom;
    private readonly int[] seenIn;      // which search last touched the cell
    private readonly bool[] closed;
    private int search;
    private int[] heapCell = new int[256];
    private float[] heapKey = new float[256];
    private int heapCount;

    private const float Diagonal = 1.41421356f;

    public AiNavGrid(Vector2 min, Vector2 max, float cellSize) : this(min, Mathf.Max(cellSize, 0.05f),
        Mathf.Max(1, Mathf.CeilToInt((max.x - min.x) / Mathf.Max(cellSize, 0.05f))),
        Mathf.Max(1, Mathf.CeilToInt((max.y - min.y) / Mathf.Max(cellSize, 0.05f))), null) { }

    // A grid with `of`'s fixed obstacles, shared, and costs and searches of its own.
    private AiNavGrid(AiNavGrid of) : this(of.Min, of.CellSize, of.Width, of.Height, of) { }

    private AiNavGrid(Vector2 min, float cellSize, int width, int height, AiNavGrid of)
    {
        Min = min;
        CellSize = cellSize;
        Width = width;
        Height = height;
        int n = Width * Height;
        shared = of != null;
        solid = shared ? of.solid : new bool[n];
        blocked = shared ? of.blocked : new bool[n];
        extra = new float[n];
        reached = new float[n];
        cameFrom = new int[n];
        seenIn = new int[n];
        closed = new bool[n];
    }

    // --- Cells ---------------------------------------------------------------------------------

    public bool InGrid(int x, int z) => x >= 0 && z >= 0 && x < Width && z < Height;
    public Vector2 CellCentre(int x, int z) => new Vector2(Min.x + (x + 0.5f) * CellSize, Min.y + (z + 0.5f) * CellSize);
    private Vector2 CellCentre(int cell) => CellCentre(cell % Width, cell / Width);

    public void CellAt(Vector2 point, out int x, out int z)
    {
        x = Mathf.FloorToInt((point.x - Min.x) / CellSize);
        z = Mathf.FloorToInt((point.y - Min.y) / CellSize);
    }

    public bool IsSolid(int x, int z) => InGrid(x, z) && solid[z * Width + x];
    public void SetSolid(int x, int z, bool value)
    {
        NotShared();
        if (InGrid(x, z)) solid[z * Width + x] = value;
    }

    private void NotShared()
    {
        if (shared) throw new System.InvalidOperationException("AiNavGrid: this grid's fixed obstacles are shared with other robots.");
    }

    // Off the grid counts as blocked: the edge of the grid is the inside face of the field's walls.
    public bool IsBlocked(int x, int z) => !InGrid(x, z) || blocked[z * Width + x];

    public bool IsBlocked(Vector2 point)
    {
        CellAt(point, out int x, out int z);
        return IsBlocked(x, z);
    }

    public float ExtraCost(Vector2 point)
    {
        CellAt(point, out int x, out int z);
        return InGrid(x, z) ? extra[z * Width + x] : 0f;
    }

    // Grows every solid cell, and the edge of the grid, by `radius`: afterwards a cell is blocked
    // when a disc of that radius centred in it could reach something solid. Half a cell is added to
    // the reach of a solid cell, because the thing in it may be anywhere in it.
    //
    // So it errs wide: open floor starts between a quarter of a cell short of `radius` from a real
    // surface and a cell and a half beyond it. An exact answer per cell (ask PhysX whether anything
    // is within `radius` of its middle) was built and measured on 2026-11-24: it took the robot 0.3
    // units closer round the central goal and changed nothing else, so it was taken out again. What
    // matters — that the 5-unit gap between a goal and the wall stays open — holds without it, and
    // AiNavigationValidation checks that on the real fields.
    public void Inflate(float radius)
    {
        NotShared();
        float reach = Mathf.Max(radius, 0f) + CellSize * 0.5f;
        int span = Mathf.CeilToInt(reach / CellSize);
        for (int z = 0; z < Height; z++)
            for (int x = 0; x < Width; x++)
                blocked[z * Width + x] = NearEdge(x, z, radius);
        for (int z = 0; z < Height; z++)
            for (int x = 0; x < Width; x++)
            {
                if (!solid[z * Width + x]) continue;
                for (int dz = -span; dz <= span; dz++)
                    for (int dx = -span; dx <= span; dx++)
                    {
                        if (!InGrid(x + dx, z + dz)) continue;
                        if (new Vector2(dx, dz).magnitude * CellSize <= reach) blocked[(z + dz) * Width + x + dx] = true;
                    }
            }
    }

    // Within `radius` of the edge of the grid, which is the inside face of a wall.
    private bool NearEdge(int x, int z, float radius)
    {
        Vector2 c = CellCentre(x, z);
        return c.x - Min.x < radius || Min.x + Width * CellSize - c.x < radius ||
               c.y - Min.y < radius || Min.y + Height * CellSize - c.y < radius;
    }

    // --- Cost: the loose pieces ----------------------------------------------------------------

    public void ClearCost() => System.Array.Clear(extra, 0, extra.Length);

    // Every cell within `radius` of `centre` costs at least (1 + cost) times its length to cross.
    public void AddCost(Vector2 centre, float radius, float cost)
    {
        CellAt(centre, out int cx, out int cz);
        int span = Mathf.CeilToInt(radius / CellSize) + 1;
        for (int z = cz - span; z <= cz + span; z++)
            for (int x = cx - span; x <= cx + span; x++)
            {
                if (!InGrid(x, z)) continue;
                if ((CellCentre(x, z) - centre).magnitude > radius) continue;
                int cell = z * Width + x;
                if (extra[cell] < cost) extra[cell] = cost;
            }
    }

    // Every cell whose middle is within `radius` of a robot's footprint, where it stands or anywhere on its way along
    // `sweep` from there, costs at least (1 + cost) times its length to cross.
    public void AddCost(AiBlockTask.Footprint body, Vector2 sweep, float radius, float cost)
    {
        float reach = new Vector2(Mathf.Max(body.Ahead, body.Behind), body.Side).magnitude + radius;
        Vector2 to = body.Middle + sweep;
        CellAt(Vector2.Min(body.Middle, to) - Vector2.one * reach, out int x0, out int z0);
        CellAt(Vector2.Max(body.Middle, to) + Vector2.one * reach, out int x1, out int z1);
        for (int z = Mathf.Max(z0, 0); z <= Mathf.Min(z1, Height - 1); z++)
            for (int x = Mathf.Max(x0, 0); x <= Mathf.Min(x1, Width - 1); x++)
            {
                int cell = z * Width + x;
                if (extra[cell] < cost && OffSwept(body, sweep, CellCentre(x, z)) <= radius) extra[cell] = cost;
            }
    }

    // How far a point is from a footprint, 0 inside it.
    public static float Off(AiBlockTask.Footprint body, Vector2 point)
    {
        Vector2 f = body.Forward, to = point - body.Middle;
        float along = Vector2.Dot(to, f), across = Mathf.Abs(Vector2.Dot(to, new Vector2(f.y, -f.x)));
        return new Vector2(Mathf.Max(along - body.Ahead, -along - body.Behind, 0f), Mathf.Max(across - body.Side, 0f)).magnitude;
    }

    // ...and from the nearest it comes, moving along `sweep`: looked at every SweepStep units of the way.
    public static float OffSwept(AiBlockTask.Footprint body, Vector2 sweep, Vector2 point)
    {
        int steps = Mathf.CeilToInt(sweep.magnitude / SweepStep);
        float off = Off(body, point);
        Vector2 from = body.Middle;
        for (int i = 1; i <= steps && off > 0f; i++)
        {
            body.Middle = from + sweep * ((float)i / steps);
            off = Mathf.Min(off, Off(body, point));
        }
        return off;
    }

    private const float SweepStep = 0.5f;

    // --- From a scene ---------------------------------------------------------------------------

    // Room for the whole full field in one query: four robots at ~220 colliders each, 73 pieces at
    // ~13, and the field itself come to about 2000.
    private static readonly Collider[] found = new Collider[4096];

    // Something a robot cannot push aside: solid, and not on a body that moves. A kinematic
    // Rigidbody (a match loader) is fixed. A robot's ArticulationBody links are not, and neither is
    // a game piece even while it is kinematic — that is a piece being CARRIED (IntakePull holds it
    // that way), and a grid built at that moment would keep a phantom obstacle where the robot
    // carrying it happened to be.
    public static bool IsFixed(Collider c)
    {
        if (c == null || !c.enabled || c.isTrigger || c.attachedArticulationBody != null) return false;
        Rigidbody body = c.attachedRigidbody;
        return body == null || (body.isKinematic && !GamePiece.IsPiece(body.gameObject));
    }

    // Something loose on the floor: a cup, a pin.
    public static bool IsLoose(Collider c) =>
        c != null && c.enabled && !c.isTrigger && c.attachedArticulationBody == null &&
        c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic;

    // The grid of the loaded field between the inside faces of its walls, for a robot `radius` wide
    // from its centre whose body spans the heights `bottom` to `top`. Null when the scene has no
    // walls to say where the field is. `bottom` should clear the floor, or the floor is an obstacle.
    public static AiNavGrid FromScene(float radius, float cellSize, float bottom, float top)
    {
        if (!RobotSpawner.TryGetFieldInterior(out float minX, out float maxX, out float minZ, out float maxZ))
            return null;

        var grid = new AiNavGrid(new Vector2(minX, minZ), new Vector2(maxX, maxZ), cellSize);
        var half = new Vector3(grid.CellSize * 0.5f, Mathf.Max(top - bottom, 0.01f) * 0.5f, grid.CellSize * 0.5f);
        float midY = (top + bottom) * 0.5f;
        for (int z = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++)
            {
                Vector2 c = grid.CellCentre(x, z);
                int n = Physics.OverlapBoxNonAlloc(new Vector3(c.x, midY, c.y), half, found, Quaternion.identity,
                    ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                    if (IsFixed(found[i])) { grid.solid[z * grid.Width + x] = true; break; }
            }

        grid.Inflate(radius);
        return grid;
    }

    // The field's fixed obstacles as found for one size of robot, and what they were found for.
    private sealed class Found
    {
        public Object Field;    // the walls it was found between: gone once its scene is
        public float Radius, CellSize, Bottom, Top;
        public AiNavGrid Grid;
    }
    private static readonly List<Found> fields = new List<Found>();
    private const float SameSize = 0.05f;   // units: two robots of one model, one of them still settling

    // How many times a field has been searched for its fixed obstacles (OfField), for the checks.
    public static int FieldsBuilt { get; private set; }

    // As FromScene, sharing the fixed obstacles with every other robot of this size on this field: they are found
    // for the first one and never again while the field is loaded, so what is fixed must stay where it is.
    public static AiNavGrid OfField(float radius, float cellSize, float bottom, float top)
    {
        fields.RemoveAll(f => f.Field == null);
        GameObject walls = GameObject.Find("Perimeter");
        if (walls == null) return null;
        Found found = fields.Find(f => f.Field == walls && f.CellSize == cellSize && Mathf.Abs(f.Radius - radius) <= SameSize &&
                                       Mathf.Abs(f.Bottom - bottom) <= SameSize && Mathf.Abs(f.Top - top) <= SameSize);
        if (found == null)
        {
            AiNavGrid grid = FromScene(radius, cellSize, bottom, top);
            if (grid == null) return null;
            FieldsBuilt++;
            found = new Found { Field = walls, Radius = radius, CellSize = cellSize, Bottom = bottom, Top = top, Grid = grid };
            fields.Add(found);
        }
        return new AiNavGrid(found.Grid);
    }

    // Whether the two plan on the same fixed obstacles: the same arrays, not equal ones.
    public bool SharesFieldWith(AiNavGrid other) => other != null && other.solid == solid && other.blocked == blocked;

    private readonly Dictionary<Rigidbody, Bounds> loose = new Dictionary<Rigidbody, Bounds>();

    // Re-reads where the loose pieces are and prices the floor around each one. `radius` is how close
    // a robot's centre may pass before it is over the piece: the robot's half-width, plus the piece.
    public void PriceLoosePieces(float radius, float cost, float bottom, float top)
    {
        ClearCost();
        if (cost <= 0f) return;

        var centre = new Vector3(Min.x + Width * CellSize * 0.5f, (top + bottom) * 0.5f, Min.y + Height * CellSize * 0.5f);
        var half = new Vector3(Width * CellSize * 0.5f, Mathf.Max(top - bottom, 0.01f) * 0.5f, Height * CellSize * 0.5f);
        int n = Physics.OverlapBoxNonAlloc(centre, half, found, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
        if (n == found.Length)
            Debug.LogWarning($"AiNavGrid: the field holds more than {found.Length} colliders, so some loose pieces were not seen.");
        loose.Clear();
        for (int i = 0; i < n; i++)
        {
            if (!IsLoose(found[i])) continue;
            Rigidbody body = found[i].attachedRigidbody;
            if (loose.TryGetValue(body, out Bounds b)) { b.Encapsulate(found[i].bounds); loose[body] = b; }
            else loose[body] = found[i].bounds;
        }
        foreach (KeyValuePair<Rigidbody, Bounds> piece in loose)
        {
            Bounds b = piece.Value;
            AddCost(new Vector2(b.center.x, b.center.z), radius + Mathf.Max(b.extents.x, b.extents.z), cost);
        }
        loose.Clear();
    }

    // --- The route ------------------------------------------------------------------------------

    // The route from `from` to `to`, as the corners of a line a robot's centre can follow. False when
    // there is none. `path` starts at `from` and ends at `to` — or, when `to` is somewhere a robot
    // cannot stand, at the nearest place one can.
    public bool FindPath(Vector2 from, Vector2 to, List<Vector2> path)
    {
        path.Clear();
        if (!NearestOpen(from, out int start) || !NearestOpen(to, out int goal)) return false;
        if (!Search(start, goal)) return false;

        // The ends are where the robot IS and where it was TOLD to go, not the middles of their cells
        // — unless that end is somewhere blocked, and the nearest open cell stands in for it.
        Vector2 first = IsBlocked(from) ? CellCentre(start) : from;
        Vector2 last = IsBlocked(to) ? CellCentre(goal) : to;

        // The cells the search came through, start to goal, as points.
        points.Clear();
        for (int c = goal; c != start; c = cameFrom[c]) points.Add(c == goal ? last : CellCentre(c));
        points.Add(first);
        points.Reverse();
        if (points.Count == 1 && last != first) points.Add(last);

        // A search over squares only knows eight directions, so its route is a staircase. Pull the
        // string tight, more than once: each pass finds straighter lines between points of the last.
        for (int pass = 0; pass < TightenPasses; pass++)
            if (!Tighten()) break;

        if (first != from) path.Add(from);
        path.AddRange(points);
        return true;
    }

    private const int TightenPasses = 3;
    private readonly List<Vector2> points = new List<Vector2>();
    private readonly List<Vector2> dense = new List<Vector2>();
    private readonly List<float> costTo = new List<float>();

    // One pass of pulling `points` tight. The line is first cut into steps no longer than a cell, so
    // that a shortcut can leave and rejoin it anywhere and not only at a corner. Then, from each
    // point kept, skip ahead to the furthest one that can be reached in a straight line for no more
    // than the stretch in between costs — without the cost test the straight line goes back through
    // the very pieces the search went round. False once a pass changes nothing.
    private bool Tighten()
    {
        dense.Clear();
        costTo.Clear();
        dense.Add(points[0]);
        costTo.Add(0f);
        for (int i = 1; i < points.Count; i++)
        {
            Vector2 a = points[i - 1], b = points[i];
            int steps = Mathf.Max(1, Mathf.CeilToInt((b - a).magnitude / CellSize));
            for (int k = 1; k <= steps; k++)
            {
                Vector2 p = Vector2.Lerp(a, b, (float)k / steps);
                LineCost(dense[dense.Count - 1], p, out float step);
                costTo.Add(costTo[costTo.Count - 1] + step);
                dense.Add(p);
            }
        }

        float before = costTo[costTo.Count - 1];
        int corners = points.Count;
        float slack = CellSize * 0.02f;
        points.Clear();
        points.Add(dense[0]);
        int at = 0, end = dense.Count - 1;
        float after = 0f;
        while (at < end)
        {
            int next = at + 1;
            float cost = costTo[next] - costTo[at];
            for (int j = end; j > at + 1; j--)
                if (LineCost(dense[at], dense[j], out float direct) && direct <= costTo[j] - costTo[at] + slack)
                {
                    next = j;
                    cost = direct;
                    break;
                }
            points.Add(dense[next]);
            after += cost;
            at = next;
        }
        return points.Count != corners || after < before - slack;
    }

    // What a straight line from a to b costs to drive, and false if it crosses a blocked cell.
    public bool LineCost(Vector2 a, Vector2 b, out float cost)
    {
        cost = 0f;
        float length = (b - a).magnitude;
        int steps = Mathf.Max(1, Mathf.CeilToInt(length / (CellSize * 0.25f)));
        float piece = length / steps;
        for (int i = 0; i <= steps; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, (float)i / steps);
            CellAt(p, out int x, out int z);
            if (IsBlocked(x, z)) return false;
            // Each sample stands for the stretch around it; the two ends for half a stretch each.
            cost += (i == 0 || i == steps ? 0.5f : 1f) * piece * (1f + extra[z * Width + x]);
        }
        return true;
    }

    // The open cell nearest to `point`: its own if that is open, else the closest one found in
    // widening rings — a robot told to go somewhere it cannot stand goes as near as it can.
    private bool NearestOpen(Vector2 point, out int cell)
    {
        CellAt(point, out int px, out int pz);
        px = Mathf.Clamp(px, 0, Width - 1);
        pz = Mathf.Clamp(pz, 0, Height - 1);
        cell = pz * Width + px;
        if (!blocked[cell]) return true;

        float best = float.PositiveInfinity;
        int reach = Mathf.Max(Width, Height);
        for (int ring = 1; ring <= reach; ring++)
        {
            // Nothing in this ring or beyond can beat a cell already found closer than the ring.
            if (best <= (ring - 1) * CellSize) break;
            for (int z = pz - ring; z <= pz + ring; z++)
                for (int x = px - ring; x <= px + ring; x++)
                {
                    if (Mathf.Max(Mathf.Abs(x - px), Mathf.Abs(z - pz)) != ring) continue;
                    if (!InGrid(x, z) || blocked[z * Width + x]) continue;
                    float d = (CellCentre(x, z) - point).magnitude;
                    if (d < best) { best = d; cell = z * Width + x; }
                }
        }
        return !float.IsPositiveInfinity(best);
    }

    // --- Costs to everywhere at once --------------------------------------------------------------

    // What it costs to get from `from` to every cell, by the same steps a route takes: eight ways,
    // round the blocked cells, a unit of open floor costing a unit and a priced cell more. For a task
    // weighing errands up against each other (AiGoalTask): one search instead of one per errand.
    // `into` must hold Width x Height; a cell there is no way to is +infinity. False if `into` is the
    // wrong size or there is no open floor at all.
    public bool Flood(Vector2 from, float[] into)
    {
        for (int i = 0; i < into.Length; i++) into[i] = float.PositiveInfinity;
        if (into.Length != Width * Height || !NearestOpen(from, out int start)) return false;
        Search(start, -1);
        for (int i = 0; i < into.Length; i++)
            if (seenIn[i] == search) into[i] = reached[i];
        return true;
    }

    // What a Flood says it costs to get to `point`: its cell's cost, or, for somewhere a robot cannot
    // stand, the cost of the open cell nearest it (where a route there would end).
    public float CostTo(float[] flood, Vector2 point) =>
        flood.Length == Width * Height && NearestOpen(point, out int cell) ? flood[cell] : float.PositiveInfinity;

    // A* over the open cells, eight ways, never cutting a blocked corner. Leaves the route in
    // cameFrom and the cost of reaching each cell on it in reached. A `goal` below zero searches
    // everywhere (Dijkstra: no estimate, no end), which is what Flood wants.
    private bool Search(int start, int goal)
    {
        search++;
        heapCount = 0;
        bool everywhere = goal < 0;
        int gx = everywhere ? 0 : goal % Width, gz = everywhere ? 0 : goal / Width;
        Touch(start);
        reached[start] = 0f;
        cameFrom[start] = start;
        Push(start, everywhere ? 0f : Estimate(start, gx, gz));

        while (heapCount > 0)
        {
            int cell = Pop();
            if (closed[cell]) continue;
            closed[cell] = true;
            if (cell == goal) return true;

            int cx = cell % Width, cz = cell / Width;
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0) continue;
                    int nx = cx + dx, nz = cz + dz;
                    if (IsBlocked(nx, nz)) continue;
                    // A diagonal step passes the corners of the two cells beside it.
                    if (dx != 0 && dz != 0 && (IsBlocked(cx + dx, cz) || IsBlocked(cx, cz + dz))) continue;

                    int next = nz * Width + nx;
                    Touch(next);
                    if (closed[next]) continue;
                    float step = (dx != 0 && dz != 0 ? Diagonal : 1f) * CellSize
                                 * (1f + (extra[cell] + extra[next]) * 0.5f);
                    float cost = reached[cell] + step;
                    if (cost >= reached[next]) continue;
                    reached[next] = cost;
                    cameFrom[next] = cell;
                    Push(next, everywhere ? cost : cost + Estimate(next, gx, gz));
                }
        }
        return false;
    }

    // First touch of a cell in this search wipes what the last search left in it.
    private void Touch(int cell)
    {
        if (seenIn[cell] == search) return;
        seenIn[cell] = search;
        reached[cell] = float.PositiveInfinity;
        closed[cell] = false;
    }

    // The straight-and-diagonal distance left, on open floor: never more than the real cost.
    private float Estimate(int cell, int gx, int gz)
    {
        int dx = Mathf.Abs(cell % Width - gx), dz = Mathf.Abs(cell / Width - gz);
        return (Mathf.Max(dx, dz) + (Diagonal - 1f) * Mathf.Min(dx, dz)) * CellSize;
    }

    private void Push(int cell, float key)
    {
        if (heapCount == heapCell.Length)
        {
            System.Array.Resize(ref heapCell, heapCount * 2);
            System.Array.Resize(ref heapKey, heapCount * 2);
        }
        int i = heapCount++;
        while (i > 0)
        {
            int parent = (i - 1) / 2;
            if (heapKey[parent] <= key) break;
            heapCell[i] = heapCell[parent];
            heapKey[i] = heapKey[parent];
            i = parent;
        }
        heapCell[i] = cell;
        heapKey[i] = key;
    }

    private int Pop()
    {
        int top = heapCell[0];
        heapCount--;
        if (heapCount == 0) return top;
        int cell = heapCell[heapCount];
        float key = heapKey[heapCount];
        int i = 0;
        while (true)
        {
            int child = i * 2 + 1;
            if (child >= heapCount) break;
            if (child + 1 < heapCount && heapKey[child + 1] < heapKey[child]) child++;
            if (key <= heapKey[child]) break;
            heapCell[i] = heapCell[child];
            heapKey[i] = heapKey[child];
            i = child;
        }
        heapCell[i] = cell;
        heapKey[i] = key;
        return top;
    }
}
