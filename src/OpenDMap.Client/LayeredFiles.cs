using System.Collections.Concurrent;
using OpenDMap.Formats;

namespace OpenDMap.Client;

/// <summary>Files that a project brings, seen as if they lay in the client already. They win over the client's.</summary>
public sealed class LayeredFiles : GameFiles
{
    /// <summary>The files by their keys, and the tables read from them. An import makes a new one, so what was read stays right.</summary>
    private sealed class Layer(Dictionary<string, byte[]> files)
    {
        public Dictionary<string, byte[]> Files => files;
        public ConcurrentDictionary<string, AniTable?> Tables { get; } = new();
        public byte[]? Find(string path) => files.GetValueOrDefault(GameText.PathKey(path));
    }

    private readonly GameFiles below;
    private volatile Layer layer = new([]);

    public LayeredFiles(GameFiles below, IReadOnlyDictionary<string, byte[]> added)
    {
        this.below = below;
        Add(added);
    }

    /// <summary>A path that has a file already keeps it, and none is ever taken away. Call it before anything names the files.</summary>
    public void Add(IReadOnlyDictionary<string, byte[]> files)
    {
        for (var old = layer; ; old = layer)
        {
            var next = new Dictionary<string, byte[]>(old.Files);
            foreach (var (path, data) in files)
                next.TryAdd(GameText.PathKey(path), data);
            if (next.Count == old.Files.Count || Interlocked.CompareExchange(ref layer, new(next), old) == old)
                return;
        }
    }

    /// <summary>All that was added so far, by <see cref="GameText.PathKey"/>.</summary>
    public IReadOnlyDictionary<string, byte[]> Added => layer.Files;

    private byte[]? Own(string path) => layer.Find(path);
    public override bool Has(string path) => Own(path) is not null || below.Has(path);
    public override byte[]? Read(string path) => Own(path) ?? below.Read(path);

    public override byte[]? ReadStart(string path, int length) =>
        Own(path) is { } own ? own[..Math.Min(length, own.Length)] : below.ReadStart(path, length);

    public override string[]? Frames(string table, string key)
    {
        var now = layer;
        if (string.IsNullOrWhiteSpace(table) || (now.Find(table) ?? now.Find(Path.ChangeExtension(table, ".json"))) is null)
            return below.Frames(table, key);
        return now.Tables.GetOrAdd(GameText.PathKey(table), path => ReadTable(path, now.Find))?.Find(key);
    }

    /// <summary>The client's own pictures are looked up there, where their sizes are remembered for every map.</summary>
    public override (int Width, int Height)? SizeOf(string picture) =>
        (Own(picture) ?? Own(Path.ChangeExtension(picture, ".dds"))) is not null ? base.SizeOf(picture) : below.SizeOf(picture);
}
