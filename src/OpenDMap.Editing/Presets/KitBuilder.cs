using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record PresetPlan(ImmutableArray<MapThing> Things, ImmutableArray<(int X, int Y)> BlockedCells)
{
    public static readonly PresetPlan Empty = new([], []);
    public bool IsEmpty => Things.IsEmpty && BlockedCells.IsEmpty;
}

/// <summary>
/// Turns a Preset (Prefab or Autotile Kit) and cell coordinates into positioned MapThings and blocked cells,
/// using sub-cell pixel stitching when <see cref="WallJoints"/> are present and cell-grid placement otherwise.
/// </summary>
public static class KitBuilder
{
    private readonly record struct Pt(double X, double Y)
    {
        public static Pt operator +(Pt a, Pt b) => new(a.X + b.X, a.Y + b.Y);
        public static Pt operator *(Pt a, double s) => new(a.X * s, a.Y * s);
    }

    private readonly record struct WallLeg(PresetUnit Unit, WallJoints Joints, Pt Start, Pt Step, int Count,
        double SpanPx, bool AlongX, bool Telescope, double MidYBias);

    public static PresetPlan BuildPrefab(Preset preset, MapGeometry places, int cellX, int cellY, bool blockCells)
    {
        var things = new List<MapThing>(preset.Prefab.Pieces.Length);
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
        PutUnit(preset.Prefab, places, cellX, cellY, things, blocked, blockFoot: preset.Prefab.BlockedCells.IsEmpty);
        return Finish(things, blocked);
    }

    public static PresetPlan BuildLine(Preset kit, MapGeometry places, (int X, int Y) from, (int X, int Y) to, bool flipBend,
        bool blockCells) =>
        BuildPath(kit, places, OrthoWaypoints(from, to, flipBend), closed: false, blockCells);

    public static PresetPlan BuildPath(Preset kit, MapGeometry places, IReadOnlyList<(int X, int Y)> waypoints, bool closed,
        bool blockCells)
    {
        if (waypoints.Count == 0)
            return PresetPlan.Empty;
        var nodes = OrthoChain(waypoints, closed);
        if (nodes.Count == 1)
            return BuildSingleNode(kit, places, nodes[0], blockCells);
        return HasPixelJoints(kit)
            ? BuildPixelPath(kit, places, nodes, closed, blockCells)
            : BuildCellPath(kit, places, nodes, closed, blockCells);
    }

    public static PresetPlan BuildRoom(Preset kit, MapGeometry places, CellRect rect, bool blockCells)
    {
        int left = Math.Min(rect.Left, rect.Right), right = Math.Max(rect.Left, rect.Right);
        int top = Math.Min(rect.Top, rect.Bottom), bottom = Math.Max(rect.Top, rect.Bottom);

        if (!kit.HasWalls)
        {
            var things = new List<MapThing>();
            var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
            TileFloors(kit, places, left, top, right, bottom, things);
            return Finish(things, blocked);
        }

        if (left == right || top == bottom)
            return BuildLine(kit, places, (left, top), (right, bottom), flipBend: false, blockCells);

        if (kit.AlongX is { Joints: not null } && kit.AlongY is { Joints: not null })
            return BuildPixelRoom(kit, places, left, top, right, bottom, blockCells);

        var floorThings = new List<MapThing>();
        TileFloors(kit, places, left, top, right, bottom, floorThings);
        var rim = BuildPath(kit, places, [(left, top), (right, top), (right, bottom), (left, bottom)], closed: true, blockCells);
        floorThings.AddRange(rim.Things);
        return new([.. floorThings], rim.BlockedCells);
    }

