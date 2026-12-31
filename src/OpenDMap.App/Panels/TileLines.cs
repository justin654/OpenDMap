using Avalonia;

namespace OpenDMap.App;

/// <summary>Tiles that belong together.</summary>
/// <param name="AsRows">They have no pictures, so each is only a line with its name.</param>
internal sealed record TilePart(string Name, int Count, bool AsRows = false);

/// <summary>Where the tiles of a <see cref="TileSheet"/> lie. Each part but the first has a head with its name.</summary>
internal sealed class TileLines
{
    public const double Gap = 8, HeadHeight = 24;
    private static readonly Size row = new(210, 24);

    private sealed record Block(string Name, int First, int End, double Head, double Top, Size Tile, double Down, int Columns)
    {
        public int Lines => (End - First + Columns - 1) / Columns;
        public double Bottom => Top + (Lines - 1) * Down + Tile.Height;
        /// <summary>The first line belongs to the head.</summary>
        public double TopOf(int line) => line == 0 ? Head : Top + line * Down;
    }

    private readonly List<Block> blocks = [];

    /// <param name="tile">With a picture.</param>
    public TileLines(IEnumerable<TilePart> parts, double width, Size tile)
    {
        Tile = tile.WithWidth(Math.Min(tile.Width, width));
        foreach (var part in parts.Where(p => p.Count > 0))
        {
            var size = part.AsRows ? row.WithWidth(Math.Min(row.Width, width)) : Tile;
            double head = blocks is [.., var last] ? last.Bottom + Gap : 0;
            blocks.Add(new(part.Name, Count, Count + part.Count, head, blocks.Count == 0 ? 0 : head + HeadHeight, size,
                size.Height + (part.AsRows ? 0 : Gap), Math.Max(1, (int)((width + Gap) / (size.Width + Gap)))));
            Count += part.Count;
        }
    }

    public int Count { get; }
    public Size Tile { get; }
    public double Height => blocks is [.., var last] ? last.Bottom : 0;
    public IEnumerable<(string Name, double Top)> Heads => blocks.Skip(1).Select(b => (b.Name, b.Head));

    /// <summary>Where scrolling can rest, so that no line is cut off above.</summary>
    public IEnumerable<double> Stops => blocks.SelectMany(b => Enumerable.Range(0, b.Lines).Select(b.TopOf));

    public Rect PlaceOf(int number)
    {
        var block = Of(number);
        int at = number - block.First;
        return new(new Point(at % block.Columns * (block.Tile.Width + Gap), block.Top + at / block.Columns * block.Down), block.Tile);
    }

    /// <summary>The top of its line, with the head if that is right above.</summary>
    public double TopOf(int number) => blocks.FirstOrDefault(b => number < b.End) is { } block
        ? block.TopOf((number - block.First) / block.Columns) : 0;

    /// <summary>All in the lines that lie at least partly between these heights.</summary>
    public (int First, int End) Between(double top, double bottom)
    {
        int first = Count, end = 0;
        foreach (var b in blocks.Where(b => b.Bottom > top && b.Top < bottom))
        {
            first = Math.Min(first, b.First + (int)(Math.Max(0, top - b.Top) / b.Down) * b.Columns);
            end = Math.Min(b.End, b.First + (int)Math.Ceiling((bottom - b.Top) / b.Down) * b.Columns);
        }
        return (Math.Min(first, end), end);
    }

    /// <summary>The one below or above, or the last of a line that is shorter. The same if there is no such line.</summary>
    public int Next(int number, bool down)
    {
        int index = blocks.IndexOf(Of(number));
        var block = blocks[index];
        int line = (number - block.First) / block.Columns, column = (number - block.First) % block.Columns;
        if (down ? line + 1 < block.Lines : line > 0)
            line += down ? 1 : -1;
        else if ((index + (down ? 1 : -1)) is var next && next >= 0 && next < blocks.Count)
            (block, line) = (blocks[next], down ? 0 : blocks[next].Lines - 1);
        else
            return number;
        return Math.Min(block.First + line * block.Columns + Math.Min(column, block.Columns - 1), block.End - 1);
    }

    private Block Of(int number) => blocks.First(b => number < b.End);
}
