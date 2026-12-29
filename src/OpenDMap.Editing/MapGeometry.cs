using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>In map pixels; right and bottom are just outside.</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;

    internal PixelRect RelativeTo(PixelRect other) => new(Left - other.Left, Top - other.Top, Right - other.Left, Bottom - other.Top);
}

public readonly record struct Footprint(int Left, int Top, int Right, int Bottom)
{
    public int Front => Right + Bottom;
}

/// <summary>
/// Where cells are in map pixels. Cell (0, 0) is at the top middle; x runs down to the right, y down to the left. See
/// docs/formats/places.md.
/// </summary>
public readonly record struct MapGeometry(int Width, int Height)
{
    public const int CellWidth = 64, CellHeight = 32;

    public int PixelWidth => Width * CellWidth;
    public int PixelHeight => Height * CellHeight;
    public bool Contains(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    public (int X, int Y) CellMiddle(int x, int y) => (PixelWidth / 2 + (x - y) * CellWidth / 2, CellHeight / 2 + (x + y) * CellHeight / 2);

    /// <summary>It may lie outside the map.</summary>
    public (int X, int Y) CellAt(double x, double y)
    {
        double across = (x - PixelWidth / 2) / CellWidth, down = y / CellHeight;
        return ((int)Math.Floor(down + across), (int)Math.Floor(down - across));
    }

    public PixelRect Place(CoverObject picture, (int Width, int Height) size)
    {
        var (x, y) = CellMiddle(picture.X, picture.Y);
        int left = x - picture.OffsetX, top = y - picture.OffsetY;
        return new(left, top, left + size.Width, top + size.Height);
    }

    /// <summary>A ground lies with its middle on the middle of the cells.</summary>
    public PixelRect GroundPlace(int columns, int rows, int size)
    {
        const int half = CellHeight / 2;
        int width = columns * size, height = rows * size;
        int left = PixelWidth / 2 - width / 2, top = half + PixelHeight / 2 - height / 2 - (Height % 2 == 0 ? half : 0);
        return new(left, top, left + width, top + height);
    }

    /// <summary>A picture's base runs backwards from its own cell.</summary>
    public static Footprint Feet(CoverObject picture) => Feet(picture.X, picture.Y, picture.BaseWidth, picture.BaseHeight);
    public static Footprint Feet(SceneObject scene, ScenePart part) =>
        Feet(scene.X + part.CellX, scene.Y + part.CellY, part.Width, part.Height);
    private static Footprint Feet(int x, int y, int width, int height) =>
        new(x - Math.Max(1, width) + 1, y - Math.Max(1, height) + 1, x, y);

    /// <summary>
    /// For maps that aren't in the client's list: a ground covers at least about half of the cells' width or height, so if small pieces
    /// reach that far they are small. Right for 357 of the 358 maps in the lists of 5517 and 7878.
    /// </summary>
    public int GuessPieceSize(GroundFile? ground) =>
        ground is not PieceGround || Math.Max((double)ground.Columns * 128 / PixelWidth, (double)ground.Rows * 128 / PixelHeight) > 0.49
            ? 128 : 256;
}
