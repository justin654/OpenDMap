using System.Runtime.InteropServices;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The cells in squares of 64 x 64. An edit makes a new grid that shares every square it didn't touch.</summary>
public sealed class CellGrid
{
    public const int ChunkSize = 64;
    private readonly CellChunk[] chunks;

    public int Width { get; }
    public int Height { get; }
    public int ChunkColumns { get; }
    public int ChunkRows { get; }

    private CellGrid(int width, int height, CellChunk[] chunks)
    {
        Width = width;
        Height = height;
        this.chunks = chunks;
        ChunkColumns = Count(width);
        ChunkRows = Count(height);
    }

    private static int Count(int cells) => (cells + ChunkSize - 1) / ChunkSize;
    internal static int IndexIn(int x, int y) => y % ChunkSize * ChunkSize + x % ChunkSize;
    private int ChunkAt(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height ? y / ChunkSize * ChunkColumns + x / ChunkSize
        : throw new ArgumentOutOfRangeException(nameof(x), $"Cell {x}, {y} is not on a map of {Width} x {Height}.");

    public MapCell this[int x, int y] => chunks[ChunkAt(x, y)].Cells[IndexIn(x, y)];
    public CellChunk Chunk(int column, int row) => (uint)column < (uint)ChunkColumns && (uint)row < (uint)ChunkRows
        ? chunks[row * ChunkColumns + column]
        : throw new ArgumentOutOfRangeException(nameof(column), $"There is no square {column}, {row}.");

    public static CellGrid From(int width, int height, ReadOnlySpan<MapCell> cells)
    {
        if (width < 1 || height < 1 || cells.Length != width * height)
            throw new ArgumentException($"{cells.Length} cells don't make a map of {width} x {height}.");
        int columns = Count(width), rows = Count(height);
        var chunks = new CellChunk[columns * rows];
        for (int i = 0; i < chunks.Length; i++)
        {
            int left = i % columns * ChunkSize, top = i / columns * ChunkSize, wide = Math.Min(ChunkSize, width - left),
                high = Math.Min(ChunkSize, height - top);
            var square = new MapCell[ChunkSize * ChunkSize];
            for (int y = 0; y < high; y++)
                cells.Slice((top + y) * width + left, wide).CopyTo(square.AsSpan(y * ChunkSize));
            chunks[i] = new(square, wide, high);
        }
        return new(width, height, chunks);
    }

    /// <summary>All zero.</summary>
    public static CellGrid Empty(int width, int height)
    {
        int columns = Count(width), rows = Count(height);
        var shared = new MapCell[ChunkSize * ChunkSize];
        return new(width, height, [.. Enumerable.Range(0, columns * rows).Select(i => new CellChunk(shared,
            Math.Min(ChunkSize, width - i % columns * ChunkSize), Math.Min(ChunkSize, height - i / columns * ChunkSize)))]);
    }

    public MapCell[] ToArray()
    {
        var cells = new MapCell[Width * Height];
        for (int i = 0; i < chunks.Length; i++)
        {
            int left = i % ChunkColumns * ChunkSize, top = i / ChunkColumns * ChunkSize;
            for (int y = 0; y < chunks[i].Rows; y++)
                chunks[i].Cells.Slice(y * ChunkSize, chunks[i].Columns).CopyTo(cells.AsSpan((top + y) * Width + left));
        }
        return cells;
    }

    public CellWriter Edit() => new(this);

    internal int ChangedChunks(CellGrid other)
    {
        if (ReferenceEquals(this, other))
            return 0;
        if (chunks.Length != other.chunks.Length)
            return chunks.Length;
        int changed = 0;
        for (int i = 0; i < chunks.Length; i++)
            if (!ReferenceEquals(chunks[i], other.chunks[i]))
                changed++;
        return changed;
    }

    internal CellGrid With(MapCell[]?[] replaced)
    {
        CellChunk[]? next = null;
        for (int i = 0; i < chunks.Length; i++)
            if (replaced[i] is { } square && !MemoryMarshal.AsBytes(square.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(chunks[i].Cells)))
                (next ??= [.. chunks])[i] = new(square, chunks[i].Columns, chunks[i].Rows);
        return next is null ? this : new(Width, Height, next);
    }

    internal int ChunkCount => chunks.Length;
    internal (int Chunk, int Index) Find(int x, int y) => (ChunkAt(x, y), IndexIn(x, y));
    internal ReadOnlySpan<MapCell> CellsOf(int chunk) => chunks[chunk].Cells;
}

/// <summary>64 x 64 cells, row by row. At the right and lower edge of a map the cells beyond it are there too, all zero.</summary>
public sealed class CellChunk
{
    private readonly MapCell[] cells;

    internal CellChunk(MapCell[] cells, int columns, int rows)
    {
        this.cells = cells;
        Columns = columns;
        Rows = rows;
        (Low, High) = (short.MaxValue, short.MinValue);
        for (int y = 0; y < rows; y++)
            foreach (var cell in cells.AsSpan(y * CellGrid.ChunkSize, columns))
                (Low, High) = (Math.Min(Low, cell.Height), Math.Max(High, cell.Height));
    }

    public ReadOnlySpan<MapCell> Cells => cells;
    /// <summary>Only of the cells that are on the map.</summary>
    public short Low { get; }
    public short High { get; }
    internal int Columns { get; }
    internal int Rows { get; }
}

public sealed class CellWriter
{
    private CellGrid grid;
    private MapCell[]?[] copies;

    internal CellWriter(CellGrid grid)
    {
        this.grid = grid;
        copies = new MapCell[]?[grid.ChunkCount];
    }

    /// <summary>A square is copied at its first real change.</summary>
    public MapCell this[int x, int y]
    {
        get
        {
            var (chunk, index) = grid.Find(x, y);
            return copies[chunk] is { } copy ? copy[index] : grid.CellsOf(chunk)[index];
        }
        set
        {
            var (chunk, index) = grid.Find(x, y);
            if (copies[chunk] is null && grid.CellsOf(chunk)[index] == value)
                return;
            (copies[chunk] ??= grid.CellsOf(chunk).ToArray())[index] = value;
        }
    }

    /// <summary>The old grid if nothing is different.</summary>
    public CellGrid Done()
    {
        grid = grid.With(copies);
        copies = new MapCell[]?[grid.ChunkCount];
        return grid;
    }
}
