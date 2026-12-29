using System.Collections.Immutable;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// A map being edited, and where it came from. To make one is slow, for a background thread, and throws <see cref="GameFileException"/>.
/// </summary>
public sealed partial class MapProject
{
    public const int MinSize = 8, MaxSize = 2028; // the largest map seen

    internal sealed record OnDisk(string Path, string Hash);

    private readonly byte[]? original, originalOtherData;
    /// <summary>The original as we would write it. Only different from its bytes if a check number in them was wrong.</summary>
    private readonly Lazy<byte[]?> originalAgain;
    private readonly ImmutableDictionary<string, byte[]> unknownEntries = ImmutableDictionary<string, byte[]>.Empty;
    private readonly Dictionary<string, System.Text.Json.JsonElement>? unknownFields;
    private volatile OnDisk? disk;
    /// <summary>The files of ours that a project file or a copied map brought.</summary>
    private readonly ImmutableDictionary<string, byte[]> brought = ImmutableDictionary<string, byte[]>.Empty;
    private readonly Lock filesGate = new(), bakedGate = new();
    private volatile LayeredFiles? files;
    private GameClient? filesOf;
    private (GroundStamp Ground, GroundPaint Paint, BakedGround Baked)? baked;

    private MapProject(ProjectInfo info, MapState state, MapState? originalState, byte[]? original, byte[]? originalOtherData, bool saved)
    {
        if (ProjectFile.Problem(info) is { } problem)
            throw new GameFileException($"{info.Name} can't be edited: {problem}.");
        Info = info;
        Editor = new(state, saved);
        Original = originalState;
        this.original = original;
        this.originalOtherData = originalOtherData;
        originalAgain = new(() => originalState?.ToFile().Write() is { } again && !again.AsSpan().SequenceEqual(original)
            ? again : original);
    }

    private MapProject(ProjectFile file, MapState state, MapState? originalState, bool saved, OnDisk? disk)
        : this(file.Info, state, originalState, file.Original, file.OriginalOtherData, saved)
    {
        unknownEntries = file.UnknownEntries;
        unknownFields = file.UnknownFields;
        this.disk = disk;
        brought = file.Files.RemoveRange(state.Files.Keys);
    }

    private MapProject(MapProject from, ProjectInfo info, MapState state, MapState originalState, byte[] original,
        byte[]? originalOtherData, ImmutableDictionary<string, byte[]> brought)
        : this(info, state, originalState, original, originalOtherData, saved: false)
    {
        unknownEntries = from.unknownEntries;
        unknownFields = from.unknownFields;
        this.brought = brought;
    }

    public ProjectInfo Info { get; }
    public MapEditor Editor { get; }
    public MapState? Original { get; }
    public string? Path => disk?.Path;
    internal OnDisk? Disk => disk;

    private static string OtherDataPath(string name) => $"map/map/{name}.OtherData";

    private static MapState StateOf(byte[] data, byte[]? otherData, string name, Func<bool> sortsLying)
    {
        var map = DMapFile.Read(data, name);
        return MapState.From(map, otherData, map.Version >= 1006 && sortsLying());
    }

    /// <summary>
    /// Always the same object for the client the map is open in, since it grows with every import. Any other client gets its own.
    /// </summary>
    public LayeredFiles FilesOver(GameClient client)
    {
        lock (filesGate)
        {
            if (files is null)
            {
                files = Over(client);
                filesOf = client;
            }
            return filesOf == client ? files : new(client, files.Added);
        }
    }

    private LayeredFiles Over(GameFiles below)
    {
        var over = new LayeredFiles(below, Editor.State.Files);
        over.Add(brought);
        return over;
    }

    private sealed class NoFiles : GameFiles
    {
        public override bool Has(string path) => false;
        public override byte[]? Read(string path) => null;
        public override byte[]? ReadStart(string path, int length) => null;
        public override string[]? Frames(string table, string key) => null;
    }

    /// <summary>
    /// What <see cref="FilesOver"/> has made for the open client. An import takes its files here before the state names them.
    /// </summary>
    public LayeredFiles? Files => files;

    /// <summary>
    /// Takes the files of ours that the state needs but only the client has: another OpenDMap may put them back at any time.
    /// </summary>
    public void BringFiles(MapState state)
    {
        if (files is not { } over)
            return;
        var (needed, missing) = OwnFiles.Needed(state, over);
        // not the damaged ones: they may be whole again later, and a layer never changes a file it has
        over.Add(needed.RemoveRange(missing));
    }

    /// <summary>The last result if it was for the same paint on the same ground, else what <paramref name="bake"/> makes.</summary>
    internal BakedGround Baked(PaintBase ground, GroundPaint paint, Func<BakedGround> bake)
    {
        lock (bakedGate) // who asks meanwhile gets the same result
        {
            if (baked is var (stamp, last, made) && ReferenceEquals(last, paint) && stamp == ground.Stamp)
                return made;
            baked = null; // hundreds of megabytes: never two at once
            made = bake();
            baked = (ground.Stamp, paint, made);
            return made;
        }
    }

    /// <summary>The original bytes if nothing changed. Don't write into the array.</summary>
    public byte[] MapBytes(MapState state)
    {
        byte[] data = state.ToFile().Write();
        return originalAgain.Value is { } again && data.AsSpan().SequenceEqual(again) ? original! : data;
    }
}
