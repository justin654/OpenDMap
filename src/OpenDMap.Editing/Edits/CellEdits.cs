using OpenDMap.Formats;

namespace OpenDMap.Editing;

public enum CellField { Blocked, Height, GroundType, SurfaceFlag }

/// <param name="Add">The value is added to the present one; for heights only.</param>
public readonly record struct CellChange(CellField Field, int Value, bool Add = false);

/// <summary>An area of cells, both ends included.</summary>
public readonly record struct CellRect(int Left, int Top, int Right, int Bottom);

/// <summary>Edits of cells: from a state to a new one, or the same one if nothing changes.</summary>
public static class CellEdits
{
    /// <summary>A cell that comes twice is still changed once.</summary>
    public static MapState Set(MapState s, IEnumerable<(int X, int Y)> cells, CellChange change)
    {
        var writer = new Writer(s, change);
        foreach (var (x, y) in cells)
            if (s.Places.Contains(x, y))
                writer.Change(x, y);
        return writer.Done();
    }

    public static MapState Area(MapState s, CellRect area, CellChange change)
    {
        area = OnMap(s, area);
        var writer = new Writer(s, change);
        for (int y = area.Top; y <= area.Bottom; y++)
            for (int x = area.Left; x <= area.Right; x++)
                writer.Change(x, y);
        return writer.Done();
    }

    /// <summary>Blocks all cells whose middle has less than half ground; it frees none. Slow; for a background thread.</summary>
    public static MapState BlockHoles(MapState s, GroundPixels pixels, IProgress<double>? progress, CancellationToken stop,
        out int blocked)
    {
        const int half = 128;
        // the free cells by the tile of ground that has their middle; those beside the ground have none
        var free = new Dictionary<(int Column, int Row), List<(int X, int Y, int AlphaAt)>>();
        var holes = new List<(int X, int Y)>();
        for (int y = 0; y < s.Places.Height; y++)
            for (int x = 0; x < s.Places.Width; x++)
            {
                if (s.Cells[x, y].IsBlocked)
                    continue;
                if (pixels.Base.Below(s.Places, x, y) is not var (left, top))
                {
                    holes.Add((x, y));
                    continue;
                }
                var tile = (left / PaintPlane.Size, top / PaintPlane.Size);
                if (!free.TryGetValue(tile, out var cells))
                    free[tile] = cells = [];
                cells.Add((x, y, GroundPixels.AlphaAt(left, top)));
            }
        int done = 0;
        Parallel.ForEach(free, new() { CancellationToken = stop }, () => new byte[PaintPlane.Count * 4], (tile, _, colours) =>
        {
            pixels.Tile(s.Paint, tile.Key.Column, tile.Key.Row, colours);
            byte[]? water = WaterEdits.WeightsOn(s.Paint, tile.Key.Column, tile.Key.Row); // however clear, it is no hole
            var clear = tile.Value.Where(c => colours[c.AlphaAt] < half && !(water?[c.AlphaAt / 4] >= half))
                .Select(c => (c.X, c.Y)).ToList();
            lock (holes)
                holes.AddRange(clear);
            progress?.Report((double)Interlocked.Increment(ref done) / free.Count);
            return colours;
        }, _ => { });
        blocked = holes.Count;
        return Set(s, holes, new(CellField.Blocked, 1));
    }

