using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>One shortest 16-cell Conquer jump that crosses a blocked barrier into an otherwise-unwalkable area.</summary>
public readonly record struct JumpLeak((int X, int Y) From, (int X, int Y) To);

/// <summary>Result of a Conquer Online walk + 16-cell jump reachability analysis from a starting spawn cell.</summary>
public sealed record JumpReachResult(
    (int X, int Y) Start,
    ImmutableArray<(int X, int Y)> WalkedCells,
    ImmutableArray<(int X, int Y)> JumpOnlyCells,
    ImmutableArray<JumpLeak> Leaks,
    bool ReachesVoidRim)
{
    public string Summary =>
        WalkedCells.IsEmpty && JumpOnlyCells.IsEmpty
            ? $"Cell {Start.X}, {Start.Y} is blocked — pick a walkable spawn cell"
            : JumpOnlyCells.IsEmpty
                ? $"Jump test ({Start.X}, {Start.Y}): {WalkedCells.Length:N0} walkable cells · 0 jump leaks (jump-proof!)"
                : $"Jump test ({Start.X}, {Start.Y}): {WalkedCells.Length:N0} walked · {JumpOnlyCells.Length:N0} reachable over walls "
                    + $"({Leaks.Length} jump {(Leaks.Length == 1 ? "leak" : "leaks")}{(ReachesVoidRim ? ", reaches map border!" : "")})";
}

/// <summary>
/// Simulates Conquer Online's exact 8-way walking and 16-cell Euclidean jumping (max climb 210 height units) to expose fence/wall jump leaks.
/// </summary>
public static class JumpChecker
{
    public const int MaxJumpCells = 16;
    public const int MaxJumpClimb = 210;

    private static readonly (int DX, int DY)[] JumpOffsets = BuildJumpOffsets();

    private static (int DX, int DY)[] BuildJumpOffsets()
    {
        var list = new List<(int DX, int DY)>();
        for (int dy = -MaxJumpCells; dy <= MaxJumpCells; dy++)
            for (int dx = -MaxJumpCells; dx <= MaxJumpCells; dx++)
            {
                int d2 = dx * dx + dy * dy;
                if (d2 > 1 && d2 <= MaxJumpCells * MaxJumpCells)
                    list.Add((dx, dy));
            }
        // Check shorter jumps first so reported leaks show the tightest gap across a wall
        return [.. list.OrderBy(o => o.DX * o.DX + o.DY * o.DY)];
    }

