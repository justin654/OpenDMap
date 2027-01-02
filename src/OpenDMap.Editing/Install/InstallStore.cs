using System.Text.Json;
using System.Text.Json.Serialization;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// The folder OpenDMap/installs/(id) of each install: install.json, the old files in before/, and in after/ those changed since that Put
/// back replaced.
/// </summary>
internal sealed class InstallStore(string client, Action<string> afterStep)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    private sealed record Stored(int Format, InstallRecord Install);

    private readonly string root = Path.Combine(client, Installer.Folder, "installs");

    public bool IsThere => Directory.Exists(root);
    public string FolderOf(InstallRecord record) => Path.Combine(root, record.Id);
    public string Backup(InstallRecord record, string path) => SafeFiles.Inside(Path.Combine(FolderOf(record), "before"), path);

    /// <summary>Records come from disk, so any path but to a map, minimap, the list of maps or a file of ours is refused.</summary>
    public string Target(string path) =>
        GameText.PathKey(path) is var key
        && (key.StartsWith("map/", StringComparison.Ordinal)
            || key.StartsWith("data/minimap/", StringComparison.Ordinal)
            || key is "ini/gamemap.json" or "ini/gamemap.dat" or "ani/minimap.ani" or "ani/minimap.json"
                or "ini/region.ini" or "ini/region.json" or "ini/musicregion.ini" or "ini/musicregion.json"
            || OwnFiles.IsOurs(key))
        ? SafeFiles.Inside(client, path) : throw new GameFileException($"{path} is not a file that OpenDMap changes.");

    /// <summary>Held while something is changed. Null if another OpenDMap has it.</summary>
    public FileStream? TakeLock()
    {
        Directory.CreateDirectory(root);
        try
        {
            return new(Path.Combine(root, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return null;
        }
    }

    public string NewId(string mapName)
    {
        string name = string.Concat(mapName.Take(40).Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')),
            id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{name}", free = id;
        for (int n = 2; Path.Exists(Path.Combine(root, free)); n++)
            free = $"{id}-{n}";
        return free;
    }

    public InstallRecord Save(InstallRecord record)
    {
        string file = Path.Combine(FolderOf(record), "install.json");
        SafeFiles.Write(file + InstallFolder.Half, JsonSerializer.SerializeToUtf8Bytes(new Stored(1, record), Json));
        SafeFiles.Move(file + InstallFolder.Half, file);
        afterStep($"state {record.State}");
        return record;
    }

    public InstallRecord Current(InstallRecord record) =>
        Records().FirstOrDefault(r => r.Id == record.Id) ?? throw new GameFileException("OpenDMap can't find this install any more.");

    public List<InstallRecord> Records()
    {
        var records = new List<InstallRecord>();
        if (IsThere)
            foreach (string folder in Directory.EnumerateDirectories(root))
                try
                {
                    if (File.Exists(Path.Combine(folder, "install.json"))
                        && JsonSerializer.Deserialize<Stored>(SafeFiles.Read(Path.Combine(folder, "install.json")), Json)
                            is { Format: 1, Install: { Files.IsDefault: false } record }
                        && record.Files.All(f => f is { Path: not null, NewHash: not null } && Target(f.Path) is not null))
                        records.Add(record with { Id = Path.GetFileName(folder) });
                }
                catch (Exception e) when (e is JsonException or GameFileException)
                {
                    // not ours, or from a later version
                }
        return [.. records.OrderByDescending(r => r.When)];
    }

    public HashSet<string> InUse(InstallRecord? but = null) =>
        [.. Records().Where(r => r.Id != but?.Id && Counts(r)).SelectMany(r => r.Files).Where(f => OwnFiles.IsOurs(f.Path))
            .Select(f => GameText.PathKey(f.Path))];

    public static bool Counts(InstallRecord record) => record.State is not (InstallState.Preparing or InstallState.Reverted);
    public static bool IsUnfinished(InstallRecord record) => record.State is InstallState.Started or InstallState.Reverting;

    /// <summary>Removes what a crash left of installs that hadn't touched a game file yet.</summary>
    public void CleanUp()
    {
        foreach (var record in Records().Where(r => r.State == InstallState.Preparing))
            try
            {
                Discard(record);
            }
            catch (Exception e) when (FileProblems.OnDisk(e))
            {
                // it does no harm, and the next time may work
            }
    }

    public void Discard(InstallRecord record)
    {
        RemoveHalves(record);
        if (Directory.Exists(FolderOf(record)))
            SafeFiles.Retry(() => Directory.Delete(FolderOf(record), true));
    }

    /// <summary>What was written beside the game's files and never moved into its place.</summary>
    public void RemoveHalves(InstallRecord record)
    {
        foreach (var file in record.Files)
            SafeFiles.TryDelete(Target(file.Path) + InstallFolder.Half);
        if (record.Files.Any(f => f.Role == FileRole.Picture))
            SafeFiles.TryDeleteEmptyFolder(Path.Combine(client, "data", "map", "puzzle", "odm"));
    }
}