    /// <summary>Builds a centered 3-bay (or 2-bay for large pieces) sample room or prefab for thumbnails and dialogs.</summary>
    public static ImmutableArray<MapObject> SamplePreview(Preset preset, out int mapWidth, out int mapHeight)
    {
        if (preset.Kind == PresetKind.Prefab)
        {
            if (preset.Prefab.IsEmpty)
            {
                (mapWidth, mapHeight) = (4, 4);
                return [];
            }
            int minX = preset.Prefab.Pieces.Min(p => p.DX), maxX = preset.Prefab.Pieces.Max(p => p.DX);
            int minY = preset.Prefab.Pieces.Min(p => p.DY), maxY = preset.Prefab.Pieces.Max(p => p.DY);
            (mapWidth, mapHeight) = (Math.Max(4, maxX - minX + 4), Math.Max(4, maxY - minY + 4));
            return [.. BuildPrefab(preset, new(mapWidth, mapHeight), 2 - minX, 2 - minY, false).Things.OfType<MapObject>()];
        }

        bool hasX = preset.AlongX is { IsEmpty: false }, hasY = preset.AlongY is { IsEmpty: false };
        if (hasX ^ hasY)
        {
            int span = Math.Max(1, hasX ? preset.StepX : preset.StepY) * 3;
            (mapWidth, mapHeight) = (span + 8, span + 8);
            var (from, to) = hasX ? ((3, mapHeight / 2), (3 + span, mapHeight / 2)) : ((mapWidth / 2, 3), (mapWidth / 2, 3 + span));
            return [.. BuildLine(preset, new(mapWidth, mapHeight), from, to, false, false).Things.OfType<MapObject>()];
        }

        int strideX = EffectiveStridePx(preset.AlongX, preset.StepX), strideY = EffectiveStridePx(preset.AlongY, preset.StepY);
        int bays = Math.Max(strideX, strideY) >= 180 ? 2 : 3;
        int cellsX = Math.Max(2, (int)Math.Round(bays * strideX / 32.0));
        int cellsY = Math.Max(2, (int)Math.Round(bays * strideY / 32.0));
        (mapWidth, mapHeight) = (cellsX + 10, cellsY + 10);
        return [.. BuildRoom(preset, new(mapWidth, mapHeight), new(4, 4, 4 + cellsX, 4 + cellsY), false).Things.OfType<MapObject>()];
    }

    private static PresetPlan BuildSingleNode(Preset kit, MapGeometry places, (int X, int Y) node, bool blockCells)
    {
        var single = kit.Post ?? kit.AlongY ?? kit.AlongX ?? kit.CornerBottom ?? kit.CornerTop
            ?? (kit.HasFloors ? kit.Floors[0] : null);
        if (single is null)
            return PresetPlan.Empty;
        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
        PutUnit(single, places, node.X, node.Y, things, blocked, blockFoot: true);
        return new([.. things], blocked is null ? [] : [.. blocked]);
    }

    private static bool HasPixelJoints(Preset kit) => kit.AlongX?.Joints is not null || kit.AlongY?.Joints is not null;

    private static int EffectiveStridePx(PresetUnit? unit, int stepCells)
    {
        int clamped = Math.Max(1, stepCells);
        if (unit?.Joints is not { } j)
            return clamped * 32;
        int natural = j.EffectiveStridePx;
        return clamped != Math.Max(1, (int)Math.Round(natural / 32.0)) ? clamped * 32 : natural;
    }

    private static PresetPlan BuildPixelRoom(Preset kit, MapGeometry places, int left, int top, int right, int bottom, bool blockCells)
    {
        var (slash, back) = (kit.AlongY!, kit.AlongX!);
        var (sj, bj) = (slash.Joints!.Value, back.Joints!.Value);
        int strideY = EffectiveStridePx(slash, kit.StepY), strideX = EffectiveStridePx(back, kit.StepX);
        int countY = Math.Max(1, (int)Math.Round((bottom - top) * 32.0 / strideY));
        int countX = Math.Max(1, (int)Math.Round((right - left) * 32.0 / strideX));

        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;

        var mid = places.CellMiddle(left, top);
        var pTop = new Pt(mid.X, mid.Y);
        var (slashStart, backStart, topLeftArm, topRightArm) = PlaceTopCorner(kit.CornerTop, pTop, places, things, blocked);

        StepWall(new(slash, sj, slashStart, new(-strideY, strideY * 0.5), countY, 0, false, false, 0), places, things, blocked);
        double totalSlash = topLeftArm + countY * strideY;
        var pLeft = pTop + new Pt(-totalSlash, totalSlash * 0.5);

        StepWall(new(back, bj, backStart, new(strideX, strideX * 0.5), countX, 0, true, false, 0), places, things, blocked);
        double totalBack = topRightArm + countX * strideX;
        var pRight = pTop + new Pt(totalBack, totalBack * 0.5);
        var pBottom = pTop + new Pt(totalBack - totalSlash, (totalSlash + totalBack) * 0.5);

        double leftArm = PlaceSideCorner(kit.CornerLeft, pLeft, isRight: false, places, things, blocked);
        double rightArm = PlaceSideCorner(kit.CornerRight, pRight, isRight: true, places, things, blocked);

        double spanBack = Math.Max(0, totalBack - leftArm);
        int botCountX = TailCount(spanBack, strideX);
        StepWall(new(back, bj, pLeft + new Pt(leftArm, leftArm * 0.5), new(strideX, strideX * 0.5), botCountX, spanBack, true, true, 4.0),
            places, things, blocked);

        double spanSlash = Math.Max(0, totalSlash - rightArm);
        int botCountY = TailCount(spanSlash, strideY);
        StepWall(new(slash, sj, pRight + new Pt(-rightArm, rightArm * 0.5), new(-strideY, strideY * 0.5), botCountY, spanSlash, false, true, 4.0),
            places, things, blocked);

        PlaceBottomCorner(kit.CornerBottom, pBottom, places, things, blocked);

        var endCell = places.CellAt(pBottom.X, pBottom.Y);
        var result = new List<MapThing>();
        TileFloors(kit, places, left, top, Math.Max(left + 1, endCell.X), Math.Max(top + 1, endCell.Y), result);
        result.AddRange(things);
        return Finish(result, blocked);
    }

