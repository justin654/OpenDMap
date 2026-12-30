namespace OpenDMap.Editing;

/// <summary>
/// A diamond of cells or an upright rectangle, whose soft edge goes inwards. Measured in cells, with up and down counted double.
/// </summary>
internal readonly struct SoftShape
{
    private readonly bool cells, squares;
    private readonly double left, top, wide, high, fade;
    private readonly int full;

    private SoftShape(bool cells, double left, double top, double wide, double high, int soft, int strength, bool squares = false)
    {
        this.cells = cells;
        this.squares = squares;
        this.left = left;
        this.top = top;
        this.wide = wide;
        this.high = high;
        fade = Math.Min(wide, high) / 2 * Math.Clamp(soft, 0, 100) / 100;
        full = TileEdits.MostOf(strength);
    }

    /// <param name="box">The rectangle around the diamond.</param>
    /// <param name="squares">Whole ones, those that have their middle in the diamond.</param>
    public static SoftShape Cells(PixelRect box, int wide, int high, int soft, int strength, bool squares = false) =>
        new(true, box.Left + high * MapGeometry.CellWidth / 2, box.Top, wide, high, squares ? 0 : soft, strength, squares);
    public static SoftShape Whole(PixelRect box, int soft, int strength) =>
        new(false, box.Left, box.Top, (double)box.Width / MapGeometry.CellWidth, (double)box.Height / MapGeometry.CellHeight, soft,
            strength);

    private (double U, double V) Place(double x, double y)
    {
        double across = (x - left) / MapGeometry.CellWidth, down = (y - top) / MapGeometry.CellHeight;
        return cells ? (down + across, down - across) : (across, down);
    }

    private bool Has((double U, double V) at) => at.U >= 0 && at.U < wide && at.V >= 0 && at.V < high;
    public bool Has(double x, double y) => Has(Place(x, y));

    private byte At(double x, double y)
    {
        var at = squares ? Place(GroundColours.MiddleOf(x), GroundColours.MiddleOf(y)) : Place(x, y);
        if (!Has(at))
            return 0;
        if (fade == 0)
            return (byte)full;
        double across = PaintStroke.Smooth(Math.Min(at.U, wide - at.U) / fade);
        double down = PaintStroke.Smooth(Math.Min(at.V, high - at.V) / fade);
        return (byte)(across * down * full + 0.5);
    }

    /// <summary>How strongly it covers each pixel of a tile; 0 where the tile hangs over the ground.</summary>
    public void Cover(GroundStamp under, int column, int row, Span<byte> to)
    {
        const int size = PaintPlane.Size;
        int x0 = column * size, y0 = row * size;
        to.Clear();
        var part = PaintTiles.Part(under, PaintTiles.Everywhere, column, row);
        if (part.Right == 0 || part.Bottom == 0)
            return;
        // where all four ends are full everything between them is
        double right = x0 + part.Right - 0.5, bottom = y0 + part.Bottom - 0.5;
        bool same = At(x0 + 0.5, y0 + 0.5) == full && At(right, y0 + 0.5) == full && At(x0 + 0.5, bottom) == full
            && At(right, bottom) == full;
        for (int y = 0; y < part.Bottom; y++)
            if (same)
                to.Slice(y * size, part.Right).Fill((byte)full);
            else
                for (int x = 0; x < part.Right; x++)
                    to[y * size + x] = At(x0 + x + 0.5, y0 + y + 0.5);
    }
}
