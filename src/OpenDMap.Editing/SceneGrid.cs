using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>The cells that scenes lay over the map; the last scene wins. In the same squares as <see cref="CellGrid"/>.</summary>
public sealed class SceneGrid
{
    private readonly SceneChunk?[] chunks;
    private readonly int width, height, columns;

    private SceneGrid(int width, int height, int columns, SceneChunk?[] chunks)
    {
        this.width = width;
        this.height = height;
        this.columns = columns;
        this.chunks = chunks;
    }

    /// <summary>
    /// Squares with the same content as in <paramref name="previous"/> are taken over, so what was drawn from them can stay.
    /// </summary>
    public static SceneGrid Build(MapState state, Func<string, SceneFile?> read, SceneGrid? previous)
    {
        const int size = CellGrid.ChunkSize;
        var cells = state.Cells;
        var places = state.Places;
        var made = new (SceneCell[] Cells, bool[] There)?[cells.ChunkColumns * cells.ChunkRows];
        var files = new Dictionary<string, SceneFile?>();
        foreach (var scene in state.Objects.Select(o => o.Thing).OfType<SceneObject>())
        {
            string key = GameText.PathKey(scene.File.Value);
            if (!files.TryGetValue(key, out var file))
                files[key] = file = read(scene.File.Value);
            foreach (var part in file?.Parts ?? [])
                for (int j = 0; j < part.Height; j++)
                    for (int i = 0; i < part.Width; i++)
                    {
                        // the cells of a part run backwards from its own cell
                        int x = scene.X + part.CellX - i, y = scene.Y + part.CellY - j;
                        if (!places.Contains(x, y))
                            continue;
                        var (over, there) = made[y / size * cells.ChunkColumns + x / size]
                            ??= (new SceneCell[size * size], new bool[size * size]);
                        over[CellGrid.IndexIn(x, y)] = part.Cells[j * part.Width + i];
                        there[CellGrid.IndexIn(x, y)] = true;
                    }
        }
        if (previous is not null && (previous.width, previous.height) != (cells.Width, cells.Height))
            previous = null;
        var chunks = new SceneChunk?[made.Length];
        bool same = previous is not null;
        for (int i = 0; i < made.Length; i++)
        {
            if (made[i] is var (over, there))
                chunks[i] = previous?.chunks[i] is { } old && old.Has(over, there) ? old : new(over, there);
            same = same && ReferenceEquals(chunks[i], previous!.chunks[i]);
        }
        return same ? previous! : new(cells.Width, cells.Height, cells.ChunkColumns, chunks);
    }

    /// <summary>Null where no scene lies, and outside the map.</summary>
    public SceneCell? At(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height
        ? chunks[y / CellGrid.ChunkSize * columns + x / CellGrid.ChunkSize]?.At(CellGrid.IndexIn(x, y)) : null;

    public SceneChunk? Chunk(int column, int row) => (uint)column < (uint)columns && (uint)(row * columns + column) < (uint)chunks.Length
        ? chunks[row * columns + column]
        : throw new ArgumentOutOfRangeException(nameof(column), $"There is no square {column}, {row}.");

    public static (SceneCell Cell, bool FromScene) Seen(CellGrid cells, SceneGrid scenes, int x, int y)
    {
        if (scenes.At(x, y) is { } over)
            return (over, true);
        var own = cells[x, y];
        return (new(own.Blocked, own.GroundType, own.Height), false);
    }
}

/// <summary>What scenes lay over 64 x 64 cells, in the order of a <see cref="CellChunk"/>.</summary>
public sealed class SceneChunk
{
    private readonly SceneCell[] cells;
    private readonly bool[] there;

    internal SceneChunk(SceneCell[] cells, bool[] there)
    {
        this.cells = cells;
        this.there = there;
        (Low, High) = (int.MaxValue, int.MinValue);
        for (int i = 0; i < cells.Length; i++)
            if (there[i])
                (Low, High) = (Math.Min(Low, cells[i].Height), Math.Max(High, cells[i].Height));
    }

    public SceneCell? At(int index) => there[index] ? cells[index] : null;
    public int Low { get; }
    public int High { get; }
    internal bool Has(SceneCell[] otherCells, bool[] otherThere) =>
        there.AsSpan().SequenceEqual(otherThere) && cells.AsSpan().SequenceEqual(otherCells);
}