    private static (Pt SlashStart, Pt BackStart, double LeftArm, double RightArm) PlaceTopCorner(
        PresetUnit? corner, Pt pTop, MapGeometry places, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (corner is not { IsEmpty: false, Joints: { } tc })
            return (pTop, pTop, 0, 0);
        double apexX = (tc.LeftX + tc.RightX) * 0.5;
        double apexY = (tc.LeftY + tc.RightY) * 0.5 - (tc.RightX - tc.LeftX) * 0.25;
        PutUnitAtWorldTL(corner, places, pTop.X - apexX, pTop.Y - apexY, pTop.X, pTop.Y - 2, things, blocked);
        double leftArm = Math.Max(0, apexX - tc.LeftX), rightArm = Math.Max(0, tc.RightX - apexX);
        return (pTop + new Pt(-leftArm, leftArm * 0.5), pTop + new Pt(rightArm, rightArm * 0.5), leftArm, rightArm);
    }

    private static double PlaceSideCorner(PresetUnit? corner, Pt anchor, bool isRight, MapGeometry places,
        List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (corner is not { IsEmpty: false, Joints: { } c })
            return 0;
        double rx = isRight ? c.RightX : c.LeftX, ry = isRight ? c.RightY : c.LeftY;
        PutUnitAtWorldTL(corner, places, anchor.X - rx, anchor.Y - ry, anchor.X, anchor.Y, things, blocked);
        return Math.Max(0, c.RightX - c.LeftX);
    }

    private static void PlaceBottomCorner(PresetUnit? corner, Pt pBottom, MapGeometry places,
        List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (corner is not { IsEmpty: false, Joints: { } bc })
            return;
        double nadirX = (bc.LeftX + bc.RightX) * 0.5;
        double nadirY = (bc.LeftY + bc.RightY) * 0.5 + (bc.RightX - bc.LeftX) * 0.25;
        double bLeft = Math.Max(0, nadirX - bc.LeftX), bRight = Math.Max(0, bc.RightX - nadirX);
        PutUnitAtWorldTL(corner, places, pBottom.X - nadirX, pBottom.Y - nadirY, pBottom.X, pBottom.Y + 8.0, things, blocked);
        BlockGroundSegment(places, pBottom.X - bLeft, pBottom.Y - bLeft * 0.5, pBottom.X + bRight, pBottom.Y - bRight * 0.5, blocked);
    }

    private static int TailCount(double spanPx, double stridePx) =>
        spanPx < stridePx * 0.35 ? 0 : Math.Max(1, (int)Math.Ceiling(spanPx / stridePx - 0.15));

