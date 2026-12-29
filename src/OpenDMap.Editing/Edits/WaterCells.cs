using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// Cells below painted water are blocked, and free again when it goes. <see cref="MapState.Flooded"/> says which ones: a cell that was
/// blocked before stays as it was.
/// </summary>
public static class WaterCells
{
    private const int Across = MapGeometry.CellWidth / 2, Down = MapGeometry.CellHeight / 2;

    /// <summary>Only for the cells whose water is different now.</summary>
    /// <param name="ground">Where it lies on the map.</param>
    /// <param name="block">Whether new water blocks. Cells that water has left are always freed.</param>
    public static MapState Follow(MapState before, MapState after, PixelRect ground, bool block)
    {
        GroundPaint? old = before.Paint?.Water, now = after.Paint?.Water;
        if (ReferenceEquals(old, now))
            return after;
        var cells = after.Cells.Edit();
        var flooded = (after.Flooded ?? CellGrid.Empty(after.Cells.Width, after.Cells.Height)).Edit();
        bool blocked = false;
        foreach (var (x, y, wasWet, isWet) in Changed(old, now, after.Places, ground))
            if (isWet && !wasWet && block && !cells[x, y].IsBlocked)
            {
                cells[x, y] = cells[x, y] with { Blocked = 1 };
                flooded[x, y] = new(1, 0, 0);
                blocked = true;
            }
            else if (!isWet && flooded[x, y].IsBlocked)
            {
                cells[x, y] = cells[x, y] with { Blocked = 0 };
                flooded[x, y] = default;
            }
        return after with { Cells = cells.Done(), Flooded = now is null || !blocked && after.Flooded is null ? null : flooded.Done() };
    }

    private static IEnumerable<(int X, int Y, bool WasWet, bool IsWet)> Changed(GroundPaint? old, GroundPaint? now, MapGeometry places,
        PixelRect ground)
    {
        var any = (now ?? old)!;
        byte[] was = new byte[PaintPlane.Count], wet = new byte[PaintPlane.Count];
        for (int row = 0; row < any.Rows; row++)
        {
            if (old?.Tiles[row] == now?.Tiles[row])
                continue;
            for (int column = 0; column < any.Columns; column++)
            {
                PaintTile? before = old?.Tile(column, row), after = now?.Tile(column, row);
                if (ReferenceEquals(before, after))
                    continue;
                Read(before, was);
                Read(after, wet);
                int left = ground.Left + column * PaintPlane.Size, top = ground.Top + row * PaintPlane.Size;
                foreach (var (x, y, at) in CellsIn(places, left, top))
                    yield return (x, y, was[at] >= 128, wet[at] >= 128);
            }
        }

        static void Read(PaintTile? tile, byte[] to)
        {
            if (tile is null)
                Array.Clear(to);
            else
                tile.Parts[0].Weight.Read(to);
        }
    }

    /// <summary>The cells whose middles lie in a tile, each with the place of its middle there.</summary>
    private static IEnumerable<(int X, int Y, int At)> CellsIn(MapGeometry places, int left, int top)
    {
        var first = places.CellMiddle(0, 0);
        // x - y and x + y of a cell go across and down the screen, and are both even or both odd
        int fromAcross = Up(left - first.X, Across), toAcross = Up(left + PaintPlane.Size - first.X, Across);
        int fromDown = Up(top - first.Y, Down), toDown = Up(top + PaintPlane.Size - first.Y, Down);
        for (int down = fromDown; down < toDown; down++)
            for (int across = fromAcross + ((fromAcross ^ down) & 1); across < toAcross; across += 2)
                if (((across + down) / 2, (down - across) / 2) is var (x, y) && places.Contains(x, y))
                    yield return (x, y, (first.Y + down * Down - top) * PaintPlane.Size + first.X + across * Across - left);

        static int Up(int value, int step) => (int)Math.Ceiling((double)value / step);
    }

    /// <summary>A bit for each cell, row by row, the lowest first.</summary>
    internal static byte[] Pack(CellGrid flooded)
    {
        byte[] bits = new byte[(flooded.Width * flooded.Height + 7) / 8];
        var cells = flooded.ToArray();
        for (int i = 0; i < cells.Length; i++)
            if (cells[i].IsBlocked)
                bits[i / 8] |= (byte)(1 << i % 8);
        return bits;
    }

    /// <summary>Null if it isn't of a map of this size.</summary>
    internal static CellGrid? Read(byte[] bits, int width, int height)
    {
        if (bits.Length != (width * height + 7) / 8)
            return null;
        var cells = new MapCell[width * height];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new((ushort)(bits[i / 8] >> i % 8 & 1), 0, 0);
        return CellGrid.From(width, height, cells);
    }
}
