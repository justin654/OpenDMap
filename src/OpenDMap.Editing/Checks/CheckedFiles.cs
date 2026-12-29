using OpenDMap.Client;
using OpenDMap.Formats;

namespace OpenDMap.Editing;

/// <summary>
/// What one run of the checks looks up in the files. Maps use the same files many times, and the original nearly all of them again.
/// </summary>
internal sealed class CheckedFiles(GameFiles files)
{
    /// <summary>A file, or what is wrong with it. One of the two is null.</summary>
    private readonly record struct Found(object? File, string? Problem);

    private readonly Dictionary<(string What, string Path), Found> read = [];
    private readonly Dictionary<(string Table, string Name), string?> pictures = [];
    private (string Path, PaintBase? Base)? ground;

    public GameFiles Files => files;
    /// <summary>The texts that say something about a file or a name rather than about one thing on the map.</summary>
    public HashSet<string> AboutFiles { get; } = [];
    public HashSet<string> Told { get; } = [];

    public SceneGrid ScenesOf(MapState state) => SceneGrid.Build(state, path => Scene(path).File, null);

    public (SceneFile? File, string? Problem) Scene(string path)
    {
        var (file, problem) = Read("scene", path, files.ReadScene);
        return ((SceneFile?)file, problem);
    }

    public PieceGround? Background(string path) => Read("background", path, files.ReadGround).File as PieceGround;

    /// <param name="what">"ground" or "background".</param>
    public string? GroundProblem(string what, string path)
    {
        string? problem = Read(what, path, files.ReadGround).Problem;
        if (problem is not null)
            Told.Add(GameText.PathKey(path));
        return problem;
    }

    private Found Read(string what, string path, Func<string, object?> from)
    {
        var key = (what, GameText.PathKey(path));
        if (read.TryGetValue(key, out var known))
            return known;
        try
        {
            object? file = from(path);
            known = new(file, file is null ? $"The {what} {path} is missing." : null);
        }
        catch (Exception e) when (FileProblems.Is(e))
        {
            known = new(null, $"The {what} {path} can't be read. {e.Message}");
        }
        return read[key] = known;
    }

    public string? PictureProblem(string table, string name)
    {
        var key = (GameText.PathKey(table), name);
        if (pictures.TryGetValue(key, out string? problem))
            return problem;
        try
        {
            problem = LookForPicture(table, name);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            problem = $"The picture {name} can't be read. {e.Message}";
        }
        return pictures[key] = problem;
    }

    private string? LookForPicture(string table, string name)
    {
        if (string.IsNullOrWhiteSpace(table) || string.IsNullOrWhiteSpace(name))
            return "A picture has no name or no table.";
        if (OwnFiles.IsOurs(table) && IsGone(table, name))
            return $"The picture {name} is missing.";
        if (files.Frames(table, name) is not [var first, ..])
            return $"The picture {name} is not in {table}.";
        if (files.FindPicture(first) is null)
            return $"The picture {name} is missing: there is no {first}.";
        return files.SizeOf(first) is null ? $"The picture {name} can't be read: {first} is broken or in use." : null;
    }

    /// <summary>Said of an imported picture, whose file names would say nothing to the user.</summary>
    private bool IsGone(string table, string name)
    {
        string[] gone = files.Frames(table, name) is { } frames ? [.. frames.Where(f => files.FindPicture(f) is null)]
            : [Path.ChangeExtension(table, ".json")];
        Told.UnionWith(gone.Select(GameText.PathKey));
        return gone.Length > 0;
    }

    /// <summary>Null also while another program holds the table, which is no reason to stop checking.</summary>
    public string[]? PicturesOf(PieceGround pieces, ushort piece)
    {
        try
        {
            return files.Frames(pieces.Ani.Value, $"Puzzle{piece}");
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            return null;
        }
    }

    /// <summary>The original ground; null if it isn't there or can't be read, which <see cref="ThingChecks"/> says.</summary>
    public PaintBase? GroundOf(MapState state, ProjectInfo info)
    {
        string path = GameText.PathKey(state.Ground.Value);
        if (ground is { } known && known.Path == path)
            return known.Base;
        PaintBase? read = null;
        try
        {
            read = PaintBase.Of(state, files, info.PieceSize);
        }
        catch (Exception e) when (FileProblems.OnDisk(e))
        {
            // in use
        }
        ground = (path, read);
        return read;
    }
}