    private static void StepWall(WallLeg leg, MapGeometry places, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        double stride = Math.Abs(leg.Step.X);
        for (int k = 0; k < leg.Count; k++)
        {
            double frac = leg.Telescope && k == leg.Count - 1 && leg.SpanPx >= stride
                ? (leg.SpanPx - stride) / stride
                : k;
            var j0 = leg.Start + leg.Step * frac;
            var j1 = j0 + leg.Step;
            var up = leg.Step.Y >= 0 ? j0 : j1;
            double tlX = up.X - (leg.AlongX ? leg.Joints.LeftX : leg.Joints.RightX);
            double tlY = up.Y - (leg.AlongX ? leg.Joints.LeftY : leg.Joints.RightY);
            PutUnitAtWorldTL(leg.Unit, places, tlX, tlY, (j0.X + j1.X) * 0.5, (j0.Y + j1.Y) * 0.5 + leg.MidYBias, things, blocked);
            BlockGroundSegment(places, j0.X, j0.Y, j1.X, j1.Y, blocked);
        }
    }

    private static PresetPlan BuildPixelPath(Preset kit, MapGeometry places, List<(int X, int Y)> nodes, bool closed, bool blockCells)
    {
        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
        int legs = closed ? nodes.Count : nodes.Count - 1;
        var vPx = nodes.Select(n => { var m = places.CellMiddle(n.X, n.Y); return new Pt(m.X, m.Y); }).ToArray();

        for (int i = 0; i < legs; i++)
        {
            int next = (i + 1) % nodes.Count;
            if (nodes[i] != nodes[next])
                vPx[next] = StepPixelLeg(kit, places, nodes[i], nodes[next], vPx[i], closed && next == 0, things, blocked) ?? vPx[next];
        }

        PlaceOpenPosts(kit.Post, closed, vPx, places, things, blocked);
        return Finish(things, blocked);
    }

    private static Pt? StepPixelLeg(Preset kit, MapGeometry places, (int X, int Y) a, (int X, int Y) b, Pt start,
        bool keepLoopStart, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        bool alongX = a.Y == b.Y;
        var unit = alongX ? kit.AlongX : kit.AlongY;
        if (unit is not { IsEmpty: false, Joints: { } j })
        {
            PlaceCellEdge(kit, places, a, b, [], [], things, blocked);
            return null;
        }
        int dir = alongX ? Math.Sign(b.X - a.X) : Math.Sign(b.Y - a.Y);
        int stride = EffectiveStridePx(unit, alongX ? kit.StepX : kit.StepY);
        int span = alongX ? Math.Abs(b.X - a.X) : Math.Abs(b.Y - a.Y);
        int count = Math.Max(1, (int)Math.Round(span * 32.0 / stride));
        var step = new Pt(alongX ? dir * stride : -dir * stride, dir * stride * 0.5);
        StepWall(new(unit, j, start, step, count, 0, alongX, false, 0), places, things, blocked);
        return keepLoopStart ? null : start + step * count;
    }

    private static void PlaceOpenPosts(PresetUnit? post, bool closed, Pt[] vPx, MapGeometry places,
        List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (closed || post is not { IsEmpty: false })
            return;
        var startCell = places.CellAt(vPx[0].X, vPx[0].Y);
        var endCell = places.CellAt(vPx[^1].X, vPx[^1].Y);
        PutUnit(post, places, startCell.X, startCell.Y, things, blocked, blockFoot: true);
        if (endCell != startCell)
            PutUnit(post, places, endCell.X, endCell.Y, things, blocked, blockFoot: true);
    }

    private static void PutUnitAtWorldTL(PresetUnit unit, MapGeometry places, double primaryTLX, double primaryTLY,
        double sortWorldX, double sortWorldY, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (unit.Pieces.IsDefaultOrEmpty)
            return;
        var (cx, cy) = places.CellAt(sortWorldX, sortWorldY);
        var mid = places.CellMiddle(cx, cy);
        var p0 = unit.Pieces[0];
        var c0 = p0.Thing as CoverObject;

        for (int i = 0; i < unit.Pieces.Length; i++)
        {
            var piece = unit.Pieces[i];
            if (piece.Thing is CoverObject c)
            {
                double tlX = primaryTLX, tlY = primaryTLY;
                if (i > 0 && c0 is not null)
                {
                    int ddx = piece.DX - p0.DX, ddy = piece.DY - p0.DY;
                    tlX += (ddx - ddy) * (MapGeometry.CellWidth / 2) - c.OffsetX + c0.OffsetX;
                    tlY += (ddx + ddy) * (MapGeometry.CellHeight / 2) - c.OffsetY + c0.OffsetY;
                }
                things.Add(c with { X = cx, Y = cy, BaseWidth = 1, BaseHeight = 1,
                    OffsetX = (int)Math.Round(mid.X - tlX), OffsetY = (int)Math.Round(mid.Y - tlY) });
            }
            else
                things.Add(PositionNonCover(piece.Thing, places, cx + piece.DX, cy + piece.DY));
        }

        if (blocked is not null && places.Contains(cx, cy))
            blocked.Add((cx, cy));
    }

