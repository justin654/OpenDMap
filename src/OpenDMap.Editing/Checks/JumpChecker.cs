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

    private readonly record struct Grid(int W, int H, bool[] Walkable, int[] Heights)
    {
        public bool InBounds(int x, int y) => (uint)x < (uint)W && (uint)y < (uint)H;
        public int Idx(int x, int y) => y * W + x;
        public static bool CanStep(int fromH, int toH, bool bothWays) =>
            bothWays ? Math.Abs(toH - fromH) <= MaxJumpClimb : toH - fromH <= MaxJumpClimb;
    }

    private static readonly (int DX, int DY)[] WalkOffsets =
        [(-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1)];

    // Sorted shortest-first so reported leaks show the tightest gap across a wall.
    private static readonly (int DX, int DY)[] JumpOffsets =
        [.. Enumerable.Range(-MaxJumpCells, MaxJumpCells * 2 + 1)
            .SelectMany(dy => Enumerable.Range(-MaxJumpCells, MaxJumpCells * 2 + 1), (dy, dx) => (DX: dx, DY: dy))
            .Where(o => o.DX * o.DX + o.DY * o.DY is > 1 and <= MaxJumpCells * MaxJumpCells)
            .OrderBy(o => o.DX * o.DX + o.DY * o.DY)];

    public static JumpReachResult Analyze(MapState state, SceneGrid? scenes, int startX, int startY)
    {
        var g = BuildGrid(state, scenes);
        if (!g.InBounds(startX, startY) || !g.Walkable[g.Idx(startX, startY)])
            return new((startX, startY), [], [], [], false);

        // 0 = unvisited, 1 = walked without jumping, 2 = only reachable via >= 1 jump
        var marks = new int[g.W * g.H];
        var jumpQueue = new Queue<(int X, int Y, bool Jumped)>();
        var walkQueue = new Queue<(int X, int Y)>();

        // Phase 1: Pure 8-way walk flood-fill from start
        FloodWalk(g, startX, startY, marks, mark: 1, bothWays: false, walkQueue,
            (x, y) => jumpQueue.Enqueue((x, y, false)));

        // Phase 2: Interleaved 16-cell jumps from barrier/cliff frontier cells + subsequent walking
        var comp = BuildWalkComponents(g);
        var leaks = new List<JumpLeak>();
        var leaked = new HashSet<int>();
        while (jumpQueue.Count > 0)
        {
            var (cx, cy, jumped) = jumpQueue.Dequeue();
            if (jumped)
                StepWalk(g, cx, cy, marks, mark: 2, bothWays: false,
                    (nx, ny) => jumpQueue.Enqueue((nx, ny, true)));
            if (IsJumpFrontier(g, cx, cy))
                LaunchJumps(g, cx, cy, marks, comp, jumpQueue, leaks, leaked);
        }

        return CollectResult(g, marks, startX, startY, leaks);
    }

    private static Grid BuildGrid(MapState state, SceneGrid? scenes)
    {
        int w = state.Cells.Width, h = state.Cells.Height;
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
        return new(w, h, walkable, heights);
    }

    private static int[] BuildWalkComponents(Grid g)
    {
        var comp = new int[g.W * g.H];
        var q = new Queue<(int X, int Y)>();
        int nextId = 1;
        for (int y = 0; y < g.H; y++)
            for (int x = 0; x < g.W; x++)
            {
                int idx = g.Idx(x, y);
                if (g.Walkable[idx] && comp[idx] == 0)
                    FloodWalk(g, x, y, comp, nextId++, bothWays: true, q, null);
            }
        return comp;
    }

    private static void FloodWalk(Grid g, int sx, int sy, int[] marks, int mark, bool bothWays,
        Queue<(int X, int Y)> q, Action<int, int>? onVisit)
    {
        marks[g.Idx(sx, sy)] = mark;
        q.Enqueue((sx, sy));
        while (q.Count > 0)
        {
            var (cx, cy) = q.Dequeue();
            onVisit?.Invoke(cx, cy);
            StepWalk(g, cx, cy, marks, mark, bothWays, (nx, ny) => q.Enqueue((nx, ny)));
        }
    }

    private static void StepWalk(Grid g, int cx, int cy, int[] marks, int mark, bool bothWays, Action<int, int> onAdded)
    {
        int ch = g.Heights[g.Idx(cx, cy)];
        foreach (var (dx, dy) in WalkOffsets)
        {
            int nx = cx + dx, ny = cy + dy;
            if (!g.InBounds(nx, ny))
                continue;
            int nIdx = g.Idx(nx, ny);
            if (marks[nIdx] != 0 || !g.Walkable[nIdx] || !Grid.CanStep(ch, g.Heights[nIdx], bothWays))
                continue;
            marks[nIdx] = mark;
            onAdded(nx, ny);
        }
    }

    private static void LaunchJumps(Grid g, int cx, int cy, int[] marks, int[] comp,
        Queue<(int X, int Y, bool Jumped)> queue, List<JumpLeak> leaks, HashSet<int> leaked)
    {
        int ch = g.Heights[g.Idx(cx, cy)];
        foreach (var (jdx, jdy) in JumpOffsets)
        {
            int tx = cx + jdx, ty = cy + jdy;
            if (!g.InBounds(tx, ty))
                continue;
            int tIdx = g.Idx(tx, ty);
            if (marks[tIdx] != 0 || !g.Walkable[tIdx])
                continue;
            int th = g.Heights[tIdx];
            if (th - ch > MaxJumpClimb || HasHighWallBetween(g, cx, cy, tx, ty, Math.Max(ch, th) + MaxJumpClimb))
                continue;

            marks[tIdx] = 2;
            queue.Enqueue((tx, ty, true));
            int c = comp[tIdx];
            if (c > 0 && leaked.Add(c) && leaks.Count < 64)
                leaks.Add(new((cx, cy), (tx, ty)));
        }
    }

    private static bool IsJumpFrontier(Grid g, int x, int y)
    {
        int h0 = g.Heights[g.Idx(x, y)];
        foreach (var (dx, dy) in WalkOffsets)
        {
            int nx = x + dx, ny = y + dy;
            if (!g.InBounds(nx, ny) || !g.Walkable[g.Idx(nx, ny)] || Math.Abs(g.Heights[g.Idx(nx, ny)] - h0) > MaxJumpClimb)
                return true;
        }
        return false;
    }

    private static bool HasHighWallBetween(Grid g, int x0, int y0, int x1, int y1, int ceiling)
    {
        int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        for (int s = 1; s < steps; s++)
            if (g.Heights[g.Idx(x0 + (x1 - x0) * s / steps, y0 + (y1 - y0) * s / steps)] > ceiling)
                return true;
        return false;
    }

    private static JumpReachResult CollectResult(Grid g, int[] marks, int startX, int startY, List<JumpLeak> leaks)
    {
        var walked = new List<(int X, int Y)>();
        var jumped = new List<(int X, int Y)>();
        bool reachesRim = false;
        for (int y = 0; y < g.H; y++)
            for (int x = 0; x < g.W; x++)
            {
                int st = marks[g.Idx(x, y)];
                if (st == 1)
                    walked.Add((x, y));
                else if (st == 2)
                {
                    jumped.Add((x, y));
                    reachesRim |= x == 0 || y == 0 || x == g.W - 1 || y == g.H - 1;
                }
            }
        // Lists are already iterated in (Y, X) row-run order for MapPainter.DrawCells.
        return new((startX, startY), [.. walked], [.. jumped], [.. leaks], reachesRim);
    }
}