    /// <summary>
    /// Changes the cell and all that hang together with it, side by side, and have the same value; for Blocked: the same "0 or not".
    /// </summary>
    public static MapState Fill(MapState s, int x, int y, CellChange change)
    {
        if (!s.Places.Contains(x, y))
            return s;
        var cells = s.Cells;
        int width = cells.Width, height = cells.Height, value = Value(cells[x, y]);
        bool[] done = new bool[width * height];
        var writer = new Writer(s, change);
        // where a stretch of a line may start; each stretch is changed in one go and names those above and below it
        var starts = new Stack<(int X, int Y)>([(x, y)]);
        while (starts.TryPop(out var start))
        {
            (x, y) = start;
            if (!Belongs(x, y))
                continue;
            while (Belongs(x - 1, y))
                x--;
            for (bool above = false, below = false; Belongs(x, y); x++)
            {
                done[y * width + x] = true;
                writer.Change(x, y);
                Look(y - 1, ref above);
                Look(y + 1, ref below);
            }
        }
        return writer.Done();

        int Value(MapCell cell) => change.Field switch
        {
            CellField.Blocked => cell.IsBlocked ? 1 : 0,
            CellField.SurfaceFlag => cell.HasSurfaceFlag ? 1 : 0,
            CellField.Height => cell.Height,
            _ => cell.GroundType,
        };

        bool Belongs(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height && !done[y * width + x]
            && Value(cells[x, y]) == value;

        void Look(int row, ref bool before)
        {
            bool now = Belongs(x, row);
            if (now && !before)
                starts.Push((x, row));
            before = now;
        }
    }

    public static MapState Put(MapState s, int left, int top, int width, int height, MapCell[] cells)
    {
        if (cells.Length != width * height)
            throw new ArgumentException($"{cells.Length} cells are not {width} x {height}.");
        var area = OnMap(s, new(left, top, left + width - 1, top + height - 1));
        var writer = s.Cells.Edit();
        for (int y = area.Top; y <= area.Bottom; y++)
            for (int x = area.Left; x <= area.Right; x++)
                writer[x, y] = cells[(y - top) * width + x - left];
        var put = writer.Done();
        return ReferenceEquals(put, s.Cells) ? s : s with { Cells = put };
    }

    /// <summary>The part of an area that is on the map; if there is none, its right or bottom is before its left or top.</summary>
    internal static CellRect OnMap(MapState s, CellRect area) =>
        new(Math.Max(0, area.Left), Math.Max(0, area.Top), Math.Min(s.Cells.Width - 1, area.Right),
            Math.Min(s.Cells.Height - 1, area.Bottom));

    private static MapCell Changed(MapCell cell, CellChange change)
    {
        switch (change.Field)
        {
            case CellField.Blocked when change.Value == 0:
                return cell with { Blocked = (ushort)(cell.Blocked & ~MapCell.BlockedBit) };
            case CellField.Blocked:
                return change.Value == 1 && cell.IsBlocked ? cell
                    : cell with { Blocked = (ushort)(cell.Blocked | Math.Clamp(change.Value, 1, ushort.MaxValue)) };
            case CellField.SurfaceFlag:
                return cell with { Blocked = (ushort)(change.Value == 0 ? cell.Blocked & ~MapCell.SurfaceBit : cell.Blocked | MapCell.SurfaceBit) };
            case CellField.Height:
                long height = (change.Add ? cell.Height : 0) + (long)change.Value;
                return cell with { Height = (short)Math.Clamp(height, short.MinValue, short.MaxValue) };
            default:
                return cell with { GroundType = (ushort)Math.Clamp(change.Value, 0, ushort.MaxValue) };
        }
    }

    /// <summary>Makes one change to many cells. What is blocked or freed by hand no longer belongs to the water.</summary>
    private sealed class Writer(MapState s, CellChange change)
    {
        private readonly CellWriter cells = s.Cells.Edit();
        private readonly CellWriter? flooded = change.Field == CellField.Blocked ? s.Flooded?.Edit() : null;

        public void Change(int x, int y)
        {
            cells[x, y] = Changed(s.Cells[x, y], change);
            flooded?[x, y] = default;
        }

        public MapState Done()
        {
            var (now, left) = (cells.Done(), flooded?.Done() ?? s.Flooded);
            return ReferenceEquals(now, s.Cells) && ReferenceEquals(left, s.Flooded) ? s : s with { Cells = now, Flooded = left };
        }
    }
}