    private static void BlockGroundSegment(MapGeometry places, double x0, double y0, double x1, double y1,
        HashSet<(int X, int Y)>? blocked)
    {
        if (blocked is null)
            return;
        int samples = Math.Max(2, (int)Math.Ceiling(Math.Abs(x1 - x0) / 16.0));
        for (int s = 0; s <= samples; s++)
        {
            double t = (double)s / samples;
            var cell = places.CellAt(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t);
            if (places.Contains(cell.X, cell.Y))
                blocked.Add(cell);
        }
    }

    private static void TileFloors(Preset kit, MapGeometry places, int left, int top, int right, int bottom, List<MapThing> things)
    {
        if (!kit.HasFloors)
            return;
        PresetUnit[] floors = [.. kit.Floors.Where(f => !f.IsEmpty)];
        int sx = Math.Max(1, kit.FloorStepX), sy = Math.Max(1, kit.FloorStepY);
        for (int y = top, iy = 0; y <= bottom; y += sy, iy++)
            for (int x = left, ix = 0; x <= right; x += sx, ix++)
                PutUnit(floors[(ix + iy) % floors.Length], places, x, y, things, null, blockFoot: false);
    }

    private static PresetPlan BuildCellPath(Preset kit, MapGeometry places, List<(int X, int Y)> nodes, bool closed, bool blockCells)
    {
        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
        var occupied = new HashSet<(int X, int Y)>();

        for (int i = 0; i < nodes.Count; i++)
        {
            var prev = closed || i > 0 ? Dir(nodes[i], nodes[(i - 1 + nodes.Count) % nodes.Count]) : ((int DX, int DY)?)null;
            var next = closed || i < nodes.Count - 1 ? Dir(nodes[i], nodes[(i + 1) % nodes.Count]) : ((int DX, int DY)?)null;
            if (CornerOrPost(kit, prev, next) is not { IsEmpty: false } corner)
                continue;
            occupied.Add(nodes[i]);
            PutUnit(corner, places, nodes[i].X, nodes[i].Y, things, blocked, blockFoot: true);
        }

        var placed = new HashSet<(bool, int, int)>();
        int legs = closed ? nodes.Count : nodes.Count - 1;
        for (int i = 0; i < legs; i++)
            if (nodes[i] != nodes[(i + 1) % nodes.Count])
                PlaceCellEdge(kit, places, nodes[i], nodes[(i + 1) % nodes.Count], occupied, placed, things, blocked);

        return Finish(things, blocked);
    }

    private static void PlaceCellEdge(Preset kit, MapGeometry places, (int X, int Y) a, (int X, int Y) b,
        HashSet<(int X, int Y)> occupied, HashSet<(bool, int, int)> placed, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        bool x = a.Y == b.Y;
        var span = EdgeSpan(x, a, b);
        BlockCellEdge(places, x, span.Fixed, span.From, span.To, blocked);
        var unit = x ? (kit.AlongX ?? kit.Post) : (kit.AlongY ?? kit.Post);
        if (unit is not { IsEmpty: false })
            return;
        var (first, last, step) = EdgeRange(occupied, x, span.Fixed, span.From, span.To, Math.Max(1, x ? kit.StepX : kit.StepY));
        for (int p = first; p <= last; p += step)
            if (EdgeCell(x, span.Fixed, p) is var c && placed.Add((x, c.X, c.Y)))
                PutUnit(unit, places, c.X, c.Y, things, blocked, blockFoot: false);
    }

