using System.Collections.Concurrent;
using OpenDMap.Formats;

namespace OpenDMap.Client;

/// <summary>Finds files under a folder whatever the case of their names, also where the file system cares about it.</summary>
public sealed class LooseFiles(string root)
{
    private sealed record Folder(string Path, Dictionary<string, string> Files, Dictionary<string, string> Folders);
    private readonly ConcurrentDictionary<string, Folder?> folders = new();

    public string Root { get; } = Path.GetFullPath(root);

    public string? Find(string path)
    {
        string key = GameText.PathKey(path);
        int slash = key.LastIndexOf('/');
        return FolderAt(slash < 0 ? "" : key[..slash])?.Files.GetValueOrDefault(key[(slash + 1)..]);
    }

    public IEnumerable<string> In(string folder) =>
        FolderAt(GameText.PathKey(folder).TrimEnd('/'))?.Files.Values.Order(StringComparer.OrdinalIgnoreCase) ?? Enumerable.Empty<string>();

    private Folder? FolderAt(string key) => folders.GetOrAdd(key, k =>
    {
        string? path = Root;
        if (k.Length > 0)
        {
            int slash = k.LastIndexOf('/');
            string name = k[(slash + 1)..];
            if (name is "" or "." or "..")
                return null;
            path = FolderAt(slash < 0 ? "" : k[..slash])?.Folders.GetValueOrDefault(name);
        }
        if (path is null || !Directory.Exists(path))
            return null;
        return new(path, Names(Directory.EnumerateFiles(path)), Names(Directory.EnumerateDirectories(path)));
    });

    private static Dictionary<string, string> Names(IEnumerable<string> paths)
    {
        var names = new Dictionary<string, string>();
        foreach (string path in paths)
            names.TryAdd(Path.GetFileName(path).ToLowerInvariant(), path);
        return names;
    }
}
