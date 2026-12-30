using System.Collections.Immutable;
using OpenDMap.Editing;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>
/// Pictures of a ground's tiles with their paint, made in the background, with levels as in <see cref="PictureStore"/>. A tile keeps its
/// old picture until the new one is there. For the drawing thread; first <see cref="Ask"/>, then the rest.
/// </summary>
public sealed partial class TileStore : IDisposable
{
    private const int Size = PaintPlane.Size;
    /// <summary>From this level on pictures are never dropped: when the view jumps they are shown until the fine ones come.</summary>
    private const int Coarse = 4;

    /// <param name="pixels">Of the whole ground, or of the part that is shown.</param>
    /// <param name="corners">Those of a block and around it, or none if no corner of its own is painted.</param>
    /// <param name="numbering">Which sources the numbers in the corners mean.</param>
    /// <param name="water">Null and empty where there is none.</param>
    private sealed class Look(GroundPixels pixels, PaintTile? tile, ushort[] corners, int numbering,
        (PaintTile? Tile, PaintSource[] Looks) water)
    {
        public bool Is(GroundPixels otherPixels, PaintTile? otherTile, ReadOnlySpan<ushort> otherCorners, int otherNumbering,
            (PaintTile? Tile, PaintSource[] Looks) otherWater) =>
            ReferenceEquals(pixels, otherPixels) && ReferenceEquals(tile, otherTile)
            && ReferenceEquals(water.Tile, otherWater.Tile) && water.Looks.AsSpan().SequenceEqual(otherWater.Looks)
            && otherCorners.SequenceEqual(corners) && (numbering == otherNumbering || tile is null && corners.Length == 0);
    }

    private sealed class Entry(int column, int row)
    {
        public int Column => column;
        public int Row => row;
        /// <summary>By level, all of the look that is shown now.</summary>
        public readonly SKImage?[] Images = new SKImage?[PictureStore.Levels];
        public Look? Shown, Wanted;
        /// <summary>Nothing is to be seen on it, so it has no pictures.</summary>
        public bool Clear;
        public (Look Look, int Level, SKImage? Image)? Arrived;
        public bool Working;
        public long Frame, Change = -1;
        /// <summary>A file was in use; when it is tried again, in milliseconds.</summary>
        public long Again;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<(int Column, int Row), Entry> entries = [];
    private readonly Mosaic mosaic = new();
    private Queue<Entry> queue = [];
    private List<Entry> seen = [];
    private GroundPixels? pixels;
    private GroundPaint? paint;
    private MapWindow window;
    private PixelRect place;
    /// <summary>The longest list of sources in this numbering.</summary>
    private ImmutableArray<PaintSource> sources = [];
    private int numbering, level, workers;
    private long frame, change, bytes;
    private bool closed;

    public bool Wait { get; init; }
    public long Budget { get; init; } = 384L << 20;
    public int Workers { get; init; } = Math.Max(1, Environment.ProcessorCount * 5 / 8);
    internal int Pause { get; init; } = 1000;
    /// <summary>Raised on a background thread.</summary>
    public event Action? Loaded;
    public bool Busy
    {
        get
        {
            lock (gate)
                return workers > 0;
        }
    }
    public long Bytes
    {
        get
        {
            lock (gate)
                return bytes;
        }
    }

    /// <summary>What isn't in view any more isn't made.</summary>
    /// <param name="onlyPainted">And the shores of a part of the ground. The rest is drawn piece by piece.</param>
    /// <param name="hand">The ground pixel that the user looks at; tiles near it are made first. Null takes the middle of the view.</param>
    public void Ask(GroundPixels pixels, GroundPaint? paint, MapWindow window, PixelRect ground, bool onlyPainted = false,
        (double X, double Y)? hand = null)
    {
        lock (gate)
        {
            if (!ReferenceEquals(pixels.Whole, this.pixels?.Whole))
                Forget();
            if (!ReferenceEquals(paint, this.paint) || !ReferenceEquals(pixels, this.pixels))
            {
                change++;
                Number(paint?.Sources ?? []);
            }
            this.pixels = pixels;
            this.paint = paint;
            this.window = window;
            place = ground;
            level = PictureStore.LevelFor(window.Zoom);
            frame++;
            seen = [];
            foreach (var at in InView())
                if (!onlyPainted || paint?.HasTile(at.Column, at.Row) == true || pixels.HasShore(at.Column, at.Row))
                    seen.Add(See(at));
                else if (entries.GetValueOrDefault(at) is { } bare)
                    Empty(bare); // or the next paint would first show the last one again
            long now = Environment.TickCount64;
            var missing = seen.Where(e => !Has(e) && now >= e.Again).ToList();
            if (missing.Count > 0)
            {
                var (x, y) = hand ?? ((window.X + window.Right) / 2 - ground.Left, (window.Y + window.Bottom) / 2 - ground.Top);
                missing = [.. missing.OrderBy(e => double.Hypot(e.Column + 0.5 - x / Size, e.Row + 0.5 - y / Size))];
            }
            queue = new(missing);
            if (!Wait)
                for (int wanted = Math.Min(Workers, queue.Count); workers < wanted; workers++)
                    ThreadPool.UnsafeQueueUserWorkItem(_ => Work(), null);
            else
                workers = Math.Min(Workers, queue.Count);
        }
        if (Wait)
        {
            Parallel.For(0, workers, _ => Work());
            lock (gate)
                seen.ForEach(TakeIn);
        }
        MakeRoom();
    }