    private static (int Fixed, int From, int To) EdgeSpan(bool x, (int X, int Y) a, (int X, int Y) b) =>
        x ? (a.Y, Math.Min(a.X, b.X), Math.Max(a.X, b.X)) : (a.X, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y));

    private static (int First, int Last, int Step) EdgeRange(HashSet<(int X, int Y)> occupied, bool x, int fixedC, int from, int to, int step)
    {
        int first = occupied.Contains(EdgeCell(x, fixedC, from)) ? from + Math.Min(step, Math.Max(1, to - from - 1)) : from;
        int last = occupied.Contains(EdgeCell(x, fixedC, to)) ? to - 1 : to;
        return (first > last && to > from ? last : first, last, step);
    }

    private static void BlockCellEdge(MapGeometry places, bool alongX, int fixedC, int from, int to, HashSet<(int X, int Y)>? blocked)
    {
        if (blocked is null)
            return;
        for (int p = from; p <= to; p++)
        {
            var c = EdgeCell(alongX, fixedC, p);
            if (places.Contains(c.X, c.Y))
                blocked.Add(c);
        }
    }

    private static (int X, int Y) EdgeCell(bool alongX, int fixedC, int pos) => alongX ? (pos, fixedC) : (fixedC, pos);

    private static PresetUnit? CornerOrPost(Preset kit, (int DX, int DY)? armA, (int DX, int DY)? armB) => (armA, armB) switch
    {
        ({ } a, { } b) when a != b && a != (-b.DX, -b.DY) => (a.DX + b.DX, a.DY + b.DY) switch
        {
            (> 0, > 0) => kit.CornerTop,
            (< 0, > 0) => kit.CornerRight,
            (< 0, < 0) => kit.CornerBottom,
            (> 0, < 0) => kit.CornerLeft,
            _ => null,
        } is { IsEmpty: false } c ? c : null,
        ({ }, null) or (null, { }) => kit.Post,
        _ => null,
    };

    private static (int DX, int DY) Dir((int X, int Y) from, (int X, int Y) to) => (Math.Sign(to.X - from.X), Math.Sign(to.Y - from.Y));

    private static List<(int X, int Y)> OrthoWaypoints((int X, int Y) a, (int X, int Y) b, bool flipBend) =>
        a == b ? [a] : a.X == b.X || a.Y == b.Y ? [a, b] : [a, flipBend ? (a.X, b.Y) : (b.X, a.Y), b];

    private static List<(int X, int Y)> OrthoChain(IReadOnlyList<(int X, int Y)> waypoints, bool closed)
    {
        var result = new List<(int X, int Y)> { waypoints[0] };
        int total = closed ? waypoints.Count : waypoints.Count - 1;
        for (int i = 0; i < total; i++)
        {
            var (cur, next) = (result[^1], waypoints[(i + 1) % waypoints.Count]);
            if (cur == next)
                continue;
            if (cur.X != next.X && cur.Y != next.Y)
                result.Add((next.X, cur.Y));
            if (!closed || i < total - 1)
                result.Add(next);
            else if (result[^1].X != waypoints[0].X && result[^1].Y != waypoints[0].Y)
                result.Add((waypoints[0].X, result[^1].Y));
        }
        for (int i = result.Count - 2; i >= 1; i--)
            if (Dir(result[i - 1], result[i]) == Dir(result[i], result[i + 1]))
                result.RemoveAt(i);
        return result;
    }

    private static void PutUnit(PresetUnit unit, MapGeometry places, int anchorX, int anchorY, List<MapThing> things,
        HashSet<(int X, int Y)>? blocked, bool blockFoot)
    {
        foreach (var piece in unit.Pieces)
        {
            int cx = anchorX + piece.DX, cy = anchorY + piece.DY;
            things.Add(piece.Thing is CoverObject c ? c with { X = cx, Y = cy } : PositionNonCover(piece.Thing, places, cx, cy));
            if (blocked is not null && blockFoot && places.Contains(cx, cy))
                blocked.Add((cx, cy));
        }
        if (blocked is not null)
            foreach (var (dx, dy) in unit.BlockedCells)
                if (places.Contains(anchorX + dx, anchorY + dy))
                    blocked.Add((anchorX + dx, anchorY + dy));
    }

    private static MapThing PositionNonCover(MapThing thing, MapGeometry places, int cx, int cy)
    {
        var (px, py) = places.CellMiddle(cx, cy);
        return thing switch
        {
            SceneObject s => s with { X = cx, Y = cy },
            EffectObject e => e with { X = px, Y = py },
            SoundObject s => s with { X = px, Y = py },
            _ => thing,
        };
    }

    private static PresetPlan Finish(List<MapThing> things, HashSet<(int X, int Y)>? blocked) =>
        new([.. things], blocked is null ? [] : [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
}
