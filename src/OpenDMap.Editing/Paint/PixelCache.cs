using System.Collections.Concurrent;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>A picture, perhaps in small, and the size of the one in the file.</summary>
internal readonly record struct Decoded(Picture? Picture, bool Opaque, int Width, int Height)
{
    /// <summary>One magenta pixel; stands for every picture that isn't there.</summary>
    public static readonly Decoded Magenta = new(new(1, 1, [255, 0, 255, 255]), true, 1, 1);
}

/// <summary>Decoded textures and pieces. Any thread may use it; over <paramref name="budget"/> bytes the least used go first.</summary>
public sealed class PixelCache(GameFiles files, long budget = 256L << 20)
{
    private sealed record Entry((string Path, int Halves) Key, Decoded What);

    private readonly LinkedList<Entry> used = new();
    private readonly Dictionary<(string Path, int Halves), LinkedListNode<Entry>> entries = [];
    private readonly ConcurrentDictionary<string, uint> means = new();
    private long bytes;
    private int held;

    /// <summary>How often a picture could not be read because another program had it open.</summary>
    internal int Held => Volatile.Read(ref held);

    /// <summary>Null if it isn't there or can't be read.</summary>
    public Picture? Get(string path) => Find(path).Picture;

    /// <summary>Its mean colour and alpha, as 0xAARRGGBB. Null if it can't be read.</summary>
    internal uint? MeanOf(string path)
    {
        string key = GameText.PathKey(path);
        if (means.TryGetValue(key, out uint known))
            return known;
        return Get(key) is { } picture ? means[key] = PictureMix.MeanOf(picture) : null;
    }

    /// <param name="halves">How often its sides are halved.</param>
    internal Decoded Find(string path, int halves = 0)
    {
        var key = (Path: GameText.PathKey(path), halves);
        lock (used)
            if (entries.TryGetValue(key, out var known))
            {
                used.Remove(known);
                used.AddFirst(known);
                return known.Value.What;
            }
        Entry entry;
        try
        {
            // not there, or in use only for a moment: it isn't remembered, so it is found as soon as it can be
            if (files.FindPicture(key.Path) is not { } found || files.Read(found) is not { } data)
                return default;
            var picture = PictureReader.Read(data, found, halves);
            var (width, height) = halves > 0 && files.SizeOf(key.Path) is { } size ? size : (picture.Width, picture.Height);
            entry = new(key, new(picture, IsOpaque(picture), width, height));
        }
        catch (GameFileException)
        {
            entry = new(key, default);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            Interlocked.Increment(ref held);
            return default;
        }
        lock (used)
            Remember(entry);
        return entry.What;
    }

    internal Decoded FindStochastic(string path, int halves = 0)
    {
        var key = (Path: $"stoch:{GameText.PathKey(path)}", halves);
        lock (used)
            if (entries.TryGetValue(key, out var known))
            {
                used.Remove(known);
                used.AddFirst(known);
                return known.Value.What;
            }
        Decoded what;
        if (halves > 0)
        {
            var full = FindStochastic(path, 0);
            if (full.Picture is null)
                return default;
            what = new(PictureReader.Halved(full.Picture, halves), full.Opaque, StochasticTile.Size, StochasticTile.Size);
        }
        else
        {
            var raw = Find(path, 0);
            if (raw.Picture is null)
                return default;
            var synth = StochasticTile.Synthesize(raw.Picture);
            what = new(synth, raw.Opaque, StochasticTile.Size, StochasticTile.Size);
        }
        var entry = new Entry(key, what);
        lock (used)
            Remember(entry);
        return what;
    }

    private void Remember(Entry entry)
    {
        if (entries.ContainsKey(entry.Key)) // another thread was quicker
            return;
        entries[entry.Key] = used.AddFirst(entry);
        for (bytes += Size(entry); bytes > budget && used.Last is { } last; bytes -= Size(last.Value))
        {
            used.RemoveLast();
            entries.Remove(last.Value.Key);
        }
    }

    private static long Size(Entry entry) => 200 + (entry.What.Picture?.Pixels.LongLength ?? 0);

    private static bool IsOpaque(Picture picture)
    {
        for (int i = 3; i < picture.Pixels.Length; i += 4)
            if (picture.Pixels[i] != 255)
                return false;
        return true;
    }
}
