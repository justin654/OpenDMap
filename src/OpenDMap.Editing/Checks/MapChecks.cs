using OpenDMap.Client;

namespace OpenDMap.Editing;

public enum Severity { Problem, Hint }

/// <summary>
/// <paramref name="Cell"/> may lie outside the map, and is null if it is about the whole map. <paramref name="WasThere"/> means that the
/// original had it already.
/// </summary>
public sealed record Finding(Severity Severity, string Text, (int X, int Y)? Cell, int? Id, bool WasThere);

/// <summary>
/// Looks for what is probably a mistake. The games' own maps have some of everything here, so nothing it finds may block an install.
/// </summary>
public static class MapChecks
{
    /// <summary>
    /// Problems first, then hints. <paramref name="files"/> are the client's with the project's own files over it. Without a
    /// <paramref name="library"/> nothing is said about effects. Slow for a large map; for a background thread.
    /// </summary>
    /// <param name="info">The project's; without it nothing is said about paint, imported pictures and how backgrounds fit.</param>
    public static IReadOnlyList<Finding> Run(MapState state, MapState? original, GameFiles files, Library? library, CancellationToken stop,
        ProjectInfo? info = null)
    {
        var looked = new CheckedFiles(files);
        var backgrounds = info is null ? null : new BackgroundChecks(looked, library, info, stop);
        var scenes = looked.ScenesOf(state);
        var found = Things(state, scenes);
        SceneGrid? before = null;
        if (original is not null)
        {
            before = looked.ScenesOf(original);
            MarkOld(found, Things(original, before));
        }
        if (info is not null)
            found.AddRange(new GroundChecks(looked, library, info, stop).Of(state, original, scenes));
        found.AddRange(HeightChecks.Of(state, scenes, original, before, stop));
        return Together(found, looked.AboutFiles);

        List<Finding> Things(MapState map, SceneGrid itsScenes) =>
            [.. ThingChecks.Of(map, itsScenes, looked, library, stop), .. backgrounds?.Of(map) ?? []];
    }

    /// <summary>
    /// Goes by text and cell, since Ids are new when a project is opened again. Counted, because a map can hold the same thing twice in one
    /// place.
    /// </summary>
    private static void MarkOld(List<Finding> found, List<Finding> inOriginal)
    {
        var old = inOriginal.CountBy(f => f with { Id = null }).ToDictionary();
        for (int i = 0; i < found.Count; i++)
        {
            var same = found[i] with { Id = null };
            if (old.GetValueOrDefault(same) == 0)
                continue;
            old[same]--;
            found[i] = found[i] with { WasThere = true };
        }
    }

    /// <summary>A map can use one missing sound 381 times, which is one thing to know.</summary>
    private static Finding[] Together(List<Finding> found, HashSet<string> aboutFiles) =>
        [.. found.GroupBy(f => aboutFiles.Contains(f.Text) ? f with { Cell = null, Id = null } : f)
            .Select(same => same.Count() == 1 ? same.First() : same.First() with { Text = $"{same.Key.Text} ({same.Count()} times)" })
            .OrderBy(f => f.Severity)];
}
