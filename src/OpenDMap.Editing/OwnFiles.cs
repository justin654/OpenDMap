using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// The files OpenDMap makes, named by a hash of their content: equal files are one, and none is ever changed in place. The hash is never
/// checked, since somebody may have retouched a picture.
/// </summary>
public static class OwnFiles
{
    private const string Pictures = "data/map/puzzle/odm/", Tables = "ani/odm-", Pieces = "map/puzzle/odm-",
        Blended = "map/puzzlesave/odm-", Scenes = "map/scene/odm-";

    public static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));

    public static string Picture(byte[] dds) => $"{Pictures}{Hash(dds)}.dds";
    public static string Table(byte[] json) => $"{Tables}{Hash(json)}.json";
    public static string Scene(byte[] scene) => $"{Scenes}{Hash(scene)}.scene";
    public static string Ground(byte[] file) => file.AsSpan().StartsWith("TqTerrain"u8) ? $"{Blended}{Hash(file)}.pux"
        : $"{Pieces}{Hash(file)}.pul";

    /// <summary>As maps and grounds name it: with backslashes, and a table as .ani whichever form lies in the client.</summary>
    public static string InMaps(string path) => (RoleOf(path) == FileRole.Table ? Path.ChangeExtension(path, ".ani") : path)
        .Replace('/', '\\');

    /// <summary>A path as made here, however it is spelled; a table also as .ani.</summary>
    public static bool IsOurs(string path)
    {
        string key = GameText.PathKey(path);
        return Is(Pictures, ".dds") || Is(Tables, ".json") || Is(Tables, ".ani") || Is(Pieces, ".pul") || Is(Blended, ".pux")
            || Is(Scenes, ".scene");

        bool Is(string start, string end) => key.Length == start.Length + 16 + end.Length && key.StartsWith(start, StringComparison.Ordinal)
            && key.EndsWith(end, StringComparison.Ordinal) && !key.AsSpan(start.Length, 16).ContainsAnyExcept("0123456789abcdef");
    }

    public static FileRole RoleOf(string path) => GameText.PathKey(path).Split('/')[0] switch
    {
        "data" => FileRole.Picture,
        "ani" => FileRole.Table,
        "map" => FileRole.Ground,
        _ => throw new ArgumentException($"{path} is not a file that OpenDMap makes."),
    };

    /// <summary>
    /// Everything of ours that the state names, and what those files name. Tables come as .json. <c>Missing</c>: what can't be read now,
    /// and damaged grounds and tables; those are among the files too, so that saving loses nothing.
    /// </summary>
    public static (ImmutableDictionary<string, byte[]> Files, ImmutableArray<string> Missing) Needed(MapState state, GameFiles files)
    {
        var found = ImmutableDictionary.CreateBuilder<string, byte[]>();
        var missing = ImmutableArray.CreateBuilder<string>();
        var asked = new HashSet<string>();
        var next = new Queue<string>();

        // the ground of a new map isn't ours by its name, but what it names can be
        foreach (var (path, data) in state.Files)
            if (GameText.PathKey(path) == GameText.PathKey(state.Ground.Value))
                Ground(path, data);
        foreach (string path in NamedBy(state))
            Name(path);
        while (next.TryDequeue(out string? path))
        {
            if (Read(files, path) is not { } data)
            {
                missing.Add(path);
                continue;
            }
            found[path] = data;
            if (path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                Scene(path, data);
            else if (RoleOf(path) == FileRole.Ground)
                Ground(path, data);
            else if (RoleOf(path) == FileRole.Table)
            {
                var (frames, whole) = FramesIn(data);
                frames.ForEach(Name);
                if (!whole)
                    missing.Add(path);
            }
        }
        return (found.ToImmutable(), missing.ToImmutable());

        void Name(string path)
        {
            if (!IsOurs(path))
                return;
            string key = GameText.PathKey(path);
            if (RoleOf(key) == FileRole.Table)
                key = Path.ChangeExtension(key, ".json");
            if (asked.Add(key))
                next.Enqueue(key);
        }

        void Ground(string path, byte[] data)
        {
            try
            {
                var ground = GroundFile.Read(data);
                foreach (string table in ground is PaintedGround painted
                    ? painted.Textures.Concat(painted.SecondTextures).Select(t => t.Ani) : [((PieceGround)ground).Ani.Value])
                    Name(table);
            }
            catch (GameFileException)
            {
                missing.Add(GameText.PathKey(path));
            }
        }

        void Scene(string path, byte[] data)
        {
            try
            {
                var scene = SceneFile.Read(data, path);
                foreach (var part in scene.Parts)
                    Name(part.Ani.Value);
            }
            catch (GameFileException)
            {
                missing.Add(GameText.PathKey(path));
            }
        }
    }

    private static IEnumerable<string> NamedBy(MapState state)
    {
        yield return state.Ground.Value;
        foreach (string path in (state.Paint?.AllSources ?? []).SelectMany(s => s.Paths))
            yield return path;
        foreach (var item in state.Layers.SelectMany(l => l.Items))
            if (item.Thing is BackgroundObject back)
                yield return back.File.Value;
        foreach (var item in state.Lying.Concat(state.Objects))
            if (item.Thing is CoverObject picture)
                yield return picture.Ani.Value;
            else if (item.Thing is SceneObject scene)
                yield return scene.File.Value;
        foreach (var thing in state.Own)
        {
            if (thing.Table is { } table)
                yield return table;
            foreach (string path in thing.Files)
                yield return path;
        }
    }

    private static byte[]? Read(GameFiles files, string path)
    {
        try
        {
            return files.Read(path) ?? (RoleOf(path) == FileRole.Table && files.Read(Path.ChangeExtension(path, ".ani")) is { } ani
                ? FromAni(ani, path) : null);
        }
        catch (Exception e) when (FileProblems.Is(e) || e is ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Null if it is damaged. Any .ani can be read, so this checks the name, or at least that every row has a picture.</summary>
    private static byte[]? FromAni(byte[] ani, string path)
    {
        var rows = AniTable.ReadAni(ani).Entries;
        byte[] json = AniTable.Write(rows.Select(r => (r.Key, (IReadOnlyList<string>)r.Value)), TableForm.Json);
        return Table(json) == path || rows.Count > 0 && rows.Values.All(frames => frames.Length > 0) ? json : null;
    }

    private static (List<string> Frames, bool Whole) FramesIn(byte[] json)
    {
        var frames = new List<string>();
        try
        {
            using var table = JsonDocument.Parse(new MemoryStream(json)); // from a stream it accepts a byte order mark
            if (table.RootElement.ValueKind != JsonValueKind.Object)
                return (frames, false);
            bool whole = true;
            foreach (var row in table.RootElement.EnumerateObject())
            {
                JsonElement[] pictures = row.Value.ValueKind == JsonValueKind.Array ? [.. row.Value.EnumerateArray()] : [];
                frames.AddRange(pictures.Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!));
                whole &= pictures.Length > 0 && pictures.All(p => p.ValueKind == JsonValueKind.String);
            }
            return (frames, whole);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) // broken letters in a text
        {
            return (frames, false);
        }
    }
}
