using System.Collections.Immutable;
using System.Security.Cryptography;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

public sealed partial class MapProject
{
    public static MapProject Open(string path, Func<bool> sortsLying, CancellationToken stop = default)
    {
        path = System.IO.Path.GetFullPath(path);
        return Read(path, sortsLying, saved: true, hash => new(path, hash), stop);
    }

    /// <summary>What map an .odmap file is for, without reading its pictures or cells. Null if it can't be read.</summary>
    public static ProjectInfo? TryInfo(string path) => ProjectFile.TryInfo(path);

    /// <summary>A project from an autosave: at home where the user had saved it, and unsaved until it is saved there.</summary>
    public static MapProject BringBack(LostProject lost, Func<bool> sortsLying, CancellationToken stop = default) =>
        Read(lost.File, sortsLying, saved: false, _ => lost.RealPath is { } real ? new(real, lost.RealHash ?? "") : null, stop);

    private static MapProject Read(string path, Func<bool> sortsLying, bool saved, Func<string, OnDisk?> home, CancellationToken stop)
    {
        string name = System.IO.Path.GetFileName(path);
        byte[] data;
        try
        {
            data = ProjectFile.Load(path);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            throw new GameFileException($"{name} can't be opened: {UserFiles.Why(e)}.");
        }
        var file = ProjectFile.Unpack(data, name, stop);
        var state = StateOf(file.Map, file.OtherData, file.Info.File,
            sortsLying) with { Files = file.Files.Where(f => ProjectFile.IsGround(f.Key, file.Info)).ToImmutableDictionary(),
            Paint = file.Paint, Own = file.Own, Spawns = file.Spawns, AmbientLight = file.AmbientLight, Regions = file.Regions };
        if (state.Paint is { } paint && GameText.PathKey(paint.Under.Path) != GameText.PathKey(state.Ground.Value))
            throw new GameFileException($"{name} can't be opened: its paint belongs to another ground.");
        if (file.Flooded is { } bits)
            state = state with { Flooded = WaterCells.Read(bits, state.Cells.Width, state.Cells.Height)
                ?? throw new GameFileException($"{name} can't be opened: the file is damaged.") };
        var original = file.Original is null ? null : StateOf(file.Original, file.OriginalOtherData, file.Info.File, sortsLying);
        return new(file, state, original, saved, home(SafeFiles.Hash(data)));
    }

    /// <summary>False if it is gone, since saving then replaces nothing; true if it can't be read.</summary>
    public bool ChangedOnDisk()
    {
        if (disk is not { } known || !File.Exists(known.Path))
            return false;
        try
        {
            return SafeFiles.Hash(ProjectFile.Load(known.Path)) != known.Hash;
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            return true;
        }
    }

    /// <summary>
    /// Any thread, while the user goes on editing. If it throws, the old file is as it was. Gives how many files of ours are missing in it.
    /// </summary>
    public int Save(string path) => Save(path, null);

    internal int Save(string path, Action<string>? step)
    {
        path = System.IO.Path.GetFullPath(path);
        var state = Editor.State;
        var (hash, leftOut) = WriteFor(state, path, step);
        disk = new(path, hash);
        Editor.MarkSaved(state);
        return leftOut;
    }

    private (string Hash, int LeftOut) WriteFor(MapState state, string path, Action<string>? step)
    {
        try
        {
            return Write(state, path, step);
        }
        catch (Exception e) when (FileProblems.OnDisk(e) || e is InvalidOperationException or NotSupportedException)
        {
            throw new GameFileException($"{System.IO.Path.GetFileName(path)} could not be saved: {UserFiles.Why(e)}.");
        }
    }

    /// <summary>Before anything on disk changes, the new file is opened again in memory and compared.</summary>
    internal (string Hash, int LeftOut) Write(MapState state, string path, Action<string>? step)
    {
        byte[] map = MapBytes(state);
        var paint = state.Paint is { IsEmpty: false } some ? PaintFile.OnlyUsed(some) : null;
        BringFiles(state);
        var (needed, missing) = OwnFiles.Needed(state with { Paint = paint }, files ?? Over(new NoFiles()));
        var ours = needed.RemoveRange(state.Files.Keys.Select(GameText.PathKey));
        var file = new ProjectFile(Info, map, state.OtherData(null), original, originalOtherData, ours.AddRange(state.Files))
        {
            Paint = paint, Own = state.Own, Spawns = state.Spawns, AmbientLight = state.AmbientLight, Regions = state.Regions,
            Flooded = paint?.Water is not null && state.Flooded is { } flooded ? WaterCells.Pack(flooded) : null,
            UnknownEntries = unknownEntries, UnknownFields = unknownFields,
        };
        var data = file.Pack();
        try
        {
            var again = ProjectFile.Unpack(data, Info.Name);
            if (again.Info != file.Info || !Same(again.Map, map) || !Same(again.OtherData, file.OtherData)
                || !Same(again.Original, original) || !Same(again.OriginalOtherData, originalOtherData)
                || again.Files.Count != file.Files.Count || again.Files.Any(f => !Same(f.Value, file.Files.GetValueOrDefault(f.Key)))
                || !PaintFile.Same(again.Paint, paint) || !Same(again.Flooded, file.Flooded)
                || !again.Own.SequenceEqual(file.Own, SameThing)
                || !again.Spawns.SequenceEqual(file.Spawns)
                || !EditedRegions.Same(again.Regions, file.Regions)
                || (again.AmbientLight & 0xFFFFFFu) != (file.AmbientLight & 0xFFFFFFu)
                || !Same(MapBytes(MapState.From(DMapFile.Read(map, Info.File))), map))
                throw new InvalidOperationException("it would not come back the same, which is a mistake in OpenDMap");
        }
        catch (GameFileException e)
        {
            throw new InvalidOperationException($"it could not be opened again, which is a mistake in OpenDMap ({e.Message})");
        }
        UserFiles.Replace(path, data, step);
        // as SafeFiles.Hash, which would need a copy
        return (Convert.ToHexString(SHA256.HashData(data)), missing.Count(p => !needed.ContainsKey(p)));

        static bool SameThing(OwnThing one, OwnThing other) =>
            one.Files.SequenceEqual(other.Files) && one with { Files = other.Files } == other;
        static bool Same(byte[]? one, byte[]? other) =>
            one is null ? other is null : other is not null && one.AsSpan().SequenceEqual(other);
    }
}
