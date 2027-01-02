using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Formats;
using SkiaSharp;

namespace OpenDMap.Rendering;

/// <summary>
/// The client's pictures in full size and in halves of it (level 1 is half, level 2 a quarter ...). Get is for the drawing thread. Without
/// <see cref="Wait"/> it loads in the background and meanwhile gives what it has.
/// </summary>
public sealed class PictureStore(GameFiles files) : IDisposable
{
    public const int Levels = 7;

    private sealed class Entry
    {
        public readonly SKImage?[] Images = new SKImage?[Levels];
        public readonly bool[] Asked = new bool[Levels];
        /// <summary>Where the picture isn't clear, in parts of its size; kept when the image is dropped.</summary>
        public readonly SKRect?[] Boxes = new SKRect?[Levels];
        public long LastFrame;
        /// <summary>When it may be tried again if it couldn't be read, in milliseconds. A broken picture never is.</summary>
        public long Again;
    }

    private readonly ConcurrentDictionary<string, Entry> entries = new();
    private readonly ConcurrentStack<(string Path, Entry Entry, int Level, bool Stochastic)> queue = new();
    private int workers;
    private long frame, bytes;
    private volatile bool closed;

    public bool Wait { get; init; }
    public long Budget { get; init; } = 768L << 20;
    public int Workers { get; init; } = Math.Max(1, Environment.ProcessorCount / 2);
    /// <summary>For the tiles of the ground. Never all threads: that can take many seconds, and saving would wait for one.</summary>
    public int TileWorkers { get; init; } = Math.Max(1, Environment.ProcessorCount * 5 / 8);
    /// <summary>Before a picture that another program held is tried again, in milliseconds.</summary>
    internal int Pause { get; init; } = 1000;
    /// <summary>Raised on a background thread.</summary>
    public event Action? Loaded;
    public bool Busy => !queue.IsEmpty || Volatile.Read(ref workers) > 0;

    public static int LevelFor(double zoom) => zoom >= 1 ? 0 : Math.Clamp((int)Math.Floor(Math.Log2(1 / zoom) + 0.01), 0, Levels - 1);

    public SKImage? Get(string path, int level, bool stochastic = false)
    {
        string key = stochastic ? $"stoch:{GameText.PathKey(path)}" : GameText.PathKey(path);
        var entry = entries.GetOrAdd(key, _ => new());
        entry.LastFrame = Volatile.Read(ref frame);
        if (entry.Images[level] is { } ready)
            return ready;
        if (!entry.Asked[level] && Environment.TickCount64 >= entry.Again)
        {
            entry.Asked[level] = true;
            if (Wait)
                Load(path, entry, level, stochastic);
            else
            {
                queue.Push((path, entry, level, stochastic));
                StartWorker();
            }
        }
        for (int i = 0; i < Levels; i++)
        {
            if (level + i < Levels && entry.Images[level + i] is { } smaller)
                return smaller;
            if (level - i >= 0 && entry.Images[level - i] is { } larger)
                return larger;
        }
        return null;
    }

    /// <summary>
    /// Many pictures have wide clear edges. All of the place while the picture isn't loaded, or if it is clear everywhere.
    /// </summary>
    public SKRectI Visible(string path, SKRectI place)
    {
        if (!entries.TryGetValue(GameText.PathKey(path), out var entry) || entry.Boxes.FirstOrDefault(b => b is not null) is not { } box)
            return place;
        return new(place.Left + (int)Math.Floor(place.Width * box.Left), place.Top + (int)Math.Floor(place.Height * box.Top),
            place.Left + (int)Math.Ceiling(place.Width * box.Right), place.Top + (int)Math.Ceiling(place.Height * box.Bottom));
    }

    internal void Draw(SKCanvas canvas, string path, SKRectI to, double zoom, SKPaint? paint = null)
    {
        if (Get(path, LevelFor(zoom)) is { } image)
            Images.Draw(canvas, image, to, paint);
    }

    /// <summary>Call after each drawing of the map: drops the pictures not seen for longest once there are too many.</summary>
    public void EndFrame()
    {
        long now = Interlocked.Increment(ref frame);
        if (Interlocked.Read(ref bytes) <= Budget)
            return;
        foreach (var (key, entry) in entries.OrderBy(e => e.Value.LastFrame).ToArray())
        {
            if (Interlocked.Read(ref bytes) <= Budget * 3 / 4 || entry.LastFrame >= now - 1)
                return;
            for (int i = 0; i < Levels; i++)
                if (Interlocked.Exchange(ref entry.Images[i], null) is { } image)
                {
                    Interlocked.Add(ref bytes, -image.Info.BytesSize64);
                    image.Dispose();
                    entry.Asked[i] = false;
                }
        }
    }

    private void StartWorker()
    {
        if (Interlocked.Increment(ref workers) > Workers)
        {
            Interlocked.Decrement(ref workers);
            return;
        }
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
        {
            while (!closed && queue.TryPop(out var next))
                if (next.Entry.LastFrame < Volatile.Read(ref frame) - 60)
                    next.Entry.Asked[next.Level] = false; // scrolled past long ago
                else
                {
                    Load(next.Path, next.Entry, next.Level, next.Stochastic);
                    Loaded?.Invoke();
                }
            Interlocked.Decrement(ref workers);
            if (!closed && !queue.IsEmpty)
                StartWorker();
        }, null);
    }

    private void Load(string path, Entry entry, int level, bool stochastic)
    {
        try
        {
            var picture = stochastic
                ? PictureReader.Halved(Editing.StochasticTile.Synthesize(Images.Read(files, path, 0)), level)
                : Images.Read(files, path, level);
            var image = Images.ToImage(picture.Width, picture.Height, picture.Pixels);
            Interlocked.Add(ref bytes, image.Info.BytesSize64);
            entry.Boxes[level] = Images.Visible(image.Width, image.Height, picture.Pixels);
            entry.Images[level] = image;
            entry.Again = 0;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            bool broken = e is GameFileException;
            entry.Again = broken ? long.MaxValue : Environment.TickCount64 + Pause;
            entry.Asked[level] = broken;
        }
    }

    /// <summary>Call only when nothing draws from it any more.</summary>
    public void Dispose()
    {
        closed = true;
        queue.Clear();
        SpinWait.SpinUntil(() => Volatile.Read(ref workers) == 0, 5000);
        foreach (var entry in entries.Values)
            foreach (var image in entry.Images)
                image?.Dispose();
        entries.Clear();
    }
}
