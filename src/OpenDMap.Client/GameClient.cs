using System.Collections.Concurrent;
using System.Text.Json;
using OpenDMap.Formats;

namespace OpenDMap.Client;

/// <summary>A game folder, only ever read. Files lying loose in it win over the same files in packages.</summary>
public sealed class GameClient : GameFiles, IDisposable
{
    private readonly List<IPackage> packages = [];
    private readonly List<string> packageProblems = [];
    private ConcurrentDictionary<string, Lazy<AniTable?>> tables = new();

    public LooseFiles Loose { get; private set; }
    public string Root => Loose.Root;
    public IReadOnlyList<MapEntry> Maps { get; private set; }
    /// <summary>The maps of the list, each once; without a list all that lie in map/map.</summary>
    public IEnumerable<string> MapFiles =>
        (Maps.Count > 0 ? Maps.Select(m => m.File) : LooseMaps()).DistinctBy(f => GameText.PathKey(Path.ChangeExtension(f, null)));
    /// <summary>What was wrong with the folder, in words for the user.</summary>
    public IReadOnlyList<string> Problems { get; private set; }

    private GameClient(string root)
    {
        Loose = new(root);
        foreach (string name in PackageNames())
            try
            {
                packages.Add(name.EndsWith(".tpi", StringComparison.OrdinalIgnoreCase) ? new TpiPackage(name) : new WdfPackage(name));
            }
            catch (Exception e) when (FileProblems.Is(e))
            {
                packageProblems.Add($"{Path.GetFileName(name)} could not be opened: {e.Message}");
            }
        (Maps, Problems) = ReadMaps(Loose);
    }

    /// <summary>For after files were changed. The packages stay as they are; nothing here ever changes them.</summary>
    public void Refresh()
    {
        var loose = new LooseFiles(Root);
        var (maps, problems) = ReadMaps(loose);
        Loose = loose;
        tables = new();
        ForgetSizes();
        Maps = maps;
        Problems = problems;
    }

    /// <summary>A map can lie there twice, as .7z and as .dmap.</summary>
    private IEnumerable<string> LooseMaps() => Loose.In("map/map")
        .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dmap" or ".7z").Select(f => "map/map/" + Path.GetFileName(f));

    public static GameClient Open(string folder)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"There is no folder {folder}.");
        var client = new GameClient(folder);
        if (client.Maps.Count > 0 || client.Loose.In("map/map").Any())
            return client;
        client.Dispose();
        throw new GameFileException($"{folder} doesn't look like a Conquer client: it has no list of maps "
            + "(ini/GameMap.dat or .json) and no map/map folder.");
    }

    private IEnumerable<string> PackageNames()
    {
        IEnumerable<string> listed = [];
        if (Loose.Find("ini/package.ini") is { } list)
            listed = File.ReadAllLines(list).Select(l => l.Trim()).Where(l => l.Length > 4 && !l.StartsWith('['))
                .Select(l => l.EndsWith(".tpd", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(l, ".tpi") : l)
                .Select(Loose.Find).OfType<string>();
        return listed.Concat(Loose.In("")).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".wdf" or ".tpi")
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>ini/GameMap.json or ini/GameMap.dat, or null if it has neither.</summary>
    public (string Path, bool Json)? ListFile => ListIn(Loose);

    private static (string Path, bool Json)? ListIn(LooseFiles loose)
    {
        if (loose.Find("ini/GameMap.json") is not null)
            return ("ini/GameMap.json", true);
        return loose.Find("ini/GameMap.dat") is not null ? ("ini/GameMap.dat", false) : null;
    }

    private (IReadOnlyList<MapEntry> Maps, IReadOnlyList<string> Problems) ReadMaps(LooseFiles loose)
    {
        try
        {
            if (ListIn(loose) is not var (path, json))
                return ([], packageProblems);
            byte[] data = File.ReadAllBytes(loose.Find(path)!);
            return (json ? MapList.ReadJson(data) : MapList.ReadDat(data), packageProblems);
        }
        catch (Exception e) when (e is GameFileException or JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException)
        {
            return ([], [.. packageProblems, $"The list of maps could not be read: {e.Message}"]);
        }
    }

    public override bool Has(string path) => Loose.Find(path) is not null || packages.Any(p => p.Contains(path));

    public override byte[]? Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (Loose.Find(path) is { } loose)
            return File.ReadAllBytes(loose);
        foreach (var package in packages)
            if (package.Read(path) is { } data)
                return data;
        return null;
    }

    public override byte[]? ReadStart(string path, int length)
    {
        if (Loose.Find(path) is not { } loose)
            return Read(path);
        using var file = File.OpenRead(loose);
        byte[] data = new byte[Math.Min(length, file.Length)];
        file.ReadExactly(data);
        return data;
    }

    /// <summary>Lists may name a .7z where only the .DMap is there, or the other way round.</summary>
    public string? FindMap(string file) => string.IsNullOrWhiteSpace(file) ? null
        : new[] { file, Path.ChangeExtension(file, ".dmap"), Path.ChangeExtension(file, ".7z") }.FirstOrDefault(Has);

    /// <summary>Full paths of the forms in which a map lies loose in the folder: its .7z, its .dmap, both or none.</summary>
    public IReadOnlyList<string> MapForms(string file) =>
        [.. new[] { ".7z", ".dmap" }.Select(kind => Loose.Find(Path.ChangeExtension(file, kind))).OfType<string>()];

    public DMapFile? ReadMap(string path)
    {
        if (FindMap(path) is not { } found || Read(found) is not { } data)
            return null;
        string name = Path.GetFileName(path);
        return DMapFile.Read(PackedMap.IsPacked(data) ? PackedMap.Unpack(data, name) : data, name);
    }

    public override string[]? Frames(string table, string key) => Table(table)?.Find(key);

    /// <summary>Spelled as the table has them; none if it isn't there or is broken.</summary>
    public IEnumerable<string> Names(string table) => Table(table)?.Entries.Keys ?? [];

    /// <summary>For null, or a table it doesn't have, the form that most of its tables have.</summary>
    public TableForm FormOf(string? table)
    {
        if (!string.IsNullOrWhiteSpace(table))
        {
            if (Has(Path.ChangeExtension(table, ".json"))) // first, since it is the one that is read where both are there
                return TableForm.Json;
            if (Has(Path.ChangeExtension(table, ".ani")))
                return TableForm.Ani;
        }
        return Count(".ani") > Count(".json") ? TableForm.Ani : TableForm.Json;

        int Count(string kind) => Loose.In("ani").Count(f => Path.GetExtension(f).Equals(kind, StringComparison.OrdinalIgnoreCase));
    }

    // PublicationOnly: a file that couldn't be read just now is tried again the next time
    private AniTable? Table(string table) => string.IsNullOrWhiteSpace(table) ? null
        : tables.GetOrAdd(GameText.PathKey(table), path => new(() => ReadTable(path, Read), LazyThreadSafetyMode.PublicationOnly)).Value;

    public void Dispose()
    {
        foreach (var package in packages)
            package.Dispose();
    }
}
