using System.Collections.Immutable;

namespace OpenDMap.Editing;

public readonly record struct PaintPart(int Source, PaintPlane Weight);

/// <summary>
/// The paint of 256 x 256 ground pixels. What the weights of a pixel leave of 255 is the original. Null instead of a tile without parts.
/// </summary>
public sealed record PaintTile(ImmutableArray<PaintPart> Parts);

/// <summary>The ground the paint was made on. <paramref name="PieceSize"/> is 256 if it is blended.</summary>
public sealed record GroundStamp(string Path, bool Blended, int Columns, int Rows, int PieceSize, string Hash)
{
    public bool Fits(GroundStamp other) =>
        (Blended, Columns, Rows, PieceSize) == (other.Blended, other.Columns, other.Rows, other.PieceSize);
}

/// <summary>
/// All paint of a map. It never changes: an edit copies only the rows it touches. Sources are only added while a map is open, so old states
/// stay right.
/// </summary>
public sealed record GroundPaint(GroundStamp Under, ImmutableArray<PaintSource> Sources,
    ImmutableArray<ImmutableArray<PaintTile?>> Tiles, ImmutableArray<ImmutableArray<ushort>> Corners)
{
    /// <summary>What a corner holds: one of these, or <see cref="FirstSource"/> + the index in <see cref="Sources"/>.</summary>
    public const ushort NotPainted = 0, HoleCorner = 1, FirstSource = 2;

    /// <summary>
    /// The water that lies over all this: a paint of its own whose only source is what the water looks like. Null if there is none.
    /// </summary>
    public GroundPaint? Water { get; init; }

    /// <summary>Tiles of 256 pixels from the ground's top left; the last one may hang over.</summary>
    public int Columns => TilesFor(Under.Columns, Under.PieceSize);
    public int Rows => TilesFor(Under.Rows, Under.PieceSize);
    /// <summary>Corners beside each other, 64 pixels apart; 0 for a ground of pieces, which has none.</summary>
    public int CornerColumns => Under.Blended ? 4 * Under.Columns + 1 : 0;
    public int CornerRows => Under.Blended ? 4 * Under.Rows + 1 : 0;

    private static int TilesFor(int pieces, int size) => (pieces * size + PaintPlane.Size - 1) / PaintPlane.Size;

    /// <summary>Null where there is no paint, also outside the ground.</summary>
    public PaintTile? Tile(int column, int row) => (uint)column < (uint)Columns && (uint)row < (uint)Rows ? Tiles[row][column] : null;
    /// <summary>It has paint or water. A tile without can still have painted corners.</summary>
    public bool HasTile(int column, int row) => (Tile(column, row) ?? Water?.Tile(column, row)) is not null;
    /// <summary><see cref="NotPainted"/> outside the ground too.</summary>
    public ushort Corner(int x, int y) => (uint)x < (uint)CornerColumns && (uint)y < (uint)CornerRows ? Corners[y][x] : NotPainted;

    public GroundPaint WithTiles(IReadOnlyCollection<(int Column, int Row, PaintTile? Tile)> changed)
    {
        var tiles = With(Tiles, changed);
        return tiles == Tiles ? this : this with { Tiles = tiles };
    }

    public GroundPaint WithCorners(IReadOnlyCollection<(int X, int Y, ushort Value)> changed)
    {
        var corners = With(Corners, changed);
        return corners == Corners ? this : this with { Corners = corners };
    }

    /// <summary>The same list if nothing is different; rows that nothing changes in are the same rows.</summary>
    private static ImmutableArray<ImmutableArray<T>> With<T>(ImmutableArray<ImmutableArray<T>> rows,
        IReadOnlyCollection<(int X, int Y, T Value)> changed)
    {
        var touched = new Dictionary<int, ImmutableArray<T>.Builder>();
        foreach (var (x, y, value) in changed)
        {
            if (!touched.TryGetValue(y, out var row))
            {
                if (EqualityComparer<T>.Default.Equals(rows[y][x], value))
                    continue;
                touched[y] = row = rows[y].ToBuilder();
            }
            row[x] = value;
        }
        if (touched.Count == 0)
            return rows;
        var next = rows.ToBuilder();
        foreach (var (y, row) in touched)
            next[y] = row.MoveToImmutable();
        return next.MoveToImmutable();
    }

    public static GroundPaint None(GroundStamp under)
    {
        var paint = new GroundPaint(under, [], [], []);
        return paint with
        {
            Tiles = Empty<PaintTile?>(paint.Columns, paint.Rows),
            Corners = Empty<ushort>(paint.CornerColumns, paint.CornerRows),
        };
    }

    private static ImmutableArray<ImmutableArray<T>> Empty<T>(int columns, int rows) =>
        [.. Enumerable.Repeat(ImmutableArray.Create(new T[columns]), rows)];

    /// <summary>Also what the water looks like.</summary>
    internal IEnumerable<PaintSource> AllSources => Sources.Concat(Water?.Sources ?? []);
    public bool IsEmpty => Water is null && !HasCorners && Tiles.All(r => r.All(t => t is null));
    internal bool HasCorners => Corners.Any(r => r.AsSpan().ContainsAnyExcept(NotPainted));
}