    /// <summary>New sources mostly come after the old ones. But one that comes after Undo gets the number of the one taken back.</summary>
    private void Number(ImmutableArray<PaintSource> now)
    {
        int both = Math.Min(now.Length, sources.Length);
        bool same = now.AsSpan(0, both).SequenceEqual(sources.AsSpan(0, both));
        if (!same)
            numbering++;
        if (!same || now.Length > both)
            sources = now;
    }

    private (int Columns, int Rows) Tiles => ((place.Right - place.Left + Size - 1) / Size, (place.Bottom - place.Top + Size - 1) / Size);

    /// <summary>One more on each side than is seen, for when the view moves.</summary>
    private IEnumerable<(int Column, int Row)> InView()
    {
        int left = (int)Math.Floor((window.X - place.Left) / Size) - 1, right = (int)Math.Floor((window.Right - place.Left) / Size) + 1;
        int top = (int)Math.Floor((window.Y - place.Top) / Size) - 1, bottom = (int)Math.Floor((window.Bottom - place.Top) / Size) + 1;
        var (columns, rows) = Tiles;
        for (int row = Math.Max(0, top); row <= Math.Min(rows - 1, bottom); row++)
            for (int column = Math.Max(0, left); column <= Math.Min(columns - 1, right); column++)
                yield return (column, row);
    }

    private Entry See((int Column, int Row) at)
    {
        if (!entries.TryGetValue(at, out var entry))
            entries[at] = entry = new(at.Column, at.Row);
        TakeIn(entry);
        entry.Frame = frame;
        if (entry.Change != change)
        {
            entry.Change = change;
            const int wide = 7; // the 5 x 5 corners of a block and those around them
            Span<ushort> corners = stackalloc ushort[wide * wide];
            bool any = false;
            for (int i = 0; paint?.Under.Blended == true && i < corners.Length; i++)
            {
                corners[i] = paint.Corner(at.Column * 4 + i % wide - 1, at.Row * 4 + i / wide - 1);
                any |= corners[i] != GroundPaint.NotPainted && i % wide is > 0 and < wide - 1 && i / wide is > 0 and < wide - 1;
            }
            if (!any)
                corners = [];
            var tile = paint?.Tile(at.Column, at.Row);
            var wet = paint?.Water?.Tile(at.Column, at.Row);
            PaintSource[] looks = [.. (wet?.Parts ?? []).Select(p => paint!.Water!.Sources[p.Source])];
            var water = (wet, looks);
            if (entry.Wanted?.Is(pixels!, tile, corners, numbering, water) != true)
                entry.Wanted = entry.Shown?.Is(pixels!, tile, corners, numbering, water) == true ? entry.Shown
                    : new(pixels!, tile, corners.ToArray(), numbering, water);
        }
        return entry;
    }

    /// <summary>It is there as it is wanted, or has just come in.</summary>
    private bool Has(Entry entry) => entry.Shown == entry.Wanted && (entry.Clear || entry.Images[level] is not null)
        || entry.Arrived is { } arrived && arrived.Look == entry.Wanted && (arrived.Level == level || arrived.Image is null);

    /// <summary>There is a picture for this tile, or it is known to be clear.</summary>
    public bool Covers(int column, int row) =>
        entries.GetValueOrDefault((column, row)) is { } entry && (entry.Clear || ImageOf(entry) is not null);

    private SKImage? ImageOf(Entry entry)
    {
        for (int i = 0; i < PictureStore.Levels; i++)
            if ((entry.Images.ElementAtOrDefault(level + i) ?? entry.Images.ElementAtOrDefault(level - i)) is { } image)
                return image;
        return null;
    }

    public void Draw(SKCanvas canvas, SKPaint? with = null)
    {
        if (level >= GroundPainter.FarAway)
        {
            var (columns, rows) = Tiles;
            mosaic.Draw(canvas, window, new(columns, rows, Size, place.Left, place.Top), Size >> level,
                (x, y) => entries.GetValueOrDefault((x, y)) is { } there ? ImageOf(there) : null, with);
            return;
        }
        foreach (var entry in seen)
        {
            var at = SKRectI.Create(place.Left + entry.Column * Size, place.Top + entry.Row * Size, Size, Size);
            if (window.Sees(at) && window.Screen(at) is { Width: > 0, Height: > 0 } to && ImageOf(entry) is { } image)
                Images.Draw(canvas, image, to, with);
        }
    }

    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose()
    {
        lock (gate)
            closed = true;
        SpinWait.SpinUntil(() => !Busy, 5000);
        lock (gate)
            Forget();
        mosaic.Dispose();
    }
}
