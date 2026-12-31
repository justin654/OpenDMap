using System.Collections.Immutable;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed record PresetPlan(ImmutableArray<MapThing> Things, ImmutableArray<(int X, int Y)> BlockedCells)
{
    public static readonly PresetPlan Empty = new([], []);
    public bool IsEmpty => Things.IsEmpty && BlockedCells.IsEmpty;
}

/// <summary>
/// Turns a Preset (Prefab or Autotile Kit) and cell coordinates into positioned MapThings and blocked cells.
/// Supports sub-cell pixel-seamless stitching via <see cref="WallJoints"/> for Conquer Online walls and railings whose pixel widths are
/// not integer multiples of 32px, with clean cell-grid fallback when sprite joints are absent.
/// </summary>
public static class KitBuilder
{
    public static PresetPlan BuildPrefab(Preset preset, MapGeometry places, int cellX, int cellY, bool blockCells)
    {
        var things = new List<MapThing>(preset.Prefab.Pieces.Length);
        var blocked = new HashSet<(int X, int Y)>();
        PutUnit(preset.Prefab, places, cellX, cellY, things, blockCells ? blocked : null, blockFoot: preset.Prefab.BlockedCells.IsEmpty);
        return new([.. things], [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
    }

    public static PresetPlan BuildLine(Preset kit, MapGeometry places, (int X, int Y) from, (int X, int Y) to, bool flipBend,
        bool blockCells) =>
        BuildPath(kit, places, OrthoWaypoints([from, to], flipBend), closed: false, blockCells);

    public static PresetPlan BuildPath(Preset kit, MapGeometry places, IReadOnlyList<(int X, int Y)> waypoints, bool closed,
        bool blockCells)
    {
        if (waypoints.Count == 0)
            return PresetPlan.Empty;
        var nodes = OrthoChain(waypoints, closed);
        if (nodes.Count == 1)
        {
            var single = kit.Post ?? kit.AlongY ?? kit.AlongX ?? kit.CornerBottom ?? kit.CornerTop
                ?? (kit.HasFloors ? kit.Floors[0] : null);
            if (single is null)
                return PresetPlan.Empty;
            var oneThings = new List<MapThing>();
            var oneBlocked = new HashSet<(int X, int Y)>();
            PutUnit(single, places, nodes[0].X, nodes[0].Y, oneThings, blockCells ? oneBlocked : null, blockFoot: true);
            return new([.. oneThings], [.. oneBlocked]);
        }

        if (HasPixelJoints(kit))
            return BuildPixelPath(kit, places, nodes, closed, blockCells);

        return BuildCellPath(kit, places, nodes, closed, blockCells);
    }

    public static PresetPlan BuildRoom(Preset kit, MapGeometry places, CellRect rect, bool blockCells)
    {
        int left = Math.Min(rect.Left, rect.Right), right = Math.Max(rect.Left, rect.Right);
        int top = Math.Min(rect.Top, rect.Bottom), bottom = Math.Max(rect.Top, rect.Bottom);

        var things = new List<MapThing>();
        var blocked = new HashSet<(int X, int Y)>();

        if (!kit.HasWalls)
        {
            TileFloors(kit, places, left, top, right, bottom, things, blockCells ? blocked : null);
            return new([.. things], [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
        }

        // Degenerate 1-wide room becomes a straight wall line
        if (left == right || top == bottom)
        {
            var line = BuildLine(kit, places, (left, top), (right, bottom), flipBend: false, blockCells);
            return line;
        }

        if (HasPixelJoints(kit) && kit.AlongX is { Joints: not null } && kit.AlongY is { Joints: not null })
            return BuildPixelRoom(kit, places, left, top, right, bottom, blockCells);

        TileFloors(kit, places, left, top, right, bottom, things, null);
        var perimeter = BuildPath(kit, places, [(left, top), (right, top), (right, bottom), (left, bottom)], closed: true, blockCells);
        things.AddRange(perimeter.Things);
        foreach (var c in perimeter.BlockedCells)
            blocked.Add(c);
        return new([.. things], [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
    }

    /// <summary>Builds a clean 3-bay x 3-bay sample room (or prefab) centered for thumbnails and the Kit Builder dialog.</summary>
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
            mapWidth = Math.Max(4, maxX - minX + 4);
            mapHeight = Math.Max(4, maxY - minY + 4);
            var places = new MapGeometry(mapWidth, mapHeight);
            var plan = BuildPrefab(preset, places, 2 - minX, 2 - minY, blockCells: false);
            return [.. plan.Things.OfType<MapObject>()];
        }

        // If only 1 wall direction exists (no partner yet), preview a crisp 3-segment straight wall line instead of floating posts!
        bool hasX = preset.AlongX is { IsEmpty: false }, hasY = preset.AlongY is { IsEmpty: false };
        if (hasX ^ hasY)
        {
            int step = Math.Max(1, hasX ? preset.StepX : preset.StepY);
            int span = step * 3;
            mapWidth = span + 8;
            mapHeight = span + 8;
            var linePlaces = new MapGeometry(mapWidth, mapHeight);
            var line = hasX
                ? BuildLine(preset, linePlaces, (3, mapHeight / 2), (3 + span, mapHeight / 2), false, false)
                : BuildLine(preset, linePlaces, (mapWidth / 2, 3), (mapWidth / 2, 3 + span), false, false);
            return [.. line.Things.OfType<MapObject>()];
        }

        int strideX = EffectiveStridePx(preset.AlongX, preset.StepX);
        int strideY = EffectiveStridePx(preset.AlongY, preset.StepY);
        int bays = Math.Max(strideX, strideY) >= 180 ? 2 : 3;
        int cellsX = Math.Max(2, (int)Math.Round(bays * strideX / 32.0));
        int cellsY = Math.Max(2, (int)Math.Round(bays * strideY / 32.0));
        mapWidth = cellsX + 10;
        mapHeight = cellsY + 10;
        var roomPlaces = new MapGeometry(mapWidth, mapHeight);
        var room = BuildRoom(preset, roomPlaces, new(4, 4, 4 + cellsX, 4 + cellsY), blockCells: false);
        return [.. room.Things.OfType<MapObject>()];
    }

    private static bool HasPixelJoints(Preset kit) =>
        kit.AlongX?.Joints is not null || kit.AlongY?.Joints is not null;

    private static int EffectiveStridePx(PresetUnit? unit, int stepCells)
    {
        int clampedStep = Math.Max(1, stepCells);
        if (unit?.Joints is not { } j)
            return clampedStep * 32;
        int naturalStride = j.EffectiveStridePx;
        int defaultStep = Math.Max(1, (int)Math.Round(naturalStride / 32.0));
        // Honor user's manual Step box override when changed away from the sprite's natural cell step
        return clampedStep != defaultStep ? clampedStep * 32 : naturalStride;
    }

    private static PresetPlan BuildPixelRoom(Preset kit, MapGeometry places, int left, int top, int right, int bottom, bool blockCells)
    {
        var slash = kit.AlongY!;
        var back = kit.AlongX!;
        var sj = slash.Joints!.Value;
        var bj = back.Joints!.Value;

        int strideY = EffectiveStridePx(slash, kit.StepY);
        int strideX = EffectiveStridePx(back, kit.StepX);

        int countY = Math.Max(1, (int)Math.Round((bottom - top) * 32.0 / strideY));
        int countX = Math.Max(1, (int)Math.Round((right - left) * 32.0 / strideX));

        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;

        var pTop = places.CellMiddle(left, top);
        (double X, double Y) slashStart = (pTop.X, pTop.Y);
        (double X, double Y) backStart = (pTop.X, pTop.Y);
        double topLeftArmPx = 0.0, topRightArmPx = 0.0;

        // Optional Top corner (∧): enforce exact 2:1 isometric ground vectors from pTop so left & right arms stay on true grid lines
        if (kit.CornerTop is { IsEmpty: false, Joints: { } tc })
        {
            double apexX = (tc.LeftX + tc.RightX) * 0.5;
            double apexY = (tc.LeftY + tc.RightY) * 0.5 - (tc.RightX - tc.LeftX) * 0.25;
            double tlX = pTop.X - apexX, tlY = pTop.Y - apexY;
            PutUnitAtWorldTL(kit.CornerTop, places, tlX, tlY, pTop.X, pTop.Y - 2, things, blocked);
            topLeftArmPx = Math.Max(0, apexX - tc.LeftX);
            topRightArmPx = Math.Max(0, tc.RightX - apexX);
            slashStart = (pTop.X - topLeftArmPx, pTop.Y + topLeftArmPx * 0.5);
            backStart = (pTop.X + topRightArmPx, pTop.Y + topRightArmPx * 0.5);
        }

        double sStepX = -strideY, sStepY = strideY * 0.5;
        double bStepX = strideX, bStepY = strideX * 0.5;

        // 1. Top-Left '/' wall (pTop -> pLeft)
        for (int k = 0; k < countY; k++)
        {
            double jx = slashStart.X + k * sStepX, jy = slashStart.Y + k * sStepY;
            double tlX = jx - sj.RightX, tlY = jy - sj.RightY;
            double midX = jx + sStepX * 0.5, midY = jy + sStepY * 0.5;
            PutUnitAtWorldTL(slash, places, tlX, tlY, midX, midY, things, blocked);
            BlockGroundSegment(places, jx, jy, jx + sStepX, jy + sStepY, blocked);
        }
        double totalSlashPx = topLeftArmPx + countY * strideY;
        var pLeft = (X: pTop.X - totalSlashPx, Y: pTop.Y + totalSlashPx * 0.5);

        // 2. Top-Right '\' wall (pTop -> pRight)
        for (int k = 0; k < countX; k++)
        {
            double jx = backStart.X + k * bStepX, jy = backStart.Y + k * bStepY;
            double tlX = jx - bj.LeftX, tlY = jy - bj.LeftY;
            double midX = jx + bStepX * 0.5, midY = jy + bStepY * 0.5;
            PutUnitAtWorldTL(back, places, tlX, tlY, midX, midY, things, blocked);
            BlockGroundSegment(places, jx, jy, jx + bStepX, jy + bStepY, blocked);
        }
        double totalBackPx = topRightArmPx + countX * strideX;
        var pRight = (X: pTop.X + totalBackPx, Y: pTop.Y + totalBackPx * 0.5);

        // True geometric bottom vertex of the isometric parallelogram!
        var pBottom = (X: pTop.X - totalSlashPx + totalBackPx, Y: pTop.Y + (totalSlashPx + totalBackPx) * 0.5);

        // Optional Left (<) & Right (>) corners
        double leftCornerBackArmPx = 0.0;
        if (kit.CornerLeft is { IsEmpty: false, Joints: { } lc })
        {
            double tlX = pLeft.X - lc.LeftX, tlY = pLeft.Y - lc.LeftY;
            PutUnitAtWorldTL(kit.CornerLeft, places, tlX, tlY, pLeft.X, pLeft.Y, things, blocked);
            leftCornerBackArmPx = Math.Max(0, lc.RightX - lc.LeftX);
        }

        double rightCornerSlashArmPx = 0.0;
        if (kit.CornerRight is { IsEmpty: false, Joints: { } rc })
        {
            double tlX = pRight.X - rc.RightX, tlY = pRight.Y - rc.RightY;
            PutUnitAtWorldTL(kit.CornerRight, places, tlX, tlY, pRight.X, pRight.Y, things, blocked);
            rightCornerSlashArmPx = Math.Max(0, rc.RightX - rc.LeftX);
        }

        // 3. Bottom-Left '\' wall (pLeft -> pBottom), stepping by exact strideX and telescoping the final segment cleanly onto pBottom!
        double spanBackPx = Math.Max(0, totalBackPx - leftCornerBackArmPx);
        int botCountX = spanBackPx < strideX * 0.35 ? 0 : Math.Max(1, (int)Math.Ceiling(spanBackPx / strideX - 0.15));
        var botBackStart = (X: pLeft.X + leftCornerBackArmPx, Y: pLeft.Y + leftCornerBackArmPx * 0.5);
        for (int k = 0; k < botCountX; k++)
        {
            double offsetPx = (k == botCountX - 1 && spanBackPx >= strideX) ? spanBackPx - strideX : k * (double)strideX;
            double jx = botBackStart.X + offsetPx, jy = botBackStart.Y + offsetPx * 0.5;
            double tlX = jx - bj.LeftX, tlY = jy - bj.LeftY;
            double midX = jx + strideX * 0.5, midY = jy + strideX * 0.25 + 4.0;
            PutUnitAtWorldTL(back, places, tlX, tlY, midX, midY, things, blocked);
            BlockGroundSegment(places, jx, jy, jx + strideX, jy + strideX * 0.5, blocked);
        }

        // 4. Bottom-Right '/' wall (pRight -> pBottom), stepping by exact strideY and telescoping the final segment cleanly onto pBottom!
        double spanSlashPx = Math.Max(0, totalSlashPx - rightCornerSlashArmPx);
        int botCountY = spanSlashPx < strideY * 0.35 ? 0 : Math.Max(1, (int)Math.Ceiling(spanSlashPx / strideY - 0.15));
        var botSlashStart = (X: pRight.X - rightCornerSlashArmPx, Y: pRight.Y + rightCornerSlashArmPx * 0.5);
        for (int k = 0; k < botCountY; k++)
        {
            double offsetPx = (k == botCountY - 1 && spanSlashPx >= strideY) ? spanSlashPx - strideY : k * (double)strideY;
            double jx = botSlashStart.X - offsetPx, jy = botSlashStart.Y + offsetPx * 0.5;
            double tlX = jx - sj.RightX, tlY = jy - sj.RightY;
            double midX = jx - strideY * 0.5, midY = jy + strideY * 0.25 + 4.0;
            PutUnitAtWorldTL(slash, places, tlX, tlY, midX, midY, things, blocked);
            BlockGroundSegment(places, jx, jy, jx - strideY, jy + strideY * 0.5, blocked);
        }

        // Optional Bottom corner (∨) anchored directly at pBottom
        if (kit.CornerBottom is { IsEmpty: false, Joints: { } bc })
        {
            double nadirX = (bc.LeftX + bc.RightX) * 0.5;
            double nadirY = (bc.LeftY + bc.RightY) * 0.5 + (bc.RightX - bc.LeftX) * 0.25;
            double tlX = pBottom.X - nadirX, tlY = pBottom.Y - nadirY;
            double bLeft = Math.Max(0, nadirX - bc.LeftX), bRight = Math.Max(0, bc.RightX - nadirX);
            PutUnitAtWorldTL(kit.CornerBottom, places, tlX, tlY, pBottom.X, pBottom.Y + 8.0, things, blocked);
            BlockGroundSegment(places, pBottom.X - bLeft, pBottom.Y - bLeft * 0.5, pBottom.X + bRight, pBottom.Y - bRight * 0.5, blocked);
        }

        // Tile interior floors up to the snapped cell bounds
        var endBottomCell = places.CellAt(pBottom.X, pBottom.Y);
        var floorThings = new List<MapThing>();
        TileFloors(kit, places, left, top, Math.Max(left + 1, endBottomCell.X), Math.Max(top + 1, endBottomCell.Y), floorThings, null);
        floorThings.AddRange(things);

        return new([.. floorThings], blocked is null ? [] : [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
    }

    private static PresetPlan BuildPixelPath(Preset kit, MapGeometry places, List<(int X, int Y)> nodes, bool closed, bool blockCells)
    {
        var things = new List<MapThing>();
        var blocked = blockCells ? new HashSet<(int X, int Y)>() : null;
        int legCount = closed ? nodes.Count : nodes.Count - 1;
        int vertexCount = nodes.Count;

        // Track snapped pixel coordinates of each vertex so consecutive legs chain with zero pixel gap!
        var vertexPx = new (double X, double Y)[vertexCount];
        for (int i = 0; i < vertexCount; i++)
        {
            var m = places.CellMiddle(nodes[i].X, nodes[i].Y);
            vertexPx[i] = (m.X, m.Y);
        }

        for (int i = 0; i < legCount; i++)
        {
            var a = nodes[i];
            int nextIdx = (i + 1) % vertexCount;
            var b = nodes[nextIdx];
            if (a == b)
                continue;

            bool alongX = a.Y == b.Y;
            int dirSign = alongX ? Math.Sign(b.X - a.X) : Math.Sign(b.Y - a.Y);
            var unit = alongX ? kit.AlongX : kit.AlongY;

            if (unit is not { IsEmpty: false, Joints: { } j })
            {
                // Fallback to cell placement along this single leg if only the perpendicular slot has pixel joints
                PlaceCellEdge(kit, places, a, b, [], [], things, blocked);
                continue;
            }

            int stride = EffectiveStridePx(unit, alongX ? kit.StepX : kit.StepY);
            int spanCells = alongX ? Math.Abs(b.X - a.X) : Math.Abs(b.Y - a.Y);
            int count = Math.Max(1, (int)Math.Round(spanCells * 32.0 / stride));

            var startPt = vertexPx[i];
            // Step vector in world pixels along this leg's direction
            double stepX = alongX ? dirSign * stride : -dirSign * stride;
            double stepY = alongX ? dirSign * stride * 0.5 : dirSign * stride * 0.5;

            for (int k = 0; k < count; k++)
            {
                double j0x = startPt.X + k * stepX, j0y = startPt.Y + k * stepY;
                double j1x = j0x + stepX, j1y = j0y + stepY;
                // Anchor the top-most / upstream joint of the sprite to min-Y end of [j0, j1]
                var (upX, upY) = dirSign > 0 ? (j0x, j0y) : (j1x, j1y);
                double tlX = alongX ? upX - j.LeftX : upX - j.RightX;
                double tlY = alongX ? upY - j.LeftY : upY - j.RightY;
                PutUnitAtWorldTL(unit, places, tlX, tlY, (j0x + j1x) * 0.5, (j0y + j1y) * 0.5, things, blocked);
                BlockGroundSegment(places, j0x, j0y, j1x, j1y, blocked);
            }

            if (!closed || nextIdx != 0)
                vertexPx[nextIdx] = (startPt.X + count * stepX, startPt.Y + count * stepY);
        }

        // Place optional open-end Posts at the 2 open endpoints of a non-closed path
        if (!closed && kit.Post is { IsEmpty: false })
        {
            var startCell = places.CellAt(vertexPx[0].X, vertexPx[0].Y);
            var endCell = places.CellAt(vertexPx[^1].X, vertexPx[^1].Y);
            PutUnit(kit.Post, places, startCell.X, startCell.Y, things, blocked, blockFoot: true);
            if (endCell != startCell)
                PutUnit(kit.Post, places, endCell.X, endCell.Y, things, blocked, blockFoot: true);
        }

        return new([.. things], blocked is null ? [] : [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
    }

    private static void PutUnitAtWorldTL(PresetUnit unit, MapGeometry places, double primaryTLX, double primaryTLY,
        double sortWorldX, double sortWorldY, List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (unit.Pieces.IsDefaultOrEmpty)
            return;
        var (cx, cy) = places.CellAt(sortWorldX, sortWorldY);
        var cellMid = places.CellMiddle(cx, cy);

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
                int offX = (int)Math.Round(cellMid.X - tlX);
                int offY = (int)Math.Round(cellMid.Y - tlY);
                things.Add(c with
                {
                    X = cx,
                    Y = cy,
                    BaseWidth = 1,
                    BaseHeight = 1,
                    OffsetX = offX,
                    OffsetY = offY,
                });
            }
            else
            {
                int px = cx + piece.DX, py = cy + piece.DY;
                var (wx, wy) = places.CellMiddle(px, py);
                MapThing positioned = piece.Thing switch
                {
                    SceneObject s => s with { X = px, Y = py },
                    EffectObject e => e with { X = wx, Y = wy },
                    SoundObject s => s with { X = wx, Y = wy },
                    _ => piece.Thing,
                };
                things.Add(positioned);
            }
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

    private static void TileFloors(Preset kit, MapGeometry places, int left, int top, int right, int bottom,
        List<MapThing> things, HashSet<(int X, int Y)>? blocked)
    {
        if (!kit.HasFloors)
            return;
        PresetUnit[] floors = [.. kit.Floors.Where(f => !f.IsEmpty)];
        int sx = Math.Max(1, kit.FloorStepX), sy = Math.Max(1, kit.FloorStepY);
        for (int y = top, iy = 0; y <= bottom; y += sy, iy++)
            for (int x = left, ix = 0; x <= right; x += sx, ix++)
            {
                var floor = floors[(ix + iy) % floors.Length];
                PutUnit(floor, places, x, y, things, blocked, blockFoot: false);
            }
    }

    private static PresetPlan BuildCellPath(Preset kit, MapGeometry places, List<(int X, int Y)> nodes, bool closed, bool blockCells)
    {
        var things = new List<MapThing>();
        var blocked = new HashSet<(int X, int Y)>();
        var occupiedCorners = new HashSet<(int X, int Y)>();
        int legCount = closed ? nodes.Count : nodes.Count - 1;
        int vertexCount = nodes.Count;

        // 1. Place dedicated corners at 90° bends, and Post ONLY at open endpoints (never substitute Post at 90° bends!)
        for (int i = 0; i < vertexCount; i++)
        {
            bool hasPrev = closed || i > 0;
            bool hasNext = closed || i < vertexCount - 1;
            var here = nodes[i];
            (int DX, int DY)? armA = hasPrev ? Dir(here, nodes[(i - 1 + vertexCount) % vertexCount]) : null;
            (int DX, int DY)? armB = hasNext ? Dir(here, nodes[(i + 1) % vertexCount]) : null;

            PresetUnit? corner = (armA, armB) switch
            {
                ({ } a, { } b) when a != b && a != (-b.DX, -b.DY) => CornerFor(kit, a, b),
                ({ }, null) or (null, { }) => kit.Post,
                _ => null,
            };
            if (corner is { IsEmpty: false })
            {
                occupiedCorners.Add(here);
                PutUnit(corner, places, here.X, here.Y, things, blockCells ? blocked : null, blockFoot: true);
            }
        }

        // 2. Place straight wall segments along each orthogonal leg
        var placedSegments = new HashSet<(bool AlongX, int X, int Y)>();
        for (int i = 0; i < legCount; i++)
        {
            var a = nodes[i];
            var b = nodes[(i + 1) % vertexCount];
            if (a == b)
                continue;
            PlaceCellEdge(kit, places, a, b, occupiedCorners, placedSegments, things, blockCells ? blocked : null);
        }

        return new([.. things], [.. blocked.OrderBy(c => c.Y).ThenBy(c => c.X)]);
    }

    private static void PlaceCellEdge(Preset kit, MapGeometry places, (int X, int Y) a, (int X, int Y) b,
        HashSet<(int X, int Y)> occupiedCorners, HashSet<(bool, int, int)> placedSegments, List<MapThing> things,
        HashSet<(int X, int Y)>? blocked)
    {
        bool alongX = a.Y == b.Y;
        var unit = alongX ? (kit.AlongX ?? kit.Post) : (kit.AlongY ?? kit.Post);
        int step = Math.Max(1, alongX ? kit.StepX : kit.StepY);
        int from = alongX ? Math.Min(a.X, b.X) : Math.Min(a.Y, b.Y);
        int to = alongX ? Math.Max(a.X, b.X) : Math.Max(a.Y, b.Y);

        if (blocked is not null)
            for (int pos = from; pos <= to; pos++)
            {
                var cell = alongX ? (pos, a.Y) : (a.X, pos);
                if (places.Contains(cell.Item1, cell.Item2))
                    blocked.Add(cell);
            }

        if (unit is null || unit.IsEmpty)
            return;

        var startCell = alongX ? (from, a.Y) : (a.X, from);
        var endCell = alongX ? (to, a.Y) : (a.X, to);
        int first = occupiedCorners.Contains(startCell) ? from + Math.Min(step, Math.Max(1, to - from - 1)) : from;
        int last = occupiedCorners.Contains(endCell) ? to - 1 : to;
        if (first > last && to > from)
            first = last;

        for (int pos = first; pos <= last; pos += step)
        {
            var (cx, cy) = alongX ? (pos, a.Y) : (a.X, pos);
            if (placedSegments.Add((alongX, cx, cy)))
                PutUnit(unit, places, cx, cy, things, blocked, blockFoot: false);
        }
    }

    /// <summary>Matches the two arm unit vectors leaving a vertex to a dedicated isometric corner slot (never substituting Post).</summary>
    private static PresetUnit? CornerFor(Preset kit, (int DX, int DY) armA, (int DX, int DY) armB)
    {
        int sumX = armA.DX + armB.DX, sumY = armA.DY + armB.DY;
        var specific = (sumX, sumY) switch
        {
            (> 0, > 0) => kit.CornerTop,
            (< 0, > 0) => kit.CornerRight,
            (< 0, < 0) => kit.CornerBottom,
            (> 0, < 0) => kit.CornerLeft,
            _ => null,
        };
        return specific is { IsEmpty: false } ? specific : null;
    }

    private static (int DX, int DY) Dir((int X, int Y) from, (int X, int Y) to) =>
        (Math.Sign(to.X - from.X), Math.Sign(to.Y - from.Y));

    private static List<(int X, int Y)> OrthoWaypoints(IReadOnlyList<(int X, int Y)> pair, bool flipBend)
    {
        var (a, b) = (pair[0], pair[1]);
        if (a.X == b.X || a.Y == b.Y)
            return a == b ? [a] : [a, b];
        var bend = flipBend ? (a.X, b.Y) : (b.X, a.Y);
        return [a, bend, b];
    }

    private static List<(int X, int Y)> OrthoChain(IReadOnlyList<(int X, int Y)> waypoints, bool closed)
    {
        var result = new List<(int X, int Y)> { waypoints[0] };
        int total = closed ? waypoints.Count : waypoints.Count - 1;
        for (int i = 0; i < total; i++)
        {
            var cur = result[^1];
            var next = waypoints[(i + 1) % waypoints.Count];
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
            var (px, py) = places.CellMiddle(cx, cy);
            MapThing positioned = piece.Thing switch
            {
                CoverObject c => c with { X = cx, Y = cy },
                SceneObject s => s with { X = cx, Y = cy },
                EffectObject e => e with { X = px, Y = py },
                SoundObject s => s with { X = px, Y = py },
                _ => piece.Thing,
            };
            things.Add(positioned);
            if (blocked is not null && blockFoot && places.Contains(cx, cy))
                blocked.Add((cx, cy));
        }
        if (blocked is not null)
            foreach (var (dx, dy) in unit.BlockedCells)
                if (places.Contains(anchorX + dx, anchorY + dy))
                    blocked.Add((anchorX + dx, anchorY + dy));
    }
}