    public static JumpReachResult Analyze(MapState state, SceneGrid? scenes, int startX, int startY)
    {
        int w = state.Cells.Width, h = state.Cells.Height;
        if ((uint)startX >= (uint)w || (uint)startY >= (uint)h)
            return new((startX, startY), [], [], [], false);

        // Precompute flat walkability and effective height (incorporating .scene bridges/buildings)
        var walkable = new bool[w * h];
        var heights = new int[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                SceneCell seen = scenes is not null ? SceneGrid.Seen(state.Cells, scenes, x, y).Cell
                    : new(state.Cells[x, y].Blocked, state.Cells[x, y].GroundType, state.Cells[x, y].Height);
                walkable[idx] = seen.Blocked == 0;
                heights[idx] = seen.Height;
            }

        int startIdx = startY * w + startX;
        if (!walkable[startIdx])
            return new((startX, startY), [], [], [], false);

        // 0 = unvisited, 1 = walked from start without any jump, 2 = only reachable via >= 1 jump across a barrier
        var stateGrid = new byte[w * h];
        var queue = new Queue<(int X, int Y, bool Jumped)>();

        // Phase 1: Pure 8-way walk flood-fill from start
        stateGrid[startIdx] = 1;
        var walkQueue = new Queue<(int X, int Y)>();
        walkQueue.Enqueue((startX, startY));
        while (walkQueue.Count > 0)
        {
            var (cx, cy) = walkQueue.Dequeue();
            int ch = heights[cy * w + cx];
            queue.Enqueue((cx, cy, false));

            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0)
                        continue;
                    int nx = cx + dx, ny = cy + dy;
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                        continue;
                    int nIdx = ny * w + nx;
                    if (stateGrid[nIdx] != 0 || !walkable[nIdx] || heights[nIdx] - ch > MaxJumpClimb)
                        continue;
                    stateGrid[nIdx] = 1;
                    walkQueue.Enqueue((nx, ny));
                }
        }

        // Phase 2: Interleaved 16-cell Conquer jumps (launched only from barrier/elevation frontier cells!) + subsequent walking/jumping
        var leaks = new List<JumpLeak>();
        var leakedComponents = new HashSet<int>();

        // Label 8-way walk components across the rest of the map so we report 1 clean leak arrow per breached enclosure/zone
        var compGrid = BuildWalkComponents(w, h, walkable, heights);

        while (queue.Count > 0)
        {
            var (cx, cy, alreadyJumped) = queue.Dequeue();
            int cIdx = cy * w + cx;
            int ch = heights[cIdx];

            // First expand 8-way walking if this cell was reached by jumping
            if (alreadyJumped)
            {
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0)
                            continue;
                        int nx = cx + dx, ny = cy + dy;
                        if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                            continue;
                        int nIdx = ny * w + nx;
                        if (stateGrid[nIdx] != 0 || !walkable[nIdx] || heights[nIdx] - ch > MaxJumpClimb)
                            continue;
                        stateGrid[nIdx] = 2;
                        queue.Enqueue((nx, ny, true));
                    }
            }

            // Only boundary/cliff frontier cells need to launch 16-cell jumps (interior cells' jump disks are covered by frontier cells)
            if (!IsJumpFrontier(cx, cy, w, h, walkable, heights))
                continue;

            foreach (var (jdx, jdy) in JumpOffsets)
            {
                int tx = cx + jdx, ty = cy + jdy;
                if ((uint)tx >= (uint)w || (uint)ty >= (uint)h)
                    continue;
                int tIdx = ty * w + tx;
                if (stateGrid[tIdx] != 0 || !walkable[tIdx])
                    continue;
                int th = heights[tIdx];
                if (th - ch > MaxJumpClimb || HasHighWallBetween(cx, cy, tx, ty, w, heights, Math.Max(ch, th) + MaxJumpClimb))
                    continue;

                stateGrid[tIdx] = 2;
                queue.Enqueue((tx, ty, true));

                int comp = compGrid[tIdx];
                if (comp > 0 && leakedComponents.Add(comp) && leaks.Count < 64)
                    leaks.Add(new((cx, cy), (tx, ty)));
            }
        }

        var walked = ImmutableArray.CreateBuilder<(int X, int Y)>();
        var jumped = ImmutableArray.CreateBuilder<(int X, int Y)>();
        bool reachesRim = false;

        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                byte st = stateGrid[y * w + x];
                if (st == 1)
                    walked.Add((x, y));
                else if (st == 2)
                {
                    jumped.Add((x, y));
                    if (x == 0 || y == 0 || x == w - 1 || y == h - 1)
                        reachesRim = true;
                }
            }

        return new((startX, startY),
            SortRowRuns(walked),
            SortRowRuns(jumped),
            [.. leaks],
            reachesRim);
    }

    private static ImmutableArray<(int X, int Y)> SortRowRuns(ImmutableArray<(int X, int Y)>.Builder cells)
    {
        // MapPainter.DrawCells batches horizontal runs (x, y), (x+1, y)... when sorted by Y then X!
        var arr = cells.ToArray();
        Array.Sort(arr, static (a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        return [.. arr];
    }

    private static bool IsJumpFrontier(int x, int y, int w, int h, bool[] walkable, int[] heights)
    {
        int h0 = heights[y * w + x];
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0)
                    continue;
                int nx = x + dx, ny = y + dy;
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                    return true;
                int nIdx = ny * w + nx;
                if (!walkable[nIdx] || Math.Abs(heights[nIdx] - h0) > MaxJumpClimb)
                    return true;
            }
        return false;
    }

    private static bool HasHighWallBetween(int x0, int y0, int x1, int y1, int w, int[] heights, int ceiling)
    {
        int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        for (int s = 1; s < steps; s++)
        {
            int mx = x0 + (x1 - x0) * s / steps;
            int my = y0 + (y1 - y0) * s / steps;
            if (heights[my * w + mx] > ceiling)
                return true;
        }
        return false;
    }

    private static int[] BuildWalkComponents(int w, int h, bool[] walkable, int[] heights)
    {
        var comp = new int[w * h];
        int nextId = 1;
        var q = new Queue<(int X, int Y)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int idx = y * w + x;
                if (!walkable[idx] || comp[idx] != 0)
                    continue;
                int id = nextId++;
                comp[idx] = id;
                q.Enqueue((x, y));
                while (q.Count > 0)
                {
                    var (cx, cy) = q.Dequeue();
                    int ch = heights[cy * w + cx];
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0)
                                continue;
                            int nx = cx + dx, ny = cy + dy;
                            if ((uint)nx >= (uint)w || (uint)ny >= (uint)h)
                                continue;
                            int nIdx = ny * w + nx;
                            if (comp[nIdx] == 0 && walkable[nIdx] && Math.Abs(heights[nIdx] - ch) <= MaxJumpClimb)
                            {
                                comp[nIdx] = id;
                                q.Enqueue((nx, ny));
                            }
                        }
                }
            }
        return comp;
    }
}
